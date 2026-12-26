using DotNetCloud.Core.Server.AdminCli;

namespace DotNetCloud.Core.Server.Tests.AdminCli;

[TestClass]
public sealed class AdminCliAnsiTokenizerTests
{
    [TestMethod]
    public void Feed_PlainText_ReturnsUnstyledSegment()
    {
        var segments = new AdminCliAnsiTokenizer().Feed("hello");

        Assert.AreEqual(1, segments.Count);
        Assert.AreEqual("hello", segments[0].Text);
        Assert.IsNull(segments[0].CssClass);
    }

    [TestMethod]
    public void Feed_GreenThenReset_EmitsColoredThenPlain()
    {
        var segments = new AdminCliAnsiTokenizer().Feed("\u001b[32mOK\u001b[0m done");

        Assert.AreEqual(2, segments.Count);
        Assert.AreEqual("OK", segments[0].Text);
        Assert.AreEqual("ansi-green", segments[0].CssClass);
        Assert.AreEqual(" done", segments[1].Text);
        Assert.IsNull(segments[1].CssClass);
    }

    [TestMethod]
    public void Feed_BoldBrightRed_CombinesClasses()
    {
        var segments = new AdminCliAnsiTokenizer().Feed("\u001b[1;91mX\u001b[0m");

        Assert.AreEqual(1, segments.Count);
        Assert.AreEqual("X", segments[0].Text);
        Assert.AreEqual("ansi-bold ansi-bright-red", segments[0].CssClass);
    }

    [TestMethod]
    public void Feed_EscapeSequenceSplitAcrossChunks_IsStillTokenized()
    {
        var tokenizer = new AdminCliAnsiTokenizer();
        var first = tokenizer.Feed("\u001b[3");
        Assert.AreEqual(0, first.Count);

        var second = tokenizer.Feed("2mhi\u001b[0m");
        Assert.AreEqual(1, second.Count);
        Assert.AreEqual("hi", second[0].Text);
        Assert.AreEqual("ansi-green", second[0].CssClass);
    }

    [TestMethod]
    public void Feed_NonSgrAndControlCharacters_AreStripped()
    {
        var segments = new AdminCliAnsiTokenizer().Feed("\u001b[2Jclear\r\n\u0007ok");

        Assert.AreEqual(1, segments.Count);
        Assert.AreEqual("clear\nok", segments[0].Text);
        Assert.IsNull(segments[0].CssClass);
    }

    [TestMethod]
    public void Feed_BackgroundColor_IsIgnored()
    {
        var segments = new AdminCliAnsiTokenizer().Feed("\u001b[41;32mhi\u001b[0m");

        Assert.AreEqual(1, segments.Count);
        Assert.AreEqual("ansi-green", segments[0].CssClass);
    }
}
