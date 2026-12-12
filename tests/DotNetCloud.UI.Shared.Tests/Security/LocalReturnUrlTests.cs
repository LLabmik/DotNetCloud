// Licensed under the Apache License, Version 2.0.

using DotNetCloud.UI.Shared.Security;

namespace DotNetCloud.UI.Shared.Tests.Security;

/// <summary>
/// Unit tests for <see cref="LocalReturnUrl"/>.
/// </summary>
[TestClass]
public class LocalReturnUrlTests
{
    [TestMethod]
    public void IsSafeLocal_WhenPathIsLocal_ReturnsTrue()
    {
        Assert.IsTrue(LocalReturnUrl.IsSafeLocal("/apps/files"));
    }

    [TestMethod]
    public void IsSafeLocal_WhenUrlIsAbsolute_ReturnsFalse()
    {
        Assert.IsFalse(LocalReturnUrl.IsSafeLocal("https://evil.example/login"));
    }

    [TestMethod]
    public void IsSafeLocal_WhenUrlStartsDoubleSlash_ReturnsFalse()
    {
        Assert.IsFalse(LocalReturnUrl.IsSafeLocal("//evil.example"));
    }

    [TestMethod]
    public void IsSafeLocal_WhenBackslashAuthorities_ReturnsFalse()
    {
        // Browsers normalise \ to /, so /\evil.example becomes //evil.example.
        Assert.IsFalse(LocalReturnUrl.IsSafeLocal("/\\evil.example"));
    }

    [TestMethod]
    public void Get_WhenUrlIsUnsafe_ReturnsFallback()
    {
        Assert.AreEqual("/", LocalReturnUrl.Get("/\\evil.example"));
    }
}
