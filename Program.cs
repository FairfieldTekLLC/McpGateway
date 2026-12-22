using System.Collections.Generic;
using System.Data;
using System.IO;
using System.Security.Cryptography.X509Certificates;
using System.Threading.RateLimiting;
using HQ.MCPGateway.Configuration;
using HQ.MCPGateway.Data;
using HQ.MCPGateway.Extensions;
using HQ.MCPGateway.Services;
using HQ.MCPGateway.Setup;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

// Diagnostics: record any unhandled exception (including startup failures) to startup-error.txt in the gateway data folder.
AppDomain.CurrentDomain.UnhandledException += (_, e) =>
{
    File.AppendAllText(
        AppDataPaths.GetFilePath("startup-error.txt"),
        $"{DateTime.Now:O}{Environment.NewLine}{e.ExceptionObject}{Environment.NewLine}{Environment.NewLine}");
};

var builder = WebApplication.CreateBuilder(args);

// Writable settings (connection string, database provider) live in the gateway data folder and
// override the appsettings.json that ships with the app.
builder.Configuration.AddJsonFile(AppDataPaths.SettingsFile, optional: true, reloadOnChange: false);

// Database-stored settings (the dbo.AppSettings table, excluding ConnectionStrings:Gateway) are loaded
// and layered on top of the file-based configuration.
builder.Configuration.AddInMemoryCollection(
    await DatabaseSettings.LoadAsync(
        builder.Configuration.GetDatabaseProvider(),
        builder.Configuration.GetConnectionString("Gateway")));

// First-run setup: validate required settings and database connectivity. If any problem is found, run the
// setup wizard. When it completes, rebuild the host so the gateway starts in this same process (no restart).
// ConfigComplete=true (written when the wizard finishes) keeps setup closed even if the database is down.
var setupComplete = SetupState.IsComplete(builder.Configuration);
var startupProblems = setupComplete
    ? new Dictionary<string, string>()
    : await SetupValidator.GetProblemsAsync(
        key => builder.Configuration[key],
        AppDataPaths.Root,
        checkDatabase: true);

if (startupProblems.Count > 0)
{
    await SetupMode.RunAsync(args, startupProblems);

    // Rebuild the builder so settings saved by the wizard are picked up without restarting the process.
    builder = WebApplication.CreateBuilder(args);
    builder.Configuration.AddJsonFile(AppDataPaths.SettingsFile, optional: true, reloadOnChange: false);
    builder.Configuration.AddInMemoryCollection(
        await DatabaseSettings.LoadAsync(
            builder.Configuration.GetDatabaseProvider(),
            builder.Configuration.GetConnectionString("Gateway")));
}

var azureAdAuthMode = "ClientSecret";
var azureAdAuthDetail = "AzureAd:ClientSecret";

// Azure AD app auth: if a client certificate is stored in the database, prefer it;
// otherwise use the configured ClientSecret.
var azureAdCertData = builder.Configuration["AzureAd:ClientCertificateData"];
if (!string.IsNullOrWhiteSpace(azureAdCertData))
{
    var overrides = new Dictionary<string, string?>
    {
        ["AzureAd:ClientCertificates:0:SourceType"] = "Base64Encoded",
        ["AzureAd:ClientCertificates:0:Base64EncodedValue"] = azureAdCertData,
        // Prefer certificate auth when cert exists.
        ["AzureAd:ClientSecret"] = string.Empty
    };

    var certPassword = builder.Configuration["AzureAd:ClientCertificatePassword"];
    if (!string.IsNullOrWhiteSpace(certPassword))
        overrides["AzureAd:ClientCertificates:0:CertificatePassword"] = certPassword;

    builder.Configuration.AddInMemoryCollection(overrides);
    azureAdAuthMode = "ClientCertificate";
    azureAdAuthDetail = "AzureAd:ClientCertificateData (database)";
}

builder.Services.Configure<GatewayOptions>(builder.Configuration.GetSection("Gateway"));
builder.Services.Configure<OAuthOptions>(builder.Configuration.GetSection("OAuth"));

var gatewayOptions =
    builder.Configuration.GetSection("Gateway").Get<GatewayOptions>()
    ?? throw new InvalidOperationException("Gateway options missing.");

var oauthOptions =
    builder.Configuration.GetSection("OAuth").Get<OAuthOptions>()
    ?? throw new InvalidOperationException("OAuth options missing.");

// Remove the Kestrel request body size cap (long.MaxValue) so large MCP payloads are not rejected by the server.
builder.WebHost.ConfigureKestrel(options => { options.Limits.MaxRequestBodySize = 4_294_967_295; }); // IIS maximum

builder.Services.Configure<FormOptions>(options =>
{
    options.MultipartBodyLengthLimit = long.MaxValue;

    // Grants page posts one field-set per tool; raise from default 1,024 to support large inventories.
    options.ValueCountLimit = 20_000;
});

