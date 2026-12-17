using System.Security.Claims;
using HQ.MCPGateway.Constants;
using HQ.MCPGateway.Extensions;
using HQ.MCPGateway.Models;
using Microsoft.AspNetCore;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Identity.Web;
using OpenIddict.Abstractions;
using OpenIddict.Server.AspNetCore;

namespace HQ.MCPGateway.Controllers;

using static OpenIddict.Abstractions.OpenIddictConstants;

public sealed partial class OAuthController
{
    /// <summary>
    /// Handles the OAuth authorization endpoint for the authorization-code flow.
    /// </summary>
    /// <returns>
    /// A consent view, a redirect to Entra sign-in, or an OAuth error result. When consent is already
    /// granted, the OpenIddict request is allowed to continue.
    /// </returns>
    /// <remarks>
    /// Explicit-consent clients require a stored approval (see <see cref="Consent"/>) that is valid for
    /// <see cref="ConsentGrantLifetime"/>. Unauthenticated users are challenged with OpenID Connect and
    /// returned to this endpoint afterward.
    /// </remarks>
    /// <exception cref="InvalidOperationException">Thrown when the OpenIddict authorization request is unavailable.</exception>
    /// <seealso cref="OAuthController"/>
    [HttpGet("~" + EndpointPaths.OAuthAuthorize)]
    [HttpPost("~" + EndpointPaths.OAuthAuthorize)]
    [EnableRateLimiting("OAuthAuthorize")]
    [AllowAnonymous]
    public async Task<IActionResult> Authorize()
    {
        var request = HttpContext.GetOpenIddictServerRequest()
                      ?? throw new InvalidOperationException(
                          "OAuth authorization request is unavailable.");

        if (string.Equals(Request.Query["consent_denied"], "1", StringComparison.Ordinal))
            return OAuthError(
                Errors.AccessDenied,
                "The resource owner denied the request.");

        if (string.IsNullOrWhiteSpace(request.ClientId))
            return OAuthError(
                Errors.InvalidClient,
                "A client ID is required.");

        var application =
            await applications.FindByClientIdAsync(
                request.ClientId);

        if (application is null)
            return OAuthError(
                Errors.InvalidClient,
                "The OAuth client is not registered.");

        var consentType = await applications.GetConsentTypeAsync(application);

        // Explicit-consent clients require a stored user approval before tokens are issued.
        var requiresConsent = string.Equals(consentType, ConsentTypes.Explicit, StringComparison.Ordinal);

        // Authenticate using the existing Entra-backed cookie.
        var authentication =
            await HttpContext.AuthenticateAsync(AuthSchemes.Cookies);

        if (!authentication.Succeeded ||
            authentication.Principal is null)
        {
            var returnUrl =
                Request.PathBase +
                Request.Path +
                Request.QueryString;

            return Challenge(
                new AuthenticationProperties
                {
                    RedirectUri = returnUrl
                },
                AuthSchemes.OpenIdConnect);
        }

        var user = authentication.Principal;

        if (requiresConsent)
        {
            var subjectForConsent = user.ResolveObjectIdOrNull();

            if (string.IsNullOrWhiteSpace(subjectForConsent))
                return OAuthError(
                    Errors.AccessDenied,
                    "The authenticated user has no Entra object ID.");

            var scopesForConsent = request.GetScopes().ToArray();
            var consentScope = string.Join(" ", scopesForConsent.OrderBy(s => s, StringComparer.Ordinal));

            var grantedAfter = DateTimeOffset.UtcNow.Subtract(ConsentGrantLifetime);

            var alreadyGranted = await db.OAuthConsentGrants.AnyAsync(g =>
                g.Subject == subjectForConsent &&
                g.ClientId == request.ClientId &&
                g.Scope == consentScope &&
                g.GrantedUtc >= grantedAfter);

            if (!alreadyGranted)
            {
                // Re-post the original OIDC parameters through the consent form.
                var parameters = Request.HasFormContentType
                    ? Request.Form.ToDictionary(k => k.Key, v => v.Value.ToString())
                    : Request.Query.ToDictionary(k => k.Key, v => v.Value.ToString());

                return View("Consent", new ConsentViewModel
                {
                    ClientId = request.ClientId,
                    ClientName = await applications.GetDisplayNameAsync(application) ?? request.ClientId,
                    Scopes = scopesForConsent,
                    OriginalParameters = parameters
                });
            }
        }

        var objectId = user.ResolveObjectIdOrNull();

        if (string.IsNullOrWhiteSpace(objectId))
            return OAuthError(
                Errors.AccessDenied,
                "The authenticated user has no Entra object ID.");

        var requestedScopes = request.GetScopes().ToArray();

        // Only the MCP scope and offline_access (refresh tokens) are supported.
        if (requestedScopes.Any(scope =>
                scope != McpConstants.Scope &&
                scope != "offline_access"))
            return OAuthError(
                Errors.InvalidScope,
                "An unsupported OAuth scope was requested.");

        if (!requestedScopes.Contains(McpConstants.Scope))
            return OAuthError(
                Errors.InvalidScope,
                "The mcp scope is required.");

        var identity = new ClaimsIdentity(
            "OpenIddict",
            Claims.Name,
            Claims.Role);

        identity.AddClaim(
            new Claim(Claims.Subject, objectId));

        // Preserve the Entra tenant associated with this user.
        var tenantId = user.ResolveTenantIdOrNull();

        if (string.IsNullOrWhiteSpace(tenantId))
            return OAuthError(
                Errors.AccessDenied,
                "The authenticated user has no Entra tenant ID.");

        identity.AddClaim(
            new Claim(IdentityClaimTypes.EntraTenantId, tenantId));

        identity.AddClaim(
            new Claim(IdentityClaimTypes.EntraObjectId, objectId));

        var uid = user.FindFirst(IdentityClaimTypes.UserId)?.Value;
        var utid = user.FindFirst(IdentityClaimTypes.UserTenantId)?.Value;

        if (string.IsNullOrWhiteSpace(uid) ||
            string.IsNullOrWhiteSpace(utid))
            return OAuthError(
                Errors.AccessDenied,
                "Entra account identifiers are missing.");

        identity.AddClaim(new Claim(IdentityClaimTypes.EntraUserId, uid));
        identity.AddClaim(new Claim(IdentityClaimTypes.EntraUserTenantId, utid));

        var principal = new ClaimsPrincipal(identity);

        principal.SetScopes(requestedScopes);

        principal.SetResources(gatewayOptions.Value.McpResource);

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
