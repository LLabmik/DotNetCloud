using DotNetCloud.Modules.Files.UI;

namespace DotNetCloud.Modules.Files.Tests.UI;

/// <summary>
/// Tests for <see cref="TextEditorLimits"/> — the size limits the text editor applies before
/// loading a file and before saving its text.
/// </summary>
[TestClass]
public sealed class TextEditorLimitsTests
{
    [TestMethod]
    [DataRow(0, false)]
    [DataRow(1024, false)]
    [DataRow(TextEditorLimits.MaxEditableBytes, false)]
    [DataRow(TextEditorLimits.MaxEditableBytes + 1, true)]
    public void IsTooLargeToOpen_ChecksTheBoundary(long sizeBytes, bool expected)
        => Assert.AreEqual(expected, TextEditorLimits.IsTooLargeToOpen(sizeBytes));

    [TestMethod]
    [DataRow(0, false)]
    [DataRow(TextEditorLimits.MaxSaveBytes, false)]
    [DataRow(TextEditorLimits.MaxSaveBytes + 1, true)]
    public void IsTooLargeToSave_ChecksTheBoundary(long byteCount, bool expected)
        => Assert.AreEqual(expected, TextEditorLimits.IsTooLargeToSave(byteCount));

    [TestMethod]
    public void Messages_MentionTheLimits()
    {
        StringAssert.Contains(TextEditorLimits.TooLargeMessage, "2 MB");
        StringAssert.Contains(TextEditorLimits.TooLargeToSaveMessage, "10 MB");
    }
}
