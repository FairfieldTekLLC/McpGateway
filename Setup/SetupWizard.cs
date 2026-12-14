using Microsoft.Extensions.Configuration;

namespace HQ.MCPGateway.Setup;

/// <summary>
/// Identifies the input control rendered for a <see cref="SetupField"/> in the setup wizard.
/// </summary>
public enum SetupFieldKind
{
    Text,
    Secret,
    Multiline,
    Checkbox,
    CertificateFile,
    Select
}

/// <summary>
/// Describes a single setting collected by the setup wizard.
/// </summary>
/// <param name="Key">The colon-separated configuration key the value is saved under, for example <c>AzureAd:ClientId</c>.</param>
/// <param name="Label">The label displayed next to the input.</param>
/// <param name="Kind">The control type used to edit the value.</param>
/// <param name="Required">Whether the value must be provided before the gateway can start.</param>
/// <param name="Help">Help text shown beneath the input.</param>
/// <param name="Placeholder">Optional placeholder text shown when the input is empty.</param>
/// <param name="DefaultValue">Optional value pre-filled when no setting exists yet.</param>
public sealed record SetupField(string Key, string Label, SetupFieldKind Kind, bool Required, string Help, string? Placeholder = null, string? DefaultValue = null);

/// <summary>
/// Groups related <see cref="SetupField"/> entries into a single page of the setup wizard.
/// </summary>
/// <param name="Title">The heading displayed for the step.</param>
/// <param name="Intro">Introductory text describing the step.</param>
/// <param name="Fields">The fields collected on this step, in display order.</param>
public sealed record SetupStep(string Title, string Intro, IReadOnlyList<SetupField> Fields);

/// <summary>
/// Defines the first-run setup wizard and the settings it must populate.
/// </summary>
public static class SetupWizard
{
    /// <summary>
    /// The ordered wizard pages: Database, Microsoft Entra ID, OAuth, and Gateway.
    /// </summary>
    /// <remarks>
    /// <see cref="GetMissingSettings"/> and <see cref="SetupValidator"/> derive their required-field checks from this list.
    /// </remarks>
    public static readonly IReadOnlyList<SetupStep> Steps =
    [
        new SetupStep(
            "Database",
            "Database type and connection used by the gateway. Migrations run automatically at startup.",
            [
                new SetupField(
                    "Database:Provider",
                    "Database type",
                    SetupFieldKind.Select,
                    true,
                    "Choose SQL Server or SQLite. Saved to appsettings.json in the gateway data folder because it is needed before the database is opened."),
                new SetupField(
                    "ConnectionStrings:Gateway",
                    "Gateway connection string",
                    SetupFieldKind.Text,
                    true,
                    "Connection string for the selected database type. Edit the value shown, including credentials if used. For SQLite, leave blank to use HQ.MCPGateway.db in the app data folder (C:\\ProgramData\\HQ.MCPGateway on Windows, /var/lib/HQ.MCPGateway on Linux, or the HQ_MCPGATEWAY_DATA_PATH folder).",
                    "Server=localhost;Database=HQ.MCPGateway;Trusted_Connection=True;TrustServerCertificate=True;")
            ]),

        new SetupStep(
            "Microsoft Entra ID",
            "App registration used for interactive sign-in and delegated token acquisition.",
            [
                new SetupField("AzureAd:Instance", "Authority URL", SetupFieldKind.Text, true,
                    "For example https://login.microsoftonline.com/",
                    DefaultValue: "https://login.microsoftonline.com/"),
                new SetupField("AzureAd:TenantId", "Tenant ID", SetupFieldKind.Text, true,
                    "Microsoft Entra tenant ID."),
                new SetupField("AzureAd:ClientId", "Client ID", SetupFieldKind.Text, true,
                    "Application (client) ID of the gateway app registration."),
                new SetupField("AzureAd:CallbackPath", "Callback path", SetupFieldKind.Text, true,
                    "Usually /signin-oidc.",
                    DefaultValue: "/signin-oidc"),
                new SetupField("AzureAd:Audience", "Audience", SetupFieldKind.Text, false,
                    "Application ID URI accepted as the token audience (optional)."),
                new SetupField("AzureAd:ClientSecret", "Client secret", SetupFieldKind.Secret, false,
                    "Required unless a client certificate file is provided. Leave blank to keep the existing value."),
                new SetupField("AzureAd:ClientCertificateFile", "Client certificate file", SetupFieldKind.CertificateFile, false,
                    "Select a .pfx in the app data folder (C:\\ProgramData\\HQ.MCPGateway on Windows, /var/lib/HQ.MCPGateway on Linux, or the HQ_MCPGATEWAY_DATA_PATH folder), or create one (saved there). Preferred over the secret when present."),
                new SetupField("AzureAd:ClientCertificatePassword", "Client certificate password", SetupFieldKind.Secret, false,
                    "Password for the certificate, if any. Leave blank to keep the existing value."),
                new SetupField("AzureAd:GraphUserReadScope", "Graph user read scope", SetupFieldKind.Text, true,
                    "For example https://graph.microsoft.com/User.ReadBasic.All",
                    DefaultValue: "https://graph.microsoft.com/User.ReadBasic.All")
            ]),

        new SetupStep(
            "OAuth",
            "Certificates and client settings for the gateway's OAuth authorization server.",
            [
                new SetupField("OAuth:EnableDynamicRegistration", "Enable dynamic client registration",
                    SetupFieldKind.Checkbox, false,
                    "Allow OAuth clients to register themselves with the gateway."),
                new SetupField("OAuth:AllowedRedirectOrigins", "Allowed redirect origins",
                    SetupFieldKind.Multiline, false,
                    "One origin per line, for example https://client.example.com"),
                new SetupField("OAuth:ApprovedClientIds", "Approved client IDs",
                    SetupFieldKind.Multiline, false,
                    "One client ID per line."),
                new SetupField("OAuth:SigningCertificateFile", "Signing certificate file",
                    SetupFieldKind.CertificateFile, true,
                    "Select a .pfx in the app data folder, or create one. Used to sign tokens."),
                new SetupField("OAuth:SigningCertificatePassword", "Signing certificate password",
                    SetupFieldKind.Secret, true,
                    "Password for the signing .pfx."),
                new SetupField("OAuth:EncryptionCertificateFile", "Encryption certificate file",
                    SetupFieldKind.CertificateFile, true,
                    "Select a .pfx in the app data folder, or create one. Encrypts OAuth tokens and the Data Protection key ring."),
                new SetupField("OAuth:EncryptionCertificatePassword", "Encryption certificate password",
                    SetupFieldKind.Secret, true,
                    "Password for the encryption .pfx.")
            ]),

        new SetupStep(
            "Gateway",
            "Public endpoints for the gateway.",
            [
                new SetupField("Gateway:BaseUrl", "Public base URL", SetupFieldKind.Text, true,
                    "For example https://gateway.example.com"),
                new SetupField("Gateway:McpResource", "MCP resource URL", SetupFieldKind.Text, true,
                    "Public URL of the gateway MCP endpoint, for example https://gateway.example.com/mcp"),
                new SetupField("Gateway:OAuthRegistrationEndpoint", "OAuth registration endpoint", SetupFieldKind.Text, true,
                    "Public URL for OAuth client registration, for example https://gateway.example.com/oauth/register",
                    "https://gateway.example.com/oauth/register")
            ])
    ];

