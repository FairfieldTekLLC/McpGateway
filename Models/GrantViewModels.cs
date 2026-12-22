namespace HQ.MCPGateway.Models;

/// <summary>
/// A principal suggestion for the grant editor.
/// </summary>
public sealed class PrincipalLookupItem
{
    /// <summary>Gets or sets the principal object identifier.</summary>
    public string ObjectId { get; set; } = "";

    /// <summary>
    ///     Gets or sets the principal display name.
    /// </summary>
    public string DisplayName { get; set; } = "";
}

/// <summary>
/// One tool and its allow/deny state for a principal in the grant editor.
/// </summary>
public sealed class GrantToolRow
{
    /// <summary>Gets or sets the tool identifier.</summary>
    public int McpToolId { get; set; }

    /// <summary>Gets or sets the tool display label.</summary>
    public string Tool { get; set; } = "";

    /// <summary>Gets or sets the MCP server name that owns the tool.</summary>
    public string Server { get; set; } = "";

    /// <summary>Gets or sets a value indicating whether the principal may call the tool.</summary>
    public bool Allowed { get; set; }
}

/// <summary>
/// Posted payload that updates many tool grants for one principal at once.
/// </summary>
public sealed class GrantBulkUpdateInput
{
    /// <summary>Gets or sets the Entra object identifier of the principal being updated.</summary>
    public string PrincipalObjectId { get; set; } = "";

    /// <summary>Gets or sets the tool rows to save.</summary>
    public List<GrantToolRow> Tools { get; set; } = [];
}

/// <summary>
/// Model for the tool grant editor page. It holds the selected principal, suggestions, tool rows, and bulk update input.
/// </summary>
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