using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Configuration;

namespace HQ.MCPGateway.Setup;

/// <summary>
/// Tracks whether first-run setup has finished, using the <c>ConfigComplete</c> flag in the data-folder appsettings.json.
/// </summary>
/// <remarks>
/// Once the flag is <see langword="true"/>, the setup wizard stays closed no matter what the settings validator or the
/// database reports. Without this, a temporary database outage made the anonymous wizard reachable again and let a
/// caller overwrite the connection string and certificates. To run the wizard again, an operator must set the flag to
/// <see langword="false"/> (or remove it) in the data-folder appsettings.json.
/// </remarks>
public static class SetupState
{
    /// <summary>The configuration key that marks setup as finished.</summary>
    public const string ConfigCompleteKey = "ConfigComplete";

    private static readonly JsonDocumentOptions ReadOptions = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    /// <summary>
    /// Determines whether setup is complete, using the supplied configuration and the data-folder settings file.
    /// </summary>
    /// <param name="configuration">Configuration to check. Any provider (file, environment variable) may set the flag.</param>
    /// <returns><see langword="true"/> when either source says setup is complete.</returns>
    public static bool IsComplete(IConfiguration configuration) =>
        IsComplete(configuration, AppDataPaths.SettingsFile);

    /// <inheritdoc cref="IsComplete(IConfiguration)"/>
    /// <param name="configuration">Configuration to check.</param>
    /// <param name="settingsPath">Path of the settings file to read fresh from disk.</param>
    public static bool IsComplete(IConfiguration configuration, string settingsPath) =>
        configuration.GetValue<bool>(ConfigCompleteKey) || IsCompleteOnDisk(settingsPath);

    /// <summary>
    /// Reads the flag straight from the settings file, so a flag written after the host was built is still honored.
    /// </summary>
    /// <param name="settingsPath">Path of the settings file.</param>
    /// <returns>
    /// <see langword="true"/> when the file sets <c>ConfigComplete</c> to <see langword="true"/>. A missing or
    /// unparsable file returns <see langword="false"/>. A file that exists but cannot be read returns
    /// <see langword="true"/>, so the wizard fails closed.
    /// </returns>
    public static bool IsCompleteOnDisk(string settingsPath)
    {
        try
        {
            if (!File.Exists(settingsPath))
                return false;

            var root = JsonNode.Parse(File.ReadAllText(settingsPath), null, ReadOptions) as JsonObject;
            return root?[ConfigCompleteKey] is JsonValue value
                   && value.TryGetValue(out bool complete)
                   && complete;
        }
        catch (JsonException)
        {
            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    /// <summary>
    /// Writes <c>ConfigComplete: true</c> to the settings file, keeping every other setting.
    /// </summary>
    /// <param name="settingsPath">Path of the data-folder appsettings.json.</param>
    /// <exception cref="IOException">The file could not be written.</exception>
    /// <exception cref="UnauthorizedAccessException">The process has no write permission.</exception>
    public static void MarkComplete(string settingsPath) =>
        AppSettingsWriter.Save(
            settingsPath,
            new Dictionary<string, JsonNode?> { [ConfigCompleteKey] = JsonValue.Create(true) });
}
