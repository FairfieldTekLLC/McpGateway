using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using System.Text.Json.Serialization;
using HQ.MCPGateway.Constants;
using HQ.MCPGateway.Data;
using HQ.MCPGateway.Models;
using HQ.MCPGateway.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Identity.Web;

namespace HQ.MCPGateway.Controllers;

[Authorize(Policy = AuthorizationPolicies.GatewayAdmin)]
public sealed class ServersController(
    GatewayDb db,
    GatewayService gateway,
    ILogger<ServersController> logger,
    SecurityUserService users) : Controller
{
    private const long ImportLimitBytes = 1024 * 1024; // 1 MB

    // camelCase names and enum names as strings, matching mcp-servers-*.json.
    private static readonly JsonSerializerOptions TransferJsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    [HttpGet]
    public async Task<IActionResult> Export(CancellationToken ct)
    {
        // Only secret names are stored on a server, so the file contains no secret values.
        var servers = await db.Servers.AsNoTracking()
            .OrderBy(x => x.Name)
            .Select(x => new
            {
                x.Name,
                x.Endpoint,
                x.Enabled,
                x.Authentication,
                x.TokenEndpoint,
                x.ClientId,
                x.Scope,
                x.CredentialSecretName,
                x.HeaderName
            })
            .ToListAsync(ct);

        var bytes = JsonSerializer.SerializeToUtf8Bytes(servers, TransferJsonOptions);
        return File(bytes, "application/json", $"mcp-servers-{DateTime.Now:yyyyMMdd-HHmmss}.json");
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    [RequestSizeLimit(ImportLimitBytes)]
    [RequestFormLimits(MultipartBodyLengthLimit = ImportLimitBytes)]
    public async Task<IActionResult> Import(IFormFile? file, CancellationToken ct)
    {
        if (file is null || file.Length == 0)
            return BadRequest(new { error = "Import failed: choose a JSON file first." });

        List<ServerEditorViewModel?>? entries;
        try
        {
            await using var stream = file.OpenReadStream();
            entries = await JsonSerializer.DeserializeAsync<List<ServerEditorViewModel?>>(stream, TransferJsonOptions, ct);
        }
        catch (JsonException)
        {
            return BadRequest(new { error = "Import failed: the file is not a valid MCP server export." });
        }

        if (entries is null || entries.Count == 0)
            return BadRequest(new { error = "Import failed: the file contains no servers." });

        // Servers are matched by name: a match is updated, anything else is added. Nothing is deleted.
        var byName = new Dictionary<string, McpServer>(StringComparer.OrdinalIgnoreCase);
        foreach (var server in await db.Servers.ToListAsync(ct))
            byName.TryAdd(server.Name, server);

        int added = 0, updated = 0;
        var skipped = new List<string>();
        var imported = new List<McpServer>();

        for (var i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            if (entry is null)
            {
                skipped.Add($"entry {i + 1}: empty");
                continue;
            }

            entry.Name = (entry.Name ?? "").Trim();
            entry.Endpoint = (entry.Endpoint ?? "").Trim();
            entry.TokenEndpoint = NullIfBlank(entry.TokenEndpoint);
            entry.ClientId = NullIfBlank(entry.ClientId);
            entry.Scope = NullIfBlank(entry.Scope);
            entry.CredentialSecretName = NullIfBlank(entry.CredentialSecretName);
            entry.HeaderName = NullIfBlank(entry.HeaderName);

            // Same rules as the Register and Edit forms.
            var errors = new List<ValidationResult>();
            if (!Validator.TryValidateObject(entry, new ValidationContext(entry), errors, validateAllProperties: true))
            {
                var label = entry.Name.Length > 0 ? entry.Name : $"entry {i + 1}";
                skipped.Add($"{label}: {errors[0].ErrorMessage}");
                continue;
            }

            if (!Enum.IsDefined(entry.Authentication))
            {
                skipped.Add($"{entry.Name}: unknown authentication type");
                continue;
            }

            if (byName.TryGetValue(entry.Name, out var target))
            {
                updated++;
            }
            else
            {
                target = new McpServer();
                db.Servers.Add(target);
                byName[entry.Name] = target;
                added++;
            }

            if (!imported.Contains(target)) imported.Add(target);

            target.Name = entry.Name;
            target.Endpoint = entry.Endpoint;
            target.Enabled = entry.Enabled;
            target.Authentication = entry.Authentication;
            target.TokenEndpoint = entry.TokenEndpoint;
            target.ClientId = entry.ClientId;
            target.Scope = entry.Scope;
            target.CredentialSecretName = entry.CredentialSecretName;
            target.HeaderName = entry.HeaderName;
        }

        await db.SaveChangesAsync(ct);

        logger.LogInformation(
            "MCP server import: {Added} added, {Updated} updated, {Skipped} skipped.",
            added, updated, skipped.Count);

        // The dialog discovers tools for each of these servers next.
        return Json(new
        {
            added,
            updated,
            skipped,
            servers = imported.Select(s => new { id = s.Id, name = s.Name, enabled = s.Enabled })
        });

        static string? NullIfBlank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    // Same as Discover, but answers with JSON for the import dialog.
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> DiscoverTools(int id, CancellationToken ct)
    {
        try
        {
            var count = await gateway.RefreshAsync(id, ct, User);
            return Json(new { ok = true, count });
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogError(ex, "MCP discovery failed for server {ServerId}", id);

            var detail = ex is MicrosoftIdentityWebChallengeUserException
                ? ex.InnerException?.Message ?? ex.Message
                : ex.Message;
            if (detail.Length > 500) detail = detail[..500] + "...";

            return Json(new { ok = false, error = $"Discovery failed: {ex.GetType().Name}: {detail}" });
        }
    }

    public async Task<IActionResult> Index(CancellationToken ct)
    {
        await users.UpsertAsync(User, false, ct);

        // Tools currently available on each server (tools missing from the last discovery are disabled).
        ViewData["ToolCounts"] = await db.Tools.AsNoTracking()
            .Where(t => t.Enabled)
            .GroupBy(t => t.McpServerId)
            .Select(g => new { ServerId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.ServerId, x => x.Count, ct);

        return View(await db.Servers.AsNoTracking().OrderBy(x => x.Name).ToListAsync(ct));
    }

    [HttpGet]
    public IActionResult Create()
    {
        return View(new ServerEditorViewModel());
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Create(ServerEditorViewModel input, CancellationToken ct)
    {
        if (!ModelState.IsValid) return View(input);

        // Registration is administrator-only; outbound URL allowlisting is required before production.
        var server = new McpServer
        {
            Name = input.Name,
            Endpoint = input.Endpoint,
            Enabled = input.Enabled,
            Authentication = input.Authentication,
            TokenEndpoint = input.TokenEndpoint,
            ClientId = input.ClientId,
            Scope = input.Scope,
            CredentialSecretName = input.CredentialSecretName,
            HeaderName = input.HeaderName
        };

        db.Servers.Add(server);
        await db.SaveChangesAsync(ct);
        return RedirectToAction(nameof(Index));
    }

    [HttpGet]
    public async Task<IActionResult> Edit(int id, CancellationToken ct)
    {
        var server = await db.Servers.SingleOrDefaultAsync(x => x.Id == id, ct);
        if (server is null) return NotFound();

        return View(new ServerEditorViewModel
        {
            Id = server.Id,
            Name = server.Name,
            Endpoint = server.Endpoint,
            Enabled = server.Enabled,
            Authentication = server.Authentication,
            TokenEndpoint = server.TokenEndpoint,
            ClientId = server.ClientId,
            Scope = server.Scope,
            CredentialSecretName = server.CredentialSecretName,
            HeaderName = server.HeaderName
        });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Edit(ServerEditorViewModel input, CancellationToken ct)
    {
        if (!ModelState.IsValid) return View(input);

        var existing = await db.Servers.SingleOrDefaultAsync(x => x.Id == input.Id, ct);
        if (existing is null) return NotFound();

        existing.Name = input.Name;
        existing.Endpoint = input.Endpoint;
        existing.Enabled = input.Enabled;
        existing.Authentication = input.Authentication;
        existing.TokenEndpoint = input.TokenEndpoint;
        existing.ClientId = input.ClientId;
        existing.Scope = input.Scope;
        existing.CredentialSecretName = input.CredentialSecretName;
        existing.HeaderName = input.HeaderName;

        await db.SaveChangesAsync(ct);
        TempData["Message"] = "Server updated.";
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Delete(int id, CancellationToken ct)
    {
        var server = await db.Servers
            .Include(x => x.Tools)
            .SingleOrDefaultAsync(x => x.Id == id, ct);

        if (server is null) return RedirectToAction(nameof(Index));

        var toolIds = server.Tools.Select(t => t.Id).ToList();
        var grants = await db.Grants.Where(g => toolIds.Contains(g.McpToolId)).ToListAsync(ct);
        if (grants.Count > 0) db.Grants.RemoveRange(grants);

        db.Tools.RemoveRange(server.Tools);
        db.Servers.Remove(server);
        await db.SaveChangesAsync(ct);

        TempData["Message"] = "Server deleted.";
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Discover(
        int id,
        CancellationToken ct)
    {
        try
        {
            var count = await gateway.RefreshAsync(
                id,
                ct,
                User);

            TempData["Message"] =
                $"Successfully discovered {count} tools.";
        }
        catch (MicrosoftIdentityWebChallengeUserException ex)
        {
            logger.LogError(
                ex,
                "Entra token acquisition failed during MCP discovery for server {ServerId}; re-consent required",
                id);

            // Send the user through interactive sign-in to refresh the cached Entra token,
            // then return to the server list. Raw MSAL details stay in the server log.
            return Challenge(
                new AuthenticationProperties
                {
                    RedirectUri = Url.Action(nameof(Index))
                },
                AuthSchemes.OpenIdConnect);
        }
        catch (Exception ex)
        {
            logger.LogError(
                ex,
                "MCP discovery failed for server {ServerId}",
                id);

            TempData["Message"] =
                $"Discovery failed: {ex.GetType().Name}: {ex.Message}";
        }

        return RedirectToAction(nameof(Index));
    }
}