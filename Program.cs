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

// Temporary diagnostics: record any unhandled startup exception to a file in the gateway data folder.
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

// Only ConnectionStrings:Gateway
// dbo.AppSettings and layered on top of the file-based configuration.
builder.Configuration.AddInMemoryCollection(
    await DatabaseSettings.LoadAsync(
        builder.Configuration.GetDatabaseProvider(),
        builder.Configuration.GetConnectionString("Gateway")));

// First-run setup
// completes, rebuild the host so the gateway starts in this same process (no restart).
var startupProblems = await SetupValidator.GetProblemsAsync(
    key => builder.Configuration[key],
    AppDataPaths.Root,
    checkDatabase: true);

if (startupProblems.Count > 0)
{
    await SetupMode.RunAsync(args, startupProblems);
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

if (string.IsNullOrWhiteSpace(oauthOptions.EncryptionCertificateData))
    throw new InvalidOperationException("OAuth encryption certificate is required to protect key ring keys.");

dataProtection.ProtectKeysWithCertificate(OAuthCertificateLoader.LoadBase64(
    oauthOptions.EncryptionCertificateData,
    oauthOptions.EncryptionCertificatePassword,
    "Encryption"));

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
var databaseProvider = builder.Configuration.GetDatabaseProvider();
builder.Services.AddDbContext<GatewayDb>(options =>
{
    options.UseDatabaseProvider(
        databaseProvider,
        builder.Configuration.GetConnectionString("Gateway")!);

    options.UseOpenIddict();
});

builder.Services.AddGatewayOAuth(
    gatewayOptions,
    oauthOptions,
    builder.Environment.ContentRootPath,
    builder.Environment.IsDevelopment());

builder.Services.AddGatewayAuthentication(builder.Configuration, gatewayOptions);

builder.Services.AddScoped<SecurityUserService>();
builder.Services.AddScoped<AppConfigurationService>();
builder.Services.AddScoped<IClaimsTransformation, DbSecurityClaimsTransformation>();
builder.Services.AddScoped<IMcpToolRegistry, McpToolRegistry>();
builder.Services.AddScoped<IMcpDispatcher, McpDispatcher>();

builder.Services.AddOutboundClients();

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
builder.Services.AddScoped<IHomeDashboardDataService, HomeDashboardDataService>();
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