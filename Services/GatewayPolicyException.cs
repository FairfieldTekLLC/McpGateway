namespace HQ.MCPGateway.Services;

/// <summary>
/// A gateway policy rejection that is safe to report to the caller: the tool is not
/// accessible to the principal, or an idempotency key is in use. Carries a stable
/// <see cref="Kind"/> so the JSON-RPC layer can map it to a specific error code.
/// </summary>
public sealed class GatewayPolicyException(GatewayPolicyKind kind, string message)
    : InvalidOperationException(message)
{
    public GatewayPolicyKind Kind { get; } = kind;
}

public enum GatewayPolicyKind
{
    /// <summary>Tool missing, disabled, or not granted to the principal.</summary>
    AccessDenied,

    /// <summary>Idempotency key is already in flight or its outcome is unknown.</summary>
    IdempotencyConflict
}
