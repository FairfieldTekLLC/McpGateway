using System.Net;
using System.Text;
using System.Text.Json;
using HQ.MCPGateway.Data;
using HQ.MCPGateway.Models;
using HQ.MCPGateway.Services;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace HQ.MCPGateway.IntegrationTests;

// Runs the idempotency unique-index path against real SQL Server.
// Set HQ_TEST_SQLSERVER to a SQL Server connection string (without Initial Catalog requirements).
// When the variable is not set, each test returns early without asserting.
public sealed class GatewayServiceSqlIdempotencyTests
{
    private const string ConnectionStringVariable = "HQ_TEST_SQLSERVER";
    private const string Principal = "principal-sql-1";

    [Fact]
    public async Task ExecuteAsync_ReplaysCompletedResult_FromSqlServer_WithoutDownstreamCall()
    {
        await using var database = await TestDatabase.CreateAsync();
        if (database is null) return;

        int toolId;
        await using (var seedDb = new GatewayDb(database.Options))
        {
            toolId = await SeedToolAsync(seedDb);
            seedDb.Audits.Add(new ExecutionAudit
            {
                PrincipalObjectId = Principal,
                ToolId = toolId,
                Success = true,
                EventCode = "TOOLS_CALL_COMPLETED",
                OccurredAt = DateTimeOffset.UtcNow,
                IdempotencyKey = "completed-key",
                ResultJson = "{\"ok\":true}"
            });
            await seedDb.SaveChangesAsync();
        }

        var downstreamCalls = 0;
        await using var serviceDb = new GatewayDb(database.Options);
        var service = CreateService(serviceDb, () => downstreamCalls++);

        var result = await service.ExecuteAsync(Principal, toolId, Empty(), CancellationToken.None, null, "completed-key");

        Assert.True(result.GetProperty("ok").GetBoolean());
        Assert.Equal(0, downstreamCalls);
    }

    [Fact]
    public async Task ExecuteAsync_Rejects_WhenSameKeyIsInFlight_OnSqlServer()
    {
        await using var database = await TestDatabase.CreateAsync();
        if (database is null) return;

        int toolId;
        await using (var seedDb = new GatewayDb(database.Options))
        {
            toolId = await SeedToolAsync(seedDb);
            seedDb.Audits.Add(new ExecutionAudit
            {
                PrincipalObjectId = Principal,
                ToolId = toolId,
                Success = false,
                EventCode = "TOOLS_CALL_STARTED",
                OccurredAt = DateTimeOffset.UtcNow,
                IdempotencyKey = "inflight-key"
            });
            await seedDb.SaveChangesAsync();
        }

        var downstreamCalls = 0;
        await using var serviceDb = new GatewayDb(database.Options);
        var service = CreateService(serviceDb, () => downstreamCalls++);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.ExecuteAsync(Principal, toolId, Empty(), CancellationToken.None, null, "inflight-key"));

