namespace HQ.MCPGateway.Models;

/// <summary>
/// A single application setting stored in the database. Keys use colon-separated
/// configuration paths (for example <c>AzureAd:TenantId</c> or <c>OAuth:AllowedRedirectOrigins:0</c>).
/// </summary>
public sealed class AppSetting
{
    public string Key { get; set; } = string.Empty;

    public string? Value { get; set; }
}
