using System.Net;
using System.Text;
using System.Text.Json;
using HQ.MCPGateway.Data;
using HQ.MCPGateway.Models;
using HQ.MCPGateway.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace HQ.MCPGateway.IntegrationTests;

public sealed class GatewayServiceAuditTests
{
    [Fact]
    public async Task ExecuteAsync_ReturnsSuccess_WhenCompletionAuditSaveFails()
    {
        var databaseName = $"gateway-audit-{Guid.NewGuid():N}";
        var options = new DbContextOptionsBuilder<GatewayDb>()
            .UseInMemoryDatabase(databaseName)
            .Options;

        int toolId;

        await using (var seedDb = new GatewayDb(options))
        {
            var server = new McpServer
            {
                Name = "test-server",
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

            seedDb.Tools.Add(tool);
            await seedDb.SaveChangesAsync();

            seedDb.Grants.Add(new ToolGrant
            {
                McpToolId = tool.Id,
                PrincipalObjectId = "principal-1",
                Allowed = true
            });

            await seedDb.SaveChangesAsync();
            toolId = tool.Id;
        }

        await using var serviceDb = new GatewayDb(options);

        var handler = new StubHttpMessageHandler(async request =>
        {
            var method = await GetMethodAsync(request);

            return method switch
            {
                "initialize" => CreateJsonRpcResponse(new { protocolVersion = "2025-06-18" }, sessionId: "audit-session"),
                "notifications/initialized" => CreateJsonRpcResponse(new { ok = true }),
                "tools/call" => CreateJsonRpcResponse(new { ok = true }, onSend: () => serviceDb.Dispose()),
                _ => throw new InvalidOperationException($"Unexpected method: {method}")
            };
        });

        var service = new GatewayService(
            serviceDb,
            new McpClient(
                new StubHttpClientFactory(handler),
                new StubOutboundAuth(),
                new JsonRpcResponseReader(),
                NullLogger<McpClient>.Instance,
                TimeSpan.FromSeconds(5)));

        var result = await service.ExecuteAsync(
            principal: "principal-1",
            toolId: toolId,
            args: JsonDocument.Parse("{}").RootElement.Clone(),
            ct: CancellationToken.None,
            user: null);

        Assert.True(result.GetProperty("ok").GetBoolean());

        await using var verifyDb = new GatewayDb(options);
        var auditRows = await verifyDb.Audits.Where(a => a.PrincipalObjectId == "principal-1" && a.ToolId == toolId).ToListAsync();

        Assert.Single(auditRows);
        Assert.Equal("TOOLS_CALL_STARTED", auditRows[0].EventCode);
    }

    [Fact]
    public async Task ExecuteAsync_ReplaysStoredResult_WhenSameIdempotencyKeyIsReused()
    {
        var (options, toolId) = await SeedAsync();
        var toolCalls = 0;

        var first = await ExecuteWithKeyAsync(options, toolId, "key-1", () => toolCalls++);
        var second = await ExecuteWithKeyAsync(options, toolId, "key-1", () => toolCalls++);

        Assert.Equal(1, toolCalls);
        Assert.Equal(first.GetRawText(), second.GetRawText());
    }

    [Fact]
    public async Task ExecuteAsync_ExecutesAgain_WhenIdempotencyKeyDiffers()
    {
        var (options, toolId) = await SeedAsync();
        var toolCalls = 0;

        await ExecuteWithKeyAsync(options, toolId, "key-1", () => toolCalls++);
        await ExecuteWithKeyAsync(options, toolId, "key-2", () => toolCalls++);

        Assert.Equal(2, toolCalls);
    }

    [Fact]
    public async Task ExecuteAsync_ExecutesEveryTime_WhenNoIdempotencyKeyIsSupplied()
    {
        var (options, toolId) = await SeedAsync();
        var toolCalls = 0;

        await ExecuteWithKeyAsync(options, toolId, null, () => toolCalls++);
        await ExecuteWithKeyAsync(options, toolId, null, () => toolCalls++);

        Assert.Equal(2, toolCalls);
    }

    [Fact]
    public async Task ExecuteAsync_DoesNotRunToolAgain_WhenOutcomeOfSameKeyIsUnknown()
    {
        var (options, toolId) = await SeedAsync();
        var toolCalls = 0;

        // The downstream server runs the tool, then the response is lost.
        await Assert.ThrowsAsync<TaskCanceledException>(() =>
            ExecuteWithKeyAsync(options, toolId, "key-1", () =>
            {
                toolCalls++;
                throw new TaskCanceledException("response lost");
            }));

        var retry = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            ExecuteWithKeyAsync(options, toolId, "key-1", () => toolCalls++));

        Assert.Equal(1, toolCalls);
        Assert.Contains("unknown", retry.Message);

        await using var verifyDb = new GatewayDb(options);
        var row = await verifyDb.Audits.SingleAsync(a => a.ToolId == toolId);
        Assert.Equal("TOOLS_CALL_IN_DOUBT", row.EventCode);
        Assert.Equal("key-1", row.IdempotencyKey);
    }

