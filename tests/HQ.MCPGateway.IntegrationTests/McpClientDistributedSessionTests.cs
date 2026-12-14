using System.Net;
using System.Text;
using System.Text.Json;
using HQ.MCPGateway.Models;
using HQ.MCPGateway.Services;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace HQ.MCPGateway.IntegrationTests;

/// <summary>
/// Covers M-2: when a shared <see cref="IDistributedCache"/> is supplied, sessions created by one
/// <see cref="McpClient"/> instance (replica) must be reused by another instance without re-initializing.
/// </summary>
public sealed class McpClientDistributedSessionTests
{
    [Fact]
    public async Task SecondReplica_ReusesSession_CreatedByFirstReplica_ThroughSharedCache()
    {
        var initializeCount = 0;
        var sessionIdsSeen = new List<string?>();

        var handler = new StubHandler(async request =>
        {
            var method = await GetMethodAsync(request);
            sessionIdsSeen.Add(request.Headers.TryGetValues("Mcp-Session-Id", out var v) ? v.FirstOrDefault() : null);

            return method switch
            {
                "initialize" => CreateJsonRpcResponse(
                    new { protocolVersion = "2025-06-18" },
                    sessionId: "session-shared",
                    onSend: () => Interlocked.Increment(ref initializeCount)),
                "notifications/initialized" => CreateNoContent(),
                "ping" => CreateJsonRpcResponse(new { ok = true }),
                _ => throw new InvalidOperationException($"Unexpected method: {method}")
            };
        });

        var sharedCache = new MemoryDistributedCache(Options.Create(new MemoryDistributedCacheOptions()));
        var server = CreateServer(id: 701);

        var replicaA = CreateClient(handler, sharedCache);
        var replicaB = CreateClient(handler, sharedCache);

        await replicaA.CallAsync(server, "ping", parameters: null, CancellationToken.None);
        var result = await replicaB.CallAsync(server, "ping", parameters: null, CancellationToken.None);

        Assert.True(result.GetProperty("ok").GetBoolean());
        Assert.Equal(1, initializeCount);
        Assert.Equal("session-shared", sessionIdsSeen[^1]);
    }

    [Fact]
    public async Task SharedCache_StoresSession_WithSessionTtlExpiry()
    {
        var handler = new StubHandler(async request =>
        {
            var method = await GetMethodAsync(request);
            return method switch
            {
                "initialize" => CreateJsonRpcResponse(new { protocolVersion = "2025-06-18" }, sessionId: "session-ttl"),
                "notifications/initialized" => CreateNoContent(),
                "ping" => CreateJsonRpcResponse(new { ok = true }),
                _ => throw new InvalidOperationException($"Unexpected method: {method}")
            };
        });

        var sharedCache = new SpyDistributedCache();
        var server = CreateServer(id: 702);

        var client = CreateClient(handler, sharedCache);
        await client.CallAsync(server, "ping", parameters: null, CancellationToken.None);

        var stored = Assert.Single(sharedCache.Entries);
        Assert.NotNull(stored.Options.AbsoluteExpirationRelativeToNow);
        Assert.True(stored.Options.AbsoluteExpirationRelativeToNow!.Value > TimeSpan.Zero);

        using var doc = JsonDocument.Parse(stored.Value);
        Assert.Equal("session-ttl", doc.RootElement.GetProperty("SessionId").GetString());
    }

    [Fact]
    public async Task StaleSharedSession_IsRemovedFromSharedCache_AndRecreated()
    {
        var initializeCount = 0;
        var pingCount = 0;

        var handler = new StubHandler(async request =>
        {
            var method = await GetMethodAsync(request);
            return method switch
            {
                "initialize" => CreateJsonRpcResponse(
                    new { protocolVersion = "2025-06-18" },
                    sessionId: initializeCount == 0 ? "session-old" : "session-new",
                    onSend: () => Interlocked.Increment(ref initializeCount)),
                "notifications/initialized" => CreateNoContent(),
                "ping" => Interlocked.Increment(ref pingCount) == 2
                    ? CreateStatus(HttpStatusCode.NotFound, "stale session")
                    : CreateJsonRpcResponse(new { ok = true }),
                _ => throw new InvalidOperationException($"Unexpected method: {method}")
            };
        });

        var sharedCache = new SpyDistributedCache();
        var server = CreateServer(id: 703);

        var client = CreateClient(handler, sharedCache);
        await client.CallAsync(server, "ping", parameters: null, CancellationToken.None);

        var result = await client.CallAsync(server, "ping", parameters: null, CancellationToken.None);

        Assert.True(result.GetProperty("ok").GetBoolean());
        Assert.Equal(2, initializeCount);
        Assert.True(sharedCache.RemovedKeys.Count >= 1);
    }

