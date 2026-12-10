using System.Net;
using System.Text;
using System.Text.Json;
using HQ.MCPGateway.Models;
using HQ.MCPGateway.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace HQ.MCPGateway.IntegrationTests;

public sealed class McpClientDeadlineTests
{
    [Fact]
    public async Task CallAsync_CancelsWhenResponseBodyStallsBeyondDeadline()
    {
        var handler = new StubHttpMessageHandler(async request =>
        {
            var method = await GetMethodAsync(request);

            return method switch
            {
                "initialize" => CreateJsonRpcResponse(new { protocolVersion = "2025-06-18" }, sessionId: "deadline-session"),
                "notifications/initialized" => new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("{}", Encoding.UTF8, "application/json")
                },
                "ping" => CreateStallingSseResponse(),
                _ => throw new InvalidOperationException($"Unexpected method: {method}")
            };
        });

        var client = CreateClient(handler, TimeSpan.FromMilliseconds(150));

        var server = new McpServer
        {
            Id = 401,
            Name = "deadline-test",
            Endpoint = "https://example.test/mcp",
            Enabled = true,
            Authentication = AuthenticationKind.None
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            client.CallAsync(server, "ping", parameters: null, CancellationToken.None));
    }

    private static McpClient CreateClient(HttpMessageHandler handler, TimeSpan deadline)
    {
        return new McpClient(
            new StubHttpClientFactory(handler),
            new StubOutboundAuth(),
            new JsonRpcResponseReader(),
            NullLogger<McpClient>.Instance,
            deadline);
    }

    private static HttpResponseMessage CreateJsonRpcResponse(object result, string? sessionId = null)
    {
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

    private static HttpResponseMessage CreateStallingSseResponse()
    {
        var stream = new NeverCompletesStream();
        var content = new StreamContent(stream);
        content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("text/event-stream");

        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = content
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

    private sealed class NeverCompletesStream : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return 0;
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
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
