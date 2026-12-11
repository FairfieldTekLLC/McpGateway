using System.Security.Cryptography.X509Certificates;

namespace HQ.MCPGateway.Setup;

/// <summary>
/// Loads certificates whose PFX bytes are stored in the database as base64 text.
/// </summary>
public static class OAuthCertificateLoader
{
    /// <summary>
    /// Maps a file setting key (for example <c>OAuth:SigningCertificateFile</c>) to the
    /// database key that holds its base64 PFX data (<c>OAuth:SigningCertificateData</c>).
    /// </summary>
    public static string DataKey(string fileKey) =>
        fileKey.Replace("CertificateFile", "CertificateData", StringComparison.Ordinal);

    /// <summary>Decodes base64 PFX data and loads it with its password. The certificate must contain a private key.</summary>
    public static X509Certificate2 LoadBase64(string base64Data, string? password, string purpose)
    {
        if (string.IsNullOrWhiteSpace(base64Data))
            throw new InvalidOperationException($"{purpose} certificate is not configured.");

        byte[] bytes;
        try
        {
            bytes = Convert.FromBase64String(base64Data);
        }
        catch (FormatException)
        {
            throw new InvalidOperationException($"{purpose} certificate data is not valid base64.");
        }

        var cert = X509CertificateLoader.LoadPkcs12(
            bytes, password ?? string.Empty, X509KeyStorageFlags.MachineKeySet | X509KeyStorageFlags.EphemeralKeySet);

        if (!cert.HasPrivateKey)
            throw new InvalidOperationException($"{purpose} certificate has no private key.");

        return cert;
    }
}
