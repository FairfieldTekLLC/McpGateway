namespace HQ.MCPGateway.Constants;

/// <summary>
/// JSON-RPC method names defined by the MCP specification and handled by the gateway dispatcher.
/// </summary>
public static class McpMethodNames
{
    /// <summary>
    /// Handshake method that negotiates protocol version and capabilities.
    /// </summary>
    public const string Initialize = "initialize";

    /// <summary>
    /// Liveness check method.
    /// </summary>
    public const string Ping = "ping";

    /// <summary>
    /// Method that lists the tools available to the caller.
    /// </summary>
    public const string ToolsList = "tools/list";

    /// <summary>
    /// Method that invokes a tool by name.
    /// </summary>
    public const string ToolsCall = "tools/call";

    /// <summary>
    /// Client notification sent after a successful <c>initialize</c> handshake.
    /// </summary>
    public const string NotificationsInitialized = "notifications/initialized";
}
