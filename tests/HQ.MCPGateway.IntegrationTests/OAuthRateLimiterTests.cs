using System.Net;
using HQ.MCPGateway.Extensions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace HQ.MCPGateway.IntegrationTests;

public sealed class OAuthRateLimiterTests
{
    [Fact]
    public async Task OAuthToken_RateLimit_UsesClientAddress_NotClientId()
    {
        await using var app = await BuildAppAsync();
        var client = app.GetTestClient();

        // 60 requests within the window should pass.
        for (var i = 0; i < 60; i++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "/oauth/token");
            request.Headers.TryAddWithoutValidation("X-Forwarded-For", "198.51.100.10");
            request.Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["client_id"] = $"client-{i}",
                ["grant_type"] = "client_credentials"
            });

            using var response = await client.SendAsync(request);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        // 61st request from same client address should be rate-limited,
        // even with a new client_id value.
        using (var request = new HttpRequestMessage(HttpMethod.Post, "/oauth/token"))
        {
            request.Headers.TryAddWithoutValidation("X-Forwarded-For", "198.51.100.10");
            request.Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["client_id"] = "new-client-after-limit",
                ["grant_type"] = "client_credentials"
            });

            using var response = await client.SendAsync(request);
            Assert.Equal((HttpStatusCode)429, response.StatusCode);
        }

        // Different client address should still have its own budget.
        using (var request = new HttpRequestMessage(HttpMethod.Post, "/oauth/token"))
        {
            request.Headers.TryAddWithoutValidation("X-Forwarded-For", "198.51.100.11");
            request.Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["client_id"] = "another-client",
                ["grant_type"] = "client_credentials"
            });

            using var response = await client.SendAsync(request);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }
    }

    [Fact]
    public async Task OAuthToken_DoesNotRequireFormBodyRead_ForPartitioning()
    {
        await using var app = await BuildAppAsync();
        var client = app.GetTestClient();

        // Send without form content-type/body to ensure partitioning no longer depends on Request.Form.
        using var request = new HttpRequestMessage(HttpMethod.Post, "/oauth/token");
        request.Headers.TryAddWithoutValidation("X-Forwarded-For", "203.0.113.20");

        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task OAuthToken_RateLimit_IgnoresSpoofedForwardedFor_FromUntrustedPeer()
    {
        // The peer is not a trusted proxy, so X-Forwarded-For must be ignored and every request
        // shares the peer's budget no matter what the header claims.
        await using var app = await BuildAppAsync(IPAddress.Parse("203.0.113.99"));
        var client = app.GetTestClient();

        for (var i = 0; i < 60; i++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "/oauth/token");
            request.Headers.TryAddWithoutValidation("X-Forwarded-For", $"198.51.100.{i}");

            using var response = await client.SendAsync(request);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        using var spoofed = new HttpRequestMessage(HttpMethod.Post, "/oauth/token");
        spoofed.Headers.TryAddWithoutValidation("X-Forwarded-For", "192.0.2.250");

        using var limited = await client.SendAsync(spoofed);
        Assert.Equal((HttpStatusCode)429, limited.StatusCode);
    }

    [Fact]
    public void ForwardedHeaders_InvalidProxyEntry_FailsStartup()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ForwardedHeaders:KnownProxies:0"] = "not-an-ip"
            })
            .Build();

        var services = new ServiceCollection();
        services.AddGatewayForwardedHeaders(configuration);
        using var provider = services.BuildServiceProvider();

        Assert.Throws<InvalidOperationException>(() =>
            provider.GetRequiredService<Microsoft.Extensions.Options.IOptions<Microsoft.AspNetCore.Builder.ForwardedHeadersOptions>>().Value);
    }

    private static async Task<WebApplication> BuildAppAsync(IPAddress? peerAddress = null)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            EnvironmentName = Environments.Development
        });

        builder.WebHost.UseTestServer();
        builder.Services.AddGatewayOAuthRateLimiting();
        builder.Services.AddGatewayForwardedHeaders(builder.Configuration);

        var app = builder.Build();

        // TestServer has no socket peer; simulate one. Loopback is the default trusted proxy.
        var peer = peerAddress ?? IPAddress.Loopback;
        app.Use((context, next) =>
        {
            context.Connection.RemoteIpAddress = peer;
            return next();
        });

        app.UseForwardedHeaders();
        app.UseRateLimiter();

        app.MapPost("/oauth/token", () => Microsoft.AspNetCore.Http.Results.Ok(new { ok = true }))
            .RequireRateLimiting("OAuthToken");

        await app.StartAsync();
        return app;
    }
}
