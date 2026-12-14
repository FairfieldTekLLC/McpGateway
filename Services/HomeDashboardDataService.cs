using System.Linq.Expressions;
using HQ.MCPGateway.Data;
using HQ.MCPGateway.Models;
using Microsoft.EntityFrameworkCore;

namespace HQ.MCPGateway.Services;

/// <summary>
/// Builds the home dashboard from audit, user, server, and tool data, and lists recent blocked-tool records.
/// </summary>
/// <param name="db">The gateway database context used for read-only queries.</param>
/// <param name="rateLimits">Source of rate-limit rejection counts for the current UTC day.</param>
/// <seealso cref="IHomeDashboardDataService"/>
/// <seealso cref="RateLimitMetrics"/>
/// <seealso cref="GatewayService"/>
public sealed class HomeDashboardDataService(GatewayDb db, RateLimitMetrics rateLimits) : IHomeDashboardDataService
{
    /// <summary>Audit event code for a tool call that has started.</summary>
    private const string EventStarted = "TOOLS_CALL_STARTED";

    /// <summary>Audit event code for a tool call that completed successfully.</summary>
    /// <seealso cref="GatewayService"/>
    private const string EventCompleted = "TOOLS_CALL_COMPLETED";

    /// <summary>Audit event code for a tool call that failed definitively.</summary>
    private const string EventFailed = "TOOLS_CALL_FAILED";

    /// <summary>Audit event code for a tool call whose downstream outcome is unknown.</summary>
    private const string EventInDoubt = "TOOLS_CALL_IN_DOUBT";

    /// <summary>
    /// Maximum number of recent audit rows scanned when filtering the activity log.
    /// The activity log only shows the latest rows, so the search scans a bounded window.
    /// </summary>
    private const int RecentActivityScanLimit = 500;

    /// <summary>Number of activity rows shown on the dashboard.</summary>
    private const int RecentActivityRows = 12;

    /// <summary>
    /// Availability percentage below which a server is reported as degraded. A server answering fewer than this share
    /// of today's calls is shown as degraded.
    /// </summary>
    private const double DegradedAvailabilityPercent = 95.0;

    /// <summary>
    /// Slim projection of an audit row. It leaves the large ResultJson and ContextJson columns in the database.
    /// </summary>
    /// <seealso cref="ExecutionAudit"/>
    private sealed record CallRow(
        DateTimeOffset OccurredAt,
        string PrincipalObjectId,
        int ToolId,
        bool Success,
        string? EventCode,
        string? ErrorCode,
        long? DurationMs,
        long? RequestBytes,
        long? ResponseBytes,
        bool? UpstreamResponded);

    /// <summary>
    /// Expression that projects an <see cref="ExecutionAudit"/> into a <see cref="CallRow"/> in the database query.
    /// </summary>
    /// <seealso cref="CallRow"/>
    private static readonly Expression<Func<ExecutionAudit, CallRow>> ToCallRow = a => new CallRow(
        a.OccurredAt,
        a.PrincipalObjectId,
        a.ToolId!.Value,
        a.Success,
        a.EventCode,
        a.ErrorCode,
        a.DurationMs,
        a.RequestBytes,
        a.ResponseBytes,
        a.UpstreamResponded);

