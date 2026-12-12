using DotNetCloud.Core.Server.ModuleLoading;

namespace DotNetCloud.Core.Tests.ModuleLoading;

/// <summary>
/// Tests for the manifest version validator (the version becomes a file/directory name).
/// </summary>
[TestClass]
public class ModuleVersionValidatorTests
{
    [TestMethod]
    [DataRow("1.0.0")]
    [DataRow("0.7.5")]
    [DataRow("1.0.0-beta.1")]
    [DataRow("2.1.1+build.42")]
    [DataRow("10.20.30-rc.1+build")]
    public void IsValid_SemanticVersion_ReturnsTrue(string version)
    {
        Assert.IsTrue(ModuleVersionValidator.IsValid(version));
    }

    [TestMethod]
    [DataRow("1.0.0-/../../../../tmp/pwned")]
    [DataRow("../1.0.0")]
    [DataRow("1.0.0/../../x")]
    [DataRow(@"1.0.0\..\..\x")]
    [DataRow("1.0.0 ")]
    [DataRow("")]
    [DataRow("1")]
    [DataRow("1.0")]
    [DataRow("v1.0.0")]
    [DataRow("1.0.0-beta/1")]
    public void IsValid_HostileOrMalformedVersion_ReturnsFalse(string version)
    {
        Assert.IsFalse(ModuleVersionValidator.IsValid(version));
    }
}
