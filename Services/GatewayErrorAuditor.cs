using System.Text.Json;
using HQ.MCPGateway.Data;
using HQ.MCPGateway.Models;

namespace HQ.MCPGateway.Services;

/// <summary>
///     Records gateway-level failures (validation, permission, internal errors) that never reach
///     <see cref="GatewayService.ExecuteAsync" />, so every correlationId returned to a client can be
///     looked up with get_log_entry.
/// </summary>
public sealed class GatewayErrorAuditor(GatewayDb db, ILogger<GatewayErrorAuditor> logger)
{
    private static readonly TimeSpan WriteTimeout = TimeSpan.FromSeconds(5);

    // Best effort: an audit failure must never replace the error already being returned to the caller.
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
                ContextJson = JsonSerializer.Serialize(new { method, message = Truncate(ex.Message, 500) })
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

    private static string Truncate(string value, int max) => value.Length <= max ? value : value[..max];
}
