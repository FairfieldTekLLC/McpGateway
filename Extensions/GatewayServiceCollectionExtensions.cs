using HQ.MCPGateway.Configuration;
using HQ.MCPGateway.Constants;
using HQ.MCPGateway.Data;
using HQ.MCPGateway.Services;
using HQ.MCPGateway.Setup;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Identity.Web;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using OpenIddict.Server;
using OpenIddict.Validation;
using System.Threading.Tasks;
using Microsoft.Identity.Web.TokenCacheProviders.Distributed;

namespace HQ.MCPGateway.Extensions;

/// <summary>
/// Extension methods that register the gateway's OpenIddict authorization server, cookie/OIDC authentication, authorization policies, and outbound HTTP clients.
/// </summary>
public static class GatewayServiceCollectionExtensions
{
    /// <summary>
    /// Registers OpenIddict core, server, and validation services for authorization-code and refresh-token flows with PKCE.
    /// </summary>
    /// <param name="services">The service collection to configure.</param>
    /// <param name="gatewayOptions">Gateway options that supply the issuer URL, MCP resource, and registration endpoint.</param>
    /// <param name="oauthOptions">OAuth options that supply the signing and encryption certificate data.</param>
    /// <param name="contentRoot">The application content root. Reserved for certificate path resolution.</param>
    /// <param name="isDevelopment">True when running in the Development environment.</param>
    /// <returns>The same service collection, to allow chaining.</returns>
    /// <remarks>
    /// Access tokens last 30 minutes and refresh tokens last seven days. Resource permissions are ignored, and the MCP scope is registered.
    /// </remarks>
    public static IServiceCollection AddGatewayOAuth(
        this IServiceCollection services,
        GatewayOptions gatewayOptions,
        OAuthOptions oauthOptions,
        string contentRoot,
        bool isDevelopment)
    {
        services.AddOpenIddict()
            .AddCore(options =>
            {
                options.UseEntityFrameworkCore()
                    .UseDbContext<GatewayDb>();
            })
            .AddServer(options =>
            {
                options.SetIssuer(new Uri(gatewayOptions.BaseUrl));
                options.SetAuthorizationEndpointUris(EndpointPaths.OAuthAuthorize);
                options.SetTokenEndpointUris(EndpointPaths.OAuthToken);

                options.AllowAuthorizationCodeFlow()
                    .RequireProofKeyForCodeExchange();
                options.AllowRefreshTokenFlow();

                options.RegisterScopes(McpConstants.Scope, "offline_access");
                options.RegisterResources(gatewayOptions.McpResource);
                options.IgnoreResourcePermissions();

                options.SetAccessTokenLifetime(TimeSpan.FromMinutes(30));
                options.SetRefreshTokenLifetime(TimeSpan.FromDays(7));

                // Tolerate client retries / concurrent refreshes so a reused refresh token
                // does not revoke the whole token chain and force a manual re-sign-in.
                options.SetRefreshTokenReuseLeeway(TimeSpan.FromMinutes(2));

                var signingCertificate = OAuthCertificateLoader.LoadBase64(
                    oauthOptions.SigningCertificateData, oauthOptions.SigningCertificatePassword, "Signing");
                var encryptionCertificate = OAuthCertificateLoader.LoadBase64(
                    oauthOptions.EncryptionCertificateData, oauthOptions.EncryptionCertificatePassword, "Encryption");

                options.AddSigningCertificate(signingCertificate);
                options.AddEncryptionCertificate(encryptionCertificate);

                options.AddEventHandler<OpenIddictServerEvents.HandleConfigurationRequestContext>(configuration =>
                {
                    configuration.UseInlineHandler(context =>
                    {
                        context.Metadata["registration_endpoint"] = gatewayOptions.OAuthRegistrationEndpoint;
                        return default;
                    });
                });

                options.UseAspNetCore()
                    .EnableAuthorizationEndpointPassthrough()
                    .EnableTokenEndpointPassthrough();

                // Log every authorization and token rejection.
                options.AddEventHandler<OpenIddictServerEvents.ApplyAuthorizationResponseContext>(builder =>
                    builder.UseSingletonHandler<OpenIddictRejectionLogger>());
                options.AddEventHandler<OpenIddictServerEvents.ApplyTokenResponseContext>(builder =>
                    builder.UseSingletonHandler<OpenIddictRejectionLogger>());
            })
            .AddValidation(options =>
            {
                options.UseLocalServer();
                options.AddAudiences(gatewayOptions.McpResource);
                options.UseAspNetCore();

                // Log every rejected MCP access token / missing-token challenge.
                options.AddEventHandler<OpenIddictValidationEvents.ProcessChallengeContext>(builder =>
                    builder.UseSingletonHandler<OpenIddictRejectionLogger>());
            });

        return services;
    }

