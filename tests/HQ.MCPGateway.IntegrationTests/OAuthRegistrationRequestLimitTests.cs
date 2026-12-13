using System.Net;
using System.Reflection;
using System.Text;
using HQ.MCPGateway.Configuration;
using HQ.MCPGateway.Constants;
using HQ.MCPGateway.Controllers;
using HQ.MCPGateway.Data;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using OpenIddict.Abstractions;
using Xunit;

namespace HQ.MCPGateway.IntegrationTests;

/// <summary>
///     Exercises the production <see cref="OAuthRegistrationController"/> and its
///     <c>[RequestSizeLimit(RegisterRequestLimitBytes)]</c> (16 KB) attribute over a
///     real Kestrel listener. TestServer does not enforce the MVC request-size limit,
///     so these tests use real HTTP. The OpenIddict application manager is replaced
///     with a stub that fails if called, since the size-limit paths never reach it.
/// </summary>
public sealed class OAuthRegistrationRequestLimitTests
{
    private const int LimitBytes = 16 * 1024;

    [Fact]
    public async Task Register_Returns413_WhenBodyExceedsSixteenKilobytes()
    {
        await using var host = await StartKestrelHostAsync();
        using var client = new HttpClient { BaseAddress = host.BaseAddress };

        using var response = await PostRegisterAsync(client, OversizedJson(LimitBytes + 1));

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
    }

    [Fact]
    public async Task Register_DoesNotReturn413_WhenBodyIsWithinSixteenKilobytes()
    {
        await using var host = await StartKestrelHostAsync();
        using var client = new HttpClient { BaseAddress = host.BaseAddress };

        using var response = await PostRegisterAsync(client, OversizedJson(LimitBytes - 64));

        // Within the limit the request reaches the action. The payload has no
        // redirect_uris, so the action returns 400 rather than 413.
        Assert.NotEqual(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Register_WithoutRegistrationKey_ReachesRedirectValidation()
    {
        await using var host = await StartKestrelHostAsync();
        using var client = new HttpClient { BaseAddress = host.BaseAddress };

        using var request = new HttpRequestMessage(HttpMethod.Post, EndpointPaths.OAuthRegister)
        {
            Content = new StringContent("""{"redirect_uris":["https://webui.example/callback"]}""", Encoding.UTF8, "application/json")
        };

        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("invalid_redirect_uri", await response.Content.ReadAsStringAsync());
    }

    private static async Task<HttpResponseMessage> PostRegisterAsync(HttpClient client, string json)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, EndpointPaths.OAuthRegister)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };
        return await client.SendAsync(request);
    }

    /// <summary>
    ///     Builds a JSON object whose UTF-8 byte length is exactly <paramref name="targetBytes"/>.
    /// </summary>
    private static string OversizedJson(int targetBytes)
    {
        const string prefix = "{\"pad\":\"";
        const string suffix = "\"}";
        var padLength = targetBytes - prefix.Length - suffix.Length;
        return prefix + new string('x', padLength) + suffix;
    }

    private static async Task<KestrelHost> StartKestrelHostAsync()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            EnvironmentName = Environments.Development
        });

        builder.WebHost.UseKestrel();
        builder.WebHost.UseUrls("http://127.0.0.1:0");

        builder.Services.Configure<OAuthOptions>(o =>
        {
            o.EnableDynamicRegistration = true;
        });
        builder.Services.Configure<GatewayOptions>(_ => { });
        // The controller requires the database; none of these tests reach the query.
        builder.Services.AddDbContext<GatewayDb>(o => o.UseSqlite("Data Source=:memory:"));
        builder.Services.AddSingleton<IOpenIddictApplicationManager>(
            DispatchProxy.Create<IOpenIddictApplicationManager, ThrowingProxy>());

        builder.Services.AddControllers()
            .AddApplicationPart(typeof(OAuthRegistrationController).Assembly);

        var app = builder.Build();
        app.MapControllers();
        await app.StartAsync();

        var address = app.Services.GetRequiredService<IServer>()
            .Features.Get<IServerAddressesFeature>()!
            .Addresses.First();

        return new KestrelHost(app, new Uri(address));
    }

    private sealed class KestrelHost(WebApplication app, Uri baseAddress) : IAsyncDisposable
    {
        public Uri BaseAddress { get; } = baseAddress;

        public async ValueTask DisposeAsync()
        {
            await app.StopAsync();
            await app.DisposeAsync();
        }
    }

    /// <summary>
    ///     Stand-in for OpenIddict's application manager. Any call fails loudly so
    ///     a test cannot silently depend on it.
    /// </summary>
    public class ThrowingProxy : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
            => throw new NotSupportedException(
                $"IOpenIddictApplicationManager.{targetMethod?.Name} was not expected in this test.");
    }
}
