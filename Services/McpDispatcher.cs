using System.Security.Claims;
using System.Text.Json;
using HQ.MCPGateway.Data;
using Microsoft.EntityFrameworkCore;

namespace HQ.MCPGateway.Services;

public sealed class McpDispatcher(GatewayService gateway, GatewayDb db, ILogger<McpDispatcher> logger) : IMcpDispatcher
{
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

    private static JsonElement GetRequiredProperty(JsonElement obj, string name)
    {
        if (!obj.TryGetProperty(name, out var value))
            throw new ArgumentException($"Missing required argument '{name}'");

        return value;
    }

    private static int GetRequiredInt(JsonElement obj, string name)
    {
        var value = GetRequiredProperty(obj, name);
        if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out var parsed))
            throw new ArgumentException($"Argument '{name}' must be an integer");

        return parsed;
    }

    private static int OptInt(JsonElement args, string name, int fallback)
    {
        return args.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n)
            ? n
            : fallback;
    }
}
