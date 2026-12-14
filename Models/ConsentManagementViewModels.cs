namespace HQ.MCPGateway.Models;

/// <summary>
/// A row in the consent management list, showing one OAuth consent grant.
/// </summary>
public sealed class ConsentGrantListItem
{
    /// <summary>Gets or sets the grant identifier.</summary>
    public int Id { get; set; }

    /// <summary>Gets or sets the OAuth client identifier.</summary>
    public string ClientId { get; set; } = "";

    /// <summary>Gets or sets the client display name.</summary>
    public string ClientName { get; set; } = "";

    /// <summary>Gets or sets the granted scopes.</summary>
    public string Scope { get; set; } = "";

    /// <summary>Gets or sets when consent was granted, in UTC.</summary>
    public DateTimeOffset GrantedUtc { get; set; }

    /// <summary>Gets or sets a value indicating whether the grant has expired.</summary>
    public bool IsExpired { get; set; }
}

/// <summary>
/// Model for the consent management page, listing <see cref="ConsentGrantListItem"/> entries.
/// </summary>
public sealed class ConsentManagementViewModel
{
    /// <summary>Gets or sets the consent grants to display.</summary>
    public List<ConsentGrantListItem> Grants { get; set; } = [];
}
