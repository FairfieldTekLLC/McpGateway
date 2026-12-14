using System.Security.Claims;
using HQ.MCPGateway.Constants;
using HQ.MCPGateway.Data;
using HQ.MCPGateway.Extensions;
using HQ.MCPGateway.Models;
using Microsoft.EntityFrameworkCore;

namespace HQ.MCPGateway.Services;

/// <summary>
/// Manages <see cref="SecurityUser"/> records: first-sign-in creation, last-seen tracking, profile sync,
/// administrator access changes, and per-user theme preferences.
/// </summary>
/// <param name="db">The gateway database context used for all user queries and writes.</param>
/// <seealso cref="SecurityUser"/>
/// <seealso cref="GatewayDb"/>
public sealed class SecurityUserService(GatewayDb db)
{
    /// <summary>
    /// Resolves the stable subject identifier for a principal, trying the subject claim, then the Entra object id,
    /// then the name-identifier claim.
    /// </summary>
    /// <param name="principal">The authenticated user's claims principal.</param>
    /// <returns>The subject identifier, or <c>null</c> when no suitable claim exists.</returns>
    public static string? ResolveSubject(ClaimsPrincipal principal)
    {
        return principal.FindFirstValue(IdentityClaimTypes.Subject)
               ?? principal.ResolveObjectIdOrNull()
               ?? principal.FindFirstValue(ClaimTypes.NameIdentifier);
    }

    /// <summary>
    /// Creates the user on first sign-in, or updates the profile and last-seen timestamp of an existing user.
    /// Writes are throttled by <see cref="LastSeenWriteInterval"/> unless the profile changed.
    /// </summary>
    /// <param name="principal">The authenticated user's claims principal.</param>
    /// <param name="isMcpConnection"><c>true</c> to update the MCP last-seen timestamp; <c>false</c> to update the web one.</param>
    /// <param name="ct">Token used to cancel the operation.</param>
    /// <returns>The tracked user record, or <c>null</c> when the principal has no subject.</returns>
    /// <seealso cref="CreateAsync"/>
    /// <seealso cref="EnsureExistsAsync"/>
    public async Task<SecurityUser?> UpsertAsync(
        ClaimsPrincipal principal,
        bool isMcpConnection,
        CancellationToken ct)
    {
        var subject = ResolveSubject(principal);
        if (string.IsNullOrWhiteSpace(subject))
            return null;

        var user = await db.SecurityUsers
            .SingleOrDefaultAsync(x => x.Subject == subject, ct);

        if (user is null)
            return await CreateAsync(principal, subject, isMcpConnection, ct);

        var displayName = principal.FindFirstValue("name") ?? principal.Identity?.Name ?? user.DisplayName;
        var email = principal.FindFirstValue("preferred_username") ??
                    principal.FindFirstValue(ClaimTypes.Email) ?? user.Email;

        var now = DateTimeOffset.UtcNow;
        var lastSeen = isMcpConnection ? user.LastMcpSeenUtc : user.LastWebSeenUtc;
        var profileChanged = displayName != user.DisplayName || email != user.Email;

        // Skip the write when nothing changed and the timestamp is still recent.
        if (!profileChanged && lastSeen is not null && now - lastSeen < LastSeenWriteInterval)
            return user;

        user.DisplayName = displayName;
        user.Email = email;

        if (isMcpConnection)
            user.LastMcpSeenUtc = now;
        else
            user.LastWebSeenUtc = now;

        await db.SaveChangesAsync(ct);
        return user;
    }

    /// <summary>
    /// Minimum time between last-seen timestamp writes for one user. Used by <see cref="UpsertAsync"/>
    /// to avoid a database write on every request.
    /// </summary>
    private static readonly TimeSpan LastSeenWriteInterval = TimeSpan.FromMinutes(1);

