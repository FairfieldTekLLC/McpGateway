using System.Security.Cryptography;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using HQ.MCPGateway.Data;

namespace HQ.MCPGateway.Setup;

/// <summary>
/// Validates gateway settings beyond simple presence: formats, certificates, files, and database connectivity.
/// </summary>
public static class SetupValidator
{
    /// <summary>
    /// Configuration keys whose values must be absolute http or https URLs when provided.
    /// </summary>
    private static readonly string[] UrlKeys =
    [
        "AzureAd:Instance",
        "Gateway:BaseUrl",
        "Gateway:McpResource",
        "Gateway:OAuthRegistrationEndpoint"
    ];


    /// <summary>
    /// Returns a map of setting key to problem description. An empty map means the settings are valid.
    /// </summary>
    /// <param name="getValue">Returns the current value for a configuration key, or <see langword="null"/> when unset.</param>
    /// <param name="contentRoot">The application content root. Reserved for path-relative validation.</param>
    /// <param name="checkDatabase">When <see langword="true"/>, attempts a live connection to the configured database.</param>
    /// <param name="ct">A token used to cancel database connectivity checks.</param>
    /// <returns>A read-only dictionary mapping each invalid setting key to a message. The dictionary is empty when all checks pass.</returns>
    /// <exception cref="OperationCanceledException">Thrown when <paramref name="ct"/> is canceled during a database check.</exception>
    /// <remarks>
    /// Checks run in order: required settings (<see cref="SetupWizard.GetMissingSettings"/>), URL formats, callback path, database provider, SQL Server connection string syntax, OAuth and Entra certificates (via <see cref="OAuthCertificateLoader"/>), and optionally database connectivity.
    /// Connectivity failures are recorded against <c>ConnectionStrings:Gateway</c> rather than thrown.
    /// </remarks>
    public static async Task<IReadOnlyDictionary<string, string>> GetProblemsAsync(
        Func<string, string?> getValue,
        string contentRoot,
        bool checkDatabase,
        CancellationToken ct = default)
    {
        var problems = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var key in SetupWizard.GetMissingSettings(getValue))
        {
            problems[key] = key == "AzureAd:ClientSecret"
                ? "Provide a client secret or a client certificate file."
                : "This setting is required.";
        }

        foreach (var key in UrlKeys)
        {
            var value = getValue(key);
            if (string.IsNullOrWhiteSpace(value)) continue;

            var isValid = Uri.TryCreate(value, UriKind.Absolute, out var uri)
                          && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);

            if (!isValid) problems[key] = "Must be an absolute http or https URL.";
        }

        var callbackPath = getValue("AzureAd:CallbackPath");
        if (!string.IsNullOrWhiteSpace(callbackPath) && !callbackPath.StartsWith('/'))
            problems["AzureAd:CallbackPath"] = "Must start with '/'.";

        var providerValue = getValue("Database:Provider");
        var provider = ParseProvider(providerValue);
        if (!string.IsNullOrWhiteSpace(providerValue) && provider is null)
            problems["Database:Provider"] = "Select a supported database type.";

        var connectionString = getValue("ConnectionStrings:Gateway");
        if (provider == DatabaseProvider.SqlServer && !string.IsNullOrWhiteSpace(connectionString))
        {
            try
            {
                _ = new SqlConnectionStringBuilder(connectionString);
            }
            catch (ArgumentException)
            {
                problems["ConnectionStrings:Gateway"] = "Connection string format is invalid.";
            }
        }

        var certificateSettings = new[]
        {
            (FileKey: "OAuth:SigningCertificateFile", PasswordKey: "OAuth:SigningCertificatePassword", Purpose: "Signing"),
            (FileKey: "OAuth:EncryptionCertificateFile", PasswordKey: "OAuth:EncryptionCertificatePassword", Purpose: "Encryption")
        };

        foreach (var setting in certificateSettings)
        {
            var data = getValue(OAuthCertificateLoader.DataKey(setting.FileKey));
            if (string.IsNullOrWhiteSpace(data))
            {
                problems[setting.FileKey] = "Select or create a .pfx certificate file.";
                continue;
            }

            // Load the certificate to verify the password and that it contains a private key.
            try
            {
                using var certificate = OAuthCertificateLoader.LoadBase64(
                    data, getValue(setting.PasswordKey), setting.Purpose);
            }
            catch (CryptographicException)
            {
                problems[setting.PasswordKey] = "The password is incorrect or the .pfx file is invalid.";
            }
            catch (InvalidOperationException ex)
            {
                problems[setting.FileKey] = ex.Message;
            }
        }

        var clientCertificateData = getValue("AzureAd:ClientCertificateData");
        if (!string.IsNullOrWhiteSpace(clientCertificateData))
        {
            try
            {
                using var certificate = OAuthCertificateLoader.LoadBase64(
                    clientCertificateData, getValue("AzureAd:ClientCertificatePassword"), "Client");
            }
            catch (CryptographicException)
            {
                problems["AzureAd:ClientCertificatePassword"] = "The password is incorrect or the certificate is invalid.";
            }
            catch (InvalidOperationException ex)
            {
                problems["AzureAd:ClientCertificateFile"] = ex.Message;
            }
        }

        if (checkDatabase
            && provider is { } selected
            && !problems.ContainsKey("ConnectionStrings:Gateway")
            && !string.IsNullOrWhiteSpace(connectionString))
        {
            try
            {
                var effectiveConnectionString = selected == DatabaseProvider.SqlServer
                    ? new SqlConnectionStringBuilder(connectionString) { ConnectTimeout = 5 }.ConnectionString
                    : connectionString;

                if (selected == DatabaseProvider.Sqlite)
                {
                    // CanConnectAsync reports false for a SQLite file that does not exist yet.
                    // Opening the connection with ReadWriteCreate creates the file instead.
                    await using var sqlite = new Microsoft.Data.Sqlite.SqliteConnection(effectiveConnectionString);
                    await sqlite.OpenAsync(ct);
                }
                else
                {
                    var options = new DbContextOptionsBuilder<GatewayDb>()
                        .UseDatabaseProvider(selected, effectiveConnectionString)
                        .Options;

                    await using var context = new GatewayDb(options);
                    if (!await context.Database.CanConnectAsync(ct))
                        throw new InvalidOperationException("The database is not reachable.");
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                problems["ConnectionStrings:Gateway"] = $"Could not connect to the database: {ex.Message}";
            }
        }

        return problems;
    }

    /// <summary>
    /// Parses a database provider name, ignoring case.
    /// </summary>
    /// <param name="value">The provider name, such as <c>SqlServer</c> or <c>Sqlite</c>.</param>
    /// <returns>The matching <see cref="DatabaseProvider"/>, or <see langword="null"/> when the value is empty or unsupported.</returns>
    private static DatabaseProvider? ParseProvider(string? value) =>
        Enum.TryParse<DatabaseProvider>(value, ignoreCase: true, out var provider) ? provider : null;
}
