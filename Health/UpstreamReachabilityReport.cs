using System.Net;
using HQ.MCPGateway.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace HQ.MCPGateway.Health;

/// <summary>
/// One enabled downstream server's probe result.
/// </summary>
/// <param name="Name">The display name of the server.</param>
/// <param name="Status">
/// <c>reachable</c>, <c>auth_challenged</c> (401/403 to an anonymous probe), <c>server_error</c> (5xx),
/// <c>timed_out</c>, or the exception type name.
/// </param>
/// <param name="HttpStatus">The HTTP status code when a response was received.</param>
public sealed record UpstreamStatus(string Name, string Status, int? HttpStatus);

/// <summary>
/// Overall gateway report.
/// </summary>
/// <param name="Status">
/// <c>ok</c> when every upstream responded without a server error or timeout; <c>degraded</c> when any did not;
/// <c>unavailable</c> when the server list could not be read.
/// </param>
/// <param name="Upstreams">Per-server probe results.</param>
public sealed record UpstreamHealthReport(string Status, IReadOnlyList<UpstreamStatus> Upstreams);

/// <summary>
/// Builds the anonymous <c>/health</c> report. Unlike <see cref="DownstreamServersHealthCheck"/>, this report
/// separates auth challenges (401/403) from reachable servers so they are visible in the output.
/// </summary>
/// <remarks>
/// An anonymous probe cannot prove that credentials work. <c>auth_challenged</c> means the upstream demanded
/// authentication, which is the expected answer for a gated server. Real token health needs an authenticated probe.
/// Results are cached briefly so anonymous callers cannot force a downstream probe on every request.
/// </remarks>
public sealed class UpstreamReachabilityReport(
    GatewayDb db,
    IHttpClientFactory httpClientFactory,
    IMemoryCache cache)
{
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan ResultCacheLifetime = TimeSpan.FromSeconds(15);
    private const string CacheKey = "UpstreamReachabilityReport.Results";

    /// <summary>
    /// Reads the enabled servers and returns a report.
    /// </summary>
    /// <param name="ct">Cancels the database read and probes.</param>
    public async Task<UpstreamHealthReport> BuildAsync(CancellationToken ct)
    {
        List<(string Name, string Endpoint)> servers;
        try
        {
            servers = (await db.Servers
                    .AsNoTracking()
                    .Where(s => s.Enabled)
                    .Select(s => new { s.Name, s.Endpoint })
                    .ToListAsync(ct))
                .Select(s => (s.Name, s.Endpoint))
                .ToList();
        }
        catch (Exception)
        {
            return new UpstreamHealthReport("unavailable", []);
        }

        if (servers.Count == 0)
            return new UpstreamHealthReport("ok", []);

        var key = CacheKey + ":" + string.Join("|", servers.Select(s => s.Name + "=" + s.Endpoint));
        if (!cache.TryGetValue(key, out IReadOnlyList<UpstreamStatus>? upstreams) || upstreams is null)
        {
            upstreams = await Task.WhenAll(servers.Select(s => ProbeAsync(s.Name, s.Endpoint, ct)));
            cache.Set(key, upstreams, ResultCacheLifetime);
        }

        var healthy = upstreams.All(u => u.Status is "reachable" or "auth_challenged");
        return new UpstreamHealthReport(healthy ? "ok" : "degraded", upstreams);
    }

    private async Task<UpstreamStatus> ProbeAsync(string name, string endpoint, CancellationToken ct)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(ProbeTimeout);

            using var client = httpClientFactory.CreateClient();
            using var request = new HttpRequestMessage(HttpMethod.Head, endpoint);
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);

            var code = (int)response.StatusCode;
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                return new UpstreamStatus(name, "auth_challenged", code);
            if (code >= 500)
                return new UpstreamStatus(name, "server_error", code);
            return new UpstreamStatus(name, "reachable", code);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return new UpstreamStatus(name, "timed_out", null);
        }
        catch (Exception ex)
        {
            return new UpstreamStatus(name, ex.GetType().Name, null);
        }
    }
}
