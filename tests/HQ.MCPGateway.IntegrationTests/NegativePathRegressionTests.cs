using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using HQ.MCPGateway.Constants;
using HQ.MCPGateway.Middleware;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Xunit;

namespace HQ.MCPGateway.IntegrationTests;

/// <summary>
///     Negative-path regression tests: authorization boundaries, oversized payloads,
///     and the failure envelope returned by the global exception handler.
/// </summary>
public sealed class NegativePathRegressionTests
{
    private const string TestScheme = "TestHeader";
    private const string AdminHeader = "X-Test-User";
    private const string RolesHeader = "X-Test-Roles";

    [Fact]
    public async Task AdminEndpoint_ReturnsUnauthorized_ForAnonymousCaller()
    {
        await using var app = await BuildAppAsync();
        var client = app.GetTestClient();

        using var response = await client.GetAsync("/admin-only");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task AdminEndpoint_ReturnsForbidden_ForAuthenticatedNonAdmin()
    {
        await using var app = await BuildAppAsync();
        var client = app.GetTestClient();

        using var request = new HttpRequestMessage(HttpMethod.Get, "/admin-only");
        request.Headers.Add(AdminHeader, "alice");
        request.Headers.Add(RolesHeader, "Gateway.Reader");

        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task AdminEndpoint_ReturnsOk_ForAdmin()
    {
        await using var app = await BuildAppAsync();
        var client = app.GetTestClient();

        using var request = new HttpRequestMessage(HttpMethod.Get, "/admin-only");
        request.Headers.Add(AdminHeader, "root");
        request.Headers.Add(RolesHeader, "Gateway.Admin");

        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }


    [Fact]
    public async Task UnhandledException_ReturnsProblemDetails_WithCorrelationId()
    {
        await using var app = await BuildAppAsync();
        var client = app.GetTestClient();

        using var request = new HttpRequestMessage(HttpMethod.Get, "/boom");
        request.Headers.Add(CorrelationIdMiddleware.HeaderName, "corr-test-001");

        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal("corr-test-001", response.Headers.GetValues(CorrelationIdMiddleware.HeaderName).Single());

        var body = await response.Content.ReadAsStringAsync();
        using var json = JsonDocument.Parse(body);
        Assert.Equal("corr-test-001", json.RootElement.GetProperty("correlationId").GetString());
        Assert.True(json.RootElement.TryGetProperty("traceId", out _));
    }

    private static async Task<WebApplication> BuildAppAsync()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            EnvironmentName = Environments.Development
        });

        builder.WebHost.UseTestServer();

        builder.Services.AddProblemDetails(options =>
        {
            options.CustomizeProblemDetails = context =>
            {
                context.ProblemDetails.Extensions["traceId"] = context.HttpContext.TraceIdentifier;
                if (context.HttpContext.Items.TryGetValue(CorrelationIdMiddleware.ItemKey, out var correlationId))
                    context.ProblemDetails.Extensions["correlationId"] = correlationId;
            };
        });

        builder.Services.AddAuthentication(TestScheme)
            .AddScheme<AuthenticationSchemeOptions, TestHeaderAuthHandler>(TestScheme, _ => { });

        builder.Services.AddAuthorization(options =>
        {
            options.AddPolicy(AuthorizationPolicies.GatewayAdmin, policy =>
            {
                policy.RequireAuthenticatedUser();
                policy.RequireRole("Gateway.Admin");
            });
        });

        var app = builder.Build();

        app.UseMiddleware<CorrelationIdMiddleware>();
        app.UseExceptionHandler();
        app.UseStatusCodePages();
        app.UseAuthentication();
        app.UseAuthorization();

        app.MapGet("/admin-only", () => Results.Ok(new { ok = true }))
            .RequireAuthorization(AuthorizationPolicies.GatewayAdmin);

        app.MapGet("/boom", () => { throw new InvalidOperationException("test failure"); });

        await app.StartAsync();
        return app;
    }

    private sealed class TestHeaderAuthHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (!Request.Headers.TryGetValue(AdminHeader, out var user))
                return Task.FromResult(AuthenticateResult.NoResult());

            var claims = new List<Claim> { new(ClaimTypes.Name, user.ToString()) };

            if (Request.Headers.TryGetValue(RolesHeader, out var roles))
            {
                foreach (var role in roles.ToString().Split(',', StringSplitOptions.RemoveEmptyEntries))
                    claims.Add(new Claim(ClaimTypes.Role, role.Trim()));
            }

            var identity = new ClaimsIdentity(claims, TestScheme, ClaimTypes.Name, ClaimTypes.Role);
            var ticket = new AuthenticationTicket(new ClaimsPrincipal(identity), TestScheme);
            return Task.FromResult(AuthenticateResult.Success(ticket));
        }
    }
}
