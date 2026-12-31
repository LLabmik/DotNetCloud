using DotNetCloud.Client.Android.Services;

namespace DotNetCloud.Client.Android.Tests.Services;

[TestClass]
public sealed class TextFileEditabilityTests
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
        => Assert.IsTrue(TextFileEditability.IsTextFile(fileName, mimeType), $"{fileName} should open in the text editor.");

    [TestMethod]
    [DataRow("Report.docx", "application/vnd.openxmlformats-officedocument.wordprocessingml.document")]
    [DataRow("Budget.xlsx", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet")]
    [DataRow("photo.png", "image/png")]
    [DataRow("video.mp4", "video/mp4")]
    [DataRow("archive.zip", "application/zip")]
    [DataRow("noextension", null)]
    [DataRow(null, null)]
    public void IsTextFile_NonTextFile_ReturnsFalse(string? fileName, string? mimeType)
        => Assert.IsFalse(TextFileEditability.IsTextFile(fileName, mimeType), $"{fileName} must not open in the text editor.");

    [TestMethod]
    public void IsTextFile_TextMimeTypeWithoutExtension_ReturnsTrue()
        => Assert.IsTrue(TextFileEditability.IsTextFile("README", "text/plain"));

    [TestMethod]
    public void IsTextFile_ExtensionIsCaseInsensitive()
        => Assert.IsTrue(TextFileEditability.IsTextFile("NOTES.TXT", null));

    [TestMethod]
    [DataRow("README.md", "text/markdown")]
    [DataRow("notes.markdown", null)]
    [DataRow("doc.md", null)]
    public void IsMarkdown_MarkdownFile_ReturnsTrue(string fileName, string? mimeType)
        => Assert.IsTrue(TextFileEditability.IsMarkdown(fileName, mimeType));

    [TestMethod]
    [DataRow("notes.txt", "text/plain")]
    [DataRow("Program.cs", "text/plain")]
    [DataRow("Report.docx", "application/msword")]
    [DataRow(null, null)]
    public void IsMarkdown_NonMarkdownFile_ReturnsFalse(string? fileName, string? mimeType)
        => Assert.IsFalse(TextFileEditability.IsMarkdown(fileName, mimeType));

    [TestMethod]
    [DataRow("Dockerfile")]
    [DataRow("dockerfile")]
    [DataRow("Makefile")]
    [DataRow(".gitignore")]
    [DataRow(".editorconfig")]
    public void IsTextFile_ExtensionlessConfigFile_ReturnsTrue(string fileName)
        => Assert.IsTrue(TextFileEditability.IsTextFile(fileName, null), $"{fileName} should open in the text editor.");

    [TestMethod]
    [DataRow("notes.txt", true)]
    [DataRow("NOTES.TXT", true)]
    [DataRow("data.json", false)]
    [DataRow("README.md", false)]
    [DataRow(null, false)]
    public void IsPlainText_DetectsTxtFiles(string? fileName, bool expected)
        => Assert.AreEqual(expected, TextFileEditability.IsPlainText(fileName));

    [TestMethod]
    [DataRow("notes.txt", "File", true)]
    [DataRow("NOTES.TXT", "File", true)]
    [DataRow("data.json", "File", false)]
    [DataRow("README.md", "File", false)]
    [DataRow("notes.txt", "Folder", false)]
    public void IsDefaultTextEditorFile_OnlyTxtFilesOpenInTheEditorByDefault(string fileName, string nodeType, bool expected)
        => Assert.AreEqual(expected, TextFileEditability.IsDefaultTextEditorFile(fileName, nodeType));
}
