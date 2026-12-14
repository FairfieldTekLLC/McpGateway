using System.Text.Json;
using System.Text.Json.Nodes;
using HQ.MCPGateway.Configuration;
using HQ.MCPGateway.Data;
using HQ.MCPGateway.Models;
using HQ.MCPGateway.Setup;

namespace HQ.MCPGateway.Services;

/// <summary>
/// Reads and writes every stored setting. Database-backed settings go to dbo.AppSettings;
/// ConnectionStrings:* always go to the data-folder appsettings.json, because the connection string is needed before the database opens.
/// </summary>
public sealed class AppConfigurationService(
    IConfiguration configuration,
    IWebHostEnvironment environment,
    GatewayDb db)
{
    /// <summary>
    /// Parsing options for the settings file. Comments are skipped and trailing commas are tolerated.
    /// </summary>
    /// <seealso cref="ReadFileSettings"/>
    private static readonly JsonDocumentOptions ReadOptions = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    /// <summary>
    /// Serialization options for writing the settings file. Output is indented for readability.
    /// </summary>
    /// <seealso cref="ApplyToFile"/>
    private static readonly JsonSerializerOptions WriteOptions = new() { WriteIndented = true };

    /// <summary>
    /// Path to the shipped, read-only <c>appsettings.json</c> under the content root.
    /// </summary>
    /// <seealso cref="SettingsPath"/>
    private string BaseSettingsPath => Path.Combine(environment.ContentRootPath, "appsettings.json");

    /// <summary>
    /// Path to the writable settings overrides file in the gateway data folder (<see cref="AppDataPaths.SettingsFile"/>).
    /// </summary>
    /// <seealso cref="BaseSettingsPath"/>
    private static string SettingsPath => AppDataPaths.SettingsFile;

    /// <summary>
    /// Gets the <c>ConnectionStrings:Gateway</c> value, or an empty string when it is not configured.
    /// </summary>
    private string ConnectionString => configuration.GetConnectionString("Gateway") ?? string.Empty;

    /// <summary>
    /// Returns every stored setting, flattened to colon-separated keys. Database values take precedence over file values.
    /// </summary>
    public async Task<List<ConfigurationRow>> GetRowsAsync(CancellationToken ct = default)
    {
        var rows = new List<ConfigurationRow>();

        var dbSettings = await DatabaseSettings.LoadAsync(configuration.GetDatabaseProvider(), ConnectionString, ct);
        foreach (var (key, value) in dbSettings.OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase))
        {
            rows.Add(new ConfigurationRow { Key = key, Value = value, Source = ConfigurationSources.Database });
        }

        foreach (var (key, value) in ReadFileSettings())
        {
            if (dbSettings.ContainsKey(key)) continue;
            rows.Add(new ConfigurationRow { Key = key, Value = value, Source = ConfigurationSources.File });
        }

        return rows;
    }

    /// <summary>
    /// Returns validation errors in the posted rows (structure only). An empty list means the rows can be saved.
    /// </summary>
    public static List<string> ValidateRows(IEnumerable<ConfigurationRow> rows)
    {
        var errors = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var row in rows)
        {
            var key = row.Key?.Trim() ?? string.Empty;
            if (row.Delete) continue;

            if (key.Length == 0)
            {
                if (!string.IsNullOrWhiteSpace(row.Value))
                    errors.Add("A value was entered without a key.");
                continue;
            }

            if (key.Split(':').Any(string.IsNullOrWhiteSpace))
            {
                errors.Add($"Invalid key '{key}': segments between colons cannot be empty.");
                continue;
            }

            if (!seen.Add(key))
                errors.Add($"Duplicate key '{key}'.");
        }

        return errors;
    }

    /// <summary>
    /// Saves the full set of rows. Returns the keys that changed and any post-save validation warnings.
    /// </summary>
    public async Task<(List<string> ChangedKeys, List<string> Warnings)> SaveAsync(
        IReadOnlyList<ConfigurationRow> posted,
        string actor,
        CancellationToken ct = default)
    {
        var rows = posted
            .Where(r => !string.IsNullOrWhiteSpace(r.Key))
            .Select(r => new ConfigurationRow
            {
                Key = r.Key.Trim(),
                Value = r.Delete ? null : r.Value,
                Source = r.Source == ConfigurationSources.File ? ConfigurationSources.File : ConfigurationSources.Database,
                Delete = r.Delete
            })
            .ToList();

        var before = (await GetRowsAsync(ct)).ToDictionary(r => r.Key, StringComparer.OrdinalIgnoreCase);
        var changed = new List<string>();

        foreach (var row in rows)
        {
            var isFile = row.Source == ConfigurationSources.File || row.Key.StartsWith("ConnectionStrings:", StringComparison.OrdinalIgnoreCase);
            var exists = before.TryGetValue(row.Key, out var previous);

            var differs = row.Delete
                ? exists
                : !exists || (previous!.Value ?? string.Empty) != (row.Value ?? string.Empty) || previous.Source != (isFile ? ConfigurationSources.File : ConfigurationSources.Database);

            if (differs) changed.Add(row.Key);
        }

        var dbUpdates = new Dictionary<string, JsonNode?>(StringComparer.Ordinal);
        var fileUpdates = new Dictionary<string, string?>(StringComparer.Ordinal);

        foreach (var row in rows)
        {
            var isFile = row.Source == ConfigurationSources.File || row.Key.StartsWith("ConnectionStrings:", StringComparison.OrdinalIgnoreCase);
            if (isFile)
                fileUpdates[row.Key] = row.Value;
            else
                dbUpdates[row.Key] = row.Value is null ? null : JsonValue.Create(row.Value);
        }

        if (dbUpdates.Count > 0)
            await DatabaseSettings.SaveAsync(configuration.GetDatabaseProvider(), ConnectionString, dbUpdates, ct);

        if (fileUpdates.Count > 0)
            ApplyToFile(fileUpdates);

        if (changed.Count > 0)
        {
            db.Audits.Add(new ExecutionAudit
            {
                PrincipalObjectId = actor,
                Success = true,
                EventCode = "CONFIGURATION_UPDATED",
                // Key names only. Values (which may include secrets) are never audited.
                ResultJson = JsonSerializer.Serialize(new { changedKeys = changed })
            });
            await db.SaveChangesAsync(ct);
        }

        var merged = rows
            .Where(r => !r.Delete)
            .GroupBy(r => r.Key, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Last().Value, StringComparer.OrdinalIgnoreCase);

        var problems = await SetupValidator.GetProblemsAsync(
            key => merged.TryGetValue(key, out var value) ? value : null,
            environment.ContentRootPath,
            checkDatabase: true,
            ct);

        var warnings = problems.Select(p => $"{p.Key}: {p.Value}").ToList();
        return (changed, warnings);
    }

    /// <summary>
    /// Reads the shipped defaults and then the data-folder overrides, flattening both to colon-separated keys.
    /// Later files win on conflicts.
    /// </summary>
    /// <returns>Key/value pairs from the settings files.</returns>
    /// <seealso cref="Flatten"/>
    /// <seealso cref="BaseSettingsPath"/>
    /// <seealso cref="SettingsPath"/>
    private IEnumerable<KeyValuePair<string, string?>> ReadFileSettings()
    {
        // Shipped defaults first, then the data-folder overrides on top.
        var merged = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in new[] { BaseSettingsPath, SettingsPath })
        {
            if (!File.Exists(path)) continue;

            var flat = new List<KeyValuePair<string, string?>>();
            Flatten(string.Empty, JsonNode.Parse(File.ReadAllText(path), null, ReadOptions), flat);
            foreach (var (key, value) in flat)
                merged[key] = value;
        }

        return merged.ToList();
    }

    /// <summary>
    /// Recursively converts a JSON node tree into flat, colon-separated key/value pairs.
    /// Arrays use numeric indexes as key segments.
    /// </summary>
    /// <param name="prefix">The key path accumulated so far (empty at the root).</param>
    /// <param name="node">The JSON node to flatten.</param>
    /// <param name="result">The list that receives the flattened pairs.</param>
    /// <seealso cref="Join"/>
    private static void Flatten(string prefix, JsonNode? node, List<KeyValuePair<string, string?>> result)
    {
        switch (node)
        {
            case null:
                return;

            case JsonObject obj:
                foreach (var (name, child) in obj)
                    Flatten(Join(prefix, name), child, result);
                return;

            case JsonArray array:
                for (var i = 0; i < array.Count; i++)
                    Flatten(Join(prefix, i.ToString()), array[i], result);
                return;

            case JsonValue value:
                result.Add(new KeyValuePair<string, string?>(
                    prefix,
                    value.TryGetValue<string>(out var text) ? text : value.ToJsonString()));
                return;
        }
    }

    /// <summary>
    /// Writes the given key/value updates into the data-folder settings file, creating the file if needed.
    /// A <c>null</c> value removes the key.
    /// </summary>
    /// <param name="updates">Map of colon-separated keys to new values (<c>null</c> deletes).</param>
    /// <seealso cref="SetFileValue"/>
    private void ApplyToFile(IReadOnlyDictionary<string, string?> updates)
    {
        var root = (File.Exists(SettingsPath)
            ? JsonNode.Parse(File.ReadAllText(SettingsPath), null, ReadOptions) as JsonObject
            : null) ?? new JsonObject();

        foreach (var (key, value) in updates)
            SetFileValue(root, key, value);

        File.WriteAllText(SettingsPath, root.ToJsonString(WriteOptions));
    }

    /// <summary>
    /// Sets or removes a single value in the JSON tree, creating intermediate objects as needed when setting.
    /// </summary>
    /// <param name="root">The root JSON object to modify.</param>
    /// <param name="key">Colon-separated key path.</param>
    /// <param name="value">The value to set, or <c>null</c> to remove the key.</param>
    /// <seealso cref="ApplyToFile"/>
    private static void SetFileValue(JsonObject root, string key, string? value)
    {
        var parts = key.Split(':');

        if (value is null)
        {
            // Remove only; never create intermediate objects for a deletion.
            var node = root;
            for (var i = 0; i < parts.Length - 1; i++)
            {
                if (node[parts[i]] is not JsonObject child) return;
                node = child;
            }

            node.Remove(parts[^1]);
            return;
        }

        var current = root;
        for (var i = 0; i < parts.Length - 1; i++)
        {
            if (current[parts[i]] is not JsonObject child)
            {
                child = new JsonObject();
                current[parts[i]] = child;
            }

            current = child;
        }

        current[parts[^1]] = JsonValue.Create(value);
    }

    /// <summary>
    /// Joins a key prefix and a segment with a colon, omitting the colon when the prefix is empty.
    /// </summary>
    /// <param name="prefix">The existing key path.</param>
    /// <param name="name">The segment to append.</param>
    /// <returns>The combined key.</returns>
    private static string Join(string prefix, string name) =>
        string.IsNullOrEmpty(prefix) ? name : $"{prefix}:{name}";
}
