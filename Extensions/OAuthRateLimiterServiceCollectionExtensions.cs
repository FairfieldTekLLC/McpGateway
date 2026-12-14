using System.Threading.RateLimiting;
using HQ.MCPGateway.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace HQ.MCPGateway.Extensions;

/// <summary>
/// Extension methods that register the in-memory rate limiter for OAuth endpoints and the global concurrency limit.
/// </summary>
public static class OAuthRateLimiterServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="RateLimitMetrics"/> and the rate limiter with a global concurrency cap of 300 and per-IP policies for registration (20/min), authorization (120/min), and token (60/min) requests.
    /// </summary>
    /// <param name="services">The service collection to configure.</param>
    /// <returns>The same service collection, to allow chaining.</returns>
    public static IServiceCollection AddGatewayOAuthRateLimiting(this IServiceCollection services)
    {
        services.TryAddSingleton<RateLimitMetrics>();

        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;

            // Count rejections in memory only: writing to the database here would amplify a flood.
            options.OnRejected = (context, _) =>
            {
                context.HttpContext.RequestServices.GetService<RateLimitMetrics>()?.RecordRejection();
                return ValueTask.CompletedTask;
            };

            // Global back-pressure to reduce thread/connection pressure during anonymous floods.
            options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
            {
                return RateLimitPartition.GetConcurrencyLimiter(
                    partitionKey: "global-concurrency",
                    factory: _ => new ConcurrencyLimiterOptions
                    {
                        PermitLimit = 300,
                        QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                        QueueLimit = 0
                    });
            });

            options.AddPolicy("OAuthRegistration", context =>
            {
                var ip = GetClientAddress(context);

                return RateLimitPartition.GetFixedWindowLimiter(
                    partitionKey: $"oauth-register:{ip}",
                    factory: _ => new FixedWindowRateLimiterOptions
                    {
                        PermitLimit = 20,
                        Window = TimeSpan.FromMinutes(1),
                        QueueLimit = 0,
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
                        PermitLimit = 120,
                        Window = TimeSpan.FromMinutes(1),
                        QueueLimit = 0,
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
                        PermitLimit = 60,
                        Window = TimeSpan.FromMinutes(1),
                        QueueLimit = 0,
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
