using HQ.MCPGateway.Contracts;

namespace HQ.MCPGateway.Services;

public interface IMcpToolRegistry
{
    IReadOnlyList<McpToolDefinition> GetTools();
}
