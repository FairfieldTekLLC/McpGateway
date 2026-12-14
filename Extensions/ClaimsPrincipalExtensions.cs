using System.Security.Claims;
using HQ.MCPGateway.Constants;

namespace HQ.MCPGateway.Extensions;

/// <summary>
/// Extension methods that resolve the Entra object and tenant identifiers from a <see cref="ClaimsPrincipal"/>.
/// </summary>
/// <remarks>
/// Each method checks the gateway-specific claim first, then the standard short name, then the legacy URI. The first match wins.
/// </remarks>
public static class ClaimsPrincipalExtensions
{
    /// <summary>
    /// Returns the caller's Entra object identifier, checking <see cref="IdentityClaimTypes.EntraObjectId"/>, <see cref="IdentityClaimTypes.ObjectId"/>, then <see cref="IdentityClaimTypes.LegacyObjectId"/>.
    /// </summary>
    /// <param name="principal">The principal whose claims are searched.</param>
    /// <returns>The object identifier, or null when no matching claim exists.</returns>
    public static string? ResolveObjectIdOrNull(this ClaimsPrincipal principal)
    {
        return principal.FindFirst(IdentityClaimTypes.EntraObjectId)?.Value
               ?? principal.FindFirst(IdentityClaimTypes.ObjectId)?.Value
               ?? principal.FindFirst(IdentityClaimTypes.LegacyObjectId)?.Value;
    }

    /// <summary>
    /// Returns the caller's Entra tenant identifier, checking <see cref="IdentityClaimTypes.EntraTenantId"/>, <see cref="IdentityClaimTypes.TenantId"/>, then <see cref="IdentityClaimTypes.LegacyTenantId"/>.
    /// </summary>
    /// <param name="principal">The principal whose claims are searched.</param>
    /// <returns>The tenant identifier, or null when no matching claim exists.</returns>
    public static string? ResolveTenantIdOrNull(this ClaimsPrincipal principal)
    {
        return principal.FindFirst(IdentityClaimTypes.EntraTenantId)?.Value
               ?? principal.FindFirst(IdentityClaimTypes.TenantId)?.Value
               ?? principal.FindFirst(IdentityClaimTypes.LegacyTenantId)?.Value;
    }
}
