namespace DotNetCloud.Client.Android.Services;

/// <summary>
/// Size limits for the Android plain-text editor. Mirrors the web UI's
/// <c>TextEditorLimits</c> (Files module): the editor holds the whole file in memory and in an
/// <c>Editor</c> control, so it refuses files above <see cref="MaxEditableBytes"/>; the inline
/// content endpoint accepts up to <see cref="MaxSaveBytes"/>.
/// </summary>
public static class TextEditorLimits
{
    /// <summary>Largest file (in bytes) the text editor will open — 2 MB.</summary>
    public const int MaxEditableBytes = 2 * 1024 * 1024;

    /// <summary>Largest body (in bytes) accepted by the inline content PUT endpoint — 10 MB.</summary>
    public const int MaxSaveBytes = 10 * 1024 * 1024;

    /// <summary>The message shown when a file is too large to open in the text editor.</summary>
    public static string TooLargeMessage =>
        $"This file is too large for the text editor (limit {MaxEditableBytes / (1024 * 1024)} MB). Download it instead.";

    /// <summary>The message shown when the edited text is too large to save.</summary>
    public static string TooLargeToSaveMessage =>
        $"This file is too large to save from the text editor (limit {MaxSaveBytes / (1024 * 1024)} MB).";

    /// <summary>
    /// True when <paramref name="sizeBytes"/> is above the editor's open limit.
    /// </summary>
    /// <param name="sizeBytes">The file size in bytes.</param>
    /// <returns>True when the file is too large to open in the text editor.</returns>
    public static bool IsTooLargeToOpen(long sizeBytes) => sizeBytes > MaxEditableBytes;

    /// <summary>
    /// True when <paramref name="byteCount"/> is above the inline save limit.
    /// </summary>
    /// <param name="byteCount">The UTF-8 byte length of the text to save.</param>
    /// <returns>True when the text is too large to save.</returns>
    public static bool IsTooLargeToSave(long byteCount) => byteCount > MaxSaveBytes;
}
