using System.Text.Json.Nodes;
using Microsoft.Data.SqlClient;

namespace HQ.MCPGateway.Configuration;

/// <summary>
/// Persists application settings in <c>dbo.AppSettings</c>. Only <c>ConnectionStrings:Gateway</c>
/// remains in appsettings.json, because it is required before the database can be opened.
/// Keys use colon-separated configuration paths; arrays are stored as <c>Key:0</c>, <c>Key:1</c>, ...
/// </summary>
public static class DatabaseSettings
{
    /// <summary>Idempotent DDL shared by the EF migration and the runtime loader/saver.</summary>
    public const string CreateTableSql = """
        IF OBJECT_ID(N'dbo.AppSettings', N'U') IS NULL
        CREATE TABLE dbo.AppSettings (
            [Key] nvarchar(450) NOT NULL CONSTRAINT PK_AppSettings PRIMARY KEY,
            [Value] nvarchar(max) NULL
        );
        """;

    private static readonly Dictionary<string, string?> Defaults = new(StringComparer.Ordinal)
    {
        ["Database:ApplyMigrationsOnStartup"] = "true"
    };

    /// <summary>
    /// Loads all stored settings except connection strings. Returns defaults only when the
    /// connection string is missing or the database cannot be reached; setup validation reports that case.
    /// </summary>
    public static async Task<Dictionary<string, string?>> LoadAsync(string? connectionString, CancellationToken ct = default)
    {
        var settings = new Dictionary<string, string?>(Defaults, StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(connectionString)) return settings;

        try
        {
            await using var connection = new SqlConnection(connectionString);
            await connection.OpenAsync(ct);

            await using (var create = new SqlCommand(CreateTableSql, connection))
                await create.ExecuteNonQueryAsync(ct);

            await using var read = new SqlCommand("SELECT [Key], [Value] FROM dbo.AppSettings", connection);
            await using var reader = await read.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                var key = reader.GetString(0);
                if (key.StartsWith("ConnectionStrings:", StringComparison.OrdinalIgnoreCase)) continue;

                settings[key] = reader.IsDBNull(1) ? null : reader.GetString(1);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Unreachable database: the setup validator reports the connection problem.
        }

        return settings;
    }

    /// <summary>
    /// Replaces the stored values for each updated key (including any nested array/object entries).
    /// A null value removes the key.
    /// </summary>
    public static async Task SaveAsync(
        string connectionString,
        IReadOnlyDictionary<string, JsonNode?> updates,
        CancellationToken ct = default)
    {
        var rows = new List<(string Key, string? Value)>();
        foreach (var (key, node) in updates)
            Flatten(key, node, rows);

        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync(ct);

        await using (var create = new SqlCommand(CreateTableSql, connection))
            await create.ExecuteNonQueryAsync(ct);

        await using var tx = connection.BeginTransaction();

        foreach (var key in updates.Keys)
        {
            await using var delete = new SqlCommand(
                "DELETE FROM dbo.AppSettings WHERE [Key] = @key OR [Key] LIKE @prefix", connection, tx);
            delete.Parameters.AddWithValue("@key", key);
            delete.Parameters.AddWithValue("@prefix", key + ":%");
            await delete.ExecuteNonQueryAsync(ct);
        }

        foreach (var (key, value) in rows)
        {
            await using var insert = new SqlCommand(
                "INSERT INTO dbo.AppSettings ([Key], [Value]) VALUES (@key, @value)", connection, tx);
            insert.Parameters.AddWithValue("@key", key);
            insert.Parameters.AddWithValue("@value", (object?)value ?? DBNull.Value);
            await insert.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
    }

    private static void Flatten(string key, JsonNode? node, List<(string Key, string? Value)> rows)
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
                rows.Add((key, value.TryGetValue<string>(out var text) ? text : value.ToJsonString()));
                return;
        }
    }
}
