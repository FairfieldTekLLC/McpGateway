using HQ.MCPGateway.Constants;
using HQ.MCPGateway.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace HQ.MCPGateway.Controllers;

[Authorize(AuthenticationSchemes = AuthSchemes.Cookies)]
[Route("preferences")]
public sealed class UserPreferencesController(SecurityUserService users) : Controller
{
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