    /// <summary>
    /// Builds the complete dashboard view model for the current UTC day, optionally filtering the recent activity list.
    /// </summary>
    /// <param name="query">Optional text matched against user, server, tool, event, and error labels; <c>null</c> applies no filter.</param>
    /// <param name="ct">Token used to cancel the operation.</param>
    /// <returns>A populated <see cref="HomeDashboardViewModel"/>.</returns>
    /// <seealso cref="IHomeDashboardDataService.BuildAsync"/>
    public async Task<HomeDashboardViewModel> BuildAsync(string? query, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        var dayStartUtc = new DateTimeOffset(now.Year, now.Month, now.Day, 0, 0, 0, TimeSpan.Zero);
        var recentCutoff = dayStartUtc.AddDays(-1);

        // Every tool-call row of the current UTC day. All "today" metrics are computed from this one set,
        // so they share the same window and are not capped.
        var todayCalls = await db.Audits
            .AsNoTracking()
            .Where(a => a.OccurredAt >= dayStartUtc && a.ToolId.HasValue)
            .Select(ToCallRow)
            .ToListAsync(ct);

        var recentCalls = await db.Audits
            .AsNoTracking()
            .Where(a => a.OccurredAt >= recentCutoff && a.ToolId.HasValue)
            .OrderByDescending(a => a.OccurredAt)
            .Take(RecentActivityScanLimit)
            .Select(ToCallRow)
            .ToListAsync(ct);

        var users = await db.SecurityUsers
            .AsNoTracking()
            .ToListAsync(ct);

        var servers = await db.Servers
            .AsNoTracking()
            .Select(s => new { s.Id, s.Name, s.Enabled })
            .ToListAsync(ct);

        var tools = await db.Tools
            .AsNoTracking()
            .Select(t => new { t.Id, t.Name, t.McpServerId })
            .ToListAsync(ct);

        var serverNames = servers.ToDictionary(s => s.Id, s => s.Name);
        var toolMap = tools.ToDictionary(t => t.Id, t => (t.Name, t.McpServerId));
        var userMap = users.ToDictionary(u => u.Subject, u =>
            string.IsNullOrWhiteSpace(u.DisplayName) ? u.Subject : u.DisplayName!);

        string UserLabel(string principal)
        {
            return userMap.TryGetValue(principal, out var label) ? label : principal;
        }

        (string Tool, string Server) Describe(int toolId)
        {
            if (!toolMap.TryGetValue(toolId, out var toolInfo))
                return ("(n/a)", "Unknown Server");

            return (toolInfo.Name,
                serverNames.TryGetValue(toolInfo.McpServerId, out var serverName) ? serverName : "Unknown Server");
        }

        var activeConnectionCutoff = now.AddMinutes(-10);
        var activeConnections = users.Count(u =>
            u.LastMcpSeenUtc.HasValue && u.LastMcpSeenUtc.Value >= activeConnectionCutoff);

        var completed = todayCalls.Where(c => Is(c.EventCode, EventCompleted)).ToList();
        var failedCalls = todayCalls.Count(IsFailed);
        var deniedCalls = todayCalls.Count(IsDenied);
        var finishedCalls = completed.Count + failedCalls;
        var rateLimitHits = rateLimits.CountSince(dayStartUtc);

        var topUsers = todayCalls
            .GroupBy(c => c.PrincipalObjectId)
            .Select(g => new DashboardTopUser
            {
                Subject = g.Key,
                DisplayName = UserLabel(g.Key),
                Count = g.Count()
            })
            .OrderByDescending(x => x.Count)
            .Take(5)
            .ToList();

        // Same definition as CallsToday: completed tool calls, bucketed by UTC hour.
        var byHour = completed
            .GroupBy(c => c.OccurredAt.Hour)
            .ToDictionary(g => g.Key, g => g.Count());

        var chartPoints = Enumerable.Range(0, 24)
            .Select(hour => new DashboardChartPoint
            {
                Hour = hour,
                Count = byHour.TryGetValue(hour, out var count) ? count : 0
            })
            .ToList();

        var durations = completed
            .Where(c => c.DurationMs.HasValue)
            .Select(c => c.DurationMs!.Value)
            .Order()
            .ToList();

        long? p95Latency = durations.Count == 0
            ? null
            : durations[(int)Math.Ceiling(durations.Count * 0.95) - 1];

        var requestSizes = todayCalls.Where(c => c.RequestBytes.HasValue).Select(c => c.RequestBytes!.Value).ToList();
        var responseSizes = todayCalls.Where(c => c.ResponseBytes.HasValue).Select(c => c.ResponseBytes!.Value).ToList();

        var callsByServer = todayCalls
            .Where(c => !IsDenied(c) && toolMap.ContainsKey(c.ToolId))
            .GroupBy(c => toolMap[c.ToolId].McpServerId)
            .ToDictionary(g => g.Key, g => g.ToList());

        var serverHealth = servers
            .OrderBy(s => s.Name, StringComparer.OrdinalIgnoreCase)
            .Select(s =>
            {
                var calls = callsByServer.TryGetValue(s.Id, out var list) ? list : new List<CallRow>();
                var measured = calls.Where(c => c.UpstreamResponded.HasValue).ToList();
                var latest = measured.OrderByDescending(c => c.OccurredAt).FirstOrDefault();
                var serverDurations = calls
                    .Where(c => Is(c.EventCode, EventCompleted) && c.DurationMs.HasValue)
                    .Select(c => c.DurationMs!.Value)
                    .ToList();

                double? availability = measured.Count == 0
                    ? null
                    : Math.Round(measured.Count(c => c.UpstreamResponded == true) * 100.0 / measured.Count, 1);

                string status;
                if (!s.Enabled) status = "disabled";
                else if (latest is null) status = "no data";
                else if (latest.UpstreamResponded == false) status = "down";
                else if (availability < DegradedAvailabilityPercent) status = "degraded";
                else status = "healthy";

                return new DashboardServerHealth
                {
                    ServerId = s.Id,
                    Name = s.Name,
                    Status = status,
                    Calls = calls.Count,
                    Failures = calls.Count(IsFailed),
                    AvailabilityPercent = availability,
                    AvgLatencyMs = AverageOrNull(serverDurations),
                    LastCallUtc = calls.Count == 0 ? null : calls.Max(c => c.OccurredAt)
                };
            })
            .ToList();

        var filtered = string.IsNullOrWhiteSpace(query)
            ? recentCalls
            : recentCalls.Where(a =>
            {
                var (toolLabel, serverLabel) = Describe(a.ToolId);

                return UserLabel(a.PrincipalObjectId).Contains(query, StringComparison.OrdinalIgnoreCase)
                       || toolLabel.Contains(query, StringComparison.OrdinalIgnoreCase)
                       || serverLabel.Contains(query, StringComparison.OrdinalIgnoreCase)
                       || (a.EventCode?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false)
                       || (a.ErrorCode?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false);
            }).ToList();

        var recentRows = filtered
            .Take(RecentActivityRows)
            .Select(a =>
            {
                var (toolLabel, serverLabel) = Describe(a.ToolId);
                var (risk, status) = Classify(a);

                return new DashboardActivityRow
                {
                    Timestamp = a.OccurredAt,
                    UserLabel = UserLabel(a.PrincipalObjectId),
                    ServerLabel = serverLabel,
                    ToolLabel = toolLabel,
                    Action = Is(a.EventCode, EventCompleted) ? "Tool Call" : (a.EventCode ?? "Event"),
                    Risk = risk,
                    Status = status
                };
            })
            .ToList();

        return new HomeDashboardViewModel
        {
            SearchQuery = query ?? string.Empty,
            ActiveMcpConnections = activeConnections,
            CallsToday = completed.Count,
            BlockedTools = deniedCalls,
            PolicyViolationsTotal = (int)Math.Min(int.MaxValue, deniedCalls + rateLimitHits),
            FailedCallsToday = failedCalls,
            ErrorRatePercent = finishedCalls == 0 ? 0 : Math.Round(failedCalls * 100.0 / finishedCalls, 1),
            RateLimitHitsToday = rateLimitHits,
            AvgLatencyMs = AverageOrNull(durations),
            P95LatencyMs = p95Latency,
            AvgRequestBytes = AverageOrNull(requestSizes),
            AvgResponseBytes = AverageOrNull(responseSizes),
            TotalPayloadBytes = requestSizes.Sum() + responseSizes.Sum(),
            ServerHealth = serverHealth,
            TopUsers = topUsers,
            CallVolumePoints = chartPoints,
            RecentActivity = recentRows
        };
    }

