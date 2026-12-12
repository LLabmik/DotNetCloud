using System.Net;
using DotNetCloud.Modules.Bookmarks.Data.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DotNetCloud.Modules.Bookmarks.Tests;

/// <summary>
/// Tests for the SSRF guard used by bookmark previews. The module is built against the packaged
/// SDK, so it carries its own copy of the guard; these tests pin the hostile inputs.
/// </summary>
[TestClass]
public class BookmarkSafeUrlFetcherTests
{
    [TestMethod]
    [DataRow("127.0.0.1")]
    [DataRow("10.0.0.1")]
    [DataRow("172.16.0.1")]
    [DataRow("192.168.1.1")]
    [DataRow("169.254.169.254")] // cloud metadata endpoint
    [DataRow("100.64.0.1")]      // CGNAT
    [DataRow("0.0.0.0")]
    [DataRow("0.1.2.3")]         // 0.0.0.0/8
    public void IsPrivateOrSpecialIp_PrivateAndSpecial_ReturnsTrue(string address)
    {
        Assert.IsTrue(
            SafeUrlFetcher.IsPrivateOrSpecialIp(IPAddress.Parse(address)),
            $"{address} should be blocked");
    }

    [TestMethod]
    [DataRow("8.8.8.8")]
    [DataRow("1.1.1.1")]
    [DataRow("93.184.216.34")]
    public void IsPrivateOrSpecialIp_PublicIp_ReturnsFalse(string address)
    {
        Assert.IsFalse(
            SafeUrlFetcher.IsPrivateOrSpecialIp(IPAddress.Parse(address)),
            $"{address} should be allowed");
    }

    [TestMethod]
    [DataRow("::1")]
    [DataRow("fe80::1")]
    [DataRow("fec0::1")]
    [DataRow("::ffff:192.168.1.5")]
    [DataRow("::ffff:127.0.0.1")]
    [DataRow("::")]
    public void IsPrivateOrSpecialIp_IPv6Private_ReturnsTrue(string address)
    {
        Assert.IsTrue(
            SafeUrlFetcher.IsPrivateOrSpecialIp(IPAddress.Parse(address)),
            $"{address} should be blocked");
    }

    [TestMethod]
    [DataRow("2606:4700:4700::1111")]
    public void IsPrivateOrSpecialIp_IPv6Public_ReturnsFalse(string address)
    {
        Assert.IsFalse(
            SafeUrlFetcher.IsPrivateOrSpecialIp(IPAddress.Parse(address)),
            $"{address} should be allowed");
    }

    [TestMethod]
    [DataRow("192.168.1.1")]
    [DataRow("127.0.0.1")]
    [DataRow("0.0.0.0")]
    [DataRow("::1")]
    public void IsBlockedIp_LiteralPrivateHost_ReturnsTrue(string host)
    {
        Assert.IsTrue(SafeUrlFetcher.IsBlockedIp(host), $"{host} should be blocked");
    }

    [TestMethod]
    [DataRow("example.com")]
    [DataRow("github.com")]
    [DataRow("8.8.8.8")]
    public void IsBlockedIp_PublicHost_ReturnsFalse(string host)
    {
        Assert.IsFalse(SafeUrlFetcher.IsBlockedIp(host), $"{host} should be allowed");
    }
}
