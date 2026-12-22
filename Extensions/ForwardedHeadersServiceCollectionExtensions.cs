using System.Net;
using Microsoft.AspNetCore.HttpOverrides;

namespace HQ.MCPGateway.Extensions;

/// <summary>
/// Registers forwarded-header handling so the gateway sees the real client address and scheme behind a reverse proxy.
/// </summary>
public static class ForwardedHeadersServiceCollectionExtensions
{
    /// <summary>
    /// Configures <see cref="ForwardedHeadersOptions"/> from the <c>ForwardedHeaders</c> configuration section.
    /// </summary>
    /// <param name="services">The service collection to configure.</param>
    /// <param name="configuration">
    /// The application configuration. <c>ForwardedHeaders:KnownProxies</c> lists proxy IP addresses and
    /// <c>ForwardedHeaders:KnownNetworks</c> lists proxy networks in CIDR notation (for example <c>10.0.0.0/8</c>).
    /// </param>
    /// <returns>The same service collection, to allow chaining.</returns>
    /// <remarks>
    /// Forwarded headers are honored only when the connection comes from a listed proxy or network. With nothing
    /// configured, only loopback proxies are trusted (the ASP.NET Core default), so a client connecting directly
    /// cannot spoof <c>X-Forwarded-For</c> or <c>X-Forwarded-Proto</c>.
    /// Invalid entries fail startup instead of being silently ignored.
    /// </remarks>
    public static IServiceCollection AddGatewayForwardedHeaders(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        var section = configuration.GetSection("ForwardedHeaders");
        var proxies = section.GetSection("KnownProxies").Get<string[]>() ?? [];
        var networks = section.GetSection("KnownNetworks").Get<string[]>() ?? [];

        services.Configure<ForwardedHeadersOptions>(options =>
        {
            options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;

            // Only the nearest proxy hop is trusted unless configured otherwise.
            options.ForwardLimit = section.GetValue("ForwardLimit", 1);

            if (proxies.Length == 0 && networks.Length == 0)
                return;

            // Replace the loopback-only defaults with the explicitly configured trust list.
            options.KnownProxies.Clear();
            options.KnownIPNetworks.Clear();

            foreach (var proxy in proxies)
            {
                if (!IPAddress.TryParse(proxy, out var address))
                    throw new InvalidOperationException($"ForwardedHeaders:KnownProxies contains an invalid IP address: '{proxy}'.");

                options.KnownProxies.Add(address);
            }

            foreach (var network in networks)
            {
                if (!System.Net.IPNetwork.TryParse(network, out var parsed))
                    throw new InvalidOperationException($"ForwardedHeaders:KnownNetworks contains an invalid CIDR range: '{network}'.");

                options.KnownIPNetworks.Add(parsed);
            }
        });

        return services;
    }
}
