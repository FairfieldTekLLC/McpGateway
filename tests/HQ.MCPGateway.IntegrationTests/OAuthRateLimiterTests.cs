using System.Net;
using HQ.MCPGateway.Extensions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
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

    private static async Task<WebApplication> BuildAppAsync()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            EnvironmentName = Environments.Development
        });

        builder.WebHost.UseTestServer();
        builder.Services.AddGatewayOAuthRateLimiting();

        var app = builder.Build();

        app.UseRateLimiter();

        app.MapPost("/oauth/token", () => Microsoft.AspNetCore.Http.Results.Ok(new { ok = true }))
            .RequireRateLimiting("OAuthToken");

        await app.StartAsync();
        return app;
    }
}
