using HQ.MCPGateway.Constants;
using HQ.MCPGateway.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace HQ.MCPGateway.Controllers;

[Authorize(AuthenticationSchemes = AuthSchemes.Cookies)]
/// <summary>
/// Stores the signed-in user's preferences, such as the UI theme.
/// </summary>
/// <param name="users">Service that persists per-user preferences.</param>
/// <seealso cref="SecurityUserService"/>
[Authorize(AuthenticationSchemes = AuthSchemes.Cookies)]
[Route("preferences")]
public sealed class UserPreferencesController(SecurityUserService users) : Controller
{
    /// <summary>
    /// Saves the user's preferred theme and redirects to a validated local URL.
    /// </summary>
    /// <param name="theme">The theme name to store.</param>
    /// <param name="returnUrl">Optional local URL to redirect to. Non-local URLs are ignored.</param>
    /// <param name="ct">Token that cancels the save.</param>
    /// <returns>A local redirect to <paramref name="returnUrl"/>, or a redirect to <c>Servers/Index</c>.</returns>
    /// <seealso cref="SecurityUserService.SetPreferredThemeAsync"/>
    [HttpPost("theme")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Theme(string theme, string? returnUrl, CancellationToken ct)
    {
        await users.SetPreferredThemeAsync(User, theme, ct);

        if (!string.IsNullOrWhiteSpace(returnUrl) && Url.IsLocalUrl(returnUrl))
            return LocalRedirect(returnUrl);

        return RedirectToAction("Index", "Servers");
    }
}
