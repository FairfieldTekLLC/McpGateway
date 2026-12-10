using HQ.MCPGateway.Data;
using Microsoft.EntityFrameworkCore;

namespace HQ.MCPGateway.Services;

// Removes stale dynamic registrations that were never used.
public sealed class DynamicOAuthRegistrationCleanupService(
    IServiceScopeFactory scopeFactory,
    IConfiguration configuration,
    ILogger<DynamicOAuthRegistrationCleanupService> logger)
    : BackgroundService
{
    private const int DefaultRetentionDays = 30;
    private const int DefaultIntervalMinutes = 60;

    private int RetentionDays => Math.Max(
        1,
        configuration.GetValue("OAuth:DynamicRegistrationRetentionDays", DefaultRetentionDays));

    private TimeSpan CleanupInterval => TimeSpan.FromMinutes(Math.Max(
        5,
        configuration.GetValue("OAuth:DynamicRegistrationCleanupIntervalMinutes", DefaultIntervalMinutes)));

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(CleanupInterval);

        try
        {
            do
            {
                try
                {
                    await CleanupAsync(stoppingToken);
                }
                catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
                {
                    logger.LogError(ex, "Dynamic OAuth registration cleanup failed.");
                }
            } while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Host is shutting down.
        }
    }

    private async Task CleanupAsync(CancellationToken ct)
    {
        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<GatewayDb>();

        var cutoff = DateTimeOffset.UtcNow.AddDays(-RetentionDays).ToString("O");

        var removed = await db.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE a
            FROM OpenIddictApplications a
            WHERE JSON_VALUE(a.Properties, '$.hq_dynamic_registration') = 'true'
              AND TRY_CONVERT(datetimeoffset, JSON_VALUE(a.Properties, '$.hq_dynamic_registered_utc')) < {cutoff}
              AND NOT EXISTS (
                    SELECT 1
                    FROM OpenIddictAuthorizations au
                    WHERE au.ApplicationId = a.Id)
              AND NOT EXISTS (
                    SELECT 1
                    FROM OpenIddictTokens t
                    WHERE t.ApplicationId = a.Id);
            """, ct);

        if (removed > 0)
        {
            logger.LogInformation(
                "Removed {Count} stale dynamic OAuth registrations older than {RetentionDays} days.",
                removed,
                RetentionDays);
        }
    }
}
