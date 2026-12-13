using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Sqlite;
using Microsoft.EntityFrameworkCore.SqlServer;

namespace HQ.MCPGateway.Data;

/// <summary>
/// Supported relational database platforms. Selected via <c>Database:Provider</c> in configuration.
/// </summary>
public enum DatabaseProvider
{
    SqlServer,
    Sqlite
}

public static class DatabaseProviderExtensions
{
    /// <summary>Reads <c>Database:Provider</c>; defaults to SQL Server when absent.</summary>
    public static DatabaseProvider GetDatabaseProvider(this IConfiguration configuration)
    {
        var value = configuration["Database:Provider"];
        if (string.IsNullOrWhiteSpace(value)) return DatabaseProvider.SqlServer;

        return Enum.TryParse<DatabaseProvider>(value, ignoreCase: true, out var provider)
            ? provider
            : throw new InvalidOperationException(
                $"Unsupported Database:Provider '{value}'. Expected one of: SqlServer, Sqlite.");
    }

    /// <summary>Applies the EF Core provider matching <paramref name="provider"/> to a typed builder.</summary>
    public static DbContextOptionsBuilder<TContext> UseDatabaseProvider<TContext>(
        this DbContextOptionsBuilder<TContext> builder,
        DatabaseProvider provider,
        string connectionString)
        where TContext : DbContext
    {
        return provider switch
        {
            DatabaseProvider.SqlServer => builder.UseSqlServer(connectionString),
            DatabaseProvider.Sqlite => builder.UseSqlite(connectionString),
            _ => throw new ArgumentOutOfRangeException(nameof(provider), provider, null)
        };
    }

    /// <summary>Applies the EF Core provider matching <paramref name="provider"/> to a non-generic builder.</summary>
    public static DbContextOptionsBuilder UseDatabaseProvider(
        this DbContextOptionsBuilder builder,
        DatabaseProvider provider,
        string connectionString)
    {
        return provider switch
        {
            DatabaseProvider.SqlServer => builder.UseSqlServer(connectionString),
            DatabaseProvider.Sqlite => builder.UseSqlite(connectionString),
            _ => throw new ArgumentOutOfRangeException(nameof(provider), provider, null)
        };
    }
}
