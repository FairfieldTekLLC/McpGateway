using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Sqlite;
using Microsoft.EntityFrameworkCore.SqlServer;

namespace HQ.MCPGateway.Data;

/// <summary>
/// Supported relational database platforms. Selected via <c>Database:Provider</c> in configuration.
/// </summary>
public enum DatabaseProvider
{
    /// <summary>
    /// Microsoft SQL Server, the default provider.
    /// </summary>
    SqlServer,

    /// <summary>
    /// SQLite, typically used for local or single-node deployments.
    /// </summary>
    Sqlite
}

/// <summary>
/// Extension methods that read the configured <see cref="DatabaseProvider"/> and apply it to EF Core options.
/// </summary>
public static class DatabaseProviderExtensions
{
    /// <summary>
    /// Reads <c>Database:Provider</c>; defaults to SQL Server when absent.
    /// </summary>
    /// <param name="configuration">The application configuration to read the provider name from.</param>
    /// <returns>The parsed <see cref="DatabaseProvider"/>, compared case-insensitively.</returns>
    /// <exception cref="InvalidOperationException">Thrown when the configured value is not a supported provider.</exception>
    public static DatabaseProvider GetDatabaseProvider(this IConfiguration configuration)
    {
        var value = configuration["Database:Provider"];
        if (string.IsNullOrWhiteSpace(value)) return DatabaseProvider.SqlServer;

        return Enum.TryParse<DatabaseProvider>(value, ignoreCase: true, out var provider)
            ? provider
            : throw new InvalidOperationException(
                $"Unsupported Database:Provider '{value}'. Expected one of: SqlServer, Sqlite.");
    }

    /// <summary>
    /// Applies the EF Core provider matching <paramref name="provider"/> to a typed builder.
    /// </summary>
    /// <typeparam name="TContext">The <see cref="DbContext"/> type being configured.</typeparam>
    /// <param name="builder">The options builder to configure.</param>
    /// <param name="provider">The database platform to use.</param>
    /// <param name="connectionString">The connection string for the selected provider.</param>
    /// <returns>The same builder, to allow chaining.</returns>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when <paramref name="provider"/> is not recognized.</exception>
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

    /// <summary>
    /// Applies the EF Core provider matching <paramref name="provider"/> to a non-generic builder.
    /// </summary>
    /// <param name="builder">The options builder to configure.</param>
    /// <param name="provider">The database platform to use.</param>
    /// <param name="connectionString">The connection string for the selected provider.</param>
    /// <returns>The same builder, to allow chaining.</returns>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when <paramref name="provider"/> is not recognized.</exception>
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
