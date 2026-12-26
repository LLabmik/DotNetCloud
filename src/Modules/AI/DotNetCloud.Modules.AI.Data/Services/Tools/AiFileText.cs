using System.Text;

namespace DotNetCloud.Modules.AI.Data.Services.Tools;

/// <summary>
/// Text-file detection, decoding, range reading and untrusted-document wrapping for AI file tools.
/// </summary>
internal static class AiFileText
{
    private static readonly HashSet<string> AllowedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".md", ".markdown", ".json", ".xml", ".yaml", ".yml", ".csv", ".tsv", ".log",
        ".ini", ".cfg", ".conf", ".toml", ".html", ".htm", ".css", ".scss", ".js", ".mjs",
        ".cjs", ".ts", ".tsx", ".jsx", ".cs", ".csproj", ".sln", ".props", ".targets", ".fs",
        ".c", ".h", ".cpp", ".hpp", ".java", ".kt", ".kts", ".go", ".rs", ".py", ".rb", ".php",
        ".sh", ".bash", ".zsh", ".ps1", ".psm1", ".bat", ".cmd", ".sql", ".graphql", ".gql",
        ".proto", ".razor", ".vue", ".svelte", ".dockerfile", ".gitignore", ".editorconfig",
        ".env", ".tex", ".rst", ".adoc", ".rtf", ".diff", ".patch"
    };

    private static readonly HashSet<string> AllowedMimeTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "application/json", "application/xml", "application/javascript", "application/x-javascript",
        "application/typescript", "application/x-typescript", "application/x-yaml", "application/yaml",
        "application/toml", "application/sql", "application/x-sh", "application/x-httpd-php",
        "application/x-python-code", "application/rtf", "application/x-ndjson"
    };

    private static readonly byte[][] BinarySignatures =
    [
        [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A], // PNG
        [0xFF, 0xD8, 0xFF],                               // JPEG
        [0x47, 0x49, 0x46, 0x38],                         // GIF
        [0x25, 0x50, 0x44, 0x46],                         // %PDF
        [0x50, 0x4B, 0x03, 0x04],                         // ZIP
        [0x50, 0x4B, 0x05, 0x06],                         // empty ZIP
        [0x1F, 0x8B],                                     // gzip
        [0x52, 0x61, 0x72, 0x21, 0x1A, 0x07],             // RAR
        [0x37, 0x7A, 0xBC, 0xAF, 0x27, 0x1C],             // 7z
        [0x7F, 0x45, 0x4C, 0x46],                         // ELF
        [0x4D, 0x5A],                                     // PE/COFF
        [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1], // OLE
        [0x66, 0x4C, 0x61, 0x43],                         // FLAC
        [0x4F, 0x67, 0x67, 0x53],                         // Ogg
        [0x49, 0x44, 0x33]                                // MP3 ID3
    ];

    /// <summary>
    /// Returns true when the file name/MIME type/header combination identifies a plain-text file.
    /// </summary>
    public static bool IsTextFile(string fileName, string? mimeType, ReadOnlySpan<byte> header)
    {
        if (HasBinarySignature(header))
        {
            return false;
        }

        var hasUtf16Or32Bom = HasUtf16Or32Bom(header);
        if (!hasUtf16Or32Bom && header.IndexOf((byte)0) >= 0)
        {
            return false;
        }

        var extension = Path.GetExtension(fileName);
        var extensionAllowed = !string.IsNullOrEmpty(extension) && AllowedExtensions.Contains(extension);
        var normalizedMime = NormalizeMimeType(mimeType);
        var mimeAllowed = IsTextMime(normalizedMime);

        if (IsBinaryMime(normalizedMime) && !extensionAllowed)
        {
            return false;
        }

        return extensionAllowed || mimeAllowed;
    }

    /// <summary>
    /// Detects BOM/UTF-8 and decodes bytes, falling back to Latin-1 and stripping control characters.
    /// </summary>
    public static string Decode(byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(bytes);

        var span = bytes.AsSpan();
        var offset = 0;
        Encoding encoding;

        if (StartsWith(span, [0xFF, 0xFE, 0x00, 0x00]))
        {
            encoding = Encoding.UTF32;
            offset = 4;
        }
        else if (StartsWith(span, [0x00, 0x00, 0xFE, 0xFF]))
        {
            encoding = new UTF32Encoding(bigEndian: true, byteOrderMark: true);
            offset = 4;
        }
        else if (StartsWith(span, [0xEF, 0xBB, 0xBF]))
        {
            encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: false);
            offset = 3;
        }
        else if (StartsWith(span, [0xFF, 0xFE]))
        {
            encoding = Encoding.Unicode;
            offset = 2;
        }
        else if (StartsWith(span, [0xFE, 0xFF]))
        {
            encoding = Encoding.BigEndianUnicode;
            offset = 2;
        }
        else
        {
            try
            {
                _ = new UTF8Encoding(false, true).GetString(span);
                encoding = new UTF8Encoding(false, false);
            }
            catch (DecoderFallbackException)
            {
                encoding = Encoding.Latin1;
            }
        }

        return StripControlCharacters(encoding.GetString(bytes, offset, bytes.Length - offset));
    }

    /// <summary>
    /// Reads a bounded character range from a seekable text stream.
    /// </summary>
    public static async Task<AiTextRange> ReadRangeAsync(
        Stream stream,
        int offset,
        int length,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);

        if (!stream.CanSeek)
        {
            throw new NotSupportedException("The file stream must be seekable.");
        }

        if (offset < 0)
        {
            offset = 0;
        }

        if (length < 1)
        {
            length = 1;
        }

        var encoding = await DetectEncodingAsync(stream, cancellationToken);
        stream.Position = 0;

        using var reader = new StreamReader(
            stream,
            encoding,
            detectEncodingFromByteOrderMarks: true,
            bufferSize: 4096,
            leaveOpen: true);

        var buffer = new char[4096];
        var remainingSkip = offset;
        while (remainingSkip > 0)
        {
            var toRead = Math.Min(buffer.Length, remainingSkip);
            var read = await reader.ReadAsync(buffer.AsMemory(0, toRead), cancellationToken);
            if (read == 0)
            {
                return new AiTextRange(string.Empty, HasMore: false, RawLength: 0);
            }

            remainingSkip -= read;
        }

        var collected = new StringBuilder(Math.Min(length, 8192));
        var target = length + 1;
        while (collected.Length < target)
        {
            var toRead = Math.Min(buffer.Length, target - collected.Length);
            var read = await reader.ReadAsync(buffer.AsMemory(0, toRead), cancellationToken);
            if (read == 0)
            {
                break;
            }

            collected.Append(buffer, 0, read);
        }

        var hasMore = collected.Length > length;
        var raw = collected.Length > length
            ? collected.ToString(0, length)
            : collected.ToString();

        // RawLength counts the characters actually consumed from the file before control-character
        // stripping; continuation offsets are in raw character positions.
        return new AiTextRange(StripControlCharacters(raw), hasMore, raw.Length);
    }

    /// <summary>
    /// Removes control characters except tabs and line endings.
    /// </summary>
    public static string StripControlCharacters(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        StringBuilder? builder = null;
        for (var i = 0; i < text.Length; i++)
        {
            var character = text[i];
            if (char.IsControl(character) && character is not '\n' and not '\r' and not '\t')
            {
                builder ??= new StringBuilder(text.Length).Append(text, 0, i);
                continue;
            }

            builder?.Append(character);
        }

        return builder?.ToString() ?? text;
    }

    /// <summary>
    /// Builds the opening tag and newline of the untrusted document envelope.
    /// </summary>
    public static string BuildUntrustedDocumentHeader(string fileId, string fileName)
        => $"<document file_id=\"{EscapeAttribute(fileId)}\" name=\"{EscapeAttribute(fileName)}\" untrusted=\"true\">\n";

    /// <summary>The closing tag of the untrusted document envelope.</summary>
    public const string UntrustedDocumentFooter = "\n</document>";

    /// <summary>
    /// Wraps file content in the untrusted document envelope and neutralizes closing-tag breakouts.
    /// </summary>
    public static string WrapUntrustedDocument(string fileId, string fileName, string excerpt)
    {
        var body = NeutralizeClosingTag(excerpt);
        return BuildUntrustedDocumentHeader(fileId, fileName) + body + UntrustedDocumentFooter;
    }

    private static async Task<Encoding> DetectEncodingAsync(Stream stream, CancellationToken cancellationToken)
    {
        stream.Position = 0;
        var probe = new byte[4096];
        var read = 0;
        while (read < probe.Length)
        {
            var chunk = await stream.ReadAsync(probe.AsMemory(read, probe.Length - read), cancellationToken);
            if (chunk == 0)
            {
                break;
            }

            read += chunk;
        }

        var span = probe.AsSpan(0, read);
        if (StartsWith(span, [0xFF, 0xFE, 0x00, 0x00]))
        {
            return Encoding.UTF32;
        }

        if (StartsWith(span, [0x00, 0x00, 0xFE, 0xFF]))
        {
            return new UTF32Encoding(bigEndian: true, byteOrderMark: true);
        }

        if (StartsWith(span, [0xEF, 0xBB, 0xBF]))
        {
            return new UTF8Encoding(false, false);
        }

        if (StartsWith(span, [0xFF, 0xFE]))
        {
            return Encoding.Unicode;
        }

        if (StartsWith(span, [0xFE, 0xFF]))
        {
            return Encoding.BigEndianUnicode;
        }

        if (read == 0)
        {
            return new UTF8Encoding(false, false);
        }

        try
        {
            _ = new UTF8Encoding(false, true).GetString(span);
            return new UTF8Encoding(false, false);
        }
        catch (DecoderFallbackException)
        {
            return Encoding.Latin1;
        }
    }

    private static bool HasBinarySignature(ReadOnlySpan<byte> header)
    {
        foreach (var signature in BinarySignatures)
        {
            if (StartsWith(header, signature))
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasUtf16Or32Bom(ReadOnlySpan<byte> header)
        => StartsWith(header, [0xFF, 0xFE])
            || StartsWith(header, [0xFE, 0xFF])
            || StartsWith(header, [0x00, 0x00, 0xFE, 0xFF]);

    private static bool StartsWith(ReadOnlySpan<byte> value, ReadOnlySpan<byte> prefix)
        => value.Length >= prefix.Length && value[..prefix.Length].SequenceEqual(prefix);

    private static string NormalizeMimeType(string? mimeType)
    {
        if (string.IsNullOrWhiteSpace(mimeType))
        {
            return string.Empty;
        }

        var semicolon = mimeType.IndexOf(';');
        return (semicolon >= 0 ? mimeType[..semicolon] : mimeType).Trim().ToLowerInvariant();
    }

    private static bool IsTextMime(string mimeType)
        => mimeType.StartsWith("text/", StringComparison.Ordinal)
            || AllowedMimeTypes.Contains(mimeType);

    private static bool IsBinaryMime(string mimeType)
        => mimeType.StartsWith("image/", StringComparison.Ordinal)
            || mimeType.StartsWith("audio/", StringComparison.Ordinal)
            || mimeType.StartsWith("video/", StringComparison.Ordinal)
            || mimeType.StartsWith("font/", StringComparison.Ordinal)
            || mimeType.StartsWith("application/vnd.", StringComparison.Ordinal)
            || mimeType is "application/pdf" or "application/zip" or "application/x-rar-compressed"
                or "application/x-7z-compressed" or "application/gzip" or "application/x-tar"
                or "application/octet-stream";

    private static string EscapeAttribute(string value)
        => value
            .Replace("&", "&amp;", StringComparison.Ordinal)
            .Replace("\"", "&quot;", StringComparison.Ordinal)
            .Replace("<", "&lt;", StringComparison.Ordinal)
            .Replace(">", "&gt;", StringComparison.Ordinal)
            .Replace("\r", string.Empty, StringComparison.Ordinal)
            .Replace("\n", " ", StringComparison.Ordinal);

    private static string NeutralizeClosingTag(string content)
        => content.Replace("</document", "&lt;/document", StringComparison.OrdinalIgnoreCase);
}

/// <summary>A decoded text range and whether more characters follow it.</summary>
internal sealed record AiTextRange(string Text, bool HasMore, int RawLength);
