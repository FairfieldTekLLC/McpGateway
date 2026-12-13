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

    public static void Save(string path, IReadOnlyDictionary<string, JsonNode?> updates)
    {
        var root = (File.Exists(path)
            ? JsonNode.Parse(File.ReadAllText(path), null, ReadOptions) as JsonObject
            : null) ?? new JsonObject();

        foreach (var (key, value) in updates)
            SetValue(root, key, value);

        File.WriteAllText(path, root.ToJsonString(WriteOptions));
    }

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
