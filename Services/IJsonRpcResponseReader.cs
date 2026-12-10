using System.Text.Json;

namespace HQ.MCPGateway.Services;

public interface IJsonRpcResponseReader
{
    Task<JsonElement> ParseEnvelopeAsync(HttpResponseMessage response, CancellationToken ct);
    JsonElement ExtractResult(JsonElement envelope);
}
