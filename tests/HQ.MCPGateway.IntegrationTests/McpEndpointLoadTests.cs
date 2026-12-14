using System.Security.Claims;
using System.Text.Json;
using HQ.MCPGateway.Constants;
using HQ.MCPGateway.Contracts;
using HQ.MCPGateway.Controllers;
using HQ.MCPGateway.Data;
using HQ.MCPGateway.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace HQ.MCPGateway.IntegrationTests;

/// <summary>
///     Behavioral and load coverage for the MCP JSON-RPC endpoint (<see cref="McpController"/>).
///     Uses an in-memory database and stub registry/dispatcher so the tests stay fast and deterministic.
/// </summary>
public sealed class McpEndpointLoadTests
{
    [Fact]
    public async Task ToolsList_ReturnsResultEnvelope_ForAuthenticatedUser()
    {
        var controller = CreateController(out var db);
        await using var _ = db;

        using var doc = JsonDocument.Parse("""{"jsonrpc":"2.0","id":7,"method":"tools/list"}""");
        var result = await controller.Post(doc.RootElement.Clone(), CancellationToken.None);

        var ok = Assert.IsType<OkObjectResult>(result);
        var json = JsonSerializer.Serialize(ok.Value);
        Assert.Contains("\"result\"", json);
        Assert.Contains("\"tools\"", json);
        Assert.DoesNotContain("\"error\"", json);
    }

    [Fact]
    public async Task Notification_WithoutId_ReturnsAccepted()
    {
        var controller = CreateController(out var db);
        await using var _ = db;

        using var doc = JsonDocument.Parse("""{"jsonrpc":"2.0","method":"notifications/initialized"}""");
        var result = await controller.Post(doc.RootElement.Clone(), CancellationToken.None);

        Assert.IsType<AcceptedResult>(result);
    }

    [Fact]
    public async Task ToolsCall_WithoutParams_ReturnsInvalidParamsError()
    {
        var controller = CreateController(out var db);
        await using var _ = db;

        using var doc = JsonDocument.Parse("""{"jsonrpc":"2.0","id":3,"method":"tools/call"}""");
        var result = await controller.Post(doc.RootElement.Clone(), CancellationToken.None);

        var ok = Assert.IsType<OkObjectResult>(result);
        var json = JsonSerializer.Serialize(ok.Value);
        Assert.Contains("-32602", json);
    }

    [Fact]
    public async Task ToolsList_UnderConcurrentLoad_AllCallsSucceed()
    {
        const int callers = 200;
        var databaseName = $"mcp-load-{Guid.NewGuid():N}";

        var results = await Task.WhenAll(Enumerable.Range(0, callers).Select(async i =>
        {
            var options = new DbContextOptionsBuilder<GatewayDb>().UseInMemoryDatabase(databaseName).Options;
            await using var db = new GatewayDb(options);
            var controller = CreateController(db);

            using var doc = JsonDocument.Parse($$"""{"jsonrpc":"2.0","id":{{i}},"method":"tools/list"}""");
            return await controller.Post(doc.RootElement.Clone(), CancellationToken.None);
        }));

        Assert.Equal(callers, results.Length);
        Assert.All(results, r =>
        {
            var ok = Assert.IsType<OkObjectResult>(r);
            Assert.DoesNotContain("\"error\"", JsonSerializer.Serialize(ok.Value));
        });
    }

    private static McpController CreateController(out GatewayDb db)
    {
        var options = new DbContextOptionsBuilder<GatewayDb>()
            .UseInMemoryDatabase($"mcp-endpoint-{Guid.NewGuid():N}")
            .Options;
        db = new GatewayDb(options);
        return CreateController(db);
    }

    private static McpController CreateController(GatewayDb db)
    {
        return new McpController(
            new StubRegistry(),
            new StubDispatcher(),
            new SecurityUserService(db),
            new GatewayErrorAuditor(db, NullLogger<GatewayErrorAuditor>.Instance),
            NullLogger<McpController>.Instance)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(
                        new[] { new Claim(IdentityClaimTypes.Subject, "load-user") }, "test"))
                }
            }
        };
    }

    private sealed class StubRegistry : IMcpToolRegistry
    {
        public IReadOnlyList<McpToolDefinition> GetTools() => Array.Empty<McpToolDefinition>();
    }

    private sealed class StubDispatcher : IMcpDispatcher
    {
        public Task<object> DispatchAsync(string principal, JsonElement parameters, ClaimsPrincipal user, CancellationToken ct)
            => Task.FromResult<object>(new { });
    }
}
