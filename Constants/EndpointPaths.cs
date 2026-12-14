namespace HQ.MCPGateway.Constants;

/// <summary>
/// Route templates and paths for the MCP endpoint, OAuth endpoints, and well-known discovery documents.
/// </summary>
public static class EndpointPaths
{
    /// <summary>
    /// Route segment that hosts the MCP JSON-RPC endpoint.
    /// </summary>
    public const string McpRoute = "mcp";

    /// <summary>
    /// OAuth authorization endpoint. See <c>OAuthController.Authorize</c>.
    /// </summary>
    public const string OAuthAuthorize = "/oauth/authorize";

    /// <summary>
    /// OAuth token endpoint that issues access tokens.
    /// </summary>
    public const string OAuthToken = "/oauth/token";

    /// <summary>
    /// Consent page shown to users during explicit-consent authorization.
    /// </summary>
    public const string OAuthConsent = "/oauth/consent";

    /// <summary>
    /// Endpoint listing the current user's consent grants.
    /// </summary>
    public const string OAuthConsents = "/oauth/consents";

    /// <summary>
    /// Endpoint that revokes a set of consent grants.
    /// </summary>
    public const string OAuthConsentRevoke = "/oauth/consents/revoke";

    /// <summary>
    /// Endpoint that revokes a single consent grant by its integer identifier.
    /// </summary>
    public const string OAuthConsentById = "/oauth/consents/{id:int}";

    /// <summary>
    /// Dynamic client registration endpoint. See <c>OAuthRegistrationController</c>.
    /// </summary>
    public const string OAuthRegister = "oauth/register";

    /// <summary>
    /// RFC 9728 protected-resource metadata document for the gateway.
    /// </summary>
    public const string WellKnownOAuthProtectedResource = "/.well-known/oauth-protected-resource";

    /// <summary>
    /// RFC 9728 protected-resource metadata document specific to the MCP resource.
    /// </summary>
    public const string WellKnownOAuthProtectedResourceMcp = "/.well-known/oauth-protected-resource/mcp";

    /// <summary>
    /// Page users are redirected to when they lack permission.
    /// </summary>
    public const string AccessDenied = "/access-denied";
}
