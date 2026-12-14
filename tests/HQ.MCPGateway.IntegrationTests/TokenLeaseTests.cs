using System.Net;
using System.Reflection;
using HQ.MCPGateway.Data;
using HQ.MCPGateway.Models;
using HQ.MCPGateway.Services;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Identity.Web;
using Xunit;

namespace HQ.MCPGateway.IntegrationTests;

/// <summary>
///     Tests for the cross-replica <see cref="TokenLease"/> that serializes client-credentials token requests.
///     Each "replica" is a separate <see cref="OutboundAuth"/> with its own <see cref="GatewayDb"/> and memory cache,
///     sharing one SQLite database, which simulates multiple instances against one store.
/// </summary>
public sealed class TokenLeaseTests : IAsyncLifetime
{
    private const string SharedConnectionString = "Data Source=TokenLeaseTests;Mode=Memory;Cache=Shared";

    private SqliteConnection _connection = null!;

    public async Task InitializeAsync()
    {
        // A shared-cache in-memory database lets several contexts see the same tables.
        _connection = new SqliteConnection(SharedConnectionString);
        await _connection.OpenAsync();

        await using var db = CreateDb();
        await db.Database.EnsureCreatedAsync();
    }

    public async Task DisposeAsync()
    {
        await _connection.DisposeAsync();
    }

    [Fact]
    public async Task ActiveLease_BlocksAnotherReplica_UntilItExpires()
    {
        var server = CreateServer("lease-contention");
        var key = KeyFor(server);
        await using (var db = CreateDb())
        {
            db.TokenLeases.Add(new TokenLease
            {
                Key = key,
                OwnerId = "other-replica",
                ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(5)
            });
            await db.SaveChangesAsync();
        }

        var handler = new CountingTokenHandler();
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var auth = CreateAuth(handler, cache, CreateDb);

        // The lease is held by another replica, so this call must not reach the token endpoint.
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ApplyAsync(auth, server, cts.Token));

