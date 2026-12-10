using System.Security.Claims;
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
public sealed class GrantsController(
    GatewayDb db,
    SecurityUserService users,
    EntraDirectoryService directory,
    ILogger<GrantsController> logger) : Controller
{
    [HttpGet]
    [AuthorizeForScopes(ScopeKeySection = "AzureAd:GraphUserReadScope")]
    public async Task<IActionResult> Index(string? principal, bool? selectAll, CancellationToken ct)
    {
        await users.UpsertAsync(User, false, ct);
        var vm = await BuildPageAsync(principal, selectAll, ct, User);
        return View(vm);
    }

    [HttpGet]
    public async Task<IActionResult> SearchPrincipals(string? q, CancellationToken ct)
    {
        var term = q?.Trim();
        if (string.IsNullOrEmpty(term) || term.Length < 2)
            return Json(Array.Empty<PrincipalLookupItem>());

        try
        {
            return Json(await directory.SearchUsersAsync(User, term, ct));
        }
        catch (MicrosoftIdentityWebChallengeUserException)
        {
            // Reloading the Grants page re-challenges the user for the Graph scope.
            return Unauthorized();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Principal search failed.");
            return StatusCode(StatusCodes.Status503ServiceUnavailable, new
            {
                error = "directory_lookup_failed",
                message = "Unable to search Entra directory right now."
            });
        }
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public IActionResult Search(GrantBulkUpdateInput input)
    {
        var principal = string.IsNullOrWhiteSpace(input.PrincipalObjectId)
            ? null
            : input.PrincipalObjectId.Trim();

        return RedirectToAction(nameof(Index), new { principal });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public IActionResult SelectAll(GrantBulkUpdateInput input)
    {
        var principal = string.IsNullOrWhiteSpace(input.PrincipalObjectId)
            ? null
            : input.PrincipalObjectId.Trim();

        return RedirectToAction(nameof(Index), new { principal, selectAll = true });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public IActionResult UnselectAll(GrantBulkUpdateInput input)
    {
        var principal = string.IsNullOrWhiteSpace(input.PrincipalObjectId)
            ? null
            : input.PrincipalObjectId.Trim();

        return RedirectToAction(nameof(Index), new { principal, selectAll = false });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Save(GrantBulkUpdateInput input, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(input.PrincipalObjectId))
        {
            TempData["Message"] = "Select a principal first.";
            return RedirectToAction(nameof(Index));
        }

        var principal = input.PrincipalObjectId.Trim();

        var toolIds = await db.Tools
            .Where(t => t.Enabled && t.Server.Enabled)
            .Select(t => t.Id)
            .ToListAsync(ct);

        var requested = input.Tools
            .Where(t => toolIds.Contains(t.McpToolId))
            .ToDictionary(t => t.McpToolId, t => t.Allowed);

        var existing = await db.Grants
            .Where(g => g.PrincipalObjectId == principal && toolIds.Contains(g.McpToolId))
            .ToListAsync(ct);

        var byTool = existing.ToDictionary(g => g.McpToolId);

        foreach (var toolId in toolIds)
        {
            var allowed = requested.TryGetValue(toolId, out var v) && v;

            if (byTool.TryGetValue(toolId, out var grant))
            {
                grant.Allowed = allowed;
            }
            else
            {
                db.Grants.Add(new ToolGrant
                {
                    McpToolId = toolId,
                    PrincipalObjectId = principal,
                    Allowed = allowed
                });
            }
        }

        await db.SaveChangesAsync(ct);
        TempData["Message"] = $"Saved grants for {toolIds.Count} tools.";
        return RedirectToAction(nameof(Index), new { principal });
    }

    private async Task<GrantPageViewModel> BuildPageAsync(
        string? selectedPrincipal,
        bool? selectAll,
        CancellationToken ct,
        ClaimsPrincipal? user = null)
    {
        var knownPrincipalIds = await db.Grants
            .Select(g => g.PrincipalObjectId)
            .Union(db.Audits.Select(a => a.PrincipalObjectId))
            .Union(db.SecurityUsers.Select(u => u.Subject))
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Distinct()
            .OrderBy(x => x)
            .Take(500)
            .ToListAsync(ct);

        var localUsers = await db.SecurityUsers
            .Where(u => !string.IsNullOrWhiteSpace(u.Subject))
            .Select(u => new { u.Subject, u.DisplayName, u.Email })
            .ToListAsync(ct);

        var principals = knownPrincipalIds
            .ToDictionary(
                id => id,
                id => new PrincipalLookupItem
                {
                    ObjectId = id,
                    DisplayName = id
                },
                StringComparer.OrdinalIgnoreCase);

        foreach (var localUser in localUsers)
        {
            var label = !string.IsNullOrWhiteSpace(localUser.DisplayName)
                ? localUser.DisplayName!
                : !string.IsNullOrWhiteSpace(localUser.Email)
                    ? localUser.Email!
                    : localUser.Subject;

            if (!string.IsNullOrWhiteSpace(localUser.Email) &&
                !label.Contains(localUser.Email!, StringComparison.OrdinalIgnoreCase))
                label = $"{label} ({localUser.Email})";

            principals[localUser.Subject] = new PrincipalLookupItem
            {
                ObjectId = localUser.Subject,
                DisplayName = label
            };
        }

        if (user is not null)
        {
            try
            {
                var directoryUsers = await directory.ListUsersAsync(user, ct);
                foreach (var entry in directoryUsers) principals[entry.ObjectId] = entry;

                logger.LogInformation(
                    "Grants dropdown principal merge: local={LocalCount}, entra={EntraCount}, total={TotalCount}",
                    knownPrincipalIds.Count,
                    directoryUsers.Count,
                    principals.Count);
            }
            catch (MicrosoftIdentityWebChallengeUserException)
            {
                throw;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Unable to load Entra users for grants dropdown.");
                TempData["Message"] = "Unable to load Entra users right now. Showing locally known principals only.";
            }
        }

        var selected = string.IsNullOrWhiteSpace(selectedPrincipal)
            ? null
            : selectedPrincipal.Trim();

        var vm = new GrantPageViewModel
        {
            SelectedPrincipalObjectId = selected,
            Principals = principals.Values
                .OrderBy(x => x.DisplayName, StringComparer.OrdinalIgnoreCase)
                .ToList()
        };

        if (string.IsNullOrWhiteSpace(selected))
            return vm;

        var tools = await db.Tools
            .Include(t => t.Server)
            .Where(t => t.Enabled && t.Server.Enabled)
            .OrderBy(t => t.Server.Name)
            .ThenBy(t => t.Name)
            .Select(t => new { t.Id, Tool = t.Server.Name + "." + t.Name })
            .ToListAsync(ct);

        var existingGrants = await db.Grants
            .Where(g => g.PrincipalObjectId == selected)
            .ToDictionaryAsync(g => g.McpToolId, g => g.Allowed, ct);

        vm.ToolRows = tools
            .Select(t => new GrantToolRow
            {
                McpToolId = t.Id,
                Tool = t.Tool,
                Allowed = selectAll ?? (existingGrants.TryGetValue(t.Id, out var allowed) && allowed)
            })
            .ToList();

        vm.BulkInput = new GrantBulkUpdateInput
        {
            PrincipalObjectId = selected,
            Tools = vm.ToolRows
                .Select(t => new GrantToolRow
                {
                    McpToolId = t.McpToolId,
                    Tool = t.Tool,
                    Allowed = t.Allowed
                })
                .ToList()
        };

        vm.SelectedPrincipalLabel = principals.TryGetValue(selected, out var principalInfo)
            ? principalInfo.DisplayName
            : selected;

        return vm;
    }
}