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
/// Covers H-2: typed <see cref="GatewayPolicyException"/> rejections must map to explicit JSON-RPC
/// error codes (-32003 access denied, -32004 idempotency conflict) inside an HTTP 200 envelope,
/// instead of surfacing as internal errors.
/// </summary>
public sealed class McpControllerPolicyErrorTests
{
    [Theory]
    [InlineData(GatewayPolicyKind.AccessDenied, -32003, "permission_denied")]
    [InlineData(GatewayPolicyKind.IdempotencyConflict, -32004, "idempotency_conflict")]
    public async Task ToolsCall_MapsPolicyRejection_ToExplicitJsonRpcCode(
        GatewayPolicyKind kind, int expectedCode, string expectedKind)
    {
        var options = new DbContextOptionsBuilder<GatewayDb>()
            .UseInMemoryDatabase($"mcp-policy-{Guid.NewGuid():N}")
            .Options;

        await using var db = new GatewayDb(options);

        var controller = CreateController(db, new ThrowingDispatcher(kind));

        using var doc = JsonDocument.Parse("""{"jsonrpc":"2.0","id":7,"method":"tools/call","params":{"name":"x"}}""");

        var result = await controller.Post(doc.RootElement.Clone(), CancellationToken.None);

        var ok = Assert.IsType<OkObjectResult>(result);
        var response = JsonSerializer.Deserialize<JsonElement>(JsonSerializer.Serialize(ok.Value));

        var error = response.GetProperty("error");
        Assert.Equal(expectedCode, error.GetProperty("code").GetInt32());
        Assert.Equal(expectedKind, error.GetProperty("data").GetProperty("kind").GetString());
        Assert.False(string.IsNullOrWhiteSpace(error.GetProperty("data").GetProperty("correlationId").GetString()));
        Assert.Equal(7, response.GetProperty("id").GetInt32());
    }

    private static McpController CreateController(GatewayDb db, IMcpDispatcher dispatcher)
    {
        return new McpController(
            new StubRegistry(),
            dispatcher,
            new SecurityUserService(db),
            new GatewayErrorAuditor(db, NullLogger<GatewayErrorAuditor>.Instance),
            NullLogger<McpController>.Instance)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(
                        new[] { new Claim(IdentityClaimTypes.Subject, "user-h2") }, "test"))
                }
            }
        };
    }

    private sealed class StubRegistry : IMcpToolRegistry
    {
        public IReadOnlyList<McpToolDefinition> GetTools() => Array.Empty<McpToolDefinition>();
    }

    private sealed class ThrowingDispatcher(GatewayPolicyKind kind) : IMcpDispatcher
    {
        public Task<object> DispatchAsync(string principal, JsonElement parameters, ClaimsPrincipal user, CancellationToken ct)
            => throw new GatewayPolicyException(kind, "policy rejection for test");
    }
}
