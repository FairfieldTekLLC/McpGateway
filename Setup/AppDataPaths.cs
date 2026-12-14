namespace HQ.MCPGateway.Setup;

/// <summary>
/// Well-known locations for gateway files that live outside the app root (database, .pfx certificates, diagnostics).
/// </summary>
public static class AppDataPaths
{
    /// <summary>Environment variable that overrides the gateway data folder.</summary>
    public const string EnvironmentVariableName = "HQ_MCPGATEWAY_DATA_PATH";

    /// <summary>
    /// The folder name appended to the platform data location.
    /// </summary>
    private const string FolderName = "HQ.MCPGateway";

    /// <summary>
    /// Lazily resolved data folder path. Resolved once, on first access, by <see cref="ResolveRoot"/>.
    /// </summary>
    private static readonly Lazy<string> RootPath = new(ResolveRoot);

    /// <summary>
    /// The gateway data folder. Resolution order:
    /// 1. The <c>HQ_MCPGATEWAY_DATA_PATH</c> environment variable.
    /// 2. Windows: C:\ProgramData\HQ.MCPGateway. Linux: /var/lib/HQ.MCPGateway. macOS: the common application data folder.
    /// If the default cannot be created (for example, no permission), falls back to the per-user local application data folder.
    /// The folder is created on first access.
    /// </summary>
    public static string Root => RootPath.Value;

    /// <summary>Full path of a file in the data folder.</summary>
    public static string GetFilePath(string fileName) => Path.Combine(Root, fileName);

    /// <summary>
    /// The writable settings file (connection string, database provider and other file-based overrides).
    /// It is layered on top of the read-only appsettings.json that ships with the app.
    /// </summary>
    public static string SettingsFile => GetFilePath("appsettings.json");

    /// <summary>
    /// Determines and creates the gateway data folder according to the resolution order documented on <see cref="Root"/>.
    /// </summary>
    /// <returns>The full path of the data folder that exists after this call.</returns>
    /// <exception cref="IOException">Thrown when the fallback folder cannot be created.</exception>
    /// <remarks>
    /// The environment variable path is used as-is, with the directory created if needed. Permission failures on the default location fall back to the per-user local application data folder.
    /// </remarks>
    private static string ResolveRoot()
    {
        var configured = Environment.GetEnvironmentVariable(EnvironmentVariableName);
        if (!string.IsNullOrWhiteSpace(configured))
        {
            var full = Path.GetFullPath(configured.Trim());
            Directory.CreateDirectory(full);
            return full;
        }

        var defaultPath = OperatingSystem.IsLinux()
            ? Path.Combine("/var/lib", FolderName)
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), FolderName);

        try
        {
            Directory.CreateDirectory(defaultPath);
            return defaultPath;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            var fallback = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                FolderName);
            Directory.CreateDirectory(fallback);
            return fallback;
        }
    }
}
