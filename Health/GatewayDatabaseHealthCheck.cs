using HQ.MCPGateway.Data;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace HQ.MCPGateway.Health;

/// <summary>
///     Verifies that the gateway database can be reached for readiness probes.
/// </summary>
public sealed class GatewayDatabaseHealthCheck(GatewayDb db) : IHealthCheck
{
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
