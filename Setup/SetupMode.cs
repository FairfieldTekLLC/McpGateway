using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace HQ.MCPGateway.Setup;

/// <summary>
/// Runs the first-run setup host until the wizard completes, then shuts it down so the
/// gateway can be started in the same process.
/// </summary>
public static class SetupMode
{
    /// <summary>
    /// Hosts the setup wizard until <see cref="SetupCompletion"/> is signaled, then stops the temporary host.
    /// </summary>
    /// <param name="args">Command-line arguments passed to <see cref="WebApplication.CreateBuilder(string[])"/>.</param>
    /// <param name="problems">Setting keys mapped to validation messages, logged as warnings at startup.</param>
    /// <returns>A task that completes after setup finishes and the temporary host is disposed.</returns>
    public static async Task RunAsync(
        string[] args,
        IReadOnlyDictionary<string, string> problems)
    {
        var builder = WebApplication.CreateBuilder(args);
        builder.Configuration.AddJsonFile(AppDataPaths.SettingsFile, optional: true, reloadOnChange: false);
        builder.Services.AddSingleton<SetupCompletion>();
        builder.Services.AddControllersWithViews();

        var app = builder.Build();
        app.Logger.LogWarning("Gateway settings are missing or invalid. Starting setup mode; browse to /setup to configure the gateway.");

        foreach (var (key, message) in problems)
            app.Logger.LogWarning("Setting {Key} is invalid: {Message}", key, message);

        app.UseStaticFiles();
        app.Use(async (context, next) =>
        {
            if (context.Request.Path.StartsWithSegments("/setup", StringComparison.OrdinalIgnoreCase))
            {
                await next();
                return;
            }

            context.Response.Redirect("/setup");
        });
        app.UseRouting();
        app.MapControllers();

        await app.StartAsync();

        await app.Services.GetRequiredService<SetupCompletion>().Completed;

        app.Logger.LogInformation("Setup complete. Starting the gateway in this process.");
        await app.StopAsync();
        await app.DisposeAsync();
    }
}
