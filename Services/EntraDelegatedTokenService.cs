using System.Security.Claims;
using HQ.MCPGateway.Constants;
using HQ.MCPGateway.Extensions;
using Microsoft.Identity.Client;
using Microsoft.Identity.Web;

namespace HQ.MCPGateway.Services;

/// <summary>
/// Acquires delegated Microsoft Entra access tokens on behalf of the signed-in gateway user (On-Behalf-Of flow).
/// </summary>
/// <seealso cref="EntraDelegatedTokenService"/>
/// <seealso cref="EntraDirectoryService"/>
public interface IEntraDelegatedTokenService
{
    /// <summary>
    /// Gets an access token for the given downstream API scope, acting as the signed-in user.
    /// </summary>
    /// <param name="user">The signed-in user's claims principal.</param>
    /// <param name="scope">The downstream API scope to request.</param>
    /// <returns>The access token string.</returns>
    /// <exception cref="UnauthorizedAccessException">Thrown when the user is unauthenticated or the tenant does not match.</exception>
    Task<string> GetTokenAsync(
        ClaimsPrincipal user,
        string scope);
}

/// <summary>
/// Implements <see cref="IEntraDelegatedTokenService"/> by validating the tenant of the signed-in user and then calling
/// <see cref="ITokenAcquisition"/> with a reconstructed identity that MSAL can resolve from the cache.
/// </summary>
/// <param name="tokenAcquisition">Microsoft.Identity.Web token acquisition service.</param>
/// <param name="configuration">Application configuration; supplies <c>AzureAd:TenantId</c>.</param>
/// <param name="environment">Hosting environment; enables verbose claim logging in Development.</param>
/// <param name="logger">Logger for diagnostics and re-challenge warnings.</param>
public sealed class EntraDelegatedTokenService(
    ITokenAcquisition tokenAcquisition,
    IConfiguration configuration,
    IWebHostEnvironment environment,
    ILogger<EntraDelegatedTokenService> logger)
    : IEntraDelegatedTokenService
{
    /// <summary>
    /// Validates the user's Entra identity and tenant, then acquires a delegated token for <paramref name="scope"/>.
    /// </summary>
    /// <param name="user">The signed-in user's claims principal.</param>
    /// <param name="scope">The downstream API scope to request.</param>
    /// <returns>The access token string.</returns>
    /// <exception cref="UnauthorizedAccessException">Thrown when the user is not authenticated, the identity or tenant is invalid, or the account tenant does not match.</exception>
    /// <exception cref="InvalidOperationException">Thrown when <paramref name="scope"/> is empty.</exception>
    /// <exception cref="MsalUiRequiredException">Thrown when the user must interactively consent again; it is logged and rethrown.</exception>
    /// <seealso cref="IEntraDelegatedTokenService.GetTokenAsync"/>
    public async Task<string> GetTokenAsync(
        ClaimsPrincipal user,
        string scope)
    {
        if (user.Identity?.IsAuthenticated != true)
            throw new UnauthorizedAccessException(
                "Authenticated user required.");

        var objectId = user.ResolveObjectIdOrNull();

        var tenantId = user.ResolveTenantIdOrNull();

        if (string.IsNullOrWhiteSpace(objectId) ||
            string.IsNullOrWhiteSpace(tenantId))
            throw new UnauthorizedAccessException(
                "Invalid Entra identity association.");

        var expectedTenant =
            configuration["AzureAd:TenantId"];

        if (!string.Equals(
                tenantId,
                expectedTenant,
                StringComparison.OrdinalIgnoreCase))
            throw new UnauthorizedAccessException(
                "Unexpected Entra tenant.");

        if (string.IsNullOrWhiteSpace(scope))
            throw new InvalidOperationException(
                "Downstream API scope is missing.");

        try
        {
            if (environment.IsDevelopment())
            {
                logger.LogDebug(
                    "Entra token acquisition: ObjectId={ObjectId}, " +
                    "TenantId={TenantId}, AuthType={AuthType}, " +
                    "ClaimTypes={ClaimTypes}",
                    objectId,
                    tenantId,
                    user.Identity?.AuthenticationType,
                    string.Join(",", user.Claims.Select(c => c.Type)));
            }

            var utid = user.FindFirst(IdentityClaimTypes.EntraUserTenantId)?.Value
                       ?? user.FindFirst(IdentityClaimTypes.UserTenantId)?.Value
                       ?? tenantId;

            if (!string.Equals(
                    utid,
                    tenantId,
                    StringComparison.OrdinalIgnoreCase))
                throw new UnauthorizedAccessException(
                    "Entra account tenant mismatch.");

            // Microsoft.Identity.Web finds the cached account from uid/utid or
            // objectidentifier/tenantid claims. Gateway-issued tokens carry these as
            // entra_* claims, so map them onto a principal MSAL can resolve.
            var uid = user.FindFirst(IdentityClaimTypes.EntraUserId)?.Value
                      ?? user.FindFirst(IdentityClaimTypes.UserId)?.Value
                      ?? objectId;

            var identity = new ClaimsIdentity(
                AuthSchemes.OpenIdConnect,
                ClaimTypes.Name,
                ClaimTypes.Role);

            identity.AddClaim(new Claim(
                IdentityClaimTypes.LegacyObjectId,
                objectId));

            identity.AddClaim(new Claim(
                IdentityClaimTypes.LegacyTenantId,
                tenantId));

            identity.AddClaim(new Claim(IdentityClaimTypes.UserId, uid));
            identity.AddClaim(new Claim(IdentityClaimTypes.UserTenantId, utid));

            // Login hint lets MSAL resolve the cached account when uid/utid lookup misses.
            var loginHint = user.FindFirst("preferred_username")?.Value
                            ?? user.FindFirst(ClaimTypes.Upn)?.Value
                            ?? user.FindFirst(ClaimTypes.Email)?.Value;

            if (!string.IsNullOrWhiteSpace(loginHint))
                identity.AddClaim(new Claim("preferred_username", loginHint));

            return await tokenAcquisition.GetAccessTokenForUserAsync(
                new[] { scope },
                tenantId: tenantId,
                authenticationScheme: AuthSchemes.OpenIdConnect,
                user: new ClaimsPrincipal(identity));
        }
        catch (MsalUiRequiredException)
        {
            logger.LogWarning(
                "Delegated authorization unavailable for user {ObjectId}",
                objectId);

            throw;
        }
    }
}