using DotNetCloud.UI.Shared.Components.Editors;

namespace DotNetCloud.UI.Shared.Tests;

/// <summary>
/// Tests for <see cref="TextEditorHistory"/> — the undo/redo stacks behind the plain-text editor's
/// Undo/Redo buttons and Ctrl+Z / Ctrl+Y.
/// </summary>
[TestClass]
public sealed class TextEditorHistoryTests
{
    private static readonly DateTimeOffset T0 = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);

    [TestMethod]
    public void NewHistory_HasNothingToUndoOrRedo()
    {
        var history = new TextEditorHistory();

        Assert.IsFalse(history.CanUndo);
        Assert.IsFalse(history.CanRedo);
        Assert.IsNull(history.Undo("x", default));
        Assert.IsNull(history.Redo("x", default));
    }

    [TestMethod]
    public void Record_TextChanged_EnablesUndo()
    {
        var history = new TextEditorHistory();
        history.Reset("a");

        var recorded = history.Record("ab", new TextEditorRange(2, 2), T0);

        Assert.IsTrue(recorded);
        Assert.IsTrue(history.CanUndo);
    }

    [TestMethod]
    public void Record_SameValueAsCurrent_ReturnsFalseAndAddsNoUndoStep()
    {
        var history = new TextEditorHistory();
        history.Reset("abc");

        var recorded = history.Record("abc", new TextEditorRange(1, 1), T0);

        Assert.IsFalse(recorded);
        Assert.IsFalse(history.CanUndo);
    }

    [TestMethod]
    public void Undo_RestoresThePreviousTextAndSelection()
    {
        var history = new TextEditorHistory();
        history.Reset("hello", new TextEditorRange(5, 5));
        history.Record("hello world", new TextEditorRange(11, 11), T0);

        var restored = history.Undo("hello world", new TextEditorRange(11, 11));

        Assert.IsNotNull(restored);
        Assert.AreEqual("hello", restored!.Value.Value);
        Assert.AreEqual(new TextEditorRange(5, 5), restored.Value.Selection);
        Assert.IsFalse(history.CanUndo);
        Assert.IsTrue(history.CanRedo);
    }

    [TestMethod]
    public void Redo_ReappliesTheUndoneText()
    {
        var history = new TextEditorHistory();
        history.Reset("hello");
        history.Record("hello world", new TextEditorRange(11, 11), T0);
        history.Undo("hello world", new TextEditorRange(11, 11));

        var restored = history.Redo("hello", new TextEditorRange(5, 5));

        Assert.IsNotNull(restored);
        Assert.AreEqual("hello world", restored!.Value.Value);
        Assert.AreEqual(new TextEditorRange(11, 11), restored.Value.Selection);
        Assert.IsFalse(history.CanRedo);
        Assert.IsTrue(history.CanUndo);
    }

    [TestMethod]
    public void Record_AfterUndo_ClearsTheRedoStack()
    {
        var history = new TextEditorHistory();
        history.Reset("a");
        history.Record("ab", new TextEditorRange(2, 2), T0);
        history.Undo("ab", new TextEditorRange(2, 2));

        history.Record("ax", new TextEditorRange(2, 2), T0.AddSeconds(5));

        Assert.IsFalse(history.CanRedo);
    }

    [TestMethod]
    public void Record_SingleCharacterTypingWithinWindow_CoalescesIntoOneUndoStep()
    {
        var history = new TextEditorHistory();
        history.Reset(string.Empty);

        history.Record("a", new TextEditorRange(1, 1), T0);
        history.Record("ab", new TextEditorRange(2, 2), T0.AddMilliseconds(200));
        history.Record("abc", new TextEditorRange(3, 3), T0.AddMilliseconds(400));

        Assert.AreEqual(1, history.UndoCount);

        var restored = history.Undo("abc", new TextEditorRange(3, 3));
        Assert.IsNotNull(restored);
        Assert.AreEqual(string.Empty, restored!.Value.Value);
    }

    [TestMethod]
    public void Record_SingleCharacterTypingAfterWindow_StartsANewUndoStep()
    {
        var history = new TextEditorHistory();
        history.Reset(string.Empty);

        history.Record("a", new TextEditorRange(1, 1), T0);
        history.Record("ab", new TextEditorRange(2, 2), T0 + TextEditorHistory.CoalesceWindow + TimeSpan.FromMilliseconds(1));

        Assert.AreEqual(2, history.UndoCount);
    }

    [TestMethod]
    public void Record_LargerEditWithinWindow_IsNeverCoalesced()
    {
        var history = new TextEditorHistory();
        history.Reset("hello");

        history.Record("hello!", new TextEditorRange(6, 6), T0);
        history.Record("hello! world", new TextEditorRange(12, 12), T0.AddMilliseconds(100));

        Assert.AreEqual(2, history.UndoCount);
    }

    [TestMethod]
    public void Record_MoreStepsThanCapacity_KeepsTheMostRecentUndoSteps()
    {
        var history = new TextEditorHistory(capacity: 2);
        history.Reset(string.Empty);

        history.Record("aa", default, T0);
        history.Record("aaaa", default, T0.AddSeconds(1));
        history.Record("aaaaaa", default, T0.AddSeconds(2));

        Assert.AreEqual(2, history.UndoCount);

        // The oldest step ("") was discarded, so the two remaining steps walk back to "aa" then "aaaa".
        var first = history.Undo("aaaaaa", default);
        Assert.AreEqual("aaaa", first!.Value.Value);

        var second = history.Undo("aaaa", default);
        Assert.AreEqual("aa", second!.Value.Value);

        Assert.IsNull(history.Undo("aa", default));
    }

    [TestMethod]
    public void Reset_ClearsUndoAndRedo()
    {
        var history = new TextEditorHistory();
        history.Reset("a");
        history.Record("ab", default, T0);
        history.Undo("ab", default);

        history.Reset("fresh");

        Assert.IsFalse(history.CanUndo);
        Assert.IsFalse(history.CanRedo);
        Assert.IsNull(history.Undo("fresh", default));
    }

    [TestMethod]
    public void Undo_AfterCoalescedBurst_CanStillRedoTheBurstResult()
    {
        var history = new TextEditorHistory();
        history.Reset(string.Empty);
        history.Record("a", new TextEditorRange(1, 1), T0);
        history.Record("ab", new TextEditorRange(2, 2), T0.AddMilliseconds(100));

        history.Undo("ab", new TextEditorRange(2, 2));
        var redone = history.Redo(string.Empty, default);

        Assert.IsNotNull(redone);
        Assert.AreEqual("ab", redone!.Value.Value);
    }
}
