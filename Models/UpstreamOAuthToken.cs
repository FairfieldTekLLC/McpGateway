using System.ComponentModel.DataAnnotations;

namespace HQ.MCPGateway.Models;

public sealed class UpstreamOAuthToken
{
    /// <summary>
    ///     Gets or sets the token record identifier.
    /// </summary>
    public long Id { get; set; }

    /// <summary>
    ///     Gets or sets the owning MCP server identifier.
    /// </summary>
    public int McpServerId { get; set; }

    /// <summary>
    ///     Gets or sets the principal object identifier associated with this token.
    /// </summary>
    [MaxLength(100)]
    public string PrincipalObjectId { get; set; } = "";

    /// <summary>
    ///     Gets or sets the Entra tenant identifier associated with this token.
    /// </summary>
    [MaxLength(100)]
    public string TenantId { get; set; } = "";

    /// <summary>
    ///     Gets or sets the encrypted access token value.
    /// </summary>
    public string EncryptedAccessToken { get; set; } = "";

    /// <summary>
    ///     Gets or sets the encrypted refresh token value.
    /// </summary>
    public string? EncryptedRefreshToken { get; set; }

    /// <summary>
    ///     Gets or sets the UTC access-token expiration timestamp.
    /// </summary>
    public DateTimeOffset ExpiresAt { get; set; }

    /// <summary>
    ///     Gets or sets the granted scope string.
    /// </summary>
    [MaxLength(2048)]
    public string Scope { get; set; } = "";

    /// <summary>
    ///     Gets or sets the SQL Server row version used to detect concurrent updates.
    /// </summary>
    [Timestamp]
    public byte[] RowVersion { get; set; } = [];
}