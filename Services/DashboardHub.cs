using Microsoft.AspNetCore.SignalR;

namespace HQ.MCPGateway.Services;

/// <summary>
/// SignalR hub that pushes live home-dashboard updates to connected browser clients.
/// </summary>
/// <remarks>
/// The hub has no server-callable methods. Clients receive the <c>dashboard:update</c> message sent by
/// <see cref="DashboardBroadcastService"/>, with a payload of type <see cref="HQ.MCPGateway.Models.HomeDashboardUpdateDto"/>.
/// </remarks>
public sealed class DashboardHub : Hub
{
}
