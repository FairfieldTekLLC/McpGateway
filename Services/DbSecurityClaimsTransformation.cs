using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Caching.Memory;

namespace HQ.MCPGateway.Services;

public sealed class DbSecurityClaimsTransformation(
    SecurityUserService users,
    IMemoryCache cache) : IClaimsTransformation
{
    // How long an admin/active snapshot is reused before it is read from the database again.
    private static readonly TimeSpan AdminFlagCacheDuration = TimeSpan.FromSeconds(30);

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