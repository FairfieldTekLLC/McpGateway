using HQ.MCPGateway.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace HQ.MCPGateway.Health;

/// <summary>
///     Verifies that every enabled downstream MCP server accepts connections. Any HTTP response
///     (including 401 from the auth gate) proves the endpoint is alive. Failures report Degraded,
///     so one dead server does not take the whole gateway out of rotation.
/// </summary>
public sealed class DownstreamServersHealthCheck(GatewayDb db, IHttpClientFactory httpClientFactory) : IHealthCheck
{
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(3);

    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        List<(string Name, string Endpoint)> servers;
        try
        {
            servers = (await db.Servers
                    .AsNoTracking()
                    .Where(s => s.Enabled)
                    .Select(s => new { s.Name, s.Endpoint })
                    .ToListAsync(cancellationToken))
                .Select(s => (s.Name, s.Endpoint))
                .ToList();
        }
        catch (Exception ex)
        {
            return HealthCheckResult.Unhealthy("Could not read the downstream server list.", ex);
        }

        if (servers.Count == 0)
            return HealthCheckResult.Healthy("No enabled downstream servers.");

        var results = await Task.WhenAll(servers.Select(s => ProbeAsync(s.Name, s.Endpoint, cancellationToken)));
        var failed = results.Where(r => r.Error is not null).ToList();

        var data = results.ToDictionary(r => r.Name, r => (object)(r.Error ?? "reachable"));

        return failed.Count == 0
            ? HealthCheckResult.Healthy($"All {servers.Count} downstream servers are reachable.", data)
            : HealthCheckResult.Degraded(
                $"{failed.Count} of {servers.Count} downstream servers are unreachable: {string.Join(", ", failed.Select(f => f.Name))}.",
                data: data);
    }

    private async Task<(string Name, string? Error)> ProbeAsync(string name, string endpoint, CancellationToken ct)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(ProbeTimeout);

            using var client = httpClientFactory.CreateClient();
            using var request = new HttpRequestMessage(HttpMethod.Head, endpoint);
            using var _ = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            return (name, null);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return (name, "timed out");
        }
        catch (Exception ex)
        {
            return (name, ex.GetType().Name);
        }
    }
}
