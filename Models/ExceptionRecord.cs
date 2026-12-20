using System.ComponentModel.DataAnnotations;

namespace HQ.MCPGateway.Models;

/// <summary>
/// A row in the <c>exceptions</c> table describing an exception that occurred in the gateway.
/// </summary>
public sealed class ExceptionRecord
{
    private const int MaxMessage = 2000;
    private const int MaxStackTrace = 16000;

    /// <summary>Gets or sets the row identifier.</summary>
    public long Id { get; set; }

    /// <summary>Gets or sets the UTC time the exception was recorded.</summary>
    public DateTime OccurredUtc { get; set; } = DateTime.UtcNow;

    /// <summary>Gets or sets the correlation ID of the request, if any.</summary>
    [MaxLength(100)]
    public string? CorrelationId { get; set; }

    /// <summary>Gets or sets the short exception type name.</summary>
    [MaxLength(200)]
    public string ExceptionType { get; set; } = string.Empty;

    /// <summary>Gets or sets the exception message.</summary>
    [MaxLength(MaxMessage)]
    public string Message { get; set; } = string.Empty;

    /// <summary>Gets or sets the stack trace.</summary>
    public string? StackTrace { get; set; }

    /// <summary>Gets or sets the full exception text including inner exceptions.</summary>
    public string? InnerExceptions { get; set; }

    /// <summary>Gets or sets where the exception was captured (for example, the request path or MCP method).</summary>
    [MaxLength(500)]
    public string? Source { get; set; }

    /// <summary>Gets or sets the caller identity, if known.</summary>
    [MaxLength(200)]
    public string? Principal { get; set; }

    /// <summary>
    /// Creates a record from an exception.
    /// </summary>
    /// <param name="ex">The exception.</param>
    /// <param name="source">Where it was captured.</param>
    /// <param name="principal">The caller identity, if known.</param>
    /// <returns>A populated record.</returns>
    public static ExceptionRecord From(Exception ex, string? source, string? principal)
    {
        return new ExceptionRecord
        {
            CorrelationId = Truncate(HQ.MCPGateway.Middleware.CorrelationContext.Current, 100),
            ExceptionType = Truncate(ex.GetType().FullName ?? ex.GetType().Name, 200)!,
            Message = Truncate(ex.Message, MaxMessage)!,
            StackTrace = Truncate(ex.StackTrace, MaxStackTrace),
            InnerExceptions = ex.InnerException is null ? null : Truncate(ex.InnerException.ToString(), MaxStackTrace),
            Source = Truncate(source, 500),
            Principal = Truncate(principal, 200)
        };
    }

    private static string? Truncate(string? value, int max)
    {
        return value is null || value.Length <= max ? value : value[..max];
    }
}
