using System.Security.Claims;
using HQ.MCPGateway.Constants;
using HQ.MCPGateway.Data;
using HQ.MCPGateway.Extensions;
using HQ.MCPGateway.Models;
using Microsoft.EntityFrameworkCore;

namespace HQ.MCPGateway.Services;

public sealed class SecurityUserService(GatewayDb db)
{
    public static string? ResolveSubject(ClaimsPrincipal principal)
    {
        return principal.FindFirstValue(IdentityClaimTypes.Subject)
               ?? principal.ResolveObjectIdOrNull()
               ?? principal.FindFirstValue(ClaimTypes.NameIdentifier);
    }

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

    // Minimum time between last-seen timestamp writes for one user.
    private static readonly TimeSpan LastSeenWriteInterval = TimeSpan.FromMinutes(1);

    // Returns the user, creating the record on first sign-in. Does not write for existing users.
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