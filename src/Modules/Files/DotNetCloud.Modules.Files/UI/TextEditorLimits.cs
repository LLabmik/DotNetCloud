namespace DotNetCloud.Modules.Files.UI;

/// <summary>
/// Size limits for the built-in plain-text editor. The editor loads the whole file into a browser
/// text area (and, on Blazor Server, round-trips the text on every keystroke), so it refuses to
/// open files above <see cref="MaxEditableBytes"/>. The inline content endpoint
/// (<c>PUT /api/v1/files/{id}/content</c>) accepts up to <see cref="MaxSaveBytes"/> so a file that
/// opens can always be saved back.
/// </summary>
public static class TextEditorLimits
{
    /// <summary>Largest file (in bytes) the text editor will open — 2 MB.</summary>
    public const int MaxEditableBytes = 2 * 1024 * 1024;

    /// <summary>Largest body (in bytes) accepted by the inline content PUT endpoint — 10 MB.</summary>
    public const int MaxSaveBytes = 10 * 1024 * 1024;

    /// <summary>
    /// The message shown when a file is too large to open in the text editor.
    /// </summary>
    public static string TooLargeMessage =>
        $"This file is too large for the text editor (limit {MaxEditableBytes / (1024 * 1024)} MB). Download it instead.";

    /// <summary>
    /// The message shown when the edited text is too large to save.
    /// </summary>
    public static string TooLargeToSaveMessage =>
        $"This file is too large to save from the text editor (limit {MaxSaveBytes / (1024 * 1024)} MB).";

    /// <summary>
    /// True when <paramref name="sizeBytes"/> (or a character count) is above the editor's open limit.
    /// </summary>
    /// <param name="sizeBytes">The file size in bytes (or the text length in characters).</param>
    /// <returns>True when the file is too large to open in the text editor.</returns>
    public static bool IsTooLargeToOpen(long sizeBytes) => sizeBytes > MaxEditableBytes;

    /// <summary>
    /// True when <paramref name="byteCount"/> is above the inline save limit.
    /// </summary>
    /// <param name="byteCount">The UTF-8 byte length of the text to save.</param>
    /// <returns>True when the text is too large to save.</returns>
    public static bool IsTooLargeToSave(long byteCount) => byteCount > MaxSaveBytes;
}
