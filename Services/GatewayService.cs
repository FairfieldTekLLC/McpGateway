using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Claims;
using System.Text.Json;
using HQ.MCPGateway.Constants;
using HQ.MCPGateway.Data;
using HQ.MCPGateway.Models;
using Microsoft.EntityFrameworkCore;

namespace HQ.MCPGateway.Services;

/// <summary>
/// Core gateway logic for MCP tools: discovery and refresh of downstream tool catalogs, access-controlled search and
/// schema lookup, and audited, idempotent tool execution through <see cref="McpClient"/>.
/// </summary>
/// <param name="db">The gateway database context for tools, grants, and audit rows.</param>
/// <param name="client">The client used to call downstream MCP servers.</param>
/// <seealso cref="McpDispatcher"/>
/// <seealso cref="ExecutionAudit"/>
public sealed class GatewayService(GatewayDb db, McpClient client)
{
    /// <summary>Audit event code for a tool call that has started (write-ahead intent row).</summary>
    private const string EventStarted = "TOOLS_CALL_STARTED";

    /// <summary>Audit event code for a tool call that completed successfully.</summary>
    private const string EventCompleted = "TOOLS_CALL_COMPLETED";

    /// <summary>Audit event code for a tool call that failed definitively and whose idempotency key was released.</summary>
    private const string EventFailed = "TOOLS_CALL_FAILED";

    /// <summary>Audit event code for a tool call whose downstream outcome is unknown.</summary>
    private const string EventInDoubt = "TOOLS_CALL_IN_DOUBT";

    /// <summary>Audit event code for a call rejected by access control.</summary>
    /// <seealso cref="RecordDeniedAsync"/>
    public const string EventDenied = "TOOLS_CALL_DENIED";

    /// <summary>Error code returned when the caller is not granted the tool or the tool is unavailable.</summary>
    public const string ErrorAccessDenied = "ACCESS_DENIED";

    /// <summary>
    /// A started row older than this is no longer in flight: its outcome is unknown.
    /// </summary>
    private static readonly TimeSpan InFlightWindow = TimeSpan.FromMinutes(5);

    /// <summary>Timeout applied to each attempt to persist the final audit state.</summary>
    private static readonly TimeSpan CompletionWriteTimeout = TimeSpan.FromSeconds(10);

    /// <summary>Maximum number of attempts to persist the final audit state.</summary>
    private const int CompletionWriteAttempts = 3;

    /// <summary>
    /// Reloads the tool catalog of an enabled downstream server via <c>tools/list</c>. New tools are added, existing
    /// tools are updated, and tools no longer reported are disabled (their grants are kept).
    /// </summary>
    /// <param name="serverId">The identifier of the enabled MCP server to refresh.</param>
    /// <param name="ct">Token used to cancel the operation.</param>
    /// <param name="user">The caller's claims principal, forwarded for outbound authentication.</param>
    /// <returns>The number of tools reported by the downstream server.</returns>
    /// <exception cref="InvalidOperationException">Thrown when no enabled server matches <paramref name="serverId"/>.</exception>
    /// <seealso cref="McpClient.CallAsync"/>
    public async Task<int> RefreshAsync(int serverId, CancellationToken ct, ClaimsPrincipal? user = null)
    {
        var server = await db.Servers.Include(s => s.Tools).SingleAsync(s => s.Id == serverId && s.Enabled, ct);
        var result = await client.CallAsync(server, McpMethodNames.ToolsList, new { }, ct, user);
        var tools = result.GetProperty("tools").EnumerateArray();
        var seen = new HashSet<string>();
        foreach (var item in tools)
        {
            var name = item.GetProperty("name").GetString()!;
            seen.Add(name);
            var tool = server.Tools.SingleOrDefault(t => t.Name == name);
            if (tool == null)
            {
                tool = new McpTool { Name = name };
                server.Tools.Add(tool);
            }

            tool.Description = item.TryGetProperty("description", out var d) ? d.GetString() ?? "" : "";
            tool.InputSchemaJson = item.TryGetProperty("inputSchema", out var schema) ? schema.GetRawText() : "{}";
            tool.Enabled = true;
        }

        // Do not delete grants for temporarily missing tools.
        foreach (var tool in server.Tools.Where(t => !seen.Contains(t.Name))) tool.Enabled = false;
        await db.SaveChangesAsync(ct);
        return seen.Count;
    }

