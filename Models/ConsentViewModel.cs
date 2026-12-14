namespace HQ.MCPGateway.Models;

/// <summary>
/// Data for the OAuth consent screen shown to users of explicit-consent clients.
/// </summary>
public sealed class ConsentViewModel
{
    /// <summary>Gets or sets the requesting OAuth client identifier.</summary>
    public string ClientId { get; set; } = "";

    /// <summary>Gets or sets the requesting client display name.</summary>
    public string ClientName { get; set; } = "";

    /// <summary>Gets or sets the scopes requested by the client.</summary>
    public string[] Scopes { get; set; } = Array.Empty<string>();

    /// <summary>Gets or sets the original authorization request parameters, replayed after consent is submitted.</summary>
    public Dictionary<string, string> OriginalParameters { get; set; } = new();
}
