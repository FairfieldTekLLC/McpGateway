namespace HQ.MCPGateway.Constants;

public static class EndpointPaths
{
    public const string McpRoute = "mcp";

    public const string OAuthAuthorize = "/oauth/authorize";
    public const string OAuthToken = "/oauth/token";
    public const string OAuthConsent = "/oauth/consent";
    public const string OAuthConsents = "/oauth/consents";
    public const string OAuthConsentRevoke = "/oauth/consents/revoke";
    public const string OAuthConsentById = "/oauth/consents/{id:int}";
    public const string OAuthRegister = "oauth/register";

    public const string WellKnownOAuthProtectedResource = "/.well-known/oauth-protected-resource";
    public const string WellKnownOAuthProtectedResourceMcp = "/.well-known/oauth-protected-resource/mcp";

    public const string AccessDenied = "/access-denied";

    public const string UpstreamOAuthRoute = "upstream-oauth";
    public const string UpstreamOAuthStart = "start/{serverId:int}";
    public const string UpstreamOAuthCallback = "callback";
}
