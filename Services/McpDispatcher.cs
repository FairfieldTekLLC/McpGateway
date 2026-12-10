using System.Security.Claims;
using System.Text.Json;

namespace HQ.MCPGateway.Services;

public sealed class McpDispatcher(GatewayService gateway, ILogger<McpDispatcher> logger) : IMcpDispatcher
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
