namespace HQ.MCPGateway.Constants;

public static class SecretNames
{
    public const string EnvironmentVariablePrefix = "MCPGATEWAY_SECRET_";
    public const string EnvironmentVariablePattern = "^MCPGATEWAY_SECRET_[A-Za-z0-9_]+$";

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