    /// <summary>
    /// Returns the user for the principal, creating the record on first sign-in. Does not write for existing users.
    /// </summary>
    /// <param name="principal">The authenticated user's claims principal.</param>
    /// <param name="ct">Token used to cancel the operation.</param>
    /// <returns>A no-tracking <see cref="SecurityUser"/>, or <c>null</c> when the principal has no subject.</returns>
    /// <seealso cref="UpsertAsync"/>
    public async Task<SecurityUser?> EnsureExistsAsync(ClaimsPrincipal principal, CancellationToken ct)
    {
        var subject = ResolveSubject(principal);
        if (string.IsNullOrWhiteSpace(subject))
            return null;

        var user = await db.SecurityUsers
            .AsNoTracking()
            .SingleOrDefaultAsync(x => x.Subject == subject, ct);

        return user ?? await CreateAsync(principal, subject, null, ct);
    }

    /// <summary>
    /// Inserts a new <see cref="SecurityUser"/> with active status and no administrator rights.
    /// If a concurrent request inserts the same subject first, the existing record is returned.
    /// </summary>
    /// <param name="principal">The authenticated user's claims principal used to populate the profile.</param>
    /// <param name="subject">The subject identifier of the new user.</param>
    /// <param name="isMcpConnection"><c>true</c> for MCP, <c>false</c> for web, <c>null</c> for neither (no last-seen timestamp).</param>
    /// <param name="ct">Token used to cancel the operation.</param>
    /// <returns>The created or concurrently created user record.</returns>
    /// <exception cref="DbUpdateException">Thrown when the insert fails and no existing user can be found.</exception>
    /// <seealso cref="UpsertAsync"/>
    private async Task<SecurityUser> CreateAsync(
        ClaimsPrincipal principal,
        string subject,
        bool? isMcpConnection,
        CancellationToken ct)
    {
        var user = new SecurityUser
        {
            Subject = subject,
            DisplayName = principal.FindFirstValue("name") ?? principal.Identity?.Name,
            Email = principal.FindFirstValue("preferred_username") ?? principal.FindFirstValue(ClaimTypes.Email),
            IsActive = true,
            // Admin assignment is explicit (seed/manual), never automatic on first sign-in.
            IsGatewayAdmin = false,
            PreferredTheme = UiThemes.Light
        };

        if (isMcpConnection == true)
            user.LastMcpSeenUtc = DateTimeOffset.UtcNow;
        else if (isMcpConnection == false)
            user.LastWebSeenUtc = DateTimeOffset.UtcNow;

        db.SecurityUsers.Add(user);

        try
        {
            await db.SaveChangesAsync(ct);
            return user;
        }
        catch (DbUpdateException)
        {
            // A concurrent request may have created the same user first.
            db.Entry(user).State = EntityState.Detached;

            var existing = await db.SecurityUsers
                .SingleOrDefaultAsync(x => x.Subject == subject, ct);

            if (existing is null)
                throw;

            return existing;
        }
    }

    /// <summary>
    /// Lists all users, most recently active first. Ordering is applied in memory because SQLite cannot translate it.
    /// </summary>
    /// <param name="ct">Token used to cancel the operation.</param>
    /// <returns>A list of untracked <see cref="SecurityUser"/> records.</returns>
    public async Task<List<SecurityUser>> ListUsersAsync(CancellationToken ct)
    {
        // SQLite cannot translate DateTimeOffset expressions in ORDER BY,
        // so the ordering is applied in memory after the rows are loaded.
        var users = await db.SecurityUsers
            .AsNoTracking()
            .ToListAsync(ct);

        return users
            .OrderByDescending(x => x.LastMcpSeenUtc ?? x.LastWebSeenUtc ?? x.CreatedUtc)
            .ToList();
    }

