using HQ.MCPGateway.Constants;
using HQ.MCPGateway.Models;
using HQ.MCPGateway.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace HQ.MCPGateway.Controllers;

[Authorize(Policy = AuthorizationPolicies.GatewayAdmin)]
public sealed class HomeController(IHomeDashboardDataService dashboardData) : Controller
{
    [HttpGet]
    public async Task<IActionResult> Index([FromQuery] string? q, CancellationToken ct)
    {
        var model = await dashboardData.BuildAsync(q, ct);
        return View(model);
    }

    [HttpGet("/api/dashboard")]
    public async Task<IActionResult> Dashboard([FromQuery] string? q, CancellationToken ct)
    {
        var model = await dashboardData.BuildAsync(q, ct);
        var update = HomeDashboardDataService.ToUpdateDto(model);

        return Ok(new
        {
            activeMcpConnections = update.ActiveMcpConnections,
            callsToday = update.CallsToday,
            policyViolationsTotal = update.PolicyViolationsTotal,
            blockedTools = update.BlockedTools,
            failedCallsToday = update.FailedCallsToday,
            errorRatePercent = update.ErrorRatePercent,
            rateLimitHitsToday = update.RateLimitHitsToday,
            avgLatencyMs = update.AvgLatencyMs,
            p95LatencyMs = update.P95LatencyMs,
            avgRequestBytes = update.AvgRequestBytes,
            avgResponseBytes = update.AvgResponseBytes,
            totalPayloadBytes = update.TotalPayloadBytes,
            serverHealth = update.ServerHealth,
            topUsers = update.TopUsers.Select(u => new
            {
                u.Subject,
                u.DisplayName,
                u.Count
            }),
            callVolumePoints = update.CallVolumePoints.Select(p => new
            {
                p.Hour,
                p.Count
            }),
            recentActivity = update.RecentActivity.Select(a => new
            {
                timestamp = a.Timestamp,
                a.UserLabel,
                a.ServerLabel,
                a.ToolLabel,
                a.Action,
                a.Risk,
                a.Status
            })
        });
    }

    [HttpGet("/api/dashboard/blocked-tools")]
    public async Task<IActionResult> BlockedTools([FromQuery] int take = 100, CancellationToken ct = default)
    {
        var rows = await dashboardData.GetBlockedToolRecordsAsync(take, ct);
        return Ok(rows.Select(r => new
        {
            timestamp = r.Timestamp,
            r.UserLabel,
            r.ServerLabel,
            r.ToolLabel,
            r.Action,
            r.ErrorCode
        }));
    }
}
