namespace DotNetCloud.Core.Security;

/// <summary>
/// Turns a caller-supplied display name into a single safe file-name segment.
/// </summary>
/// <remarks>
/// Shared by the archive exporters and attachment stores. Each module used to carry its own copy,
/// and the copies disagreed: some kept directory separators, which are not "invalid" characters on
/// Linux and so survived into the written name.
/// </remarks>
public static class FileNameSanitizer
{
    /// <summary>
    /// Strips any path components, replaces characters the current platform forbids in a file name,
    /// and falls back to a fixed name when nothing usable remains.
    /// </summary>
    /// <param name="fileName">The caller-supplied name.</param>
    /// <param name="fallback">The name to use when the input is empty or entirely invalid.</param>
    /// <returns>A single path segment safe to pass to <see cref="System.IO.Path.Combine(string, string)"/>.</returns>
    public static string Sanitize(string? fileName, string fallback)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fallback);

        var name = string.IsNullOrWhiteSpace(fileName)
            ? fallback
            : System.IO.Path.GetFileName(fileName.Trim());

        foreach (var invalid in System.IO.Path.GetInvalidFileNameChars())
        {
            name = name.Replace(invalid, '_');
        }

        // A leading dot-segment survives GetFileName when the input was exactly "..".
        name = name.Replace("..", "_", StringComparison.Ordinal).Trim();

        return string.IsNullOrWhiteSpace(name) ? fallback : name;
    }
}
