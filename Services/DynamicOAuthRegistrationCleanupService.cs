using System.Globalization;
using System.Text.Json;
using HQ.MCPGateway.Data;
using Microsoft.EntityFrameworkCore;
using OpenIddict.EntityFrameworkCore.Models;

namespace HQ.MCPGateway.Services;

/// <summary>
/// Background service that removes dynamic OAuth client registrations that were never used and are older than the retention period.
/// </summary>
/// <param name="scopeFactory">Creates a scope per cleanup pass so the database context is scoped correctly.</param>
/// <param name="configuration">Supplies retention and interval overrides under the <c>OAuth</c> section.</param>
/// <param name="logger">Logger for cleanup results and failures.</param>
/// <seealso cref="DynamicRegistrationMarker"/>
public sealed class DynamicOAuthRegistrationCleanupService(
    IServiceScopeFactory scopeFactory,
    IConfiguration configuration,
    ILogger<DynamicOAuthRegistrationCleanupService> logger)
    : BackgroundService
{
    /// <summary>Default number of days an unused dynamic registration is kept.</summary>
    private const int DefaultRetentionDays = 30;

    /// <summary>Default number of minutes between cleanup passes.</summary>
    private const int DefaultIntervalMinutes = 60;

    /// <summary>Number of applications read per page during cleanup.</summary>
    private const int BatchSize = 200;

    /// <summary>
    /// Property name, with JSON quotes, as it appears in the serialized application properties.
    /// </summary>
    public const string DynamicRegistrationMarker = "\"hq_dynamic_registration\"";

    /// <summary>
    /// Retention period in days, from configuration, with a minimum of one day.
    /// </summary>
    private int RetentionDays => Math.Max(
        1,
        configuration.GetValue("OAuth:DynamicRegistrationRetentionDays", DefaultRetentionDays));

    /// <summary>
    /// Interval between cleanup passes, from configuration, with a minimum of five minutes.
    /// </summary>
    private TimeSpan CleanupInterval => TimeSpan.FromMinutes(Math.Max(
        5,
        configuration.GetValue("OAuth:DynamicRegistrationCleanupIntervalMinutes", DefaultIntervalMinutes)));

    /// <summary>
    /// Runs cleanup passes on each timer tick until the host stops.
    /// </summary>
    /// <param name="stoppingToken">Token signaled when the host is shutting down.</param>
    /// <returns>A task that completes when the loop exits.</returns>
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

    /// <summary>
    /// Performs one cleanup pass. Pages through candidate applications by id, re-checks usage before each delete,
    /// and logs the number removed.
    /// </summary>
    /// <param name="ct">Token used to cancel the pass.</param>
    /// <returns>A task that completes when the pass finishes.</returns>
    /// <seealso cref="IsStale"/>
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

    /// <summary>
    /// Determines whether the serialized application properties mark a dynamic registration older than the cutoff.
    /// </summary>
    /// <param name="properties">The JSON properties of the OpenIddict application; may be <c>null</c>.</param>
    /// <param name="cutoff">The registration date before which a registration is stale.</param>
    /// <returns><c>true</c> when the registration is flagged and its registration time is before <paramref name="cutoff"/>.</returns>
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
