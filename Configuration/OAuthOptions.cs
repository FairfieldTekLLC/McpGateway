namespace HQ.MCPGateway.Configuration;

public sealed class OAuthOptions
{
    public bool EnableDynamicRegistration { get; set; }
    public string[] AllowedRedirectOrigins { get; set; } = [];
    public string[] ApprovedClientIds { get; set; } = [];

    // Deletes stale dynamic registrations that were never used.
    public int DynamicRegistrationRetentionDays { get; set; } = 30;
    public int DynamicRegistrationCleanupIntervalMinutes { get; set; } = 60;

    // Upper bound on stored dynamic registrations; new registrations are refused once it is reached.
    public int MaxDynamicRegistrations { get; set; } = 1000;

    // .pfx file names, in the gateway data folder (see AppDataPaths.Root).
    public string SigningCertificateFile { get; set; } = string.Empty;
    public string SigningCertificatePassword { get; set; } = string.Empty;

    /// <summary>Base64 PFX data for the signing certificate, loaded from the database.</summary>
    public string SigningCertificateData { get; set; } = string.Empty;

    public string EncryptionCertificateFile { get; set; } = string.Empty;
    public string EncryptionCertificatePassword { get; set; } = string.Empty;

    /// <summary>Base64 PFX data for the encryption certificate, loaded from the database.</summary>
    public string EncryptionCertificateData { get; set; } = string.Empty;
}
