using System.Text;

namespace DotNetCloud.Modules.AI.Data.Services;

/// <summary>
/// Text detection and decoding for <c>files.read</c>: a strict extension allowlist plus magic-byte
/// sniffing (binaries, archives and media are refused), BOM/strict-UTF-8 decoding with a Latin-1
/// fallback, and control-character stripping.
/// </summary>
internal static class FileTextContent
{
    /// <summary>Number of leading bytes inspected for binary signatures.</summary>
    public const int SampleBytes = 8_192;

    private static readonly HashSet<string> AllowedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".md", ".markdown", ".rst", ".csv", ".tsv", ".json", ".jsonl", ".xml", ".yaml", ".yml",
        ".log", ".ini", ".cfg", ".conf", ".toml", ".properties", ".html", ".htm", ".css", ".js", ".jsx",
        ".ts", ".tsx", ".mjs", ".cjs", ".py", ".cs", ".java", ".kt", ".go", ".rs", ".rb", ".php", ".c",
        ".h", ".cpp", ".hpp", ".sh", ".bash", ".zsh", ".ps1", ".bat", ".sql", ".svg", ".ics", ".vcf",
        ".eml", ".srt", ".vtt", ".diff", ".patch", ".tex", ".adoc", ".org", ".vue", ".scss", ".less",
    };

    private static readonly byte[][] BinarySignatures =
    [
        [0x50, 0x4B, 0x03, 0x04],             // zip (also docx/xlsx/odp/odt/...)
        [0x50, 0x4B, 0x05, 0x06],             // empty zip
        [0x1F, 0x8B],                         // gzip
        [0x25, 0x50, 0x44, 0x46],             // %PDF
        [0x89, 0x50, 0x4E, 0x47],             // png
        [0xFF, 0xD8, 0xFF],                   // jpeg
        [0x47, 0x49, 0x46, 0x38],             // gif
        [0x7F, 0x45, 0x4C, 0x46],             // elf
        [0x37, 0x7A, 0xBC, 0xAF, 0x27, 0x1C], // 7z
        [0x52, 0x61, 0x72, 0x21],             // rar
        [0xD0, 0xCF, 0x11, 0xE0],             // legacy office (doc/xls/ppt)
        [0x49, 0x44, 0x33],                   // mp3 (ID3)
        [0x66, 0x4C, 0x61, 0x43],             // flac
        [0x4F, 0x67, 0x67, 0x53],             // ogg
        [0x52, 0x49, 0x46, 0x46],             // riff (wav/avi/webp)
    ];

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>True when the file name has an extension in the text allowlist.</summary>
    public static bool HasAllowedExtension(string? fileName)
    {
        var extension = Path.GetExtension(fileName ?? string.Empty);
        return !string.IsNullOrEmpty(extension) && AllowedExtensions.Contains(extension);
    }

    /// <summary>
    /// True when the leading bytes look like a binary document (known signature or NUL byte), with
    /// UTF-8/UTF-16 BOMs treated as text.
    /// </summary>
    public static bool LooksBinary(ReadOnlySpan<byte> sample)
    {
        if (sample.Length >= 3 && sample[0] == 0xEF && sample[1] == 0xBB && sample[2] == 0xBF)
        {
            return false;
        }

        if (sample.Length >= 2 && ((sample[0] == 0xFF && sample[1] == 0xFE) || (sample[0] == 0xFE && sample[1] == 0xFF)))
        {
            return false;
        }

        foreach (var signature in BinarySignatures)
        {
            if (sample.StartsWith(signature))
            {
                return true;
            }
        }

        // ISO base media (mp4/mov/m4a): "ftyp" at offset 4.
        if (sample.Length >= 12
            && sample[4] == (byte)'f' && sample[5] == (byte)'t' && sample[6] == (byte)'y' && sample[7] == (byte)'p')
        {
            return true;
        }

        return sample.IndexOf((byte)0) >= 0;
    }

    /// <summary>Decodes text bytes: BOM first, then strict UTF-8, then Latin-1.</summary>
    public static string Decode(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
        {
            return Encoding.UTF8.GetString(bytes[3..]);
        }

        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
        {
            return Encoding.Unicode.GetString(bytes[2..]);
        }

        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
        {
            return Encoding.BigEndianUnicode.GetString(bytes[2..]);
        }

        try
        {
            return StrictUtf8.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            return Encoding.Latin1.GetString(bytes);
        }
    }

    /// <summary>Removes control characters other than tab, newline and carriage return.</summary>
    public static string StripControlCharacters(string text)
    {
        StringBuilder? builder = null;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            var isControl = (c < 0x20 && c != '\n' && c != '\r' && c != '\t') || c == 0x7F;
            if (isControl)
            {
                if (builder is null)
                {
                    builder = new StringBuilder(text.Length);
                    builder.Append(text, 0, i);
                }

                continue;
            }

            builder?.Append(c);
        }

        return builder?.ToString() ?? text;
    }
}
