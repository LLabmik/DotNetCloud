using DotNetCloud.UI.Shared.Components.Editors;

namespace DotNetCloud.UI.Shared.Tests;

/// <summary>
/// Tests for <see cref="TextEditorEditing"/> — the pure text edits behind the plain-text editor's
/// line counter, indent/outdent helpers and find.
/// </summary>
[TestClass]
public sealed class TextEditorEditingTests
{
    // ─── CountLines ─────────────────────────────────────────────────────

    [TestMethod]
    [DataRow(null, 1)]
    [DataRow("", 1)]
    [DataRow("a", 1)]
    [DataRow("a\n", 2)]
    [DataRow("a\nb\nc", 3)]
    public void CountLines_VariousTexts_ReturnsLineCount(string? value, int expected)
    {
        Assert.AreEqual(expected, TextEditorEditing.CountLines(value));
    }

    // ─── Indent ─────────────────────────────────────────────────────────

    [TestMethod]
    public void Indent_CaretAtLineStart_InsertsIndentAndMovesCaretWithIt()
    {
        var result = TextEditorEditing.Indent("hello", new TextEditorRange(0, 0));

        Assert.AreEqual("    hello", result.Value);
        Assert.AreEqual(new TextEditorRange(4, 4), result.Selection);
    }

    [TestMethod]
    public void Indent_CaretMidLine_LeavesTextInPlaceAndMovesCaret()
    {
        var result = TextEditorEditing.Indent("hello", new TextEditorRange(2, 2));

        Assert.AreEqual("    hello", result.Value);
        Assert.AreEqual(new TextEditorRange(6, 6), result.Selection);
    }

    [TestMethod]
    public void Indent_MultipleLinesSelected_IndentsEveryCoveredLine()
    {
        var result = TextEditorEditing.Indent("a\nb", new TextEditorRange(0, 3));

        Assert.AreEqual("    a\n    b", result.Value);
        Assert.AreEqual(new TextEditorRange(4, 11), result.Selection);
    }

    [TestMethod]
    public void Indent_SelectionEndsAtNextLineStart_DoesNotIndentTheNextLine()
    {
        // Selection covers "a\n" — the line break belongs to line 1, so line 2 must stay untouched.
        var result = TextEditorEditing.Indent("a\nb", new TextEditorRange(0, 2));

        Assert.AreEqual("    a\nb", result.Value);
        Assert.AreEqual(new TextEditorRange(4, 6), result.Selection);
    }

    [TestMethod]
    public void Indent_MultiLineSelectionStartingMidLine_UsesCustomIndentUnit()
    {
        var result = TextEditorEditing.Indent("ab\ncd", new TextEditorRange(1, 4), "\t");

        Assert.AreEqual("\tab\n\tcd", result.Value);
        Assert.AreEqual(new TextEditorRange(2, 6), result.Selection);
    }

    [TestMethod]
    public void Indent_EmptyIndentUnit_ReturnsTextUnchanged()
    {
        var result = TextEditorEditing.Indent("hello", new TextEditorRange(0, 0), string.Empty);

        Assert.AreEqual("hello", result.Value);
        Assert.AreEqual(new TextEditorRange(0, 0), result.Selection);
    }

    [TestMethod]
    public void Indent_SelectionOutOfRange_IsClamped()
    {
        var result = TextEditorEditing.Indent("ab", new TextEditorRange(50, 99));

        Assert.AreEqual("    ab", result.Value);
        Assert.AreEqual(new TextEditorRange(6, 6), result.Selection);
    }

    // ─── Outdent ────────────────────────────────────────────────────────

    [TestMethod]
    public void Outdent_IndentedLine_RemovesUpToIndentWidthSpaces()
    {
        var result = TextEditorEditing.Outdent("      hello", new TextEditorRange(6, 6));

        Assert.AreEqual("  hello", result.Value);
        Assert.AreEqual(new TextEditorRange(2, 2), result.Selection);
    }

    [TestMethod]
    public void Outdent_TabIndent_RemovesTheTab()
    {
        var result = TextEditorEditing.Outdent("\thello", new TextEditorRange(1, 1));

        Assert.AreEqual("hello", result.Value);
        Assert.AreEqual(new TextEditorRange(0, 0), result.Selection);
    }

    [TestMethod]
    public void Outdent_LineWithoutLeadingWhitespace_LeavesTextUnchanged()
    {
        var result = TextEditorEditing.Outdent("hello", new TextEditorRange(2, 2));

        Assert.AreEqual("hello", result.Value);
        Assert.AreEqual(new TextEditorRange(2, 2), result.Selection);
    }

    [TestMethod]
    public void Outdent_MultipleLinesSelected_OutdentsEveryCoveredLine()
    {
        var result = TextEditorEditing.Outdent("    a\n  b", new TextEditorRange(0, 9));

        Assert.AreEqual("a\nb", result.Value);
        Assert.AreEqual(new TextEditorRange(0, 3), result.Selection);
    }

