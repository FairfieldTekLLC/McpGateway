using System.Collections;
using System.Net;
using System.Reflection;
using System.Text;
using HQ.MCPGateway.Models;
using HQ.MCPGateway.Services;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Identity.Web;
using Xunit;

namespace HQ.MCPGateway.IntegrationTests;

/// <summary>
///     Load-style tests for the process-local client-credentials lock in <see cref="OutboundAuth" />.
/// </summary>
public sealed class OutboundAuthLoadTests
{
    [Fact]
    public async Task ConcurrentCallers_SameClientKey_RequestTokenOnlyOnce()
    {
        var handler = new CountingTokenHandler(delayMs: 50);
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var auth = CreateAuth(handler, cache);
        var server = CreateServer($"{ClientPrefix}a");

        var tasks = Enumerable.Range(0, 100).Select(_ => ApplyAsync(auth, server)).ToArray();
        await Task.WhenAll(tasks);

        Assert.Equal(1, handler.TokenRequests);
        Assert.Empty(OwnLockKeys());
    }

    [Fact]
    public async Task ManyDistinctClientKeys_LeaveNoLockEntriesBehind()
    {
        var handler = new CountingTokenHandler(delayMs: 0);
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var auth = CreateAuth(handler, cache);

        var tasks = Enumerable.Range(0, 500)
            .Select(i => ApplyAsync(auth, CreateServer($"{ClientPrefix}{i}")))
            .ToArray();
        await Task.WhenAll(tasks);

        Assert.Equal(500, handler.TokenRequests);
        Assert.Empty(OwnLockKeys());
    }

    [Fact]
    public async Task LockEntry_IsRemoved_AfterFailedTokenRequest()
    {
        var handler = new CountingTokenHandler(delayMs: 0, fail: true);
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var auth = CreateAuth(handler, cache);
        var server = CreateServer($"{ClientPrefix}fail");

        await Assert.ThrowsAnyAsync<Exception>(() => ApplyAsync(auth, server));

        Assert.Empty(OwnLockKeys());
    }

    private static OutboundAuth CreateAuth(HttpMessageHandler handler, IMemoryCache cache)
    {
        var factory = new StubHttpClientFactory(handler);
        return new OutboundAuth(
            new StubSecrets(),
            factory,
            new NullDelegatedTokens(),
            CreateThrowingAcquisition(),
            new StubEnvironment(),
            cache,
            NullLogger<OutboundAuth>.Instance);
    }

    private static ITokenAcquisition CreateThrowingAcquisition()
    {
        return DispatchProxy.Create<ITokenAcquisition, ThrowingAcquisitionProxy>();
    }

    private static McpServer CreateServer(string clientId) => new()
    {
        Name = clientId,
        Endpoint = "https://example.test/mcp",
        Authentication = AuthenticationKind.OAuthClientCredentials,
        TokenEndpoint = "https://login.example.test/token",
        ClientId = clientId,
        Scope = "api://example/.default",
        CredentialSecretName = "secret"
    };

    private static async Task ApplyAsync(OutboundAuth auth, McpServer server)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, server.Endpoint);
        await auth.ApplyAsync(request, server, CancellationToken.None);
    }

    /// <summary>
    ///     Client IDs used by this class all start with this prefix. The lock table is process-wide static state that
    ///     other test classes also populate when they run in parallel, so assertions look only at keys that belong to
    ///     this class instead of requiring the whole table to be empty.
    /// </summary>
    private const string ClientPrefix = "lockload-";

    private static string[] OwnLockKeys()
    {
        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Static;
        var locks = typeof(OutboundAuth).GetField("ClientCredentialsLocks", flags)
            ?? throw new InvalidOperationException("ClientCredentialsLocks field not found.");
        var sync = typeof(OutboundAuth).GetField("ClientCredentialsLocksSync", flags)
            ?? throw new InvalidOperationException("ClientCredentialsLocksSync field not found.");

        var table = (IDictionary)locks.GetValue(null)!;

        // Take the same lock the production code uses so the snapshot is not torn by concurrent writers.
        lock (sync.GetValue(null)!)
        {
            return table.Keys.Cast<string>()
                .Where(key => key.Contains($"|{ClientPrefix}", StringComparison.Ordinal))
                .ToArray();
        }
    }

    private sealed class CountingTokenHandler(int delayMs, bool fail = false) : HttpMessageHandler
    {
        private int _tokenRequests;

        public int TokenRequests => _tokenRequests;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Interlocked.Increment(ref _tokenRequests);
            if (delayMs > 0)
                await Task.Delay(delayMs, ct);

            if (fail)
                return new HttpResponseMessage(HttpStatusCode.InternalServerError);

            const string json = "{\"access_token\":\"token-value\",\"expires_in\":3600}";
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            };
        }
    }

    private sealed class StubHttpClientFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private sealed class StubSecrets : ISecretResolver
    {
        public Task<string> GetAsync(string name, CancellationToken ct) => Task.FromResult("secret-value");
    }

    private sealed class NullDelegatedTokens : IEntraDelegatedTokenService
    {
        public Task<string> GetTokenAsync(System.Security.Claims.ClaimsPrincipal user, string scope)
            => throw new NotSupportedException();
    }

    public class ThrowingAcquisitionProxy : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
            => throw new NotSupportedException(targetMethod?.Name);
    }

    private sealed class StubEnvironment : IWebHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Production";
        public string ApplicationName { get; set; } = "GatewayTest";
        public string WebRootPath { get; set; } = ".";
        public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
        public string ContentRootPath { get; set; } = ".";
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
