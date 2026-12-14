using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Caching.Memory;

namespace HQ.MCPGateway.Services;

/// <summary>
/// Adds the <c>Gateway.Admin</c> role claim to authenticated principals whose database record is an active administrator.
/// Results are cached per user for <see cref="AdminFlagCacheDuration"/>.
/// </summary>
/// <param name="users">Service used to load or create the user record.</param>
/// <param name="cache">Memory cache that holds the admin and active flags.</param>
/// <seealso cref="SecurityUserService"/>
public sealed class DbSecurityClaimsTransformation(
    SecurityUserService users,
    IMemoryCache cache) : IClaimsTransformation
{
    /// <summary>
    /// How long an admin/active snapshot is reused before it is read from the database again.
    /// </summary>
    private static readonly TimeSpan AdminFlagCacheDuration = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Applies the administrator role claim to the principal when the user is an active gateway administrator.
    /// </summary>
    /// <param name="principal">The principal produced by authentication.</param>
    /// <returns>The same principal, with the <c>Gateway.Admin</c> role added when applicable.</returns>
    /// <seealso cref="SecurityUserService.EnsureExistsAsync"/>
    public async Task<ClaimsPrincipal> TransformAsync(
        ClaimsPrincipal principal)
    {
        if (principal.Identity?.IsAuthenticated != true)
            return principal;

        var subject = SecurityUserService.ResolveSubject(principal);
        if (string.IsNullOrWhiteSpace(subject))
            return principal;

        // The database is read at most once per cache period for each user.
        // Last-seen timestamps are updated by the controllers, not here.
        var userSecurity = await cache.GetOrCreateAsync(
            "gateway-admin:" + subject,
            async entry =>
            {
                entry.AbsoluteExpirationRelativeToNow = AdminFlagCacheDuration;

                var user = await users.EnsureExistsAsync(
                    principal,
                    CancellationToken.None);

                return (IsActive: user?.IsActive ?? false, IsGatewayAdmin: user?.IsGatewayAdmin ?? false);
            });

        if (principal.Identity is ClaimsIdentity identity &&
            userSecurity.IsActive &&
            userSecurity.IsGatewayAdmin &&
            !principal.Claims.Any(c =>
                c.Type == ClaimTypes.Role &&
                c.Value == "Gateway.Admin"))
            identity.AddClaim(
                new Claim(ClaimTypes.Role, "Gateway.Admin"));

        return principal;
    }
}