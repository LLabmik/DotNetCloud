namespace DotNetCloud.Modules.Files.Services;

/// <summary>
/// Shared MIME-type guessing used by the "New Document" flow, upload completion and the internal
/// import path, so a file is stored with the same MIME type whichever path created it.
/// </summary>
/// <remarks>
/// The office section covers every format Collabora Online advertises in WOPI discovery for the
/// Writer, Calc, Impress and Draw apps (the "New Document" list in the Files browser), so a newly
/// created document never falls back to <c>text/plain</c>.
/// </remarks>
public static class MimeTypeGuesser
{
    /// <summary>
    /// Guesses a MIME type from a file name's extension.
    /// </summary>
    /// <param name="fileName">File name (or path).</param>
    /// <returns>The guessed MIME type, or <see langword="null"/> when the extension is unknown.</returns>
    public static string? FromFileName(string fileName)
    {
        ArgumentNullException.ThrowIfNull(fileName);

        var ext = Path.GetExtension(fileName);
        if (string.IsNullOrEmpty(ext))
            return null;

        return FromExtension(ext);
    }

    /// <summary>
    /// Guesses a MIME type from an extension, with or without a leading dot.
    /// </summary>
    /// <param name="extension">File extension, e.g. <c>".ods"</c> or <c>"ods"</c>.</param>
    /// <returns>The guessed MIME type, or <see langword="null"/> when the extension is unknown.</returns>
    public static string? FromExtension(string? extension)
    {
        if (string.IsNullOrWhiteSpace(extension))
            return null;

        var normalized = extension.Trim().TrimStart('.');
        if (normalized.Length == 0)
            return null;

        return $".{normalized.ToLowerInvariant()}" switch
        {
            // Audio
            ".mp3" => "audio/mpeg",
            ".flac" => "audio/flac",
            ".ogg" or ".oga" => "audio/ogg",
            ".opus" => "audio/opus",
            ".aac" => "audio/aac",
            ".m4a" => "audio/mp4",
            ".wav" => "audio/wav",
            ".wma" => "audio/x-ms-wma",
            ".aiff" or ".aif" => "audio/aiff",
            // Video
            ".mp4" or ".m4v" => "video/mp4",
            ".mkv" => "video/x-matroska",
            ".avi" => "video/x-msvideo",
            ".mov" => "video/quicktime",
            ".webm" => "video/webm",
            // Images
            ".jpg" or ".jpeg" => "image/jpeg",
            ".png" => "image/png",
            ".gif" => "image/gif",
            ".webp" => "image/webp",
            ".svg" => "image/svg+xml",
            ".bmp" => "image/bmp",
            ".tif" or ".tiff" => "image/tiff",
            // Writer (text documents)
            ".doc" => "application/msword",
            ".docm" => "application/vnd.ms-word.document.macroEnabled.12",
            ".docx" => "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
            ".dot" => "application/msword-template",
            ".dotm" => "application/vnd.ms-word.template.macroEnabled.12",
            ".dotx" => "application/vnd.openxmlformats-officedocument.wordprocessingml.template",
            ".odt" => "application/vnd.oasis.opendocument.text",
            ".ott" => "application/vnd.oasis.opendocument.text-template",
            ".fodt" => "application/vnd.oasis.opendocument.text-flat-xml",
            ".odm" => "application/vnd.oasis.opendocument.text-master",
            ".otm" => "application/vnd.oasis.opendocument.text-master-template",
            ".oth" => "application/vnd.oasis.opendocument.text-web",
            ".rtf" => "application/rtf",
            ".sxw" => "application/vnd.sun.xml.writer",
            ".stw" => "application/vnd.sun.xml.writer.template",
            ".sxg" => "application/vnd.sun.xml.writer.global",
            ".abw" => "application/x-abiword",
            ".cwk" => "application/x-appleworks-document",
            ".fb2" => "application/x-fictionbook+xml",
            ".hwp" => "application/x-hwp",
            ".lrf" => "application/x-sony-bbeb",
            ".mw" => "application/macwriteii",
            ".p65" => "application/x-pagemaker",
            ".pdb" => "application/x-aportisdoc",
            ".wpd" => "application/vnd.wordperfect",
            ".wps" => "application/vnd.ms-works",
            ".wri" => "application/x-mswrite",
            ".602" => "application/x-t602",
            // Calc (spreadsheets)
            ".xls" => "application/vnd.ms-excel",
            ".xlsb" => "application/vnd.ms-excel.sheet.binary.macroEnabled.12",
            ".xlsm" => "application/vnd.ms-excel.sheet.macroEnabled.12",
            ".xlsx" => "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            ".xltm" => "application/vnd.ms-excel.template.macroEnabled.12",
            ".xltx" => "application/vnd.openxmlformats-officedocument.spreadsheetml.template",
            ".xla" => "application/vnd.ms-excel",
            ".xlr" => "application/vnd.ms-works",
            ".ods" => "application/vnd.oasis.opendocument.spreadsheet",
            ".ots" => "application/vnd.oasis.opendocument.spreadsheet-template",
            ".fods" => "application/vnd.oasis.opendocument.spreadsheet-flat-xml",
            ".sxc" => "application/vnd.sun.xml.calc",
            ".stc" => "application/vnd.sun.xml.calc.template",
            ".dbf" => "application/vnd.dbf",
            ".dif" => "application/x-dif-document",
            ".slk" => "text/spreadsheet",
            ".tsv" => "text/tab-separated-values",
            ".csv" => "text/csv",
            ".gnumeric" => "application/x-gnumeric",
            ".123" or ".wk1" or ".wks" => "application/vnd.lotus-1-2-3",
            ".wb1" or ".qpw" or ".wq1" or ".wq2" => "application/x-quattropro",
            // Impress (presentations)
            ".ppt" => "application/vnd.ms-powerpoint",
            ".pptm" => "application/vnd.ms-powerpoint.presentation.macroEnabled.12",
            ".pptx" => "application/vnd.openxmlformats-officedocument.presentationml.presentation",
            ".ppsx" => "application/vnd.openxmlformats-officedocument.presentationml.slideshow",
            ".pot" => "application/vnd.ms-powerpoint",
            ".potm" => "application/vnd.ms-powerpoint.template.macroEnabled.12",
            ".potx" => "application/vnd.openxmlformats-officedocument.presentationml.template",
            ".odp" => "application/vnd.oasis.opendocument.presentation",
            ".otp" => "application/vnd.oasis.opendocument.presentation-template",
            ".fodp" => "application/vnd.oasis.opendocument.presentation-flat-xml",
            ".sxi" => "application/vnd.sun.xml.impress",
            ".sti" => "application/vnd.sun.xml.impress.template",
            ".key" => "application/vnd.apple.keynote",
            // Draw and other graphics
            ".odg" => "application/vnd.oasis.opendocument.graphics",
            ".otg" => "application/vnd.oasis.opendocument.graphics-template",
            ".fodg" => "application/vnd.oasis.opendocument.graphics-flat-xml",
            ".sxd" => "application/vnd.sun.xml.draw",
            ".std" => "application/vnd.sun.xml.draw.template",
            ".cdr" => "application/vnd.corel-draw",
            ".cgm" => "image/cgm",
            ".dxf" => "image/vnd.dxf",
            ".emf" => "image/emf",
            ".fh" => "image/x-freehand",
            ".pages" => "application/vnd.apple.pages",
            ".numbers" => "application/vnd.apple.numbers",
            ".pub" => "application/vnd.ms-publisher",
            ".vsd" or ".vss" => "application/vnd.visio",
            ".vsdx" => "application/vnd.ms-visio.drawing.main+xml",
            ".wmf" => "image/wmf",
            ".wpg" => "application/x-wpg",
            // Text and source files
            ".pdf" => "application/pdf",
            ".txt" or ".log" or ".ini" or ".cfg" or ".conf" or ".env" => "text/plain",
            ".md" or ".markdown" => "text/markdown",
            ".html" or ".htm" => "text/html",
            ".json" => "application/json",
            ".xml" => "application/xml",
            ".css" => "text/css",
            ".js" => "text/javascript",
            ".ts" => "text/typescript",
            ".cs" => "text/x-csharp",
            ".py" => "text/x-python",
            ".sh" or ".bash" => "text/x-shellscript",
            ".sql" => "text/x-sql",
            ".yaml" or ".yml" => "text/yaml",
            ".toml" => "text/toml",
            _ => null,
        };
    }
}
