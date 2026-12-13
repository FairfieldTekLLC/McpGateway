using System.Text.Json;
using HQ.MCPGateway.Constants;
using HQ.MCPGateway.Middleware;
using HQ.MCPGateway.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace HQ.MCPGateway.Controllers;

[ApiController]
[Authorize(AuthenticationSchemes = AuthSchemes.OpenIddictValidation, Policy = AuthorizationPolicies.McpApiAccess)]
[Route(EndpointPaths.McpRoute)]
public sealed class McpController(
    IMcpToolRegistry toolRegistry,
    IMcpDispatcher dispatcher,
    SecurityUserService users,
    GatewayErrorAuditor errorAuditor,
    ILogger<McpController> logger)
    : ControllerBase
{
    // MCP calls may include very large tool arguments (for example base64 content).
    private const long McpRequestLimitBytes = long.MaxValue;

    // Same ID the middleware stores and the audit log records, so callers can quote it.
    private string CorrelationId =>
        HttpContext.Items.TryGetValue(CorrelationIdMiddleware.ItemKey, out var id) && id is string s
            ? s
            : HttpContext.TraceIdentifier;

    [HttpPost]
    [RequestSizeLimit(McpRequestLimitBytes)]
    public async Task<IActionResult> Post([FromBody] JsonElement request, CancellationToken ct)
    {
        if (request.ValueKind != JsonValueKind.Object)
            return BadRequest();

        if (!request.TryGetProperty("id", out var id)) return Accepted(); // notifications
        var requestId = id.Clone();

        if (!request.TryGetProperty("method", out var m) ||
            m.ValueKind != JsonValueKind.String ||
            string.IsNullOrWhiteSpace(m.GetString()))
            return Ok(new
            {
                jsonrpc = "2.0",
                id = requestId,
                error = new { code = -32602, message = "Invalid method." }
            });

        var method = m.GetString()!;

        if (string.Equals(method, McpMethodNames.ToolsCall, StringComparison.Ordinal) &&
            !request.TryGetProperty("params", out _))
            return Ok(new
            {
                jsonrpc = "2.0",
                id = requestId,
                error = new { code = -32602, message = "Missing params." }
            });

        var principal = SecurityUserService.ResolveSubject(User);
        if (string.IsNullOrWhiteSpace(principal)) return Unauthorized("User subject is missing.");

        try
        {
            // Inside the try so DB failures return a JSON-RPC error with a correlationId instead of HTTP 500.
            var securityUser = await users.UpsertAsync(User, true, ct);
            if (securityUser is null || !securityUser.IsActive)
                return Unauthorized("User is not active in gateway security.");

            object result = method switch
            {
                McpMethodNames.Initialize => new
                {
                    protocolVersion = McpConstants.ProtocolVersion, capabilities = new { tools = new { listChanged = false } },
                    serverInfo = new { name = "HQ.MCPGateway", version = "0.1.0" }
                },
                McpMethodNames.Ping => new { },
                McpMethodNames.ToolsList => new { tools = toolRegistry.GetTools() },
                McpMethodNames.ToolsCall => await dispatcher.DispatchAsync(principal, request.GetProperty("params"), User, ct),
                _ => throw new ArgumentException("Unknown MCP method")
            };
            return Ok(new { jsonrpc = "2.0", id = requestId, result });
        }
        catch (ArgumentException ex)
        {
            // Invalid argument: report the parameter name and message so the caller can correct the call.
            await errorAuditor.RecordAsync(principal, method, "GATEWAY_INVALID_ARGUMENT", ex);
            return Ok(new
            {
                jsonrpc = "2.0",
                id = requestId,
                error = new
                {
                    code = -32602,
                    message = ex.Message,
                    data = new { kind = "invalid_argument", parameter = ex.ParamName, correlationId = CorrelationId }
                }
            });
        }
        catch (UnauthorizedAccessException ex)
        {
            // Permission denial: report which principal was denied and the reason.
            logger.LogWarning(ex, "MCP {Method} denied for principal {Principal}", method, principal);
            await errorAuditor.RecordAsync(principal, method, "GATEWAY_PERMISSION_DENIED", ex);
            return Ok(new
            {
                jsonrpc = "2.0",
                id = requestId,
                error = new
                {
                    code = -32003,
                    message = "Permission denied.",
                    data = new { kind = "permission_denied", correlationId = CorrelationId }
                }
            });
        }
        catch (Microsoft.Identity.Web.MicrosoftIdentityWebChallengeUserException ex)
        {
            // The user has no valid delegated token for the upstream server. Give an actionable message.
            logger.LogWarning(ex, "MCP {Method} requires user sign-in for principal {Principal}", method, principal);
            return Ok(new
            {
                jsonrpc = "2.0",
                id = requestId,
                error = new { code = -32001, message = "Sign-in required for this upstream server. Sign in to the gateway again, then retry." }
            });
        }
        catch (Exception ex)
        {
            var correlationId = CorrelationId;
            logger.LogError(ex, "MCP {Method} failed for principal {Principal} (correlation {CorrelationId})", method, principal, correlationId);
            await errorAuditor.RecordAsync(principal, method, "GATEWAY_INTERNAL_ERROR", ex);
            return Ok(new
            {
                jsonrpc = "2.0",
                id = requestId,
                error = new
                {
                    code = -32603,
                    message = "Tool operation failed. Quote the correlationId when reporting this error.",
                    data = new { kind = "internal_error", correlationId }
                }
            });
        }
    }
}
