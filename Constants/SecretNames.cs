namespace HQ.MCPGateway.Constants;

/// <summary>
/// Naming rules for secret values that downstream server configurations may read from environment variables.
/// </summary>
public static class SecretNames
{
    /// <summary>
    /// Required prefix for secret environment variables.
    /// </summary>
    public const string EnvironmentVariablePrefix = "MCPGATEWAY_SECRET_";

    /// <summary>
    /// Regular expression that describes a valid secret environment variable name.
    /// </summary>
    public const string EnvironmentVariablePattern = "^MCPGATEWAY_SECRET_[A-Za-z0-9_]+$";

    /// <summary>
    /// Determines whether an environment variable name is allowed to be used as a secret reference.
    /// </summary>
    /// <param name="name">The candidate environment variable name.</param>
    /// <returns><c>true</c> when the name starts with <see cref="EnvironmentVariablePrefix"/> and contains only letters, digits, or underscores; otherwise <c>false</c>.</returns>
    public static bool IsAllowedEnvironmentVariableName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return false;

        if (!name.StartsWith(EnvironmentVariablePrefix, StringComparison.Ordinal))
            return false;

        foreach (var ch in name)
            if (!(char.IsLetterOrDigit(ch) || ch == '_'))
                return false;

        return true;
    }
}
