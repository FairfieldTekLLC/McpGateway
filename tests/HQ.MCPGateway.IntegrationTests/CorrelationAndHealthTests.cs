using System.Net;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Threading;
using HQ.MCPGateway.Data;
using HQ.MCPGateway.Health;
using HQ.MCPGateway.Middleware;
using HQ.MCPGateway.Models;
using HQ.MCPGateway.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace HQ.MCPGateway.IntegrationTests;

/// <summary>
///     Covers correlationId auditing / lookup and the downstream-servers readiness check.
/// </summary>
public sealed class CorrelationAndHealthTests
{
    // ---------- GatewayErrorAuditor ----------

    [Fact]
    public async Task ErrorAuditor_WritesRow_WithCurrentCorrelationId()
    {
        var options = NewOptions();
        CorrelationContext.Current = "corr-auditor-1";

        await using (var db = new GatewayDb(options))
        {
            var auditor = new GatewayErrorAuditor(db, NullLogger<GatewayErrorAuditor>.Instance);
            await auditor.RecordAsync("principal-1", "tools/call", "GATEWAY_INVALID_ARGUMENT",
                new ArgumentException("Missing tool name"));
        }

        await using var verify = new GatewayDb(options);
        var row = await verify.Audits.SingleAsync();
        Assert.Equal("corr-auditor-1", row.CorrelationId);
        Assert.Equal("GATEWAY_INVALID_ARGUMENT", row.EventCode);
        Assert.Equal("ArgumentException", row.ErrorType);
        Assert.Equal("principal-1", row.PrincipalObjectId);
        Assert.False(row.Success);
        Assert.Contains("Missing tool name", row.ContextJson);
    }

    [Fact]
    public async Task ErrorAuditor_DoesNotThrow_WhenDatabaseFails()
    {
        var db = new GatewayDb(NewOptions());
        await db.DisposeAsync();

        var auditor = new GatewayErrorAuditor(db, NullLogger<GatewayErrorAuditor>.Instance);

        // Must never replace the error already being returned to the caller.
        await auditor.RecordAsync("principal-1", "tools/list", "GATEWAY_INTERNAL_ERROR", new InvalidOperationException("x"));
    }

    // ---------- Downstream correlation id: forwarding and storage ----------

    [Fact]
    public async Task ExecuteAsync_ForwardsGatewayCorrelationId_AndStoresDownstreamId()
    {
        var (options, toolId) = await SeedToolAsync();
        CorrelationContext.Current = "gw-corr-42";
        string? forwardedHeader = null;

        var handler = new StubHttpMessageHandler(async request =>
        {
            var method = await GetMethodAsync(request);
            switch (method)
            {
                case "tools/call":
                    forwardedHeader = request.Headers.TryGetValues(CorrelationIdMiddleware.HeaderName, out var v)
                        ? v.Single()
                        : null;
                    return JsonRpc(new
                    {
                        content = new[] { new { type = "text", text = "{\"ok\":true,\"correlationId\":\"downstream-abc\"}" } }
                    });
                case "initialize":
                    return JsonRpc(new { protocolVersion = "2025-06-18" }, "corr-session-1");
                default:
                    return JsonRpc(new { ok = true });
            }
        });

        await using (var db = new GatewayDb(options))
        {
            var service = new GatewayService(db, NewClient(handler));
            await service.ExecuteAsync("principal-1", toolId, JsonDocument.Parse("{}").RootElement.Clone(),
                CancellationToken.None, user: null);
        }

        Assert.Equal("gw-corr-42", forwardedHeader);

        await using var verify = new GatewayDb(options);
        var row = await verify.Audits.SingleAsync(a => a.ToolId == toolId);
        Assert.Equal("gw-corr-42", row.CorrelationId);
        Assert.Equal("TOOLS_CALL_COMPLETED", row.EventCode);
        Assert.NotNull(row.ContextJson);
        using var ctx = JsonDocument.Parse(row.ContextJson!);
        Assert.Equal("downstream-abc", ctx.RootElement.GetProperty("downstreamCorrelationId").GetString());
    }

    [Fact]
    public async Task ExecuteAsync_LeavesContextEmpty_WhenDownstreamReportsNoCorrelationId()
    {
        var (options, toolId) = await SeedToolAsync();
        CorrelationContext.Current = "gw-corr-43";

        var handler = new StubHttpMessageHandler(async request =>
        {
            var method = await GetMethodAsync(request);
            return method == "initialize"
                ? JsonRpc(new { protocolVersion = "2025-06-18" }, "corr-session-2")
                : JsonRpc(new { ok = true });
        });

        await using (var db = new GatewayDb(options))
        {
            var service = new GatewayService(db, NewClient(handler));
            await service.ExecuteAsync("principal-1", toolId, JsonDocument.Parse("{}").RootElement.Clone(),
                CancellationToken.None, user: null);
        }

        await using var verify = new GatewayDb(options);
        var row = await verify.Audits.SingleAsync(a => a.ToolId == toolId);
        Assert.Null(row.ContextJson);
    }

