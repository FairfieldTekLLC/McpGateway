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

public sealed partial class OAuthController : Controller
{
    private const string ServerScheme =
        OpenIddictServerAspNetCoreDefaults.AuthenticationScheme;

    // Explicit consent is remembered for this long, then user approval is requested again.
    private static readonly TimeSpan ConsentGrantLifetime = TimeSpan.FromDays(90);

    private readonly IOpenIddictApplicationManager applications;
    private readonly ITokenAcquisition tokenAcquisition;
    private readonly IConfiguration configuration;
    private readonly IOptions<GatewayOptions> gatewayOptions;
    private readonly GatewayDb db;
    private readonly ILogger<OAuthController> logger;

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

    private static string BuildQuery(IDictionary<string, string> originalParameters)
    {
        // Keeps the original OIDC parameters so the authorize request resumes unchanged.
        var pairs = originalParameters
            .Where(kv => !string.IsNullOrEmpty(kv.Key))
            .Select(kv => $"{Uri.EscapeDataString(kv.Key)}={Uri.EscapeDataString(kv.Value ?? string.Empty)}")
            .ToArray();

        return pairs.Length == 0 ? string.Empty : "?" + string.Join("&", pairs);
    }

    private static bool IsUniqueConstraintViolation(DbUpdateException ex)
    {
        if (ex.InnerException is not SqlException sql)
            return false;

        // SQL Server duplicate key errors.
        return sql.Number is 2601 or 2627;
    }

    private static string? ResolveCurrentSubjectOrNull(ClaimsPrincipal principal)
    {
        return principal.ResolveObjectIdOrNull();
    }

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
