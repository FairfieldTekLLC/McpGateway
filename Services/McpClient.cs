using System.Collections.Concurrent;
using System.Net;
using System.Security.Claims;
using System.Text.Json;
using HQ.MCPGateway.Constants;
using HQ.MCPGateway.Models;

namespace HQ.MCPGateway.Services;

public sealed class McpClient(
    IHttpClientFactory factory,
    IOutboundAuth auth,
    IJsonRpcResponseReader responseReader,
    ILogger<McpClient> logger,
    TimeSpan? callDeadline = null)
{
    private const string DefaultProtocolVersion = McpConstants.ProtocolVersion;
    private const string SessionHeaderName = "Mcp-Session-Id";
    private static readonly TimeSpan SessionTtl = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan DefaultCallDeadline = TimeSpan.FromSeconds(90);
    private readonly TimeSpan _callDeadline = callDeadline ?? DefaultCallDeadline;

    private static readonly ConcurrentDictionary<string, SessionCacheEntry> SessionPool =
        new(StringComparer.Ordinal);

    // Per-session single-flight initializers prevent duplicate initialize handshakes.
    private static readonly ConcurrentDictionary<string, Lazy<Task<SessionCacheEntry>>> SessionInitializers =
        new(StringComparer.Ordinal);

    // Fixed lock set protects session dictionary updates without unbounded lock growth.
    private static readonly SemaphoreSlim[] SessionPoolLocks =
        Enumerable.Range(0, 64).Select(_ => new SemaphoreSlim(1, 1)).ToArray();

    private sealed record SessionCacheEntry(string SessionId, string ProtocolVersion, DateTimeOffset ExpiresUtc);

    public async Task<JsonElement> CallAsync(
        McpServer server,
        string method,
        object? parameters,
        CancellationToken ct,
        ClaimsPrincipal? user = null,
        Action? onRequestSending = null)
    {
        // Only web endpoints are called; other schemes (file, ftp) are refused.
        if (!HttpUrlAttribute.IsHttpOrHttps(server.Endpoint))
            throw new InvalidOperationException(
                $"MCP server '{server.Name}' endpoint must use http:// or https://.");

        using var client = factory.CreateClient("mcp");
        using var deadlineCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadlineCts.CancelAfter(_callDeadline);
        var deadlineToken = deadlineCts.Token;

        var sessionKey = BuildSessionKey(server, user);
        var (session, reusedSession) = await GetOrCreateSessionAsync(client, server, user, sessionKey, deadlineToken);

        try
        {
            var (envelope, _) = await SendJsonRpcAsync(
                client,
                server,
                user,
                method,
                parameters,
                session.ProtocolVersion,
                string.IsNullOrWhiteSpace(session.SessionId) ? null : session.SessionId,
                includeId: true,
                expectEnvelope: true,
                deadlineToken,
                onRequestSending);

            return responseReader.ExtractResult(envelope!.Value);
        }
        catch (HttpRequestException ex) when (ShouldRetryWithFreshSession(reusedSession, method, ex))
        {
            // Reused sessions can be invalidated by downstream restarts/evictions.
            // Remove and recreate once, then retry the call.
            SessionPool.TryRemove(sessionKey, out _);

            logger.LogInformation(
                ex,
                "Retrying MCP method {Method} on server {ServerName} with a fresh session after downstream returned stale-session signal.",
                method,
                server.Name);

            var (freshSession, _) = await GetOrCreateSessionAsync(client, server, user, sessionKey, deadlineToken);

            var (envelope, _) = await SendJsonRpcAsync(
                client,
                server,
                user,
                method,
                parameters,
                freshSession.ProtocolVersion,
                string.IsNullOrWhiteSpace(freshSession.SessionId) ? null : freshSession.SessionId,
                includeId: true,
                expectEnvelope: true,
                deadlineToken,
                onRequestSending);

            return responseReader.ExtractResult(envelope!.Value);
        }
    }

    private static string BuildSessionKey(McpServer server, ClaimsPrincipal? user)
    {
        var subject = user is null
            ? "(anonymous)"
            : SecurityUserService.ResolveSubject(user) ?? "(unknown)";

        return $"{server.Id}:{subject}";
    }

    private static int GetSessionPoolLockIndex(string sessionKey)
    {
        return (int)((uint)StringComparer.Ordinal.GetHashCode(sessionKey) % (uint)SessionPoolLocks.Length);
    }

    // Removes expired sessions that are never requested again, so the static pool cannot grow without bound.
    public static void SweepExpiredSessions()
    {
        var now = DateTimeOffset.UtcNow;
        foreach (var kvp in SessionPool)
        {
            if (kvp.Value.ExpiresUtc > now)
                continue;

            var gate = SessionPoolLocks[GetSessionPoolLockIndex(kvp.Key)];
            gate.Wait();
            try
            {
                if (SessionPool.TryGetValue(kvp.Key, out var current) && current.ExpiresUtc <= now)
                    SessionPool.TryRemove(kvp.Key, out _);
            }
            finally
            {
                gate.Release();
            }
        }
    }

    private static bool ShouldRetryWithFreshSession(bool reusedSession, string method, HttpRequestException ex)
    {
        if (!reusedSession)
            return false;

        // Never auto-retry tools/call, because downstream tools can be non-idempotent.
        if (string.Equals(method, McpMethodNames.ToolsCall, StringComparison.Ordinal))
            return false;

        // Retry only on explicit stale-session indicator from downstream.
        return ex.StatusCode == HttpStatusCode.NotFound;
    }

    private async Task<(SessionCacheEntry Session, bool ReusedSession)> GetOrCreateSessionAsync(
        HttpClient client,
        McpServer server,
        ClaimsPrincipal? user,
        string sessionKey,
        CancellationToken ct)
    {
        SessionCacheEntry? expired = null;

        var lockIndex = GetSessionPoolLockIndex(sessionKey);
        var gate = SessionPoolLocks[lockIndex];

        await gate.WaitAsync(ct);
        try
        {
            if (SessionPool.TryGetValue(sessionKey, out var cached))
            {
                if (cached.ExpiresUtc > DateTimeOffset.UtcNow)
                    return (cached, true);

                // Expired session: remove and close it outside the lock.
                SessionPool.TryRemove(sessionKey, out _);
                expired = cached;
            }
        }
        finally
        {
            gate.Release();
        }

        if (expired is not null)
        {
            await CloseSessionAsync(
                client,
                server,
                user,
                expired.SessionId,
                expired.ProtocolVersion);
        }

        var initializer = SessionInitializers.GetOrAdd(
            sessionKey,
            _ => new Lazy<Task<SessionCacheEntry>>(
                () => InitializeAndCacheSessionAsync(client, server, user, sessionKey, ct),
                LazyThreadSafetyMode.ExecutionAndPublication));

        try
        {
            var created = await initializer.Value;
            return (created, false);
        }
        finally
        {
            if (initializer.IsValueCreated && initializer.Value.IsCompleted)
                SessionInitializers.TryRemove(sessionKey, out _);
        }
    }

    private async Task<SessionCacheEntry> InitializeAndCacheSessionAsync(
        HttpClient client,
        McpServer server,
        ClaimsPrincipal? user,
        string sessionKey,
        CancellationToken ct)
    {
        // Initialize a new session.
        var (sessionId, protocolVersion) = await InitializeAsync(client, server, user, ct);

        await SendInitializedAsync(
            client,
            server,
            user,
            sessionId,
            protocolVersion,
            ct);

        if (string.IsNullOrWhiteSpace(sessionId))
        {
            // Downstream did not provide a session id; fallback to per-call behavior.
            return new SessionCacheEntry(string.Empty, protocolVersion, DateTimeOffset.UtcNow);
        }

        var created = new SessionCacheEntry(
            sessionId,
            protocolVersion,
            DateTimeOffset.UtcNow.Add(SessionTtl));

        var lockIndex = GetSessionPoolLockIndex(sessionKey);
        var gate = SessionPoolLocks[lockIndex];

        await gate.WaitAsync(ct);
        try
        {
            SessionPool[sessionKey] = created;
        }
        finally
        {
            gate.Release();
        }

        return created;
    }

    private async Task CloseSessionAsync(
        HttpClient client,
        McpServer server,
        ClaimsPrincipal? user,
        string? sessionId,
        string protocolVersion)
    {
        if (string.IsNullOrWhiteSpace(sessionId))
            return;

        // Cleanup has its own short timeout so it cannot hang the request pipeline.
        using var cleanupCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Delete, server.Endpoint);
            AddCommonHeaders(request, protocolVersion, sessionId);

            await auth.ApplyAsync(request, server, cleanupCts.Token, user);

            using var response = await client.SendAsync(request, cleanupCts.Token);

            // 405 Method Not Allowed is valid: the downstream server does not support explicit termination.
            if (!response.IsSuccessStatusCode &&
                response.StatusCode != System.Net.HttpStatusCode.MethodNotAllowed)
            {
                logger.LogWarning(
                    "MCP session close returned HTTP {StatusCode} for server {ServerName}.",
                    (int)response.StatusCode,
                    server.Name);
            }
        }
        catch (OperationCanceledException ex) when (cleanupCts.IsCancellationRequested)
        {
            logger.LogWarning(ex, "MCP session close timed out for server {ServerName}.", server.Name);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "MCP session close failed for server {ServerName}.", server.Name);
        }
    }

    private async Task<(string? SessionId, string ProtocolVersion)> InitializeAsync(
        HttpClient client,
        McpServer server,
        ClaimsPrincipal? user,
        CancellationToken ct)
    {
        const string requestedVersion = DefaultProtocolVersion;

        var (envelope, responseSessionId) = await SendJsonRpcAsync(
            client,
            server,
            user,
            McpMethodNames.Initialize,
            new
            {
                protocolVersion = requestedVersion,
                capabilities = new { },
                clientInfo = new
                {
                    name = "HQ.MCPGateway",
                    version = "1.0.0"
                }
            },
            requestedVersion,
            sessionId: null,
            includeId: true,
            expectEnvelope: true,
            ct);

        var result = responseReader.ExtractResult(envelope!.Value);

        var protocolVersion = result
            .GetProperty("protocolVersion")
            .GetString() ?? requestedVersion;

        return (responseSessionId, protocolVersion);
    }

    private async Task SendInitializedAsync(
        HttpClient client,
        McpServer server,
        ClaimsPrincipal? user,
        string? sessionId,
        string protocolVersion,
        CancellationToken ct)
    {
        await SendJsonRpcAsync(
            client,
            server,
            user,
            McpMethodNames.NotificationsInitialized,
            parameters: null,
            protocolVersion,
            sessionId,
            includeId: false,
            expectEnvelope: false,
            ct);
    }

    private static void AddCommonHeaders(
        HttpRequestMessage request,
        string protocolVersion,
        string? sessionId)
    {
        request.Headers.Accept.ParseAdd("application/json");
        request.Headers.Accept.ParseAdd("text/event-stream");
        request.Headers.TryAddWithoutValidation("MCP-Protocol-Version", protocolVersion);

        if (!string.IsNullOrWhiteSpace(sessionId))
            request.Headers.TryAddWithoutValidation(SessionHeaderName, sessionId);
    }

    private static string? GetHeaderValue(HttpResponseMessage response, string name)
    {
        return response.Headers.TryGetValues(name, out var values)
            ? values.FirstOrDefault()
            : null;
    }

    private static async Task EnsureSuccessAsync(HttpResponseMessage response, CancellationToken ct)
    {
        if (response.IsSuccessStatusCode)
            return;

        var responseBody = await HttpContentReader.ReadPreviewAsync(response.Content, 1000, ct);

        var challenge =
            string.Join(" | ",
                response.Headers.WwwAuthenticate.Select(x => x.ToString()));

        string Header(string headerName)
        {
            return response.Headers.TryGetValues(headerName, out var values)
                ? string.Join(",", values)
                : "(missing)";
        }

        throw new HttpRequestException(
            $"Downstream status: {(int)response.StatusCode}; " +
            $"WWW-Authenticate: {challenge}; " +
            $"Body: {responseBody}; " +
            $"Selected: {Header("X-MCP-Auth-Selected")}; " +
            $"MatchesV1: {Header("X-MCP-Matches-V1")}; " +
            $"MatchesV2: {Header("X-MCP-Matches-V2")}; " +
            $"RuntimeTenant: {Header("X-MCP-Runtime-Tenant")}",
            inner: null,
            statusCode: response.StatusCode);
    }

    private async Task<(JsonElement? Envelope, string? SessionId)> SendJsonRpcAsync(
        HttpClient client,
        McpServer server,
        ClaimsPrincipal? user,
        string method,
        object? parameters,
        string protocolVersion,
        string? sessionId,
        bool includeId,
        bool expectEnvelope,
        CancellationToken ct,
        Action? beforeSend = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, server.Endpoint);
        AddCommonHeaders(request, protocolVersion, sessionId);

        // Forward the gateway correlation ID so downstream servers that honour X-Correlation-ID reuse it.
        if (HQ.MCPGateway.Middleware.CorrelationContext.Current is { Length: > 0 } correlationId)
            request.Headers.TryAddWithoutValidation(HQ.MCPGateway.Middleware.CorrelationIdMiddleware.HeaderName, correlationId);

        request.Content = BuildJsonRpcContent(method, parameters, includeId);

        await auth.ApplyAsync(request, server, ct, user);

        // From here on the downstream server may have received the request.
        beforeSend?.Invoke();

        using var response = await client.SendAsync(
            request,
            HttpCompletionOption.ResponseHeadersRead,
            ct);
        await EnsureSuccessAsync(response, ct);

        var returnedSessionId = GetHeaderValue(response, SessionHeaderName);

        if (!expectEnvelope)
            return (null, returnedSessionId);

        var envelope = await responseReader.ParseEnvelopeAsync(response, ct);
        return (envelope, returnedSessionId);
    }

    private static HttpContent BuildJsonRpcContent(string method, object? parameters, bool includeId)
    {
        if (includeId)
        {
            return JsonContent.Create(new
            {
                jsonrpc = "2.0",
                id = Guid.NewGuid().ToString("N"),
                method,
                @params = parameters
            });
        }

        return parameters is null
            ? JsonContent.Create(new
            {
                jsonrpc = "2.0",
                method
            })
            : JsonContent.Create(new
            {
                jsonrpc = "2.0",
                method,
                @params = parameters
            });
    }


}