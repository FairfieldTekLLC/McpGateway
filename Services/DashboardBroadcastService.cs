using HQ.MCPGateway.Models;
using Microsoft.AspNetCore.SignalR;

namespace HQ.MCPGateway.Services;

public sealed class DashboardBroadcastService(
    IServiceScopeFactory scopeFactory,
    IHubContext<DashboardHub> hubContext,
    ILogger<DashboardBroadcastService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(20));

        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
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
