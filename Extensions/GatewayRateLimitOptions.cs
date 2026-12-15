namespace HQ.MCPGateway.Extensions;

/// <summary>
/// Rate limiter settings bound from the <c>RateLimiting</c> configuration section.
/// Defaults match the previously hard-coded values.
/// </summary>
public sealed class GatewayRateLimitOptions
{
    public const string SectionName = "RateLimiting";

    /// <summary>Minimum seconds between rejection log entries per policy. 0 logs every rejection.</summary>
    public int LogThrottleSeconds { get; set; } = 5;

    /// <summary>Global cap on in-flight requests.</summary>
    public ConcurrencyPolicyOptions GlobalConcurrency { get; set; } = new() { PermitLimit = 300, QueueLimit = 0 };

    /// <summary>Per-IP limit for OAuth dynamic client registration.</summary>
    public FixedWindowPolicyOptions OAuthRegistration { get; set; } = new() { PermitLimit = 20, WindowSeconds = 60, QueueLimit = 0 };

    /// <summary>Per-IP limit for OAuth authorize requests.</summary>
    public FixedWindowPolicyOptions OAuthAuthorize { get; set; } = new() { PermitLimit = 120, WindowSeconds = 60, QueueLimit = 0 };

    /// <summary>Per-IP limit for OAuth token requests.</summary>
    public FixedWindowPolicyOptions OAuthToken { get; set; } = new() { PermitLimit = 60, WindowSeconds = 60, QueueLimit = 0 };

    public sealed class ConcurrencyPolicyOptions
    {
        public int PermitLimit { get; set; }
        public int QueueLimit { get; set; }
    }

    public sealed class FixedWindowPolicyOptions
    {
        public int PermitLimit { get; set; }
        public int WindowSeconds { get; set; }
        public int QueueLimit { get; set; }
    }
}
