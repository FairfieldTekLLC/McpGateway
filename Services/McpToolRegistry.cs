using HQ.MCPGateway.Contracts;

namespace HQ.MCPGateway.Services;

public sealed class McpToolRegistry : IMcpToolRegistry
{
    private static readonly McpToolDefinition[] Tools =
    {
        new(
            "search_tools",
            "Search tools available to the current user. Returns total, hasMore and a page of tools; if hasMore is true, call again with offset increased by the number returned. An empty query lists all available tools.",
            new McpToolInputSchema(
                "object",
                new Dictionary<string, McpSchemaProperty>
                {
                    ["query"] = new("string"),
                    ["offset"] = new("integer", "Number of results to skip (default 0)"),
                    ["limit"] = new("integer", "Maximum results to return (default 100, max 200)")
                },
                new[] { "query" })),
        new(
            "get_tool_schema",
            "Retrieve a discovered tool's schema",
            new McpToolInputSchema(
                "object",
                new Dictionary<string, McpSchemaProperty>
                {
                    ["toolId"] = new("integer")
                },
                new[] { "toolId" })),
        new(
            "execute_tool",
            "Execute an authorized discovered tool",
            new McpToolInputSchema(
                "object",
                new Dictionary<string, McpSchemaProperty>
                {
                    ["toolId"] = new("integer"),
                    ["arguments"] = new("object")
                },
                new[] { "toolId", "arguments" })),
        new(
            "get_log_entry",
            "Retrieve a gateway log entry (audit record) by its numeric id, or by the correlationId returned in an error. Provide one of the two. Non-admin users can only retrieve their own entries.",
            new McpToolInputSchema(
                "object",
                new Dictionary<string, McpSchemaProperty>
                {
                    ["id"] = new("integer", "Log entry identifier"),
                    ["correlationId"] = new("string", "Correlation ID from a gateway error response")
                },
                Array.Empty<string>()))
    };

    public IReadOnlyList<McpToolDefinition> GetTools() => Tools;
}