    [TestMethod]
    public void Outdent_CaretInsideRemovedWhitespace_CollapsesToLineStart()
    {
        var result = TextEditorEditing.Outdent("    hello", new TextEditorRange(2, 2));

        Assert.AreEqual("hello", result.Value);
        Assert.AreEqual(new TextEditorRange(0, 0), result.Selection);
    }

    [TestMethod]
    public void Outdent_CustomIndentWidth_RemovesOnlyThatManySpaces()
    {
        var result = TextEditorEditing.Outdent("    hello", new TextEditorRange(0, 0), 2);

        Assert.AreEqual("  hello", result.Value);
    }

    // ─── Find ───────────────────────────────────────────────────────────

    [TestMethod]
    public void Find_Forward_ReturnsFirstMatchAtOrAfterOrigin()
    {
        var result = TextEditorEditing.Find("alpha beta alpha", "alpha", 0);

        Assert.IsNotNull(result);
        Assert.AreEqual(0, result!.Value.Index);
        Assert.AreEqual(5, result.Value.Length);
        Assert.AreEqual(1, result.Value.MatchNumber);
        Assert.AreEqual(2, result.Value.MatchCount);
        Assert.IsFalse(result.Value.Wrapped);
    }

    [TestMethod]
    public void Find_ForwardFromAfterFirstMatch_ReturnsSecondMatch()
    {
        var result = TextEditorEditing.Find("alpha beta alpha", "alpha", 5);

        Assert.IsNotNull(result);
        Assert.AreEqual(11, result!.Value.Index);
        Assert.AreEqual(2, result.Value.MatchNumber);
        Assert.IsFalse(result.Value.Wrapped);
    }

    [TestMethod]
    public void Find_ForwardPastLastMatch_WrapsToTheFirstMatch()
    {
        var result = TextEditorEditing.Find("alpha beta alpha", "alpha", 13);

        Assert.IsNotNull(result);
        Assert.AreEqual(0, result!.Value.Index);
        Assert.AreEqual(1, result.Value.MatchNumber);
        Assert.IsTrue(result.Value.Wrapped);
    }

    [TestMethod]
    public void Find_BackwardFromEnd_ReturnsLastMatchBeforeOrigin()
    {
        var result = TextEditorEditing.Find("alpha beta alpha", "alpha", 13, backwards: true);

        Assert.IsNotNull(result);
        Assert.AreEqual(11, result!.Value.Index);
        Assert.AreEqual(2, result.Value.MatchNumber);
        Assert.IsFalse(result.Value.Wrapped);
    }

    [TestMethod]
    public void Find_BackwardAtStart_WrapsToTheLastMatch()
    {
        var result = TextEditorEditing.Find("alpha beta alpha", "alpha", 0, backwards: true);

        Assert.IsNotNull(result);
        Assert.AreEqual(11, result!.Value.Index);
        Assert.AreEqual(2, result.Value.MatchNumber);
        Assert.IsTrue(result.Value.Wrapped);
    }

    [TestMethod]
    public void Find_CaseInsensitiveByDefault_MatchesBothCasings()
    {
        var result = TextEditorEditing.Find("Hello hello", "HELLO", 0);

        Assert.IsNotNull(result);
        Assert.AreEqual(0, result!.Value.Index);
        Assert.AreEqual(2, result.Value.MatchCount);
    }

    [TestMethod]
    public void Find_CaseSensitive_MatchesOnlyTheExactCasing()
    {
        var result = TextEditorEditing.Find("Hello hello", "Hello", 0, caseSensitive: true);

        Assert.IsNotNull(result);
        Assert.AreEqual(0, result!.Value.Index);
        Assert.AreEqual(1, result.Value.MatchCount);
        Assert.IsNull(TextEditorEditing.Find("Hello hello", "HELLO", 0, caseSensitive: true));
    }

    [TestMethod]
    public void Find_NoMatch_ReturnsNull()
        => Assert.IsNull(TextEditorEditing.Find("hello", "zzz", 0));

    [TestMethod]
    public void Find_EmptyQuery_ReturnsNull()
    {
        Assert.IsNull(TextEditorEditing.Find("hello", string.Empty, 0));
        Assert.IsNull(TextEditorEditing.Find("hello", null!, 0));
    }

    [TestMethod]
    public void Find_OverlappingOccurrences_AreNotCountedTwice()
    {
        var result = TextEditorEditing.Find("aaaa", "aa", 0);

        Assert.IsNotNull(result);
        Assert.AreEqual(2, result!.Value.MatchCount);
    }

    [TestMethod]
    public void Find_OriginOutOfRange_IsClamped()
    {
        var result = TextEditorEditing.Find("alpha", "alpha", 999);

        Assert.IsNotNull(result);
        Assert.AreEqual(0, result!.Value.Index);
        Assert.IsTrue(result.Value.Wrapped);
    }
}
