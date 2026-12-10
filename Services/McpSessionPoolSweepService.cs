namespace HQ.MCPGateway.Services;

public sealed class McpSessionPoolSweepService(ILogger<McpSessionPoolSweepService> logger) : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval);

        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                McpClient.SweepExpiredSessions();
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "MCP session pool sweep failed.");
            }
        }
    }
}
