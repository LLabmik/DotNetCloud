using DotNetCloud.Core.Server.Configuration;

namespace DotNetCloud.Core.Server.Tests.Configuration;

/// <summary>
/// Tests for merging configured hostnames into the <c>AllowedHosts</c> allowlist.
/// </summary>
[TestClass]
public class AllowedHostsConfigurationTests
{
    [TestMethod]
    public void Merge_ConfiguredHosts_AppendsToExistingAllowlist()
    {
        var merged = AllowedHostsConfiguration.Merge(
            "localhost;*.dotnetcloud.net;*.local",
            "demo.dotnetcloud.net",
            "demo.internal.example");

        Assert.AreEqual(
            "localhost;*.dotnetcloud.net;*.local;demo.dotnetcloud.net;demo.internal.example",
            merged);
    }

    [TestMethod]
    public void Merge_DuplicateAndCaseVariantHosts_AddedOnce()
    {
        var merged = AllowedHostsConfiguration.Merge(
            "localhost;DEMO.internal.example",
            "demo.internal.example",
            "demo.dotnetcloud.net",
            "demo.dotnetcloud.net");

        Assert.AreEqual("localhost;DEMO.internal.example;demo.dotnetcloud.net", merged);
    }

    [TestMethod]
    public void Merge_MalformedHosts_Ignored()
    {
        var merged = AllowedHostsConfiguration.Merge(
            "localhost",
            null,
            "",
            "   ",
            "demo.internal.example\r\nX-Injected: 1",
            "evil.example.com;other.example.com",
            "https://demo.dotnetcloud.net",
            "*.example.com",
            ".leading.dot",
            "double..dot");

        Assert.AreEqual("localhost", merged);
    }

    [TestMethod]
    public void Merge_WildcardAllowlist_LeftUnchanged()
    {
        Assert.AreEqual("*", AllowedHostsConfiguration.Merge("*", "demo.internal.example"));
    }

    [TestMethod]
    public void Merge_NoConfiguredHosts_PreservesExistingAllowlist()
    {
        Assert.AreEqual(
            "localhost;*.local",
            AllowedHostsConfiguration.Merge("localhost; *.local"));
    }

    [TestMethod]
    public void Merge_NullAllowlistWithConfiguredHosts_ReturnsConfiguredHosts()
    {
        Assert.AreEqual(
            "demo.internal.example",
            AllowedHostsConfiguration.Merge(null, "demo.internal.example"));
    }
}
