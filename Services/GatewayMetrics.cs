using System.Diagnostics.Metrics;

namespace HQ.MCPGateway.Services;

/// <summary>
/// OpenTelemetry-compatible instruments published through the built-in <see cref="Meter"/> API.
/// Any metrics exporter registered with the host can subscribe to the <see cref="MeterName"/> meter.
/// </summary>
public static class GatewayMetrics
{
    /// <summary>The meter name to subscribe to in an exporter.</summary>
    public const string MeterName = "HQ.MCPGateway";

    private static readonly Meter Meter = new(MeterName, "1.0.0");

    /// <summary>Requests rejected by the OAuth endpoint rate limiter.</summary>
    public static readonly Counter<long> RateLimitRejections =
        Meter.CreateCounter<long>("mcpgateway.rate_limit.rejections", unit: "{request}",
            description: "Requests rejected by the rate limiter.");
}
