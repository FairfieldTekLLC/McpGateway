using System.Text.Json;
using System.Text.Json.Nodes;

namespace HQ.MCPGateway.Setup;

/// <summary>
/// Writes setup values into the data-folder appsettings.json using colon-separated keys.
/// </summary>
public static class AppSettingsWriter
{
    private static readonly JsonDocumentOptions ReadOptions = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    private static readonly JsonSerializerOptions WriteOptions = new() { WriteIndented = true };

    /// <summary>
    /// Merges the supplied values into the JSON file at <paramref name="path"/>, creating the file when it does not exist.
    /// </summary>
    /// <param name="path">The full path to the appsettings.json file in the gateway data folder.</param>
    /// <param name="updates">Setting values keyed by colon-separated paths such as <c>Gateway:BaseUrl</c>. A <see langword="null"/> value writes a JSON null.</param>
    /// <remarks>
    /// Existing properties not present in <paramref name="updates"/> are preserved. Keys are applied through <see cref="SetValue"/>.
    /// </remarks>
    public static void Save(string path, IReadOnlyDictionary<string, JsonNode?> updates)
    {
        var root = (File.Exists(path)
            ? JsonNode.Parse(File.ReadAllText(path), null, ReadOptions) as JsonObject
            : null) ?? new JsonObject();

        foreach (var (key, value) in updates)
            SetValue(root, key, value);

        File.WriteAllText(path, root.ToJsonString(WriteOptions));
    }

    /// <summary>
    /// Sets a value at a colon-separated path, creating intermediate JSON objects as needed.
    /// </summary>
    /// <param name="root">The root JSON object to modify.</param>
    /// <param name="key">The colon-separated path, for example <c>OAuth:EnableDynamicRegistration</c>.</param>
    /// <param name="value">The JSON node to store at the final path segment.</param>
    /// <remarks>
    /// If an intermediate segment exists but is not an object, it is replaced with a new object.
    /// </remarks>
    private static void SetValue(JsonObject root, string key, JsonNode? value)
    {
        var parts = key.Split(':');
        var current = root;

        for (var i = 0; i < parts.Length - 1; i++)
        {
            if (current[parts[i]] is not JsonObject child)
            {
                child = new JsonObject();
                current[parts[i]] = child;
            }

            current = child;
        }

        current[parts[^1]] = value;
    }
}
