using DotNetCloud.Client.Android.Services;

namespace DotNetCloud.Client.Android.Tests.Services;

[TestClass]
public sealed class TextEditHistoryTests
{
    private static readonly DateTimeOffset T0 = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);

    [TestMethod]
    public void NewHistory_HasNothingToUndoOrRedo()
    {
        var history = new TextEditHistory();

        Assert.IsFalse(history.CanUndo);
        Assert.IsFalse(history.CanRedo);
        Assert.IsNull(history.Undo("x"));
        Assert.IsNull(history.Redo("x"));
    }

    [TestMethod]
    public void Record_SameValue_ReturnsFalseAndAddsNoUndoStep()
    {
        var history = new TextEditHistory();
        history.Reset("abc");

        Assert.IsFalse(history.Record("abc", T0));
        Assert.IsFalse(history.CanUndo);
    }

    [TestMethod]
    public void Undo_RestoresThePreviousText_AndRedoReappliesIt()
    {
        var history = new TextEditHistory();
        history.Reset("hello");

        history.Record("hello world", T0);
        Assert.AreEqual("hello", history.Undo("hello world"));
        Assert.AreEqual("hello world", history.Redo("hello"));
    }

    [TestMethod]
    public void Record_AfterUndo_ClearsTheRedoStack()
    {
        var history = new TextEditHistory();
        history.Reset("a");
        history.Record("ab", T0);
        history.Undo("ab");

        history.Record("ax", T0.AddSeconds(5));

        Assert.IsFalse(history.CanRedo);
    }

    [TestMethod]
    public void Record_SingleCharacterTypingWithinWindow_CoalescesIntoOneUndoStep()
    {
        var history = new TextEditHistory();
        history.Reset(string.Empty);

        history.Record("a", T0);
        history.Record("ab", T0.AddMilliseconds(200));
        history.Record("abc", T0.AddMilliseconds(400));

        Assert.AreEqual(1, history.UndoCount);
        Assert.AreEqual(string.Empty, history.Undo("abc"));
    }

    [TestMethod]
    public void Record_SingleCharacterTypingAfterWindow_StartsANewUndoStep()
    {
        var history = new TextEditHistory();
        history.Reset(string.Empty);

        history.Record("a", T0);
        history.Record("ab", T0 + TextEditHistory.CoalesceWindow + TimeSpan.FromMilliseconds(1));

        Assert.AreEqual(2, history.UndoCount);
    }

    [TestMethod]
    public void Record_LargerEditWithinWindow_IsNeverCoalesced()
    {
        var history = new TextEditHistory();
        history.Reset("hello");

        history.Record("hello!", T0);
        history.Record("hello! world", T0.AddMilliseconds(100));

        Assert.AreEqual(2, history.UndoCount);
    }

    [TestMethod]
    public void Reset_ClearsUndoAndRedo()
    {
        var history = new TextEditHistory();
        history.Reset("a");
        history.Record("ab", T0);
        history.Undo("ab");

        history.Reset("fresh");

        Assert.IsFalse(history.CanUndo);
        Assert.IsFalse(history.CanRedo);
    }

    [TestMethod]
    public void Record_MoreStepsThanCapacity_KeepsTheMostRecentUndoSteps()
    {
        var history = new TextEditHistory(capacity: 2);
        history.Reset(string.Empty);

        history.Record("aa", T0);
        history.Record("aaaa", T0.AddSeconds(1));
        history.Record("aaaaaa", T0.AddSeconds(2));

        Assert.AreEqual(2, history.UndoCount);
        Assert.AreEqual("aaaa", history.Undo("aaaaaa"));
        Assert.AreEqual("aa", history.Undo("aaaa"));
        Assert.IsNull(history.Undo("aa"));
    }
}
