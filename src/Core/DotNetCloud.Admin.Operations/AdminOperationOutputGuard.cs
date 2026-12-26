using System.Text;
using System.Text.RegularExpressions;
using DotNetCloud.Core.Capabilities;

namespace DotNetCloud.Admin.Operations;

/// <summary>
/// Scrubs credentials, connection strings and sensitive environment values from operation
/// output, then limits what reaches the model.
/// </summary>
public static partial class AdminOperationOutputGuard
{
    // The guard runs over attacker-influenced log/CLI output, so every pattern uses
    // NonBacktracking: matching stays linear-time on long unbroken tokens instead of
    // backtracking quadratically over a scheme-like prefix.
    private static readonly Regex CredentialAssignment = new(
        @"\b(password|pwd|secret|token|api[_-]?key|access[_-]?key|client[_-]?secret|connection[_-]?string)\b\s*[=:]\s*[^\s;,""']+",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking,
        TimeSpan.FromMilliseconds(200));

    private static readonly Regex UrlCredentials = new(
        @"([a-z][a-z0-9+.-]{0,31}://)[^/\s@]+@",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking,
        TimeSpan.FromMilliseconds(200));

    private static readonly Regex BearerToken = new(
        @"\bBearer\s+[A-Za-z0-9._~+/-]{8,}=*",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking,
        TimeSpan.FromMilliseconds(200));

    private static readonly Regex ConnectionString = new(
        @"\b(server|data source|host|database|initial catalog)\s*=\s*[^;\r\n]+;[^\r\n]*",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking,
        TimeSpan.FromMilliseconds(200));

    private static readonly string[] SensitiveEnvironmentMarkers =
    [
        "PASSWORD", "PASSWD", "PWD", "SECRET", "TOKEN", "API_KEY", "APIKEY",
        "CONNECTION", "CONNSTRING", "CREDENTIAL", "PRIVATE_KEY", "ACCESS_KEY"
    ];

    /// <summary>
    /// Removes credentials and replaces sensitive environment values, then caps the result at
    /// <see cref="AdminOperationLimits.MaxOutputChars"/>.
    /// </summary>
    public static string SanitizeAndLimit(string? text, string operation)
    {
        var value = text ?? string.Empty;

        value = CredentialAssignment.Replace(value, "$1=[redacted]");
        value = ConnectionString.Replace(value, "[connection-string redacted]");
        value = UrlCredentials.Replace(value, "$1[redacted]@");
        value = BearerToken.Replace(value, "Bearer [redacted]");
        value = ScrubEnvironmentValues(value);

        if (value.Length <= AdminOperationLimits.MaxOutputChars)
        {
            return value;
        }

        var keep = Math.Max(0, AdminOperationLimits.MaxOutputChars - 96);
        var suffix = $"\n\n[truncated: {operation} output exceeded the {AdminOperationLimits.MaxOutputChars}-character cap]";
        return value[..Math.Min(keep, value.Length)] + suffix;
    }

    private static string ScrubEnvironmentValues(string value)
    {
        try
        {
            foreach (System.Collections.DictionaryEntry entry in Environment.GetEnvironmentVariables())
            {
                var key = entry.Key?.ToString();
                var envValue = entry.Value?.ToString();
                if (string.IsNullOrEmpty(key) || string.IsNullOrEmpty(envValue) || envValue.Length < 6)
                {
                    continue;
                }

                if (!SensitiveEnvironmentMarkers.Any(marker =>
                        key.Contains(marker, StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }

                value = value.Replace(envValue, "[redacted-env]", StringComparison.Ordinal);
            }
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or InvalidOperationException)
        {
            // Environment access can be restricted in hardened hosts; the regex scrub still applies.
        }

        return value;
    }

    /// <summary>Keeps only the last <paramref name="lineCount"/> lines of a text block.</summary>
    public static string Tail(string text, int lineCount)
    {
        if (lineCount <= 0 || string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var slice = lines.Length <= lineCount ? lines : lines[^lineCount..];
        var builder = new StringBuilder();
        for (var i = 0; i < slice.Length; i++)
        {
            if (i > 0)
            {
                builder.Append('\n');
            }

            builder.Append(slice[i]);
        }

        return builder.ToString();
    }
}
