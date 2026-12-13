using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Claims;
using System.Text.Json;
using HQ.MCPGateway.Constants;
using HQ.MCPGateway.Data;
using HQ.MCPGateway.Models;
using Microsoft.EntityFrameworkCore;

namespace HQ.MCPGateway.Services;

public sealed class GatewayService(GatewayDb db, McpClient client)
{
    private const string EventStarted = "TOOLS_CALL_STARTED";
    private const string EventCompleted = "TOOLS_CALL_COMPLETED";
    private const string EventFailed = "TOOLS_CALL_FAILED";
    private const string EventInDoubt = "TOOLS_CALL_IN_DOUBT";
    public const string EventDenied = "TOOLS_CALL_DENIED";
    public const string ErrorAccessDenied = "ACCESS_DENIED";

    // A started row older than this is no longer in flight: its outcome is unknown.
    private static readonly TimeSpan InFlightWindow = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan CompletionWriteTimeout = TimeSpan.FromSeconds(10);
    private const int CompletionWriteAttempts = 3;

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

    public async Task<object> SchemaAsync(string principal, int toolId, CancellationToken ct)
    {
        var t = await Allowed(principal).Include(x => x.Server).SingleAsync(x => x.Id == toolId, ct);
        return new
        {
            t.Id, server = t.Server.Name, t.Name, t.Description,
            inputSchema = JsonDocument.Parse(t.InputSchemaJson).RootElement.Clone()
        };
    }

    public async Task<JsonElement> ExecuteAsync(string principal, int toolId, JsonElement args, CancellationToken ct,
        ClaimsPrincipal? user = null, string? idempotencyKey = null)
    {
        var t = await Allowed(principal).Include(x => x.Server).SingleOrDefaultAsync(x => x.Id == toolId, ct);
        if (t is null)
        {
            // The tool is missing, disabled or not granted to this principal: record the denial.
            await RecordDeniedAsync(principal, toolId, ct);
            throw new InvalidOperationException("Tool not found or access denied.");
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

            throw new InvalidOperationException("A request with the same idempotency key is already in progress.");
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

        audit.Success = true;
        audit.EventCode = EventCompleted;
        audit.DurationMs = (long)Stopwatch.GetElapsedTime(callStarted).TotalMilliseconds;
        audit.ResponseBytes = RawSize(result);
        audit.UpstreamResponded = true;
        audit.ErrorCode = null;
        audit.ErrorType = null;
        audit.ContextJson = BuildDownstreamContext(result);
        if (key is not null)
            audit.ResultJson = result.GetRawText();

        await SaveCompletionAsync();
        return result;
    }

    // Records a correlationId reported by the downstream server inside its result, so that id is also searchable.
    private static string? BuildDownstreamContext(JsonElement result)
    {
        var id = FindCorrelationId(result, 0);
        return id is null ? null : JsonSerializer.Serialize(new { downstreamCorrelationId = id });
    }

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

    private Task<ExecutionAudit?> FindKeyedAuditAsync(string principal, int toolId, string key, CancellationToken ct)
    {
        return db.Audits
            .AsNoTracking()
            .Where(a => a.PrincipalObjectId == principal && a.ToolId == toolId && a.IdempotencyKey == key)
            .OrderByDescending(a => a.Id)
            .FirstOrDefaultAsync(ct);
    }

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

        throw new InvalidOperationException(inDoubt
            ? "The outcome of the earlier request with this idempotency key is unknown; the tool may already have run. " +
              "It was not run again. Verify the result downstream, then use a new idempotency key if a retry is needed."
            : "A request with the same idempotency key is already in progress.");
    }

    // True when the downstream server did not run the tool: it was unreachable or it explicitly rejected the call.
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

    // Persists the final audit state independently of the caller's token, with a bounded timeout and retry.
    // Never throws: the downstream outcome must reach the caller even when audit persistence is unavailable.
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

    // Best effort: a failed denial audit must not replace the access-denied error returned to the caller.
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

    // True when the upstream server answered, even with an explicit rejection (JSON-RPC error or non-5xx status).
    private static bool UpstreamResponded(Exception ex)
    {
        return ex switch
        {
            McpDownstreamErrorException => true,
            HttpRequestException { StatusCode: { } status } => (int)status < 500,
            _ => false
        };
    }

    // Size of the JSON value in UTF-8 bytes, read without allocating a string.
    private static long RawSize(JsonElement element)
    {
        return element.ValueKind == JsonValueKind.Undefined ? 0 : JsonMarshal.GetRawUtf8Value(element).Length;
    }

    private IQueryable<McpTool> Allowed(string principal)
    {
        return db.Tools.Where(t =>
            t.Enabled && t.Server.Enabled &&
            db.Grants.Any(g => g.McpToolId == t.Id && g.PrincipalObjectId == principal && g.Allowed));
    }
}