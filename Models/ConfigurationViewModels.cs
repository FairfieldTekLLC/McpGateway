namespace HQ.MCPGateway.Models;

/// <summary>
/// Storage locations that the configuration editor can write to.
/// </summary>
public static class ConfigurationSources
{
    /// <summary>Source label for settings stored in the database.</summary>
    public const string Database = "Database";

    /// <summary>Source label for settings stored in the data-folder appsettings.json.</summary>
    public const string File = "appsettings.json";
}

/// <summary>
/// One editable setting. Existing rows keep their key and source; new rows are flagged with <see cref="IsNew"/>.
/// </summary>
public sealed class ConfigurationRow
{
    /// <summary>Gets or sets the colon-separated configuration key.</summary>
    public string Key { get; set; } = string.Empty;

    /// <summary>Gets or sets the setting value as text.</summary>
    public string? Value { get; set; }

    /// <summary>Gets or sets where the setting is stored. Defaults to <see cref="ConfigurationSources.Database"/>.</summary>
    public string Source { get; set; } = ConfigurationSources.Database;

    /// <summary>Gets or sets a value indicating whether the row was added in the current form post.</summary>
    public bool IsNew { get; set; }

    /// <summary>Gets or sets a value indicating whether the setting should be removed on save.</summary>
    public bool Delete { get; set; }
}

/// <summary>
/// Model for the configuration page and the posted form.
/// </summary>
public sealed class ConfigurationPageModel
{
    /// <summary>Gets or sets the editable setting rows.</summary>
    public List<ConfigurationRow> Rows { get; set; } = [];

    /// <summary>Gets or sets a value indicating whether a gateway restart is needed for changes to apply.</summary>
    public bool RestartRequired { get; set; }

    /// <summary>Gets or sets a status message shown after save.</summary>
    public string? Notice { get; set; }

    /// <summary>Gets or sets validation errors to display.</summary>
    public List<string> Errors { get; set; } = [];

    /// <summary>Gets or sets non-blocking warnings to display.</summary>
    public List<string> Warnings { get; set; } = [];

    /// <summary>
    /// Certificate file names (.pfx) available in the gateway data folder, used for certificate dropdowns.
    /// </summary>
    public List<string> CertificateFiles { get; set; } = [];
}