    /// <summary>
    /// Returns the keys of required settings that are missing or empty.
    /// </summary>
    /// <param name="getValue">A delegate that returns the current value for a configuration key, or <see langword="null"/> when unset.</param>
    /// <returns>A list of missing setting keys. The list is empty when all required settings are present.</returns>
    /// <remarks>
    /// Certificate file fields are checked against their data key via <see cref="OAuthCertificateLoader.DataKey"/>.
    /// Entra requires either <c>AzureAd:ClientSecret</c> or <c>AzureAd:ClientCertificateData</c>.
    /// </remarks>
    public static IReadOnlyList<string> GetMissingSettings(Func<string, string?> getValue)
    {
        var missing = Steps
            .SelectMany(step => step.Fields)
            .Where(field => field.Required && string.IsNullOrWhiteSpace(getValue(
                field.Kind == SetupFieldKind.CertificateFile ? OAuthCertificateLoader.DataKey(field.Key) : field.Key)))
            .Select(field => field.Key)
            .ToList();

        // Entra needs either a client secret or a client certificate.
        if (string.IsNullOrWhiteSpace(getValue("AzureAd:ClientSecret"))
            && string.IsNullOrWhiteSpace(getValue("AzureAd:ClientCertificateData")))
        {
            missing.Add("AzureAd:ClientSecret");
        }

        return missing;
    }

    /// <summary>
    /// Determines whether the setup wizard must run because required settings are absent.
    /// </summary>
    /// <param name="configuration">The configuration to inspect.</param>
    /// <returns><see langword="true"/> when at least one required setting is missing; otherwise <see langword="false"/>.</returns>
    /// <seealso cref="GetMissingSettings"/>
    public static bool IsSetupRequired(IConfiguration configuration) =>
        GetMissingSettings(key => configuration[key]).Count > 0;
}
