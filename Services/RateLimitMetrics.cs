using System.Collections.Concurrent;

namespace HQ.MCPGateway.Services;

/// <summary>
///     Counts requests rejected by the gateway rate limiter, in hourly UTC buckets.
///     Held in memory only: counts are per process and reset when the gateway restarts.
/// </summary>
public sealed class RateLimitMetrics
{
    private const int RetainedHours = 72;
    private readonly ConcurrentDictionary<long, long> _rejectionsByHour = new();

    public void RecordRejection()
    {
        var hour = ToHour(DateTimeOffset.UtcNow);
        _rejectionsByHour.AddOrUpdate(hour, 1, (_, count) => count + 1);

        if (_rejectionsByHour.Count <= RetainedHours)
            return;

        foreach (var key in _rejectionsByHour.Keys)
        {
            if (key < hour - RetainedHours)
                _rejectionsByHour.TryRemove(key, out _);
        }
    }

    /// <summary>Returns rejections recorded since the hour containing <paramref name="sinceUtc" />.</summary>
    public long CountSince(DateTimeOffset sinceUtc)
    {
        var fromHour = ToHour(sinceUtc);
        long total = 0;
        foreach (var (hour, count) in _rejectionsByHour)
        {
            if (hour >= fromHour)
                total += count;
        }

        return total;
    }

    private static long ToHour(DateTimeOffset value)
    {
        return value.ToUnixTimeSeconds() / 3600;
    }
}
