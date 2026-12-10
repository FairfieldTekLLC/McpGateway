using System.Net.Http.Headers;
using System.Reflection;
using System.Security.Claims;
using HQ.MCPGateway.Constants;
using HQ.MCPGateway.Models;
using HQ.MCPGateway.Services;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Identity.Web;
using Xunit;

namespace HQ.MCPGateway.IntegrationTests;

public sealed class OutboundAuthEntraRoutingTests
{
    [Fact]
    public async Task ApplyAsync_GatewayIssuedPrincipal_UsesDelegatedTokenService_NotCookieAcquisition()
    {
        var identity = new ClaimsIdentity("OpenIddict");
        identity.AddClaim(new Claim(IdentityClaimTypes.Subject, "user-1"));
        identity.AddClaim(new Claim(IdentityClaimTypes.EntraObjectId, "user-1"));
        identity.AddClaim(new Claim(IdentityClaimTypes.EntraTenantId, "tenant-1"));
        identity.AddClaim(new Claim(IdentityClaimTypes.EntraUserId, "uid-1"));
        identity.AddClaim(new Claim(IdentityClaimTypes.EntraUserTenantId, "tenant-1"));
        var principal = new ClaimsPrincipal(identity);

        var acquisition = DispatchProxy.Create<ITokenAcquisition, TokenAcquisitionProxy>();
        var proxy = (TokenAcquisitionProxy)acquisition;
        var delegated = new StubDelegatedTokens();
        var environment = new StubEnvironment();
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var auth = new OutboundAuth(null!, null!, delegated, acquisition, null!, environment, cache,
            NullLogger<OutboundAuth>.Instance);
        var server = new McpServer
        {
            Name = "test",
            Endpoint = "https://example.test/mcp",
            Authentication = AuthenticationKind.EntraObo,
            Scope = "api://example/access"
        };
        using var request = new HttpRequestMessage(HttpMethod.Post, server.Endpoint);

        await auth.ApplyAsync(request, server, CancellationToken.None, principal);

        Assert.Equal(0, proxy.CallCount);
        Assert.Equal(1, delegated.CallCount);
        Assert.Equal(new AuthenticationHeaderValue("Bearer", "delegated-test-token"), request.Headers.Authorization);
    }

    [Fact]
    public async Task ApplyAsync_EntraCookiePrincipal_UsesCookieTokenAcquisition()
    {
        var identity = new ClaimsIdentity("Cookies");
        identity.AddClaim(new Claim(IdentityClaimTypes.LegacyObjectId, "user-1"));
        identity.AddClaim(new Claim(IdentityClaimTypes.LegacyTenantId, "tenant-1"));
        var principal = new ClaimsPrincipal(identity);

        var acquisition = DispatchProxy.Create<ITokenAcquisition, TokenAcquisitionProxy>();
        var proxy = (TokenAcquisitionProxy)acquisition;
        proxy.ReturnToken = "cookie-test-token";
        var delegated = new StubDelegatedTokens();
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var auth = new OutboundAuth(null!, null!, delegated, acquisition, null!, new StubEnvironment(), cache,
            NullLogger<OutboundAuth>.Instance);
        var server = new McpServer
        {
            Name = "test",
            Endpoint = "https://example.test/mcp",
            Authentication = AuthenticationKind.EntraObo,
            Scope = "api://example/access"
        };
        using var request = new HttpRequestMessage(HttpMethod.Post, server.Endpoint);

        await auth.ApplyAsync(request, server, CancellationToken.None, principal);

        Assert.Equal(1, proxy.CallCount);
        Assert.Equal(0, delegated.CallCount);
        Assert.Equal(new AuthenticationHeaderValue("Bearer", "cookie-test-token"), request.Headers.Authorization);
    }

    public class TokenAcquisitionProxy : DispatchProxy
    {
        public int CallCount { get; private set; }
        public string? ReturnToken { get; set; }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            CallCount++;
            if (targetMethod?.Name == nameof(ITokenAcquisition.GetAccessTokenForUserAsync))
                return ReturnToken is null
                    ? Task.FromException<string>(new InvalidOperationException("MCP principal was sent to cookie token acquisition."))
                    : Task.FromResult(ReturnToken);
            throw new NotSupportedException(targetMethod?.Name);
        }
    }

    private sealed class StubDelegatedTokens : IEntraDelegatedTokenService
    {
        public int CallCount { get; private set; }

        public Task<string> GetTokenAsync(ClaimsPrincipal user, string scope)
        {
            CallCount++;
            return Task.FromResult("delegated-test-token");
        }
    }

    private sealed class StubEnvironment : Microsoft.AspNetCore.Hosting.IWebHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Production";
        public string ApplicationName { get; set; } = "GatewayTest";
        public string WebRootPath { get; set; } = ".";
        public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
        public string ContentRootPath { get; set; } = ".";
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
