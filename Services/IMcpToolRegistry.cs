using HQ.MCPGateway.Contracts;

namespace HQ.MCPGateway.Services;

/// <summary>
/// Contract for supplying the list of MCP tools the gateway exposes.
/// </summary>
/// <seealso cref="McpToolDefinition"/>
public interface IMcpToolRegistry
{
    /// <summary>
    /// Gets the tool definitions currently available.
    /// </summary>
    /// <returns>A read-only list of <see cref="McpToolDefinition"/> objects.</returns>
    IReadOnlyList<McpToolDefinition> GetTools();
}
