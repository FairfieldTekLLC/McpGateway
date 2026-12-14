using System.ComponentModel.DataAnnotations;

namespace HQ.MCPGateway.Models;

// Accepts only absolute https:// URLs. Empty values are left to [Required].
/// <summary>
/// Validates that a string property is an absolute <c>https://</c> URL. Null and empty values pass; use <c>[Required]</c> to reject them.
/// </summary>
/// <seealso cref="HttpUrlAttribute"/>
[AttributeUsage(AttributeTargets.Property)]
public sealed class HttpsUrlAttribute : ValidationAttribute
{
    /// <summary>
    /// Initializes a new instance with the default error message.
    /// </summary>
    public HttpsUrlAttribute()
        : base("The {0} field must be an absolute https:// URL.")
    {
    }

    /// <summary>
    /// Determines whether the value is valid.
    /// </summary>
    /// <param name="value">The value to validate.</param>
    /// <returns><see langword="true"/> for null, empty, or absolute https URLs; otherwise <see langword="false"/>.</returns>
    public override bool IsValid(object? value)
    {
        if (value is null)
            return true;

        if (value is not string text)
            return false;

        return text.Length == 0 || IsHttps(text);
    }

    /// <summary>
    /// Determines whether a string is an absolute URL with the <c>https</c> scheme.
    /// </summary>
    /// <param name="url">The URL to check.</param>
    /// <returns><see langword="true"/> when the URL is absolute and uses https; otherwise <see langword="false"/>.</returns>
    public static bool IsHttps(string? url)
    {
        return Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
               uri.Scheme == Uri.UriSchemeHttps;
    }
}

/// <summary>
/// Validates that a string property is an absolute <c>http://</c>
/// </summary>
/// <seealso cref="HttpsUrlAttribute"/>
[AttributeUsage(AttributeTargets.Property)]
public sealed class HttpUrlAttribute : ValidationAttribute
{
    /// <summary>
    /// Initializes a new instance with the default error message.
    /// </summary>
    public HttpUrlAttribute()
        : base("The {0} field must be an absolute http:// or https:// URL.")
    {
    }

    /// <summary>
    /// Determines whether the value is valid.
    /// </summary>
    /// <param name="value">The value to validate.</param>
    /// <returns><see langword="true"/> for null, empty, or absolute http/https URLs; otherwise <see langword="false"/>.</returns>
    public override bool IsValid(object? value)
    {
        if (value is null)
            return true;

        if (value is not string text)
            return false;

        return text.Length == 0 || IsHttpOrHttps(text);
    }

    /// <summary>
    /// Determines whether a string is an absolute URL with the <c>http</c> or <c>https</c> scheme.
    /// </summary>
    /// <param name="url">The URL to check.</param>
    /// <returns><see langword="true"/> when the URL is absolute and uses http or https; otherwise <see langword="false"/>.</returns>
    public static bool IsHttpOrHttps(string? url)
    {
        return Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
               (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);
    }
}
