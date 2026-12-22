using HQ.MCPGateway.Setup;
using Xunit;

namespace HQ.MCPGateway.IntegrationTests;

public sealed class SetupStateTests
{
    private static string TempFile() => Path.Combine(Path.GetTempPath(), $"cfg-{Guid.NewGuid():N}.json");

    [Fact]
    public void IsCompleteOnDisk_FalseWhenMissing() =>
        Assert.False(SetupState.IsCompleteOnDisk(TempFile()));

    [Fact]
    public void MarkComplete_WritesFlag_AndKeepsOtherSettings()
    {
        var path = TempFile();
        try
        {
            File.WriteAllText(path, "{\"Database\":{\"Provider\":\"Sqlite\"}}");

            SetupState.MarkComplete(path);

            Assert.True(SetupState.IsCompleteOnDisk(path));
            Assert.Contains("Sqlite", File.ReadAllText(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void IsCompleteOnDisk_FalseWhenFlagFalseOrFileMalformed()
    {
        var path = TempFile();
        try
        {
            File.WriteAllText(path, "{\"ConfigComplete\":false}");
            Assert.False(SetupState.IsCompleteOnDisk(path));

            File.WriteAllText(path, "not json");
            Assert.False(SetupState.IsCompleteOnDisk(path));
        }
        finally
        {
            File.Delete(path);
        }
    }
}
