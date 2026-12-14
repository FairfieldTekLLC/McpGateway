namespace HQ.MCPGateway.Setup;

/// <summary>
/// Signals the setup host that configuration was saved and it can hand off to the gateway.
/// </summary>
public sealed class SetupCompletion
{
    private readonly TaskCompletionSource _completed =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>
    /// Completes when <see cref="Signal"/> is called. <see cref="SetupMode.RunAsync"/> awaits this task.
    /// </summary>
    public Task Completed => _completed.Task;

    /// <summary>
    /// Marks setup as complete. Repeated calls have no additional effect.
    /// </summary>
    public void Signal() => _completed.TrySetResult();
}
