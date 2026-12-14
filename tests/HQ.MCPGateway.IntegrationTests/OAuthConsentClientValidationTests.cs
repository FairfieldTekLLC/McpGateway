using System.Reflection;
using System.Security.Claims;
using HQ.MCPGateway.Configuration;
using HQ.MCPGateway.Constants;
using HQ.MCPGateway.Controllers;
using HQ.MCPGateway.Data;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using OpenIddict.Abstractions;
using Xunit;

namespace HQ.MCPGateway.IntegrationTests;

/// <summary>
///     Regression tests for L-3: consent must not be recorded for OAuth clients that are not
///     registered with the authorization server.
/// </summary>
public sealed class OAuthConsentClientValidationTests
{
    private const string KnownClientId = "registered-client";
    private const string UnknownClientId = "unregistered-client";

    [Fact]
    public async Task Consent_Approve_ForUnregisteredClient_ReturnsBadRequest_AndPersistsNothing()
    {
        var options = new DbContextOptionsBuilder<GatewayDb>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;

        await using var db = new GatewayDb(options);
        var controller = CreateController(db, registeredClientId: KnownClientId);

        var result = await controller.Consent("approve", ParametersFor(UnknownClientId));

        var badRequest = Assert.IsType<BadRequestObjectResult>(result);
        Assert.Equal("The OAuth client is not registered.", badRequest.Value);
        Assert.Empty(await db.OAuthConsentGrants.ToListAsync());
    }

    [Fact]
    public async Task Consent_Approve_ForRegisteredClient_PersistsGrant()
    {
        var options = new DbContextOptionsBuilder<GatewayDb>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;

        await using var db = new GatewayDb(options);
        var controller = CreateController(db, registeredClientId: KnownClientId);

        var result = await controller.Consent("approve", ParametersFor(KnownClientId));

        Assert.IsType<LocalRedirectResult>(result);
        var grant = Assert.Single(await db.OAuthConsentGrants.ToListAsync());
        Assert.Equal(KnownClientId, grant.ClientId);
    }

    private static Dictionary<string, string> ParametersFor(string clientId) => new()
    {
        ["client_id"] = clientId,
        ["scope"] = "openid profile"
    };

    private static OAuthController CreateController(GatewayDb db, string registeredClientId)
    {
        var principal = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim(IdentityClaimTypes.EntraObjectId, "test-user-oid")],
            authenticationType: "test"));

        var authService = DispatchProxy.Create<IAuthenticationService, StubAuthenticationService>();
        ((StubAuthenticationService)(object)authService).Principal = principal;

        var services = new ServiceCollection();
        services.AddSingleton(authService);
        var httpContext = new DefaultHttpContext { RequestServices = services.BuildServiceProvider() };

        var applications = DispatchProxy.Create<IOpenIddictApplicationManager, StubApplicationManager>();
        ((StubApplicationManager)(object)applications).RegisteredClientId = registeredClientId;

        return new OAuthController(
            applications,
            tokenAcquisition: null!,
            configuration: new ConfigurationBuilder().Build(),
            gatewayOptions: Options.Create(new GatewayOptions()),
            db: db,
            logger: NullLogger<OAuthController>.Instance)
        {
            ControllerContext = new ControllerContext { HttpContext = httpContext }
        };
    }

    /// <summary>Authentication stub that always succeeds with the configured principal.</summary>
    public class StubAuthenticationService : DispatchProxy
    {
        public ClaimsPrincipal? Principal { get; set; }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod?.Name == nameof(IAuthenticationService.AuthenticateAsync) && Principal is not null)
            {
                var ticket = new AuthenticationTicket(Principal, AuthSchemes.Cookies);
                return Task.FromResult(AuthenticateResult.Success(ticket));
            }

            throw new NotSupportedException(
                $"IAuthenticationService.{targetMethod?.Name} was not expected in this test.");
        }
    }

    /// <summary>Application manager stub that only recognizes one registered client ID.</summary>
    public class StubApplicationManager : DispatchProxy
    {
        public string? RegisteredClientId { get; set; }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod?.Name == nameof(IOpenIddictApplicationManager.FindByClientIdAsync))
            {
                var clientId = args?[0] as string;
                object? application = clientId == RegisteredClientId ? new object() : null;
                return ValueTask.FromResult<object?>(application);
            }

            throw new NotSupportedException(
                $"IOpenIddictApplicationManager.{targetMethod?.Name} was not expected in this test.");
        }
    }
}
