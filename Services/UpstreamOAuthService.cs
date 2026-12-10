using System.Data;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using HQ.MCPGateway.Configuration;
using HQ.MCPGateway.Data;
using HQ.MCPGateway.Extensions;
using HQ.MCPGateway.Models;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Options;

namespace HQ.MCPGateway.Services;

public sealed class UpstreamOAuthService(
    GatewayDb db,
    IHttpClientFactory factory,
    IOptions<GatewayOptions> gatewayOptions,
    IDataProtectionProvider dataProtection)
{
    private readonly IDataProtector _stateProtector =
        dataProtection.CreateProtector("HQ.MCPGateway.UpstreamOAuth.State.v1");

    private readonly IDataProtector _tokenProtector =
        dataProtection.CreateProtector("HQ.MCPGateway.UpstreamOAuth.Token.v1");

    // A fixed set of locks, selected by server and user, so the set cannot grow over time.
    private static readonly SemaphoreSlim[] RefreshLocks =
        Enumerable.Range(0, 64).Select(_ => new SemaphoreSlim(1, 1)).ToArray();

    public async Task<UpstreamOAuthClient> RegisterAsync(
        int serverId,
        CancellationToken ct)
    {
        var server = await db.Servers
            .SingleAsync(x => x.Id == serverId && x.Enabled, ct);

        if (server.Authentication !=
            AuthenticationKind.OAuthAuthorizationCode)
            throw new InvalidOperationException(
                "Server must use OAuthAuthorizationCode.");

        var existing = await db.UpstreamOAuthClients
            .SingleOrDefaultAsync(
                x => x.McpServerId == serverId, ct);

        if (existing != null)
            return existing;

        // This registration endpoint is deliberately restricted
        // to the configured upstream authorization server.
        var issuer = gatewayOptions.Value.UpstreamOAuthIssuer;
        var registrationEndpoint = issuer + "register";

        var redirectUri = gatewayOptions.Value.UpstreamOAuthCallbackUrl;

        using var client = factory.CreateClient("oauth");

        using var response = await client.PostAsJsonAsync(
            registrationEndpoint,
            new
            {
                client_name = "HQ.MCPGateway",
                redirect_uris = new[] { redirectUri },
                grant_types = new[]
                {
                    "authorization_code",
                    "refresh_token"
                },
                response_types = new[] { "code" },
                token_endpoint_auth_method = "none"
            },
            ct);

        var responseBody =
            await response.Content.ReadAsStringAsync(ct);

        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException(
                $"OAuth registration failed: HTTP {(int)response.StatusCode}. " +
                responseBody);

        using var document = JsonDocument.Parse(responseBody);

        var clientId = document.RootElement
            .GetProperty("client_id")
            .GetString();

        if (string.IsNullOrWhiteSpace(clientId))
            throw new InvalidOperationException(
                "OAuth registration returned no client_id.");

        var registration = new UpstreamOAuthClient
        {
            McpServerId = serverId,
            Issuer = issuer,
            ClientId = clientId,
            AuthorizationEndpoint = issuer + "authorize",
            TokenEndpoint = issuer + "token",
            RedirectUri = redirectUri,
            RegisteredAt = DateTimeOffset.UtcNow
        };

        db.UpstreamOAuthClients.Add(registration);

        await db.SaveChangesAsync(ct);

        return registration;
    }

    public async Task<Uri> GetAuthorizationUrlAsync(
        int serverId,
        ClaimsPrincipal user,
        string? returnUrl,
        CancellationToken ct)
    {
        var subject = ResolveSubject(user);
        var tenantId = ResolveTenantId(user);

        var server = await db.Servers
            .SingleAsync(x =>
                x.Id == serverId &&
                x.Enabled &&
                x.Authentication == AuthenticationKind.OAuthAuthorizationCode,
                ct);

        var registration = await RegisterAsync(serverId, ct);

        await WriteAuditAsync(
            subject,
            serverId,
            "UPSTREAM_OAUTH_START",
            true,
            null,
            new { serverId },
            ct);

        var codeVerifier = CreateCodeVerifier();
        var codeChallenge = CreateCodeChallenge(codeVerifier);

        var stateNonce = CreateStateNonce();
        var statePayload = new UpstreamOAuthState(
            serverId,
            subject,
            tenantId,
            DateTimeOffset.UtcNow.AddMinutes(10),
            codeVerifier,
            stateNonce,
            NormalizeReturnUrl(returnUrl));

        var state = ProtectState(statePayload);
        await SaveStateNonceAsync(
            stateNonce,
            subject,
            serverId,
            statePayload.ExpiresUtc,
            ct);

        var scope = string.IsNullOrWhiteSpace(server.Scope)
            ? "openid offline_access"
            : server.Scope;

        var query = new Dictionary<string, string?>
        {
            ["response_type"] = "code",
            ["client_id"] = registration.ClientId,
            ["redirect_uri"] = registration.RedirectUri,
            ["scope"] = scope,
            ["state"] = state,
            ["code_challenge"] = codeChallenge,
            ["code_challenge_method"] = "S256"
        };

        var uriBuilder = new UriBuilder(registration.AuthorizationEndpoint);
        uriBuilder.Query = string.Join("&", query
            .Where(x => !string.IsNullOrWhiteSpace(x.Value))
            .Select(x => $"{Uri.EscapeDataString(x.Key)}={Uri.EscapeDataString(x.Value!)}"));

        return uriBuilder.Uri;
    }

    public async Task<string?> CompleteAuthorizationAsync(
        string code,
        string state,
        ClaimsPrincipal user,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(code))
            throw new InvalidOperationException("Authorization code is missing.");

        if (string.IsNullOrWhiteSpace(state))
            throw new InvalidOperationException("Authorization state is missing.");

        UpstreamOAuthState payload;

        try
        {
            payload = UnprotectState(state);
        }
        catch (Exception ex)
        {
            throw new UnauthorizedAccessException("Authorization state is invalid.", ex);
        }

        if (payload.ExpiresUtc < DateTimeOffset.UtcNow)
            throw new InvalidOperationException("Authorization state expired.");

        await ConsumeStateNonceAsync(
            payload.StateNonce,
            payload.Subject,
            payload.ServerId,
            payload.ExpiresUtc,
            ct);

        var currentSubject = ResolveSubject(user);
        if (!string.Equals(payload.Subject, currentSubject, StringComparison.Ordinal))
            throw new UnauthorizedAccessException("Authorization state subject mismatch.");

        var currentTenantId = ResolveTenantId(user);
        if (!string.Equals(payload.TenantId, currentTenantId, StringComparison.OrdinalIgnoreCase))
            throw new UnauthorizedAccessException("Authorization state tenant mismatch.");

        var registration = await db.UpstreamOAuthClients
            .SingleAsync(x =>
                x.McpServerId == payload.ServerId &&
                x.RedirectUri == gatewayOptions.Value.UpstreamOAuthCallbackUrl,
                ct);

        UpstreamTokenResponse token;

        try
        {
            token = await ExchangeAuthorizationCodeAsync(
                registration,
                code,
                payload.CodeVerifier,
                ct);
        }
        catch (Exception ex)
        {
            await WriteAuditAsync(
                payload.Subject,
                payload.ServerId,
                "UPSTREAM_OAUTH_AUTHORIZE",
                false,
                ex.GetType().Name,
                new { stage = "code_exchange" },
                ct);
            throw;
        }

        await UpsertTokenAsync(
            payload.ServerId,
            payload.Subject,
            payload.TenantId,
            token,
            ct);

        await WriteAuditAsync(
            payload.Subject,
            payload.ServerId,
            "UPSTREAM_OAUTH_AUTHORIZE",
            true,
            null,
            new { stage = "callback_complete" },
            ct);

        return payload.ReturnUrl;
    }

    public async Task<string> GetAccessTokenAsync(
        McpServer server,
        ClaimsPrincipal user,
        CancellationToken ct)
    {
        var subject = ResolveSubject(user);
        var tenantId = ResolveTenantId(user);

        var token = await db.UpstreamOAuthTokens
            .SingleOrDefaultAsync(
                x => x.McpServerId == server.Id &&
                     x.PrincipalObjectId == subject &&
                     x.TenantId == tenantId,
                ct);

        if (token is null)
        {
            await WriteAuditAsync(
                subject,
                server.Id,
                "UPSTREAM_OAUTH_MISSING_TOKEN",
                false,
                "MissingToken",
                new { serverId = server.Id },
                ct);
            throw new InvalidOperationException(
                $"No upstream OAuth authorization exists for server '{server.Name}'. " +
                $"Open /upstream-oauth/start/{server.Id} to connect this account.");
        }

        if (token.ExpiresAt > DateTimeOffset.UtcNow.AddMinutes(1))
            return _tokenProtector.Unprotect(token.EncryptedAccessToken);

        // First serialize refresh attempts inside this process.
        var lockIndex = (int)((uint)HashCode.Combine(server.Id, subject, tenantId) % (uint)RefreshLocks.Length);
        var refreshLock = RefreshLocks[lockIndex];

        await refreshLock.WaitAsync(ct);
        try
        {
            UpstreamOAuthClient registration;
            string refreshToken;

            // Short transaction scope: lock, check freshness, collect refresh inputs, then release.
            await using (var tx = await db.Database.BeginTransactionAsync(ct))
            {
                // Then serialize refresh attempts across gateway instances.
                await AcquireDistributedRefreshLockAsync(server.Id, subject, tenantId, ct);

                // Another request may have refreshed the token while this one waited.
                await db.Entry(token).ReloadAsync(ct);

                if (token.ExpiresAt > DateTimeOffset.UtcNow.AddMinutes(1))
                {
                    await tx.CommitAsync(ct);
                    return _tokenProtector.Unprotect(token.EncryptedAccessToken);
                }

                if (string.IsNullOrWhiteSpace(token.EncryptedRefreshToken))
                {
                    await WriteAuditAsync(
                        subject,
                        server.Id,
                        "UPSTREAM_OAUTH_REFRESH_MISSING",
                        false,
                        "MissingRefreshToken",
                        new { serverId = server.Id },
                        ct);

                    throw new InvalidOperationException(
                        "Upstream OAuth refresh token is unavailable. Re-authorize this connection.");
                }

                registration = await db.UpstreamOAuthClients
                    .SingleAsync(x => x.McpServerId == server.Id, ct);

                refreshToken = _tokenProtector.Unprotect(token.EncryptedRefreshToken);

                await tx.CommitAsync(ct);
            }

            // External HTTP call is intentionally outside SQL transaction/applock scope.
            var refreshed = await RefreshTokenExchangeAsync(
                server,
                registration,
                refreshToken,
                subject,
                ct);

            // Re-acquire distributed lock briefly to apply the refreshed token atomically.
            await using var persistTx = await db.Database.BeginTransactionAsync(ct);
            await AcquireDistributedRefreshLockAsync(server.Id, subject, tenantId, ct);

            await db.Entry(token).ReloadAsync(ct);

            if (token.ExpiresAt > DateTimeOffset.UtcNow.AddMinutes(1))
            {
                await persistTx.CommitAsync(ct);
                return _tokenProtector.Unprotect(token.EncryptedAccessToken);
            }

            token.EncryptedAccessToken = _tokenProtector.Protect(refreshed.AccessToken);
            token.ExpiresAt = DateTimeOffset.UtcNow.AddSeconds(refreshed.ExpiresInSeconds);
            token.Scope = refreshed.Scope ?? token.Scope;

            if (!string.IsNullOrWhiteSpace(refreshed.RefreshToken))
                token.EncryptedRefreshToken = _tokenProtector.Protect(refreshed.RefreshToken);

            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateConcurrencyException)
            {
                // Another gateway instance stored a newer token first. Keep its values.
                await db.Entry(token).ReloadAsync(ct);

                if (token.ExpiresAt > DateTimeOffset.UtcNow.AddMinutes(1))
                {
                    await persistTx.CommitAsync(ct);
                    return _tokenProtector.Unprotect(token.EncryptedAccessToken);
                }

                throw;
            }

            await persistTx.CommitAsync(ct);

            await WriteAuditAsync(
                subject,
                server.Id,
                "UPSTREAM_OAUTH_REFRESH",
                true,
                null,
                new { stage = "refresh_complete" },
                ct);

            return _tokenProtector.Unprotect(token.EncryptedAccessToken);
        }
        finally
        {
            refreshLock.Release();
        }
    }

    private async Task AcquireDistributedRefreshLockAsync(
        int serverId,
        string subject,
        string tenantId,
        CancellationToken ct)
    {
        var transaction = db.Database.CurrentTransaction
            ?? throw new InvalidOperationException("Distributed lock requires an active transaction.");

        // sp_getapplock is SQL Server-specific.
        if (!db.Database.IsSqlServer())
            return;

        var resource = $"HQ.MCPGateway.UpstreamOAuth.Refresh:{serverId}:{tenantId}:{subject}";

        var connection = db.Database.GetDbConnection();
        if (connection.State != ConnectionState.Open)
            await connection.OpenAsync(ct);

        await using var command = connection.CreateCommand();
        command.Transaction = transaction.GetDbTransaction();
        command.CommandText = """
            DECLARE @result int;
            EXEC @result = sp_getapplock
                @Resource = @resource,
                @LockMode = 'Exclusive',
                @LockOwner = 'Transaction',
                @LockTimeout = @timeoutMs;
            SELECT @result;
            """;

        var resourceParameter = command.CreateParameter();
        resourceParameter.ParameterName = "@resource";
        resourceParameter.Value = resource;
        command.Parameters.Add(resourceParameter);

        var timeoutParameter = command.CreateParameter();
        timeoutParameter.ParameterName = "@timeoutMs";
        timeoutParameter.Value = 15000;
        command.Parameters.Add(timeoutParameter);

        var lockResult = Convert.ToInt32(await command.ExecuteScalarAsync(ct));

        if (lockResult < 0)
            throw new InvalidOperationException(
                $"Unable to acquire upstream OAuth refresh lock (sp_getapplock result {lockResult}).");
    }

    private async Task<UpstreamTokenResponse> RefreshTokenExchangeAsync(
        McpServer server,
        UpstreamOAuthClient registration,
        string refreshToken,
        string subject,
        CancellationToken ct)
    {
        try
        {
            return await RefreshAccessTokenAsync(
                registration,
                refreshToken,
                server.Scope,
                ct);
        }
        catch (Exception ex)
        {
            await WriteAuditAsync(
                subject,
                server.Id,
                "UPSTREAM_OAUTH_REFRESH",
                false,
                ex.GetType().Name,
                new { stage = "refresh_exchange" },
                ct);
            throw;
        }
    }

    private async Task UpsertTokenAsync(
        int serverId,
        string subject,
        string tenantId,
        UpstreamTokenResponse token,
        CancellationToken ct)
    {
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var existing = await db.UpstreamOAuthTokens
                .SingleOrDefaultAsync(x =>
                    x.McpServerId == serverId &&
                    x.PrincipalObjectId == subject &&
                    x.TenantId == tenantId,
                    ct);

            var isNew = existing is null;

            if (existing is null)
            {
                existing = new UpstreamOAuthToken
                {
                    McpServerId = serverId,
                    PrincipalObjectId = subject,
                    TenantId = tenantId
                };
                db.UpstreamOAuthTokens.Add(existing);
            }

            existing.EncryptedAccessToken = _tokenProtector.Protect(token.AccessToken);
            existing.EncryptedRefreshToken = string.IsNullOrWhiteSpace(token.RefreshToken)
                ? null
                : _tokenProtector.Protect(token.RefreshToken);
            existing.ExpiresAt = DateTimeOffset.UtcNow.AddSeconds(token.ExpiresInSeconds);
            existing.Scope = token.Scope ?? "";

            try
            {
                await db.SaveChangesAsync(ct);
                return;
            }
            catch (DbUpdateConcurrencyException) when (attempt == 0)
            {
                if (!isNew)
                    await db.Entry(existing).ReloadAsync(ct);
                else
                    db.Entry(existing).State = EntityState.Detached;
            }
            catch (DbUpdateException) when (attempt == 0)
            {
                // A concurrent callback/refresh may have inserted this row first.
                if (isNew)
                    db.Entry(existing).State = EntityState.Detached;
            }
        }

        throw new InvalidOperationException("Unable to persist upstream OAuth token due to concurrent updates.");
    }

    private async Task<UpstreamTokenResponse> ExchangeAuthorizationCodeAsync(
        UpstreamOAuthClient registration,
        string code,
        string codeVerifier,
        CancellationToken ct)
    {
        using var client = factory.CreateClient("oauth");
        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["client_id"] = registration.ClientId,
            ["code"] = code,
            ["redirect_uri"] = registration.RedirectUri,
            ["code_verifier"] = codeVerifier
        });

        using var response = await client.PostAsync(registration.TokenEndpoint, form, ct);
        var body = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException(
                $"Upstream token exchange failed: HTTP {(int)response.StatusCode}. {body}");

        return ParseTokenResponse(body);
    }

    private async Task<UpstreamTokenResponse> RefreshAccessTokenAsync(
        UpstreamOAuthClient registration,
        string refreshToken,
        string? scope,
        CancellationToken ct)
    {
        using var client = factory.CreateClient("oauth");

        var values = new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token",
            ["client_id"] = registration.ClientId,
            ["refresh_token"] = refreshToken
        };

        if (!string.IsNullOrWhiteSpace(scope))
            values["scope"] = scope;

        using var form = new FormUrlEncodedContent(values);
        using var response = await client.PostAsync(registration.TokenEndpoint, form, ct);
        var body = await response.Content.ReadAsStringAsync(ct);

        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException(
                $"Upstream token refresh failed: HTTP {(int)response.StatusCode}. {body}");

        return ParseTokenResponse(body);
    }

    private static UpstreamTokenResponse ParseTokenResponse(string responseBody)
    {
        using var document = JsonDocument.Parse(responseBody);
        var root = document.RootElement;

        var accessToken = root.TryGetProperty("access_token", out var at)
            ? at.GetString()
            : null;

        if (string.IsNullOrWhiteSpace(accessToken))
            throw new InvalidOperationException("Upstream token response has no access_token.");

        var expiresIn = root.TryGetProperty("expires_in", out var ei) && ei.TryGetInt32(out var parsedExpires)
            ? parsedExpires
            : 3600;

        var refreshToken = root.TryGetProperty("refresh_token", out var rt)
            ? rt.GetString()
            : null;

        var scope = root.TryGetProperty("scope", out var sc)
            ? sc.GetString()
            : null;

        return new UpstreamTokenResponse(accessToken, refreshToken, expiresIn, scope);
    }

    private string ProtectState(UpstreamOAuthState state)
    {
        var json = JsonSerializer.Serialize(state);
        return _stateProtector.Protect(json);
    }

    private UpstreamOAuthState UnprotectState(string state)
    {
        var json = _stateProtector.Unprotect(state);
        var payload = JsonSerializer.Deserialize<UpstreamOAuthState>(json);
        return payload ?? throw new InvalidOperationException("Invalid OAuth state payload.");
    }

    private static string CreateCodeVerifier()
    {
        return Convert.ToBase64String(RandomNumberGenerator.GetBytes(64))
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
    }

    private static string CreateCodeChallenge(string codeVerifier)
    {
        var hash = SHA256.HashData(Encoding.ASCII.GetBytes(codeVerifier));
        return Convert.ToBase64String(hash)
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
    }

    private static string ResolveSubject(ClaimsPrincipal user)
    {
        var subject = SecurityUserService.ResolveSubject(user);
        if (string.IsNullOrWhiteSpace(subject))
            throw new UnauthorizedAccessException("Authenticated user subject is missing.");

        return subject;
    }

    private static string ResolveTenantId(ClaimsPrincipal user)
    {
        var tenantId = user.ResolveTenantIdOrNull();

        if (string.IsNullOrWhiteSpace(tenantId))
            throw new UnauthorizedAccessException("Authenticated user tenant is missing.");

        return tenantId;
    }

    private async Task SaveStateNonceAsync(
        string nonce,
        string subject,
        int serverId,
        DateTimeOffset expiresUtc,
        CancellationToken ct)
    {
        var existing = await db.UpstreamOAuthStateNonces
            .SingleOrDefaultAsync(x => x.Nonce == nonce, ct);

        if (existing is null)
        {
            db.UpstreamOAuthStateNonces.Add(new UpstreamOAuthStateNonce
            {
                Nonce = nonce,
                Subject = subject,
                McpServerId = serverId,
                ExpiresUtc = expiresUtc
            });
        }
        else
        {
            existing.Subject = subject;
            existing.McpServerId = serverId;
            existing.ExpiresUtc = expiresUtc;
        }

        await db.SaveChangesAsync(ct);
    }

    private async Task ConsumeStateNonceAsync(
        string nonce,
        string subject,
        int serverId,
        DateTimeOffset expiresUtc,
        CancellationToken ct)
    {
        var deleted = await db.UpstreamOAuthStateNonces
            .Where(x =>
                x.Nonce == nonce &&
                x.Subject == subject &&
                x.McpServerId == serverId &&
                x.ExpiresUtc >= DateTimeOffset.UtcNow &&
                x.ExpiresUtc <= expiresUtc.AddMinutes(1))
            .ExecuteDeleteAsync(ct);

        if (deleted != 1)
            throw new UnauthorizedAccessException("Authorization state is invalid or already used.");
    }

    private async Task WriteAuditAsync(
        string principal,
        int serverId,
        string eventCode,
        bool success,
        string? errorType,
        object? context,
        CancellationToken ct)
    {
        db.Audits.Add(new ExecutionAudit
        {
            PrincipalObjectId = principal,
            ToolId = null,
            Success = success,
            EventCode = eventCode,
            ErrorCode = success ? null : eventCode,
            ErrorType = errorType,
            ContextJson = context is null ? null : JsonSerializer.Serialize(context)
        });

        await db.SaveChangesAsync(ct);
    }

    private static string CreateStateNonce()
    {
        return Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
    }

    private static string? NormalizeReturnUrl(string? returnUrl)
    {
        return string.IsNullOrWhiteSpace(returnUrl) || !returnUrl.StartsWith('/')
            ? null
            : returnUrl;
    }

    private sealed record UpstreamOAuthState(
        int ServerId,
        string Subject,
        string TenantId,
        DateTimeOffset ExpiresUtc,
        string CodeVerifier,
        string StateNonce,
        string? ReturnUrl);

    private sealed record UpstreamTokenResponse(
        string AccessToken,
        string? RefreshToken,
        int ExpiresInSeconds,
        string? Scope);
}
