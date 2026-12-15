using System.ComponentModel.DataAnnotations;
using HQ.MCPGateway.Constants;

namespace HQ.MCPGateway.Models;

/// <summary>
/// An upstream MCP server registered with the gateway. Each server exposes zero or more <see cref="McpTool"/> entries and is protected by the authentication mode in <see cref="Authentication"/>.
/// </summary>
/// <remarks>
/// Persisted by <c>GatewayDb</c>. Discovery and dispatch are handled by <c>GatewayService</c>; credentials are resolved from environment variables named by <see cref="CredentialSecretName"/>.
/// </remarks>
public class McpServer
{
    /// <summary>
    ///     Gets or sets the server identifier.
    /// </summary>
    public int Id { get; set; }

    /// <summary>
    ///     Gets or sets the display name for the MCP server.
    /// </summary>
    [Required]
    [MaxLength(120)]
    public string Name { get; set; } = "";

    /// <summary>
    ///     Gets or sets the upstream server endpoint URL.
    /// </summary>
    [Required]
    [HttpUrl]
    [MaxLength(2048)]
    public string Endpoint { get; set; } = "";

    /// <summary>
    ///     Gets or sets a value indicating whether this server is enabled.
    /// </summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    ///     Gets or sets the configured authentication mode.
    /// </summary>
    public AuthenticationKind Authentication { get; set; } = AuthenticationKind.None;

    /// <summary>
    ///     Gets or sets the token endpoint used for OAuth flows.
    /// </summary>
    [HttpsUrl]
    public string? TokenEndpoint { get; set; }

    /// <summary>
    ///     Gets or sets the OAuth client identifier for upstream authentication.
    /// </summary>
    public string? ClientId { get; set; }

    /// <summary>
    ///     Gets or sets the OAuth scope requested for upstream calls.
    /// </summary>
    public string? Scope { get; set; }

    /// <summary>
    ///     Gets or sets the secret name used to resolve credentials.
    /// </summary>
    [RegularExpression(
        SecretNames.EnvironmentVariablePattern,
        ErrorMessage = "Secret name must start with MCPGATEWAY_SECRET_ and contain only letters, numbers, or underscore.")]
    public string? CredentialSecretName { get; set; }

    /// <summary>
    ///     Gets or sets the custom header name for API key style authentication.
    /// </summary>
    public string? HeaderName { get; set; }

    /// <summary>
    ///     Gets or sets the registered tools for this server.
    /// </summary>
    public List<McpTool> Tools { get; set; } = [];
}

/// <summary>
/// Lists the upstream authentication modes supported for an <see cref="McpServer"/>.
/// </summary>
public enum AuthenticationKind
{
    /// <summary>No credentials are sent upstream.</summary>
    None,

    /// <summary>An API key is sent in the header named by <see cref="McpServer.HeaderName"/>.</summary>
    ApiKey,

    /// <summary>A static bearer token is sent in the Authorization header.</summary>
    BearerToken,

    /// <summary>An OAuth client-credentials token is requested from <see cref="McpServer.TokenEndpoint"/>.</summary>
    OAuthClientCredentials,

    /// <summary>The caller's Entra token is exchanged on behalf of the user (On-Behalf-Of flow).</summary>
    EntraObo = 5
}

/// <summary>
/// A tool published by an <see cref="McpServer"/>. Access is controlled per principal through <see cref="ToolGrant"/> entries.
/// </summary>
public class McpTool
{
    /// <summary>
    ///     Gets or sets the tool identifier.
    /// </summary>
    public int Id { get; set; }

    /// <summary>
    ///     Gets or sets the owning MCP server identifier.
    /// </summary>
    public int McpServerId { get; set; }

    /// <summary>
    ///     Gets or sets the owning MCP server entity.
    /// </summary>
    public McpServer Server { get; set; } = null!;

    /// <summary>
    ///     Gets or sets the tool name exposed by the upstream server.
    /// </summary>
    [Required]
    public string Name { get; set; } = "";

    /// <summary>
    ///     Gets or sets the human-readable tool description.
    /// </summary>
    public string Description { get; set; } = "";

    /// <summary>
    ///     Gets or sets the JSON schema describing tool input.
    /// </summary>
    public string InputSchemaJson { get; set; } = "{}";

    /// <summary>
    ///     Gets or sets a value indicating whether this tool is enabled.
    /// </summary>
    public bool Enabled { get; set; } = true;
}

/// <summary>
/// Grants or denies one Entra principal access to one <see cref="McpTool"/>.
/// </summary>
public class ToolGrant
{
    /// <summary>
    ///     Gets or sets the grant identifier.
    /// </summary>
    public int Id { get; set; }

    /// <summary>
    ///     Gets or sets the target tool identifier.
    /// </summary>
    public int McpToolId { get; set; }

    /// <summary>
    ///     Gets or sets the Entra principal object identifier.
    /// </summary>
    public string PrincipalObjectId { get; set; } = "";

    /// <summary>
    ///     Gets or sets a value indicating whether access is allowed.
    /// </summary>
    public bool Allowed { get; set; }
}

/// <summary>
/// Records a change to a <see cref="ToolGrant"/>: who made it, for whom, and the before/after state.
/// </summary>
public class GrantAudit
{
    public long Id { get; set; }

    public DateTimeOffset OccurredAt { get; set; } = DateTimeOffset.UtcNow;

    /// <summary>Subject of the administrator who made the change.</summary>
    [MaxLength(450)]
    public string ActorSubject { get; set; } = "";

    /// <summary>Display name or email of the administrator at the time of the change.</summary>
    [MaxLength(200)]
    public string? ActorName { get; set; }

