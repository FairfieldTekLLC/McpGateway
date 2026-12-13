using System.Security.Cryptography;
using System.Text.Json;
using HQ.MCPGateway.Configuration;
using HQ.MCPGateway.Constants;
using HQ.MCPGateway.Data;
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
    IOptions<GatewayOptions> gatewayOptions) : ControllerBase
{
    // Dynamic client registration should only accept small JSON payloads.
    private const long RegisterRequestLimitBytes = 16 * 1024; // 16 KB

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
            return StatusCode(403, new
            {
                error = "access_denied"
            });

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
                return StatusCode(403, new
                {
                    error = "access_denied"
                });
            }
        }

        // When publicly reachable, registration is anonymous; use external
        // enrollment controls if access to registration must be restricted.

        if (request.ValueKind != JsonValueKind.Object ||
            !request.TryGetProperty(
                "redirect_uris", out var redirects) ||
            redirects.ValueKind != JsonValueKind.Array)
            return BadRequest(new
            {
                error = "invalid_redirect_uri"
            });

        var redirectUris = new List<Uri>();

        foreach (var element in redirects.EnumerateArray())
        {
            if (element.ValueKind != JsonValueKind.String)
                return BadRequest(new
                {
                    error = "invalid_redirect_uri"
                });

            var value = element.GetString();

            if (!Uri.TryCreate(
                    value,
                    UriKind.Absolute,
                    out var uri) ||
                uri.Scheme != Uri.UriSchemeHttps ||
                !string.IsNullOrEmpty(uri.Fragment) ||
                !string.IsNullOrEmpty(uri.UserInfo))
                return BadRequest(new
                {
                    error = "invalid_redirect_uri"
                });

            // Require an administrator-approved callback origin.
            var allowedOrigins = oauthOptions.Value.AllowedRedirectOrigins;

            var origin = uri.GetLeftPart(
                UriPartial.Authority);

            if (!allowedOrigins.Contains(
                    origin,
                    StringComparer.OrdinalIgnoreCase))
                return BadRequest(new
                {
                    error = "invalid_redirect_uri"
                });

            redirectUris.Add(uri);
        }

        if (redirectUris.Count == 0 ||
            redirectUris.Count > 5 ||
            redirectUris.Distinct().Count() != redirectUris.Count)
            return BadRequest(new
            {
                error = "invalid_redirect_uri"
            });

        // Bound the number of stored dynamic registrations. The per-address rate limit alone does not
        // cap total growth. Concurrent requests can overshoot slightly; this is a soft limit.
        var maxRegistrations = Math.Max(1, oauthOptions.Value.MaxDynamicRegistrations);
        var existingRegistrations = await db.Set<OpenIddictEntityFrameworkCoreApplication>()
            .CountAsync(a => a.Properties != null &&
                             a.Properties.Contains(DynamicOAuthRegistrationCleanupService.DynamicRegistrationMarker), ct);

        if (existingRegistrations >= maxRegistrations)
            return StatusCode(503, new
            {
                error = "temporarily_unavailable",
                error_description = "The dynamic client registration limit has been reached."
            });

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

        descriptor.Permissions.Add(
            Permissions.ResponseTypes.Code);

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
                "authorization_code"
            },
            response_types = new[]
            {
                "code"
            },
            token_endpoint_auth_method = "none"
        });
    }
}