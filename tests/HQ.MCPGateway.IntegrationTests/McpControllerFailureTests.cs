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

public sealed class McpControllerFailureTests
{
    [Fact]
    public async Task Post_ReturnsJsonRpcError_WhenUserUpsertFails()
    {
        var options = new DbContextOptionsBuilder<GatewayDb>()
            .UseInMemoryDatabase($"mcp-ctrl-{Guid.NewGuid():N}")
            .Options;

        // A disposed context makes the user upsert throw, simulating a DB timeout/deadlock under load.
        var db = new GatewayDb(options);
        await db.DisposeAsync();

        var controller = new McpController(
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
                        new[] { new Claim(IdentityClaimTypes.Subject, "user-1") }, "test"))
                }
            }
        };

        using var doc = JsonDocument.Parse("""{"jsonrpc":"2.0","id":1,"method":"tools/list"}""");

        // Expected: a JSON-RPC error envelope (HTTP 200). Actual today: the exception escapes -> HTTP 500.
        var result = await controller.Post(doc.RootElement.Clone(), CancellationToken.None);

        Assert.IsType<OkObjectResult>(result);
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
