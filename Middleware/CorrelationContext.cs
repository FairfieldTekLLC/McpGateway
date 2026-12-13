namespace HQ.MCPGateway.Middleware;

/// <summary>
///     Flows the current request's correlation ID to code that has no HttpContext (for example, audit writes).
/// </summary>
public static class CorrelationContext
{
    private static readonly AsyncLocal<string?> CurrentId = new();

    /// <summary>
    ///     Gets or sets the correlation ID for the executing request. Null outside a request.
    /// </summary>
    public static string? Current
    {
        get => CurrentId.Value;
        set => CurrentId.Value = value;
    }
}
