using System.ComponentModel.DataAnnotations;
using HQ.MCPGateway.Constants;

namespace HQ.MCPGateway.Models;

/// <summary>
/// Form model for creating or editing an <see cref="McpServer"/>. Validation attributes mirror the entity.
/// </summary>
public sealed class ServerEditorViewModel
{
    public int Id { get; set; }

    [Required]
    [MaxLength(120)]
    public string Name { get; set; } = "";

    [Required]
    [HttpUrl]
    [MaxLength(2048)]
    public string Endpoint { get; set; } = "";

    public bool Enabled { get; set; } = true;

    public AuthenticationKind Authentication { get; set; } = AuthenticationKind.None;

    [HttpsUrl]
    public string? TokenEndpoint { get; set; }

    public string? ClientId { get; set; }

    public string? Scope { get; set; }

    [RegularExpression(
        SecretNames.EnvironmentVariablePattern,
        ErrorMessage = "Secret name must start with MCPGATEWAY_SECRET_ and contain only letters, numbers, or underscore.")]
    public string? CredentialSecretName { get; set; }

    public string? HeaderName { get; set; }
}
