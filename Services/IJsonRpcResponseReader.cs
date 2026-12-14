using System.Text.Json;

namespace HQ.MCPGateway.Services;

/// <summary>
/// Contract for parsing downstream MCP responses and extracting their JSON-RPC results.
/// </summary>
/// <seealso cref="JsonRpcResponseReader"/>
public interface IJsonRpcResponseReader
{
    /// <summary>
    /// Reads an HTTP response and returns its JSON-RPC envelope.
    /// </summary>
    /// <param name="response">The downstream HTTP response.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The JSON-RPC envelope.</returns>
    Task<JsonElement> ParseEnvelopeAsync(HttpResponseMessage response, CancellationToken ct);

    /// <summary>
    /// Extracts the <c>result</c> from a JSON-RPC envelope.
    /// </summary>
    /// <param name="envelope">The JSON-RPC envelope.</param>
    /// <returns>The <c>result</c> element.</returns>
    /// <seealso cref="McpDownstreamErrorException"/>
    JsonElement ExtractResult(JsonElement envelope);
}
