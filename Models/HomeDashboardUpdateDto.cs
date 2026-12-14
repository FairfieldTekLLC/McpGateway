namespace HQ.MCPGateway.Models;

/// <summary>
/// Payload pushed to the dashboard client to refresh live metrics, server health, and activity.
/// </summary>
/// <seealso cref="HomeDashboardViewModel"/>
public sealed class HomeDashboardUpdateDto
{
    public int ActiveMcpConnections { get; set; }
    public int CallsToday { get; set; }
    public int PolicyViolationsTotal { get; set; }
    public int BlockedTools { get; set; }

    public int FailedCallsToday { get; set; }
    public double ErrorRatePercent { get; set; }
    public long RateLimitHitsToday { get; set; }

    public long? AvgLatencyMs { get; set; }
    public long? P95LatencyMs { get; set; }

    public long? AvgRequestBytes { get; set; }
    public long? AvgResponseBytes { get; set; }
    public long TotalPayloadBytes { get; set; }

    public List<DashboardServerHealth> ServerHealth { get; set; } = [];

    public List<DashboardTopUser> TopUsers { get; set; } = [];
    public List<DashboardChartPoint> CallVolumePoints { get; set; } = [];
    public List<DashboardActivityRow> RecentActivity { get; set; } = [];
}
