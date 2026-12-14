using HQ.MCPGateway.Constants;
using HQ.MCPGateway.Extensions;
using HQ.MCPGateway.Models;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace HQ.MCPGateway.Controllers;

public sealed partial class OAuthController
{
    /// <summary>
    /// Records the user's consent decision for an OAuth client and resumes the authorization request.
    /// </summary>
    /// <param name="decision">The user's choice. Only <c>approve</c> grants consent; any other value denies it.</param>
    /// <param name="originalParameters">The original OIDC parameters posted from the consent form.</param>
    /// <returns>
    /// A redirect back to the authorize endpoint, or a bad request, challenge, or problem result when the
    /// decision cannot be recorded.
    /// </returns>
    /// <remarks>
    /// Client ID and scopes come from <paramref name="originalParameters"/>, not separate form fields.
    /// A denial redirects with a <c>consent_denied</c> marker so OpenIddict returns <c>access_denied</c>.
    /// A duplicate approval is tolerated when a unique-constraint violation is detected.
    /// </remarks>
    /// <exception cref="DbUpdateException">Handled internally when persisting the consent grant fails.</exception>
    /// <seealso cref="Authorize"/>
    [HttpPost("~" + EndpointPaths.OAuthConsent)]
    [ValidateAntiForgeryToken]
    [AllowAnonymous]
    public async Task<IActionResult> Consent(string decision, [FromForm] Dictionary<string, string> originalParameters)
    {
        // Client and scope come from the original authorization request, not from
        // separate form fields, so the recorded approval matches what the client asked for.
        originalParameters ??= new Dictionary<string, string>();
        var clientId = originalParameters.GetValueOrDefault("client_id") ?? string.Empty;
        var scopes = (originalParameters.GetValueOrDefault("scope") ?? string.Empty)
            .Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var authentication =
            await HttpContext.AuthenticateAsync(AuthSchemes.Cookies);

        if (!authentication.Succeeded || authentication.Principal is null)
            return Challenge(AuthSchemes.OpenIdConnect);

        var subject = authentication.Principal.ResolveObjectIdOrNull();

        if (string.IsNullOrWhiteSpace(subject) || string.IsNullOrWhiteSpace(clientId))
            return BadRequest("The consent request is missing required identity information.");

        // Only record consent for clients registered with the authorization server (L-3).
        if (await applications.FindByClientIdAsync(clientId) is null)
            return BadRequest("The OAuth client is not registered.");

        // Resume the authorize endpoint with a denial marker so OpenIddict returns access_denied.
        if (!string.Equals(decision, "approve", StringComparison.Ordinal))
        {
            logger.LogInformation("OAuth consent denied by user for client {ClientId}.", clientId);

            var deniedParameters = new Dictionary<string, string>(originalParameters, StringComparer.Ordinal)
            {
                ["consent_denied"] = "1"
            };

            return LocalRedirect(EndpointPaths.OAuthAuthorize + BuildQuery(deniedParameters));
        }

        var consentScope = string.Join(" ", scopes.OrderBy(s => s, StringComparer.Ordinal));

        if (consentScope.Length > 200)
            return BadRequest("The consented scope set is too long to persist.");

        db.OAuthConsentGrants.Add(new OAuthConsentGrant
        {
            Subject = subject,
            ClientId = clientId,
            Scope = consentScope,
            GrantedUtc = DateTimeOffset.UtcNow
        });

        try
        {
            await db.SaveChangesAsync();
        }
        catch (DbUpdateException ex) when (IsUniqueConstraintViolation(ex))
        {
            // Unique index: an approval already exists. Detach the failed entry and continue.
            foreach (var entry in db.ChangeTracker.Entries<OAuthConsentGrant>().ToList())
                entry.State = EntityState.Detached;
        }
        catch (DbUpdateException ex)
        {
            logger.LogError(ex, "Persisting OAuth consent grant failed for client {ClientId}.", clientId);
            return Problem(
                title: "Consent could not be saved",
                detail: "The consent decision could not be persisted. Please retry.",
                statusCode: StatusCodes.Status500InternalServerError);
        }

        // Resume the original authorization request with the same OIDC parameters.
        return LocalRedirect(EndpointPaths.OAuthAuthorize + BuildQuery(originalParameters));
    }

