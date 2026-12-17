using System.Text.Json;
using HQ.MCPGateway.Data;
using HQ.MCPGateway.Models;

namespace HQ.MCPGateway.Services;

/// <summary>
/// Records gateway-level failures (validation, permission, internal errors) that never reach
/// <see cref="GatewayService.ExecuteAsync"/>, so every correlationId returned to a client can be
/// looked up with get_log_entry.
/// </summary>
/// <remarks>
/// Writes are best effort. Each write uses its own five-second timeout, and any failure is logged
/// as a warning rather than thrown, so the original error response is preserved.
/// </remarks>
/// <param name="db">The gateway database context used to persist audit rows.</param>
/// <param name="logger">Logger used to report audit write failures.</param>
public sealed class GatewayErrorAuditor(GatewayDb db, ILogger<GatewayErrorAuditor> logger)
{
    /// <summary>
    /// Maximum time allowed for a single audit write before it is abandoned.
    /// </summary>
    private static readonly TimeSpan WriteTimeout = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Maximum number of stack trace characters stored in the audit context.
    /// </summary>
    private const int MaxStackTraceLength = 4000;

    /// <summary>
    /// Persists a failed <see cref="ExecutionAudit"/> row describing a gateway-level error.
    /// </summary>
    /// <remarks>
    /// Best effort: an audit failure must never replace the error already being returned to the caller,
    /// so any exception from the write is caught and logged.
    /// </remarks>
    /// <param name="principal">The object id of the caller, or the identity that triggered the failure.</param>
    /// <param name="method">The MCP method being invoked when the failure occurred.</param>
    /// <param name="eventCode">The gateway event code describing the failure category.</param>
    /// <param name="ex">The exception whose type and message are recorded.</param>
    /// <returns>A task that completes when the audit write finishes or is abandoned.</returns>
    public async Task RecordAsync(string principal, string method, string eventCode, Exception ex)
    {
        try
        {
            var audit = new ExecutionAudit
            {
                PrincipalObjectId = principal,
                Success = false,
                EventCode = eventCode,
                ErrorType = ex.GetType().Name,
                CorrelationId = HQ.MCPGateway.Middleware.CorrelationContext.Current,
                ContextJson = JsonSerializer.Serialize(new
                {
                    method,
                    message = Truncate(ex.Message, 500),
                    stackTrace = Truncate(ex.StackTrace ?? string.Empty, MaxStackTraceLength)
                })
            };

            db.Audits.Add(audit);
            using var cts = new CancellationTokenSource(WriteTimeout);
            await db.SaveChangesAsync(cts.Token);
        }
        catch (Exception auditEx)
        {
            logger.LogWarning(auditEx, "Could not write gateway error audit row for method {Method}", method);
        }
    }

    /// <summary>
    /// Truncates a string to a maximum length.
    /// </summary>
    /// <param name="value">The string to truncate.</param>
    /// <param name="max">The maximum number of characters to keep.</param>
    /// <returns>The original value, or its first <paramref name="max"/> characters.</returns>
    /// <summary>
    /// Truncates a string to at most <paramref name="max"/> characters so audit context stays bounded.
    /// </summary>
    /// <param name="value">The string to truncate.</param>
    /// <param name="max">The maximum number of characters to keep.</param>
    /// <returns>The original value if it fits, otherwise its first <paramref name="max"/> characters.</returns>
    private static string Truncate(string value, int max) => value.Length <= max ? value : value[..max];
}
