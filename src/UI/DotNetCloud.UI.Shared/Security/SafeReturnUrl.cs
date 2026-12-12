// Licensed under the Apache License, Version 2.0.

namespace DotNetCloud.UI.Shared.Security;

/// <summary>
/// Validates the <c>returnUrl</c> query parameter used after login, password change and MFA.
/// </summary>
public static class LocalReturnUrl
{
    /// <summary>
    /// Returns <paramref name="returnUrl"/> when it is a local path, otherwise
    /// <paramref name="fallback"/>.
    /// </summary>
    public static string Get(string? returnUrl, string fallback = "/") =>
        IsSafeLocal(returnUrl) ? returnUrl! : fallback;

    /// <summary>
    /// True when <paramref name="returnUrl"/> is a path on this origin.
    /// </summary>
    /// <remarks>
    /// Browsers normalise a backslash to a forward slash for http(s), so <c>/\evil.com</c> passes a
    /// naive "starts with / and not //" check and then navigates to <c>//evil.com</c>. Reject any
    /// backslash and require a relative URI with a single leading slash.
    /// </remarks>
    public static bool IsSafeLocal(string? returnUrl)
    {
        if (string.IsNullOrWhiteSpace(returnUrl))
            return false;

        if (returnUrl.Contains('\\', StringComparison.Ordinal))
            return false;

        if (returnUrl[0] != '/'
            || returnUrl.StartsWith("//", StringComparison.Ordinal))
        {
            return false;
        }

        return Uri.TryCreate(returnUrl, UriKind.Relative, out _);
    }
}
