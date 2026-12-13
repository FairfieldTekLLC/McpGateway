namespace HQ.MCPGateway.Middleware;

/// <summary>
///     Assigns a correlation ID to each request, echoes it in the response, and exposes it to logging.
/// </summary>
public sealed class CorrelationIdMiddleware(RequestDelegate next, ILogger<CorrelationIdMiddleware> logger)
{
    public const string HeaderName = "X-Correlation-ID";
    public const string ItemKey = "CorrelationId";

    private const int MaxLength = 128;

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
    ///     Uses the caller-supplied ID when it is short and printable; otherwise generates a new one.
    /// </summary>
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
