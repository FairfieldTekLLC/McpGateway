namespace HQ.MCPGateway.Middleware;

/// <summary>
/// Assigns a correlation ID to each request, echoes it in the response, and exposes it to logging.
/// </summary>
/// <remarks>
/// The ID is stored in <see cref="HttpContext.Items"/> under <see cref="ItemKey"/> and in <see cref="CorrelationContext.Current"/>, and is added to the logging scope.
/// </remarks>
/// <param name="next">The next middleware in the request pipeline.</param>
/// <param name="logger">Logger that receives the correlation ID in its scope.</param>
public sealed class CorrelationIdMiddleware(RequestDelegate next, ILogger<CorrelationIdMiddleware> logger)
{
    /// <summary>
    /// HTTP header name used to read and echo the correlation ID.
    /// </summary>
    public const string HeaderName = "X-Correlation-ID";

    /// <summary>
    /// Key used to store the correlation ID in <see cref="HttpContext.Items"/>.
    /// </summary>
    public const string ItemKey = "CorrelationId";

    /// <summary>
    /// Maximum accepted length of a caller-supplied correlation ID.
    /// </summary>
    private const int MaxLength = 128;

    /// <summary>
    /// Resolves the correlation ID, publishes it, and invokes the next middleware within a logging scope.
    /// </summary>
    /// <param name="context">The current HTTP request context.</param>
    /// <returns>A task that completes when the rest of the pipeline finishes.</returns>
    public async Task InvokeAsync(HttpContext context)
    {
        var correlationId = ResolveCorrelationId(context.Request.Headers[HeaderName].ToString());

        context.Items[ItemKey] = correlationId;
        CorrelationContext.Current = correlationId;

        // Set the header via OnStarting so it survives UseExceptionHandler, which clears
        // response headers when it builds the error response.
        context.Response.OnStarting(() =>
        {
            context.Response.Headers[HeaderName] = correlationId;
            return Task.CompletedTask;
        });

        using (logger.BeginScope(new Dictionary<string, object> { ["CorrelationId"] = correlationId }))
        {
            await next(context);
        }
    }

    /// <summary>
    /// Uses the caller-supplied ID when it is short and printable; otherwise generates a new one.
    /// </summary>
    /// <param name="incoming">The raw header value supplied by the caller, or null when absent.</param>
    /// <returns>The caller's ID when it is non-blank, at most 128 characters, and made only of printable ASCII; otherwise a new 32-character GUID string.</returns>
    public static string ResolveCorrelationId(string? incoming)
    {
        if (!string.IsNullOrWhiteSpace(incoming)
            && incoming.Length <= MaxLength
            && incoming.All(c => c > 0x20 && c < 0x7F))
        {
            return incoming;
        }

        return Guid.NewGuid().ToString("N");
    }
}
