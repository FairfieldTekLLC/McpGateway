using System.Text.Json;

namespace HQ.MCPGateway.Services;

/// <summary>
/// Parses downstream MCP HTTP responses (JSON or Server-Sent Events) into JSON-RPC envelopes
/// and extracts their <c>result</c> payloads.
/// </summary>
/// <remarks>
/// Response bodies are capped at <see cref="MaxResponseBytes"/> through <see cref="BoundedReadStream"/>.
/// Implements <see cref="IJsonRpcResponseReader"/>.
/// </remarks>
public sealed class JsonRpcResponseReader : IJsonRpcResponseReader
{
    /// <summary>
    /// Upper bound on downstream response bodies (4 MB). Prevents unbounded allocations.
    /// </summary>
    private const long MaxResponseBytes = 4 * 1024 * 1024;

    /// <summary>
    /// Reads an HTTP response and returns its JSON-RPC envelope.
    /// Supports <c>application/json</c> and <c>text/event-stream</c> content types.
    /// </summary>
    /// <param name="response">The downstream HTTP response.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The cloned JSON-RPC envelope root element.</returns>
    /// <exception cref="NotSupportedException">Thrown when the content type is neither JSON nor SSE. The message includes a body preview.</exception>
    /// <seealso cref="ParseSseResponseAsync"/>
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

    /// <summary>
    /// Returns the <c>result</c> property of a JSON-RPC envelope.
    /// </summary>
    /// <param name="envelope">The JSON-RPC envelope.</param>
    /// <returns>A cloned copy of the <c>result</c> element.</returns>
    /// <exception cref="McpDownstreamErrorException">Thrown when the envelope contains an <c>error</c> property.</exception>
    public JsonElement ExtractResult(JsonElement envelope)
    {
        if (envelope.TryGetProperty("error", out var error))
            throw new McpDownstreamErrorException("Downstream MCP error: " + error.GetRawText());

        return envelope.GetProperty("result").Clone();
    }

    /// <summary>
    /// Reads SSE <c>data:</c> lines until a complete JSON-RPC message containing <c>result</c> or <c>error</c> is found.
    /// </summary>
    /// <param name="reader">The text reader over the SSE stream.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The cloned JSON-RPC message.</returns>
    /// <exception cref="InvalidOperationException">Thrown when no JSON-RPC result is found.</exception>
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
/// Thrown when the downstream MCP server answers with an explicit JSON-RPC error.
/// </summary>
/// <param name="message">The error message.</param>
/// <seealso cref="JsonRpcResponseReader.ExtractResult"/>
public sealed class McpDownstreamErrorException(string message) : InvalidOperationException(message);