    /// <summary>
    /// Searches the tools the principal is allowed to use. Matching words in tool names score higher than matches in
    /// server names or descriptions. With no keyword hit, the full allowed list is returned.
    /// </summary>
    /// <param name="principal">The subject identifier of the caller.</param>
    /// <param name="query">Space-separated search terms; at most eight are used.</param>
    /// <param name="offset">The zero-based page offset. Negative values are treated as zero.</param>
    /// <param name="limit">The page size. Zero or less defaults to 100; values above 200 are capped at 200.</param>
    /// <param name="ct">Token used to cancel the operation.</param>
    /// <returns>An anonymous object with <c>total</c>, <c>offset</c>, <c>returned</c>, <c>hasMore</c>, and <c>tools</c> members.</returns>
    /// <seealso cref="SchemaAsync"/>
    public async Task<object> SearchAsync(string principal, string query, int offset, int limit, CancellationToken ct)
    {
        var terms = query.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Take(8)
            .ToArray();
        var tools = await Allowed(principal).Include(t => t.Server).Take(1000).ToListAsync(ct);
        // A word found in the tool name counts more than one found only in the server name or description.
        var scored = tools.Select(t => new
        {
            t.Id, tool = $"{t.Server.Name}.{t.Name}", t.Description,
            score = terms.Sum(w =>
                (t.Name.Contains(w, StringComparison.OrdinalIgnoreCase) ? 3 : 0) +
                ((t.Server.Name + " " + t.Description).Contains(w, StringComparison.OrdinalIgnoreCase) ? 1 : 0))
        }).ToList();
        var matches = scored.Where(t => t.score > 0).OrderByDescending(t => t.score)
            .ThenBy(t => t.tool, StringComparer.OrdinalIgnoreCase).ToList();
        // Empty query or no keyword hit: list what the caller is allowed to use instead of nothing.
        if (matches.Count == 0) matches = scored.OrderBy(t => t.tool, StringComparer.OrdinalIgnoreCase).ToList();
        offset = Math.Max(0, offset);
        limit = limit <= 0 ? 100 : Math.Min(limit, 200);
        var page = matches.Skip(offset).Take(limit).Select(t => new { t.Id, t.tool, t.Description }).ToList();
        return new
        {
            total = matches.Count, offset, returned = page.Count, hasMore = offset + page.Count < matches.Count,
            tools = page
        };
    }

    /// <summary>
    /// Returns the input schema and metadata of a tool the principal is allowed to use.
    /// </summary>
    /// <param name="principal">The subject identifier of the caller.</param>
    /// <param name="toolId">The identifier of the tool.</param>
    /// <param name="ct">Token used to cancel the operation.</param>
    /// <returns>An anonymous object with the tool id, server name, name, description, and parsed input schema.</returns>
    /// <exception cref="InvalidOperationException">Thrown when the tool is missing or not allowed for the principal.</exception>
    /// <seealso cref="SearchAsync"/>
    public async Task<object> SchemaAsync(string principal, int toolId, CancellationToken ct)
    {
        var t = await Allowed(principal).Include(x => x.Server).SingleAsync(x => x.Id == toolId, ct);
        return new
        {
            t.Id, server = t.Server.Name, t.Name, t.Description,
            inputSchema = JsonDocument.Parse(t.InputSchemaJson).RootElement.Clone()
        };
    }

