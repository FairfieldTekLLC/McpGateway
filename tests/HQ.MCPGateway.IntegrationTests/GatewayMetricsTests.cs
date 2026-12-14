using System.Diagnostics.Metrics;
using HQ.MCPGateway.Services;
using Xunit;

namespace HQ.MCPGateway.IntegrationTests;

/// <summary>
/// Verifies that rate-limit rejections are published to the gateway meter.
/// </summary>
public sealed class GatewayMetricsTests
{
    [Fact]
    public void RecordRejection_PublishesCounterToGatewayMeter()
    {
        long total = 0;
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, l) =>
        {
            if (instrument.Meter.Name == GatewayMetrics.MeterName) l.EnableMeasurementEvents(instrument);
        };
        listener.SetMeasurementEventCallback<long>((instrument, value, _, _) =>
        {
            if (instrument.Name == "mcpgateway.rate_limit.rejections") Interlocked.Add(ref total, value);
        });
        listener.Start();

        var metrics = new RateLimitMetrics();
        metrics.RecordRejection();
        metrics.RecordRejection();

        Assert.Equal(2, Interlocked.Read(ref total));
    }
}