    /// <summary>
    /// Configures cookie authentication with Entra OpenID Connect sign-in, the Gateway.Admin and McpApiAccess authorization policies, and the access-denied path.
    /// </summary>
    /// <param name="services">The service collection to configure.</param>
    /// <param name="configuration">The application configuration. The <c>AzureAd</c> section supplies Entra settings.</param>
    /// <param name="gatewayOptions">Gateway options. Reserved for future use by this method.</param>
    /// <returns>The same service collection, to allow chaining.</returns>
    /// <remarks>
    /// OIDC uses the authorization-code flow with PKCE, and tokens are not saved in the cookie.
    /// </remarks>
    public static IServiceCollection AddGatewayAuthentication(
        this IServiceCollection services,
        IConfiguration configuration,
        GatewayOptions gatewayOptions)
    {
        services.AddAuthentication(options =>
            {
                options.DefaultScheme = AuthSchemes.Cookies;
                options.DefaultChallengeScheme = AuthSchemes.OpenIdConnect;
            })
            .AddMicrosoftIdentityWebApp(
                configuration.GetSection("AzureAd"),
                cookieScheme: AuthSchemes.Cookies,
                openIdConnectScheme: AuthSchemes.OpenIdConnect)
            .EnableTokenAcquisitionToCallDownstreamApi()
            .AddDistributedTokenCaches();

        // Keep upstream Entra tokens (including the MSAL refresh token) cached long enough
        // that sessions survive weekends without a manual re-sign-in.
        services.Configure<MsalDistributedTokenCacheAdapterOptions>(options =>
        {
            options.SlidingExpiration = TimeSpan.FromDays(14);
            options.AbsoluteExpirationRelativeToNow = TimeSpan.FromDays(90);
        });

        services.Configure<OpenIdConnectOptions>(
            AuthSchemes.OpenIdConnect,
            options =>
            {
                options.ResponseType = OpenIdConnectResponseType.Code;
                options.UsePkce = true;
                options.SaveTokens = false;
            });

        services.AddAuthorization(options =>
        {
            // Any endpoint without its own [Authorize]/[AllowAnonymous] requires a signed-in user.
            // Uses the default scheme (cookies); unauthenticated browsers are challenged to Entra.
            options.FallbackPolicy = new AuthorizationPolicyBuilder()
                .RequireAuthenticatedUser()
                .Build();

            options.AddPolicy(AuthorizationPolicies.GatewayAdmin, policy =>
            {
                policy.RequireAuthenticatedUser();
                policy.RequireRole("Gateway.Admin");
            });

            options.AddPolicy(AuthorizationPolicies.McpApiAccess, policy =>
            {
                policy.RequireAuthenticatedUser();
                policy.RequireAssertion(context =>
                    context.User.Claims.Any(c =>
                        (string.Equals(c.Type, IdentityClaimTypes.Scope, StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(c.Type, IdentityClaimTypes.ScopeShort, StringComparison.OrdinalIgnoreCase)) &&
                        c.Value.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                            .Contains(McpConstants.Scope, StringComparer.Ordinal)));
            });
        });

        services.Configure<CookieAuthenticationOptions>(
            AuthSchemes.Cookies,
            options => { options.AccessDeniedPath = EndpointPaths.AccessDenied; });

        return services;
    }

    /// <summary>
    /// Registers named HTTP clients for MCP (10 minute timeout), OAuth (15 second timeout), and Microsoft Graph (30 second timeout). Automatic redirects are disabled for MCP and OAuth.
    /// </summary>
    /// <param name="services">The service collection to configure.</param>
    /// <returns>The same service collection, to allow chaining.</returns>
    public static IServiceCollection AddOutboundClients(this IServiceCollection services)
    {
        services.AddHttpClient("mcp", c => c.Timeout = TimeSpan.FromMinutes(10))
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
            {
                AllowAutoRedirect = false
            });

        services.AddHttpClient("oauth", c => c.Timeout = TimeSpan.FromSeconds(15))
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
            {
                AllowAutoRedirect = false
            });

        services.AddHttpClient("graph", c => { c.Timeout = TimeSpan.FromSeconds(30); });
        return services;
    }
}
