using System.Text.Json;

namespace HQ.MCPGateway.Services;

public sealed class JsonRpcResponseReader : IJsonRpcResponseReader
{
    // Upper bound on downstream response bodies (4 MB). Prevents unbounded allocations.
    private const long MaxResponseBytes = 4 * 1024 * 1024;

    public async Task<JsonElement> ParseEnvelopeAsync(HttpResponseMessage response, CancellationToken ct)
    {
        var contentType = response.Content.Headers.ContentType?.MediaType;

        if (string.Equals(contentType, "application/json", StringComparison.OrdinalIgnoreCase))
        {
            await using var stream = new BoundedReadStream(
                await response.Content.ReadAsStreamAsync(ct), MaxResponseBytes);

            // Parses directly from the stream without first materialising a string.
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
            return document.RootElement.Clone();
        }

        if (string.Equals(contentType, "text/event-stream", StringComparison.OrdinalIgnoreCase))
        {
            await using var stream = new BoundedReadStream(
                await response.Content.ReadAsStreamAsync(ct), MaxResponseBytes);
            using var reader = new StreamReader(stream);
            return await ParseSseResponseAsync(reader, ct);
        }

        var bodyPreview = await HttpContentReader.ReadPreviewAsync(response.Content, 500, ct);

        throw new NotSupportedException(
            $"Unsupported MCP response. " +
            $"HTTP Status: {(int)response.StatusCode}; " +
            $"Content-Type: {contentType}; " +
            $"Final URL: {response.RequestMessage?.RequestUri}; " +
            $"Body: {bodyPreview}");
    }

    public JsonElement ExtractResult(JsonElement envelope)
    {
        if (envelope.TryGetProperty("error", out var error))
            throw new McpDownstreamErrorException("Downstream MCP error: " + error.GetRawText());

        return envelope.GetProperty("result").Clone();
    }

    private static async Task<JsonElement> ParseSseResponseAsync(StreamReader reader, CancellationToken ct)
    {
        var data = new List<string>();

        string? line;
        while ((line = await reader.ReadLineAsync(ct)) != null)
        {
            if (line.StartsWith("data:", StringComparison.Ordinal))
            {
                var value = line[5..];
                if (value.StartsWith(" "))
                    value = value[1..];

                data.Add(value);
                continue;
            }

            if (!string.IsNullOrEmpty(line) || data.Count == 0)
                continue;

            var json = string.Join("\n", data);
            data.Clear();

            using var document = JsonDocument.Parse(json);
            if (document.RootElement.TryGetProperty("result", out _) ||
                document.RootElement.TryGetProperty("error", out _))
                return document.RootElement.Clone();
        }

        if (data.Count > 0)
        {
            using var document = JsonDocument.Parse(string.Join("\n", data));
            if (document.RootElement.TryGetProperty("result", out _) ||
                document.RootElement.TryGetProperty("error", out _))
                return document.RootElement.Clone();
        }

        throw new InvalidOperationException("No JSON-RPC result found in SSE response.");
    }
}

/// <summary>
///     The downstream MCP server answered with an explicit JSON-RPC error.
/// </summary>
public sealed class McpDownstreamErrorException(string message) : InvalidOperationException(message);
