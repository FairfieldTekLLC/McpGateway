namespace HQ.MCPGateway.Contracts;

/// <summary>
/// Describes an MCP tool as returned by <c>tools/list</c>.
/// </summary>
/// <param name="Name">The tool name that clients use in <c>tools/call</c>.</param>
/// <param name="Description">A human-readable description of what the tool does.</param>
/// <param name="InputSchema">The JSON schema describing the tool's arguments.</param>
public sealed record McpToolDefinition(
    string Name,
    string Description,
    McpToolInputSchema InputSchema);

/// <summary>
/// The root JSON schema object for a tool's input arguments.
/// </summary>
/// <param name="Type">The JSON schema type, normally <c>object</c>.</param>
/// <param name="Properties">The argument schemas keyed by argument name.</param>
/// <param name="Required">The argument names that callers must supply.</param>
public sealed record McpToolInputSchema(
    string Type,
    IReadOnlyDictionary<string, McpSchemaProperty> Properties,
    IReadOnlyList<string> Required);

/// <summary>
/// The schema for a single tool argument.
/// </summary>
/// <param name="Type">The JSON schema type, such as <c>string</c>, <c>number</c>, or <c>boolean</c>.</param>
/// <param name="Description">An optional description of the argument.</param>
public sealed record McpSchemaProperty(
    string Type,
    string? Description = null);
