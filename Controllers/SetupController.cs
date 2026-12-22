using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json.Nodes;
using HQ.MCPGateway.Configuration;
using HQ.MCPGateway.Data;
using HQ.MCPGateway.Models;
using HQ.MCPGateway.Setup;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace HQ.MCPGateway.Controllers;

/// <summary>
/// Setup wizard. Available only while gateway settings are missing or invalid.
/// </summary>
[AllowAnonymous]
[Route("setup")]
public sealed class SetupController(IConfiguration configuration, IWebHostEnvironment environment) : Controller
{
    private static string SettingsPath => AppDataPaths.SettingsFile;

    [HttpGet("")]
    public async Task<IActionResult> Index(CancellationToken ct)
    {
        if (await GuardSetupAvailableAsync(ct) is { } blocked) return blocked;

        var problems = await GetProblemsAsync(await ReadSettingsAsync(ct), ct);
        var index = SetupWizard.Steps.ToList().FindIndex(s => s.Fields.Any(f => problems.ContainsKey(f.Key)));

        return Redirect($"/setup/step/{(index >= 0 ? index + 1 : 1)}");
    }

    [HttpGet("step/{step:int}")]
    public async Task<IActionResult> Step(int step, CancellationToken ct)
    {
        if (await GuardSetupAvailableAsync(ct) is { } blocked) return blocked;
        if (!TryGetStep(step, out var definition)) return NotFound();

        var settings = await ReadSettingsAsync(ct);
        var problems = await GetProblemsAsync(settings, ct);
        var model = NewModel(step, definition);

        foreach (var field in definition.Fields)
        {
            // Secrets are never sent back to the browser.
            if (field.Kind != SetupFieldKind.Secret)
            {
                model.Values[field.Key] = field.Kind == SetupFieldKind.Multiline
                    ? string.Join(Environment.NewLine, settings.GetSection(field.Key).Get<string[]>() ?? [])
                    : settings[field.Key] is { Length: > 0 } saved ? saved : field.DefaultValue ?? string.Empty;
            }

            if (problems.TryGetValue(field.Key, out var problem))
                model.Errors.Add($"{field.Label}: {problem}");
        }

        PopulateOptions(model, definition);
        return View("Step", model);
    }

