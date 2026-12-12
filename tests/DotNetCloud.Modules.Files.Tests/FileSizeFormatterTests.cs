using DotNetCloud.Modules.Files;

namespace DotNetCloud.Modules.Files.Tests;

/// <summary>
/// Tests for the shared size formatter used by every Files surface.
/// </summary>
[TestClass]
public class FileSizeFormatterTests
{
    [TestMethod]
    [DataRow(0L, "0 B")]
    [DataRow(1023L, "1023 B")]
    [DataRow(1024L, "1.0 KB")]
    [DataRow(1536L, "1.5 KB")]
    [DataRow(1024L * 1024, "1.0 MB")]
    [DataRow(1024L * 1024 * 1024, "1.00 GB")]
    [DataRow(3L * 1024 * 1024 * 1024 / 2, "1.50 GB")]
    public void Format_AllUnits_UsesTheDocumentedPrecision(long bytes, string expected)
    {
        Assert.AreEqual(expected, FileSizeFormatter.Format(bytes));
    }
}
