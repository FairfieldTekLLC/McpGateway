using System.ComponentModel.DataAnnotations;

namespace HQ.MCPGateway.Models;

public sealed class UpstreamOAuthClient
{
    /// <summary>
    ///     Gets or sets the OAuth client record identifier.
    /// </summary>
    public int Id { get; set; }

    /// <summary>
    ///     Gets or sets the owning MCP server identifier.
    /// </summary>
    public int McpServerId { get; set; }

    /// <summary>
    ///     Gets or sets the issuer URL.
    /// </summary>
    [MaxLength(2048)]
    public string Issuer { get; set; } = "";

    /// <summary>
    ///     Gets or sets the registered client identifier.
    /// </summary>
    [MaxLength(500)]
    public string ClientId { get; set; } = "";

    /// <summary>
    ///     Gets or sets the authorization endpoint URL.
    /// </summary>
    [MaxLength(2048)]
    public string AuthorizationEndpoint { get; set; } = "";

    /// <summary>
    ///     Gets or sets the token endpoint URL.
    /// </summary>
    [MaxLength(2048)]
    public string TokenEndpoint { get; set; } = "";

    /// <summary>
    ///     Gets or sets the redirect URI used by the gateway.
    /// </summary>
    [MaxLength(2048)]
    public string RedirectUri { get; set; } = "";

    /// <summary>
    ///     Gets or sets when the client was registered in UTC.
    /// </summary>
    public DateTimeOffset RegisteredAt { get; set; }
        = DateTimeOffset.UtcNow;
}