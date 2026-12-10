namespace HQ.MCPGateway.Constants;

public static class IdentityClaimTypes
{
    public const string Subject = "sub";

    public const string Scope = "scope";
    public const string ScopeShort = "scp";

    public const string ObjectId = "oid";
    public const string TenantId = "tid";
    public const string UserId = "uid";
    public const string UserTenantId = "utid";

    public const string EntraObjectId = "entra_oid";
    public const string EntraTenantId = "entra_tid";
    public const string EntraUserId = "entra_uid";
    public const string EntraUserTenantId = "entra_utid";

    public const string LegacyObjectId = "http://schemas.microsoft.com/identity/claims/objectidentifier";
    public const string LegacyTenantId = "http://schemas.microsoft.com/identity/claims/tenantid";
}
