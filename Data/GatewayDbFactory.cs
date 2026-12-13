using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace HQ.MCPGateway.Data;

public sealed class GatewayDbFactory
    : IDesignTimeDbContextFactory<GatewayDb>
{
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
            .UseDatabaseProvider(configuration.GetDatabaseProvider(), connectionString)
            .UseOpenIddict()
            .Options;

        return new GatewayDb(options);
    }
}