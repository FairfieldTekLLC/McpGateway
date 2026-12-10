using HQ.MCPGateway.Middleware;
using Xunit;

namespace HQ.MCPGateway.IntegrationTests;

public sealed class CorrelationIdMiddlewareTests
{
    [Fact]
    public void ResolveCorrelationId_KeepsValidIncomingId()
    {
        Assert.Equal("abc-123_XYZ", CorrelationIdMiddleware.ResolveCorrelationId("abc-123_XYZ"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void ResolveCorrelationId_GeneratesId_WhenMissing(string? incoming)
    {
        var id = CorrelationIdMiddleware.ResolveCorrelationId(incoming);

        Assert.False(string.IsNullOrWhiteSpace(id));
        Assert.True(Guid.TryParse(id, out _));
    }

    [Fact]
    public void ResolveCorrelationId_GeneratesId_WhenTooLong()
    {
        var incoming = new string('a', 129);

        Assert.NotEqual(incoming, CorrelationIdMiddleware.ResolveCorrelationId(incoming));
    }

    [Fact]
    public void ResolveCorrelationId_GeneratesId_WhenContainsControlCharacters()
    {
        var incoming = "bad\r\nvalue";

        Assert.NotEqual(incoming, CorrelationIdMiddleware.ResolveCorrelationId(incoming));
    }
}
