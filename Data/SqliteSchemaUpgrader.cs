using System.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace HQ.MCPGateway.Data;

/// <summary>
///     SQLite schemas are created with EnsureCreated, which never alters an existing database.
///     This adds columns introduced after a database was first created.
/// </summary>
public static class SqliteSchemaUpgrader
{
    private static readonly (string Name, string Type)[] AuditMetricColumns =
    [
        ("DurationMs", "INTEGER"),
        ("RequestBytes", "INTEGER"),
        ("ResponseBytes", "INTEGER"),
        ("UpstreamResponded", "INTEGER"),
        ("CorrelationId", "TEXT")
    ];

    public static async Task EnsureAuditMetricColumnsAsync(GatewayDb db, CancellationToken ct = default)
    {
        var connection = db.Database.GetDbConnection();
        var wasClosed = connection.State != ConnectionState.Open;
        if (wasClosed)
            await connection.OpenAsync(ct);

        try
        {
            var transaction = db.Database.CurrentTransaction?.GetDbTransaction();
            var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            await using (var read = connection.CreateCommand())
            {
                read.Transaction = transaction;
                read.CommandText = "PRAGMA table_info('Audits');";
                await using var reader = await read.ExecuteReaderAsync(ct);
                while (await reader.ReadAsync(ct))
                    existing.Add(reader.GetString(1));
            }

            foreach (var (name, type) in AuditMetricColumns)
            {
                if (existing.Contains(name))
                    continue;

                await using var alter = connection.CreateCommand();
                alter.Transaction = transaction;
                alter.CommandText = $"ALTER TABLE \"Audits\" ADD COLUMN \"{name}\" {type} NULL;";
                await alter.ExecuteNonQueryAsync(ct);
            }
        }
        finally
        {
            if (wasClosed)
                await connection.CloseAsync();
        }
    }
}
