using DotNetCloud.Client.Core.Transfer;

namespace DotNetCloud.Client.Android.Services;

/// <summary>
/// Pure decision helpers for opening (and creating) documents in Collabora Online from the Files tab.
/// Deliberately free of MAUI/Android dependencies so it compiles and runs on plain <c>net10.0</c>.
/// </summary>
public static class CollaboraEditability
{
    /// <summary>
    /// Preferred order for the "New Document" action sheet. Mirrors the Blazor web UI's
    /// <c>_collaboraNewFileExtensions</c> ordering.
    /// </summary>
    private static readonly string[] PreferredNewDocumentExtensions =
        ["docx", "xlsx", "pptx", "odt", "ods", "odp"];

    /// <summary>
    /// Extensions that keep their native handling (download &amp; open) instead of opening in
    /// Collabora — mirrors the Blazor web UI's <c>NativeEditorExtensions</c>, so the Android app
    /// agrees with the web UI about which files the office editor owns.
    /// </summary>
    private static readonly HashSet<string> NativeExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        "txt", "md", "markdown", "json", "xml", "yaml", "yml", "csv", "log",
        "html", "htm", "css", "js", "ts", "cs", "py", "sh", "bash",
        "sql", "ini", "toml", "cfg", "conf", "env"
    };

    /// <summary>
    /// Normalizes an extension (or a file name's extension) to lowercase without a leading dot.
    /// Returns an empty string when there is nothing usable.
    /// </summary>
    public static string NormalizeExtension(string? extension) =>
        string.IsNullOrWhiteSpace(extension)
            ? string.Empty
            : extension.Trim().TrimStart('.').ToLowerInvariant();

    /// <summary>
    /// True when a file should open in the embedded Collabora editor: its extension is reported by
    /// server discovery and does not belong to the native-editor set.
    /// </summary>
    /// <param name="fileName">File name (with extension).</param>
    /// <param name="supportedExtensions">Dot-less extensions reported by WOPI discovery.</param>
    public static bool IsEditable(string? fileName, IReadOnlyCollection<string>? supportedExtensions)
    {
        if (string.IsNullOrEmpty(fileName) || supportedExtensions is null || supportedExtensions.Count == 0)
            return false;

        var extension = NormalizeExtension(Path.GetExtension(fileName));
        if (extension.Length == 0 || NativeExtensions.Contains(extension))
            return false;

        return supportedExtensions.Contains(extension, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The extensions offered by the "New Document" action: the preferred document formats first
    /// (when Collabora supports them), then any remaining Collabora-supported type. Native-editor
    /// extensions are excluded, matching the web UI.
    /// </summary>
    /// <param name="supportedExtensions">Dot-less extensions reported by WOPI discovery.</param>
    public static IReadOnlyList<string> CreatableExtensions(IReadOnlyCollection<string>? supportedExtensions)
    {
        if (supportedExtensions is null || supportedExtensions.Count == 0)
            return [];

        var supported = supportedExtensions
            .Select(NormalizeExtension)
            .Where(ext => ext.Length > 0 && !NativeExtensions.Contains(ext))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var ordered = PreferredNewDocumentExtensions
            .Where(supported.Contains)
            .Concat(supported
                .Where(ext => !PreferredNewDocumentExtensions.Contains(ext, StringComparer.OrdinalIgnoreCase))
                .OrderBy(ext => ext, StringComparer.OrdinalIgnoreCase));

        return [.. ordered];
    }

    /// <summary>
    /// The MIME type recorded for a newly created (empty) document. Uses the shared client-side
    /// mapping so every format the New Document list can offer resolves to its real MIME type and
    /// both clients create identical metadata.
    /// </summary>
    /// <param name="extension">Dot-less or dotted extension.</param>
    public static string MimeTypeFor(string? extension) =>
        FileContentTypes.FromExtension(NormalizeExtension(extension)) ?? "text/plain";
}
