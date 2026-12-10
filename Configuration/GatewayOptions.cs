namespace HQ.MCPGateway.Configuration;

public sealed class GatewayOptions
{
    public string BaseUrl { get; set; } = string.Empty;
    public string McpResource { get; set; } = string.Empty;
    public string OAuthRegistrationEndpoint { get; set; } = string.Empty;
    public string UpstreamOAuthIssuer { get; set; } = string.Empty;
    public string UpstreamOAuthCallbackUrl { get; set; } = string.Empty;
}
