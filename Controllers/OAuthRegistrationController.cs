using System.Security.Cryptography;
using System.Text.Json;
using HQ.MCPGateway.Configuration;
using HQ.MCPGateway.Constants;
using HQ.MCPGateway.Data;
using HQ.MCPGateway.Middleware;
using HQ.MCPGateway.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using OpenIddict.Abstractions;
using OpenIddict.EntityFrameworkCore.Models;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace HQ.MCPGateway.Controllers;

[ApiController]
[Route(EndpointPaths.OAuthRegister)]
public sealed class OAuthRegistrationController(
    IOpenIddictApplicationManager applications,
    GatewayDb db,
    IOptions<OAuthOptions> oauthOptions,
    IOptions<GatewayOptions> gatewayOptions,
    ILogger<OAuthRegistrationController> logger) : ControllerBase
{
    // Dynamic client registration should only accept small JSON payloads.
    private const long RegisterRequestLimitBytes = 16 * 1024; // 16 KB

    private IActionResult RegistrationError(int status, string error, string? description = null)
    {
        // RFC 7591 requires "error"; errorCode/correlationId are additive.
        var extra = new Dictionary<string, object?> { ["error"] = error };
        if (description is not null) extra["error_description"] = description;
        return this.ProblemResult(status, error.ToUpperInvariant().Insert(0, "OAUTH_"), description, extra);
    }

    private const int MaxLoggedRedirectUriLength = 512;

    /// <summary>
    /// Logs a rejected redirect URI (and only the URI and reason), then returns the invalid_redirect_uri error.
    /// </summary>
    private IActionResult RejectRedirectUri(string? redirectUri, string reason)
    {
        var logged = redirectUri is null
            ? null
            : redirectUri.Length > MaxLoggedRedirectUriLength
                ? redirectUri[..MaxLoggedRedirectUriLength]
                : redirectUri;

        // Strip control characters to prevent log forging.
        if (logged is not null)
            logged = new string(logged.Where(c => !char.IsControl(c)).ToArray());

        logger.LogWarning(
            "OAuth dynamic registration rejected. RedirectUri={RedirectUri} Reason={Reason}",
            logged,
            reason);

        return RegistrationError(400, "invalid_redirect_uri");
    }

    [HttpPost]
    [AllowAnonymous]
    [EnableRateLimiting("OAuthRegistration")]
    [RequestSizeLimit(RegisterRequestLimitBytes)]
    public async Task<IActionResult> Register(
        [FromBody] JsonElement request,
        CancellationToken ct)
    {
        // Registration must be explicitly enabled.
        if (!oauthOptions.Value.EnableDynamicRegistration)
            return RegistrationError(403, "access_denied");

        var approvedClientIds = oauthOptions.Value.ApprovedClientIds;
        if (approvedClientIds is { Length: > 0 })
        {
            if (!request.TryGetProperty("client_id", out var requestedClientId) ||
                requestedClientId.ValueKind != JsonValueKind.String ||
                string.IsNullOrWhiteSpace(requestedClientId.GetString()) ||
                !approvedClientIds.Contains(
                    requestedClientId.GetString()!,
                    StringComparer.OrdinalIgnoreCase))
            {
                return RegistrationError(403, "access_denied");
            }
        }

        // When publicly reachable, registration is anonymous; use external
        // enrollment controls if access to registration must be restricted.

        if (request.ValueKind != JsonValueKind.Object ||
            !request.TryGetProperty(
                "redirect_uris", out var redirects) ||
            redirects.ValueKind != JsonValueKind.Array)
            return RejectRedirectUri(null, "redirect_uris_missing_or_not_array");

        var redirectUris = new List<Uri>();

        foreach (var element in redirects.EnumerateArray())
        {
            if (element.ValueKind != JsonValueKind.String)
                return RejectRedirectUri(null, "redirect_uri_not_string");

            var value = element.GetString();

            if (!Uri.TryCreate(
                    value,
                    UriKind.Absolute,
                    out var uri))
                return RejectRedirectUri(value, "not_absolute_uri");

            if (uri.Scheme != Uri.UriSchemeHttps)
                return RejectRedirectUri(value, "scheme_not_https");

            if (!string.IsNullOrEmpty(uri.Fragment))
                return RejectRedirectUri(value, "contains_fragment");

            if (!string.IsNullOrEmpty(uri.UserInfo))
                return RejectRedirectUri(value, "contains_user_info");

            // Require an administrator-approved
            var allowedOrigins = oauthOptions.Value.AllowedRedirectOrigins;

            var origin = uri.GetLeftPart(
                UriPartial.Authority);

            if (!allowedOrigins.Contains(
                    origin,
                    StringComparer.OrdinalIgnoreCase))
                return RejectRedirectUri(value, "origin_not_allowed");

            redirectUris.Add(uri);
        }

        if (redirectUris.Count == 0)
            return RejectRedirectUri(null, "no_redirect_uris");

        if (redirectUris.Count > 5)
            return RejectRedirectUri(null, "too_many_redirect_uris");

        if (redirectUris.Distinct().Count() != redirectUris.Count)
            return RejectRedirectUri(null, "duplicate_redirect_uris");

        // Bound the number
        // cap total growth. Concurrent requests can overshoot slightly; this is a soft limit.
        var maxRegistrations = Math.Max(1, oauthOptions.Value.MaxDynamicRegistrations);
        var existingRegistrations = await db.Set<OpenIddictEntityFrameworkCoreApplication>()
            .CountAsync(a => a.Properties != null &&
                             a.Properties.Contains(DynamicOAuthRegistrationCleanupService.DynamicRegistrationMarker), ct);

        if (existingRegistrations >= maxRegistrations)
            return RegistrationError(503, "temporarily_unavailable", "The dynamic client registration limit has been reached.");

        var clientId = Convert.ToHexString(
                RandomNumberGenerator.GetBytes(32))
            .ToLowerInvariant();

        var descriptor = new OpenIddictApplicationDescriptor
        {
            ClientId = clientId,
            DisplayName = "Open WebUI MCP Client",
            ClientType = ClientTypes.Public,
            // Dynamic registrations must require explicit user consent.
            ConsentType = ConsentTypes.Explicit
        };

        descriptor.Properties["hq_dynamic_registration"] = JsonSerializer.SerializeToElement(true);
        descriptor.Properties["hq_dynamic_registered_utc"] = JsonSerializer.SerializeToElement(DateTimeOffset.UtcNow.ToString("O"));

        foreach (var uri in redirectUris)
            descriptor.RedirectUris.Add(uri);

        descriptor.Permissions.Add(
            Permissions.Endpoints.Authorization);

        descriptor.Permissions.Add(
            Permissions.Endpoints.Token);

        descriptor.Permissions.Add(
            Permissions.GrantTypes.AuthorizationCode);

        // Allow refresh tokens so clients can keep their MCP connection alive.
        descriptor.Permissions.Add(
            Permissions.GrantTypes.RefreshToken);

        descriptor.Permissions.Add(
            Permissions.ResponseTypes.Code);

        descriptor.Permissions.Add(
            Scopes.OfflineAccess);

        descriptor.Permissions.Add(
            Permissions.Prefixes.Scope + McpConstants.Scope);

        descriptor.Permissions.Add(
            Permissions.Prefixes.Resource +
            gatewayOptions.Value.McpResource);

        descriptor.Requirements.Add(
            Requirements.Features.ProofKeyForCodeExchange);

        await applications.CreateAsync(descriptor, ct);

        return StatusCode(201, new
        {
            client_id = clientId,
            client_id_issued_at =
                DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            redirect_uris = redirectUris.Select(x => x.AbsoluteUri).ToArray(),
            grant_types = new[]
            {
                "authorization_code",
                "refresh_token"
            },
            response_types = new[]
            {
                "code"
            },
            token_endpoint_auth_method = "none"
        });
    }
}