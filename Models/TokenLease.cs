using System.ComponentModel.DataAnnotations;

namespace HQ.MCPGateway.Models;

/// <summary>
///     Database-backed lease that serializes client-credentials token requests across replicas.
///     Expired leases can be taken over, so a crashed replica cannot block others indefinitely.
/// </summary>
public sealed class TokenLease
{
    /// <summary>
    ///     Gets or sets the lease key (the client-credentials cache key).
    /// </summary>
    [Key]
    [MaxLength(450)]
    public string Key { get; set; } = string.Empty;

    /// <summary>
    ///     Gets or sets the unique identifier of the replica or request that holds the lease.
    /// </summary>
    [Required]
    [MaxLength(64)]
    public string OwnerId { get; set; } = string.Empty;

    /// <summary>
    ///     Gets or sets the UTC time after which the lease may be taken over.
    /// </summary>
    public DateTimeOffset ExpiresAt { get; set; }
}
