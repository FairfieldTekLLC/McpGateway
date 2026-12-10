namespace HQ.MCPGateway.Models;

public sealed class HomeDashboardUpdateDto
{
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
