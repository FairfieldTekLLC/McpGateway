namespace HQ.MCPGateway.Models;

/// <summary>
/// Model for the grant audit page.
/// </summary>
public sealed class GrantHistoryViewModel
{
    public List<GrantAudit> Rows { get; set; } = [];

    /// <summary>Maps target principal object ids to display names where known.</summary>
    public Dictionary<string, string> TargetNames { get; set; } = [];

    /// <summary>Principals offered in the target principal selector.</summary>
    public List<PrincipalLookupItem> Principals { get; set; } = [];

    public string? Principal { get; set; }

    public string? Actor { get; set; }

    public int Page { get; set; } = 1;

    public int PageSize { get; set; } = 50;

    public int Total { get; set; }
}
