using System.Net;
using System.Text;
using System.Text.Json;
using HQ.MCPGateway.Models;
using HQ.MCPGateway.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace HQ.MCPGateway.IntegrationTests;

public sealed class McpClientRetryTests
{
    [Fact]
    public async Task CallAsync_DoesNotRetry_ToolsCall_OnSessionNotFound()
    {
        var initializeCount = 0;
        var pingCount = 0;
        var toolsCallCount = 0;

        var handler = new StubHttpMessageHandler(async request =>
        {
            var method = await GetMethodAsync(request);

            return method switch
            {
                "initialize" => CreateJsonRpcResponse(new { protocolVersion = "2025-06-18" }, sessionId: "session-a", onSend: () => initializeCount++),
                "notifications/initialized" => CreateNoContentSuccess(),
                "ping" => CreateJsonRpcResponse(new { ok = true }, onSend: () => pingCount++),
                "tools/call" => CreateStatus(HttpStatusCode.NotFound, "stale session", onSend: () => toolsCallCount++),
                _ => throw new InvalidOperationException($"Unexpected method: {method}")
            };
        });

        var client = CreateClient(handler);

        var server = new McpServer
        {
            Id = 101,
            Name = "test",
            Endpoint = "https://example.test/mcp",
            Enabled = true,
            Authentication = AuthenticationKind.None
        };

        // Warm up session so the next call reuses it.
        await client.CallAsync(server, "ping", parameters: null, CancellationToken.None);

        var ex = await Assert.ThrowsAsync<HttpRequestException>(() =>
            client.CallAsync(server, "tools/call", new { name = "write" }, CancellationToken.None));

        Assert.Equal(HttpStatusCode.NotFound, ex.StatusCode);
        Assert.Equal(1, toolsCallCount);
        Assert.Equal(1, initializeCount);
        Assert.Equal(1, pingCount);
    }

    [Fact]
    public async Task CallAsync_Retries_NonToolsCall_OnSessionNotFound_WhenSessionWasReused()
    {
        var initializeCount = 0;
        var pingCount = 0;

        var handler = new StubHttpMessageHandler(async request =>
        {
            var method = await GetMethodAsync(request);

            return method switch
            {
                "initialize" => CreateJsonRpcResponse(
                    new { protocolVersion = "2025-06-18" },
                    sessionId: initializeCount == 0 ? "session-a" : "session-b",
                    onSend: () => initializeCount++),

                "notifications/initialized" => CreateNoContentSuccess(),

                "ping" => pingCount switch
                {
                    0 => CreateJsonRpcResponse(new { ok = true }, onSend: () => pingCount++),
                    1 => CreateStatus(HttpStatusCode.NotFound, "stale session", onSend: () => pingCount++),
                    2 => CreateJsonRpcResponse(new { ok = true }, onSend: () => pingCount++),
                    _ => throw new InvalidOperationException("Unexpected extra ping")
                },

                _ => throw new InvalidOperationException($"Unexpected method: {method}")
            };
        });

        var client = CreateClient(handler);

        var server = new McpServer
        {
            Id = 202,
            Name = "test",
            Endpoint = "https://example.test/mcp",
            Enabled = true,
            Authentication = AuthenticationKind.None
        };

        // Warm up first session.
        await client.CallAsync(server, "ping", parameters: null, CancellationToken.None);

        // Second ping first fails with 404 on reused session, then should reinitialize and succeed.
        var result = await client.CallAsync(server, "ping", parameters: null, CancellationToken.None);

        Assert.True(result.GetProperty("ok").GetBoolean());
        Assert.Equal(2, initializeCount);
        Assert.Equal(3, pingCount);
    }

    [Fact]
    public async Task CallAsync_ConcurrentFirstUse_InitializesSessionOncePerKey()
    {
        var initializeCount = 0;
        var initializedNotificationCount = 0;
        var pingCount = 0;

        var handler = new StubHttpMessageHandler(async request =>
        {
            var method = await GetMethodAsync(request);

            return method switch
            {
                "initialize" => CreateJsonRpcResponse(
                    new { protocolVersion = "2025-06-18" },
                    sessionId: "session-concurrent",
                    onSend: () =>
                    {
                        Interlocked.Increment(ref initializeCount);
                        Thread.Sleep(40);
                    }),

                "notifications/initialized" => CreateNoContentSuccess(
                    onSend: () => Interlocked.Increment(ref initializedNotificationCount)),

                "ping" => CreateJsonRpcResponse(
                    new { ok = true },
                    onSend: () => Interlocked.Increment(ref pingCount)),

                _ => throw new InvalidOperationException($"Unexpected method: {method}")
            };
        });

        var client = CreateClient(handler);

        var server = new McpServer
        {
            Id = 303,
            Name = "test",
            Endpoint = "https://example.test/mcp",
            Enabled = true,
            Authentication = AuthenticationKind.None
        };

        var t1 = client.CallAsync(server, "ping", parameters: null, CancellationToken.None);
        var t2 = client.CallAsync(server, "ping", parameters: null, CancellationToken.None);

        var results = await Task.WhenAll(t1, t2);

        Assert.All(results, r => Assert.True(r.GetProperty("ok").GetBoolean()));
        Assert.Equal(1, initializeCount);
        Assert.Equal(1, initializedNotificationCount);
        Assert.Equal(2, pingCount);
    }

    private static McpClient CreateClient(HttpMessageHandler handler)
    {
        return new McpClient(
            new StubHttpClientFactory(handler),
            new StubOutboundAuth(),
            new JsonRpcResponseReader(),
            NullLogger<McpClient>.Instance);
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

    private static HttpResponseMessage CreateNoContentSuccess(Action? onSend = null)
    {
        onSend?.Invoke();
        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("{}", Encoding.UTF8, "application/json")
        };
    }

    private static HttpResponseMessage CreateStatus(HttpStatusCode statusCode, string body, Action? onSend = null)
    {
        onSend?.Invoke();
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

    private sealed class StubHttpMessageHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> onSend) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => onSend(request);
    }
}
