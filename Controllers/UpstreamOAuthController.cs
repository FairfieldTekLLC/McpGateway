using HQ.MCPGateway.Constants;
using HQ.MCPGateway.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace HQ.MCPGateway.Controllers;

// Upstream OAuth tokens are user-scoped, so any authenticated user may connect
// their own account for OAuthAuthorizationCode-backed servers.
[Authorize(AuthenticationSchemes = AuthSchemes.Cookies)]
[Route(EndpointPaths.UpstreamOAuthRoute)]
public sealed class UpstreamOAuthController(
    UpstreamOAuthService upstreamOAuth,
    ILogger<UpstreamOAuthController> logger)
    : Controller
{
    [HttpGet(EndpointPaths.UpstreamOAuthStart)]
    public async Task<IActionResult> Start(
        int serverId,
        [FromQuery] string? returnUrl,
        CancellationToken ct)
    {
        try
        {
            var authorizationUrl = await upstreamOAuth.GetAuthorizationUrlAsync(
                serverId,
                User,
                returnUrl,
                ct);

            return Redirect(authorizationUrl.ToString());
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Upstream OAuth start failed for server {ServerId}", serverId);
            TempData["Message"] = $"Upstream OAuth start failed: {ex.Message}";
            return RedirectToAction("Consents", "OAuth");
        }
    }

    [HttpGet(EndpointPaths.UpstreamOAuthCallback)]
    public async Task<IActionResult> Callback(
        [FromQuery] string? code,
        [FromQuery] string? state,
        [FromQuery] string? error,
        [FromQuery] string? error_description,
        CancellationToken ct)
    {
        if (User.Identity?.IsAuthenticated != true)
            return Challenge();

        if (!string.IsNullOrWhiteSpace(error))
            return BadRequest($"Upstream OAuth returned error: {error}. {error_description}");

        if (string.IsNullOrWhiteSpace(code) || string.IsNullOrWhiteSpace(state))
            return BadRequest("Missing OAuth callback parameters.");

        try
        {
            var returnUrl = await upstreamOAuth.CompleteAuthorizationAsync(
                code,
                state,
                User,
                ct);

            if (!string.IsNullOrWhiteSpace(returnUrl))
                return LocalRedirect(returnUrl);

            TempData["Message"] = "Upstream OAuth authorization completed.";
            return RedirectToAction("Consents", "OAuth");
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Upstream OAuth callback failed");
            TempData["Message"] = $"Upstream OAuth callback failed: {ex.Message}";
            return RedirectToAction("Consents", "OAuth");
        }
    }
}
