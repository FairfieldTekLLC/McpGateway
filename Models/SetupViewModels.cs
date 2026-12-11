using HQ.MCPGateway.Setup;

namespace HQ.MCPGateway.Models;

public sealed class SetupStepViewModel
{
    public int Step { get; init; }

    public int TotalSteps { get; init; }

    public required SetupStep Definition { get; init; }

    public Dictionary<string, string> Values { get; } = new(StringComparer.Ordinal);

    public List<string> Errors { get; } = [];

    public string? Notice { get; set; }

    /// <summary>Selectable certificates keyed by field key.</summary>
    public Dictionary<string, List<SetupOption>> Options { get; } = new(StringComparer.Ordinal);

    public bool IsChecked(string key) =>
        string.Equals(Values.GetValueOrDefault(key), "true", StringComparison.OrdinalIgnoreCase);
}
