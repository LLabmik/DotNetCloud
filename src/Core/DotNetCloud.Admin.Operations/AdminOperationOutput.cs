using System.Text.RegularExpressions;

namespace DotNetCloud.Admin.Operations;

/// <summary>
/// Turns raw operation output into the text a module may see: credential-shaped values are
/// scrubbed and the result is length-capped.
/// </summary>
public static class AdminOperationOutput
{
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(1);

    private static readonly Regex KeyValueSecret = new(
        @"(?<key>password|passwd|pwd|secret|token|api[_-]?key|signing[_-]?key|private[_-]?key|client[_-]?secret)(?<sep>\s*[=:]\s*)(?<value>""[^""]*""|'[^']*'|\S+)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled,
        RegexTimeout);

    private static readonly Regex ConnectionStringPassword = new(
        @"(?<prefix>(?:password|pwd)\s*=\s*)(?<value>[^;""']+)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled,
        RegexTimeout);

    private static readonly Regex BearerToken = new(
        @"(?<prefix>\b(?:bearer|basic)\s+)(?<value>[A-Za-z0-9\-._~+/]+=*)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled,
        RegexTimeout);

    private static readonly Regex UrlCredentials = new(
        @"(?<prefix>://[^:/\s@]+:)(?<value>[^@\s]+)(?<suffix>@)",
        RegexOptions.CultureInvariant | RegexOptions.Compiled,
        RegexTimeout);

    private const string Replacement = "***";

    /// <summary>
    /// Scrubs credential-shaped values from <paramref name="output"/> and caps its length.
    /// </summary>
    /// <param name="output">Raw output.</param>
    /// <param name="maxChars">Maximum length of the returned text.</param>
    /// <returns>The scrubbed, capped text.</returns>
    public static string CapAndScrub(string? output, int maxChars)
    {
        if (string.IsNullOrEmpty(output))
        {
            return string.Empty;
        }

        if (maxChars < 64)
        {
            maxChars = 64;
        }

        var scrubbed = Scrub(output);

        if (scrubbed.Length <= maxChars)
        {
            return scrubbed;
        }

        var omitted = scrubbed.Length - maxChars;
        return string.Concat(scrubbed.AsSpan(0, maxChars), "\n...[truncated ", omitted.ToString(System.Globalization.CultureInfo.InvariantCulture), " chars]");
    }

    /// <summary>
    /// Replaces credential-shaped values with <c>***</c>.
    /// </summary>
    /// <param name="text">Text to scrub.</param>
    /// <returns>The scrubbed text.</returns>
    public static string Scrub(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        try
        {
            var scrubbed = KeyValueSecret.Replace(text, "${key}${sep}" + Replacement);
            scrubbed = ConnectionStringPassword.Replace(scrubbed, "${prefix}" + Replacement);
            scrubbed = BearerToken.Replace(scrubbed, "${prefix}" + Replacement);
            scrubbed = UrlCredentials.Replace(scrubbed, "${prefix}" + Replacement + "${suffix}");
            return scrubbed;
        }
        catch (RegexMatchTimeoutException)
        {
            // Fail closed: if scrubbing cannot finish, the output is withheld rather than leaked.
            return "[output withheld: credential scrub timed out]";
        }
    }
}
