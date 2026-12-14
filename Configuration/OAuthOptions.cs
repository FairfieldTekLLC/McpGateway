namespace HQ.MCPGateway.Configuration;

/// <summary>
/// Bound from the <c>OAuth</c> configuration section. Controls client registration, redirect validation, token lifetimes, and certificate sources.
/// </summary>
public sealed class OAuthOptions
{
    /// <summary>
    /// Gets or sets a value that allows clients to self-register through the dynamic registration endpoint.
    /// </summary>
    public bool EnableDynamicRegistration { get; set; }

    /// <summary>
    /// Gets or sets the origins that redirect URIs may use. Requests with other origins are rejected.
    /// </summary>
    public string[] AllowedRedirectOrigins { get; set; } = [];

    /// <summary>
    /// Gets or sets the client identifiers that are pre-approved and skip the consent screen.
    /// </summary>
    public string[] ApprovedClientIds { get; set; } = [];

    /// <summary>
    /// Gets or sets how many days an unused dynamic registration is kept before it is deleted by <c>DynamicOAuthRegistrationCleanupService</c>.
    /// </summary>
    public int DynamicRegistrationRetentionDays { get; set; } = 30;

    /// <summary>
    /// Gets or sets how often, in minutes, the dynamic registration cleanup runs.
    /// </summary>
    public int DynamicRegistrationCleanupIntervalMinutes { get; set; } = 60;

    /// <summary>
    /// Gets or sets the upper bound on stored dynamic registrations. New registrations are refused once it is reached.
    /// </summary>
    public int MaxDynamicRegistrations { get; set; } = 1000;

    /// <summary>
    /// Gets or sets the signing certificate file name, located in the gateway data folder (see <c>AppDataPaths.Root</c>).
    /// </summary>
    public string SigningCertificateFile { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the password for the signing certificate file.
    /// </summary>
    public string SigningCertificatePassword { get; set; } = string.Empty;

    /// <summary>Base64 PFX data for the signing certificate, loaded from the database.</summary>
    public string SigningCertificateData { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the encryption certificate file name, located in the gateway data folder (see <c>AppDataPaths.Root</c>).
    /// </summary>
    public string EncryptionCertificateFile { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the password for the encryption certificate file.
    /// </summary>
    public string EncryptionCertificatePassword { get; set; } = string.Empty;

    /// <summary>Base64 PFX data for the encryption certificate, loaded from the database.</summary>
    public string EncryptionCertificateData { get; set; } = string.Empty;
}
