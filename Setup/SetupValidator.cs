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

    private static DatabaseProvider? ParseProvider(string? value) =>
        Enum.TryParse<DatabaseProvider>(value, ignoreCase: true, out var provider) ? provider : null;
}
