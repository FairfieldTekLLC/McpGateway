using HQ.MCPGateway.Models;
using Microsoft.EntityFrameworkCore;

namespace HQ.MCPGateway.Data;

/// <summary>
/// The Entity Framework Core database context for the gateway. It stores servers, tools, grants,
/// audits, security users, consent decisions, application settings, and OpenIddict entities.
/// </summary>
/// <param name="options">The context options, including the provider and connection string.</param>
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
    ///     Gets the history of tool grant changes.
    /// </summary>
    public DbSet<GrantAudit> GrantAudits => Set<GrantAudit>();

    /// <summary>
    ///     Gets execution audit entries.
    /// </summary>
    public DbSet<ExecutionAudit> Audits => Set<ExecutionAudit>();

    /// <summary>
    ///     Gets gateway security users.
    /// </summary>
    public DbSet<SecurityUser> SecurityUsers => Set<SecurityUser>();

    /// <summary>
    ///     Gets user consent decisions for explicit-consent OAuth clients.
    /// </summary>
    public DbSet<OAuthConsentGrant> OAuthConsentGrants
        => Set<OAuthConsentGrant>();

    /// <summary>
    ///     Gets application settings persisted in the database (everything except the connection string).
    /// </summary>
    public DbSet<AppSetting> AppSettings => Set<AppSetting>();

    /// <summary>
    ///     Gets cross-replica leases that serialize client-credentials token requests.
    /// </summary>
    public DbSet<TokenLease> TokenLeases => Set<TokenLease>();

    /// <summary>
    ///     Gets recorded exceptions (table <c>exceptions</c>).
    /// </summary>
    public DbSet<ExceptionRecord> Exceptions => Set<ExceptionRecord>();

    /// <summary>
    /// Configures table names, keys, indexes, length limits, and value conversions for all entities.
    /// </summary>
    /// <param name="builder">The model builder used to configure the entity mappings.</param>
    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);

        builder.Entity<AppSetting>(entity =>
        {
            entity.ToTable("AppSettings");
            entity.HasKey(x => x.Key);
            entity.Property(x => x.Key).HasMaxLength(450);
        });

        builder.Entity<ExceptionRecord>(entity =>
        {
            entity.ToTable("exceptions");
            entity.HasKey(x => x.Id);
            entity.HasIndex(x => x.OccurredUtc);
            entity.HasIndex(x => x.CorrelationId);
        });

        builder.Entity<TokenLease>(entity =>
        {
            entity.ToTable("TokenLeases");
            entity.HasKey(x => x.Key);
            entity.Property(x => x.Key).HasMaxLength(450);
            entity.Property(x => x.OwnerId).HasMaxLength(64).IsRequired();
        });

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

        builder.Entity<GrantAudit>(entity =>
        {
            entity.HasIndex(x => x.TargetPrincipalObjectId);
            entity.HasIndex(x => x.ActorSubject);
        });

        builder.Entity<SecurityUser>(entity =>
        {
            entity.ToTable("SecurityUsers");

            entity.HasIndex(x => x.Subject)
                .IsUnique();
        });

        builder.Entity<OAuthConsentGrant>(entity =>
        {
            entity.HasIndex(x => new { x.Subject, x.ClientId, x.Scope })
                .IsUnique();
        });

        builder.Entity<ExecutionAudit>(entity =>
        {
            entity.HasIndex(x => x.OccurredAt);
            entity.HasIndex(x => x.CorrelationId);

            // SQLite cannot translate DateTimeOffset ordering, so it stores UTC DateTime values.
            // SQL Server keeps its native datetimeoffset column, which is what the migrations created.
            if (Database.IsSqlite())
            {
                entity.Property(x => x.OccurredAt)
                    .HasConversion(
                        v => v.UtcDateTime,
                        v => new DateTimeOffset(DateTime.SpecifyKind(v, DateTimeKind.Utc)));
            }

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