    [Fact]
    public async Task ExecuteAsync_AllowsRetryWithSameKey_WhenDownstreamRejectsTheCall()
    {
        var (options, toolId) = await SeedAsync();
        var toolCalls = 0;

        // An explicit 4xx is a definitive failure: the tool did not run.
        await Assert.ThrowsAsync<HttpRequestException>(() =>
            ExecuteWithKeyAsync(options, toolId, "key-1", () =>
            {
                toolCalls++;
                throw new HttpRequestException("rejected", null, HttpStatusCode.BadRequest);
            }));

        var result = await ExecuteWithKeyAsync(options, toolId, "key-1", () => toolCalls++);

        Assert.Equal(2, toolCalls);
        Assert.True(result.GetProperty("ok").GetBoolean());
    }

    private static async Task<(DbContextOptions<GatewayDb> Options, int ToolId)> SeedAsync()
    {
        var options = new DbContextOptionsBuilder<GatewayDb>()
            .UseInMemoryDatabase($"gateway-idem-{Guid.NewGuid():N}")
            .Options;

        await using var seedDb = new GatewayDb(options);
        var server = new McpServer
        {
            Name = "test-server",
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
        seedDb.Tools.Add(tool);
        await seedDb.SaveChangesAsync();

        seedDb.Grants.Add(new ToolGrant { McpToolId = tool.Id, PrincipalObjectId = "principal-1", Allowed = true });
        await seedDb.SaveChangesAsync();
        return (options, tool.Id);
    }

    private static async Task<JsonElement> ExecuteWithKeyAsync(
        DbContextOptions<GatewayDb> options, int toolId, string? key, Action onToolCall)
    {
        await using var serviceDb = new GatewayDb(options);

        var handler = new StubHttpMessageHandler(async request =>
        {
            var method = await GetMethodAsync(request);
            return method switch
            {
                "initialize" => CreateJsonRpcResponse(new { protocolVersion = "2025-06-18" }, sessionId: "idem-session"),
                "notifications/initialized" => CreateJsonRpcResponse(new { ok = true }),
                "tools/call" => CreateJsonRpcResponse(new { ok = true }, onSend: onToolCall),
                _ => throw new InvalidOperationException($"Unexpected method: {method}")
            };
        });

        var service = new GatewayService(
            serviceDb,
            new McpClient(
                new StubHttpClientFactory(handler),
                new StubOutboundAuth(),
                new JsonRpcResponseReader(),
                NullLogger<McpClient>.Instance,
                TimeSpan.FromSeconds(5)));

        return await service.ExecuteAsync(
            principal: "principal-1",
            toolId: toolId,
            args: JsonDocument.Parse("{}").RootElement.Clone(),
            ct: CancellationToken.None,
            user: null,
            idempotencyKey: key);
    }

    private static HttpResponseMessage CreateJsonRpcResponse(object result, string? sessionId = null, Action? onSend = null)
    {
        onSend?.Invoke();

        var json = JsonSerializer.Serialize(new
        {
            jsonrpc = "2.0",
            id = "1",
            result
        });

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

    private sealed class StubHttpMessageHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> onSend) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => onSend(request);
    }
}
