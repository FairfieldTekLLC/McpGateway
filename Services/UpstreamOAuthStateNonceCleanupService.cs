using HQ.MCPGateway.Data;
using Microsoft.EntityFrameworkCore;

namespace HQ.MCPGateway.Services;

public sealed class UpstreamOAuthStateNonceCleanupService(
    IServiceScopeFactory scopeFactory,
    IConfiguration configuration,
    ILogger<UpstreamOAuthStateNonceCleanupService> logger)
    : BackgroundService
{
    // Configurable via UpstreamOAuth:NonceCleanupIntervalMinutes. Defaults to 15 minutes; minimum 1.
    private const string IntervalKey = "UpstreamOAuth:NonceCleanupIntervalMinutes";
    private const int DefaultIntervalMinutes = 15;

    private TimeSpan CleanupInterval =>
        TimeSpan.FromMinutes(Math.Max(1, configuration.GetValue(IntervalKey, DefaultIntervalMinutes)));

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(CleanupInterval);

        try
        {
            do
            {
                try
                {
                    await RunCleanupAsync(stoppingToken);
                }
                catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
                {
                    // A failed run is logged and retried on the next tick, not immediately.
                    logger.LogError(ex, "Upstream OAuth state nonce cleanup failed.");
                }
            } while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Host is shutting down.
        }
    }

    private async Task RunCleanupAsync(CancellationToken ct)
    {
        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GatewayDb>();

        var removed = await db.UpstreamOAuthStateNonces
            .Where(x => x.ExpiresUtc < DateTimeOffset.UtcNow)
            .ExecuteDeleteAsync(ct);

        if (removed > 0)
        {
            logger.LogInformation(
                "Removed {Count} expired upstream OAuth state nonces.",
                removed);
        }
    }
}
