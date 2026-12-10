using System.Security.Claims;
using System.Text.Json;

namespace HQ.MCPGateway.Services;

public interface IMcpDispatcher
{
    Task<object> DispatchAsync(string principal, JsonElement parameters, ClaimsPrincipal user, CancellationToken ct);
}
