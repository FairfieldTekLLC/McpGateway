using HQ.MCPGateway.Constants;
using HQ.MCPGateway.Models;
using HQ.MCPGateway.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace HQ.MCPGateway.Controllers;

/// <summary>
/// Serves the administrator dashboard page and its JSON data endpoints.
/// </summary>
/// <param name="dashboardData">Service that builds dashboard view models and blocked-tool records.</param>
/// <seealso cref="HomeDashboardDataService"/>
[Authorize(AuthenticationSchemes = AuthSchemes.Cookies)]
public sealed class HomeController(
    IHomeDashboardDataService dashboardData,
    IAuthorizationService authorization) : Controller
{
    /// <summary>
    /// Renders the administrator dashboard page.
    /// </summary>
    /// <param name="q">Optional search text used to filter dashboard data.</param>
    /// <param name="ct">Token that cancels the data build.</param>
    /// <returns>The dashboard view populated with a <see cref="HomeDashboardViewModel"/>.</returns>
    [HttpGet]
    public async Task<IActionResult> Index([FromQuery] string? q, CancellationToken ct)
    {
        // Regular users have no dashboard; send them to their connections page.
        if (!(await authorization.AuthorizeAsync(User, AuthorizationPolicies.GatewayAdmin)).Succeeded)
            return RedirectToAction("Index", "Connections");

        var model = await dashboardData.BuildAsync(q, ct);
        return View(model);
    }

    /// <summary>
    /// Returns the dashboard metrics as camel-case JSON for live updates.
    /// </summary>
    /// <param name="q">Optional search text used to filter dashboard data.</param>
    /// <param name="ct">Token that cancels the data build.</param>
    /// <returns>An <see cref="OkObjectResult"/> containing connection, error, latency, payload, health, user, chart, and activity data.</returns>
    /// <seealso cref="HomeDashboardDataService.ToUpdateDto"/>
    [HttpGet("/api/dashboard")]
    [Authorize(Policy = AuthorizationPolicies.GatewayAdmin)]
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

    /// <summary>
    /// Returns recent denied tool calls for the dashboard.
    /// </summary>
    /// <param name="take">Maximum number of records to return. Defaults to 100.</param>
    /// <param name="ct">Token that cancels the query.</param>
    /// <returns>An <see cref="OkObjectResult"/> containing timestamp, user, server, tool, action, and error code for each row.</returns>
    [HttpGet("/api/dashboard/blocked-tools")]
    [Authorize(Policy = AuthorizationPolicies.GatewayAdmin)]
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
