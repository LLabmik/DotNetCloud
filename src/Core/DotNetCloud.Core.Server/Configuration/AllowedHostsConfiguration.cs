namespace DotNetCloud.Core.Server.Configuration;

/// <summary>
/// Builds the host-filtering allowlist (<c>AllowedHosts</c>) from the shipped default
/// plus the hostnames configured for this instance.
/// </summary>
public static class AllowedHostsConfiguration
{
    private const int MaxHostnameLength = 253;

    /// <summary>
    /// Merges configured hostnames into a semicolon-delimited <c>AllowedHosts</c> value.
    /// Blank, duplicate (case-insensitive) and malformed entries are ignored so a bad
    /// config value cannot widen or break host filtering.
    /// </summary>
    /// <param name="allowedHosts">The current semicolon-delimited allowlist.</param>
    /// <param name="configuredHosts">
    /// Hostnames to append — typically the public domain served by the reverse proxy and
    /// the internal self-signed host.
    /// </param>
    /// <returns>The merged semicolon-delimited allowlist.</returns>
    public static string Merge(string? allowedHosts, params string?[] configuredHosts)
    {
        var merged = new List<string>();
        foreach (var entry in (allowedHosts ?? string.Empty).Split(
            ';',
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!merged.Contains(entry, StringComparer.OrdinalIgnoreCase))
            {
                merged.Add(entry);
            }
        }

        // "*" already allows every host; appending configured hostnames would not change
        // the outcome and would obscure that the allowlist is intentionally open.
        if (!merged.Contains("*", StringComparer.Ordinal))
        {
            foreach (var candidate in configuredHosts)
            {
                var host = candidate?.Trim();
                if (string.IsNullOrEmpty(host)
                    || !IsHostname(host)
                    || merged.Contains(host, StringComparer.OrdinalIgnoreCase))
                {
                    continue;
                }

                merged.Add(host);
            }
        }

        return string.Join(';', merged);
    }

    private static bool IsHostname(string value)
    {
        if (value.Length > MaxHostnameLength || value.StartsWith('.') || value.EndsWith('.'))
        {
            return false;
        }

        foreach (var c in value)
        {
            if (!char.IsAsciiLetterOrDigit(c) && c is not ('.' or '-'))
            {
                return false;
            }
        }

        return !value.Contains("..", StringComparison.Ordinal);
    }
}
