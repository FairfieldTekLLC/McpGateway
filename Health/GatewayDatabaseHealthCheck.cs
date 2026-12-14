using HQ.MCPGateway.Data;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace HQ.MCPGateway.Health;

/// <summary>
/// Verifies that the gateway database can be reached for readiness probes.
/// </summary>
/// <remarks>
/// Uses <see cref="Microsoft.EntityFrameworkCore.RelationalDatabaseFacadeExtensions.CanConnectAsync"/>, so a failure reports Unhealthy rather than throwing.
/// </remarks>
/// <param name="db">The gateway database context whose connection is tested.</param>
public sealed class GatewayDatabaseHealthCheck(GatewayDb db) : IHealthCheck
{
    /// <summary>
    /// Attempts a database connection and reports the result.
    /// </summary>
    /// <param name="context">The health check context supplied by the health check service.</param>
    /// <param name="cancellationToken">A token used to cancel the connection attempt.</param>
    /// <returns>Healthy when the database is reachable; Unhealthy when it is not or the check throws.</returns>
    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var canConnect = await db.Database.CanConnectAsync(cancellationToken);

            return canConnect
                ? HealthCheckResult.Healthy("Gateway database is reachable.")
                : HealthCheckResult.Unhealthy("Gateway database is not reachable.");
        }
        catch (Exception ex)
        {
            return HealthCheckResult.Unhealthy("Gateway database check failed.", ex);
        }
    }
}
