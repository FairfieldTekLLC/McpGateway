using System.Security.Claims;
using HQ.MCPGateway.Constants;
using HQ.MCPGateway.Data;
using HQ.MCPGateway.Middleware;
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
    [AuthorizeForScopes(ScopeKeySection = "AzureAd:GraphUserReadScope")]
    public async Task<IActionResult> History(string? principal, string? actor, int page = 1, CancellationToken ct = default)
    {
        var options = (await BuildPageAsync(null, null, ct, User)).Principals;
        const int pageSize = 50;
        var query = db.GrantAudits.AsNoTracking().AsQueryable();

        if (!string.IsNullOrWhiteSpace(principal))
        {
            var p = principal.Trim();
            query = query.Where(a => a.TargetPrincipalObjectId == p);
        }

        if (!string.IsNullOrWhiteSpace(actor))
        {
            var a2 = actor.Trim();
            query = query.Where(a => a.ActorSubject == a2 || (a.ActorName != null && a.ActorName.Contains(a2)));
        }

        var total = await query.CountAsync(ct);
        page = Math.Max(1, page);
        var rows = await query.OrderByDescending(a => a.Id)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .ToListAsync(ct);

        var subjects = rows.Select(r => r.TargetPrincipalObjectId).Distinct().ToList();
        var names = await db.SecurityUsers
            .Where(u => subjects.Contains(u.Subject))
            .ToDictionaryAsync(u => u.Subject, u => u.DisplayName ?? u.Email ?? u.Subject, ct);

        return View(new GrantHistoryViewModel
        {
            Rows = rows,
            TargetNames = names,
            Principals = options,
            Principal = principal,
            Actor = actor,
            Page = page,
            PageSize = pageSize,
            Total = total
        });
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
            return this.ProblemResult(401, "GATEWAY_GRAPH_CONSENT_REQUIRED", "Reload the page to grant directory access.");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Principal search failed.");
            return this.ProblemResult(
                StatusCodes.Status503ServiceUnavailable,
                "GATEWAY_DIRECTORY_LOOKUP_FAILED",
                "Unable to search Entra directory right now.",
                new Dictionary<string, object?> { ["error"] = "directory_lookup_failed" });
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

        var toolInfos = await db.Tools
            .Where(t => t.Enabled && t.Server.Enabled)
            .Select(t => new { t.Id, Name = t.Server.Name + " / " + t.Name })
            .ToListAsync(ct);
        var toolIds = toolInfos.Select(t => t.Id).ToList();
        var toolNames = toolInfos.ToDictionary(t => t.Id, t => t.Name);

        var actorSubject = SecurityUserService.ResolveSubject(User) ?? "unknown";
        var actorName = User.FindFirstValue("name") ?? User.Identity?.Name;
        var now = DateTimeOffset.UtcNow;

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

            bool? previous = null;
            if (byTool.TryGetValue(toolId, out var grant))
            {
                previous = grant.Allowed;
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

            // Record only real changes; a new row that is denied grants nothing, so skip it.
            if (previous != allowed && !(previous is null && !allowed))
            {
                db.GrantAudits.Add(new GrantAudit
                {
                    OccurredAt = now,
                    ActorSubject = actorSubject,
                    ActorName = actorName,
                    TargetPrincipalObjectId = principal,
                    McpToolId = toolId,
                    ToolName = toolNames[toolId],
                    PreviousAllowed = previous,
                    NewAllowed = allowed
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
            .Select(t => new { t.Id, Server = t.Server.Name, Tool = t.Server.Name + "." + t.Name })
            .ToListAsync(ct);

        var existingGrants = await db.Grants
            .Where(g => g.PrincipalObjectId == selected)
            .ToDictionaryAsync(g => g.McpToolId, g => g.Allowed, ct);

        vm.ToolRows = tools
            .OrderBy(t => t.Server, StringComparer.OrdinalIgnoreCase)
            .ThenBy(t => t.Tool, StringComparer.OrdinalIgnoreCase)
            .Select(t => new GrantToolRow
            {
                McpToolId = t.Id,
                Server = t.Server,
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
                    Server = t.Server,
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