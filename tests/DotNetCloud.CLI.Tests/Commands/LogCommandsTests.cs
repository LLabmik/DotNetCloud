using System.Text;
using DotNetCloud.CLI.Commands;

namespace DotNetCloud.CLI.Tests.Commands;

[TestClass]
public sealed class LogCommandsTests
{
    private static MemoryStream StreamOf(params string[] lines)
        => new(Encoding.UTF8.GetBytes(string.Join('\n', lines) + "\n"));

    [TestMethod]
    public void ReadTailLines_TailSmallerThanFile_ReturnsLastLinesInOrder()
    {
        using var stream = StreamOf("one", "two", "three", "four");

        var result = LogCommands.ReadTailLines(stream, level: null, tail: 2);

        CollectionAssert.AreEqual(new[] { "three", "four" }, result);
    }

    [TestMethod]
    public void ReadTailLines_TailLargerThanFile_ReturnsAllLines()
    {
        using var stream = StreamOf("one", "two");

        var result = LogCommands.ReadTailLines(stream, level: null, tail: 10);

        CollectionAssert.AreEqual(new[] { "one", "two" }, result);
    }

    [TestMethod]
    public void ReadTailLines_ZeroTail_ReturnsEmpty()
    {
        using var stream = StreamOf("one", "two");

        var result = LogCommands.ReadTailLines(stream, level: null, tail: 0);

        Assert.AreEqual(0, result.Count);
    }

    [TestMethod]
    public void ReadTailLines_LevelFilter_ReturnsOnlyMatchingTailLines()
    {
        using var stream = StreamOf(
            "[INF] one",
            "[WRN] two",
            "[ERR] three",
            "[WRN] four");

        var result = LogCommands.ReadTailLines(stream, level: "WRN", tail: 2);

        CollectionAssert.AreEqual(new[] { "[WRN] two", "[WRN] four" }, result);
    }

    [TestMethod]
    public void ReadTailLines_LineSpanningChunkBoundary_IsDecodedIntact()
    {
        var longLine = new string('x', 9000) + " END";
        using var stream = StreamOf("first", longLine, "last");

        var result = LogCommands.ReadTailLines(stream, level: null, tail: 2);

        Assert.AreEqual(2, result.Count);
        Assert.AreEqual(longLine, result[0]);
        Assert.AreEqual("last", result[1]);
    }
}
