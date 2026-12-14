using HQ.MCPGateway.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace HQ.MCPGateway.Health;

/// <summary>
/// Verifies that every enabled downstream MCP server accepts connections. Any HTTP response
/// (including 401 from the auth gate) proves the endpoint is alive. Failures report Degraded,
/// so one dead server does not take the whole gateway out of rotation.
/// </summary>
/// <remarks>
/// Each endpoint is probed with an HTTP HEAD request limited by <see cref="ProbeTimeout"/>. Probes run in parallel.
/// </remarks>
/// <param name="db">The gateway database context used to read enabled <c>McpServer</c> rows.</param>
/// <param name="httpClientFactory">The factory that creates clients for probing downstream endpoints.</param>
/// <param name="cache">Cache that holds the most recent probe results for a short interval.</param>
public sealed class DownstreamServersHealthCheck(
    GatewayDb db,
    IHttpClientFactory httpClientFactory,
    IMemoryCache cache) : IHealthCheck
{
    /// <summary>
    /// Maximum time allowed for a single downstream probe before it is reported as timed out.
    /// </summary>
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(3);

    /// <summary>
    /// How long probe results are reused. Anonymous readiness requests within this window do not reach downstream servers (L-1).
    /// </summary>
    private static readonly TimeSpan ResultCacheLifetime = TimeSpan.FromSeconds(15);

    private const string CacheKey = "DownstreamServersHealthCheck.Results";

    /// <summary>
    /// Loads the enabled servers and probes each one, aggregating the results.
    /// </summary>
    /// <param name="context">The health check context supplied by the health check service.</param>
    /// <param name="cancellationToken">A token that cancels the database read and all probes.</param>
    /// <returns>Healthy when all probes succeed or none are enabled; Degraded when any probe fails; Unhealthy when the server list cannot be read.</returns>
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

        var results = await GetOrProbeAsync(servers, cancellationToken);
        var failed = results.Where(r => r.Error is not null).ToList();

        var data = results.ToDictionary(r => r.Name, r => (object)(r.Error ?? "reachable"));

        return failed.Count == 0
            ? HealthCheckResult.Healthy($"All {servers.Count} downstream servers are reachable.", data)
            : HealthCheckResult.Degraded(
                $"{failed.Count} of {servers.Count} downstream servers are unreachable: {string.Join(", ", failed.Select(f => f.Name))}.",
                data: data);
    }

    /// <summary>
    /// Returns cached probe results when they are fresh for the same server list; otherwise probes every server and caches the result.
    /// </summary>
    private async Task<IReadOnlyList<(string Name, string? Error)>> GetOrProbeAsync(
        List<(string Name, string Endpoint)> servers,
        CancellationToken ct)
    {
        // The key includes the endpoints so a changed server list is never answered from stale results.
        var key = CacheKey + ":" + string.Join("|", servers.Select(s => s.Name + "=" + s.Endpoint));
        if (cache.TryGetValue(key, out IReadOnlyList<(string Name, string? Error)>? cached) && cached is not null)
            return cached;

        var results = await Task.WhenAll(servers.Select(s => ProbeAsync(s.Name, s.Endpoint, ct)));
        cache.Set(key, (IReadOnlyList<(string Name, string? Error)>)results, ResultCacheLifetime);
        return results;
    }

    /// <summary>
    /// Sends a single HEAD request to a downstream endpoint with a timeout.
    /// </summary>
    /// <param name="name">The display name of the server, used as the result key.</param>
    /// <param name="endpoint">The URL to probe.</param>
    /// <param name="ct">The outer cancellation token from the health check.</param>
    /// <returns>A tuple with a null error when the server responded, or a short error label such as "timed out" or the exception type name.</returns>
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
