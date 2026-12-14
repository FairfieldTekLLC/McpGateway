using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace HQ.MCPGateway.Setup;

/// <summary>
/// Exports the public (.cer) part of a .pfx certificate stored in a data folder.
/// The data folder is a parameter so the logic can be tested without touching machine state.
/// The private key is never returned.
/// </summary>
public static class SetupCertificateExporter
{
    public enum Outcome
    {
        /// <summary>The file name is unsafe, not a .pfx, or the file does not exist.</summary>
        NotFound,

        /// <summary>The PFX exists but the password is wrong or the file is unreadable as PKCS#12.</summary>
        WrongPassword,

        /// <summary>The public certificate was exported.</summary>
        Exported
    }

    /// <param name="Outcome">The result of the export attempt.</param>
    /// <param name="Content">DER-encoded public certificate when <see cref="Outcome"/> is Exported; otherwise null.</param>
    /// <param name="FileName">Suggested download name (for example, "cert.cer") when exported; otherwise null.</param>
    public sealed record ExportResult(Outcome Outcome, byte[]? Content, string? FileName);

    /// <summary>
    /// Exports the public certificate of <paramref name="fileName"/> from <paramref name="dataRoot"/>.
    /// Only plain .pfx file names are accepted.
    /// </summary>
    public static ExportResult Export(string dataRoot, string fileName, string? password)
    {
        if (string.IsNullOrWhiteSpace(fileName) || fileName != Path.GetFileName(fileName)
            || !fileName.EndsWith(".pfx", StringComparison.OrdinalIgnoreCase))
            return new ExportResult(Outcome.NotFound, null, null);

        var path = Path.Combine(dataRoot, fileName);
        if (!File.Exists(path)) return new ExportResult(Outcome.NotFound, null, null);

        try
        {
            using var certificate = X509CertificateLoader.LoadPkcs12FromFile(
                path, password ?? string.Empty, X509KeyStorageFlags.EphemeralKeySet);
            var cerName = Path.GetFileNameWithoutExtension(fileName) + ".cer";
            return new ExportResult(Outcome.Exported, certificate.Export(X509ContentType.Cert), cerName);
        }
        catch (CryptographicException)
        {
            return new ExportResult(Outcome.WrongPassword, null, null);
        }
    }
}