    /// <summary>Object id of the principal whose access changed.</summary>
    [MaxLength(450)]
    public string TargetPrincipalObjectId { get; set; } = "";

    public int McpToolId { get; set; }

    /// <summary>Snapshot of "server / tool" so history survives renames and deletes.</summary>
    [MaxLength(400)]
    public string ToolName { get; set; } = "";

    /// <summary>Null when no grant row existed before.</summary>
    public bool? PreviousAllowed { get; set; }

    public bool NewAllowed { get; set; }
}

/// <summary>
/// An audit record for a gateway action, such as a tool execution
/// </summary>
public class ExecutionAudit
{
    /// <summary>
    ///     Gets or sets the audit event identifier.
    /// </summary>
    public long Id { get; set; }

    /// <summary>
    ///     Gets or sets when the event occurred in UTC.
    /// </summary>
    public DateTimeOffset OccurredAt { get; set; } = DateTimeOffset.UtcNow;

    /// <summary>
    ///     Gets or sets the acting principal object identifier.
    /// </summary>
    public string PrincipalObjectId { get; set; } = "";

    /// <summary>
    ///     Gets or sets the optional tool identifier involved in the event.
    /// </summary>
    public int? ToolId { get; set; }

    /// <summary>
    ///     Gets or sets a value indicating whether execution succeeded.
    /// </summary>
    public bool Success { get; set; }

    /// <summary>
    ///     Gets or sets a normalized event code (for example: TOOL_EXECUTION_FAILED).
    /// </summary>
    [MaxLength(120)]
    public string? EventCode { get; set; }

    /// <summary>
    ///     Gets or sets the optional normalized error code used by legacy paths.
    /// </summary>
    [MaxLength(120)]
    public string? ErrorCode { get; set; }

    /// <summary>
    ///     Gets or sets the optional error type/classification (for example: InvalidOperationException).
    /// </summary>
    [MaxLength(200)]
    public string? ErrorType { get; set; }

    /// <summary>
    ///     Gets or sets the optional client-supplied idempotency key for tool executions.
    /// </summary>
    [MaxLength(200)]
    public string? IdempotencyKey { get; set; }

    /// <summary>
    ///     Gets or sets the request correlation ID that produced this audit row.
    /// </summary>
    [MaxLength(128)]
    public string? CorrelationId { get; set; }

    /// <summary>
    ///     Gets or sets the serialized downstream result of a successful idempotent execution.
    /// </summary>
    public string? ResultJson { get; set; }

    /// <summary>
    ///     Gets or sets optional structured audit context payload in JSON.
    /// </summary>
    public string? ContextJson { get; set; }

    /// <summary>
    ///     Gets or sets how long the upstream tool call took, in milliseconds. Null when no call was made.
    /// </summary>
    public long? DurationMs { get; set; }

    /// <summary>
    ///     Gets or sets the size of the tool arguments JSON sent upstream, in UTF-8 bytes.
    /// </summary>
    public long? RequestBytes { get; set; }

    /// <summary>
    ///     Gets or sets the size of the tool result JSON returned by the upstream server, in UTF-8 bytes.
    /// </summary>
    public long? ResponseBytes { get; set; }

    /// <summary>
    ///     Gets or sets whether the upstream server answered the call (a result or an explicit rejection).
    ///     False for timeouts, connection errors and 5xx responses. Null when no call outcome was recorded.
    /// </summary>
    public bool? UpstreamResponded { get; set; }
}

/// <summary>
///     Records that a user approved an explicit-consent OAuth client for a scope.
/// </summary>
public sealed class OAuthConsentGrant
{
    public int Id { get; set; }

    [Required]
    [MaxLength(200)]
    public string Subject { get; set; } = "";

    [Required]
    [MaxLength(200)]
    public string ClientId { get; set; } = "";

    [Required]
    [MaxLength(200)]
    public string Scope { get; set; } = "";

    public DateTimeOffset GrantedUtc { get; set; }
}

public class SecurityUser
{
    /// <summary>
    ///     Gets or sets the security user identifier.
    /// </summary>
    public int Id { get; set; }

    /// <summary>
    ///     Gets or sets the stable subject identifier.
    /// </summary>
    [Required]
    [MaxLength(200)]
    public string Subject { get; set; } = "";

    /// <summary>
    ///     Gets or sets the display name.
    /// </summary>
    [MaxLength(200)]
    public string? DisplayName { get; set; }

    /// <summary>
    ///     Gets or sets the email address.
    /// </summary>
    [MaxLength(256)]
    public string? Email { get; set; }

    /// <summary>
    ///     Gets or sets a value indicating whether this user is active.
    /// </summary>
    public bool IsActive { get; set; } = true;

    /// <summary>
    ///     Gets or sets a value indicating whether this user is a gateway administrator.
    /// </summary>
    public bool IsGatewayAdmin { get; set; }

    /// <summary>
    ///     Gets or sets when this user was created in UTC.
    /// </summary>
    public DateTimeOffset CreatedUtc { get; set; } = DateTimeOffset.UtcNow;

    /// <summary>
    ///     Gets or sets when this user was last seen on the web UI in UTC.
    /// </summary>
    public DateTimeOffset? LastWebSeenUtc { get; set; }

    /// <summary>
    ///     Gets or sets when this user was last seen on MCP endpoints in UTC.
    /// </summary>
    public DateTimeOffset? LastMcpSeenUtc { get; set; }

    /// <summary>
    ///     Gets or sets the user's preferred UI theme.
    /// </summary>
    [MaxLength(10)]
    public string PreferredTheme { get; set; } = UiThemes.Light;
}