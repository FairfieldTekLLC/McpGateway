using System.Globalization;
using System.Text.Json;
using HQ.MCPGateway.Data;
using Microsoft.EntityFrameworkCore;
using OpenIddict.EntityFrameworkCore.Models;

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
    private const int BatchSize = 200;

    // Property name, with JSON quotes, as it appears in the serialized application properties.
    public const string DynamicRegistrationMarker = "\"hq_dynamic_registration\"";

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

        var apps = db.Set<OpenIddictEntityFrameworkCoreApplication>();
        var cutoff = DateTimeOffset.UtcNow.AddDays(-RetentionDays);

        var removed = 0;
        string? lastId = null;

        // Page through unused dynamic registrations by key; the registration date is read from the
        // properties JSON in memory so the query does not depend on provider-specific JSON functions.
        while (true)
        {
            var after = lastId;
            var batch = await apps.AsNoTracking()
                .Where(a => a.Properties != null && a.Properties.Contains(DynamicRegistrationMarker)
                            && !a.Authorizations.Any() && !a.Tokens.Any()
                            && (after == null || string.Compare(a.Id, after) > 0))
                .OrderBy(a => a.Id)
                .Select(a => new { a.Id, a.Properties })
                .Take(BatchSize)
                .ToListAsync(ct);

            if (batch.Count == 0)
                break;

            lastId = batch[^1].Id;

            var stale = batch.Where(a => IsStale(a.Properties, cutoff)).Select(a => a.Id).ToList();
            if (stale.Count > 0)
            {
                // Re-check usage in the delete so a client used since the read is kept.
                removed += await apps
                    .Where(a => stale.Contains(a.Id) && !a.Authorizations.Any() && !a.Tokens.Any())
                    .ExecuteDeleteAsync(ct);
            }

            if (batch.Count < BatchSize)
                break;
        }

        if (removed > 0)
        {
            logger.LogInformation(
                "Removed {Count} stale dynamic OAuth registrations older than {RetentionDays} days.",
                removed,
                RetentionDays);
        }
    }

    private static bool IsStale(string? properties, DateTimeOffset cutoff)
    {
        if (string.IsNullOrWhiteSpace(properties))
            return false;

        try
        {
            using var document = JsonDocument.Parse(properties);
            var root = document.RootElement;

            return root.ValueKind == JsonValueKind.Object
                   && root.TryGetProperty("hq_dynamic_registration", out var flag)
                   && flag.ValueKind == JsonValueKind.True
                   && root.TryGetProperty("hq_dynamic_registered_utc", out var registered)
                   && registered.ValueKind == JsonValueKind.String
                   && DateTimeOffset.TryParse(registered.GetString(), CultureInfo.InvariantCulture,
                       DateTimeStyles.RoundtripKind, out var registeredUtc)
                   && registeredUtc < cutoff;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
