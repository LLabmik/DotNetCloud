using DotNetCloud.Core.Errors;
using DotNetCloud.Modules.Email.Data.Services;
using DotNetCloud.Modules.Email.Services;

namespace DotNetCloud.Modules.Email.Tests;

/// <summary>
/// Covers folder-name validation and the depth mapping both providers use for the sidebar.
/// </summary>
[TestClass]
public class EmailMailboxTests
{
    [TestMethod]
    [DataRow("Projects", true)]
    [DataRow("  Projects  ", true)]
    [DataRow("Q4 planning", true)]
    [DataRow("", false)]
    [DataRow("   ", false)]
    [DataRow("a/b", false)]
    [DataRow("a\\b", false)]
    [DataRow(".", false)]
    [DataRow("..", false)]
    [DataRow("bad\nname", false)]
    public void IsValid_FolderNames(string name, bool expected)
        => Assert.AreEqual(expected, EmailMailboxName.IsValid(name));

    [TestMethod]
    public void IsValid_OverlongName_IsRejected()
        => Assert.IsFalse(EmailMailboxName.IsValid(new string('a', EmailMailboxName.MaxLength + 1)));

    [TestMethod]
    public void Normalize_Whitespace_IsTrimmed()
        => Assert.AreEqual("Projects", EmailMailboxName.Normalize("  Projects  "));

    [TestMethod]
    public void Validate_InvalidName_ThrowsValidationException()
    {
        var exception = Assert.ThrowsExactly<ValidationException>(() => EmailMailboxName.Validate("a/b"));
        StringAssert.Contains(exception.Message, "name");
    }

    [TestMethod]
    [DataRow("INBOX", '/', 0)]
    [DataRow("INBOX/Projects", '/', 1)]
    [DataRow("INBOX/Projects/2026", '/', 2)]
    [DataRow("INBOX.Projects", '.', 1)]
    public void CountFolderDepth_ImapFullName_CountsSeparators(string fullName, char separator, int expected)
        => Assert.AreEqual(expected, ImapSmtpEmailProvider.CountFolderDepth(fullName, separator));

    [TestMethod]
    public void CountFolderDepth_NoSeparatorReported_UsesTheDefaultSlash()
        => Assert.AreEqual(1, ImapSmtpEmailProvider.CountFolderDepth("Archive/2026", '\0'));

    [TestMethod]
    [DataRow("Work", 0)]
    [DataRow("Work/Projects", 1)]
    [DataRow("Work/Projects/2026", 2)]
    public void CountLabelDepth_GmailLabelName_CountsSlashes(string labelName, int expected)
        => Assert.AreEqual(expected, GmailEmailProvider.CountLabelDepth(labelName));
}