        Assert.Equal(0, handler.TokenRequests);
        Assert.Equal("other-replica", await OwnerOfAsync(key));
    }

    [Fact]
    public async Task ConcurrentReplicas_SameKey_RequestTokenOnlyOnce()
    {
        // Each replica gets its own connection to the same shared in-memory database,
        // so no connection is used from two threads at once.
        const int replicaCount = 5;
        var connections = new List<SqliteConnection>();
        try
        {
            var handler = new CountingTokenHandler(delayMs: 200);
            var server = CreateServer("lease-race");

            // One distributed cache shared by all replicas stands in for Redis/SQL Server.
            var sharedTokens = new MemoryDistributedCache(Options.Create(new MemoryDistributedCacheOptions()));
            var replicas = new List<(OutboundAuth Auth, IMemoryCache Cache)>();
            for (var i = 0; i < replicaCount; i++)
            {
                var connection = new SqliteConnection(SharedConnectionString);
                await connection.OpenAsync();
                connections.Add(connection);

                var options = new DbContextOptionsBuilder<GatewayDb>().UseSqlite(connection).Options;
                var cache = new MemoryCache(new MemoryCacheOptions());
                var auth = new OutboundAuth(
                    new StubSecrets(),
                    new StubHttpClientFactory(handler),
                    new NullDelegatedTokens(),
                    DispatchProxy.Create<ITokenAcquisition, ThrowingAcquisitionProxy>(),
                    new StubEnvironment(),
                    cache,
                    NullLogger<OutboundAuth>.Instance,
                    new GatewayDb(options),
                    sharedTokens);
                replicas.Add((auth, cache));
            }

            try
            {
                await Task.WhenAll(replicas.Select(r => ApplyAsync(r.Auth, server)));

                Assert.Equal(1, handler.TokenRequests);
                Assert.Null(await OwnerOfAsync(KeyFor(server)));
            }
            finally
            {
                foreach (var (_, cache) in replicas)
                    cache.Dispose();
            }
        }
        finally
        {
            foreach (var connection in connections)
                await connection.DisposeAsync();
        }
    }

    [Fact]
    public async Task ExpiredLease_IsTakenOver_AndTokenRequested()
    {
        var server = CreateServer("lease-expired");
        var key = KeyFor(server);
        await using (var db = CreateDb())
        {
            db.TokenLeases.Add(new TokenLease
            {
                Key = key,
                OwnerId = "crashed-replica",
                ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(-1)
            });
            await db.SaveChangesAsync();
        }

        var handler = new CountingTokenHandler();
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var auth = CreateAuth(handler, cache, CreateDb);

        await ApplyAsync(auth, server);

        Assert.Equal(1, handler.TokenRequests);
        // The lease was released after the token request, so no row should remain.
        Assert.Null(await OwnerOfAsync(key));
    }

    [Fact]
    public async Task Release_DoesNotDelete_LeaseOwnedByAnotherReplica()
    {
        var key = KeyFor(CreateServer("lease-owner"));
        await using var db = CreateDb();
        db.TokenLeases.Add(new TokenLease
        {
            Key = key,
            OwnerId = "replica-b",
            ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(5)
        });
        await db.SaveChangesAsync();

        // Simulate the release path for a non-owner: only the matching OwnerId may be deleted.
        var deleted = await db.TokenLeases
            .Where(l => l.Key == key && l.OwnerId == "replica-a")
            .ExecuteDeleteAsync();

        Assert.Equal(0, deleted);
        Assert.Equal("replica-b", await OwnerOfAsync(key));
    }

    [Fact]
    public async Task SuccessfulRequest_ReleasesLease_LeavingNoRow()
    {
        var server = CreateServer("lease-cleanup");
        var key = KeyFor(server);
        var handler = new CountingTokenHandler();
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var auth = CreateAuth(handler, cache, CreateDb);

        await ApplyAsync(auth, server);

        Assert.Equal(1, handler.TokenRequests);
        Assert.Null(await OwnerOfAsync(key));
    }

    [Fact]
    public async Task FailedRequest_ReleasesLease_LeavingNoRow()
    {
        var server = CreateServer("lease-failure");
        var key = KeyFor(server);
        var handler = new CountingTokenHandler(fail: true);
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var auth = CreateAuth(handler, cache, CreateDb);

        await Assert.ThrowsAnyAsync<Exception>(() => ApplyAsync(auth, server));

        Assert.Null(await OwnerOfAsync(key));
    }

    private GatewayDb CreateDb()
    {
        var options = new DbContextOptionsBuilder<GatewayDb>()
            .UseSqlite(_connection)
            .Options;
        return new GatewayDb(options);
    }

    private async Task<string?> OwnerOfAsync(string key)
    {
        await using var db = CreateDb();
        return await db.TokenLeases.Where(l => l.Key == key).Select(l => l.OwnerId).SingleOrDefaultAsync();
    }

    private static OutboundAuth CreateAuth(HttpMessageHandler handler, IMemoryCache cache, Func<GatewayDb> dbFactory)
    {
        // Each call gets its own GatewayDb, as a separate scoped request would.
        var db = dbFactory();
        return new OutboundAuth(
            new StubSecrets(),
            new StubHttpClientFactory(handler),
            new NullDelegatedTokens(),
            DispatchProxy.Create<ITokenAcquisition, ThrowingAcquisitionProxy>(),
            new StubEnvironment(),
            cache,
            NullLogger<OutboundAuth>.Instance,
            db);
    }

    /// <summary>Mirrors the cache/lease key format used by OutboundAuth.</summary>
    private static string KeyFor(McpServer server) =>
        $"oauth-cc:{server.Id}|{server.TokenEndpoint}|{server.ClientId}|{server.Scope}";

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

    private static async Task ApplyAsync(OutboundAuth auth, McpServer server, CancellationToken ct = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, server.Endpoint);
        await auth.ApplyAsync(request, server, ct);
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
        protected override object? Invoke(System.Reflection.MethodInfo? targetMethod, object?[]? args)
            => throw new NotSupportedException(targetMethod?.Name);
    }

    private sealed class StubEnvironment : IWebHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Production";
        public string ApplicationName { get; set; } = "GatewayTest";
        public string WebRootPath { get; set; } = ".";
        public Microsoft.Extensions.FileProviders.IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
        public string ContentRootPath { get; set; } = ".";
        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    private sealed class CountingTokenHandler(int delayMs = 0, bool fail = false) : HttpMessageHandler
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

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{\"access_token\":\"t\",\"expires_in\":3600}",
                    System.Text.Encoding.UTF8, "application/json")
            };
        }
    }
}
