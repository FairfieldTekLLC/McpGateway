using HQ.MCPGateway.Controllers;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace HQ.MCPGateway.IntegrationTests;

/// <summary>
///     Regression tests for the setup certificate download (audit C-1).
///     The guard depends on machine state, so these tests assert only outcomes that
///     hold whether the wizard is available or hidden: unsafe or non-PFX names must
///     never produce a file result, and the action never returns a PFX.
/// </summary>
public sealed class SetupDownloadAuthorizationTests
{
    [Theory]
    [InlineData("../secret.pfx")]
    [InlineData("sub/dir.pfx")]
    [InlineData("..\\secret.pfx")]
    [InlineData("cert.txt")]
    [InlineData("")]
    [InlineData(" ")]
    public async Task DownloadCertificate_NeverReturnsFile_ForUnsafeOrNonPfxNames(string fileName)
    {
        var controller = CreateController();

        var result = await controller.DownloadCertificate(fileName, "pw", CancellationToken.None);

        Assert.IsType<NotFoundResult>(result);
    }

    [Fact]
    public async Task DownloadCertificate_NeverReturnsFile_ForMissingPfx()
    {
        var controller = CreateController();
        var fileName = $"missing-{Guid.NewGuid():N}.pfx";

        var result = await controller.DownloadCertificate(fileName, "pw", CancellationToken.None);

        Assert.IsType<NotFoundResult>(result);
    }

    private static SetupController CreateController()
    {
        var builder = WebApplication.CreateBuilder();
        return new SetupController(new ConfigurationBuilder().Build(), builder.Environment);
    }
}
