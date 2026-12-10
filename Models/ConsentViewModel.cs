namespace HQ.MCPGateway.Models;

// Data for the OAuth consent screen shown to users of explicit-consent clients.
public sealed class ConsentViewModel
{
    public string ClientId { get; set; } = "";

    public string ClientName { get; set; } = "";

    public string[] Scopes { get; set; } = Array.Empty<string>();

    public Dictionary<string, string> OriginalParameters { get; set; } = new();
}