    // ---------- get_log_entry lookup ----------

    [Fact]
    public async Task GetLogEntry_FindsRow_ByGatewayCorrelationId()
    {
        var options = NewOptions();
        await SeedAuditAsync(options, "principal-1", "gw-lookup-1", contextJson: null);

        var text = await GetLogEntryAsync(options, "principal-1", "gw-lookup-1");

        Assert.Contains("gw-lookup-1", text);
    }

    [Fact]
    public async Task GetLogEntry_FindsRow_ByDownstreamCorrelationId()
    {
        var options = NewOptions();
        await SeedAuditAsync(options, "principal-1", "gw-lookup-2",
            contextJson: "{\"downstreamCorrelationId\":\"82123660-aaaa-bbbb\"}");

        var text = await GetLogEntryAsync(options, "principal-1", "82123660-aaaa-bbbb");

        Assert.Contains("gw-lookup-2", text);
    }

    [Fact]
    public async Task GetLogEntry_ReturnsNotFound_ForAnotherPrincipalsEntry()
    {
        var options = NewOptions();
        await SeedAuditAsync(options, "principal-1", "gw-lookup-3",
            contextJson: "{\"downstreamCorrelationId\":\"down-3\"}");

        var ex = await Assert.ThrowsAsync<ArgumentException>(() => GetLogEntryAsync(options, "principal-2", "gw-lookup-3"));
        Assert.Contains("not found", ex.Message);

        await Assert.ThrowsAsync<ArgumentException>(() => GetLogEntryAsync(options, "principal-2", "down-3"));
    }

    [Fact]
    public async Task GetLogEntry_ReturnsNotFound_ForUnknownCorrelationId()
    {
        var options = NewOptions();
        await SeedAuditAsync(options, "principal-1", "gw-lookup-4", contextJson: null);

        await Assert.ThrowsAsync<ArgumentException>(() => GetLogEntryAsync(options, "principal-1", "does-not-exist"));
    }

    // ---------- DownstreamServersHealthCheck ----------

    [Fact]
    public async Task HealthCheck_IsHealthy_WhenNoEnabledServers()
    {
        var options = NewOptions();
        await SeedServersAsync(options, ("disabled", "https://disabled.test/mcp", false));

        var result = await RunHealthCheckAsync(options, _ => throw new InvalidOperationException("must not be probed"));

        Assert.Equal(HealthStatus.Healthy, result.Status);
    }

