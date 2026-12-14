namespace HQ.MCPGateway.Constants;

/// <summary>
/// Constants that describe the MCP protocol contract the gateway implements.
/// </summary>
public static class McpConstants
{
    /// <summary>
    /// OAuth scope required to call the MCP endpoint.
    /// </summary>
    public const string Scope = "mcp";

    /// <summary>
    /// MCP protocol version advertised during initialization.
    /// </summary>
    public const string ProtocolVersion = "2025-06-18";
}
