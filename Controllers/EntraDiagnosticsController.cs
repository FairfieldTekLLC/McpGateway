using System.Security.Claims;
using HQ.MCPGateway.Constants;
using HQ.MCPGateway.Extensions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Identity.Client;
using Microsoft.Identity.Web;

namespace HQ.MCPGateway.Controllers;

[Authorize(
    AuthenticationSchemes = AuthSchemes.Cookies,
    Policy = AuthorizationPolicies.GatewayAdmin)]
[Route("admin/entra-diagnostics")]
public sealed class EntraDiagnosticsController(
    IWebHostEnvironment environment)
    : Controller
{
    [HttpGet("account-info")]
    public async Task<IActionResult> AccountInfo()
    {
        if (!environment.IsDevelopment())
            return NotFound();

        var auth = await HttpContext.AuthenticateAsync(AuthSchemes.Cookies);

        if (!auth.Succeeded || auth.Principal is null)
            return Unauthorized();

        var user = auth.Principal;

        return Ok(new
        {
            authenticated = true,
            authenticationType = user.Identity?.AuthenticationType,
            claimTypes = user.Claims
                .Select(c => c.Type)
                .Distinct()
                .OrderBy(c => c)
                .ToArray()
        });
    }
}