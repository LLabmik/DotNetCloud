using DotNetCloud.Client.Android.Services;

namespace DotNetCloud.Client.Android.Tests.Services;

/// <summary>
/// Tests for <see cref="TextEditorLimits"/> — the size limits the Android text editor applies
/// before loading a file and before saving its text.
/// </summary>
[TestClass]
public sealed class TextEditorLimitsTests
{
    [TestMethod]
    [DataRow(0, false)]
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
    public void TextFileTooLargeException_MapsToTheFriendlyLimitsMessage()
    {
        var exception = new TextFileTooLargeException(3_000_000, TextEditorLimits.MaxEditableBytes);

        Assert.AreEqual(TextEditorLimits.TooLargeMessage, ApiExceptionHelper.GetUserFriendlyMessage(exception));
    }
}
