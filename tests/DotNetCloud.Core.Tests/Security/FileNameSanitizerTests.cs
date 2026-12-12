using DotNetCloud.Core.Security;

namespace DotNetCloud.Core.Tests.Security;

[TestClass]
public class FileNameSanitizerTests
{
    [TestMethod]
    public void Sanitize_WithDirectoryTraversal_StripsPathComponents()
    {
        var result = FileNameSanitizer.Sanitize("../../etc/passwd", "export");

        Assert.AreEqual("passwd", result);
        Assert.IsFalse(result.Contains("..", StringComparison.Ordinal));
    }

    [TestMethod]
    public void Sanitize_WithDotSegment_DoesNotReturnDotSegment()
    {
        var result = FileNameSanitizer.Sanitize("..", "export");

        Assert.IsFalse(result.Contains("..", StringComparison.Ordinal));
        Assert.IsFalse(string.IsNullOrWhiteSpace(result));
    }

    [TestMethod]
    public void Sanitize_WithEmptyInput_ReturnsFallback()
    {
        Assert.AreEqual("export", FileNameSanitizer.Sanitize("   ", "export"));
        Assert.AreEqual("export", FileNameSanitizer.Sanitize(null, "export"));
    }

    [TestMethod]
    public void Sanitize_WithNormalName_KeepsIt()
    {
        Assert.AreEqual("work-items.csv", FileNameSanitizer.Sanitize("work-items.csv", "export"));
    }
}
