using HQ.MCPGateway.Constants;
using Microsoft.AspNetCore;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using OpenIddict.Abstractions;
using OpenIddict.Server.AspNetCore;

namespace HQ.MCPGateway.Controllers;

using static OpenIddict.Abstractions.OpenIddictConstants;

public sealed partial class OAuthController
{
    [HttpPost("~" + EndpointPaths.OAuthToken)]
    [EnableRateLimiting("OAuthToken")]
    [AllowAnonymous]
    public async Task<IActionResult> Token()
    {
        var request = HttpContext.GetOpenIddictServerRequest()
                      ?? throw new InvalidOperationException(
                          "OAuth token request is unavailable.");

        if (!request.IsAuthorizationCodeGrantType() &&
            !request.IsRefreshTokenGrantType())
            return OAuthError(
                Errors.UnsupportedGrantType,
                "Unsupported grant type.");

        var authentication =
            await HttpContext.AuthenticateAsync(ServerScheme);

        if (!authentication.Succeeded ||
            authentication.Principal is null)
            return OAuthError(
                Errors.InvalidGrant,
                "The authorization grant is invalid.");

        var principal = authentication.Principal;

        var subject = principal.GetClaim(Claims.Subject);

        if (string.IsNullOrWhiteSpace(subject))
            return OAuthError(
                Errors.InvalidGrant,
                "The authorization grant has no subject.");

        principal.SetDestinations(claim =>
            claim.Type == Claims.Subject ||
            claim.Type == IdentityClaimTypes.EntraObjectId ||
            claim.Type == IdentityClaimTypes.EntraTenantId ||
            claim.Type == IdentityClaimTypes.EntraUserId ||
            claim.Type == IdentityClaimTypes.EntraUserTenantId
                ? new[] { Destinations.AccessToken }
                : Array.Empty<string>());

        return SignIn(principal, ServerScheme);
    }
}
