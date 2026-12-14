namespace HQ.MCPGateway.Constants;

/// <summary>
/// Names of the ASP.NET Core authorization policies registered by the gateway.
/// </summary>
public static class AuthorizationPolicies
{
    /// <summary>
    /// Policy that requires the <c>Gateway.Admin</c> role. See <see cref="DbSecurityClaimsTransformation"/>.
    /// </summary>
    public const string GatewayAdmin = "GatewayAdmin";

    /// <summary>
    /// Policy that allows access to the MCP endpoint with a valid OpenIddict access token.
    /// </summary>
    public const string McpApiAccess = "McpApiAccess";
}
