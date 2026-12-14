using System.Collections;
using System.Reflection;
using HQ.MCPGateway.Services;
using Xunit;

namespace HQ.MCPGateway.IntegrationTests;

/// <summary>
/// Covers M-1: <see cref="McpClient.SweepExpiredSessionsAsync"/> must remove only expired
/// session-pool entries, and must honor cancellation.
/// </summary>
public sealed class McpClientSweepTests
{
    private static readonly FieldInfo SessionPoolField =
        typeof(McpClient).GetField("SessionPool", BindingFlags.NonPublic | BindingFlags.Static)
        ?? throw new InvalidOperationException("SessionPool field not found.");

    private static readonly Type SessionCacheEntryType =
        typeof(McpClient).GetNestedType("SessionCacheEntry", BindingFlags.NonPublic)
        ?? throw new InvalidOperationException("SessionCacheEntry type not found.");

    [Fact]
    public async Task SweepExpiredSessionsAsync_RemovesExpiredEntries_AndKeepsActiveEntries()
    {
        var pool = GetPool();
        var expiredKey = $"sweep-expired:{Guid.NewGuid():N}";
        var activeKey = $"sweep-active:{Guid.NewGuid():N}";

        try
        {
            pool[expiredKey] = CreateEntry("session-expired", DateTimeOffset.UtcNow.AddMinutes(-1));
            pool[activeKey] = CreateEntry("session-active", DateTimeOffset.UtcNow.AddMinutes(5));

            await McpClient.SweepExpiredSessionsAsync(CancellationToken.None);

            Assert.False(pool.Contains(expiredKey));
            Assert.True(pool.Contains(activeKey));
        }
        finally
        {
            pool.Remove(expiredKey);
            pool.Remove(activeKey);
        }
    }

    [Fact]
    public async Task SweepExpiredSessionsAsync_ThrowsOperationCanceled_WhenTokenIsCancelled_AndLeavesEntriesInPlace()
    {
        var pool = GetPool();
        var expiredKey = $"sweep-cancel:{Guid.NewGuid():N}";

        try
        {
            pool[expiredKey] = CreateEntry("session-cancel", DateTimeOffset.UtcNow.AddMinutes(-1));

            using var cts = new CancellationTokenSource();
            cts.Cancel();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                McpClient.SweepExpiredSessionsAsync(cts.Token));

            Assert.True(pool.Contains(expiredKey));
        }
        finally
        {
            pool.Remove(expiredKey);
        }
    }

    private static IDictionary GetPool()
    {
        // The pool is ConcurrentDictionary<string, SessionCacheEntry>. Its non-generic IDictionary view
        // keeps the test independent of the private nested record type.
        return (IDictionary)SessionPoolField.GetValue(null)!;
    }

    private static object CreateEntry(string sessionId, DateTimeOffset expiresUtc)
    {
        return Activator.CreateInstance(
            SessionCacheEntryType,
            sessionId,
            "2025-06-18",
            expiresUtc)!;
    }
}