    /// <summary>
    /// Executes a downstream tool call for the principal with write-ahead auditing and optional idempotency.
    /// A held idempotency key is replayed (completed) or rejected (in flight or in doubt) and the side effect is never
    /// re-run.
    /// </summary>
    /// <param name="principal">The subject identifier of the caller.</param>
    /// <param name="toolId">The identifier of the tool to execute.</param>
    /// <param name="args">The JSON arguments forwarded to the tool.</param>
    /// <param name="ct">Token used to cancel the operation.</param>
    /// <param name="user">The caller's claims principal, forwarded for outbound authentication.</param>
    /// <param name="idempotencyKey">Optional client-supplied key that makes the call safe to retry.</param>
    /// <returns>The JSON result returned by the downstream server, or a replayed result for a completed key.</returns>
    /// <exception cref="InvalidOperationException">Thrown when access is denied, or when the idempotency key is in flight or in doubt.</exception>
    /// <seealso cref="RecordDeniedAsync"/>
    /// <seealso cref="ReplayOrReject"/>
    public async Task<JsonElement> ExecuteAsync(string principal, int toolId, JsonElement args, CancellationToken ct,
        ClaimsPrincipal? user = null, string? idempotencyKey = null)
    {
        var t = await Allowed(principal).Include(x => x.Server).SingleOrDefaultAsync(x => x.Id == toolId, ct);
        if (t is null)
        {
            // The tool is missing, disabled or not granted to this principal: record the denial.
            await RecordDeniedAsync(principal, toolId, ct);
            throw new GatewayPolicyException(GatewayPolicyKind.AccessDenied, "Tool not found or access denied.");
        }

        var key = string.IsNullOrWhiteSpace(idempotencyKey) ? null : idempotencyKey;

        if (key is not null)
        {
            // A row that still holds the key is replayed (completed) or rejected (in flight or in doubt).
            // The side effect is never re-run for a held key.
            var prior = await FindKeyedAuditAsync(principal, toolId, key, ct);
            if (prior is not null)
                return ReplayOrReject(prior);
        }

        // Write-ahead audit: persist an intent row before the downstream side effect.
        var audit = new ExecutionAudit
        {
            PrincipalObjectId = principal,
            ToolId = toolId,
            Success = false,
            EventCode = EventStarted,
            IdempotencyKey = key,
            RequestBytes = RawSize(args),
            CorrelationId = HQ.MCPGateway.Middleware.CorrelationContext.Current
        };
        db.Audits.Add(audit);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException) when (audit.IdempotencyKey is not null)
        {
            // The unique key was claimed concurrently. Replay a completed result or reject the in-flight duplicate.
            db.Entry(audit).State = EntityState.Detached;
            var winner = await FindKeyedAuditAsync(principal, toolId, key!, ct);
            if (winner is not null)
                return ReplayOrReject(winner);

            throw new GatewayPolicyException(GatewayPolicyKind.IdempotencyConflict, "A request with the same idempotency key is already in progress.");
        }

        var requestSent = false;
        var callStarted = Stopwatch.GetTimestamp();
        JsonElement result;

        try
        {
            result = await client.CallAsync(
                t.Server,
                McpMethodNames.ToolsCall,
                new
                {
                    name = t.Name,
                    arguments = args
                },
                ct,
                user,
                () => requestSent = true);
        }
        catch (Exception ex)
        {
            audit.Success = false;
            audit.ErrorType = ex.GetType().Name;
            audit.DurationMs = (long)Stopwatch.GetElapsedTime(callStarted).TotalMilliseconds;
            audit.UpstreamResponded = UpstreamResponded(ex);
            audit.ContextJson = BuildFailureContext(ex);
            if (requestSent && !IsDefinitiveFailure(ex))
            {
                // The request left the gateway and no definitive answer came back (timeout, cancellation,
                // dropped connection, 5xx). The tool may have run, so the key stays claimed.
                audit.EventCode = EventInDoubt;
                audit.ErrorCode = "DOWNSTREAM_OUTCOME_UNKNOWN";
            }
            else
            {
                // The request was never sent, or the downstream server explicitly rejected it.
                // Release the key so the client can retry.
                audit.EventCode = EventFailed;
                audit.ErrorCode = "DOWNSTREAM_FAILURE";
                audit.IdempotencyKey = null;
            }

            await SaveCompletionAsync();
            throw;
        }

