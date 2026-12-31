namespace DotNetCloud.Modules.Files.UI;

/// <summary>
/// Decides which files the built-in plain-text editor can open — the lightweight alternative to
/// Collabora for text files. The extension list mirrors the file browser's
/// <c>NativeEditorExtensions</c> (the types Collabora must never claim) so the file list, the
/// context menu and the preview agree on what counts as a text file.
/// </summary>
public static class TextFileTypes
{
    /// <summary>Extensions the plain-text editor opens (without the leading dot).</summary>
    private static readonly HashSet<string> TextExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        // Plain text, Markdown and data
        "txt", "text", "md", "markdown", "log", "csv", "tsv",
        // Structured text
        "json", "xml", "yaml", "yml", "toml", "ini", "cfg", "conf", "env", "properties",
        // Web
        "html", "htm", "css", "scss", "js", "jsx", "ts", "tsx", "razor", "cshtml",
        // Code and scripts
        "cs", "csproj", "props", "targets", "sln", "py", "sh", "bash", "ps1", "psm1", "psd1",
        "sql", "go", "rs", "java", "kt", "kts", "rb", "php", "c", "h", "cpp", "hpp", "lua", "r", "swift"
    };

    /// <summary>
    /// Exact file names (no extension) that are text files — the common extensionless config
    /// files. Compared against the whole file name, case-insensitively.
    /// </summary>
    private static readonly HashSet<string> TextFileNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "dockerfile", "makefile", ".gitignore", ".gitattributes", ".editorconfig", ".dockerignore"
    };

    /// <summary>
    /// Returns true when the file is a text file the plain-text editor can load and save.
    /// A text/* MIME type or JSON/XML always qualifies; otherwise the extension decides.
    /// </summary>
    /// <param name="fileName">The file name (with extension).</param>
    /// <param name="mimeType">The recorded MIME type, when known.</param>
    /// <returns>True when the file can be opened in the plain-text editor.</returns>
    public static bool IsTextFile(string? fileName, string? mimeType)
    {
        if (!string.IsNullOrEmpty(mimeType))
        {
            if (mimeType.StartsWith("text/", StringComparison.OrdinalIgnoreCase))
                return true;
            if (mimeType.Equals("application/json", StringComparison.OrdinalIgnoreCase)
                || mimeType.Equals("application/xml", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        if (string.IsNullOrWhiteSpace(fileName))
            return false;

        if (TextFileNames.Contains(fileName.Trim()))
            return true;

        var extension = Path.GetExtension(fileName)?.TrimStart('.').ToLowerInvariant();
        return !string.IsNullOrEmpty(extension) && TextExtensions.Contains(extension);
    }

    /// <summary>
    /// Returns true when the file is a Markdown document. Markdown keeps its rendered preview on
    /// double-click, so the file list only routes non-Markdown text files straight to the editor.
    /// </summary>
    /// <param name="fileName">The file name (with extension).</param>
    /// <param name="mimeType">The recorded MIME type, when known.</param>
    /// <returns>True when the file is Markdown.</returns>
    public static bool IsMarkdown(string? fileName, string? mimeType)
    {
        if (string.Equals(mimeType, "text/markdown", StringComparison.OrdinalIgnoreCase))
            return true;

        if (string.IsNullOrWhiteSpace(fileName))
            return false;

        var extension = Path.GetExtension(fileName)?.TrimStart('.').ToLowerInvariant();
        return extension is "md" or "markdown";
    }

    /// <summary>True when the file name ends in <c>.txt</c>.</summary>
    /// <param name="fileName">The file name (with extension).</param>
    /// <returns>True when the file is a plain-text (.txt) file.</returns>
    public static bool IsPlainText(string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
            return false;

        return string.Equals(Path.GetExtension(fileName), ".txt", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// True when the node can be opened in the built-in plain-text editor: a writable, non-Markdown
    /// text file. Binary files (images, video, archives, office documents) are never offered to the
    /// text editor — decoding them as text and saving would write a mangled new version.
    /// </summary>
    /// <param name="node">The file node to check.</param>
    /// <returns>True when the node can be opened in the text editor.</returns>
    public static bool IsEditableTextFile(FileNodeViewModel node)
    {
        ArgumentNullException.ThrowIfNull(node);

        return node.NodeType == "File"
            && !node.IsReadOnly
            && IsTextFile(node.Name, node.MimeType)
            && !IsMarkdown(node.Name, node.MimeType);
    }

    /// <summary>
    /// True when the node's default editor is the built-in text editor: a writable <c>.txt</c>
    /// file. This holds even when Collabora is installed — a .txt never opens in Collabora.
    /// Files ending in <c>.md</c> are excluded: Markdown opens in the markdown editor.
    /// </summary>
    /// <param name="node">The file node to route.</param>
    /// <returns>True when double-click should open the built-in text editor.</returns>
    public static bool IsDefaultTextEditorFile(FileNodeViewModel node)
    {
        ArgumentNullException.ThrowIfNull(node);

        return IsEditableTextFile(node) && IsPlainText(node.Name);
    }
}
