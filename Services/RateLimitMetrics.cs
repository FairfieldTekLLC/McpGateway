using System.Collections.Concurrent;

namespace HQ.MCPGateway.Services;

/// <summary>
///     Counts requests rejected by the gateway rate limiter, in hourly UTC buckets.
///     Held in memory only: counts are per process and reset when the gateway restarts.
/// </summary>
public sealed class RateLimitMetrics
{
    /// <summary>
    /// The number of hourly buckets retained before older buckets are discarded (72 hours).
    /// </summary>
    private const int RetainedHours = 72;

    /// <summary>
    /// Rejection counts keyed by Unix hour (seconds since epoch divided by 3600).
    /// </summary>
    private readonly ConcurrentDictionary<long, long> _rejectionsByHour = new();

    /// <summary>
    /// Records one rejected request in the current UTC hour bucket and prunes buckets older than <see cref="RetainedHours"/>.
    /// </summary>
    /// <seealso cref="CountSince"/>
    public void RecordRejection()
    {
        GatewayMetrics.RateLimitRejections.Add(1);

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
    /// <summary>
    /// Counts rejections recorded from the start of the hour containing <paramref name="sinceUtc"/> through the present.
    /// </summary>
    /// <param name="sinceUtc">The starting point; the whole UTC hour containing this value is included.</param>
    /// <returns>The total number of rejections in the retained buckets at or after that hour.</returns>
    /// <seealso cref="RecordRejection"/>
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

    /// <summary>
    /// Converts a timestamp to its Unix hour bucket.
    /// </summary>
    /// <param name="value">The timestamp to convert.</param>
    /// <returns>The number of whole hours elapsed since the Unix epoch.</returns>
    private static long ToHour(DateTimeOffset value)
    {
        return value.ToUnixTimeSeconds() / 3600;
    }
}
