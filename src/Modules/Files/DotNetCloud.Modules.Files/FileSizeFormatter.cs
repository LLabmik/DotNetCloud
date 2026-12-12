namespace DotNetCloud.Modules.Files;

/// <summary>
/// Formats a byte count for display in the Files UI. One copy instead of seven identical ones.
/// Public so other hosts that surface Files sizes (for example the public-share page) can use
/// the same precision.
/// </summary>
public static class FileSizeFormatter
{
    /// <summary>
    /// Formats <paramref name="bytes"/> as B, KB, MB or GB with the precision the Files UI uses.
    /// </summary>
    /// <param name="bytes">The byte count.</param>
    /// <returns>A short human-readable size.</returns>
    public static string Format(long bytes)
    {
        if (bytes < 1024)
            return $"{bytes} B";
        if (bytes < 1024 * 1024)
            return $"{bytes / 1024.0:F1} KB";
        if (bytes < 1024L * 1024 * 1024)
            return $"{bytes / (1024.0 * 1024.0):F1} MB";
        return $"{bytes / (1024.0 * 1024.0 * 1024.0):F2} GB";
    }
}
