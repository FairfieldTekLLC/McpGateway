using HQ.MCPGateway.Configuration;
using HQ.MCPGateway.Constants;

namespace HQ.MCPGateway.Extensions;

public static class GatewayWebApplicationExtensions
{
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
