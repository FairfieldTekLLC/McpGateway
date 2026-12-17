using OpenIddict.Abstractions;
using OpenIddict.Server;
using OpenIddict.Validation;

namespace HQ.MCPGateway.Services;

/// <summary>
/// Logs every OpenIddict rejection (authorization, token, and access-token validation) as a structured warning.
/// Only protocol error details and non-secret request identifiers are logged: no tokens, codes, verifiers, or secrets.
/// </summary>
public sealed class OpenIddictRejectionLogger(ILogger<OpenIddictRejectionLogger> logger) :
    IOpenIddictServerHandler<OpenIddictServerEvents.ApplyAuthorizationResponseContext>,
    IOpenIddictServerHandler<OpenIddictServerEvents.ApplyTokenResponseContext>,
    IOpenIddictValidationHandler<OpenIddictValidationEvents.ProcessChallengeContext>
{
    private const int MaxLoggedLength = 512;

    public ValueTask HandleAsync(OpenIddictServerEvents.ApplyAuthorizationResponseContext context)
    {
        if (!string.IsNullOrEmpty(context.Response?.Error))
        {
            Log(
                "authorization",
                context.Response.Error,
                context.Response.ErrorDescription,
                context.Response.ErrorUri,
                context.Request?.ClientId,
                context.Request?.RedirectUri,
                context.Request?.Scope);
        }

        return default;
    }

    public ValueTask HandleAsync(OpenIddictServerEvents.ApplyTokenResponseContext context)
    {
        if (!string.IsNullOrEmpty(context.Response?.Error))
        {
            Log(
                "token",
                context.Response.Error,
                context.Response.ErrorDescription,
                context.Response.ErrorUri,
                context.Request?.ClientId,
                context.Request?.RedirectUri,
                context.Request?.Scope);
        }

        return default;
    }

    public ValueTask HandleAsync(OpenIddictValidationEvents.ProcessChallengeContext context)
    {
        Log(
            "mcp-access-token",
            context.Error ?? "missing_token",
            context.ErrorDescription,
            context.ErrorUri,
            clientId: null,
            redirectUri: null,
            scope: null);

        return default;
    }

    private void Log(
        string endpoint,
        string? error,
        string? description,
        string? errorUri,
        string? clientId,
        string? redirectUri,
        string? scope)
    {
        logger.LogWarning(
            "OpenIddict rejected request. Endpoint={Endpoint} Error={Error} Description={Description} ErrorUri={ErrorUri} ClientId={ClientId} RedirectUri={RedirectUri} Scope={Scope}",
            endpoint,
            Sanitize(error),
            Sanitize(description),
            Sanitize(errorUri),
            Sanitize(clientId),
            Sanitize(redirectUri),
            Sanitize(scope));
    }

    // Strip control characters (log forging) and cap length (log flooding).
    private static string? Sanitize(string? value)
    {
        if (string.IsNullOrEmpty(value)) return value;

        var trimmed = value.Length > MaxLoggedLength ? value[..MaxLoggedLength] : value;
        return new string(trimmed.Where(c => !char.IsControl(c)).ToArray());
    }
}