// Data protection keys are persisted to the file system and encrypted with the OAuth encryption certificate.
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

if (string.IsNullOrWhiteSpace(oauthOptions.EncryptionCertificateData))
    throw new InvalidOperationException("OAuth encryption certificate is required to protect key ring keys.");

dataProtection.ProtectKeysWithCertificate(OAuthCertificateLoader.LoadBase64(
    oauthOptions.EncryptionCertificateData,
    oauthOptions.EncryptionCertificatePassword,
    "Encryption"));

builder.Services.AddControllersWithViews();

// Problem responses include the trace and correlation IDs so failures can be matched to audit and log entries.
builder.Services.AddProblemDetails(options =>
{
    options.CustomizeProblemDetails = context =>
    {
        context.ProblemDetails.Extensions["traceId"] = context.HttpContext.TraceIdentifier;
        context.ProblemDetails.Extensions["correlationId"] = HQ.MCPGateway.Middleware.GatewayError.CorrelationIdOf(context.HttpContext);
        if (!context.ProblemDetails.Extensions.ContainsKey("errorCode"))
            context.ProblemDetails.Extensions["errorCode"] = HQ.MCPGateway.Middleware.GatewayError.DefaultCode(
                context.ProblemDetails.Status ?? context.HttpContext.Response.StatusCode);
    };
});
builder.Services.AddGatewayOAuthRateLimiting();
builder.Services.AddGatewayForwardedHeaders(builder.Configuration);
var databaseProvider = builder.Configuration.GetDatabaseProvider();
builder.Services.AddDbContext<GatewayDb>(options =>
{
    var gatewayConnectionString = builder.Configuration.GetConnectionString("Gateway")!;
    options.UseDatabaseProvider(
        databaseProvider,
        databaseProvider == DatabaseProvider.SqlServer
            ? HQ.MCPGateway.Data.SqlConnectionPooling.WithDefaults(gatewayConnectionString)
            : gatewayConnectionString);

    options.UseOpenIddict();
});

builder.Services.AddGatewayOAuth(
    gatewayOptions,
    oauthOptions,
    builder.Environment.ContentRootPath,
    builder.Environment.IsDevelopment());

builder.Services.AddGatewayAuthentication(builder.Configuration, gatewayOptions);

// Application services. Scoped lifetimes match per-request database access through GatewayDb.
builder.Services.AddScoped<SecurityUserService>();
builder.Services.AddScoped<AppConfigurationService>();
builder.Services.AddScoped<IClaimsTransformation, DbSecurityClaimsTransformation>();
builder.Services.AddScoped<IMcpToolRegistry, McpToolRegistry>();
builder.Services.AddScoped<IMcpDispatcher, McpDispatcher>();

builder.Services.AddOutboundClients();

// Token cache: SQL Server stores Entra tokens in the EntraTokenCache table so every instance can share them.
if (databaseProvider == DatabaseProvider.SqlServer)
{
    builder.Services.AddDistributedSqlServerCache(options =>
    {
        options.ConnectionString =
            builder.Configuration.GetConnectionString("Gateway")
            ?? throw new InvalidOperationException(
                "Gateway connection string missing.");

        options.SchemaName = "dbo";
        options.TableName = "EntraTokenCache";
    });
}
else
{
    // The SQL Server distributed cache is SQL Server-specific; other providers use in-memory caching.
    builder.Services.AddDistributedMemoryCache();
}

builder.Services.AddScoped<
    IEntraDelegatedTokenService,
    EntraDelegatedTokenService>();
builder.Services.AddScoped<ISecretResolver, EnvironmentSecretResolver>();
builder.Services.AddMemoryCache();
builder.Services.AddScoped<IOutboundAuth, OutboundAuth>();
builder.Services.AddScoped<IJsonRpcResponseReader, JsonRpcResponseReader>();
builder.Services.AddHostedService<DynamicOAuthRegistrationCleanupService>();
builder.Services.AddScoped<EntraDirectoryService>();
builder.Services.AddScoped<McpClient>();
builder.Services.AddScoped<GatewayService>();
builder.Services.AddScoped<GatewayErrorAuditor>();
builder.Services.AddHostedService<HQ.MCPGateway.Services.ExceptionCaptureService>();
builder.Services.AddScoped<IHomeDashboardDataService, HomeDashboardDataService>();
// Realtime dashboard updates (SignalR) and background services for broadcasting, MCP session cleanup, and OAuth registration cleanup.
builder.Services.AddSignalR();
builder.Services.AddHostedService<DashboardBroadcastService>();
builder.Services.AddHostedService<McpSessionPoolSweepService>();
builder.Services.AddHealthChecks()
    .AddCheck<HQ.MCPGateway.Health.GatewayDatabaseHealthCheck>(
        "database",
        tags: ["ready"])
    .AddCheck<HQ.MCPGateway.Health.DownstreamServersHealthCheck>(
        "downstream-servers",
        tags: ["ready"]);
