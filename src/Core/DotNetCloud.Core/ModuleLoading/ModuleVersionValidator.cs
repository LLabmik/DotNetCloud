using System.Text.RegularExpressions;

namespace DotNetCloud.Core.Server.ModuleLoading;

/// <summary>
/// Validates the <c>version</c> value in a module manifest.
/// </summary>
/// <remarks>
/// The version is used to build file and directory names (<c>&lt;id&gt;-&lt;version&gt;.dncpkg</c>, the
/// retained rollback slot). Parsing only the part before the first <c>-</c> let a value such as
/// <c>1.0.0-/../../../../tmp/pwned</c> pass validation and then escape the package directory, so the
/// whole string is matched here and path separators are rejected.
/// </remarks>
public static partial class ModuleVersionValidator
{
    /// <summary>
    /// Returns <see langword="true"/> when <paramref name="version"/> is a semantic version with no
    /// path separators or dot-segments.
    /// </summary>
    /// <param name="version">The manifest version to validate.</param>
    public static bool IsValid(string? version)
    {
        if (string.IsNullOrWhiteSpace(version) || version.Length > 128)
        {
            return false;
        }

        return VersionPattern().IsMatch(version);
    }

    // Major.minor.patch, optionally followed by -prerelease and/or +build. The character class
    // deliberately excludes '/', '\' and any whitespace.
    [GeneratedRegex(@"^\d+\.\d+\.\d+([-+][0-9A-Za-z][0-9A-Za-z.+-]*)?$", RegexOptions.CultureInvariant)]
    private static partial Regex VersionPattern();
}
