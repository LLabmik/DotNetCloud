using System.Text.RegularExpressions;
using DotNetCloud.Modules.Files.UI;

namespace DotNetCloud.Modules.Files.Tests.UI;

/// <summary>
/// Tests for <see cref="TextFileTypes"/> — which files the built-in plain-text editor opens when
/// Collabora is not installed.
/// </summary>
[TestClass]
public sealed class TextFileTypesTests
{
    [TestMethod]
    [DataRow("notes.txt", "text/plain")]
    [DataRow("README.md", "text/markdown")]
    [DataRow("data.csv", "text/csv")]
    [DataRow("appsettings.json", "application/json")]
    [DataRow("config.xml", "application/xml")]
    [DataRow("Program.cs", "text/plain")]
    [DataRow("script.ps1", null)]
    [DataRow("docker-compose.yml", null)]
    public void IsTextFile_TextFile_ReturnsTrue(string fileName, string? mimeType)
        => Assert.IsTrue(TextFileTypes.IsTextFile(fileName, mimeType), $"{fileName} should open in the text editor.");

    [TestMethod]
    [DataRow("Report.docx", "application/vnd.openxmlformats-officedocument.wordprocessingml.document")]
    [DataRow("Budget.xlsx", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet")]
    [DataRow("photo.png", "image/png")]
    [DataRow("video.mp4", "video/mp4")]
    [DataRow("archive.zip", "application/zip")]
    [DataRow("noextension", null)]
    [DataRow(null, null)]
    public void IsTextFile_NonTextFile_ReturnsFalse(string? fileName, string? mimeType)
        => Assert.IsFalse(TextFileTypes.IsTextFile(fileName, mimeType), $"{fileName} must not open in the text editor.");

    [TestMethod]
    public void IsTextFile_TextMimeTypeWithoutExtension_ReturnsTrue()
        => Assert.IsTrue(TextFileTypes.IsTextFile("README", "text/plain"));

    [TestMethod]
    [DataRow("README.md", "text/markdown")]
    [DataRow("notes.markdown", null)]
    [DataRow("doc.md", null)]
    public void IsMarkdown_MarkdownFile_ReturnsTrue(string fileName, string? mimeType)
        => Assert.IsTrue(TextFileTypes.IsMarkdown(fileName, mimeType));

    [TestMethod]
    [DataRow("notes.txt", "text/plain")]
    [DataRow("Program.cs", "text/plain")]
    [DataRow("Report.docx", "application/msword")]
    [DataRow(null, null)]
    public void IsMarkdown_NonMarkdownFile_ReturnsFalse(string? fileName, string? mimeType)
        => Assert.IsFalse(TextFileTypes.IsMarkdown(fileName, mimeType));

    // ─── Plain text (.txt) default editor ──────────────────────────

    [TestMethod]
    [DataRow("notes.txt")]
    [DataRow("NOTES.TXT")]
    [DataRow("archive.2026.txt")]
    public void IsPlainText_TxtFile_ReturnsTrue(string fileName)
        => Assert.IsTrue(TextFileTypes.IsPlainText(fileName));

    [TestMethod]
    [DataRow("README.md")]
    [DataRow("notes.txt.bak")]
    [DataRow("notes")]
    [DataRow(null)]
    public void IsPlainText_NotATxtFile_ReturnsFalse(string? fileName)
        => Assert.IsFalse(TextFileTypes.IsPlainText(fileName));

    [TestMethod]
    [DataRow("notes.txt")]
    [DataRow("NOTES.TXT")]
    public void IsDefaultTextEditorFile_TxtFile_ReturnsTrue(string fileName)
    {
        var node = new FileNodeViewModel { Name = fileName, NodeType = "File", MimeType = "text/plain" };

        Assert.IsTrue(TextFileTypes.IsDefaultTextEditorFile(node));
    }

    [TestMethod]
    public void IsDefaultTextEditorFile_MarkdownFile_ReturnsFalse()
    {
        // .md opens in the markdown editor, not the plain-text editor.
        var node = new FileNodeViewModel { Name = "README.md", NodeType = "File", MimeType = "text/markdown" };

        Assert.IsFalse(TextFileTypes.IsDefaultTextEditorFile(node));
    }

    [TestMethod]
    public void IsDefaultTextEditorFile_NonTxtTextFile_ReturnsFalse()
    {
        // Only .txt is the text editor's default; json/csv keep their preview-first behaviour.
        var node = new FileNodeViewModel { Name = "data.json", NodeType = "File", MimeType = "application/json" };

        Assert.IsFalse(TextFileTypes.IsDefaultTextEditorFile(node));
    }

    [TestMethod]
    public void IsDefaultTextEditorFile_ReadOnlyTxtFile_ReturnsFalse()
    {
        var node = new FileNodeViewModel { Name = "notes.txt", NodeType = "File", MimeType = "text/plain", IsReadOnly = true };

        Assert.IsFalse(TextFileTypes.IsDefaultTextEditorFile(node));
    }

    [TestMethod]
    public void IsDefaultTextEditorFile_Folder_ReturnsFalse()
    {
        var node = new FileNodeViewModel { Name = "notes.txt", NodeType = "Folder" };

        Assert.IsFalse(TextFileTypes.IsDefaultTextEditorFile(node));
    }

    [TestMethod]
    [DataRow("Dockerfile")]
    [DataRow("dockerfile")]
    [DataRow("Makefile")]
    [DataRow(".gitignore")]
    [DataRow(".gitattributes")]
    [DataRow(".editorconfig")]
    public void IsTextFile_ExtensionlessConfigFile_ReturnsTrue(string fileName)
        => Assert.IsTrue(TextFileTypes.IsTextFile(fileName, null), $"{fileName} should open in the text editor.");

    // ─── Editable text file rule (the text editor must never be offered a binary file) ──

    [TestMethod]
    [DataRow("notes.txt", "text/plain")]
    [DataRow("data.json", "application/json")]
    [DataRow("Program.cs", "text/plain")]
    [DataRow("Dockerfile", null)]
    public void IsEditableTextFile_WritableTextFile_ReturnsTrue(string fileName, string? mimeType)
    {
        var node = new FileNodeViewModel { Name = fileName, NodeType = "File", MimeType = mimeType };

        Assert.IsTrue(TextFileTypes.IsEditableTextFile(node));
    }

    [TestMethod]
    [DataRow("README.md", "text/markdown")]
    [DataRow("photo.png", "image/png")]
    [DataRow("video.mp4", "video/mp4")]
    [DataRow("archive.zip", "application/zip")]
    [DataRow("Report.docx", "application/vnd.openxmlformats-officedocument.wordprocessingml.document")]
    [DataRow("binary", null)]
    public void IsEditableTextFile_NonEditableFile_ReturnsFalse(string fileName, string? mimeType)
    {
        var node = new FileNodeViewModel { Name = fileName, NodeType = "File", MimeType = mimeType };

        Assert.IsFalse(TextFileTypes.IsEditableTextFile(node), $"{fileName} must not be offered to the text editor.");
    }

    [TestMethod]
    public void IsEditableTextFile_ReadOnlyTextFile_ReturnsFalse()
    {
        var node = new FileNodeViewModel { Name = "notes.txt", NodeType = "File", MimeType = "text/plain", IsReadOnly = true };

        Assert.IsFalse(TextFileTypes.IsEditableTextFile(node));
    }

    [TestMethod]
    public void IsEditableTextFile_Folder_ReturnsFalse()
    {
        var node = new FileNodeViewModel { Name = "notes.txt", NodeType = "Folder" };

        Assert.IsFalse(TextFileTypes.IsEditableTextFile(node));
    }

    // ─── Drift guard: the Android client carries a copy of the classification lists ──

    [TestMethod]
    public void TextFileClassification_ListsMatchTheAndroidClient()
    {
        // The Blazor Files UI and the Android client each own a copy of these lists (no shared
        // library between them). If one side gains an extension, the other must too.
        var root = FindRepositoryRoot();
        var webFile = Path.Combine(root, "src", "Modules", "Files", "DotNetCloud.Modules.Files", "UI", "TextFileTypes.cs");
        var androidFile = Path.Combine(root, "src", "Clients", "DotNetCloud.Client.Android", "Services", "TextFileEditability.cs");

        var webExtensions = ReadQuotedSet(webFile, "TextExtensions");
        var androidExtensions = ReadQuotedSet(androidFile, "TextExtensions");
        Assert.IsTrue(
            webExtensions.SetEquals(androidExtensions),
            "The web and Android text-file extension lists have drifted apart.");

        var webNames = ReadQuotedSet(webFile, "TextFileNames");
        var androidNames = ReadQuotedSet(androidFile, "TextFileNames");
        Assert.IsTrue(
            webNames.SetEquals(androidNames),
            "The web and Android extensionless text-file name lists have drifted apart.");
    }

    private static HashSet<string> ReadQuotedSet(string path, string memberName)
    {
        Assert.IsTrue(File.Exists(path), $"Expected source file {path}.");

        // Drop line comments so commented-out examples are not read as list entries.
        var lines = File.ReadAllLines(path);
        var source = string.Join('\n', lines.Select(line =>
        {
            var comment = line.IndexOf("//", StringComparison.Ordinal);
            return comment >= 0 ? line[..comment] : line;
        }));

        var member = source.IndexOf(memberName, StringComparison.Ordinal);
        Assert.IsTrue(member >= 0, $"{memberName} was not found in {path}.");
        var open = source.IndexOf('{', member);
        var close = source.IndexOf("};", open, StringComparison.Ordinal);
        Assert.IsTrue(open >= 0 && close > open, $"{memberName} initializer was not found in {path}.");

        return Regex.Matches(source[open..close], "\"([^\"]+)\"")
            .Select(m => m.Groups[1].Value)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "DotNetCloud.sln")))
            directory = directory.Parent;

        Assert.IsNotNull(directory, "Could not locate the repository root (DotNetCloud.sln).");
        return directory!.FullName;
    }
}
