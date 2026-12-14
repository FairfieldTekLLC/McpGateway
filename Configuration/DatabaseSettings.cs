using System.Text.Json.Nodes;
using HQ.MCPGateway.Data;
using HQ.MCPGateway.Models;
using Microsoft.EntityFrameworkCore;

namespace HQ.MCPGateway.Configuration;

/// <summary>
/// Persists application settings in <c>dbo.AppSettings</c> through EF Core, so the same code works for
/// every supported <see cref="DatabaseProvider"/>. Only <c>ConnectionStrings:Gateway</c>
/// remains in the data-folder appsettings.json, because it is required before the database can be opened.
/// Keys use colon-separated configuration paths; arrays are stored as <c>Key:0</c>, <c>Key:1</c>, ...
/// </summary>
public static class DatabaseSettings
{
    /// <summary>
    /// Default values applied when a key is not stored in the database. Currently enables migrations on startup.
    /// </summary>
    private static readonly Dictionary<string, string?> Defaults = new(StringComparer.Ordinal)
    {
        ["Database:ApplyMigrationsOnStartup"] = "true"
    };

    /// <summary>
    /// Loads all stored settings except connection strings. Returns defaults only when the
    /// connection string is missing or the database cannot be reached; setup validation reports that case.
    /// </summary>
    public static async Task<Dictionary<string, string?>> LoadAsync(
        DatabaseProvider provider,
        string? connectionString,
        CancellationToken ct = default)
    {
        var settings = new Dictionary<string, string?>(Defaults, StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(connectionString)) return settings;

        try
        {
            await using var db = CreateContext(provider, connectionString);

            var rows = await db.AppSettings.AsNoTracking().ToListAsync(ct);
            foreach (var row in rows)
            {
                if (row.Key.StartsWith("ConnectionStrings:", StringComparison.OrdinalIgnoreCase)) continue;
                settings[row.Key] = row.Value;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Unreachable database or missing table: the setup validator reports the connection problem.
        }

        return settings;
    }

    /// <summary>
    /// Replaces the stored values for each updated key (including any nested array/object entries).
    /// A null value removes the key.
    /// </summary>
    public static async Task SaveAsync(
        DatabaseProvider provider,
        string connectionString,
        IReadOnlyDictionary<string, JsonNode?> updates,
        CancellationToken ct = default)
    {
        var rows = new List<AppSetting>();
        foreach (var (key, node) in updates)
            Flatten(key, node, rows);

        await using var db = CreateContext(provider, connectionString);

        // SQLite has no migrations yet, so the schema is created from the model.
        // SQL Server applies its migrations.
        if (provider == DatabaseProvider.Sqlite)
            await db.Database.EnsureCreatedAsync(ct);
        else
            await db.Database.MigrateAsync(ct);

        await using var tx = await db.Database.BeginTransactionAsync(ct);

        foreach (var key in updates.Keys)
        {
            var prefix = key + ":";
            await db.AppSettings
                .Where(s => s.Key == key || s.Key.StartsWith(prefix))
                .ExecuteDeleteAsync(ct);
        }

        db.AppSettings.AddRange(rows);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }

    /// <summary>
    /// Creates a <see cref="GatewayDb"/> for the given provider and connection string, including OpenIddict entities.
    /// </summary>
    /// <param name="provider">The database platform to use.</param>
    /// <param name="connectionString">The connection string to open.</param>
    /// <returns>A new context that the caller must dispose.</returns>
    private static GatewayDb CreateContext(DatabaseProvider provider, string connectionString)
    {
        var options = new DbContextOptionsBuilder<GatewayDb>()
            .UseDatabaseProvider(provider, connectionString)
            .UseOpenIddict()
            .Options;

        return new GatewayDb(options);
    }

    /// <summary>
    /// Recursively converts a JSON node into flat <see cref="AppSetting"/> rows. Arrays and objects are expanded using colon-separated child keys; null nodes are skipped.
    /// </summary>
    /// <param name="key">The configuration path of the current node.</param>
    /// <param name="node">The JSON node to flatten.</param>
    /// <param name="rows">The list that receives the generated rows.</param>
    private static void Flatten(string key, JsonNode? node, List<AppSetting> rows)
    {
        switch (node)
        {
            case null:
                return;

            case JsonArray array:
                for (var i = 0; i < array.Count; i++)
                    Flatten($"{key}:{i}", array[i], rows);
                return;

            case JsonObject obj:
                foreach (var (name, child) in obj)
                    Flatten($"{key}:{name}", child, rows);
                return;

            case JsonValue value:
                rows.Add(new AppSetting
                {
                    Key = key,
                    Value = value.TryGetValue<string>(out var text) ? text : value.ToJsonString()
                });
                return;
        }
    }
}
