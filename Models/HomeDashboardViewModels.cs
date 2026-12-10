namespace HQ.MCPGateway.Models;

public sealed class HomeDashboardViewModel
{
    public string SearchQuery { get; set; } = string.Empty;
    public int ActiveMcpConnections { get; set; }
    public int CallsToday { get; set; }
    public int PolicyViolationsTotal { get; set; }

    public int BlockedTools { get; set; }
    public int UnauthorizedServers { get; set; }
    public int OverprivilegedAccess { get; set; }

    public List<DashboardTopUser> TopUsers { get; set; } = [];
    public List<DashboardChartPoint> CallVolumePoints { get; set; } = [];
    public List<DashboardActivityRow> RecentActivity { get; set; } = [];
}

public sealed class DashboardTopUser
{
    public string Subject { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public int Count { get; set; }
}

public sealed class DashboardChartPoint
{
    public int Hour { get; set; }
    public int Count { get; set; }
}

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
