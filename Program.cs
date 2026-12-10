using System.Collections.Generic;
using System.Data;
using System.IO;
using System.Security.Cryptography.X509Certificates;
using System.Threading.RateLimiting;
using HQ.MCPGateway.Configuration;
using HQ.MCPGateway.Data;
using HQ.MCPGateway.Extensions;
using HQ.MCPGateway.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

var builder = WebApplication.CreateBuilder(args);

var azureAdAuthMode = "ClientSecret";
var azureAdAuthDetail = "AzureAd:ClientSecret";

// Azure AD app auth: if a client certificate file is configured and present in the
// application root, prefer it; otherwise use the configured ClientSecret.
var azureAdCertFile = builder.Configuration["AzureAd:ClientCertificateFile"];
if (!string.IsNullOrWhiteSpace(azureAdCertFile))
{
    var certPath = Path.IsPathRooted(azureAdCertFile)
        ? azureAdCertFile
        : Path.Combine(builder.Environment.ContentRootPath, azureAdCertFile);

    if (File.Exists(certPath))
    {
        var overrides = new Dictionary<string, string?>
        {
            ["AzureAd:ClientCertificates:0:SourceType"] = "Path",
            ["AzureAd:ClientCertificates:0:CertificateDiskPath"] = certPath,
            // Prefer certificate auth when cert exists.
            ["AzureAd:ClientSecret"] = string.Empty
        };

        var certPassword = builder.Configuration["AzureAd:ClientCertificatePassword"];
        if (!string.IsNullOrWhiteSpace(certPassword))
            overrides["AzureAd:ClientCertificates:0:CertificatePassword"] = certPassword;

        builder.Configuration.AddInMemoryCollection(overrides);
        azureAdAuthMode = "ClientCertificate";
        azureAdAuthDetail = certPath;
    }
    else
    {
        azureAdAuthMode = "ClientSecret";
        azureAdAuthDetail = $"Certificate file not found: {certPath}";
    }
}

builder.Services.Configure<GatewayOptions>(builder.Configuration.GetSection("Gateway"));
builder.Services.Configure<OAuthOptions>(builder.Configuration.GetSection("OAuth"));

var gatewayOptions =
    builder.Configuration.GetSection("Gateway").Get<GatewayOptions>()
    ?? throw new InvalidOperationException("Gateway options missing.");

var oauthOptions =
    builder.Configuration.GetSection("OAuth").Get<OAuthOptions>()
    ?? throw new InvalidOperationException("OAuth options missing.");

builder.WebHost.ConfigureKestrel(options => { options.Limits.MaxRequestBodySize = long.MaxValue; });

builder.Services.Configure<FormOptions>(options =>
{
    options.MultipartBodyLengthLimit = long.MaxValue;

    // Grants page posts one field-set per tool; raise from default 1,024 to support large inventories.
    options.ValueCountLimit = 20_000;
});

var dataProtectionPath = builder.Configuration["DataProtection:KeyRingPath"];
if (string.IsNullOrWhiteSpace(dataProtectionPath))
{
    dataProtectionPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
        "HQ.MCPGateway",
        "DataProtection-Keys");
}

Directory.CreateDirectory(dataProtectionPath);

var dataProtection = builder.Services
    .AddDataProtection()
    .SetApplicationName("HQ.MCPGateway")
    .PersistKeysToFileSystem(new DirectoryInfo(dataProtectionPath));

if (string.IsNullOrWhiteSpace(oauthOptions.EncryptionCertificateThumbprint))
    throw new InvalidOperationException("OAuth encryption certificate thumbprint is required to protect key ring keys.");

static X509Certificate2 FindCertificate(string thumbprint)
{
    static X509Certificate2? Find(StoreLocation location, string value)
    {
        using var store = new X509Store(StoreName.My, location);
        store.Open(OpenFlags.ReadOnly);

        return store.Certificates
            .Find(X509FindType.FindByThumbprint, value, false)
            .OfType<X509Certificate2>()
            .FirstOrDefault();
    }

    return Find(StoreLocation.LocalMachine, thumbprint)
           ?? Find(StoreLocation.CurrentUser, thumbprint)
           ?? throw new InvalidOperationException(
               $"Data Protection certificate with thumbprint '{thumbprint}' was not found.");
}

dataProtection.ProtectKeysWithCertificate(FindCertificate(oauthOptions.EncryptionCertificateThumbprint));

builder.Services.AddControllersWithViews();
builder.Services.AddProblemDetails(options =>
{
    options.CustomizeProblemDetails = context =>
    {
        context.ProblemDetails.Extensions["traceId"] = context.HttpContext.TraceIdentifier;
        if (context.HttpContext.Items.TryGetValue(HQ.MCPGateway.Middleware.CorrelationIdMiddleware.ItemKey, out var correlationId))
            context.ProblemDetails.Extensions["correlationId"] = correlationId;
    };
});
builder.Services.AddGatewayOAuthRateLimiting();
builder.Services.AddDbContext<GatewayDb>(options =>
{
    options.UseSqlServer(
        builder.Configuration.GetConnectionString("Gateway"));

    options.UseOpenIddict();
});

builder.Services.AddGatewayOAuth(
    gatewayOptions,
    oauthOptions,
    builder.Environment.IsDevelopment());

