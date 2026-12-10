using HQ.MCPGateway.Data;
using HQ.MCPGateway.Health;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Xunit;

namespace HQ.MCPGateway.IntegrationTests;

public sealed class GatewayDatabaseHealthCheckTests
{
    [Fact]
    public async Task CheckHealthAsync_ReturnsHealthy_WhenDatabaseIsReachable()
    {
        var options = new DbContextOptionsBuilder<GatewayDb>()
            .UseInMemoryDatabase($"health-{Guid.NewGuid():N}")
            .Options;

        await using var db = new GatewayDb(options);
        var check = new GatewayDatabaseHealthCheck(db);

        var result = await check.CheckHealthAsync(new HealthCheckContext());

        Assert.Equal(HealthStatus.Healthy, result.Status);
    }
}