    [Fact]
    public async Task HealthCheck_IsHealthy_WhenServersAnswerEvenWith401()
    {
        var options = NewOptions();
        await SeedServersAsync(options,
            ("a", "https://a.test/mcp", true),
            ("b", "https://b.test/mcp", true));

        var result = await RunHealthCheckAsync(options,
            _ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized)));

        Assert.Equal(HealthStatus.Healthy, result.Status);
    }

    [Fact]
    public async Task HealthCheck_IsDegraded_AndNamesUnreachableServers()
    {
        var options = NewOptions();
        await SeedServersAsync(options,
            ("alive", "https://alive.test/mcp", true),
            ("dead", "https://dead.test/mcp", true));

        var result = await RunHealthCheckAsync(options, request =>
            request.RequestUri!.Host == "dead.test"
                ? throw new HttpRequestException("no such host")
                : Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized)));

        Assert.Equal(HealthStatus.Degraded, result.Status);
        Assert.Contains("dead", result.Description);
        Assert.DoesNotContain("alive", result.Description);
        Assert.Equal("HttpRequestException", result.Data["dead"]);
        Assert.Equal("reachable", result.Data["alive"]);
    }

    [Fact]
    public async Task HealthCheck_IsUnhealthy_WhenServerListCannotBeRead()
    {
        var db = new GatewayDb(NewOptions());
        await db.DisposeAsync();

        var check = new DownstreamServersHealthCheck(db, new StubHttpClientFactory(
            new StubHttpMessageHandler(_ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)))),
            new MemoryCache(new MemoryCacheOptions()));

        var result = await check.CheckHealthAsync(new HealthCheckContext());

        Assert.Equal(HealthStatus.Unhealthy, result.Status);
    }

    // ---------- helpers ----------

    private static DbContextOptions<GatewayDb> NewOptions() =>
        new DbContextOptionsBuilder<GatewayDb>()
            .UseInMemoryDatabase($"corr-health-{Guid.NewGuid():N}")
            .Options;

    private static async Task<HealthCheckResult> RunHealthCheckAsync(
        DbContextOptions<GatewayDb> options, Func<HttpRequestMessage, Task<HttpResponseMessage>> respond)
    {
        await using var db = new GatewayDb(options);
        var check = new DownstreamServersHealthCheck(
            db,
            new StubHttpClientFactory(new StubHttpMessageHandler(respond)),
            new MemoryCache(new MemoryCacheOptions()));
        return await check.CheckHealthAsync(new HealthCheckContext());
    }

    [Fact]
    public async Task HealthCheck_ReusesCachedResults_WithinLifetime_ForL1()
    {
        var options = NewOptions();
        await SeedServersAsync(options, ("a", "https://a.test/mcp", true));

        var probes = 0;
        await using var db = new GatewayDb(options);
        var check = new DownstreamServersHealthCheck(
            db,
            new StubHttpClientFactory(new StubHttpMessageHandler(_ =>
            {
                Interlocked.Increment(ref probes);
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized));
            })),
            new MemoryCache(new MemoryCacheOptions()));

        var first = await check.CheckHealthAsync(new HealthCheckContext());
        var second = await check.CheckHealthAsync(new HealthCheckContext());

        Assert.Equal(HealthStatus.Healthy, first.Status);
        Assert.Equal(HealthStatus.Healthy, second.Status);
        Assert.Equal(1, probes);
    }

    private static async Task SeedServersAsync(
        DbContextOptions<GatewayDb> options, params (string Name, string Endpoint, bool Enabled)[] servers)
    {
        await using var db = new GatewayDb(options);
        foreach (var s in servers)
            db.Servers.Add(new McpServer
            {
                Name = s.Name,
                Endpoint = s.Endpoint,
                Enabled = s.Enabled,
                Authentication = AuthenticationKind.None
            });
        await db.SaveChangesAsync();
    }

    private static async Task SeedAuditAsync(
        DbContextOptions<GatewayDb> options, string principal, string correlationId, string? contextJson)
    {
        await using var db = new GatewayDb(options);
        db.Audits.Add(new ExecutionAudit
        {
            PrincipalObjectId = principal,
            Success = true,
            EventCode = "TOOLS_CALL_COMPLETED",
            CorrelationId = correlationId,
            ContextJson = contextJson
        });
        await db.SaveChangesAsync();
    }

    private static async Task<string> GetLogEntryAsync(
        DbContextOptions<GatewayDb> options, string principal, string correlationId)
    {
        await using var db = new GatewayDb(options);
        var dispatcher = new McpDispatcher(null!, db, NullLogger<McpDispatcher>.Instance);

        var parameters = JsonDocument.Parse(JsonSerializer.Serialize(new
        {
            name = "get_log_entry",
            arguments = new { correlationId }
        })).RootElement.Clone();

        var user = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim("sub", principal) }, "test"));
        var result = await dispatcher.DispatchAsync(principal, parameters, user, CancellationToken.None);

        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(result));
        return doc.RootElement.GetProperty("content")[0].GetProperty("text").GetString()!;
    }

    private static async Task<(DbContextOptions<GatewayDb> Options, int ToolId)> SeedToolAsync()
    {
        var options = NewOptions();
        await using var db = new GatewayDb(options);
        var server = new McpServer
        {
            Name = "test-server",
            Endpoint = $"https://example.test/{Guid.NewGuid():N}/mcp",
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

        db.Grants.Add(new ToolGrant { McpToolId = tool.Id, PrincipalObjectId = "principal-1", Allowed = true });
        await db.SaveChangesAsync();
        return (options, tool.Id);
    }

    private static McpClient NewClient(HttpMessageHandler handler) =>
        new(new StubHttpClientFactory(handler),
            new StubOutboundAuth(),
            new JsonRpcResponseReader(),
            NullLogger<McpClient>.Instance,
            TimeSpan.FromSeconds(5));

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

    private static async Task<string> GetMethodAsync(HttpRequestMessage request)
    {
        var body = await request.Content!.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(body);
        return doc.RootElement.GetProperty("method").GetString()!;
    }

    private sealed class StubHttpClientFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler);
    }

    private sealed class StubOutboundAuth : IOutboundAuth
    {
        public Task ApplyAsync(HttpRequestMessage request, McpServer server, CancellationToken ct, ClaimsPrincipal? user = null)
            => Task.CompletedTask;
    }

    private sealed class StubHttpMessageHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> onSend) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => onSend(request);
    }
}