    /// <summary>
    /// Retrieves the most recent access-denied audit rows, resolved to user, server, and tool labels.
    /// </summary>
    /// <param name="take">The maximum number of records to return. Values of zero or less default to 50; values above 500 are capped at 500.</param>
    /// <param name="ct">Token used to cancel the operation.</param>
    /// <returns>A list of <see cref="BlockedToolRecordDto"/> items, newest first.</returns>
    /// <seealso cref="GatewayService.ErrorAccessDenied"/>
    /// <seealso cref="IHomeDashboardDataService.GetBlockedToolRecordsAsync"/>
    public async Task<List<BlockedToolRecordDto>> GetBlockedToolRecordsAsync(int take, CancellationToken ct)
    {
        take = take <= 0 ? 50 : Math.Min(take, 500);

        // Blocked = the gateway refused the call (tool missing, disabled or not granted to the caller).
        var rows = await db.Audits
            .AsNoTracking()
            .Where(a =>
                !a.Success &&
                a.ToolId.HasValue &&
                a.ErrorCode != null &&
                a.ErrorCode.ToUpper() == GatewayService.ErrorAccessDenied)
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
                Action = string.Equals(a.EventCode, GatewayService.EventDenied, StringComparison.OrdinalIgnoreCase)
                    ? "Tool Call"
                    : (a.EventCode ?? "Event"),
                ErrorCode = a.ErrorCode ?? GatewayService.ErrorAccessDenied
            };
        }).ToList();
    }

    /// <summary>
    /// Maps a dashboard view model to the reduced payload broadcast to live clients over SignalR.
    /// </summary>
    /// <param name="model">The source view model.</param>
    /// <returns>A <see cref="HomeDashboardUpdateDto"/> containing the live metrics.</returns>
    /// <seealso cref="DashboardBroadcastService"/>
    /// <seealso cref="DashboardHub"/>
    public static HomeDashboardUpdateDto ToUpdateDto(HomeDashboardViewModel model)
    {
        return new HomeDashboardUpdateDto
        {
            ActiveMcpConnections = model.ActiveMcpConnections,
            CallsToday = model.CallsToday,
            PolicyViolationsTotal = model.PolicyViolationsTotal,
            BlockedTools = model.BlockedTools,
            FailedCallsToday = model.FailedCallsToday,
            ErrorRatePercent = model.ErrorRatePercent,
            RateLimitHitsToday = model.RateLimitHitsToday,
            AvgLatencyMs = model.AvgLatencyMs,
            P95LatencyMs = model.P95LatencyMs,
            AvgRequestBytes = model.AvgRequestBytes,
            AvgResponseBytes = model.AvgResponseBytes,
            TotalPayloadBytes = model.TotalPayloadBytes,
            ServerHealth = model.ServerHealth,
            TopUsers = model.TopUsers,
            CallVolumePoints = model.CallVolumePoints,
            RecentActivity = model.RecentActivity
        };
    }

    /// <summary>
    /// Returns <c>true</c> when the event or error code equals the expected value, ignoring case.
    /// </summary>
    /// <param name="value">The code read from the audit row; may be <c>null</c>.</param>
    /// <param name="expected">The code to compare against.</param>
    /// <returns><c>true</c> when the values match.</returns>
    private static bool Is(string? value, string expected)
    {
        return string.Equals(value, expected, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Determines whether a call was denied by access control.
    /// </summary>
    /// <param name="call">The projected audit row.</param>
    /// <returns><c>true</c> when the error code is <see cref="GatewayService.ErrorAccessDenied"/>.</returns>
    private static bool IsDenied(CallRow call)
    {
        return Is(call.ErrorCode, GatewayService.ErrorAccessDenied);
    }

    /// <summary>
    /// Determines whether a call reached the upstream stage and did not complete, either by explicit failure or unknown outcome.
    /// </summary>
    /// <param name="call">The projected audit row.</param>
    /// <returns><c>true</c> when the event is <c>TOOLS_CALL_FAILED</c> or <c>TOOLS_CALL_IN_DOUBT</c>.</returns>
    /// <seealso cref="GatewayService"/>
    private static bool IsFailed(CallRow call)
    {
        return Is(call.EventCode, EventFailed) || Is(call.EventCode, EventInDoubt);
    }

    /// <summary>
    /// Assigns a risk level and a display status to an audit row.
    /// </summary>
    /// <param name="call">The projected audit row.</param>
    /// <returns>A tuple of risk (<c>low</c> or <c>high</c>) and status (<c>allowed</c>, <c>blocked</c>, <c>in progress</c>, or <c>failed</c>).</returns>
    private static (string Risk, string Status) Classify(CallRow call)
    {
        if (call.Success) return ("low", "allowed");
        if (IsDenied(call)) return ("high", "blocked");
        if (Is(call.EventCode, EventStarted)) return ("low", "in progress");
        return ("high", "failed");
    }

    /// <summary>
    /// Computes the rounded average of a set of values.
    /// </summary>
    /// <param name="values">The values to average.</param>
    /// <returns>The rounded average, or <c>null</c> when the collection is empty.</returns>
    private static long? AverageOrNull(IReadOnlyCollection<long> values)
    {
        return values.Count == 0 ? null : (long)Math.Round(values.Average());
    }
}