    /// <summary>
    /// Displays the signed-in user's active OAuth consent grants.
    /// </summary>
    /// <param name="ct">Token that cancels the database query.</param>
    /// <returns>
    /// The <c>Consents</c> view populated with <see cref="ConsentManagementViewModel"/>, or a sign-in challenge
    /// when the user has no resolvable subject.
    /// </returns>
    /// <remarks>
    /// Grants are sorted on the client because <see cref="DateTimeOffset"/> ordering cannot be translated to SQLite.
    /// Client display names are resolved through <see cref="IOpenIddictApplicationManager"/>, falling back to the client ID.
    /// </remarks>
    /// <seealso cref="Consent"/>
    [HttpGet("~" + EndpointPaths.OAuthConsents)]
    [Authorize(AuthenticationSchemes = AuthSchemes.Cookies)]
    public async Task<IActionResult> Consents(CancellationToken ct)
    {
        var subject = ResolveCurrentSubjectOrNull(User);
        if (string.IsNullOrWhiteSpace(subject))
            return Challenge(AuthSchemes.OpenIdConnect);

        var grantedAfter = DateTimeOffset.UtcNow.Subtract(ConsentGrantLifetime);

        // DateTimeOffset cannot be translated to ORDER BY on SQLite, so sort on the client.
        var grants = (await db.OAuthConsentGrants
            .AsNoTracking()
            .Where(g => g.Subject == subject)
            .ToListAsync(ct))
            .OrderByDescending(g => g.GrantedUtc)
            .ToList();

        var clientIds = grants
            .Select(g => g.ClientId)
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        var clientNames = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var clientId in clientIds)
        {
            var app = await applications.FindByClientIdAsync(clientId);
            var displayName = app is null
                ? null
                : await applications.GetDisplayNameAsync(app);

            clientNames[clientId] = string.IsNullOrWhiteSpace(displayName)
                ? clientId
                : displayName!;
        }

        return View("Consents", new ConsentManagementViewModel
        {
            Grants = grants.Select(g => new ConsentGrantListItem
            {
                Id = g.Id,
                ClientId = g.ClientId,
                ClientName = clientNames.TryGetValue(g.ClientId, out var name) ? name : g.ClientId,
                Scope = g.Scope,
                GrantedUtc = g.GrantedUtc,
                IsExpired = g.GrantedUtc < grantedAfter
            }).ToList()
        });
    }

    [HttpPost("~" + EndpointPaths.OAuthConsentRevoke)]
    [ValidateAntiForgeryToken]
    [Authorize(AuthenticationSchemes = AuthSchemes.Cookies)]
    public async Task<IActionResult> RevokeConsent(int id, CancellationToken ct)
    {
        var subject = ResolveCurrentSubjectOrNull(User);
        if (string.IsNullOrWhiteSpace(subject))
            return Challenge(AuthSchemes.OpenIdConnect);

        var grant = await db.OAuthConsentGrants
            .SingleOrDefaultAsync(g => g.Id == id && g.Subject == subject, ct);

        if (grant is null)
        {
            TempData["Message"] = "Consent grant not found.";
            return RedirectToAction(nameof(Consents));
        }

        db.OAuthConsentGrants.Remove(grant);
        await db.SaveChangesAsync(ct);

        TempData["Message"] = "Consent revoked.";
        return RedirectToAction(nameof(Consents));
    }

    [HttpDelete("~" + EndpointPaths.OAuthConsentById)]
    [Authorize(AuthenticationSchemes = AuthSchemes.Cookies)]
    public async Task<IActionResult> RevokeConsentApi(int id, CancellationToken ct)
    {
        var subject = ResolveCurrentSubjectOrNull(User);
        if (string.IsNullOrWhiteSpace(subject))
            return Unauthorized();

        var deleted = await db.OAuthConsentGrants
            .Where(g => g.Id == id && g.Subject == subject)
            .ExecuteDeleteAsync(ct);

        return deleted == 1 ? NoContent() : NotFound();
    }
}
