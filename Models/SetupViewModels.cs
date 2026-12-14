using HQ.MCPGateway.Setup;

namespace HQ.MCPGateway.Models;

/// <summary>
/// View model for one page of the setup wizard, combining the step definition with posted values and errors.
/// </summary>
/// <seealso cref="SetupStep"/>
public sealed class SetupStepViewModel
{
    /// <summary>Gets the current step number, starting at 1.</summary>
    public int Step { get; init; }

    /// <summary>Gets the total number of wizard steps.</summary>
    public int TotalSteps { get; init; }

    /// <summary>Gets the definition of the current step.</summary>
    public required SetupStep Definition { get; init; }

    /// <summary>Gets the posted values keyed by setting key.</summary>
    public Dictionary<string, string> Values { get; } = new(StringComparer.Ordinal);

    /// <summary>Gets the validation errors to display.</summary>
    public List<string> Errors { get; } = [];

    /// <summary>Gets or sets an informational message for the step.</summary>
    public string? Notice { get; set; }

    /// <summary>Selectable certificates keyed by field key.</summary>
    public Dictionary<string, List<SetupOption>> Options { get; } = new(StringComparer.Ordinal);

    /// <summary>Returns a value indicating whether a checkbox field is checked.</summary>
    /// <param name="key">The setting key of the checkbox field.</param>
    /// <returns><see langword="true"/> when the stored value is <c>true</c>, ignoring case; otherwise <see langword="false"/>.</returns>
    public bool IsChecked(string key) =>
        string.Equals(Values.GetValueOrDefault(key), "true", StringComparison.OrdinalIgnoreCase);
}
