using System.Collections.Concurrent;
using System.IdentityModel.Tokens.Jwt;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text.Json;
using HQ.MCPGateway.Constants;
using HQ.MCPGateway.Extensions;
using HQ.MCPGateway.Models;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Identity.Web;

namespace HQ.MCPGateway.Services;

/// <summary>
/// Resolves named secrets (API keys, client secrets) used when authenticating to downstream MCP servers.
/// </summary>
/// <seealso cref="EnvironmentSecretResolver"/>
public interface ISecretResolver
{
    /// <summary>
    /// Gets the secret value for a logical name.
    /// </summary>
    /// <param name="name">The secret reference name.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The secret value.</returns>
    Task<string> GetAsync(string name, CancellationToken ct);
}

/// <summary>
/// Development-only <see cref="ISecretResolver"/> that reads secrets from environment variables.
/// </summary>
/// <remarks>Replace with Azure Key Vault or an equivalent store for production use.</remarks>
/// <seealso cref="SecretNames"/>
public sealed class EnvironmentSecretResolver : ISecretResolver
{
    /// <summary>
    /// Reads an environment variable after validating its name against <see cref="SecretNames.IsAllowedEnvironmentVariableName"/>.
    /// </summary>
    /// <param name="name">The environment variable name.</param>
    /// <param name="ct">Cancellation token (not used; the read is synchronous).</param>
    /// <returns>The secret value.</returns>
    /// <exception cref="InvalidOperationException">Thrown when the name is not allowed or the variable is missing.</exception>
    public Task<string> GetAsync(string name, CancellationToken ct)
    {
        if (!SecretNames.IsAllowedEnvironmentVariableName(name))
            throw new InvalidOperationException(
                $"Invalid secret name '{name}'. Use names that match " +
                $"{SecretNames.EnvironmentVariablePrefix}...");

        return Task.FromResult(
            Environment.GetEnvironmentVariable(name)
            ?? throw new InvalidOperationException("Missing secret"));
    }
}

/// <summary>
/// Applies the authentication header required by an <see cref="McpServer"/> to an outbound request.
/// </summary>
/// <seealso cref="OutboundAuth"/>
public interface IOutboundAuth
{
    /// <summary>
    /// Adds credentials to <paramref name="request"/> according to <see cref="McpServer.Authentication"/>.
    /// </summary>
    /// <param name="request">The outbound request to modify.</param>
    /// <param name="server">The downstream server configuration.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <param name="user">The gateway caller, used for delegated (OBO) flows.</param>
    /// <returns>A task that completes when the header has been applied.</returns>
    Task ApplyAsync(
        HttpRequestMessage request,
        McpServer server,
        CancellationToken ct,
        ClaimsPrincipal? user = null);
}

