using Microsoft.Data.SqlClient;

namespace HQ.MCPGateway.Data;

/// <summary>
/// Applies connection pooling defaults to SQL Server connection strings.
/// </summary>
/// <remarks>
/// Pooling is on by default in ADO.NET, but only if the connection string does not turn it off. These defaults
/// make the intent explicit. Any key already present in the connection string is left untouched, so an operator's
/// explicit <c>Pooling=false</c> or <c>Max Pool Size</c> still takes effect.
/// </remarks>
public static class SqlConnectionPooling
{
    /// <summary>Minimum connections kept open in the pool. Zero keeps idle connections releasable.</summary>
    public const int DefaultMinPoolSize = 0;

    /// <summary>Maximum connections per pool. Matches the ADO.NET default.</summary>
    public const int DefaultMaxPoolSize = 100;

    /// <summary>
    /// Returns <paramref name="connectionString"/> with pooling defaults added for keys it does not already set.
    /// Non-SQL Server strings (such as SQLite) are returned unchanged.
    /// </summary>
    /// <param name="connectionString">The connection string to normalize.</param>
    public static string WithDefaults(string connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
            return connectionString;

        var builder = new SqlConnectionStringBuilder(connectionString);
        var explicitKeys = new SqlConnectionStringBuilder(connectionString).Keys.Cast<string>()
            .Select(k => k.ToLowerInvariant())
            .ToHashSet();

        if (!explicitKeys.Contains("pooling"))
            builder.Pooling = true;
        if (!explicitKeys.Contains("min pool size"))
            builder.MinPoolSize = DefaultMinPoolSize;
        if (!explicitKeys.Contains("max pool size"))
            builder.MaxPoolSize = DefaultMaxPoolSize;

        return builder.ConnectionString;
    }
}
