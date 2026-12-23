using HQ.MCPGateway.Constants;
using HQ.MCPGateway.Data;
using HQ.MCPGateway.Models;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace HQ.MCPGateway.Controllers;

/// <summary>
/// Lets any signed-in user see the downstream MCP servers and sign in to them again.
/// </summary>
[Authorize(AuthenticationSchemes = AuthSchemes.Cookies)]
public sealed class ConnectionsController(GatewayDb db, ILogger<ConnectionsController> logger) : Controller
{
    /// <summary>Lists the enabled MCP servers with their website URL.</summary>
    [HttpGet]
    public async Task<IActionResult> Index(CancellationToken ct)
    {
        var servers = await db.Servers.AsNoTracking()
            .Where(s => s.Enabled)
            .OrderBy(s => s.Name)
            .Select(s => new ConnectionItem(s.Id, s.Name, s.Endpoint, s.Authentication, s.Scope))
            .ToListAsync(ct);

        return View(servers);
    }

    /// <summary>
    /// Starts an interactive Entra sign-in for the server's scope, forcing the account prompt so the user can
    /// pick the account again and re-consent. Tokens are stored in the user's token cache on return.
    /// </summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Reauthenticate(int id, CancellationToken ct)
    {
        var server = await db.Servers.AsNoTracking().FirstOrDefaultAsync(s => s.Id == id && s.Enabled, ct);
        if (server is null)
            return NotFound();

        if (server.Authentication != AuthenticationKind.EntraObo || string.IsNullOrWhiteSpace(server.Scope))
        {
            TempData["ConnectionsMessage"] = $"{server.Name} does not use per-user sign-in, so there is nothing to re-authenticate.";
            return RedirectToAction(nameof(Index));
        }

        var scopes = server.Scope.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var properties = new AuthenticationProperties
        {
            // Local URL only: Url.Action never builds an off-site address.
            RedirectUri = Url.Action(nameof(Index), "Connections")
        };
        properties.SetParameter(OpenIdConnectChallengeProperties.ScopeKey, scopes);
        properties.SetParameter(OpenIdConnectChallengeProperties.PromptKey, "select_account");

        logger.LogInformation("User {User} is re-authenticating to MCP server {ServerId}.", User.Identity?.Name, server.Id);
        return Challenge(properties, AuthSchemes.OpenIdConnect);
    }

    /// <summary>
    /// Starts a single interactive Entra sign-in that requests the scopes of every enabled per-user (Entra) server,
    /// so one consent and sign-in covers all of them. Tokens are stored in the user's token cache on return.
    /// </summary>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ReauthenticateAll(CancellationToken ct)
    {
        var scopeLists = await db.Servers.AsNoTracking()
            .Where(s => s.Enabled && s.Authentication == AuthenticationKind.EntraObo && s.Scope != null)
            .Select(s => s.Scope!)
            .ToListAsync(ct);

        var scopes = scopeLists
            .SelectMany(s => s.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        if (scopes.Length == 0)
        {
            TempData["ConnectionsMessage"] = "No enabled servers use per-user sign-in, so there is nothing to re-authenticate.";
            return RedirectToAction(nameof(Index));
        }

        var properties = new AuthenticationProperties
        {
            RedirectUri = Url.Action(nameof(Index), "Connections")
        };
        properties.SetParameter(OpenIdConnectChallengeProperties.ScopeKey, scopes);
        properties.SetParameter(OpenIdConnectChallengeProperties.PromptKey, "select_account");

        logger.LogInformation("User {User} is re-authenticating to all MCP servers ({ScopeCount} scopes).", User.Identity?.Name, scopes.Length);
        return Challenge(properties, AuthSchemes.OpenIdConnect);
    }

    /// <summary>One row on the connections page.</summary>
    public sealed record ConnectionItem(int Id, string Name, string Endpoint, AuthenticationKind Authentication, string? Scope);
}
