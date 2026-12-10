namespace HQ.MCPGateway.Models;

public sealed class ConsentGrantListItem
{
    public int Id { get; set; }

    public string ClientId { get; set; } = "";

    public string ClientName { get; set; } = "";

    public string Scope { get; set; } = "";

    public DateTimeOffset GrantedUtc { get; set; }

    public bool IsExpired { get; set; }
}

public sealed class ConsentManagementViewModel
{
    public List<ConsentGrantListItem> Grants { get; set; } = [];
}
