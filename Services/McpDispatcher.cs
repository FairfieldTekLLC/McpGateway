using System.Security.Claims;
using System.Text.Json;
using HQ.MCPGateway.Data;
using Microsoft.EntityFrameworkCore;

namespace HQ.MCPGateway.Services;

/// <summary>
/// Routes inbound MCP JSON-RPC tool calls to the appropriate gateway operation.
/// </summary>
/// <remarks>
/// Supported gateway tools are <c>search_tools</c>, <c>get_tool_schema</c>, <c>get_log_entry</c>, and
/// <c>execute_tool</c>. Discovery and execution are delegated to <see cref="GatewayService"/>; audit lookups
/// read <see cref="GatewayDb.Audits"/> directly. Implements <see cref="IMcpDispatcher"/>.
/// </remarks>
/// <param name="gateway">Core service that searches, returns schemas for, and executes downstream tools.</param>
/// <param name="db">Database context used for audit log queries.</param>
/// <param name="logger">Logger for upload telemetry and log-entry access events.</param>
public sealed class McpDispatcher(GatewayService gateway, GatewayDb db, ILogger<McpDispatcher> logger) : IMcpDispatcher
{
    /// <summary>
    /// Parses a JSON-RPC <c>tools/call</c> payload and dispatches it to the matching gateway tool.
    /// </summary>
    /// <param name="principal">Object ID of the calling user, used for authorization and auditing.</param>
    /// <param name="parameters">The JSON params object containing <c>name</c> and <c>arguments</c>.</param>
    /// <param name="user">The authenticated <see cref="ClaimsPrincipal"/> of the caller.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>An MCP result object with a <c>content</c> array of text blocks.</returns>
    /// <exception cref="ArgumentException">Thrown when the payload is malformed or the tool name is unknown.</exception>
    /// <seealso cref="ExecuteToolAsync"/>
    /// <seealso cref="GetLogEntryAsync"/>
    public async Task<object> DispatchAsync(string principal, JsonElement parameters, ClaimsPrincipal user, CancellationToken ct)
    {
        if (parameters.ValueKind != JsonValueKind.Object)
            throw new ArgumentException("Invalid tool call params");

        if (!parameters.TryGetProperty("name", out var nameElement) || nameElement.ValueKind != JsonValueKind.String)
            throw new ArgumentException("Missing tool name");

        if (!parameters.TryGetProperty("arguments", out var arguments))
            throw new ArgumentException("Missing tool arguments");

        var name = nameElement.GetString();
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("Missing tool name");

        if (name == "execute_tool")
        {
            return await ExecuteToolAsync(principal, arguments, ct, user);
        }

        object value = name switch
        {
            "search_tools" => await gateway.SearchAsync(
                principal,
                arguments.TryGetProperty("query", out var q) && q.ValueKind == JsonValueKind.String
                    ? q.GetString() ?? ""
                    : "",
                OptInt(arguments, "offset", 0),
                OptInt(arguments, "limit", 100),
                ct),
            "get_tool_schema" => await gateway.SchemaAsync(principal, GetRequiredInt(arguments, "toolId"), ct),
            "get_log_entry" => await GetLogEntryAsync(principal, arguments, user, ct),
            _ => throw new ArgumentException("Unknown gateway tool")
        };

        return new { content = new[] { new { type = "text", text = JsonSerializer.Serialize(value) } } };
    }

    /// <summary>
    /// Executes a downstream tool through <see cref="GatewayService.ExecuteAsync"/>. Logs size metrics
    /// for base64 uploads and forwards the optional idempotency key.
    /// </summary>
    /// <param name="principal">Object ID of the calling user.</param>
    /// <param name="args">The <c>execute_tool</c> arguments containing <c>toolId</c>, <c>arguments</c>, and optional <c>idempotencyKey</c>.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <param name="user">The authenticated caller.</param>
    /// <returns>The downstream result, wrapped as MCP text content when it does not already contain <c>content</c>.</returns>
    private async Task<object> ExecuteToolAsync(string principal, JsonElement args, CancellationToken ct, ClaimsPrincipal user)
    {
        var toolId = GetRequiredInt(args, "toolId");
        var toolArgs = GetRequiredProperty(args, "arguments");

        if (toolArgs.ValueKind == JsonValueKind.Object &&
            toolArgs.TryGetProperty("base64Content", out var base64) &&
            base64.ValueKind == JsonValueKind.String)
        {
            var content = base64.GetString() ?? "";
            logger.LogInformation(
                "BASE64 UPLOAD: ToolId={ToolId}, Characters={Characters}, EstimatedBytes={EstimatedBytes}",
                toolId,
                content.Length,
                content.Length / 4 * 3);
        }

        var idempotencyKey = args.TryGetProperty("idempotencyKey", out var keyEl) && keyEl.ValueKind == JsonValueKind.String
            ? keyEl.GetString()
            : null;

        var downstream = await gateway.ExecuteAsync(principal, toolId, toolArgs, ct, user, idempotencyKey);

        if (downstream.ValueKind == JsonValueKind.Object && downstream.TryGetProperty("content", out var blocks) &&
            blocks.ValueKind == JsonValueKind.Array)
        {
            return downstream;
        }

        return new { content = new[] { new { type = "text", text = JsonSerializer.Serialize(downstream) } } };
    }

