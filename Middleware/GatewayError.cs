using Microsoft.AspNetCore.Mvc;

namespace HQ.MCPGateway.Middleware;

/// <summary>
/// Builds failure responses that always carry a <c>correlationId</c> and a stable <c>errorCode</c>.
/// </summary>
public static class GatewayError
{
    /// <summary>
    /// Gets the correlation ID for the request, falling back to the async context and then the trace identifier.
    /// </summary>
    /// <param name="context">The current HTTP context.</param>
    /// <returns>A non-empty correlation ID.</returns>
    public static string CorrelationIdOf(HttpContext context) =>
        context.Items.TryGetValue(CorrelationIdMiddleware.ItemKey, out var id) && id is string s && s.Length > 0
            ? s
            : CorrelationContext.Current ?? context.TraceIdentifier;

    /// <summary>
    /// Maps an HTTP status code to a default machine-readable error code.
    /// </summary>
    /// <param name="statusCode">The HTTP status code.</param>
    /// <returns>An upper-case <c>GATEWAY_*</c> error code.</returns>
    public static string DefaultCode(int statusCode) => statusCode switch
    {
        400 => "GATEWAY_BAD_REQUEST",
        401 => "GATEWAY_UNAUTHORIZED",
        403 => "GATEWAY_FORBIDDEN",
        404 => "GATEWAY_NOT_FOUND",
        405 => "GATEWAY_METHOD_NOT_ALLOWED",
        409 => "GATEWAY_CONFLICT",
        413 => "GATEWAY_PAYLOAD_TOO_LARGE",
        415 => "GATEWAY_UNSUPPORTED_MEDIA_TYPE",
        429 => "GATEWAY_RATE_LIMITED",
        503 => "GATEWAY_UNAVAILABLE",
        >= 500 => "GATEWAY_INTERNAL_ERROR",
        _ => "GATEWAY_ERROR"
    };

    /// <summary>
    /// Creates an RFC 9457 problem response with <c>errorCode</c>, <c>correlationId</c> and <c>traceId</c> extensions.
    /// </summary>
    /// <param name="controller">The calling controller.</param>
    /// <param name="statusCode">The HTTP status code.</param>
    /// <param name="errorCode">The stable error code.</param>
    /// <param name="detail">Human-readable detail that is safe to expose.</param>
    /// <param name="extra">Optional protocol-specific members, such as OAuth <c>error</c>.</param>
    /// <returns>An object result with the problem body.</returns>
    public static ObjectResult ProblemResult(
        this ControllerBase controller,
        int statusCode,
        string errorCode,
        string? detail = null,
        IDictionary<string, object?>? extra = null)
    {
        var problem = new ProblemDetails { Status = statusCode, Detail = detail };
        problem.Extensions["errorCode"] = errorCode;
        problem.Extensions["correlationId"] = CorrelationIdOf(controller.HttpContext);
        problem.Extensions["traceId"] = controller.HttpContext.TraceIdentifier;
        if (extra is not null)
            foreach (var (key, value) in extra)
                problem.Extensions[key] = value;

        return new ObjectResult(problem)
        {
            StatusCode = statusCode,
            ContentTypes = { "application/problem+json" }
        };
    }
}