    private static McpServer CreateServer(int id) => new()
    {
        Id = id,
        Name = "test",
        Endpoint = "https://example.test/mcp",
        Enabled = true,
        Authentication = AuthenticationKind.None
    };

    private static McpClient CreateClient(HttpMessageHandler handler, IDistributedCache cache)
    {
        return new McpClient(
            new StubHttpClientFactory(handler),
            new StubOutboundAuth(),
            new JsonRpcResponseReader(),
            NullLogger<McpClient>.Instance,
            callDeadline: null,
            sessionCache: cache);
    }

    private static async Task<string> GetMethodAsync(HttpRequestMessage request)
    {
        if (request.Content is null)
            throw new InvalidOperationException("Missing request content");

        var body = await request.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        return doc.RootElement.GetProperty("method").GetString()
               ?? throw new InvalidOperationException("Missing JSON-RPC method");
    }

    private static HttpResponseMessage CreateJsonRpcResponse(object result, string? sessionId = null, Action? onSend = null)
    {
        onSend?.Invoke();

        var json = JsonSerializer.Serialize(new { jsonrpc = "2.0", id = "1", result });
        var response = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };

        if (!string.IsNullOrWhiteSpace(sessionId))
            response.Headers.TryAddWithoutValidation("Mcp-Session-Id", sessionId);

        return response;
    }

    private static HttpResponseMessage CreateNoContent()
    {
        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("{}", Encoding.UTF8, "application/json")
        };
    }

    private static HttpResponseMessage CreateStatus(HttpStatusCode statusCode, string body)
    {
        return new HttpResponseMessage(statusCode)
        {
            Content = new StringContent(body, Encoding.UTF8, "text/plain")
        };
    }

    private sealed class StubHttpClientFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler)
        {
            BaseAddress = new Uri("https://example.test/")
        };
    }

    private sealed class StubOutboundAuth : IOutboundAuth
    {
        public Task ApplyAsync(HttpRequestMessage request, McpServer server, CancellationToken ct, System.Security.Claims.ClaimsPrincipal? user = null)
            => Task.CompletedTask;
    }

    private sealed class StubHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> onSend) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => onSend(request);
    }

    /// <summary>
    /// In-memory distributed cache that records writes and removals so tests can assert on them.
    /// </summary>
    private sealed class SpyDistributedCache : IDistributedCache
    {
        private readonly MemoryDistributedCache _inner =
            new(Options.Create(new MemoryDistributedCacheOptions()));

        public List<(string Key, string Value, DistributedCacheEntryOptions Options)> Entries { get; } = [];
        public List<string> RemovedKeys { get; } = [];

        public byte[]? Get(string key) => _inner.Get(key);
        public Task<byte[]?> GetAsync(string key, CancellationToken token = default) => _inner.GetAsync(key, token);

        public void Set(string key, byte[] value, DistributedCacheEntryOptions options)
        {
            _inner.Set(key, value, options);
            Entries.Add((key, Encoding.UTF8.GetString(value), options));
        }

        public async Task SetAsync(string key, byte[] value, DistributedCacheEntryOptions options, CancellationToken token = default)
        {
            await _inner.SetAsync(key, value, options, token);
            Entries.Add((key, Encoding.UTF8.GetString(value), options));
        }

        public void Refresh(string key) => _inner.Refresh(key);
        public Task RefreshAsync(string key, CancellationToken token = default) => _inner.RefreshAsync(key, token);

        public void Remove(string key)
        {
            RemovedKeys.Add(key);
            _inner.Remove(key);
        }

        public async Task RemoveAsync(string key, CancellationToken token = default)
        {
            RemovedKeys.Add(key);
            await _inner.RemoveAsync(key, token);
        }
    }
}
