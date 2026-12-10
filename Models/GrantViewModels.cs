namespace HQ.MCPGateway.Models;

public sealed class PrincipalLookupItem
{
    /// <summary>
    ///     Gets or sets the principal object identifier.
    /// </summary>
    public string ObjectId { get; set; } = "";

    /// <summary>
    ///     Gets or sets the principal display name.
    /// </summary>
    public string DisplayName { get; set; } = "";
}

public sealed class GrantToolRow
{
    public int McpToolId { get; set; }
    public string Tool { get; set; } = "";
    public bool Allowed { get; set; }
}

public sealed class GrantBulkUpdateInput
{
    public string PrincipalObjectId { get; set; } = "";
    public List<GrantToolRow> Tools { get; set; } = [];
}

public sealed class GrantPageViewModel
{
    /// <summary>
    ///     Gets or sets the selected principal object identifier.
    /// </summary>
    public string? SelectedPrincipalObjectId { get; set; }

    /// <summary>
    ///     Gets or sets the selected principal display label.
    /// </summary>
    public string? SelectedPrincipalLabel { get; set; }

    /// <summary>
    ///     Gets or sets available principal suggestions.
    /// </summary>
    public List<PrincipalLookupItem> Principals { get; set; } = [];

    /// <summary>
    ///     Gets or sets all available tools and allowed flags for the selected principal.
    /// </summary>
    public List<GrantToolRow> ToolRows { get; set; } = [];

    /// <summary>
    ///     Gets or sets bulk update payload.
    /// </summary>
    public GrantBulkUpdateInput BulkInput { get; set; } = new();
}