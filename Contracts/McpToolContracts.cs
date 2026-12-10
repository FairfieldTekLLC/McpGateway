namespace HQ.MCPGateway.Contracts;

public sealed record McpToolDefinition(
    string Name,
    string Description,
    McpToolInputSchema InputSchema);

public sealed record McpToolInputSchema(
    string Type,
    IReadOnlyDictionary<string, McpSchemaProperty> Properties,
    IReadOnlyList<string> Required);

public sealed record McpSchemaProperty(
    string Type,
    string? Description = null);