    /// <summary>
    /// Retrieves a single audit log entry by numeric <c>id</c> or by <c>correlationId</c>.
    /// Non-admin callers can only see entries whose <c>PrincipalObjectId</c> matches their own principal;
    /// other entries return the same "not found" error so existence is not leaked.
    /// </summary>
    /// <param name="principal">Object ID of the calling user.</param>
    /// <param name="arguments">Arguments containing either <c>id</c> or <c>correlationId</c>.</param>
    /// <param name="user">The caller; the <c>Gateway.Admin</c> role grants access to all entries.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>An anonymous projection of the most recent matching audit entry.</returns>
    /// <exception cref="ArgumentException">Thrown when neither identifier is supplied or no entry matches.</exception>
    private async Task<object> GetLogEntryAsync(string principal, JsonElement arguments, ClaimsPrincipal user, CancellationToken ct)
    {
        long? id = arguments.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.Number && idEl.TryGetInt64(out var parsedId)
            ? parsedId
            : null;
        var correlationId = arguments.TryGetProperty("correlationId", out var cEl) && cEl.ValueKind == JsonValueKind.String
            ? cEl.GetString()
            : null;

        if (id is null && string.IsNullOrWhiteSpace(correlationId))
            throw new ArgumentException("Provide either 'id' or 'correlationId'.");

        var isAdmin = user.IsInRole("Gateway.Admin");

        // Non-admins get the same not-found response for other principals' entries, so existence is not leaked.
        var query = db.Audits
            .AsNoTracking()
            .Where(a => isAdmin || a.PrincipalObjectId == principal);

        query = id is long logId
            ? query.Where(a => a.Id == logId)
            : query.Where(a => a.CorrelationId == correlationId ||
                               (a.ContextJson != null && a.ContextJson.Contains(correlationId!)));

        var entry = await query
            .OrderByDescending(a => a.Id)
            .Select(a => new
            {
                a.Id,
                a.CorrelationId,
                a.OccurredAt,
                a.PrincipalObjectId,
                a.ToolId,
                a.Success,
                a.EventCode,
                a.ErrorCode,
                a.ErrorType,
                a.DurationMs,
                a.RequestBytes,
                a.IdempotencyKey,
                a.ContextJson
            })
            .FirstOrDefaultAsync(ct);

        if (entry is null)
            throw new ArgumentException("Log entry was not found.");

        logger.LogInformation("Log entry {LogEntryId} retrieved by principal {Principal}", entry.Id, principal);
        return entry;
    }

    /// <summary>
    /// Returns a required property from a JSON object.
    /// </summary>
    /// <param name="obj">The JSON object to read.</param>
    /// <param name="name">The property name.</param>
    /// <returns>The property value.</returns>
    /// <exception cref="ArgumentException">Thrown when the property is missing.</exception>
    /// <seealso cref="GetRequiredInt"/>
    private static JsonElement GetRequiredProperty(JsonElement obj, string name)
    {
        if (!obj.TryGetProperty(name, out var value))
            throw new ArgumentException($"Missing required argument '{name}'");

        return value;
    }

    /// <summary>
    /// Returns a required property parsed as a 32-bit integer.
    /// </summary>
    /// <param name="obj">The JSON object to read.</param>
    /// <param name="name">The property name.</param>
    /// <returns>The integer value.</returns>
    /// <exception cref="ArgumentException">Thrown when the property is missing or not an integer.</exception>
    /// <seealso cref="GetRequiredProperty"/>
    private static int GetRequiredInt(JsonElement obj, string name)
    {
        var value = GetRequiredProperty(obj, name);
        if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out var parsed))
            throw new ArgumentException($"Argument '{name}' must be an integer");

        return parsed;
    }

    /// <summary>
    /// Reads an optional 32-bit integer property, falling back to a default when absent or invalid.
    /// </summary>
    /// <param name="args">The JSON object to read.</param>
    /// <param name="name">The property name.</param>
    /// <param name="fallback">Value returned when the property is missing or not an integer.</param>
    /// <returns>The parsed value or <paramref name="fallback"/>.</returns>
    private static int OptInt(JsonElement args, string name, int fallback)
    {
        return args.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n)
            ? n
            : fallback;
    }
}
