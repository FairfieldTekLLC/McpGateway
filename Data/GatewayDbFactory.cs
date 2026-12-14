using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace HQ.MCPGateway.Data;

/// <summary>
/// Design-time factory used by EF Core tools (such as <c>dotnet ef migrations</c>) to create a
/// <see cref="GatewayDb"/> without starting the web host.
/// </summary>
/// <remarks>
/// Configuration is assembled from <c>appsettings.json</c>, the environment-specific settings file,
/// the setup settings file at <see cref="HQ.MCPGateway.Setup.AppDataPaths.SettingsFile"/>, and environment variables.
/// </remarks>
public sealed class GatewayDbFactory
    : IDesignTimeDbContextFactory<GatewayDb>
{
    /// <summary>
    /// Creates a <see cref="GatewayDb"/> configured with the <c>Gateway</c> connection string and the
    /// database provider from configuration, including OpenIddict entities.
    /// </summary>
    /// <param name="args">Command-line arguments supplied by the EF Core tooling. They are not used.</param>
    /// <returns>A new <see cref="GatewayDb"/> instance that the caller is responsible for disposing.</returns>
    /// <exception cref="InvalidOperationException">Thrown when the <c>Gateway</c> connection string is missing.</exception>
    public GatewayDb CreateDbContext(string[] args)
    {
        var environment =
            Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT")
            ?? "Development";

        var configuration = new ConfigurationBuilder()
            .SetBasePath(Directory.GetCurrentDirectory())
            .AddJsonFile("appsettings.json", false)
            .AddJsonFile(
                $"appsettings.{environment}.json",
                true)
            .AddJsonFile(HQ.MCPGateway.Setup.AppDataPaths.SettingsFile, true)
            .AddEnvironmentVariables()
            .Build();

        var connectionString =
            configuration.GetConnectionString("Gateway")
            ?? throw new InvalidOperationException(
                "Gateway connection string missing.");

        var options = new DbContextOptionsBuilder<GatewayDb>()
            .UseDatabaseProvider(
                configuration.GetDatabaseProvider(),
                configuration.GetDatabaseProvider() == DatabaseProvider.SqlServer
                    ? SqlConnectionPooling.WithDefaults(connectionString)
                    : connectionString)
            .UseOpenIddict()
            .Options;

        return new GatewayDb(options);
    }
}