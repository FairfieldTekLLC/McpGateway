using HQ.MCPGateway.Models;
using Microsoft.EntityFrameworkCore;

namespace HQ.MCPGateway.Data;

public sealed class GatewayDb(
    DbContextOptions<GatewayDb> options
) : DbContext(options)
{
    /// <summary>
    ///     Gets the configured MCP servers.
    /// </summary>
    public DbSet<McpServer> Servers => Set<McpServer>();

    /// <summary>
    ///     Gets the discovered tools for registered servers.
    /// </summary>
    public DbSet<McpTool> Tools => Set<McpTool>();

    /// <summary>
    ///     Gets principal-based tool grants.
    /// </summary>
    public DbSet<ToolGrant> Grants => Set<ToolGrant>();

    /// <summary>
    ///     Gets execution audit entries.
    /// </summary>
    public DbSet<ExecutionAudit> Audits => Set<ExecutionAudit>();

    /// <summary>
    ///     Gets gateway security users.
    /// </summary>
    public DbSet<SecurityUser> SecurityUsers => Set<SecurityUser>();

    /// <summary>
    ///     Gets upstream OAuth client registrations by server.
    /// </summary>
    public DbSet<UpstreamOAuthClient> UpstreamOAuthClients
        => Set<UpstreamOAuthClient>();

    /// <summary>
    ///     Gets encrypted upstream OAuth token cache entries.
    /// </summary>
    public DbSet<UpstreamOAuthToken> UpstreamOAuthTokens
        => Set<UpstreamOAuthToken>();

    /// <summary>
    ///     Gets single-use upstream OAuth state nonces for callback replay protection.
    /// </summary>
    public DbSet<UpstreamOAuthStateNonce> UpstreamOAuthStateNonces
        => Set<UpstreamOAuthStateNonce>();

    /// <summary>
    ///     Gets user consent decisions for explicit-consent OAuth clients.
    /// </summary>
    public DbSet<OAuthConsentGrant> OAuthConsentGrants
        => Set<OAuthConsentGrant>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);

        // Existing MCP gateway entities
        builder.Entity<McpTool>()
            .HasIndex(x => new
            {
                x.McpServerId,
                x.Name
            })
            .IsUnique();

        builder.Entity<ToolGrant>()
            .HasIndex(x => new
            {
                x.McpToolId,
                x.PrincipalObjectId
            })
            .IsUnique();

        builder.Entity<SecurityUser>(entity =>
        {
            entity.ToTable("SecurityUsers");

            entity.HasIndex(x => x.Subject)
                .IsUnique();
        });

        builder.Entity<UpstreamOAuthClient>(entity =>
        {
            entity.HasIndex(x => x.McpServerId)
                .IsUnique();

            entity.HasOne<McpServer>()
                .WithMany()
                .HasForeignKey(x => x.McpServerId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<UpstreamOAuthToken>(entity =>
        {
            entity.HasIndex(x => new
            {
                x.McpServerId,
                x.TenantId,
                x.PrincipalObjectId
            }).IsUnique();

            entity.HasOne<McpServer>()
                .WithMany()
                .HasForeignKey(x => x.McpServerId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<UpstreamOAuthStateNonce>(entity =>
        {
            entity.HasKey(x => x.Nonce);
            entity.HasIndex(x => x.ExpiresUtc);
            entity.HasOne<McpServer>()
                .WithMany()
                .HasForeignKey(x => x.McpServerId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<OAuthConsentGrant>(entity =>
        {
            entity.HasIndex(x => new { x.Subject, x.ClientId, x.Scope })
                .IsUnique();
        });

        builder.Entity<ExecutionAudit>(entity =>
        {
            entity.HasIndex(x => x.OccurredAt);
            entity.Property(x => x.EventCode).HasMaxLength(120);
            entity.Property(x => x.ErrorCode).HasMaxLength(120);
            entity.Property(x => x.ErrorType).HasMaxLength(200);
            entity.Property(x => x.IdempotencyKey).HasMaxLength(200);
            entity.Property(x => x.PrincipalObjectId).HasMaxLength(450);

            // Reserves a client idempotency key per principal and tool. Rows without a key are unaffected.
            entity.HasIndex(x => new { x.PrincipalObjectId, x.ToolId, x.IdempotencyKey })
                .IsUnique()
                .HasFilter("[IdempotencyKey] IS NOT NULL");
        });

        // Register OpenIddict entities
        builder.UseOpenIddict();
    }
}