builder.Services.AddGatewayAuthentication(builder.Configuration, gatewayOptions);

builder.Services.AddScoped<SecurityUserService>();
builder.Services.AddScoped<IClaimsTransformation, DbSecurityClaimsTransformation>();
builder.Services.AddScoped<IMcpToolRegistry, McpToolRegistry>();
builder.Services.AddScoped<IMcpDispatcher, McpDispatcher>();

builder.Services.AddOutboundClients();

builder.Services.AddDistributedSqlServerCache(options =>
{
    options.ConnectionString =
        builder.Configuration.GetConnectionString("Gateway")
        ?? throw new InvalidOperationException(
            "Gateway connection string missing.");

    options.SchemaName = "dbo";
    options.TableName = "EntraTokenCache";
});

builder.Services.AddScoped<
    IEntraDelegatedTokenService,
    EntraDelegatedTokenService>();
builder.Services.AddScoped<ISecretResolver, EnvironmentSecretResolver>();
builder.Services.AddMemoryCache();
builder.Services.AddScoped<IOutboundAuth, OutboundAuth>();
builder.Services.AddScoped<IJsonRpcResponseReader, JsonRpcResponseReader>();
builder.Services.AddScoped<UpstreamOAuthService>();
builder.Services.AddHostedService<UpstreamOAuthStateNonceCleanupService>();
builder.Services.AddHostedService<DynamicOAuthRegistrationCleanupService>();
builder.Services.AddScoped<EntraDirectoryService>();
builder.Services.AddScoped<McpClient>();
builder.Services.AddScoped<GatewayService>();
builder.Services.AddScoped<IHomeDashboardDataService, HomeDashboardDataService>();
builder.Services.AddSignalR();
builder.Services.AddHostedService<DashboardBroadcastService>();
builder.Services.AddHostedService<McpSessionPoolSweepService>();
builder.Services.AddHealthChecks()
    .AddCheck<HQ.MCPGateway.Health.GatewayDatabaseHealthCheck>(
        "database",
        tags: ["ready"]);
var app = builder.Build();

app.Logger.LogInformation(
    "AzureAd app auth mode selected: {Mode}. Detail: {Detail}",
    azureAdAuthMode,
    azureAdAuthDetail);
app.UseMiddleware<HQ.MCPGateway.Middleware.CorrelationIdMiddleware>();
app.UseExceptionHandler();
app.UseStatusCodePages();
if (!app.Environment.IsDevelopment()) app.UseHsts();
app.UseHttpsRedirection();
app.UseStaticFiles();
app.UseRouting();
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();
app.MapHealthChecks("/health/live", new Microsoft.AspNetCore.Diagnostics.HealthChecks.HealthCheckOptions
{
    Predicate = _ => false
}).AllowAnonymous();
app.MapHealthChecks("/health/ready", new Microsoft.AspNetCore.Diagnostics.HealthChecks.HealthCheckOptions
{
    Predicate = check => check.Tags.Contains("ready")
}).AllowAnonymous();
app.MapControllers();
app.MapHub<DashboardHub>("/hubs/dashboard");
app.MapControllerRoute("default", "{controller=Home}/{action=Index}/{id?}");

app.MapWellKnownEndpoints(gatewayOptions);

var applyMigrationsOnStartup = builder.Configuration.GetValue("Database:ApplyMigrationsOnStartup", true);

if (applyMigrationsOnStartup)
{
    using var scope = app.Services.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<GatewayDb>();

    app.Logger.LogInformation("Applying database migrations at startup with SQL lock.");

    var connection = db.Database.GetDbConnection();
    var wasClosed = connection.State != ConnectionState.Open;
    if (wasClosed)
        await connection.OpenAsync();

    await using var tx = await db.Database.BeginTransactionAsync();

    try
    {
        await using (var lockCommand = connection.CreateCommand())
        {
            lockCommand.Transaction = tx.GetDbTransaction();
            lockCommand.CommandText = @"
EXEC sp_getapplock
    @Resource = @resource,
    @LockMode = 'Exclusive',
    @LockOwner = 'Transaction',
    @LockTimeout = @timeoutMs;";

            var resource = lockCommand.CreateParameter();
            resource.ParameterName = "@resource";
            resource.Value = "HQ.MCPGateway:SchemaMigration";
            lockCommand.Parameters.Add(resource);

            var timeout = lockCommand.CreateParameter();
            timeout.ParameterName = "@timeoutMs";
            timeout.DbType = DbType.Int32;
            timeout.Value = 60000;
            lockCommand.Parameters.Add(timeout);

            var lockResult = Convert.ToInt32(await lockCommand.ExecuteScalarAsync());
            if (lockResult < 0)
                throw new TimeoutException($"Failed to acquire migration lock. Result={lockResult}.");
        }

        db.Database.Migrate();
        await tx.CommitAsync();

        app.Logger.LogInformation("Database migrations applied successfully.");
    }
    catch (Exception ex)
    {
        app.Logger.LogCritical(ex, "Database migration failed during startup.");
        throw;
    }
    finally
    {
        if (wasClosed)
            await connection.CloseAsync();
    }
}
else
{
    app.Logger.LogInformation(
        "Startup database migration is disabled. Apply migrations through deployment process.");
}

app.Run();