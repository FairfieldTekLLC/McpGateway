using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using HQ.MCPGateway.Data;
using HQ.MCPGateway.Models;
using HQ.MCPGateway.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using Xunit.Abstractions;

namespace HQ.MCPGateway.IntegrationTests;

/// <summary>
/// Measures whether concurrent <c>execute_tool</c> calls to one downstream server overlap, or are serialized
/// somewhere in the gateway. Each downstream call holds for a fixed delay, so if calls were serialized the total
/// time would be roughly callers × delay. Overlap shows up as total time close to a single delay.
/// </summary>
public sealed class GatewayDispatchConcurrencyTests(ITestOutputHelper output)
{
    private const int Callers = 20;
    private static readonly TimeSpan DownstreamDelay = TimeSpan.FromMilliseconds(200);

    [Fact]
    public async Task ExecuteTool_ConcurrentCalls_OverlapInDownstream_AndAllAudited()
    {
        var databaseName = $"dispatch-concurrency-{Guid.NewGuid():N}";
        var options = new DbContextOptionsBuilder<GatewayDb>().UseInMemoryDatabase(databaseName).Options;

        int toolId;
        await using (var seedDb = new GatewayDb(options))
        {
            var server = new McpServer
            {
                Name = "load-server",
                Endpoint = "https://load.test/mcp",
                Enabled = true,
                Authentication = AuthenticationKind.None
            };
            var tool = new McpTool
            {
                Server = server,
                Name = "echo",
                Description = "test",
                InputSchemaJson = "{}",
                Enabled = true
            };
            seedDb.Tools.Add(tool);
            await seedDb.SaveChangesAsync();
            for (var i = 0; i < Callers; i++)
                seedDb.Grants.Add(new ToolGrant { McpToolId = tool.Id, PrincipalObjectId = $"principal-{i}", Allowed = true });
            await seedDb.SaveChangesAsync();
            toolId = tool.Id;
        }

        var inFlight = 0;
        var peakInFlight = 0;
        var handler = new LoadHandler(async request =>
        {
            var method = await GetMethodAsync(request);
            switch (method)
            {
                case "initialize":
                    return CreateJsonRpcResponse(new { protocolVersion = "2025-06-18" }, sessionId: "load-session");
                case "notifications/initialized":
                    return CreateJsonRpcResponse(new { ok = true });
                case "tools/call":
                    var now = Interlocked.Increment(ref inFlight);
                    InterlockedMax(ref peakInFlight, now);
                    try
                    {
                        await Task.Delay(DownstreamDelay);
                        return CreateJsonRpcResponse(new { content = new[] { new { type = "text", text = "ok" } } });
                    }
                    finally
                    {
                        Interlocked.Decrement(ref inFlight);
                    }
                default:
                    throw new InvalidOperationException($"Unexpected method: {method}");
            }
        });

        var clientFactory = new LoadHttpClientFactory(handler);
        var mcpClient = new McpClient(clientFactory, new StubOutboundAuth(), new JsonRpcResponseReader(),
            NullLogger<McpClient>.Instance, TimeSpan.FromSeconds(10));

        var args = JsonDocument.Parse("{}").RootElement.Clone();
        var stopwatch = Stopwatch.StartNew();

        var results = await Task.WhenAll(Enumerable.Range(0, Callers).Select(async i =>
        {
            await using var db = new GatewayDb(options);
            var service = new GatewayService(db, mcpClient);
            return await service.ExecuteAsync(
                principal: $"principal-{i}",
                toolId: toolId,
                args: args,
                ct: CancellationToken.None,
                user: null,
                idempotencyKey: null);
        }));
        stopwatch.Stop();

        output.WriteLine($"callers={Callers} delayMs={DownstreamDelay.TotalMilliseconds} " +
                         $"totalMs={stopwatch.ElapsedMilliseconds} peakInFlight={peakInFlight}");

        Assert.Equal(Callers, results.Length);
        Assert.All(results, r => Assert.False(r.TryGetProperty("isError", out var e) && e.GetBoolean()));

        await using var verifyDb = new GatewayDb(options);
        Assert.Equal(Callers, await verifyDb.Audits.CountAsync(a => a.ToolId == toolId && a.Success));

        // Serialized execution would take about Callers × delay. Require clear overlap to avoid flakiness.
        Assert.True(peakInFlight > 1, $"Downstream calls never overlapped (peak in-flight = {peakInFlight}).");
    }

    private static void InterlockedMax(ref int target, int value)
    {
        int current;
        do
        {
            current = Volatile.Read(ref target);
            if (value <= current) return;
        } while (Interlocked.CompareExchange(ref target, value, current) != current);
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

    private static HttpResponseMessage CreateJsonRpcResponse(object result, string? sessionId = null)
    {
        var json = JsonSerializer.Serialize(new { jsonrpc = "2.0", id = "1", result });
        var response = new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };
        if (sessionId is not null)
            response.Headers.Add("Mcp-Session-Id", sessionId);
        return response;
    }

    private sealed class LoadHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> onSend) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            onSend(request);
    }

    private sealed class LoadHttpClientFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private sealed class StubOutboundAuth : IOutboundAuth
    {
        public Task ApplyAsync(HttpRequestMessage request, McpServer server, CancellationToken ct, System.Security.Claims.ClaimsPrincipal? user = null)
            => Task.CompletedTask;
    }
}
