using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using HQ.MCPGateway.Setup;
using Xunit;

namespace HQ.MCPGateway.IntegrationTests;

/// <summary>
/// Deterministic success and error coverage for the setup certificate export seam.
/// Each test uses its own temporary folder, so no machine state is read.
/// </summary>
public sealed class SetupCertificateExporterTests : IDisposable
{
    private const string Password = "test-pw";
    private readonly string _root = Path.Combine(Path.GetTempPath(), "hq-cert-tests-" + Guid.NewGuid().ToString("N"));

    public SetupCertificateExporterTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public void Export_ReturnsPublicCertificateOnly_WhenPasswordIsCorrect()
    {
        var pfxName = "gateway.pfx";
        WritePfx(Path.Combine(_root, pfxName));

        var result = SetupCertificateExporter.Export(_root, pfxName, Password);

        Assert.Equal(SetupCertificateExporter.Outcome.Exported, result.Outcome);
        Assert.Equal("gateway.cer", result.FileName);
        Assert.NotNull(result.Content);

        // The exported bytes are a public certificate: no private key.
        using var exported = X509CertificateLoader.LoadCertificate(result.Content!);
        Assert.False(exported.HasPrivateKey);
        Assert.Equal("CN=HQ MCPGateway setup test", exported.Subject);
    }

    [Fact]
    public void Export_ReturnsWrongPassword_WhenPasswordIsIncorrect()
    {
        WritePfx(Path.Combine(_root, "gateway.pfx"));

        var result = SetupCertificateExporter.Export(_root, "gateway.pfx", "wrong");

        Assert.Equal(SetupCertificateExporter.Outcome.WrongPassword, result.Outcome);
        Assert.Null(result.Content);
    }

    [Fact]
    public void Export_ReturnsNotFound_WhenFileIsMissing()
    {
        var result = SetupCertificateExporter.Export(_root, "missing.pfx", Password);

        Assert.Equal(SetupCertificateExporter.Outcome.NotFound, result.Outcome);
        Assert.Null(result.Content);
    }

    [Theory]
    [InlineData("../gateway.pfx")]
    [InlineData("sub/gateway.pfx")]
    [InlineData("gateway.txt")]
    [InlineData("")]
    public void Export_ReturnsNotFound_ForUnsafeOrNonPfxNames(string fileName)
    {
        WritePfx(Path.Combine(_root, "gateway.pfx"));

        var result = SetupCertificateExporter.Export(_root, fileName, Password);

        Assert.Equal(SetupCertificateExporter.Outcome.NotFound, result.Outcome);
        Assert.Null(result.Content);
    }

    private static void WritePfx(string path)
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=HQ MCPGateway setup test", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var cert = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        File.WriteAllBytes(path, cert.Export(X509ContentType.Pfx, Password));
    }
}
