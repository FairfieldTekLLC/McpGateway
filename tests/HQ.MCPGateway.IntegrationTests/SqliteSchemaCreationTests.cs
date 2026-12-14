using HQ.MCPGateway.Data;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace HQ.MCPGateway.IntegrationTests;

/// <summary>
///     Regression tests for L-2. SQLite builds its schema from the model with EnsureCreated and
///     never runs the SQL Server-specific migrations, so this verifies that path directly.
/// </summary>
public sealed class SqliteSchemaCreationTests
{
    [Fact]
    public async Task EnsureCreated_OnSqlite_CreatesSecurityUsersTable()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();

        var options = new DbContextOptionsBuilder<GatewayDb>()
            .UseSqlite(connection)
            .Options;

        await using var db = new GatewayDb(options);
        await db.Database.EnsureCreatedAsync();

        Assert.Contains("SecurityUsers", await TableNamesAsync(connection));
    }

    [Fact]
    public async Task AuditMetricColumnsUpgrade_IsIdempotent_OnSqlite()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();

        var options = new DbContextOptionsBuilder<GatewayDb>()
            .UseSqlite(connection)
            .Options;

        await using var db = new GatewayDb(options);
        await db.Database.EnsureCreatedAsync();

        // Running the upgrader against a schema that already has the columns must succeed without changes.
        await SqliteSchemaUpgrader.EnsureAuditMetricColumnsAsync(db);
        await SqliteSchemaUpgrader.EnsureAuditMetricColumnsAsync(db);

        var columns = await ColumnNamesAsync(connection, "Audits");
        Assert.Contains("DurationMs", columns);
        Assert.Contains("CorrelationId", columns);
    }

    private static async Task<List<string>> TableNamesAsync(SqliteConnection connection)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table';";
        var names = new List<string>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
            names.Add(reader.GetString(0));
        return names;
    }

    private static async Task<List<string>> ColumnNamesAsync(SqliteConnection connection, string table)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = $"PRAGMA table_info('{table}');";
        var names = new List<string>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
            names.Add(reader.GetString(1));
        return names;
    }
}
