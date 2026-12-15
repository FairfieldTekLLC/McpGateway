using System.Text.Json;
using HQ.MCPGateway.Constants;
using HQ.MCPGateway.Middleware;
using HQ.MCPGateway.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace HQ.MCPGateway.Controllers;

/// <summary>
/// Protected MCP JSON-RPC endpoint
/// </summary>
/// <param name="toolRegistry">Registry of tools exposed to MCP clients.</param>
/// <param name="dispatcher">Executes tool calls for the resolved principal.</param>
/// <param name="users">Security user service used to resolve and activate the caller.</param>
/// <param name="errorAuditor">Records failed calls for auditing.</param>
/// <param name="logger">Logger for MCP diagnostics.</param>
/// <remarks>
/// Requests are accepted with OpenIddict validation tokens and the <see cref="AuthorizationPolicies.McpApiAccess"/> policy.
/// Errors are returned as JSON-RPC error objects, not HTTP failures, and include a correlation ID where applicable.
/// </remarks>
/// <seealso cref="SecurityUserService"/>
/// <seealso cref="GatewayErrorAuditor"/>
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
    /// <summary>
    /// Maximum accepted request body size. Set to <see cref="long.MaxValue"/> because tool arguments may be very large.
    /// </summary>
    // MCP calls may include very large tool arguments (for example base64 content).
    private const long McpRequestLimitBytes = 4_294_967_295; // IIS maximum; matches web.config maxAllowedContentLength

    /// <summary>
    /// Gets the correlation ID for the current request, taken from middleware or the trace identifier.
    /// </summary>
    /// <value>The correlation ID string quoted in JSON-RPC error data.</value>
    // Same ID the middleware stores and the audit log records, so callers can quote it.
    private string CorrelationId =>
        HttpContext.Items.TryGetValue(CorrelationIdMiddleware.ItemKey, out var id) && id is string s
            ? s
            : HttpContext.TraceIdentifier;

    /// <summary>
    /// Validates and dispatches a single MCP JSON-RPC request.
    /// </summary>
    /// <param name="request">The raw JSON-RPC request body.</param>
    /// <param name="ct">Token that cancels the request.</param>
    /// <returns>
    /// <c>400</c> for non-object bodies, <c>202</c> for notifications without an <c>id</c>, <c>401</c> for missing
    /// or inactive users, and otherwise <c>200</c> with a JSON-RPC <c>result</c> or <c>error</c>.
    /// </returns>
    /// <remarks>
    /// Missing <c>method</c> and missing <c>params</c> for <c>tools/call</c> return JSON-RPC error <c>-32602</c>.
    /// Exceptions map to <c>-32602</c> (invalid argument), <c>-32003</c> (permission denied),
    /// <c>-32001</c> (upstream sign-in required), or <c>-32603</c> (internal error with correlation ID).
    /// </remarks>
    /// <seealso cref="CorrelationId"/>
    [HttpPost]
    [RequestSizeLimit(McpRequestLimitBytes)]
    public async Task<IActionResult> Post([FromBody] JsonElement request, CancellationToken ct)
    {
        if (request.ValueKind != JsonValueKind.Object)
            return this.ProblemResult(400, "GATEWAY_INVALID_REQUEST", "The request body must be a JSON object.");

        if (!request.TryGetProperty("id", out var id))
                    return Accepted();
        var requestId = id.Clone();

        if (!request.TryGetProperty("method", out var m) ||
            m.ValueKind != JsonValueKind.String ||
            string.IsNullOrWhiteSpace(m.GetString()))
            return Ok(new
            {
                jsonrpc = "2.0",
                id = requestId,
                error = new
                                {
                                    code = -32602,
                                    message = "Invalid method.",
                                    data = new { kind = "invalid_method", errorCode = "GATEWAY_INVALID_METHOD", correlationId = CorrelationId }
                                }
            });

        var method = m.GetString()!;

        if (string.Equals(method, McpMethodNames.ToolsCall, StringComparison.Ordinal) &&
            !request.TryGetProperty("params", out _))
            return Ok(new
            {
                jsonrpc = "2.0",
                id = requestId,
                error = new
                                {
                                    code = -32602,
                                    message = "Missing params.",
                                    data = new { kind = "missing_params", errorCode = "GATEWAY_MISSING_PARAMS", correlationId = CorrelationId }
                                }
            });

        var principal = SecurityUserService.ResolveSubject(User);
        if (string.IsNullOrWhiteSpace(principal))
                    return this.ProblemResult(401, "GATEWAY_SUBJECT_MISSING", "User subject is missing.");

        try
        {
            // Inside the try so DB failures return a JSON-RPC error with a correlationId instead of HTTP 500.
            var securityUser = await users.UpsertAsync(User, true, ct);
            if (securityUser is null || !securityUser.IsActive)
                return this.ProblemResult(401, "GATEWAY_USER_INACTIVE", "User is not active in gateway security.");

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
                    data = new { kind = "invalid_argument", errorCode = "GATEWAY_INVALID_ARGUMENT", parameter = ex.ParamName, correlationId = CorrelationId }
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
                    data = new { kind = "permission_denied", errorCode = "GATEWAY_PERMISSION_DENIED", correlationId = CorrelationId }
                }
            });
        }
        catch (Microsoft.Identity.Web.MicrosoftIdentityWebChallengeUserException ex)
        {
            // The user has no valid delegated token for the upstream server. Give an actionable message.
            logger.LogWarning(ex, "MCP {Method} requires user sign-in for principal {Principal}, correlationId {CorrelationId}", method, principal, CorrelationId);
            await errorAuditor.RecordAsync(principal, method, "GATEWAY_SIGN_IN_REQUIRED", ex);
            return Ok(new
            {
                jsonrpc = "2.0",
                id = requestId,
                error = new
                {
                    code = -32001,
                    message = "Sign-in required for this upstream server. Sign in to the gateway again, then retry. If this repeats, contact an administrator and provide the correlationId.",
                    data = new { kind = "sign_in_required", errorCode = "GATEWAY_SIGN_IN_REQUIRED", errorType = ex.GetType().Name, correlationId = CorrelationId }
                }
            });
        }
        catch (GatewayPolicyException ex)
        {
            // Expected gateway policy rejections: not a server fault, so no -32603.
            var isAccess = ex.Kind == GatewayPolicyKind.AccessDenied;
            logger.LogInformation("MCP {Method} rejected ({Kind}) for principal {Principal}", method, ex.Kind, principal);
            return Ok(new
            {
                jsonrpc = "2.0",
                id = requestId,
                error = new
                {
                    code = isAccess ? -32003 : -32004,
                    message = ex.Message,
                    data = new
                    {
                        kind = isAccess ? "permission_denied" : "idempotency_conflict",
                        errorCode = isAccess ? "GATEWAY_PERMISSION_DENIED" : "GATEWAY_IDEMPOTENCY_CONFLICT",
                        correlationId = CorrelationId
                    }
                }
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
                    data = new { kind = "internal_error", errorCode = "GATEWAY_INTERNAL_ERROR", correlationId }
                }
            });
        }
    }
}
