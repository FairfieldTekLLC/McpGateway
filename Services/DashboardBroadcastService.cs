using HQ.MCPGateway.Models;
using Microsoft.AspNetCore.SignalR;

namespace HQ.MCPGateway.Services;

/// <summary>
/// Background service that periodically builds the home-dashboard snapshot and broadcasts it to all
/// <see cref="DashboardHub"/> clients.
/// </summary>
/// <remarks>
/// Runs a <see cref="PeriodicTimer"/> every 20 seconds. Each tick creates a DI scope to resolve
/// <see cref="IHomeDashboardDataService"/>, converts the result with <see cref="HomeDashboardDataService.ToUpdateDto"/>,
/// and sends it as <c>dashboard:update</c>. Failures are logged and do not stop the loop.
/// </remarks>
/// <param name="scopeFactory">Creates a scope per tick so scoped services can be resolved.</param>
/// <param name="hubContext">Hub context used to send messages to clients.</param>
/// <param name="logger">Logger for failed broadcast ticks.</param>
public sealed class DashboardBroadcastService(
    IServiceScopeFactory scopeFactory,
    IHubContext<DashboardHub> hubContext,
    ILogger<DashboardBroadcastService> logger) : BackgroundService
{
    /// <summary>
    /// Runs the broadcast loop until the host requests shutdown.
    /// </summary>
    /// <param name="stoppingToken">Signaled when the host is shutting down.</param>
    /// <returns>A task that completes when the loop exits.</returns>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(20));

        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                // Skip the expensive snapshot build when no dashboard clients are connected.
                if (DashboardHub.ConnectionCount <= 0)
                    continue;

                using var scope = scopeFactory.CreateScope();
                var dashboardData = scope.ServiceProvider.GetRequiredService<IHomeDashboardDataService>();

                var model = await dashboardData.BuildAsync(null, stoppingToken);
                var payload = HomeDashboardDataService.ToUpdateDto(model);

                await hubContext.Clients.All.SendAsync("dashboard:update", payload, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Dashboard broadcast tick failed.");
            }
        }
    }
}
