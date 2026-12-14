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
/// Administrator MVC controller for viewing and editing all stored gateway settings.
/// </summary>
/// <remarks>
/// Access is restricted by <see cref="AuthorizationPolicies.GatewayAdmin"/>. Reads and writes are delegated to
/// <see cref="AppConfigurationService"/>. Certificate operations use <see cref="SetupCertificates"/> and
/// <see cref="AppDataPaths"/>. Restart requests stop the host via <see cref="IHostApplicationLifetime"/>.
/// Views are rendered from <c>Views/Configuration/Index.cshtml</c> using <see cref="ConfigurationPageModel"/>.
/// </remarks>
/// <param name="configuration">Service that loads, validates, and persists configuration rows.</param>
/// <param name="lifetime">Host lifetime used to trigger a graceful shutdown when a restart is requested.</param>
/// <param name="environment">Hosting environment (injected for diagnostics and view decisions).</param>
[Authorize(Policy = AuthorizationPolicies.GatewayAdmin)]
public sealed class ConfigurationController(
    AppConfigurationService configuration,
    IHostApplicationLifetime lifetime,
    IWebHostEnvironment environment) : Controller
{
    /// <summary>
    /// Number of empty rows appended to the grid so administrators can add new settings.
    /// </summary>
    private const int BlankRowCount = 5;

    /// <summary>
    /// Handles <c>GET</c> requests for the configuration page. Loads all stored rows, appends
    /// <see cref="BlankRowCount"/> blank rows, and populates restart and notice banners from <see cref="TempData"/>.
    /// </summary>
    /// <param name="ct">Cancellation token for the database read.</param>
    /// <returns>The populated <c>Index</c> view.</returns>
    /// <seealso cref="Save"/>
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

    /// <summary>
    /// Handles <c>POST</c> submissions from the configuration form. Validates the rows with
    /// <see cref="AppConfigurationService.ValidateRows"/>, persists changes through
    /// <see cref="AppConfigurationService.SaveAsync"/>, and redirects back to <see cref="Index"/>.
    /// </summary>
    /// <param name="form">The submitted form model containing the configuration rows.</param>
    /// <param name="ct">Cancellation token for the save operation.</param>
    /// <returns>
    /// The <c>Index</c> view with validation errors when the input is invalid; otherwise a redirect to <see cref="Index"/>.
    /// </returns>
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

    /// <summary>
    /// Requests a graceful shutdown of the host so the process supervisor can start it again.
    /// </summary>
    /// <returns>A plain-text message asking the user to reload the page shortly.</returns>
    /// <seealso cref="IHostApplicationLifetime.StopApplication"/>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public IActionResult Restart()
    {
        // The host shuts down gracefully. The process supervisor (IIS, Windows service, or the launcher) is expected to start it again.
        lifetime.StopApplication();
        return Content("The gateway is restarting. Reload this page in a few seconds.", "text/plain");
    }

    /// <summary>
    /// Creates a self-signed .pfx in the gateway data folder. The caller populates the file and password fields in the form.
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
            var fileName = SetupCertificates.CreateSelfSignedPfx(AppDataPaths.Root, subject, password, expiration);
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

        var path = Path.Combine(AppDataPaths.Root, fileName);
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

    /// <summary>
    /// Determines whether a configuration key refers to a certificate file setting.
    /// </summary>
    /// <param name="key">The configuration key to test.</param>
    /// <returns><c>true</c> when the key ends with <c>CertificateFile</c>; otherwise <c>false</c>.</returns>
    private static bool IsCertificateFileKey(string? key) =>
        key?.EndsWith("CertificateFile", StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>
    /// Derives the companion password setting key from a certificate file key by replacing the
    /// <c>CertificateFile</c> suffix with <c>CertificatePassword</c>.
    /// </summary>
    /// <param name="fileKey">A key ending in <c>CertificateFile</c>.</param>
    /// <returns>The matching <c>CertificatePassword</c> key.</returns>
    /// <seealso cref="IsCertificateFileKey"/>
    private static string PasswordKeyFor(string fileKey) =>
        fileKey[..^"CertificateFile".Length] + "CertificatePassword";

    /// <summary>
    /// Lists the <c>.pfx</c> certificate files in <see cref="AppDataPaths.Root"/>, sorted case-insensitively.
    /// </summary>
    /// <returns>File names only (no directory), or an empty list when the folder does not exist.</returns>
    private List<string> GetCertificateFiles() =>
        Directory.Exists(AppDataPaths.Root)
            ? Directory.GetFiles(AppDataPaths.Root, "*.pfx")
                .Select(Path.GetFileName)
                .Where(n => n is not null)
                .Select(n => n!)
                .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
                .ToList()
            : [];
}
