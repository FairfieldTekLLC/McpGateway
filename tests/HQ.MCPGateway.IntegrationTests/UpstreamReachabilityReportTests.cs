using System.Net;
using HQ.MCPGateway.Data;
using HQ.MCPGateway.Health;
using HQ.MCPGateway.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Xunit;

namespace HQ.MCPGateway.IntegrationTests;

public sealed class UpstreamReachabilityReportTests
{
    [Fact]
    public async Task Report_IsOk_WhenNoEnabledServers()
    {
        var options = NewOptions();
        await SeedServersAsync(options, ("disabled", "https://disabled.test/mcp", false));

        var report = await BuildAsync(options, (_, _) => throw new InvalidOperationException("must not be probed"));

        Assert.Equal("ok", report.Status);
        Assert.Empty(report.Upstreams);
    }

    [Fact]
    public async Task Report_ShowsAuthChallenged_ForUnauthorizedUpstreams()
    {
        var options = NewOptions();
        await SeedServersAsync(options, ("a", "https://a.test/mcp", true));

        var report = await BuildAsync(options, (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized)));

        Assert.Equal("ok", report.Status);
        var upstream = Assert.Single(report.Upstreams);
        Assert.Equal("auth_challenged", upstream.Status);
        Assert.Equal(401, upstream.HttpStatus);
    }

    [Fact]
    public async Task Report_IsDegraded_WhenUpstreamReturns5xx()
    {
        var options = NewOptions();
        await SeedServersAsync(options, ("a", "https://a.test/mcp", true));

        var report = await BuildAsync(options, (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadGateway)));

        Assert.Equal("degraded", report.Status);
        Assert.Equal("server_error", Assert.Single(report.Upstreams).Status);
    }

    [Fact]
    public async Task Report_IsDegraded_AndNamesTimedOutUpstream()
    {
        var options = NewOptions();
        await SeedServersAsync(options, ("slow", "https://slow.test/mcp", true));

        // The stub waits on the probe's token, so the 3-second probe timeout is what ends it.
        var report = await BuildAsync(options, async (_, ct) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(30), ct);
            return new HttpResponseMessage(HttpStatusCode.OK);
        });

        Assert.Equal("degraded", report.Status);
        var upstream = Assert.Single(report.Upstreams);
        Assert.Equal("slow", upstream.Name);
        Assert.Equal("timed_out", upstream.Status);
    }

    [Fact]
    public async Task Report_IsUnavailable_WhenServerListCannotBeRead()
    {
        var db = new GatewayDb(NewOptions());
        await db.DisposeAsync();

        var report = await new UpstreamReachabilityReport(
            db,
            new StubHttpClientFactory((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK))),
            new MemoryCache(new MemoryCacheOptions())).BuildAsync(CancellationToken.None);

        Assert.Equal("unavailable", report.Status);
    }

    private static async Task<UpstreamHealthReport> BuildAsync(
        DbContextOptions<GatewayDb> options, Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond)
    {
        await using var db = new GatewayDb(options);
        var report = new UpstreamReachabilityReport(
            db,
            new StubHttpClientFactory(respond),
            new MemoryCache(new MemoryCacheOptions()));
        return await report.BuildAsync(CancellationToken.None);
    }

    private static DbContextOptions<GatewayDb> NewOptions() =>
        new DbContextOptionsBuilder<GatewayDb>()
            .UseInMemoryDatabase($"upstream-report-{Guid.NewGuid():N}")
            .Options;

    private static async Task SeedServersAsync(
        DbContextOptions<GatewayDb> options, params (string Name, string Endpoint, bool Enabled)[] servers)
    {
        await using var db = new GatewayDb(options);
        foreach (var s in servers)
            db.Servers.Add(new McpServer
            {
                Name = s.Name,
                Endpoint = s.Endpoint,
                Enabled = s.Enabled,
                Authentication = AuthenticationKind.None
            });
        await db.SaveChangesAsync();
    }

    private sealed class StubHttpClientFactory(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> onSend)
        : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(new StubHandler(onSend));
    }

    private sealed class StubHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> onSend)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            onSend(request, ct);
    }
}
