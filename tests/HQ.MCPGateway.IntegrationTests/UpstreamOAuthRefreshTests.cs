using System.Security.Claims;
using HQ.MCPGateway.Configuration;
using HQ.MCPGateway.Constants;
using HQ.MCPGateway.Data;
using HQ.MCPGateway.Models;
using HQ.MCPGateway.Services;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Xunit;

namespace HQ.MCPGateway.IntegrationTests;

public sealed class UpstreamOAuthRefreshTests
{
    [Fact]
    public async Task GetAccessTokenAsync_ConcurrentRefresh_OnlyOneTokenHttpCall()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:;Cache=Shared");
        await connection.OpenAsync();

        var options = BuildSqliteOptions(connection);
        await using (var setupDb = new GatewayDb(options))
        {
            await setupDb.Database.EnsureCreatedAsync();

            var server = new McpServer
            {
                Name = "oauth-server",
                Endpoint = "https://example.test/mcp",
                Enabled = true,
                Authentication = AuthenticationKind.OAuthAuthorizationCode,
                Scope = "openid offline_access"
            };

            setupDb.Servers.Add(server);
            await setupDb.SaveChangesAsync();

            setupDb.UpstreamOAuthClients.Add(new UpstreamOAuthClient
            {
                McpServerId = server.Id,
                Issuer = "https://issuer.test/",
                ClientId = "client-id",
                AuthorizationEndpoint = "https://issuer.test/authorize",
                TokenEndpoint = "https://issuer.test/token",
                RedirectUri = "https://gateway.test/upstream-oauth/callback"
            });
            await setupDb.SaveChangesAsync();

            var protector = CreateTokenProtector();
            var encryptedAccess = protector.Protect("expired-access");
            var encryptedRefresh = protector.Protect("refresh-1");
            var expiresAt = DateTimeOffset.UtcNow.AddSeconds(-30);

            await setupDb.Database.ExecuteSqlInterpolatedAsync($@"
                INSERT INTO UpstreamOAuthTokens
                    (McpServerId, PrincipalObjectId, TenantId, EncryptedAccessToken, EncryptedRefreshToken, ExpiresAt, Scope, RowVersion)
                VALUES
                    ({server.Id}, {"subject-1"}, {"tenant-1"}, {encryptedAccess}, {encryptedRefresh}, {expiresAt}, {"openid offline_access"}, X'01')");
        }

        var tokenCallCount = 0;
        var handler = new StubHttpMessageHandler(async request =>
        {
            var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync();
            if (!body.Contains("grant_type=refresh_token", StringComparison.Ordinal))
                throw new InvalidOperationException("Expected refresh_token grant.");

            Interlocked.Increment(ref tokenCallCount);
            await Task.Delay(120);

            return HttpResponseJson("""
                {
                  "access_token": "new-access-token",
                  "refresh_token": "new-refresh-token",
                  "expires_in": 3600,
                  "scope": "openid offline_access"
                }
                """);
        });

        var principal = CreatePrincipal("subject-1", "tenant-1");

        await using var db1 = new GatewayDb(options);
        await using var db2 = new GatewayDb(options);

        var svc1 = CreateService(db1, handler);
        var svc2 = CreateService(db2, handler);

        var server1 = await db1.Servers.SingleAsync();
        var server2 = await db2.Servers.SingleAsync();

        var t1 = svc1.GetAccessTokenAsync(server1, principal, CancellationToken.None);
        var t2 = svc2.GetAccessTokenAsync(server2, principal, CancellationToken.None);

        var tokens = await Task.WhenAll(t1, t2);

        Assert.Equal(1, tokenCallCount);
        Assert.All(tokens, token => Assert.Equal("new-access-token", token));
    }

    private static UpstreamOAuthService CreateService(GatewayDb db, HttpMessageHandler handler)
    {
        var factory = new StubHttpClientFactory(handler);
        var gatewayOptions = Options.Create(new GatewayOptions
        {
            UpstreamOAuthIssuer = "https://issuer.test/",
            UpstreamOAuthCallbackUrl = "https://gateway.test/upstream-oauth/callback"
        });

        return new UpstreamOAuthService(
            db,
            factory,
            gatewayOptions,
            DataProtectionProvider.Create("UpstreamOAuthRefreshTests"));
    }

    private static DbContextOptions<GatewayDb> BuildSqliteOptions(SqliteConnection connection)
        => new DbContextOptionsBuilder<GatewayDb>()
            .UseSqlite(connection)
            .Options;

    private static IDataProtector CreateTokenProtector()
        => DataProtectionProvider.Create("UpstreamOAuthRefreshTests")
            .CreateProtector("HQ.MCPGateway.UpstreamOAuth.Token.v1");

    private static ClaimsPrincipal CreatePrincipal(string subject, string tenantId)
    {
        var identity = new ClaimsIdentity("test");
        identity.AddClaim(new Claim(IdentityClaimTypes.Subject, subject));
        identity.AddClaim(new Claim(IdentityClaimTypes.EntraTenantId, tenantId));
        return new ClaimsPrincipal(identity);
    }

    private static HttpResponseMessage HttpResponseJson(string json)
        => new(System.Net.HttpStatusCode.OK)
        {
            Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json")
        };

    private sealed class StubHttpClientFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler)
        {
            BaseAddress = new Uri("https://issuer.test/")
        };
    }

    private sealed class StubHttpMessageHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> onSend) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => onSend(request);
    }
}
