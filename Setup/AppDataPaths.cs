namespace HQ.MCPGateway.Setup;

/// <summary>
/// Well-known locations for gateway files that live outside the app root (database and .pfx certificates).
/// </summary>
public static class AppDataPaths
{
    /// <summary>
    /// The gateway data folder: C:\ProgramData\HQ.MCPGateway. The folder is created on first access.
    /// </summary>
    public static string Root
    {
        get
        {
            var path = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                "HQ.MCPGateway");
            Directory.CreateDirectory(path);
            return path;
        }
    }
}
