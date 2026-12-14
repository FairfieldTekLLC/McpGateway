namespace HQ.MCPGateway.Models;

/// <summary>
/// Model for the home dashboard page. It holds summary metrics, server health, top users, chart points, and recent activity.
/// </summary>
public sealed class HomeDashboardViewModel
{
    public string SearchQuery { get; set; } = string.Empty;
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

/// <summary>
/// A user ranked by tool call volume on the dashboard.
/// </summary>
public sealed class DashboardTopUser
{
    public string Subject { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public int Count { get; set; }
}

/// <summary>
/// Health summary for one MCP server on the dashboard.
/// </summary>
public sealed class DashboardServerHealth
{
    public int ServerId { get; set; }
    public string Name { get; set; } = "";

    /// <summary>One of: healthy, degraded, down, no data, disabled.</summary>
    public string Status { get; set; } = "no data";
    public int Calls { get; set; }
    public int Failures { get; set; }
    public double? AvailabilityPercent { get; set; }
    public long? AvgLatencyMs { get; set; }
    public DateTimeOffset? LastCallUtc { get; set; }
}

/// <summary>
/// One hourly call-count point for the dashboard volume chart.
/// </summary>
public sealed class DashboardChartPoint
{
    /// <summary>Gets or sets the hour of day, from 0 to 23.</summary>
    public int Hour { get; set; }

    /// <summary>Gets or sets the number of calls in that hour.</summary>
    public int Count { get; set; }
}

/// <summary>
/// One row in the dashboard's recent activity table.
/// </summary>
public sealed class DashboardActivityRow
{
    public DateTimeOffset Timestamp { get; set; }
    public string UserLabel { get; set; } = "Unknown";
    public string ServerLabel { get; set; } = "Unknown Server";
    public string ToolLabel { get; set; } = "(n/a)";
    public string Action { get; set; } = "Tool Call";
    public string Risk { get; set; } = "low";
    public string Status { get; set; } = "allowed";
}
