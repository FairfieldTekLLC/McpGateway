using HQ.MCPGateway.Data;
using HQ.MCPGateway.Models;
using Microsoft.EntityFrameworkCore;

namespace HQ.MCPGateway.Services;

public sealed class HomeDashboardDataService(GatewayDb db) : IHomeDashboardDataService
{
    public async Task<HomeDashboardViewModel> BuildAsync(string? query, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        var dayStartUtc = new DateTimeOffset(now.Year, now.Month, now.Day, 0, 0, 0, TimeSpan.Zero);

        var recentAudits = await db.Audits
            .AsNoTracking()
            .Where(a => a.OccurredAt >= dayStartUtc.AddDays(-1))
            .OrderByDescending(a => a.OccurredAt)
            .Take(500)
            .ToListAsync(ct);

        var users = await db.SecurityUsers
            .AsNoTracking()
            .ToListAsync(ct);

        var servers = await db.Servers
            .AsNoTracking()
            .ToDictionaryAsync(s => s.Id, s => s.Name, ct);

        var tools = await db.Tools
            .AsNoTracking()
            .Select(t => new { t.Id, t.Name, t.McpServerId })
            .ToListAsync(ct);

        var toolMap = tools.ToDictionary(t => t.Id, t => (t.Name, t.McpServerId));
        var userMap = users.ToDictionary(u => u.Subject, u =>
            string.IsNullOrWhiteSpace(u.DisplayName) ? u.Subject : u.DisplayName!);

        var callsToday = recentAudits.Count(a =>
            a.OccurredAt >= dayStartUtc &&
            string.Equals(a.EventCode, "TOOLS_CALL_COMPLETED", StringComparison.OrdinalIgnoreCase));

        var activeConnectionCutoff = now.AddMinutes(-10);
        var activeConnections = users.Count(u =>
            u.LastMcpSeenUtc.HasValue && u.LastMcpSeenUtc.Value >= activeConnectionCutoff);

        var topUsers = recentAudits
            .Where(a => a.ToolId.HasValue)
            .GroupBy(a => a.PrincipalObjectId)
            .Select(g => new DashboardTopUser
            {
                Subject = g.Key,
                DisplayName = userMap.TryGetValue(g.Key, out var label) ? label : g.Key,
                Count = g.Count()
            })
            .OrderByDescending(x => x.Count)
            .Take(5)
            .ToList();

        var byHour = recentAudits
            .Where(a => a.OccurredAt >= dayStartUtc)
            .GroupBy(a => a.OccurredAt.Hour)
            .ToDictionary(g => g.Key, g => g.Count());

        var chartPoints = Enumerable.Range(0, 24)
            .Select(hour => new DashboardChartPoint
            {
                Hour = hour,
                Count = byHour.TryGetValue(hour, out var count) ? count : 0
            })
            .ToList();

        var filtered = string.IsNullOrWhiteSpace(query)
            ? recentAudits
            : recentAudits.Where(a =>
            {
                var userLabel = userMap.TryGetValue(a.PrincipalObjectId, out var label) ? label : a.PrincipalObjectId;

                var toolLabel = "(n/a)";
                var serverLabel = "Unknown Server";
                if (a.ToolId.HasValue && toolMap.TryGetValue(a.ToolId.Value, out var toolInfo))
                {
                    toolLabel = toolInfo.Name;
                    serverLabel = servers.TryGetValue(toolInfo.McpServerId, out var serverName)
                        ? serverName
                        : "Unknown Server";
                }

                return (userLabel?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false)
                       || (toolLabel?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false)
                       || (serverLabel?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false)
                       || (a.EventCode?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false)
                       || (a.ErrorCode?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false)
                       || (a.ErrorType?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false);
            }).ToList();

        var recentRows = filtered
            .Where(a => a.ToolId.HasValue)
            .Take(12)
            .Select(a =>
            {
                var toolLabel = "(n/a)";
                var serverLabel = "Unknown Server";
                if (a.ToolId.HasValue && toolMap.TryGetValue(a.ToolId.Value, out var toolInfo))
                {
                    toolLabel = toolInfo.Name;
                    serverLabel = servers.TryGetValue(toolInfo.McpServerId, out var serverName)
                        ? serverName
                        : "Unknown Server";
                }

                var action = string.Equals(a.EventCode, "TOOLS_CALL_COMPLETED", StringComparison.OrdinalIgnoreCase)
                    ? "Tool Call"
                    : (a.EventCode ?? "Event");

                var risk = a.Success ? "low" : "high";
                var status = a.Success ? "allowed" : "blocked";

                return new DashboardActivityRow
                {
                    Timestamp = a.OccurredAt,
                    UserLabel = userMap.TryGetValue(a.PrincipalObjectId, out var label) ? label : a.PrincipalObjectId,
                    ServerLabel = serverLabel,
                    ToolLabel = toolLabel,
                    Action = action,
                    Risk = risk,
                    Status = status
                };
            })
            .ToList();

        var blockedTools = recentAudits.Count(a =>
            !a.Success &&
            string.Equals(a.ErrorCode, "DOWNSTREAM_FAILURE", StringComparison.OrdinalIgnoreCase));

        var unauthorizedServers = recentAudits.Count(a =>
            !a.Success &&
            string.Equals(a.EventCode, "UPSTREAM_OAUTH_MISSING_TOKEN", StringComparison.OrdinalIgnoreCase));

        var overprivilegedAccess = recentAudits.Count(a =>
            !a.Success &&
            string.Equals(a.EventCode, "UPSTREAM_OAUTH_REFRESH", StringComparison.OrdinalIgnoreCase));

        return new HomeDashboardViewModel
        {
            SearchQuery = query ?? string.Empty,
            ActiveMcpConnections = activeConnections,
            CallsToday = callsToday,
            BlockedTools = blockedTools,
            UnauthorizedServers = unauthorizedServers,
            OverprivilegedAccess = overprivilegedAccess,
            PolicyViolationsTotal = blockedTools + unauthorizedServers + overprivilegedAccess,
            TopUsers = topUsers,
            CallVolumePoints = chartPoints,
            RecentActivity = recentRows
        };
    }

