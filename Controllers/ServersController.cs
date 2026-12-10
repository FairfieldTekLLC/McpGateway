using HQ.MCPGateway.Constants;
using HQ.MCPGateway.Data;
using HQ.MCPGateway.Models;
using HQ.MCPGateway.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Identity.Web;

namespace HQ.MCPGateway.Controllers;

[Authorize(Policy = AuthorizationPolicies.GatewayAdmin)]
public sealed class ServersController(
    GatewayDb db,
    GatewayService gateway,
    UpstreamOAuthService upstreamOAuth,
    ILogger<ServersController> logger,
    SecurityUserService users) : Controller
{
    public async Task<IActionResult> Index(CancellationToken ct)
    {
        await users.UpsertAsync(User, false, ct);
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
    public async Task<IActionResult> ConnectUpstreamOAuth(
        int id,
        CancellationToken ct)
    {
        try
        {
            var authUrl = await upstreamOAuth.GetAuthorizationUrlAsync(
                id,
                User,
                Url.Action(nameof(Index), "Servers"),
                ct);

            return Redirect(authUrl.ToString());
        }
        catch (Exception ex)
        {
            logger.LogError(
                ex,
                "Upstream OAuth start failed for server {ServerId}",
                id);

            TempData["Message"] =
                $"Upstream OAuth start failed: {ex.GetType().Name}: {ex.Message}";
            return RedirectToAction(nameof(Index));
        }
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
                "Entra token acquisition failed during MCP discovery");

            TempData["Message"] =
                $"Token acquisition failed: {ex.InnerException?.GetType().Name}: " +
                $"{ex.InnerException?.Message ?? ex.Message}";

            return RedirectToAction(nameof(Index));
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