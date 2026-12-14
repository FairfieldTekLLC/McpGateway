namespace HQ.MCPGateway.Models;

/// <summary>
/// A single application setting stored in the database. Keys use colon-separated
/// configuration paths (for example <c>AzureAd:TenantId</c> or <c>OAuth:AllowedRedirectOrigins:0</c>).
/// </summary>
public sealed class AppSetting
{
    /// <summary>
    /// Gets or sets the colon-separated configuration key, for example <c>Gateway:BaseUrl</c>.
    /// </summary>
    public string Key { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the stored value as text, or <see langword="null"/> when the setting is unset.
    /// </summary>
    public string? Value { get; set; }
}
