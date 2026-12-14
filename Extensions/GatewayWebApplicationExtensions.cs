using HQ.MCPGateway.Configuration;
using HQ.MCPGateway.Constants;

namespace HQ.MCPGateway.Extensions;

/// <summary>
/// Extension methods on <see cref="WebApplication"/> that map the gateway's anonymous discovery and access-denied endpoints.
/// </summary>
public static class GatewayWebApplicationExtensions
{
    /// <summary>
    /// Maps the RFC 9728 protected-resource metadata endpoints and the access-denied page.
    /// </summary>
    /// <param name="app">The web application to configure.</param>
    /// <param name="gatewayOptions">The gateway options that supply the resource identifier and authorization server URL.</param>
    /// <returns>The same application, to allow chaining.</returns>
    public static WebApplication MapWellKnownEndpoints(
        this WebApplication app,
        GatewayOptions gatewayOptions)
    {
        var metadata = new
        {
            resource = gatewayOptions.McpResource,
            authorization_servers = new[] { gatewayOptions.BaseUrl },
            scopes_supported = new[] { McpConstants.Scope },
            bearer_methods_supported = new[] { "header" }
        };

        app.MapGet(
            EndpointPaths.WellKnownOAuthProtectedResource,
            () => Results.Json(metadata)
        ).AllowAnonymous();

        app.MapGet(
            EndpointPaths.WellKnownOAuthProtectedResourceMcp,
            () => Results.Json(metadata)
        ).AllowAnonymous();

        app.MapGet(EndpointPaths.AccessDenied, () =>
            Results.Problem(
                title: "Access Denied",
                detail: "Your account is not marked as a Gateway Admin in database security.",
                statusCode: 403
            )
        ).AllowAnonymous();

        return app;
    }
}
