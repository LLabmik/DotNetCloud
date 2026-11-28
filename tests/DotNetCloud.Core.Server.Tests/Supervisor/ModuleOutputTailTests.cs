using DotNetCloud.Core.Server.Supervisor;

namespace DotNetCloud.Core.Server.Tests.Supervisor;

/// <summary>
/// Covers the bounded ring the supervisor keeps of a module's own output.
/// </summary>
[TestClass]
public class ModuleOutputTailTests
{
    [TestMethod]
    public void Read_ReturnsWhatWasAdded_OldestFirst()
    {
        var tail = new ModuleOutputTail();

        tail.Add("m", "first", isError: false);
        tail.Add("m", "second", isError: true);

        var lines = tail.Read("m");
        Assert.AreEqual(2, lines.Count);
        Assert.AreEqual("first", lines[0].Text);
        Assert.IsFalse(lines[0].IsError);
        Assert.AreEqual("second", lines[1].Text);
        Assert.IsTrue(lines[1].IsError, "stderr must stay distinguishable from stdout");
    }

    [TestMethod]
    public void Add_KeepsOnlyTheMostRecentLines()
    {
        var tail = new ModuleOutputTail();

        for (var i = 0; i < ModuleOutputTail.LinesPerModule + 10; i++)
        {
            tail.Add("m", $"line {i}", isError: false);
        }

        var lines = tail.Read("m");
        Assert.AreEqual(ModuleOutputTail.LinesPerModule, lines.Count, "the ring must stay bounded");
        Assert.AreEqual("line 10", lines[0].Text);
        Assert.AreEqual($"line {ModuleOutputTail.LinesPerModule + 9}", lines[^1].Text);
    }

    [TestMethod]
    public void Read_ForAnotherModule_IsEmpty()
    {
        var tail = new ModuleOutputTail();
        tail.Add("a", "noise", isError: false);

        Assert.AreEqual(0, tail.Read("b").Count, "one module's output must never appear under another");
    }

    [TestMethod]
    public void Clear_ForgetsTheModule_SoARestartStartsEmpty()
    {
        var tail = new ModuleOutputTail();
        tail.Add("m", "from the process that stopped", isError: false);

        tail.Clear("m");

        Assert.AreEqual(0, tail.Read("m").Count);
    }

    [TestMethod]
    public void Add_TruncatesARunawayLine()
    {
        var tail = new ModuleOutputTail();

        tail.Add("m", new string('x', 5_000), isError: false);

        var line = tail.Read("m")[0];
        Assert.IsTrue(line.Text.Length < 2_100, $"one huge line must not fill the ring ({line.Text.Length} chars)");
        StringAssert.EndsWith(line.Text, "...");
    }
}
