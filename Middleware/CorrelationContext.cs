namespace HQ.MCPGateway.Middleware;

/// <summary>
/// Flows the current request's correlation ID to code that has no HttpContext (for example, audit writes).
/// </summary>
/// <remarks>
/// Backed by <see cref="AsyncLocal{T}"/>, so the value follows the async flow of the request. Set by <see cref="CorrelationIdMiddleware"/>.
/// </remarks>
public static class CorrelationContext
{
    /// <summary>
    /// Holds the correlation ID for the current async execution flow.
    /// </summary>
    private static readonly AsyncLocal<string?> CurrentId = new();

    /// <summary>
    /// Gets or sets the correlation ID for the executing request. Null outside a request.
    /// </summary>
    public static string? Current
    {
        get => CurrentId.Value;
        set => CurrentId.Value = value;
    }
}