        audit.DurationMs = (long)Stopwatch.GetElapsedTime(callStarted).TotalMilliseconds;
        audit.ResponseBytes = RawSize(result);
        audit.UpstreamResponded = true;
        audit.ContextJson = BuildDownstreamContext(result);

        if (IsMcpToolError(result))
        {
            // MCP reports tool failures in-band as result.isError = true. The downstream answered, so the
            // outcome is known, but the tool did not succeed. Release the idempotency key so the client
            // can retry with corrected arguments.
            audit.Success = false;
            audit.EventCode = EventFailed;
            audit.ErrorCode = "DOWNSTREAM_TOOL_ERROR";
            audit.ErrorType = null;
            audit.IdempotencyKey = null;
            audit.ResultJson = null;
            await SaveCompletionAsync();
            return result;
        }

        audit.Success = true;
        audit.EventCode = EventCompleted;
        audit.ErrorCode = null;
        audit.ErrorType = null;
        if (key is not null)
            audit.ResultJson = result.GetRawText();

        await SaveCompletionAsync();
        return result;
    }

    /// <summary>
    /// Returns true when an MCP <c>tools/call</c> result reports a tool failure via <c>isError: true</c>.
    /// </summary>
    /// <param name="result">The downstream JSON-RPC result object.</param>
    /// <returns><c>true</c> if <c>result.isError</c> is the JSON value true; otherwise <c>false</c>.</returns>
    internal static bool IsMcpToolError(JsonElement result)
    {
        return result.ValueKind == JsonValueKind.Object &&
               result.TryGetProperty("isError", out var flag) &&
               flag.ValueKind == JsonValueKind.True;
    }

    /// <summary>
    /// Extracts a downstream correlation id from a tool result so it can be searched in the audit log.
    /// </summary>
    /// <param name="result">The downstream JSON result.</param>
    /// <returns>A JSON object containing <c>downstreamCorrelationId</c>, or <c>null</c> when none is found.</returns>
    /// <seealso cref="FindCorrelationId"/>
    private static string? BuildDownstreamContext(JsonElement result)
    {
        var id = FindCorrelationId(result, 0);
        return id is null ? null : JsonSerializer.Serialize(new { downstreamCorrelationId = id });
    }

    /// <summary>
    /// Builds the audit context for a failed downstream call: exception message and stack trace, both truncated.
    /// </summary>
    private static string BuildFailureContext(Exception ex)
    {
        static string Cap(string? value, int max) =>
            string.IsNullOrEmpty(value) ? string.Empty : value.Length <= max ? value : value[..max];

        return JsonSerializer.Serialize(new
        {
            message = Cap(ex.Message, 500),
            innerMessage = Cap(ex.InnerException?.Message, 500),
            stackTrace = Cap(ex.StackTrace, 4000)
        });
    }

    /// <summary>
    /// Recursively searches a JSON value for a <c>correlationId</c> string property, including JSON payloads embedded
    /// as text content blocks.
    /// </summary>
    /// <param name="element">The JSON value to search.</param>
    /// <param name="depth">The current nesting depth; the search stops beyond six levels.</param>
    /// <returns>The first valid correlation id (1 to 128 characters), or <c>null</c>.</returns>
    /// <seealso cref="BuildDownstreamContext"/>
    private static string? FindCorrelationId(JsonElement element, int depth)
    {
        if (depth > 6) return null;

        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var p in element.EnumerateObject())
                {
                    if (p.Name.Equals("correlationId", StringComparison.OrdinalIgnoreCase) &&
                        p.Value.ValueKind == JsonValueKind.String &&
                        p.Value.GetString() is { Length: > 0 and <= 128 } found)
                        return found;

                    var nested = FindCorrelationId(p.Value, depth + 1);
                    if (nested is not null) return nested;
                }

                return null;
            case JsonValueKind.Array:
                foreach (var item in element.EnumerateArray())
                {
                    var nested = FindCorrelationId(item, depth + 1);
                    if (nested is not null) return nested;
                }

                return null;
            case JsonValueKind.String:
                // MCP tool results carry JSON payloads as text content blocks.
                var text = element.GetString();
                if (text is { Length: > 2 and < 1_000_000 } && text[0] == '{')
                {
                    try
                    {
                        using var doc = JsonDocument.Parse(text);
                        return FindCorrelationId(doc.RootElement, depth + 1);
                    }
                    catch (JsonException)
                    {
                    }
                }

                return null;
            default:
                return null;
        }
    }

    /// <summary>
    /// Finds the most recent audit row for a principal, tool, and idempotency key.
    /// </summary>
    /// <param name="principal">The subject identifier of the caller.</param>
    /// <param name="toolId">The tool identifier.</param>
    /// <param name="key">The idempotency key.</param>
    /// <param name="ct">Token used to cancel the operation.</param>
    /// <returns>The matching <see cref="ExecutionAudit"/>, or <c>null</c> when none exists.</returns>
    private Task<ExecutionAudit?> FindKeyedAuditAsync(string principal, int toolId, string key, CancellationToken ct)
    {
        return db.Audits
            .AsNoTracking()
            .Where(a => a.PrincipalObjectId == principal && a.ToolId == toolId && a.IdempotencyKey == key)
            .OrderByDescending(a => a.Id)
            .FirstOrDefaultAsync(ct);
    }

    /// <summary>
    /// Replays the stored result of a completed call, or throws for a call that is still in flight or whose outcome is unknown.
    /// </summary>
    /// <param name="prior">The earlier audit row that holds the idempotency key.</param>
    /// <returns>A clone of the stored JSON result when the earlier call completed.</returns>
    /// <exception cref="InvalidOperationException">Thrown when the earlier call is in flight or its outcome is unknown.</exception>
    /// <seealso cref="ExecuteAsync"/>
    private static JsonElement ReplayOrReject(ExecutionAudit prior)
    {
        if (prior is { Success: true, ResultJson: not null })
        {
            using var document = JsonDocument.Parse(prior.ResultJson);
            return document.RootElement.Clone();
        }

        // A started row that outlived the in-flight window was never finalized (process stopped or the
        // completion write failed), so its outcome is as unknown as an explicit in-doubt row.
        var inDoubt = prior.EventCode == EventInDoubt ||
                      prior.OccurredAt < DateTimeOffset.UtcNow - InFlightWindow;

        throw new GatewayPolicyException(GatewayPolicyKind.IdempotencyConflict, inDoubt
            ? "The outcome of the earlier request with this idempotency key is unknown; the tool may already have run. " +
              "It was not run again. Verify the result downstream, then use a new idempotency key if a retry is needed."
            : "A request with the same idempotency key is already in progress.");
    }

    /// <summary>
    /// Determines whether the downstream server definitively did not run the tool: it was unreachable, or it
    /// explicitly rejected the call.
    /// </summary>
    /// <param name="ex">The exception raised by the downstream call.</param>
    /// <returns><c>true</c> for a definitive failure; <c>false</c> when the outcome is unknown.</returns>
    /// <seealso cref="ExecuteAsync"/>
    private static bool IsDefinitiveFailure(Exception ex)
    {
        return ex switch
        {
            McpDownstreamErrorException => true,
            HttpRequestException { StatusCode: { } status } =>
                (int)status is >= 400 and < 500 && status != System.Net.HttpStatusCode.RequestTimeout,
            HttpRequestException
            {
                HttpRequestError: HttpRequestError.NameResolutionError
                or HttpRequestError.ConnectionError
                or HttpRequestError.SecureConnectionError
            } => true,
            _ => false
        };
    }

    /// <summary>
    /// Persists the final audit state independently of the caller's token, with a bounded timeout and retry.
    /// Never throws, so the downstream outcome still reaches the caller when audit persistence is unavailable.
    /// </summary>
    /// <returns>A task that completes when the write succeeds or all attempts are exhausted.</returns>
    /// <seealso cref="CompletionWriteAttempts"/>
    /// <seealso cref="CompletionWriteTimeout"/>
    private async Task SaveCompletionAsync()
    {
        for (var attempt = 1; attempt <= CompletionWriteAttempts; attempt++)
        {
            try
            {
                using var timeout = new CancellationTokenSource(CompletionWriteTimeout);
                await db.SaveChangesAsync(timeout.Token);
                return;
            }
            catch
            {
                // The row stays as started and is treated as in doubt once the in-flight window passes.
                if (attempt < CompletionWriteAttempts)
                    await Task.Delay(TimeSpan.FromMilliseconds(200 * attempt));
            }
        }
    }

    /// <summary>
    /// Records an access-denied audit row. This is best effort: a failed write must not replace the access-denied error
    /// returned to the caller.
    /// </summary>
    /// <param name="principal">The subject identifier of the caller.</param>
    /// <param name="toolId">The identifier of the denied tool.</param>
    /// <param name="ct">Token used to cancel the operation.</param>
    /// <seealso cref="EventDenied"/>
    /// <seealso cref="ErrorAccessDenied"/>
    private async Task RecordDeniedAsync(string principal, int toolId, CancellationToken ct)
    {
        var denied = new ExecutionAudit
        {
            PrincipalObjectId = principal,
            ToolId = toolId,
            Success = false,
            EventCode = EventDenied,
            ErrorCode = ErrorAccessDenied,
            CorrelationId = HQ.MCPGateway.Middleware.CorrelationContext.Current
        };
        db.Audits.Add(denied);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch
        {
            db.Entry(denied).State = EntityState.Detached;
        }
    }

    /// <summary>
    /// Determines whether the upstream server answered, even with an explicit rejection (JSON-RPC error or a non-5xx status).
    /// </summary>
    /// <param name="ex">The exception raised by the downstream call.</param>
    /// <returns><c>true</c> when the upstream server responded; otherwise <c>false</c>.</returns>
    private static bool UpstreamResponded(Exception ex)
    {
        return ex switch
        {
            McpDownstreamErrorException => true,
            HttpRequestException { StatusCode: { } status } => (int)status < 500,
            _ => false
        };
    }

    /// <summary>
    /// Calculates the size of a JSON value in UTF-8 bytes without allocating a string.
    /// </summary>
    /// <param name="element">The JSON value to measure.</param>
    /// <returns>The UTF-8 byte length, or <c>0</c> for an undefined value.</returns>
    private static long RawSize(JsonElement element)
    {
        return element.ValueKind == JsonValueKind.Undefined ? 0 : JsonMarshal.GetRawUtf8Value(element).Length;
    }

    /// <summary>
    /// Builds a query of the tools the principal may use: enabled tools on enabled servers with an explicit allow grant.
    /// </summary>
    /// <param name="principal">The subject identifier of the caller.</param>
    /// <returns>A queryable of permitted <see cref="McpTool"/> entities.</returns>
    /// <seealso cref="SearchAsync"/>
    /// <seealso cref="SchemaAsync"/>
    /// <seealso cref="ExecuteAsync"/>
    private IQueryable<McpTool> Allowed(string principal)
    {
        return db.Tools.Where(t =>
            t.Enabled && t.Server.Enabled &&
            db.Grants.Any(g => g.McpToolId == t.Id && g.PrincipalObjectId == principal && g.Allowed));
    }
}