        Assert.Equal(0, downstreamCalls);
    }

    [Fact]
    public async Task ExecuteAsync_ConcurrentFirstCallsWithSameKey_InvokeDownstreamOnce()
    {
        await using var database = await TestDatabase.CreateAsync();
        if (database is null) return;

        int toolId;
        await using (var seedDb = new GatewayDb(database.Options))
        {
            toolId = await SeedToolAsync(seedDb);
        }

        var downstreamCalls = 0;

        async Task<(bool Ok, string? Error)> RunAsync()
        {
            await using var db = new GatewayDb(database.Options);
            var service = CreateService(db, () => Interlocked.Increment(ref downstreamCalls));
            try
            {
                await service.ExecuteAsync(Principal, toolId, Empty(), CancellationToken.None, null, "race-key");
                return (true, null);
            }
            catch (InvalidOperationException ex)
            {
                return (false, ex.Message);
            }
        }

        var outcomes = await Task.WhenAll(RunAsync(), RunAsync());

        Assert.Equal(1, downstreamCalls);
        Assert.Contains(outcomes, o => o.Ok);
    }

    private static async Task<int> SeedToolAsync(GatewayDb db)
    {
        var server = new McpServer
        {
            Name = "sql-test-server",
            Endpoint = "https://example.test/mcp",
            Enabled = true,
            Authentication = AuthenticationKind.None
        };
        var tool = new McpTool
        {
            Server = server,
            Name = "write",
            Description = "test",
            InputSchemaJson = "{}",
            Enabled = true
        };
        db.Tools.Add(tool);
        await db.SaveChangesAsync();

        db.Grants.Add(new ToolGrant { McpToolId = tool.Id, PrincipalObjectId = Principal, Allowed = true });
        await db.SaveChangesAsync();
        return tool.Id;
    }

    private static GatewayService CreateService(GatewayDb db, Action onToolCall)
    {
        var handler = new StubHttpMessageHandler(async request =>
        {
            using var doc = JsonDocument.Parse(await request.Content!.ReadAsStringAsync());
            var method = doc.RootElement.GetProperty("method").GetString();
            return method switch
            {
                "initialize" => JsonRpc(new { protocolVersion = "2025-06-18" }, "sql-session"),
                "notifications/initialized" => JsonRpc(new { ok = true }),
                "tools/call" => ToolCall(onToolCall),
                _ => throw new InvalidOperationException($"Unexpected method: {method}")
            };
        });

        return new GatewayService(
            db,
            new McpClient(
                new SqlTestHttpClientFactory(handler),
                new SqlTestOutboundAuth(),
                new JsonRpcResponseReader(),
                NullLogger<McpClient>.Instance,
                TimeSpan.FromSeconds(5)));
    }

    private static HttpResponseMessage ToolCall(Action onToolCall)
    {
        onToolCall();
        return JsonRpc(new { ok = true });
    }

    private static HttpResponseMessage JsonRpc(object result, string? sessionId = null)
    {
        var json = JsonSerializer.Serialize(new { jsonrpc = "2.0", id = "1", result });
        var response = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };
        if (!string.IsNullOrWhiteSpace(sessionId))
            response.Headers.TryAddWithoutValidation("Mcp-Session-Id", sessionId);
        return response;
    }

    private static JsonElement Empty() => JsonDocument.Parse("{}").RootElement.Clone();

    private sealed class StubHttpMessageHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> onSend) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => onSend(request);
    }

    private sealed class SqlTestHttpClientFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler)
        {
            BaseAddress = new Uri("https://example.test/")
        };
    }

    private sealed class SqlTestOutboundAuth : IOutboundAuth
    {
        public Task ApplyAsync(HttpRequestMessage request, McpServer server, CancellationToken ct,
            System.Security.Claims.ClaimsPrincipal? user = null) => Task.CompletedTask;
    }

    /// <summary>Creates a fresh SQL Server database migrated with the gateway schema.</summary>
    private sealed class TestDatabase : IAsyncDisposable
    {
        private readonly string _connectionString;

        private TestDatabase(string connectionString, DbContextOptions<GatewayDb> options)
        {
            _connectionString = connectionString;
            Options = options;
        }

        public DbContextOptions<GatewayDb> Options { get; }

        public static async Task<TestDatabase?> CreateAsync()
        {
            var baseConnection = Environment.GetEnvironmentVariable(ConnectionStringVariable);
            if (string.IsNullOrWhiteSpace(baseConnection)) return null;

            var builder = new SqlConnectionStringBuilder(baseConnection)
            {
                InitialCatalog = $"HQ_GatewayIdempotency_{Guid.NewGuid():N}"
            };
            var connectionString = builder.ConnectionString;

            var options = new DbContextOptionsBuilder<GatewayDb>()
                .UseSqlServer(connectionString)
                .Options;

            await using (var migrateDb = new GatewayDb(options))
            {
                await migrateDb.Database.MigrateAsync();
            }

            return new TestDatabase(connectionString, options);
        }

        public async ValueTask DisposeAsync()
        {
            await using var db = new GatewayDb(Options);
            await db.Database.EnsureDeletedAsync();
        }
    }
}
