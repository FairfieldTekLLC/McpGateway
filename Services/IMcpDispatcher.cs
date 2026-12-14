using System.Security.Claims;
using System.Text.Json;

namespace HQ.MCPGateway.Services;

/// <summary>
/// Contract for handling inbound MCP JSON-RPC tool calls.
/// </summary>
/// <seealso cref="McpDispatcher"/>
public interface IMcpDispatcher
{
    /// <summary>
    /// Dispatches a tool call to the matching gateway operation.
    /// </summary>
    /// <param name="principal">Object ID of the calling user.</param>
    /// <param name="parameters">The JSON-RPC params object.</param>
    /// <param name="user">The authenticated caller.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>An MCP result object.</returns>
    Task<object> DispatchAsync(string principal, JsonElement parameters, ClaimsPrincipal user, CancellationToken ct);
}
