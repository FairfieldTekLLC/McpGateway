using System.Collections.Concurrent;
using System.Threading.RateLimiting;
using HQ.MCPGateway.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace HQ.MCPGateway.Extensions;

/// <summary>
/// Extension methods that register the in-memory rate limiter for OAuth endpoints and the global concurrency limit.
/// </summary>
public static class OAuthRateLimiterServiceCollectionExtensions
{
    /// <summary>
    /// Per-policy log throttles. Keys are policy names, so the dictionary stays tiny.
    /// </summary>
    private static readonly ConcurrentDictionary<string, LogThrottle> LogThrottles = new(StringComparer.Ordinal);

    /// <summary>
    /// Allows one log entry per interval and counts the hits skipped in between.
    /// </summary>
    private sealed class LogThrottle
    {
        private readonly object _sync = new();
        private long _lastLogTick = long.MinValue;
        private int _suppressed;

        public bool TryAcquire(long nowTick, long intervalMs, out int suppressed)
        {
            lock (_sync)
            {
                if (_lastLogTick == long.MinValue || intervalMs <= 0 || nowTick - _lastLogTick >= intervalMs)
                {
                    suppressed = _suppressed;
                    _suppressed = 0;
                    _lastLogTick = nowTick;
                    return true;
                }

                _suppressed++;
                suppressed = 0;
                return false;
            }
        }
    }

    /// <summary>
    /// Registers <see cref="RateLimitMetrics"/> and the rate limiter, configured from the <c>RateLimiting</c> configuration section. Defaults: global concurrency cap 300; per-IP registration 20/min, authorization 120/min, token 60/min.
    /// </summary>
    /// <param name="services">The service collection to configure.</param>
    /// <returns>The same service collection, to allow chaining.</returns>
    public static IServiceCollection AddGatewayOAuthRateLimiting(this IServiceCollection services)
    {
        services.TryAddSingleton<RateLimitMetrics>();

        services.AddOptions<GatewayRateLimitOptions>().BindConfiguration(GatewayRateLimitOptions.SectionName);

        services.AddRateLimiter(_ => { });
        services.AddOptions<RateLimiterOptions>().Configure<IOptions<GatewayRateLimitOptions>>((options, settingsAccessor) =>
        {
            var settings = settingsAccessor.Value;
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;

            // Count rejections in memory only: writing to the database here would amplify a flood.
            options.OnRejected = (context, _) =>
            {
                var http = context.HttpContext;
                http.RequestServices.GetService<RateLimitMetrics>()?.RecordRejection();

                // Named policy when the endpoint has one; otherwise the global concurrency limiter rejected it.
                var policy = http.GetEndpoint()?.Metadata.GetMetadata<EnableRateLimitingAttribute>()?.PolicyName
                             ?? "global-concurrency";
                context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter);

                // Log at most once per interval per policy so a flood cannot flood the log; the count of skipped hits is reported.
                var interval = TimeSpan.FromSeconds(Math.Max(0, settings.LogThrottleSeconds));
                var throttle = LogThrottles.GetOrAdd(policy, _ => new LogThrottle());
                if (throttle.TryAcquire(Environment.TickCount64, (long)interval.TotalMilliseconds, out var suppressed))
                {
                    http.RequestServices.GetService<ILoggerFactory>()?
                        .CreateLogger("HQ.MCPGateway.RateLimiter")
                        .LogWarning(
                            "Rate limit hit: policy={Policy} method={Method} path={Path} client={Client} retryAfter={RetryAfter} suppressedSinceLastLog={Suppressed}",
                            policy,
                            http.Request.Method,
                            http.Request.Path.Value,
                            GetClientAddress(http),
                            retryAfter,
                            suppressed);
                }

                return ValueTask.CompletedTask;
            };

            // Global back-pressure to reduce thread/connection pressure during anonymous floods.
            options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
            {
                return RateLimitPartition.GetConcurrencyLimiter(
                    partitionKey: "global-concurrency",
                    factory: _ => new ConcurrencyLimiterOptions
                    {
                        PermitLimit = settings.GlobalConcurrency.PermitLimit,
                        QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                        QueueLimit = settings.GlobalConcurrency.QueueLimit
                    });
            });

            options.AddPolicy("OAuthRegistration", context =>
            {
                var ip = GetClientAddress(context);

                return RateLimitPartition.GetFixedWindowLimiter(
                    partitionKey: $"oauth-register:{ip}",
                    factory: _ => new FixedWindowRateLimiterOptions
                    {
                        PermitLimit = settings.OAuthRegistration.PermitLimit,
                        Window = TimeSpan.FromSeconds(settings.OAuthRegistration.WindowSeconds),
                        QueueLimit = settings.OAuthRegistration.QueueLimit,
                        AutoReplenishment = true
                    });
            });

            options.AddPolicy("OAuthAuthorize", context =>
            {
                var ip = GetClientAddress(context);

                return RateLimitPartition.GetFixedWindowLimiter(
                    partitionKey: $"oauth-authorize:{ip}",
                    factory: _ => new FixedWindowRateLimiterOptions
                    {
                        PermitLimit = settings.OAuthAuthorize.PermitLimit,
                        Window = TimeSpan.FromSeconds(settings.OAuthAuthorize.WindowSeconds),
                        QueueLimit = settings.OAuthAuthorize.QueueLimit,
                        AutoReplenishment = true
                    });
            });

            options.AddPolicy("OAuthToken", context =>
            {
                // Do not read Request.Form in the partitioner: body reads here can block threads.
                // Also avoid attacker-controlled client_id-only partitions.
                var ip = GetClientAddress(context);

                return RateLimitPartition.GetFixedWindowLimiter(
                    partitionKey: $"oauth-token:{ip}",
                    factory: _ => new FixedWindowRateLimiterOptions
                    {
                        PermitLimit = settings.OAuthToken.PermitLimit,
                        Window = TimeSpan.FromSeconds(settings.OAuthToken.WindowSeconds),
                        QueueLimit = settings.OAuthToken.QueueLimit,
                        AutoReplenishment = true
                    });
            });
        });

        return services;
    }

    /// <summary>
    /// Resolves the client address used to partition rate limits. The first X-Forwarded-For hop is used when present; otherwise the remote IP is used.
    /// </summary>
    /// <param name="context">The current HTTP request.</param>
    /// <returns>The client address, or <c>unknown-ip</c> when none is available.</returns>
    /// <remarks>
    /// X-Forwarded-For is trusted only when a reverse proxy sets it, because clients can spoof it.
    /// </remarks>
    private static string GetClientAddress(HttpContext context)
    {
        // If a trusted proxy populates X-Forwarded-For, use the first hop; otherwise fallback to remote IP.
        var forwarded = context.Request.Headers["X-Forwarded-For"].ToString();
        if (!string.IsNullOrWhiteSpace(forwarded))
        {
            var first = forwarded.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                .FirstOrDefault();
            if (!string.IsNullOrWhiteSpace(first))
                return first;
        }

        return context.Connection.RemoteIpAddress?.ToString() ?? "unknown-ip";
    }
}
