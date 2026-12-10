namespace HQ.MCPGateway.Configuration;

public sealed class OAuthOptions
{
    public bool EnableDynamicRegistration { get; set; }
    public string[] AllowedRedirectOrigins { get; set; } = [];
    public string[] ApprovedClientIds { get; set; } = [];

    // Deletes stale dynamic registrations that were never used.
    public int DynamicRegistrationRetentionDays { get; set; } = 30;
    public int DynamicRegistrationCleanupIntervalMinutes { get; set; } = 60;

    public string SigningCertificateThumbprint { get; set; } = string.Empty;
    public string EncryptionCertificateThumbprint { get; set; } = string.Empty;
}
