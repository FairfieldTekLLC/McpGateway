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

        // Continue with the existing Entra delegated token and claims flow below.
        // Acquire delegated Entra authorization for HQ.GitHubMCP.
        // The authenticated Entra cookie principal identifies the account.

        var githubScope =
            configuration["DownstreamApis:GitHubMcp:Scopes:0"]
            ?? throw new InvalidOperationException(
                "GitHub MCP delegated scope is missing.");

        try
        {
            var accessToken =
                await tokenAcquisition.GetAccessTokenForUserAsync(
                    new[] { githubScope },
                    authenticationScheme: AuthSchemes.OpenIdConnect,
                    user: user);

            if (string.IsNullOrWhiteSpace(accessToken))
                throw new InvalidOperationException(
                    "Microsoft Entra returned an empty access token.");

            logger.LogInformation(
                "Delegated Entra token acquired successfully.");
        }
        catch (MicrosoftIdentityWebChallengeUserException ex)
        {
            logger.LogInformation(ex, "Delegated Entra token requires user interaction.");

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
        catch (Exception ex)
        {
            logger.LogWarning(
                ex,
                "Delegated Entra token acquisition failed.");

            return OAuthError(
                Errors.AccessDenied,
                "Downstream Entra authorization is unavailable. " +
                "Please sign in again or contact your administrator.");
        }

        var objectId = user.ResolveObjectIdOrNull();

        if (string.IsNullOrWhiteSpace(objectId))
            return OAuthError(
                Errors.AccessDenied,
                "The authenticated user has no Entra object ID.");

        var requestedScopes = request.GetScopes().ToArray();

        // Only the MCP scope is currently supported.
        if (requestedScopes.Any(scope => scope != McpConstants.Scope))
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
