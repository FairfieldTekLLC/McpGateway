using System.Collections.Concurrent;
using System.Net;
using System.Security.Claims;
using System.Text.Json;
using HQ.MCPGateway.Constants;
using HQ.MCPGateway.Models;
using Microsoft.Extensions.Caching.Distributed;

namespace HQ.MCPGateway.Services;

/// <summary>
/// Sends JSON-RPC requests to downstream MCP servers over HTTP, managing per-user sessions.
/// </summary>
/// <remarks>
/// Sessions are pooled statically in <see cref="SessionPool"/> and keyed by server ID and user subject (see <see cref="BuildSessionKey"/>).
/// Requests use <see cref="IOutboundAuth"/> for credentials and <see cref="IJsonRpcResponseReader"/> for response parsing.
/// Call-level deadlines default to 90 seconds.
/// </remarks>
/// <param name="factory">Creates the named <c>mcp</c> HTTP client.</param>
/// <param name="auth">Applies outbound authentication to each request.</param>
/// <param name="responseReader">Parses JSON and SSE responses.</param>
/// <param name="logger">Logger for session and retry diagnostics.</param>
/// <param name="callDeadline">Optional per-call timeout. Defaults to 90 seconds when <c>null</c>.</param>
/// <seealso cref="SweepExpiredSessionsAsync"/>
public sealed class McpClient(
    IHttpClientFactory factory,
    IOutboundAuth auth,
    IJsonRpcResponseReader responseReader,
    ILogger<McpClient> logger,
    TimeSpan? callDeadline = null,
    IDistributedCache? sessionCache = null)
{
    /// <summary>
    /// Shared session store used when available, so sessions survive across replicas.
    /// When <c>null</c>, the process-local <see cref="SessionPool"/> is used.
    /// </summary>
    private readonly IDistributedCache? _sessionCache = sessionCache;
    /// <summary>
    /// MCP protocol version requested during session initialization.
    /// </summary>
    private const string DefaultProtocolVersion = McpConstants.ProtocolVersion;

    /// <summary>
    /// HTTP header that carries the downstream session identifier.
    /// </summary>
    private const string SessionHeaderName = "Mcp-Session-Id";

    /// <summary>
    /// Lifetime of a cached session before it is considered expired.
    /// </summary>
    private static readonly TimeSpan SessionTtl = TimeSpan.FromMinutes(2);

    /// <summary>
    /// Call timeout used when no <c>callDeadline</c> is supplied.
    /// </summary>
    private static readonly TimeSpan DefaultCallDeadline = TimeSpan.FromSeconds(90);

    /// <summary>
    /// Effective timeout for calls made by this instance.
    /// </summary>
    private readonly TimeSpan _callDeadline = callDeadline ?? DefaultCallDeadline;

    /// <summary>
    /// Static cache of active downstream sessions, keyed by <see cref="BuildSessionKey"/>.
    /// </summary>
    private static readonly ConcurrentDictionary<string, SessionCacheEntry> SessionPool =
        new(StringComparer.Ordinal);

    /// <summary>
    /// Per-session single-flight initializers. They prevent duplicate <c>initialize</c> handshakes.
    /// </summary>
    private static readonly ConcurrentDictionary<string, Lazy<Task<SessionCacheEntry>>> SessionInitializers =
        new(StringComparer.Ordinal);

    /// <summary>
    /// Fixed set of 64 locks that guard <see cref="SessionPool"/> updates without unbounded lock growth.
    /// </summary>
    /// <seealso cref="GetSessionPoolLockIndex"/>
    private static readonly SemaphoreSlim[] SessionPoolLocks =
        Enumerable.Range(0, 64).Select(_ => new SemaphoreSlim(1, 1)).ToArray();

    /// <summary>
    /// A cached downstream session.
    /// </summary>
    /// <param name="SessionId">The downstream <c>Mcp-Session-Id</c> value (may be empty).</param>
    /// <param name="ProtocolVersion">The negotiated protocol version.</param>
    /// <param name="ExpiresUtc">UTC time after which the session is stale.</param>
    private sealed record SessionCacheEntry(string SessionId, string ProtocolVersion, DateTimeOffset ExpiresUtc);

    /// <summary>
    /// Calls a JSON-RPC method on a downstream MCP server, reusing a cached session when possible.
    /// If a reused session is rejected with HTTP 404, the session is recreated and the call retried once.
    /// <c>tools/call</c> is never retried automatically.
    /// </summary>
    /// <param name="server">The downstream server configuration.</param>
    /// <param name="method">The JSON-RPC method name, such as <c>tools/call</c>.</param>
    /// <param name="parameters">The method parameters, or <c>null</c>.</param>
    /// <param name="ct">Caller cancellation token. The call is also bounded by the call deadline.</param>
    /// <param name="user">The gateway caller, used for authentication and session keying.</param>
    /// <param name="onRequestSending">Optional callback invoked just before the request is sent.</param>
    /// <returns>The JSON-RPC <c>result</c> element.</returns>
    /// <exception cref="InvalidOperationException">Thrown when the endpoint is not HTTP or HTTPS.</exception>
    /// <exception cref="McpDownstreamErrorException">Thrown when the downstream returns a JSON-RPC error.</exception>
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
            await RemoveSessionAsync(sessionKey, deadlineToken);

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

    /// <summary>
    /// Builds the session-pool key from the server ID and the caller's subject, so sessions are not shared across users.
    /// </summary>
    /// <param name="server">The downstream server.</param>
    /// <param name="user">The caller, or <c>null</c> for anonymous calls.</param>
    /// <returns>A key in the form <c>{serverId}:{subject}</c>.</returns>
    /// <seealso cref="SecurityUserService.ResolveSubject"/>
    private static string BuildSessionKey(McpServer server, ClaimsPrincipal? user)
    {
        var subject = user is null
            ? "(anonymous)"
            : SecurityUserService.ResolveSubject(user) ?? "(unknown)";

        return $"{server.Id}:{subject}";
    }

    /// <summary>
    /// Maps a session key to one of the fixed <see cref="SessionPoolLocks"/> entries.
    /// </summary>
    /// <param name="sessionKey">The session key.</param>
    /// <returns>The lock index.</returns>
    private static int GetSessionPoolLockIndex(string sessionKey)
    {
        return (int)((uint)StringComparer.Ordinal.GetHashCode(sessionKey) % (uint)SessionPoolLocks.Length);
    }

    /// <summary>
    /// Removes expired sessions that are never requested again, so the static <see cref="SessionPool"/> cannot grow without bound.
    /// </summary>
    /// <remarks>Intended to be called periodically by <c>McpSessionPoolSweepService</c>.</remarks>
    public static async Task SweepExpiredSessionsAsync(CancellationToken ct = default)
    {
        var now = DateTimeOffset.UtcNow;
        foreach (var kvp in SessionPool)
        {
            ct.ThrowIfCancellationRequested();
            if (kvp.Value.ExpiresUtc > now)
                continue;

            var gate = SessionPoolLocks[GetSessionPoolLockIndex(kvp.Key)];
            await gate.WaitAsync(ct);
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

    /// <summary>
    /// Decides whether a failed call should be retried with a fresh session.
    /// </summary>
    /// <param name="reusedSession">Whether the failed call used a cached session.</param>
    /// <param name="method">The JSON-RPC method name.</param>
    /// <param name="ex">The HTTP failure.</param>
    /// <returns><c>true</c> only for a reused session that returned HTTP 404, for methods other than <c>tools/call</c>.</returns>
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

    /// <summary>
    /// Returns a valid cached session or creates one. Expired entries are removed and closed first.
    /// </summary>
    /// <param name="client">The HTTP client to use.</param>
    /// <param name="server">The downstream server.</param>
    /// <param name="user">The gateway caller.</param>
    /// <param name="sessionKey">The key from <see cref="BuildSessionKey"/>.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The session entry and whether it was reused from the cache.</returns>
    /// <seealso cref="InitializeAndCacheSessionAsync"/>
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
            var cached = await ReadSessionAsync(sessionKey, ct);
            if (cached is not null)
            {
                if (cached.ExpiresUtc > DateTimeOffset.UtcNow)
                    return (cached, true);

                // Expired session: remove and close it outside the lock.
                await RemoveSessionAsync(sessionKey, ct);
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

    /// <summary>
    /// Performs the MCP <c>initialize</c> and <c>notifications/initialized</c> handshake and caches the resulting session.
    /// </summary>
    /// <param name="client">The HTTP client to use.</param>
    /// <param name="server">The downstream server.</param>
    /// <param name="user">The gateway caller.</param>
    /// <param name="sessionKey">The session-pool key.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The new session entry.</returns>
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
            await WriteSessionAsync(sessionKey, created, ct);
        }
        finally
        {
            gate.Release();
        }

        return created;
    }

    /// <summary>
    /// Reads a cached session from the distributed store, or from the local pool when none is configured.
    /// </summary>
    private async Task<SessionCacheEntry?> ReadSessionAsync(string sessionKey, CancellationToken ct)
    {
        if (_sessionCache is null)
            return SessionPool.TryGetValue(sessionKey, out var local) ? local : null;

        var json = await _sessionCache.GetStringAsync(sessionKey, ct);
        return json is null ? null : JsonSerializer.Deserialize<SessionCacheEntry>(json);
    }

    /// <summary>
    /// Writes a session to the distributed store with an absolute expiry, or to the local pool when none is configured.
    /// </summary>
    private async Task WriteSessionAsync(string sessionKey, SessionCacheEntry entry, CancellationToken ct)
    {
        if (_sessionCache is null)
        {
            SessionPool[sessionKey] = entry;
            return;
        }

        await _sessionCache.SetStringAsync(
            sessionKey,
            JsonSerializer.Serialize(entry),
            new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = SessionTtl },
            ct);
    }

    /// <summary>
    /// Removes a session from the distributed store, or from the local pool when none is configured.
    /// </summary>
    private async Task RemoveSessionAsync(string sessionKey, CancellationToken ct)
    {
        if (_sessionCache is null)
        {
            SessionPool.TryRemove(sessionKey, out _);
            return;
        }

        await _sessionCache.RemoveAsync(sessionKey, ct);
    }

    /// <summary>
    /// Sends an HTTP <c>DELETE</c> to close a downstream session.
    /// </summary>
    /// <param name="client">The HTTP client to use.</param>
    /// <param name="server">The downstream server.</param>
    /// <param name="user">The gateway caller.</param>
    /// <param name="sessionId">The session to close. Does nothing when empty.</param>
    /// <param name="protocolVersion">The protocol version to send in the header.</param>
    /// <returns>A task that completes when the close attempt finishes.</returns>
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

    /// <summary>
    /// Sends the MCP <c>initialize</c> request.
    /// </summary>
    /// <param name="client">The HTTP client to use.</param>
    /// <param name="server">The downstream server.</param>
    /// <param name="user">The gateway caller.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The downstream session ID (may be <c>null</c>) and the negotiated protocol version.</returns>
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

    /// <summary>
    /// Sends the <c>notifications/initialized</c> notification, which has no response body.
    /// </summary>
    /// <param name="client">The HTTP client to use.</param>
    /// <param name="server">The downstream server.</param>
    /// <param name="user">The gateway caller.</param>
    /// <param name="sessionId">The downstream session ID, if any.</param>
    /// <param name="protocolVersion">The negotiated protocol version.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>A task that completes when the notification has been sent.</returns>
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

    /// <summary>
    /// Adds the <c>Accept</c>, <c>MCP-Protocol-Version</c>, and session headers to a request.
    /// </summary>
    /// <param name="request">The request to modify.</param>
    /// <param name="protocolVersion">The protocol version header value.</param>
    /// <param name="sessionId">The session header value, if any.</param>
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

    /// <summary>
    /// Returns the first value of a response header.
    /// </summary>
    /// <param name="response">The HTTP response.</param>
    /// <param name="name">The header name.</param>
    /// <returns>The header value, or <c>null</c> when absent.</returns>
    private static string? GetHeaderValue(HttpResponseMessage response, string name)
    {
        return response.Headers.TryGetValues(name, out var values)
            ? values.FirstOrDefault()
            : null;
    }

    /// <summary>
    /// Throws an <see cref="HttpRequestException"/> with diagnostic headers and a body preview when the response is not successful.
    /// </summary>
    /// <param name="response">The HTTP response to check.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <exception cref="HttpRequestException">Thrown for non-success status codes.</exception>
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

    /// <summary>
    /// Sends one JSON-RPC POST to the downstream server, applies authentication and correlation headers,
    /// and optionally parses the response envelope.
    /// </summary>
    /// <param name="client">The HTTP client to use.</param>
    /// <param name="server">The downstream server.</param>
    /// <param name="user">The gateway caller.</param>
    /// <param name="method">The JSON-RPC method name.</param>
    /// <param name="parameters">The method parameters, or <c>null</c>.</param>
    /// <param name="protocolVersion">The protocol version header value.</param>
    /// <param name="sessionId">The session header value, if any.</param>
    /// <param name="includeId">Whether to include a request ID. Notifications set this to <c>false</c>.</param>
    /// <param name="expectEnvelope">Whether to parse a JSON-RPC response envelope.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <param name="beforeSend">Optional callback invoked after the request may have reached the server.</param>
    /// <returns>The parsed envelope (or <c>null</c>) and the session ID returned by the server.</returns>
    /// <seealso cref="BuildJsonRpcContent"/>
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

    /// <summary>
    /// Builds a JSON-RPC 2.0 request body. The ID is a random GUID and is omitted for notifications.
    /// </summary>
    /// <param name="method">The JSON-RPC method name.</param>
    /// <param name="parameters">The method parameters, or <c>null</c>.</param>
    /// <param name="includeId">Whether to include an <c>id</c> property.</param>
    /// <returns>JSON content for the request.</returns>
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