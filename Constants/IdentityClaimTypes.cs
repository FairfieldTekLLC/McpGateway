namespace HQ.MCPGateway.Constants;

/// <summary>
/// Claim type names read from access tokens and identities, including the Entra and legacy variants.
/// </summary>
/// <remarks>
/// Consumers such as <c>ClaimsPrincipalExtensions</c> check several of these names, in order, to resolve the caller's identity.
/// </remarks>
public static class IdentityClaimTypes
{
    /// <summary>
    /// Standard JWT subject claim.
    /// </summary>
    public const string Subject = "sub";

    /// <summary>
    /// Standard OAuth scope claim, space-delimited.
    /// </summary>
    public const string Scope = "scope";

    /// <summary>
    /// Short-form scope claim emitted by Microsoft identity tokens.
    /// </summary>
    public const string ScopeShort = "scp";

    /// <summary>
    /// Entra object identifier claim (short form).
    /// </summary>
    public const string ObjectId = "oid";

    /// <summary>
    /// Entra tenant identifier claim (short form).
    /// </summary>
    public const string TenantId = "tid";

    /// <summary>
    /// Gateway user identifier claim.
    /// </summary>
    public const string UserId = "uid";

    /// <summary>
    /// Gateway user tenant identifier claim.
    /// </summary>
    public const string UserTenantId = "utid";

    /// <summary>
    /// Entra object identifier claim copied into a gateway-specific name.
    /// </summary>
    public const string EntraObjectId = "entra_oid";

    /// <summary>
    /// Entra tenant identifier claim copied into a gateway-specific name.
    /// </summary>
    public const string EntraTenantId = "entra_tid";

    /// <summary>
    /// Entra user identifier claim copied into a gateway-specific name.
    /// </summary>
    public const string EntraUserId = "entra_uid";

    /// <summary>
    /// Entra user tenant identifier claim copied into a gateway-specific name.
    /// </summary>
    public const string EntraUserTenantId = "entra_utid";

    /// <summary>
    /// Legacy WS-Federation object identifier claim URI.
    /// </summary>
    public const string LegacyObjectId = "http://schemas.microsoft.com/identity/claims/objectidentifier";

    /// <summary>
    /// Legacy WS-Federation tenant identifier claim URI.
    /// </summary>
    public const string LegacyTenantId = "http://schemas.microsoft.com/identity/claims/tenantid";
}
