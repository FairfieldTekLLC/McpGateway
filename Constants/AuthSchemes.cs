namespace HQ.MCPGateway.Constants;

/// <summary>
/// Authentication scheme names used when configuring and challenging authentication handlers.
/// </summary>
public static class AuthSchemes
{
    /// <summary>
    /// Cookie scheme that stores the signed-in browser session.
    /// </summary>
    public const string Cookies = "Cookies";

    /// <summary>
    /// OpenID Connect scheme used to sign users in through Microsoft Entra ID.
    /// </summary>
    public const string OpenIdConnect = "OpenIdConnect";

    /// <summary>
    /// OpenIddict scheme that validates bearer access tokens presented to MCP and API endpoints.
    /// </summary>
    public const string OpenIddictValidation = "OpenIddict.Validation.AspNetCore";
}
