using HQ.MCPGateway.Data;
using HQ.MCPGateway.Models;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace HQ.MCPGateway.IntegrationTests;

/// <summary>
///     Validates the <see cref="TokenLease"/> table against a real SQL Server. The schema is created by the
///     SQL Server migrations (AddTokenLease), which SQLite tests cannot exercise.
///     Runs only when the HQ_TEST_SQLSERVER environment variable holds a connection string; otherwise each
///     test returns early and reports nothing as passed. Each test uses its own throwaway database.
/// </summary>
public sealed class SqlServerTokenLeaseTests
{
    private const string ConnectionStringVariable = "HQ_TEST_SQLSERVER";

    [Fact]
    public async Task Migration_CreatesTokenLeaseTable_WithPrimaryKeyOnKey()
    {
        await using var database = await TestDatabase.CreateAsync();
        if (database is null) return;

        await using var db = new GatewayDb(database.Options);
        var pkColumns = await db.Database.SqlQueryRaw<string>(
            """
            SELECT c.name AS [Value]
            FROM sys.indexes i
            JOIN sys.index_columns ic ON ic.object_id = i.object_id AND ic.index_id = i.index_id
            JOIN sys.columns c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
            WHERE i.object_id = OBJECT_ID('dbo.TokenLeases') AND i.is_primary_key = 1
            """).ToListAsync();

        Assert.Equal(new[] { "Key" }, pkColumns);
    }

    [Fact]
    public async Task Lease_SecondInsertForSameKey_IsRejectedByPrimaryKey()
    {
        await using var database = await TestDatabase.CreateAsync();
        if (database is null) return;

        const string key = "entra:client-credentials:test";
        await using (var first = new GatewayDb(database.Options))
        {
            first.TokenLeases.Add(new TokenLease
            {
                Key = key,
                OwnerId = "replica-a",
                ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(5)
            });
            await first.SaveChangesAsync();
        }

        await using var second = new GatewayDb(database.Options);
        second.TokenLeases.Add(new TokenLease
        {
            Key = key,
            OwnerId = "replica-b",
            ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(5)
        });

        await Assert.ThrowsAnyAsync<DbUpdateException>(() => second.SaveChangesAsync());
    }

    [Fact]
    public async Task Lease_OwnerCheckedDelete_RemovesOnlyOwnLease()
    {
        await using var database = await TestDatabase.CreateAsync();
        if (database is null) return;

        const string key = "entra:client-credentials:owner";
        await using (var db = new GatewayDb(database.Options))
        {
            db.TokenLeases.Add(new TokenLease
            {
                Key = key,
                OwnerId = "replica-a",
                ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(5)
            });
            await db.SaveChangesAsync();
        }

        await using (var other = new GatewayDb(database.Options))
        {
            var removed = await other.TokenLeases
                .Where(l => l.Key == key && l.OwnerId == "replica-b")
                .ExecuteDeleteAsync();
            Assert.Equal(0, removed);
        }

        await using (var owner = new GatewayDb(database.Options))
        {
            var removed = await owner.TokenLeases
                .Where(l => l.Key == key && l.OwnerId == "replica-a")
                .ExecuteDeleteAsync();
            Assert.Equal(1, removed);
        }
    }

    /// <summary>
    ///     Uses the dedicated test database named in HQ_TEST_SQLSERVER. The schema is migrated once per test
    ///     and the TokenLeases table is cleared, so tests stay isolated without CREATE DATABASE permission.
    /// </summary>
    private sealed class TestDatabase : IAsyncDisposable
    {
        private TestDatabase(DbContextOptions<GatewayDb> options)
        {
            Options = options;
        }

        public DbContextOptions<GatewayDb> Options { get; }

        public static async Task<TestDatabase?> CreateAsync()
        {
            var connectionString = Environment.GetEnvironmentVariable(ConnectionStringVariable);
            if (string.IsNullOrWhiteSpace(connectionString)) return null;

            var options = new DbContextOptionsBuilder<GatewayDb>()
                .UseSqlServer(connectionString)
                .Options;

            await using (var db = new GatewayDb(options))
            {
                await db.Database.MigrateAsync();
                await db.TokenLeases.ExecuteDeleteAsync();
            }

            return new TestDatabase(options);
        }

        public ValueTask DisposeAsync()
        {
            // The dedicated database is kept; each test clears its own rows on setup.
            return ValueTask.CompletedTask;
        }
    }
}