    /// <summary>
    /// Updates the admin and/or active flag for a user. Refuses changes that would leave no active administrator
    /// or that would let the acting user remove their own access.
    /// </summary>
    /// <param name="userId">The primary key of the target user.</param>
    /// <param name="isGatewayAdmin">The new administrator flag, or <c>null</c> to leave it unchanged.</param>
    /// <param name="isActive">The new active flag, or <c>null</c> to leave it unchanged.</param>
    /// <param name="actingSubject">The subject of the administrator performing the change.</param>
    /// <param name="ct">Token used to cancel the operation.</param>
    /// <returns>A tuple with the outcome, a user-facing message, and the affected subject when known.</returns>
    public async Task<(bool Success, string Message, string? Subject)> SetAccessAsync(
        int userId,
        bool? isGatewayAdmin,
        bool? isActive,
        string? actingSubject,
        CancellationToken ct)
    {
        var user = await db.SecurityUsers.SingleOrDefaultAsync(x => x.Id == userId, ct);
        if (user is null)
            return (false, "User not found.", null);

        var newAdmin = isGatewayAdmin ?? user.IsGatewayAdmin;
        var newActive = isActive ?? user.IsActive;

        var losesAdmin = user.IsGatewayAdmin && user.IsActive && (!newAdmin || !newActive);
        if (losesAdmin)
        {
            if (string.Equals(user.Subject, actingSubject, StringComparison.Ordinal))
                return (false, "You cannot remove your own administrator access or deactivate yourself.", user.Subject);

            var otherAdmins = await db.SecurityUsers
                .CountAsync(x => x.Id != user.Id && x.IsGatewayAdmin && x.IsActive, ct);
            if (otherAdmins == 0)
                return (false, "At least one active administrator is required.", user.Subject);
        }

        user.IsGatewayAdmin = newAdmin;
        user.IsActive = newActive;
        await db.SaveChangesAsync(ct);
        return (true, $"Updated {user.DisplayName ?? user.Email ?? user.Subject}.", user.Subject);
    }

    /// <summary>
    /// Gets the user's saved UI theme, defaulting to light when the user or preference is missing.
    /// </summary>
    /// <param name="principal">The authenticated user's claims principal.</param>
    /// <param name="ct">Token used to cancel the operation.</param>
    /// <returns><see cref="UiThemes.Dark"/> or <see cref="UiThemes.Light"/>.</returns>
    /// <seealso cref="SetPreferredThemeAsync"/>
    public async Task<string> GetPreferredThemeAsync(ClaimsPrincipal principal, CancellationToken ct)
    {
        var subject = ResolveSubject(principal);
        if (string.IsNullOrWhiteSpace(subject))
            return UiThemes.Light;

        var theme = await db.SecurityUsers
            .AsNoTracking()
            .Where(x => x.Subject == subject)
            .Select(x => x.PreferredTheme)
            .SingleOrDefaultAsync(ct);

        return string.Equals(theme, UiThemes.Dark, StringComparison.OrdinalIgnoreCase)
            ? UiThemes.Dark
            : UiThemes.Light;
    }

    /// <summary>
    /// Saves the user's UI theme. Any value other than dark is normalized to light. Creates the user if missing.
    /// </summary>
    /// <param name="principal">The authenticated user's claims principal.</param>
    /// <param name="theme">The requested theme name.</param>
    /// <param name="ct">Token used to cancel the operation.</param>
    /// <seealso cref="GetPreferredThemeAsync"/>
    public async Task SetPreferredThemeAsync(ClaimsPrincipal principal, string theme, CancellationToken ct)
    {
        var normalized = string.Equals(theme, UiThemes.Dark, StringComparison.OrdinalIgnoreCase)
            ? UiThemes.Dark
            : UiThemes.Light;

        var subject = ResolveSubject(principal);
        if (string.IsNullOrWhiteSpace(subject))
            return;

        var user = await db.SecurityUsers
            .SingleOrDefaultAsync(x => x.Subject == subject, ct);

        if (user is null)
        {
            user = await CreateAsync(principal, subject, false, ct);
        }

        if (string.Equals(user.PreferredTheme, normalized, StringComparison.OrdinalIgnoreCase))
            return;

        user.PreferredTheme = normalized;
        await db.SaveChangesAsync(ct);
    }
}