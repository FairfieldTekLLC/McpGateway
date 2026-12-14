namespace HQ.MCPGateway.Services;

/// <summary>
/// Background service that periodically removes expired static MCP client sessions
/// from the session pool maintained by <see cref="McpClient"/>.
/// </summary>
/// <remarks>
/// Runs once per <see cref="Interval"/> using a <see cref="PeriodicTimer"/>. Sweep failures are
/// logged as warnings and do not stop the loop; cancellation during shutdown ends the loop.
/// </remarks>
/// <param name="logger">Logger used to report sweep failures.</param>
/// <seealso cref="McpClient.SweepExpiredSessionsAsync"/>
public sealed class McpSessionPoolSweepService(ILogger<McpSessionPoolSweepService> logger) : BackgroundService
{
    /// <summary>
    /// The delay between consecutive session pool sweeps (one minute).
    /// </summary>
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);

    /// <summary>
    /// Executes the sweep loop until the host signals shutdown.
    /// </summary>
    /// <param name="stoppingToken">Token signaled when the host is shutting down.</param>
    /// <returns>A task that completes when the sweep loop exits.</returns>
    /// <seealso cref="McpClient.SweepExpiredSessions"/>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval);

        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await McpClient.SweepExpiredSessionsAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "MCP session pool sweep failed.");
            }
        }
    }
}
