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
    /// <param name="fileKey">The file setting key, for example <c>OAuth:SigningCertificateFile</c>.</param>
    /// <returns>The data key, for example <c>OAuth:SigningCertificateData</c>. Keys without <c>CertificateFile</c> are returned unchanged.</returns>
    public static string DataKey(string fileKey) =>
        fileKey.Replace("CertificateFile", "CertificateData", StringComparison.Ordinal);

    /// <summary>Decodes base64 PFX data and loads it with its password. The certificate must contain a private key.</summary>
    /// <param name="base64Data">The base64-encoded PKCS#12 (.pfx) bytes.</param>
    /// <param name="password">The PFX password, or <see langword="null"/> for an unprotected file.</param>
    /// <param name="purpose">A label for the certificate's role, such as <c>Signing</c>, <c>Encryption</c>, or <c>Client</c>. Used in error messages.</param>
    /// <returns>The loaded certificate. The caller owns and must dispose it.</returns>
    /// <exception cref="InvalidOperationException">Thrown when the data is empty, not valid base64, or has no private key.</exception>
    /// <exception cref="System.Security.Cryptography.CryptographicException">Thrown when the password is wrong or the PFX is malformed.</exception>
    /// <seealso cref="DataKey"/>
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
