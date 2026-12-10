using System.Security.Cryptography.X509Certificates;
using HQ.MCPGateway.Configuration;
using HQ.MCPGateway.Constants;
using HQ.MCPGateway.Data;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Identity.Web;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using OpenIddict.Server;

namespace HQ.MCPGateway.Extensions;

public static class GatewayServiceCollectionExtensions
{
    public static IServiceCollection AddGatewayOAuth(
        this IServiceCollection services,
        GatewayOptions gatewayOptions,
        OAuthOptions oauthOptions,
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

                var signingThumbprint = oauthOptions.SigningCertificateThumbprint;
                if (string.IsNullOrWhiteSpace(signingThumbprint))
                    throw new InvalidOperationException("Signing certificate thumbprint missing.");

                var encryptionThumbprint = oauthOptions.EncryptionCertificateThumbprint;
                if (string.IsNullOrWhiteSpace(encryptionThumbprint))
                    throw new InvalidOperationException("Encryption certificate thumbprint missing.");

                using var store = new X509Store(StoreName.My, StoreLocation.LocalMachine);
                store.Open(OpenFlags.ReadOnly);

                var signingCertificate = store.Certificates
                    .Find(X509FindType.FindByThumbprint, signingThumbprint, false)
                    .OfType<X509Certificate2>()
                    .Single();

                var encryptionCertificate = store.Certificates
                    .Find(X509FindType.FindByThumbprint, encryptionThumbprint, false)
                    .OfType<X509Certificate2>()
                    .Single();

                if (!signingCertificate.HasPrivateKey || !encryptionCertificate.HasPrivateKey)
                {
                    if (isDevelopment)
                    {
                        options.AddDevelopmentSigningCertificate();
                        options.AddDevelopmentEncryptionCertificate();
                    }
                    else
                    {
                        throw new InvalidOperationException("OAuth certificate private key unavailable.");
                    }
                }
                else
                {
                    options.AddSigningCertificate(signingCertificate);
                    options.AddEncryptionCertificate(encryptionCertificate);
                }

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
            })
            .AddValidation(options =>
            {
                options.UseLocalServer();
                options.AddAudiences(gatewayOptions.McpResource);
                options.UseAspNetCore();
            });

        return services;
    }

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
