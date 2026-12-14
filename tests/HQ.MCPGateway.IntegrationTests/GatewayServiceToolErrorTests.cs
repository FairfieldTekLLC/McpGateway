using System.Text;
using System.Text.Json;
using HQ.MCPGateway.Data;
using HQ.MCPGateway.Models;
using HQ.MCPGateway.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace HQ.MCPGateway.IntegrationTests;

public sealed class GatewayServiceToolErrorTests
{
    [Fact]
    public async Task ExecuteAsync_AuditsToolError_AsFailure_AndReleasesKey()
    {
        var databaseName = $"gateway-tool-error-{Guid.NewGuid():N}";
        var options = new DbContextOptionsBuilder<GatewayDb>()
            .UseInMemoryDatabase(databaseName)
            .Options;

        int toolId;
        await using (var seedDb = new GatewayDb(options))
        {
            var server = new McpServer
            {
                Name = "error-server",
                Endpoint = "https://example.test/mcp",
                Enabled = true,
                Authentication = AuthenticationKind.None
            };
            var tool = new McpTool
            {
                Server = server,
                Name = "ocr_image",
                Description = "test",
                InputSchemaJson = "{}",
                Enabled = true
            };
            seedDb.Tools.Add(tool);
            await seedDb.SaveChangesAsync();
            seedDb.Grants.Add(new ToolGrant { McpToolId = tool.Id, PrincipalObjectId = "principal-1", Allowed = true });
            await seedDb.SaveChangesAsync();
            toolId = tool.Id;
        }

        await using var serviceDb = new GatewayDb(options);
        var toolCalls = 0;
        var handler = new StubHttpMessageHandler(async request =>
        {
            var method = await GetMethodAsync(request);
            return method switch
            {
                "initialize" => CreateJsonRpcResponse(new { protocolVersion = "2025-06-18" }, sessionId: "tool-error-session"),
                "notifications/initialized" => CreateJsonRpcResponse(new { ok = true }),
                "tools/call" => CreateToolCallResponse(++toolCalls),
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

        const string key = "same-key";
        var args = JsonDocument.Parse("{}").RootElement.Clone();

        var first = await service.ExecuteAsync(
            principal: "principal-1",
            toolId: toolId,
            args: args,
            ct: CancellationToken.None,
            user: null,
            idempotencyKey: key);
        Assert.True(first.GetProperty("isError").GetBoolean());

        await using var verifyDb = new GatewayDb(options);
        var row = await verifyDb.Audits.SingleAsync(a => a.PrincipalObjectId == "principal-1" && a.ToolId == toolId);
        Assert.False(row.Success);
        Assert.Equal("TOOLS_CALL_FAILED", row.EventCode);
        Assert.Equal("DOWNSTREAM_TOOL_ERROR", row.ErrorCode);
        Assert.Null(row.IdempotencyKey);

        // The key was released, so the same key runs the tool again rather than replaying the error.
        await service.ExecuteAsync(
            principal: "principal-1",
            toolId: toolId,
            args: args,
            ct: CancellationToken.None,
            user: null,
            idempotencyKey: key);
        Assert.Equal(2, toolCalls);
    }

    private static HttpResponseMessage CreateToolCallResponse(int call)
    {
        var body = JsonSerializer.Serialize(new
        {
            jsonrpc = "2.0",
            id = 1,
            result = new { isError = true, content = new[] { new { type = "text", text = $"image file is truncated ({call})" } } }
        });
        return new HttpResponseMessage(System.Net.HttpStatusCode.OK)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        };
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
        var response = new HttpResponseMessage(System.Net.HttpStatusCode.OK)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };
        if (sessionId is not null)
            response.Headers.Add("Mcp-Session-Id", sessionId);
        return response;
    }

    private sealed class StubHttpMessageHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> onSend) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => onSend(request);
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
}
