using System.Security.Claims;
using HQ.MCPGateway.Constants;

namespace HQ.MCPGateway.Extensions;

public static class ClaimsPrincipalExtensions
{
    public static string? ResolveObjectIdOrNull(this ClaimsPrincipal principal)
    {
        return principal.FindFirst(IdentityClaimTypes.EntraObjectId)?.Value
               ?? principal.FindFirst(IdentityClaimTypes.ObjectId)?.Value
               ?? principal.FindFirst(IdentityClaimTypes.LegacyObjectId)?.Value;
    }

    public static string? ResolveTenantIdOrNull(this ClaimsPrincipal principal)
    {
        return principal.FindFirst(IdentityClaimTypes.EntraTenantId)?.Value
               ?? principal.FindFirst(IdentityClaimTypes.TenantId)?.Value
               ?? principal.FindFirst(IdentityClaimTypes.LegacyTenantId)?.Value;
    }
}
