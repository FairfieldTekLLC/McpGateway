using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace HQ.MCPGateway.Setup;

/// <summary>A certificate choice shown in the setup wizard.</summary>
public sealed record SetupOption(string Value, string Label);

/// <summary>
/// Lists and creates certificates for the setup wizard. Created certificates are saved as .pfx files in the gateway data folder.
/// </summary>
public static class SetupCertificates
{
    /// <summary>Lists .pfx files in the gateway data folder as file choices.</summary>
    /// <param name="contentRoot">The folder to search. Only top-level files are included.</param>
    /// <returns>Choices sorted case-insensitively by file name. The list is empty when no .pfx files exist.</returns>
    public static List<SetupOption> ListPfxFiles(string contentRoot)
    {
        return Directory.EnumerateFiles(contentRoot, "*.pfx", SearchOption.TopDirectoryOnly)
            .Select(Path.GetFileName)
            .OfType<string>()
            .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
            .Select(name => new SetupOption(name, name))
            .ToList();
    }

    /// <summary>
    /// Creates a self-signed certificate, saves it as a .pfx in the gateway data folder, and returns the file name.
    /// </summary>
    /// <param name="contentRoot">The folder where the .pfx file is written.</param>
    /// <param name="subjectName">The common name for the certificate. Non-alphanumeric characters are removed from the file name only.</param>
    /// <param name="password">The password that protects the exported PFX.</param>
    /// <param name="expiresOn">The last day the certificate is valid. Must be at least one day after the current date.</param>
    /// <returns>The file name of the created .pfx, including a UTC timestamp suffix.</returns>
    /// <exception cref="InvalidOperationException">Thrown when <paramref name="expiresOn"/> is less than one day in the future.</exception>
    /// <remarks>
    /// The certificate uses a 2048-bit RSA key, SHA-256, and digital signature and key encipherment usages. It is not a CA certificate.
    /// </remarks>
    /// <seealso cref="ListPfxFiles"/>
    public static string CreateSelfSignedPfx(string contentRoot, string subjectName, string password, DateOnly expiresOn)
    {
        var safeName = string.Concat(subjectName.Where(c => char.IsLetterOrDigit(c) || c is '-' or '_'));
        if (string.IsNullOrWhiteSpace(safeName)) safeName = "gateway-cert";

        using var rsa = RSA.Create(2048);
        var distinguishedName = new X500DistinguishedNameBuilder();
        distinguishedName.AddCommonName(subjectName.Trim());
        var request = new CertificateRequest(distinguishedName.Build(), rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(
            X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, false));

        var notBefore = DateTimeOffset.UtcNow.AddDays(-1);
        var notAfter = new DateTimeOffset(expiresOn.ToDateTime(new TimeOnly(23, 59, 59), DateTimeKind.Utc));
        if (notAfter <= notBefore.AddDays(1))
            throw new InvalidOperationException("The expiration date must be at least one day in the future.");
        using var cert = request.CreateSelfSigned(notBefore, notAfter);
        var pfxBytes = cert.Export(X509ContentType.Pfx, password);

        var fileName = $"{safeName}-{DateTime.UtcNow:yyyyMMddHHmmss}.pfx";
        File.WriteAllBytes(Path.Combine(contentRoot, fileName), pfxBytes);
        return fileName;
    }
}
