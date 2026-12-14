using System.Security.Claims;
using HQ.MCPGateway.Configuration;
using HQ.MCPGateway.Data;
using HQ.MCPGateway.Extensions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.Identity.Web;
using OpenIddict.Abstractions;
using OpenIddict.Server.AspNetCore;

namespace HQ.MCPGateway.Controllers;

using static OpenIddict.Abstractions.OpenIddictConstants;

/// <summary>
/// Hosts the OpenIddict authorization, consent, and token endpoints for the gateway.
/// </summary>
/// <remarks>
/// Split across partial files: <c>OAuthController.Authorize.cs</c>, <c>OAuthController.Consent.cs</c>,
/// and <c>OAuthController.Token.cs</c>. Client lookups use <see cref="IOpenIddictApplicationManager"/>,
/// and consent decisions are persisted in <see cref="GatewayDb"/>.
/// </remarks>
public sealed partial class OAuthController : Controller
{
    /// <summary>
    /// Authentication scheme name for the OpenIddict server, used when issuing or rejecting OAuth responses.
    /// </summary>
    private const string ServerScheme =
        OpenIddictServerAspNetCoreDefaults.AuthenticationScheme;

    // Explicit consent is remembered for this long, then user approval is requested again.
    /// <summary>
    /// How long an explicit consent approval remains valid before the user is asked again.
    /// </summary>
    private static readonly TimeSpan ConsentGrantLifetime = TimeSpan.FromDays(90);

    /// <summary>Application manager used to look up registered OAuth clients.</summary>
    private readonly IOpenIddictApplicationManager applications;

    /// <summary>Acquires downstream tokens for the signed-in user.</summary>
    private readonly ITokenAcquisition tokenAcquisition;

    /// <summary>Application configuration source.</summary>
    private readonly IConfiguration configuration;

    /// <summary>Gateway options, including OAuth settings.</summary>
    private readonly IOptions<GatewayOptions> gatewayOptions;

    /// <summary>Database context that stores consent grants.</summary>
    private readonly GatewayDb db;

    /// <summary>Logger for consent and OAuth diagnostics.</summary>
    private readonly ILogger<OAuthController> logger;

    /// <summary>
    /// Initializes the controller with its OAuth, configuration, and persistence dependencies.
    /// </summary>
    /// <param name="applications">OpenIddict application manager.</param>
    /// <param name="tokenAcquisition">Token acquisition service for downstream calls.</param>
    /// <param name="configuration">Application configuration.</param>
    /// <param name="gatewayOptions">Gateway options.</param>
    /// <param name="db">Database context for consent grants.</param>
    /// <param name="logger">Logger instance.</param>
    public OAuthController(
        IOpenIddictApplicationManager applications,
        ITokenAcquisition tokenAcquisition,
        IConfiguration configuration,
        IOptions<GatewayOptions> gatewayOptions,
        GatewayDb db,
        ILogger<OAuthController> logger)
    {
        this.applications = applications;
        this.tokenAcquisition = tokenAcquisition;
        this.configuration = configuration;
        this.gatewayOptions = gatewayOptions;
        this.db = db;
        this.logger = logger;
    }

    /// <summary>
    /// Builds a URL query string from the original OIDC parameters so the authorize request resumes unchanged.
    /// </summary>
    /// <param name="originalParameters">Parameters to encode; entries with empty keys are skipped.</param>
    /// <returns>A leading <c>?</c> followed by escaped <c>key=value</c> pairs, or an empty string when none remain.</returns>
    private static string BuildQuery(IDictionary<string, string> originalParameters)
    {
        // Keeps the original OIDC parameters so the authorize request resumes unchanged.
        var pairs = originalParameters
            .Where(kv => !string.IsNullOrEmpty(kv.Key))
            .Select(kv => $"{Uri.EscapeDataString(kv.Key)}={Uri.EscapeDataString(kv.Value ?? string.Empty)}")
            .ToArray();

        return pairs.Length == 0 ? string.Empty : "?" + string.Join("&", pairs);
    }

    /// <summary>
    /// Determines whether a database update failed because of a unique-key violation.
    /// </summary>
    /// <param name="ex">The update exception to inspect.</param>
    /// <returns><c>true</c> for SQL Server duplicate-key errors (2601, 2627); otherwise <c>false</c>.</returns>
    /// <seealso cref="SqlException"/>
    private static bool IsUniqueConstraintViolation(DbUpdateException ex)
    {
        if (ex.InnerException is not SqlException sql)
            return false;

        // SQL Server duplicate key errors.
        return sql.Number is 2601 or 2627;
    }

    /// <summary>
    /// Resolves the Entra object ID of the current user, if present.
    /// </summary>
    /// <param name="principal">The user principal to inspect.</param>
    /// <returns>The object ID, or <c>null</c> when the claim is missing.</returns>
    private static string? ResolveCurrentSubjectOrNull(ClaimsPrincipal principal)
    {
        return principal.ResolveObjectIdOrNull();
    }

    /// <summary>
    /// Creates a Forbid result that returns an OAuth error to the OpenIddict server.
    /// </summary>
    /// <param name="error">OAuth error code, such as <c>access_denied</c>.</param>
    /// <param name="description">Human-readable error description.</param>
    /// <returns>A forbid result carrying the error and description properties.</returns>
    private IActionResult OAuthError(
        string error,
        string description)
    {
        return Forbid(
            new AuthenticationProperties(
                new Dictionary<string, string?>
                {
                    [OpenIddictServerAspNetCoreConstants.Properties.Error] = error,
                    [OpenIddictServerAspNetCoreConstants.Properties.ErrorDescription] = description
                }),
            ServerScheme);
    }
}
