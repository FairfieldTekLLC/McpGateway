using System.Security.Claims;
using HQ.MCPGateway.Constants;
using HQ.MCPGateway.Extensions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Identity.Client;
using Microsoft.Identity.Web;

namespace HQ.MCPGateway.Controllers;

/// <summary>
/// Development-only diagnostic endpoint that reports the authenticated cookie identity's type and claim types.
/// </summary>
/// <remarks>
/// Requires the gateway administrator policy. Returns <see cref="NotFoundResult"/> outside the Development environment.
/// </remarks>
/// <seealso cref="AuthorizationPolicies.GatewayAdmin"/>
[Authorize(
    AuthenticationSchemes = AuthSchemes.Cookies,
    Policy = AuthorizationPolicies.GatewayAdmin)]
[Route("admin/entra-diagnostics")]
public sealed class EntraDiagnosticsController(
    IWebHostEnvironment environment)
    : Controller
{
    /// <summary>
    /// Returns the authentication type and sorted distinct claim types for the current cookie identity.
    /// </summary>
    /// <returns>
    /// <see cref="NotFoundResult"/> outside Development; <see cref="UnauthorizedResult"/> when cookie authentication fails;
    /// otherwise an <see cref="OkObjectResult"/> containing <c>authenticated</c>, <c>authenticationType</c>, and <c>claimTypes</c>.
    /// </returns>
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