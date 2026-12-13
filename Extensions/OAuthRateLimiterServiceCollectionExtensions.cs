using System.Threading.RateLimiting;
using HQ.MCPGateway.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace HQ.MCPGateway.Extensions;

public static class OAuthRateLimiterServiceCollectionExtensions
{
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
