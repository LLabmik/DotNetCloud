using DotNetCloud.Core.Modules;

namespace DotNetCloud.Core.Tests.Modules;

/// <summary>
/// Tests for the product-shipped module allow-list used to decide auto-granting.
/// </summary>
[TestClass]
public class BundledModulesTests
{
    [TestMethod]
    [DataRow("dotnetcloud.files")]
    [DataRow("dotnetcloud.photos")]
    [DataRow("files")]
    [DataRow("DOTNETCLOUD.CHAT")]
    public void IsBundled_ProductModule_ReturnsTrue(string moduleId)
    {
        Assert.IsTrue(BundledModules.IsBundled(moduleId));
    }

    [TestMethod]
    [DataRow("org.evil")]
    [DataRow("dotnetcloud.notarealmodule")]
    [DataRow("contoso.customapp")]
    public void IsBundled_UnknownModule_ReturnsFalse(string moduleId)
    {
        Assert.IsFalse(BundledModules.IsBundled(moduleId));
    }
}
