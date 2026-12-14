using HQ.MCPGateway.Constants;
using HQ.MCPGateway.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Caching.Memory;

namespace HQ.MCPGateway.Controllers;

/// <summary>
/// Administrator controller for listing security users and changing their gateway-admin and active flags.
/// </summary>
/// <param name="users">Service that reads and updates security users.</param>
/// <param name="cache">Memory cache holding cached gateway-admin snapshots.</param>
/// <seealso cref="SecurityUserService"/>
[Authorize(Policy = AuthorizationPolicies.GatewayAdmin)]
public sealed class SecurityUsersController(SecurityUserService users, IMemoryCache cache) : Controller
{
    /// <summary>
    /// Updates a user's gateway-admin and active flags, clears the cached admin snapshot, and redirects to the list.
    /// </summary>
    /// <param name="id">The security user's database ID.</param>
    /// <param name="isGatewayAdmin">New gateway-admin value, or <c>null</c> to leave it unchanged.</param>
    /// <param name="isActive">New active value, or <c>null</c> to leave it unchanged.</param>
    /// <param name="ct">Token that cancels the update.</param>
    /// <returns>A redirect to <see cref="Index"/> with the result message stored in <c>TempData</c>.</returns>
    /// <remarks>
    /// The cache entry is removed only when the update succeeds and the subject is known.
    /// </remarks>
    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SetAccess(int id, bool? isGatewayAdmin, bool? isActive, CancellationToken ct)
    {
        var (success, message, subject) = await users.SetAccessAsync(
            id, isGatewayAdmin, isActive, SecurityUserService.ResolveSubject(User), ct);

        // Drop the cached admin snapshot so the change applies immediately.
        if (success && subject is not null)
            cache.Remove("gateway-admin:" + subject);

        TempData[success ? "Notice" : "Error"] = message;
        return RedirectToAction(nameof(Index));
    }

    /// <summary>
    /// Upserts the current caller's security record, then lists all security users.
    /// </summary>
    /// <param name="ct">Token that cancels the operation.</param>
    /// <returns>The users list view populated with the current user model.</returns>
    [HttpGet]
    public async Task<IActionResult> Index(CancellationToken ct)
    {
        await users.UpsertAsync(User, false, ct);
        var model = await users.ListUsersAsync(ct);
        return View(model);
    }
}