    public async Task<List<BlockedToolRecordDto>> GetBlockedToolRecordsAsync(int take, CancellationToken ct)
    {
        take = take <= 0 ? 50 : Math.Min(take, 500);

        var rows = await db.Audits
            .AsNoTracking()
            .Where(a =>
                !a.Success &&
                a.ToolId.HasValue &&
                a.ErrorCode != null &&
                a.ErrorCode.ToUpper() == "DOWNSTREAM_FAILURE")
            .OrderByDescending(a => a.OccurredAt)
            .Take(take)
            .Select(a => new
            {
                a.OccurredAt,
                a.PrincipalObjectId,
                a.ToolId,
                a.EventCode,
                a.ErrorCode
            })
            .ToListAsync(ct);

        var userMap = await db.SecurityUsers
            .AsNoTracking()
            .ToDictionaryAsync(
                u => u.Subject,
                u => string.IsNullOrWhiteSpace(u.DisplayName) ? u.Subject : u.DisplayName!,
                ct);

        var toolLookup = await db.Tools
            .AsNoTracking()
            .Select(t => new { t.Id, t.Name, t.McpServerId })
            .ToListAsync(ct);

        var serverMap = await db.Servers
            .AsNoTracking()
            .ToDictionaryAsync(s => s.Id, s => s.Name, ct);

        var toolMap = toolLookup.ToDictionary(t => t.Id, t => (t.Name, t.McpServerId));

        return rows.Select(a =>
        {
            var toolLabel = "(n/a)";
            var serverLabel = "Unknown Server";

            if (a.ToolId.HasValue && toolMap.TryGetValue(a.ToolId.Value, out var toolInfo))
            {
                toolLabel = toolInfo.Name;
                serverLabel = serverMap.TryGetValue(toolInfo.McpServerId, out var serverName)
                    ? serverName
                    : "Unknown Server";
            }

            return new BlockedToolRecordDto
            {
                Timestamp = a.OccurredAt,
                UserLabel = userMap.TryGetValue(a.PrincipalObjectId, out var label) ? label : a.PrincipalObjectId,
                ServerLabel = serverLabel,
                ToolLabel = toolLabel,
                Action = string.Equals(a.EventCode, "TOOLS_CALL_FAILED", StringComparison.OrdinalIgnoreCase)
                    ? "Tool Call"
                    : (a.EventCode ?? "Event"),
                ErrorCode = a.ErrorCode ?? "DOWNSTREAM_FAILURE"
            };
        }).ToList();
    }

    public static HomeDashboardUpdateDto ToUpdateDto(HomeDashboardViewModel model)
    {
        return new HomeDashboardUpdateDto
        {
            ActiveMcpConnections = model.ActiveMcpConnections,
            CallsToday = model.CallsToday,
            PolicyViolationsTotal = model.PolicyViolationsTotal,
            BlockedTools = model.BlockedTools,
            UnauthorizedServers = model.UnauthorizedServers,
            OverprivilegedAccess = model.OverprivilegedAccess,
            TopUsers = model.TopUsers,
            CallVolumePoints = model.CallVolumePoints,
            RecentActivity = model.RecentActivity
        };
    }
}
