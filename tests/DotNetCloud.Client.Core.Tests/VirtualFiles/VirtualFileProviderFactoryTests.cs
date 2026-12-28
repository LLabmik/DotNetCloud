using DotNetCloud.Client.Core.VirtualFiles;

namespace DotNetCloud.Client.Core.Tests.VirtualFiles;

[TestClass]
public sealed class VirtualFileProviderFactoryTests
{
    [TestMethod]
    public void ResolveSupportsVirtualFiles_Windows_ReturnsTrue()
    {
        var result = VirtualFileProviderFactory.ResolveSupportsVirtualFiles(
            isWindows: true, isLinux: false, fuseProbe: () => false);

        Assert.IsTrue(result);
    }

    [TestMethod]
    public void ResolveSupportsVirtualFiles_LinuxWithFuse_ReturnsTrue()
    {
        var result = VirtualFileProviderFactory.ResolveSupportsVirtualFiles(
            isWindows: false, isLinux: true, fuseProbe: () => true);

        Assert.IsTrue(result);
    }

    [TestMethod]
    public void ResolveSupportsVirtualFiles_LinuxWithoutFuse_ReturnsFalse()
    {
        var result = VirtualFileProviderFactory.ResolveSupportsVirtualFiles(
            isWindows: false, isLinux: true, fuseProbe: () => false);

        Assert.IsFalse(result);
    }

    [TestMethod]
    public void ResolveSupportsVirtualFiles_MacOs_ReturnsFalse()
    {
        var result = VirtualFileProviderFactory.ResolveSupportsVirtualFiles(
            isWindows: false, isLinux: false, fuseProbe: () => true);

        Assert.IsFalse(result);
    }
}
