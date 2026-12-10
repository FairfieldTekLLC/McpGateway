using HQ.MCPGateway.Constants;
using HQ.MCPGateway.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace HQ.MCPGateway.Controllers;

[Authorize(Policy = AuthorizationPolicies.GatewayAdmin)]
public sealed class SecurityUsersController(SecurityUserService users) : Controller
{
    [HttpGet]
    public async Task<IActionResult> Index(CancellationToken ct)
    {
        await users.UpsertAsync(User, false, ct);
        var model = await users.ListUsersAsync(ct);
        return View(model);
    }
}