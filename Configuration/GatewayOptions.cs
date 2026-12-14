namespace HQ.MCPGateway.Configuration;

/// <summary>
/// Bound from the <c>Gateway</c> configuration section. Supplies the public URLs advertised to OAuth clients.
/// </summary>
public sealed class GatewayOptions
{
    /// <summary>
    /// Public base URL of the gateway, such as <c>https://gateway.example.com</c>.
    /// </summary>
    public string BaseUrl { get; set; } = string.Empty;

    /// <summary>
    /// Resource identifier of the MCP endpoint, used in protected-resource metadata and token audience checks.
    /// </summary>
    public string McpResource { get; set; } = string.Empty;

    /// <summary>
    /// Absolute URL of the dynamic client registration endpoint (<see cref="EndpointPaths.OAuthRegister"/>).
    /// </summary>
    public string OAuthRegistrationEndpoint { get; set; } = string.Empty;
}
