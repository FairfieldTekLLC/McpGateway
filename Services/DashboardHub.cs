using HQ.MCPGateway.Constants;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;

namespace HQ.MCPGateway.Services;

/// <summary>
/// SignalR hub that pushes live home-dashboard updates to connected browser clients.
/// </summary>
/// <remarks>
/// The hub has no server-callable methods. Clients receive the <c>dashboard:update</c> message sent by
/// <see cref="DashboardBroadcastService"/>, with a payload of type <see cref="HQ.MCPGateway.Models.HomeDashboardUpdateDto"/>.
/// The hub tracks open connections so the broadcaster can skip work when nobody is listening.
/// </remarks>
[Authorize(Policy = AuthorizationPolicies.GatewayAdmin)]
public sealed class DashboardHub : Hub
{
    private static int _connectionCount;

    /// <summary>
    /// Gets the number of open dashboard connections in this process.
    /// </summary>
    public static int ConnectionCount => Volatile.Read(ref _connectionCount);

    /// <inheritdoc />
    public override Task OnConnectedAsync()
    {
        Interlocked.Increment(ref _connectionCount);
        return base.OnConnectedAsync();
    }

    /// <inheritdoc />
    public override Task OnDisconnectedAsync(Exception? exception)
    {
        Interlocked.Decrement(ref _connectionCount);
        return base.OnDisconnectedAsync(exception);
    }
}
