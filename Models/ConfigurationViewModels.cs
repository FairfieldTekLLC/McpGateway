namespace HQ.MCPGateway.Models;

/// <summary>
/// Storage locations that the configuration editor can write to.
/// </summary>
public static class ConfigurationSources
{
    public const string Database = "Database";
    public const string File = "appsettings.json";
}

/// <summary>
/// One editable setting. Existing rows keep their key and source; new rows are flagged with <see cref="IsNew"/>.
/// </summary>
public sealed class ConfigurationRow
{
    public string Key { get; set; } = string.Empty;

    public string? Value { get; set; }

    public string Source { get; set; } = ConfigurationSources.Database;

    public bool IsNew { get; set; }

    public bool Delete { get; set; }
}

/// <summary>
/// Model for the configuration page and the posted form.
/// </summary>
public sealed class ConfigurationPageModel
{
    public List<ConfigurationRow> Rows { get; set; } = [];

    public bool RestartRequired { get; set; }

    public string? Notice { get; set; }

    public List<string> Errors { get; set; } = [];

    public List<string> Warnings { get; set; } = [];

    /// <summary>
    /// Certificate file names (.pfx) available in the gateway data folder, used for certificate dropdowns.
    /// </summary>
    public List<string> CertificateFiles { get; set; } = [];
}
