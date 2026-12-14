using System.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace HQ.MCPGateway.Data;

/// <summary>
/// Adds audit metric columns that were introduced after a SQLite database was first created.
/// </summary>
/// <remarks>
/// SQLite schemas are created with EnsureCreated, which never alters an existing database.
/// This upgrader inspects the <c>Audits</c> table with <c>PRAGMA table_info</c> and adds any missing
/// nullable columns listed in <see cref="AuditMetricColumns"/>. Existing rows are left untouched.
/// </remarks>
public static class SqliteSchemaUpgrader
{
    /// <summary>
    /// The columns (name and SQLite type) added to <c>Audits</c> when they are missing.
    /// </summary>
    private static readonly (string Name, string Type)[] AuditMetricColumns =
    [
        ("DurationMs", "INTEGER"),
        ("RequestBytes", "INTEGER"),
        ("ResponseBytes", "INTEGER"),
        ("UpstreamResponded", "INTEGER"),
        ("CorrelationId", "TEXT")
    ];

    /// <summary>
    /// Ensures every column in <see cref="AuditMetricColumns"/> exists on the <c>Audits</c> table.
    /// </summary>
    /// <remarks>
    /// Opens the connection only if it was closed, reuses the current transaction when one exists,
    /// and closes the connection again in the finally block only if this method opened it.
    /// </remarks>
    /// <param name="db">The gateway database context whose connection is inspected and altered.</param>
    /// <param name="ct">A token used to cancel the schema inspection and any ALTER statements.</param>
    /// <returns>A task that completes when all missing columns have been added.</returns>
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