builder.Services.AddScoped<HQ.MCPGateway.Health.UpstreamReachabilityReport>();
var app = builder.Build();

app.Logger.LogInformation(
    "AzureAd app auth mode selected: {Mode}. Detail: {Detail}",
    azureAdAuthMode,
    azureAdAuthDetail);
// Middleware order matters: correlation IDs first, then error handling, HTTPS, static files, routing, rate limiting, and finally authentication and authorization.
// Forwarded headers must run first so every later component sees the real client IP and scheme (trusted proxies only).
app.UseForwardedHeaders();
app.UseMiddleware<HQ.MCPGateway.Middleware.CorrelationIdMiddleware>();
app.UseExceptionHandler();
// RFC 9728: ensure 401 responses from the MCP endpoint carry resource_metadata in WWW-Authenticate,
// regardless of how the underlying authentication handler built the challenge.
app.Use(async (context, next) =>
{
    if (context.Request.Path.StartsWithSegments("/" + HQ.MCPGateway.Constants.EndpointPaths.McpRoute))
    {
        context.Response.OnStarting(() =>
        {
            if (context.Response.StatusCode == StatusCodes.Status401Unauthorized)
            {
                var metadataUrl = gatewayOptions.BaseUrl.TrimEnd('/')
                    + HQ.MCPGateway.Constants.EndpointPaths.WellKnownOAuthProtectedResourceMcp;
                var existing = context.Response.Headers.WWWAuthenticate.ToString();

                if (string.IsNullOrWhiteSpace(existing))
                {
                    context.Response.Headers.WWWAuthenticate = $"Bearer resource_metadata=\"{metadataUrl}\"";
                }
                else if (!existing.Contains("resource_metadata", StringComparison.OrdinalIgnoreCase))
                {
                    context.Response.Headers.WWWAuthenticate = existing.Contains(' ')
                        ? $"{existing}, resource_metadata=\"{metadataUrl}\""
                        : $"{existing} resource_metadata=\"{metadataUrl}\"";
                }
            }

            return Task.CompletedTask;
        });
    }

    await next();
});
app.UseStatusCodePages();
if (!app.Environment.IsDevelopment()) app.UseHsts();
app.UseHttpsRedirection();
app.UseStaticFiles();
app.UseRouting();
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();

// /health/live: process liveness only, with no checks. /health/ready: runs checks tagged "ready" (database and downstream servers).
app.MapHealthChecks("/health/live", new Microsoft.AspNetCore.Diagnostics.HealthChecks.HealthCheckOptions
{
    Predicate = _ => false
}).AllowAnonymous();
app.MapHealthChecks("/health/ready", new Microsoft.AspNetCore.Diagnostics.HealthChecks.HealthCheckOptions
{
    Predicate = check => check.Tags.Contains("ready")
}).AllowAnonymous();
// /health: anonymous per-upstream report. Returns 200 when all upstreams are reachable or auth-challenged, 503 otherwise.
app.MapGet("/health", async (HQ.MCPGateway.Health.UpstreamReachabilityReport report, CancellationToken ct) =>
{
    var result = await report.BuildAsync(ct);
    return Results.Json(result, statusCode: result.Status == "ok" ? StatusCodes.Status200OK : StatusCodes.Status503ServiceUnavailable);
}).AllowAnonymous();
app.MapControllers();
app.MapHub<DashboardHub>("/hubs/dashboard");
app.MapControllerRoute("default", "{controller=Home}/{action=Index}/{id?}");

app.MapWellKnownEndpoints(gatewayOptions);

// Controls whether schema migrations (or EnsureCreated for SQLite) run during startup. Defaults to true.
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

    // The transaction holds the SQL Server application lock until commit, so only one instance migrates at a time.
    await using var tx = await db.Database.BeginTransactionAsync();

    try
    {
        // sp_getapplock is SQL Server only; SQLite is a single-writer file database and needs no app lock.
        if (databaseProvider == DatabaseProvider.SqlServer)
        {
            await using var lockCommand = connection.CreateCommand();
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

        // SQLite has no migrations yet, so its schema is created from the model (matches DatabaseSettings).
        // SQL Server applies its migrations.
        if (databaseProvider == DatabaseProvider.Sqlite)
            {
                await db.Database.EnsureCreatedAsync();
                // EnsureCreated does not alter an existing database, so add the audit metric columns when missing.
                await SqliteSchemaUpgrader.EnsureAuditMetricColumnsAsync(db);
            }
        else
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