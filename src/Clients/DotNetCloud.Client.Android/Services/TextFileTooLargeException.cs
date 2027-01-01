namespace DotNetCloud.Client.Android.Services;

/// <summary>
/// Thrown when a file exceeds <see cref="TextEditorLimits.MaxEditableBytes"/> and therefore cannot
/// be loaded into the built-in plain-text editor.
/// </summary>
public sealed class TextFileTooLargeException : Exception
{
    /// <summary>Initializes a new <see cref="TextFileTooLargeException"/>.</summary>
    /// <param name="sizeBytes">The file's size in bytes.</param>
    /// <param name="maxBytes">The largest size the editor accepts.</param>
    public TextFileTooLargeException(long sizeBytes, long maxBytes)
        : base($"File is too large for the text editor ({sizeBytes} bytes; limit {maxBytes} bytes).")
    {
        SizeBytes = sizeBytes;
        MaxBytes = maxBytes;
    }

    /// <summary>Gets the file's size in bytes.</summary>
    public long SizeBytes { get; }

    /// <summary>Gets the largest file size the editor accepts, in bytes.</summary>
    public long MaxBytes { get; }
}