    [HttpPost("certificate/download/{fileName}")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> DownloadCertificate(string fileName, string? password, CancellationToken ct)
    {
        if (await GuardSetupAvailableAsync(ct) is { } blocked) return blocked;

        // Only the public certificate (.cer) is ever exported. The full PFX, including the
        // private key, is never sent to the browser. Entra ID needs only the public part.
        var result = SetupCertificateExporter.Export(AppDataPaths.Root, fileName, password);
        return result.Outcome switch
        {
            SetupCertificateExporter.Outcome.Exported =>
                File(result.Content!, "application/pkix-cert", result.FileName!),
            SetupCertificateExporter.Outcome.WrongPassword =>
                BadRequest("The password is incorrect for this certificate."),
            _ => NotFound()
        };
    }

    [HttpPost("certificate/pfx")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CreatePfx(IFormCollection form, CancellationToken ct)
    {
        if (await GuardSetupAvailableAsync(ct) is { } blocked) return blocked;

        var step = int.TryParse(form["step"], out var parsedStep) ? parsedStep : 0;
        if (!TryGetStep(step, out var definition)) return NotFound();

        // Keep everything the user typed on this step, then re-render it in place.
        var model = NewModel(step, definition);
        foreach (var field in definition.Fields)
            model.Values[field.Key] = form[field.Key].ToString().Trim();

        var createFor = form["createFor"].ToString();
        var target = definition.Fields.FirstOrDefault(f => f.Key == createFor && f.Kind == SetupFieldKind.CertificateFile);
        if (target is null)
        {
            model.Errors.Add("Choose a certificate field to create a certificate for.");
        }
        else
        {
            try
            {
                var subject = form["subject"].ToString().Trim();
                var password = form["newCertPassword"].ToString();
                if (string.IsNullOrWhiteSpace(subject)) throw new InvalidOperationException("Subject name is required.");
                if (string.IsNullOrWhiteSpace(password)) throw new InvalidOperationException("A password is required for the new .pfx.");

                var expiration = DateOnly.TryParse(form["expiresOn"], out var parsed)
                    ? parsed
                    : DateOnly.FromDateTime(DateTime.UtcNow.AddYears(5));

                var fileName = SetupCertificates.CreateSelfSignedPfx(AppDataPaths.Root, subject, password, expiration);
                model.Values[target.Key] = fileName;

                // Fill the matching password field so the saved configuration has both the certificate and its password.
                var passwordKey = target.Key.Replace("CertificateFile", "CertificatePassword", StringComparison.Ordinal);
                if (definition.Fields.Any(f => f.Key == passwordKey))
                    model.Values[passwordKey] = password;
                model.Notice = $"Created certificate file: {fileName}. Its password was filled in for {passwordKey}.";
            }
            catch (Exception ex) when (ex is InvalidOperationException or CryptographicException or IOException or UnauthorizedAccessException)
            {
                model.Errors.Add(ex.Message);
            }
        }

        PopulateOptions(model, definition);
        return View("Step", model);
    }

    private void PopulateOptions(SetupStepViewModel model, SetupStep definition)
    {
        foreach (var field in definition.Fields)
        {
            if (field.Kind == SetupFieldKind.CertificateFile)
                model.Options[field.Key] = SetupCertificates.ListPfxFiles(AppDataPaths.Root);

            if (field.Kind == SetupFieldKind.Select && field.Key == "Database:Provider")
            {
                model.Options[field.Key] =
                [
                    new SetupOption("SqlServer", "SQL Server"),
                    new SetupOption("Sqlite", "SQLite")
                ];
            }
        }
    }

    [HttpPost("step/{step:int}")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SaveStep(int step, IFormCollection form, CancellationToken ct)
    {
        if (await GuardSetupAvailableAsync(ct) is { } blocked) return blocked;
        if (!TryGetStep(step, out var definition)) return NotFound();

        var model = NewModel(step, definition);
        var updates = new Dictionary<string, JsonNode?>(StringComparer.Ordinal);

        foreach (var field in definition.Fields)
        {
            var raw = form[field.Key].ToString().Trim();

            switch (field.Kind)
            {
                case SetupFieldKind.Checkbox:
                    var isChecked = string.Equals(raw, "true", StringComparison.OrdinalIgnoreCase);
                    model.Values[field.Key] = isChecked.ToString().ToLowerInvariant();
                    updates[field.Key] = JsonValue.Create(isChecked);
                    break;

                case SetupFieldKind.Multiline:
                    var items = raw.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                    model.Values[field.Key] = string.Join(Environment.NewLine, items);
                    updates[field.Key] = new JsonArray(items.Select(item => (JsonNode?)JsonValue.Create(item)).ToArray());
                    break;

                case SetupFieldKind.Secret when raw.Length == 0:
                    // Blank secret keeps the existing value.
                    break;

                case SetupFieldKind.Secret:
                    updates[field.Key] = JsonValue.Create(raw);
                    model.Values[field.Key] = raw;
                    break;

                default:
                    model.Values[field.Key] = raw;
                    updates[field.Key] = JsonValue.Create(raw);
                    break;
            }
        }

        // SQLite needs no server or credentials, so fill in a default file-based connection string when left blank.
        var selectedProvider = updates.TryGetValue("Database:Provider", out var providerNode)
            ? (providerNode as JsonValue)?.ToString()
            : null;
        if (string.Equals(selectedProvider, "Sqlite", StringComparison.OrdinalIgnoreCase)
            && string.IsNullOrWhiteSpace(form["ConnectionStrings:Gateway"].ToString()))
        {
            var sqliteConnectionString = $"Data Source={Path.Combine(AppDataPaths.Root, "HQ.MCPGateway.db")}";
            updates["ConnectionStrings:Gateway"] = JsonValue.Create(sqliteConnectionString);
            model.Values["ConnectionStrings:Gateway"] = sqliteConnectionString;
        }

        // Password typed for a newly created .pfx fills the matching blank password field.
        var newCertPassword = form["newCertPassword"].ToString();
        if (!string.IsNullOrEmpty(newCertPassword))
        {
            foreach (var field in definition.Fields.Where(f => f.Kind == SetupFieldKind.CertificateFile))
            {
                var passwordKey = field.Key.Replace("CertificateFile", "CertificatePassword", StringComparison.Ordinal);
                if (!string.IsNullOrWhiteSpace(form[field.Key].ToString())
                    && definition.Fields.Any(f => f.Key == passwordKey)
                    && string.IsNullOrWhiteSpace(form[passwordKey].ToString()))
                {
                    updates[passwordKey] = JsonValue.Create(newCertPassword);
                    model.Values[passwordKey] = newCertPassword;
                }
            }
        }

        // Certificate files are stored in the database as base64 PFX data. The file name is kept
        // only for display in the wizard.
        foreach (var field in definition.Fields.Where(f => f.Kind == SetupFieldKind.CertificateFile))
        {
            var fileName = form[field.Key].ToString().Trim();
            if (string.IsNullOrWhiteSpace(fileName)) continue;

            var path = Path.Combine(AppDataPaths.Root, Path.GetFileName(fileName));
            if (!System.IO.File.Exists(path))
            {
                model.Errors.Add($"{field.Label}: File not found: {path}");
                continue;
            }

            updates[OAuthCertificateLoader.DataKey(field.Key)] = JsonValue.Create(
                Convert.ToBase64String(System.IO.File.ReadAllBytes(path)));
        }

        // Validate the values being saved, then report only problems belonging to this step.
        var current = await ReadSettingsAsync(ct);
        string? Proposed(string key) =>
            updates.TryGetValue(key, out var node) && node is JsonValue value && value.TryGetValue(out string? text)
                ? text
                : current[key];

        var problems = await GetProblemsAsync(Proposed, ct);
        foreach (var field in definition.Fields)
        {
            if (problems.TryGetValue(field.Key, out var problem))
                model.Errors.Add($"{field.Label}: {problem}");
        }

        if (model.Errors.Count > 0)
        {
            PopulateOptions(model, definition);
            return View("Step", model);
        }

        // Connection strings and the database provider stay in the data-folder appsettings.json because they are needed before the database can be opened.
        // Everything else is saved to dbo.AppSettings.
        var fileUpdates = updates
            .Where(u => u.Key.StartsWith("ConnectionStrings:", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(u.Key, "Database:Provider", StringComparison.OrdinalIgnoreCase))
            .ToDictionary(u => u.Key, u => u.Value, StringComparer.Ordinal);
        var dbUpdates = updates
            .Where(u => !fileUpdates.ContainsKey(u.Key))
            .ToDictionary(u => u.Key, u => u.Value, StringComparer.Ordinal);

        if (fileUpdates.Count > 0)
            AppSettingsWriter.Save(SettingsPath, fileUpdates);

        if (dbUpdates.Count > 0)
        {
            var connectionString = Proposed("ConnectionStrings:Gateway");
            if (string.IsNullOrWhiteSpace(connectionString))
            {
                model.Errors.Add("Connection string is required before settings can be saved.");
                PopulateOptions(model, definition);
                return View("Step", model);
            }

            try
            {
                await DatabaseSettings.SaveAsync(configuration.GetDatabaseProvider(), connectionString, dbUpdates, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Temporary diagnostics: record the save failure in the gateway data folder.
                System.IO.File.AppendAllText(
                    AppDataPaths.GetFilePath("setup-save-error.txt"),
                    $"{DateTime.Now:O}{Environment.NewLine}{ex}{Environment.NewLine}{Environment.NewLine}");
                model.Errors.Add($"Could not save settings: {ex.Message}");
                PopulateOptions(model, definition);
                return View("Step", model);
            }
        }

        var remaining = await GetProblemsAsync(await ReadSettingsAsync(ct), ct);
        if (remaining.Count == 0)
        {
            // Record completion so the wizard stays closed even if validation or the database fails later.
            // If this cannot be written, do not finish setup: the wizard would stay open to anonymous callers.
            try
            {
                SetupState.MarkComplete(SettingsPath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                model.Errors.Add($"Settings were saved, but setup could not be marked complete in {SettingsPath}: {ex.Message} Fix the file permissions and save this step again.");
                PopulateOptions(model, definition);
                return View("Step", model);
            }

            // Hand off to the gateway after the completion response has been sent.
            var completion = HttpContext.RequestServices.GetService<SetupCompletion>();
            HttpContext.Response.OnCompleted(() =>
            {
                completion?.Signal();
                return Task.CompletedTask;
            });

            return View("Complete");
        }

        var nextIndex = SetupWizard.Steps.ToList().FindIndex(s => s.Fields.Any(f => remaining.ContainsKey(f.Key)));
        return Redirect($"/setup/step/{(nextIndex >= 0 ? nextIndex + 1 : step)}");
    }

    /// <summary>
    /// Reads the live configuration with appsettings.json (shipped and data-folder) values layered on top, so saved changes are seen immediately.
    /// </summary>
    private async Task<IConfiguration> ReadSettingsAsync(CancellationToken ct)
    {
        var fileSettings = new ConfigurationBuilder()
            .SetBasePath(environment.ContentRootPath)
            .AddConfiguration(configuration)
            .AddJsonFile("appsettings.json", optional: true, reloadOnChange: false)
            .AddJsonFile(AppDataPaths.SettingsFile, optional: true, reloadOnChange: false)
            .Build();

        var stored = await DatabaseSettings.LoadAsync(
                    fileSettings.GetDatabaseProvider(), fileSettings.GetConnectionString("Gateway"), ct);

        return new ConfigurationBuilder()
            .AddConfiguration(fileSettings)
            .AddInMemoryCollection(stored)
            .Build();
    }

    private Task<IReadOnlyDictionary<string, string>> GetProblemsAsync(IConfiguration settings, CancellationToken ct) =>
        GetProblemsAsync(key => settings[key], ct);

    private async Task<IReadOnlyDictionary<string, string>> GetProblemsAsync(Func<string, string?> settings, CancellationToken ct) =>
        await SetupValidator.GetProblemsAsync(settings, AppDataPaths.Root, checkDatabase: true, ct);

    // The wizard is hidden (404) once setup is marked complete (ConfigComplete), whatever the database state,
    // and also once the settings validate.
    private async Task<IActionResult?> GuardSetupAvailableAsync(CancellationToken ct)
    {
        if (SetupState.IsComplete(configuration))
            return NotFound();

        return (await GetProblemsAsync(await ReadSettingsAsync(ct), ct)).Count == 0 ? NotFound() : null;
    }

    private static SetupStepViewModel NewModel(int step, SetupStep definition) => new()
    {
        Step = step,
        TotalSteps = SetupWizard.Steps.Count,
        Definition = definition
    };

    private static bool TryGetStep(int step, out SetupStep definition)
    {
        if (step >= 1 && step <= SetupWizard.Steps.Count)
        {
            definition = SetupWizard.Steps[step - 1];
            return true;
        }

        definition = null!;
        return false;
    }
}
