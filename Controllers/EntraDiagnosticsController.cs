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
    ITokenAcquisition tokens,
    IConfiguration configuration,
    IWebHostEnvironment environment,
    ILogger<EntraDiagnosticsController> logger)
    : Controller
{
    [HttpGet("test")]
    public async Task<IActionResult> Test()
    {
        if (!environment.IsDevelopment())
            return NotFound();

        var scope = configuration[
            "DownstreamApis:GitHubMcp:Scopes:0"];

        if (string.IsNullOrWhiteSpace(scope))
            return BadRequest("GitHub MCP scope missing.");

        var auth = await HttpContext.AuthenticateAsync(AuthSchemes.Cookies);

        if (!auth.Succeeded || auth.Principal is null)
            return Unauthorized();

        try
        {
            var token = await tokens.GetAccessTokenForUserAsync(
                new[] { scope },
                authenticationScheme: AuthSchemes.OpenIdConnect,
                user: auth.Principal);

            return Ok(new
            {
                success = !string.IsNullOrWhiteSpace(token),
                message = "Delegated Entra token acquired."
            });
        }
        catch (MsalUiRequiredException)
        {
            return Conflict(new
            {
                success = false,
                message = "Interactive Entra authorization required."
            });
        }
        catch (Exception ex)
        {
            logger.LogError(
                ex,
                "Entra token acquisition diagnostic failed.");

            return StatusCode(500, new
            {
                success = false,
                exceptionType = ex.GetType().FullName,
                errorMessage = ex.Message,
                innerExceptionType = ex.InnerException?.GetType().FullName,
                message = "Token acquisition failed."
            });
        }
    }

    [HttpGet("test-openiddict")]
    public async Task<IActionResult> TestOpenIddict()
    {
        if (!environment.IsDevelopment())
            return NotFound();

        var auth = await HttpContext.AuthenticateAsync(AuthSchemes.Cookies);

        if (!auth.Succeeded || auth.Principal is null)
            return Unauthorized();

        var entraUser = auth.Principal;

        var objectId = entraUser.ResolveObjectIdOrNull();

        var tenantId = entraUser.ResolveTenantIdOrNull();

        if (string.IsNullOrWhiteSpace(objectId) ||
            string.IsNullOrWhiteSpace(tenantId))
            return BadRequest(new
            {
                success = false,
                message = "Entra identity claims unavailable."
            });

        var mappedIdentity = new ClaimsIdentity(
            AuthSchemes.OpenIdConnect,
            ClaimTypes.Name,
            ClaimTypes.Role);

        mappedIdentity.AddClaim(
            new Claim(
                "http://schemas.microsoft.com/identity/claims/objectidentifier",
                objectId));

        mappedIdentity.AddClaim(
            new Claim(
                "http://schemas.microsoft.com/identity/claims/tenantid",
                tenantId));

        // Diagnostic only: copy account identifiers
        // from the authenticated Entra cookie.

        foreach (var claimType in new[] { IdentityClaimTypes.UserId, IdentityClaimTypes.UserTenantId })
        {
            var value = entraUser.FindFirst(claimType)?.Value;

            if (string.IsNullOrWhiteSpace(value))
                return BadRequest(new
                {
                    success = false,
                    message = $"Missing Entra account claim: {claimType}"
                });

            mappedIdentity.AddClaim(
                new Claim(claimType, value));
        }

        var simulatedPrincipal =
            new ClaimsPrincipal(mappedIdentity);

        try
        {
            var scope = configuration[
                "DownstreamApis:GitHubMcp:Scopes:0"];

            if (string.IsNullOrWhiteSpace(scope))
                return BadRequest("GitHub MCP scope missing.");

            var token = await tokens.GetAccessTokenForUserAsync(
                new[] { scope },
                tenantId: tenantId,
                authenticationScheme: AuthSchemes.OpenIdConnect,
                user: simulatedPrincipal);

            return Ok(new
            {
                success = !string.IsNullOrWhiteSpace(token),
                message = "OpenIddict-style principal resolved."
            });
        }
        catch (Exception ex)
        {
            logger.LogError(
                ex,
                "OpenIddict principal token acquisition failed.");

            return StatusCode(500, new
            {
                success = false,
                exceptionType = ex.GetType().Name,
                message = "OpenIddict principal token acquisition failed."
            });
        }
    }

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