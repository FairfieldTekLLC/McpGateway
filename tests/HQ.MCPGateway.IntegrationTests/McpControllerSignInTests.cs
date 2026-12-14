using System.Security.Claims;
using System.Text.Json;
using HQ.MCPGateway.Constants;
using HQ.MCPGateway.Contracts;
using HQ.MCPGateway.Controllers;
using HQ.MCPGateway.Data;
using HQ.MCPGateway.Middleware;
using HQ.MCPGateway.Models;
using HQ.MCPGateway.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Identity.Client;
using Microsoft.Identity.Web;
using Xunit;

namespace HQ.MCPGateway.IntegrationTests;

public sealed class McpControllerSignInTests
{
    private const string TestCorrelationId = "signin-test-correlation-id";

    [Fact]
    public async Task Post_ReturnsSignInError_WithCorrelationIdAndErrorType()
    {
        var options = new DbContextOptionsBuilder<GatewayDb>()
            .UseInMemoryDatabase($"mcp-signin-{Guid.NewGuid():N}")
            .Options;

        await using var db = new GatewayDb(options);
        var controller = CreateController(db, new SignInRequiredDispatcher());

        using var doc = JsonDocument.Parse("""{"jsonrpc":"2.0","id":7,"method":"tools/call","params":{"name":"x"}}""");
        var result = await controller.Post(doc.RootElement.Clone(), CancellationToken.None);

        var ok = Assert.IsType<OkObjectResult>(result);
        var json = JsonSerializer.SerializeToElement(ok.Value);
        var error = json.GetProperty("error");

        Assert.Equal(-32001, error.GetProperty("code").GetInt32());
        Assert.Contains("Sign-in required", error.GetProperty("message").GetString());

        var data = error.GetProperty("data");
        Assert.Equal("sign_in_required", data.GetProperty("kind").GetString());
        Assert.Equal(nameof(MicrosoftIdentityWebChallengeUserException), data.GetProperty("errorType").GetString());
        Assert.Equal(TestCorrelationId, data.GetProperty("correlationId").GetString());
    }

    [Fact]
    public async Task Post_WritesSignInAuditRow_WithCorrelationId()
    {
        var options = new DbContextOptionsBuilder<GatewayDb>()
            .UseInMemoryDatabase($"mcp-signin-audit-{Guid.NewGuid():N}")
            .Options;

        await using var db = new GatewayDb(options);
        var controller = CreateController(db, new SignInRequiredDispatcher());

        using var doc = JsonDocument.Parse("""{"jsonrpc":"2.0","id":8,"method":"tools/call","params":{"name":"x"}}""");
        await controller.Post(doc.RootElement.Clone(), CancellationToken.None);

        var audit = await db.Audits.SingleAsync(a => a.EventCode == "GATEWAY_SIGN_IN_REQUIRED");
        Assert.Equal(nameof(MicrosoftIdentityWebChallengeUserException), audit.ErrorType);
        Assert.Equal(TestCorrelationId, audit.CorrelationId);
        Assert.False(audit.Success);
    }

    private static McpController CreateController(GatewayDb db, IMcpDispatcher dispatcher)
    {
        var httpContext = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(
                new[] { new Claim(IdentityClaimTypes.Subject, "user-1") }, "test"))
        };
        httpContext.Items[CorrelationIdMiddleware.ItemKey] = TestCorrelationId;
        CorrelationContext.Current = TestCorrelationId;

        return new McpController(
            new StubRegistry(),
            dispatcher,
            new SecurityUserService(db),
            new GatewayErrorAuditor(db, NullLogger<GatewayErrorAuditor>.Instance),
            NullLogger<McpController>.Instance)
        {
            ControllerContext = new ControllerContext { HttpContext = httpContext }
        };
    }

    private sealed class StubRegistry : IMcpToolRegistry
    {
        public IReadOnlyList<McpToolDefinition> GetTools() => Array.Empty<McpToolDefinition>();
    }

    private sealed class SignInRequiredDispatcher : IMcpDispatcher
    {
        public Task<object> DispatchAsync(string principal, JsonElement parameters, ClaimsPrincipal user, CancellationToken ct)
            => throw new MicrosoftIdentityWebChallengeUserException(
                new MsalUiRequiredException("interaction_required", "Upstream token required."),
                new[] { "api://upstream/.default" });
    }
}
