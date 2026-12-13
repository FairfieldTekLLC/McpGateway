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