/// <summary>
/// Default <see cref="IOutboundAuth"/> implementation. Supports API key, bearer token, OAuth client credentials,
/// and Entra on-behalf-of (OBO) authentication.
/// </summary>
/// <remarks>
/// Client-credentials tokens are cached in <see cref="IMemoryCache"/>. Entra tokens are obtained through
/// <see cref="IEntraDelegatedTokenService"/> or <see cref="ITokenAcquisition"/>.
/// </remarks>
/// <param name="secrets">Resolves secret references to values.</param>
/// <param name="factory">Creates the HTTP client used for token requests.</param>
/// <param name="entraTokens">Gateway-issued Entra token service.</param>
/// <param name="tokenAcquisition">Microsoft Identity Web token acquisition for cookie-based users.</param>
/// <param name="environment">Hosting environment; enables token diagnostics in development.</param>
/// <param name="tokenCache">Cache for client-credentials tokens.</param>
/// <param name="logger">Logger for diagnostics.</param>
public sealed class OutboundAuth(
    ISecretResolver secrets,
    IHttpClientFactory factory,
    IEntraDelegatedTokenService entraTokens,
    ITokenAcquisition tokenAcquisition,
    IWebHostEnvironment environment,
    IMemoryCache tokenCache,
    ILogger<OutboundAuth> logger) : IOutboundAuth
{
    /// <summary>
    /// Refresh client-credentials tokens this long before they expire.
    /// </summary>
    private static readonly TimeSpan TokenExpiryMargin = TimeSpan.FromSeconds(60);

    /// <summary>
    /// Lower bound on how long a client-credentials token is cached.
    /// </summary>
    private static readonly TimeSpan MinimumTokenCacheLifetime = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Per-key semaphores that prevent a token-endpoint stampede for the same client-credentials key.
    /// </summary>
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> ClientCredentialsLocks = new(StringComparer.Ordinal);

    /// <inheritdoc />
    /// <exception cref="InvalidOperationException">Thrown for incomplete or insecure configuration.</exception>
    /// <exception cref="NotSupportedException">Thrown for unsupported authentication kinds.</exception>
    public async Task ApplyAsync(
        HttpRequestMessage request,
        McpServer server,
        CancellationToken ct,
        ClaimsPrincipal? user = null)
    {
        switch (server.Authentication)
        {
            case AuthenticationKind.None:
                return;

            case AuthenticationKind.ApiKey:
                if (string.IsNullOrWhiteSpace(server.HeaderName) ||
                    !server.HeaderName.StartsWith("X-", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("API key header must be X-prefixed");

                request.Headers.TryAddWithoutValidation(server.HeaderName, await Secret(server, ct));
                return;

            case AuthenticationKind.BearerToken:
                request.Headers.Authorization =
                    new AuthenticationHeaderValue("Bearer", await Secret(server, ct));
                return;

            case AuthenticationKind.OAuthClientCredentials:
                if (string.IsNullOrWhiteSpace(server.TokenEndpoint) ||
                    string.IsNullOrWhiteSpace(server.ClientId))
                    throw new InvalidOperationException("OAuth configuration incomplete");

                if (!HttpsUrlAttribute.IsHttps(server.TokenEndpoint))
                    throw new InvalidOperationException("OAuth token endpoint must use https://");

                {
                    var cacheKey = $"oauth-cc:{server.Id}|{server.TokenEndpoint}|{server.ClientId}|{server.Scope}";

                    if (!tokenCache.TryGetValue<string>(cacheKey, out var token))
                    {
                        var gate = ClientCredentialsLocks.GetOrAdd(cacheKey, _ => new SemaphoreSlim(1, 1));
                        await gate.WaitAsync(ct);

                        try
                        {
                            if (!tokenCache.TryGetValue<string>(cacheKey, out token))
                            {
                                using var client = factory.CreateClient("oauth");
                                var credential = await Secret(server, ct);
                                using var body = new FormUrlEncodedContent(
                                    new Dictionary<string, string>
                                    {
                                        { "grant_type", "client_credentials" },
                                        { "client_id", server.ClientId },
                                        { "client_secret", credential },
                                        { "scope", server.Scope ?? "" }
                                    });

                                using var response = await client.PostAsync(server.TokenEndpoint, body, ct);
                                response.EnsureSuccessStatusCode();
                                using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));

                                token = json.RootElement.GetProperty("access_token").GetString()
                                    ?? throw new InvalidOperationException("Token response missing access_token.");
                                var expiresIn = json.RootElement.TryGetProperty("expires_in", out var exp)
                                    && exp.TryGetInt32(out var seconds)
                                    ? seconds
                                    : 300;

                                var lifetime = TimeSpan.FromSeconds(expiresIn) - TokenExpiryMargin;
                                if (lifetime <= TimeSpan.Zero)
                                {
                                    var halfLifeSeconds = Math.Max(1, expiresIn / 2);
                                    lifetime = TimeSpan.FromSeconds(halfLifeSeconds);
                                }

                                if (lifetime < MinimumTokenCacheLifetime)
                                    lifetime = MinimumTokenCacheLifetime;

                                tokenCache.Set(cacheKey, token, lifetime);
                            }
                        }
                        finally
                        {
                            gate.Release();
                        }
                    }

                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                    return;
                }

            case AuthenticationKind.EntraObo:
            {
                if (user?.Identity?.IsAuthenticated != true)
                    throw new UnauthorizedAccessException(
                        "Authenticated user required.");

                string token;

                // Gateway-issued MCP tokens carry entra_* claims. These claims also
                // resolve to an object/tenant ID, but the principal is not an Entra cookie.
                if (user.HasClaim(claim => claim.Type == IdentityClaimTypes.EntraObjectId) &&
                    user.HasClaim(claim => claim.Type == IdentityClaimTypes.EntraTenantId))
                    token = await entraTokens.GetTokenAsync(user, server.Scope!);
                else
                {
                    // Administrative discovery uses the original Entra cookie.
                    var cookieObjectId = user.ResolveObjectIdOrNull();
                    var cookieTenantId = user.ResolveTenantIdOrNull();
                    if (string.IsNullOrWhiteSpace(cookieObjectId) ||
                        string.IsNullOrWhiteSpace(cookieTenantId))
                        throw new UnauthorizedAccessException("Entra identity is missing.");

                    token = await tokenAcquisition.GetAccessTokenForUserAsync(
                        new[] { server.Scope! },
                        tenantId: cookieTenantId,
                        authenticationScheme: AuthSchemes.OpenIdConnect,
                        user: user);
                }

                if (environment.IsDevelopment())
                {
                    var jwt = new JwtSecurityTokenHandler()
                        .ReadJwtToken(token);

                    logger.LogDebug(
                        "MCP TOKEN DIAGNOSTIC: AUD={Audience}; SCP={Scope}; VER={Version}",
                        string.Join(",", jwt.Audiences),
                        jwt.Claims.FirstOrDefault(c => c.Type == IdentityClaimTypes.ScopeShort)?.Value ?? "(missing)",
                        jwt.Claims.FirstOrDefault(c => c.Type == "ver")?.Value ?? "(missing)");
                }

                request.Headers.Authorization =
                    new AuthenticationHeaderValue("Bearer", token);

                return;
            }

            default:
                throw new NotSupportedException(
                    $"Authentication mode {server.Authentication} requires an interactive delegated OAuth implementation");
        }
    }

    /// <summary>
    /// Resolves the credential referenced by <see cref="McpServer.CredentialSecretName"/>.
    /// </summary>
    /// <param name="s">The downstream server configuration.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The secret value.</returns>
    /// <exception cref="InvalidOperationException">Thrown when no credential reference is configured.</exception>
    private Task<string> Secret(McpServer s, CancellationToken ct)
    {
        return secrets.GetAsync(
            s.CredentialSecretName
            ?? throw new InvalidOperationException("Missing credential reference"),
            ct);
    }
}