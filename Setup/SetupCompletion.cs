namespace HQ.MCPGateway.Setup;

/// <summary>
/// Signals the setup host that configuration was saved and it can hand off to the gateway.
/// </summary>
public sealed class SetupCompletion
{
    private readonly TaskCompletionSource _completed =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Task Completed => _completed.Task;

    public void Signal() => _completed.TrySetResult();
}
