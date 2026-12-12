using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using HQ.MCPGateway.Constants;
using HQ.MCPGateway.Extensions;
using HQ.MCPGateway.Models;
using HQ.MCPGateway.Services;
using HQ.MCPGateway.Setup;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace HQ.MCPGateway.Controllers;

/// <summary>
/// Administrator page for viewing and editing all stored gateway settings.
/// </summary>
[Authorize(Policy = AuthorizationPolicies.GatewayAdmin)]
public sealed class ConfigurationController(
    AppConfigurationService configuration,
    IHostApplicationLifetime lifetime,
    IWebHostEnvironment environment) : Controller
{
    private const int BlankRowCount = 5;

    [HttpGet]
    public async Task<IActionResult> Index(CancellationToken ct)
    {
        var model = new ConfigurationPageModel
        {
            Rows = await configuration.GetRowsAsync(ct),
            CertificateFiles = GetCertificateFiles(),
            RestartRequired = TempData["RestartRequired"] is true,
            Notice = TempData["Notice"] as string,
            Warnings = (TempData["Warnings"] as string)?
                .Split('\n', StringSplitOptions.RemoveEmptyEntries).ToList() ?? []
        };

        // Keep the restart banner until the host actually restarts.
        TempData.Keep("RestartRequired");

        for (var i = 0; i < BlankRowCount; i++)
            model.Rows.Add(new ConfigurationRow { IsNew = true });

        return View(model);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Save([FromForm] ConfigurationPageModel form, CancellationToken ct)
    {
        var errors = AppConfigurationService.ValidateRows(form.Rows);
        if (errors.Count > 0)
        {
            form.Errors = errors;
            form.CertificateFiles = GetCertificateFiles();
            form.RestartRequired = TempData["RestartRequired"] is true;
            TempData.Keep("RestartRequired");
            return View("Index", form);
        }

        var actor = User.ResolveObjectIdOrNull() ?? User.Identity?.Name ?? "unknown";
        var (changedKeys, warnings) = await configuration.SaveAsync(form.Rows, actor, ct);

        if (changedKeys.Count > 0)
            TempData["RestartRequired"] = true;

        TempData["Notice"] = changedKeys.Count == 0
            ? "No changes were made."
            : $"Saved {changedKeys.Count} change(s).";

        if (warnings.Count > 0)
            TempData["Warnings"] = string.Join('\n', warnings);

        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public IActionResult Restart()
    {
        // The host shuts down gracefully. The process supervisor (IIS, Windows service, or the launcher) is expected to start it again.
        lifetime.StopApplication();
        return Content("The gateway is restarting. Reload this page in a few seconds.", "text/plain");
    }

    /// <summary>
    /// Creates a self-signed .pfx in the content root. The caller populates the file and password fields in the form.
    /// </summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public IActionResult CreateCertificate(string fileKey, string subject, string password, string? expiresOn)
    {
        if (!IsCertificateFileKey(fileKey)) return BadRequest("Invalid certificate setting.");

        subject = subject?.Trim() ?? string.Empty;
        if (subject.Length == 0) return BadRequest("Subject name is required.");
        if (string.IsNullOrWhiteSpace(password)) return BadRequest("A password is required for the new .pfx.");

        var expiration = DateOnly.TryParse(expiresOn, out var parsed)
            ? parsed
            : DateOnly.FromDateTime(DateTime.UtcNow.AddYears(5));

        try
        {
            var fileName = SetupCertificates.CreateSelfSignedPfx(environment.ContentRootPath, subject, password, expiration);
            return Json(new { fileName, passwordKey = PasswordKeyFor(fileKey) });
        }
        catch (Exception ex) when (ex is InvalidOperationException or CryptographicException or IOException or UnauthorizedAccessException)
        {
            return BadRequest(ex.Message);
        }
    }

    /// <summary>
    /// Returns the public certificate (.cer) for a stored .pfx. The password is required to open the .pfx.
    /// </summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public IActionResult DownloadCertificate(string fileName, string password)
    {
        if (string.IsNullOrWhiteSpace(fileName) || Path.GetFileName(fileName) != fileName
            || !fileName.EndsWith(".pfx", StringComparison.OrdinalIgnoreCase))
        {
            return BadRequest("Invalid certificate file.");
        }

        var path = Path.Combine(environment.ContentRootPath, fileName);
        if (!System.IO.File.Exists(path)) return NotFound("Certificate file not found.");

        try
        {
            using var cert = X509CertificateLoader.LoadPkcs12(System.IO.File.ReadAllBytes(path), password ?? string.Empty);
            var bytes = cert.Export(X509ContentType.Cert);
            return File(bytes, "application/pkix-cert", Path.ChangeExtension(fileName, ".cer"));
        }
        catch (CryptographicException)
        {
            return BadRequest("The password is incorrect for this certificate.");
        }
    }

    private static bool IsCertificateFileKey(string? key) =>
        key?.EndsWith("CertificateFile", StringComparison.OrdinalIgnoreCase) == true;

    private static string PasswordKeyFor(string fileKey) =>
        fileKey[..^"CertificateFile".Length] + "CertificatePassword";

    private List<string> GetCertificateFiles() =>
        Directory.Exists(environment.ContentRootPath)
            ? Directory.GetFiles(environment.ContentRootPath, "*.pfx")
                .Select(Path.GetFileName)
                .Where(n => n is not null)
                .Select(n => n!)
                .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
                .ToList()
            : [];
}
