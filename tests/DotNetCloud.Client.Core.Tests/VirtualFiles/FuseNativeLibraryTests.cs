using System.Reflection;
using System.Runtime.InteropServices;
using DotNetCloud.Client.Core.VirtualFiles;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DotNetCloud.Client.Core.Tests.VirtualFiles;

/// <summary>
/// Tests for the native FUSE library resolver.
/// </summary>
/// <remarks>
/// The resolver lives in a Linux-only compilation unit, so it is reached through reflection; the
/// tests are skipped on platforms where the type is not compiled in.
/// </remarks>
[TestClass]
public sealed class FuseNativeLibraryTests
{
    private const string TypeName = "DotNetCloud.Client.Core.Platform.Linux.FuseNativeLibrary";

    [TestMethod]
    public void IsFuseLibraryName_DeclaredAndVersionedNames_Match()
    {
        var type = GetTypeOrInconclusive();
        var method = GetStaticMethod(type, "IsFuseLibraryName");

        foreach (var name in new[] { "fuse3", "fuse3.so", "libfuse3", "libfuse3.so", "libfuse3.so.3" })
        {
            var matched = (bool)method.Invoke(null, [name])!;
            Assert.IsTrue(matched, $"'{name}' should be treated as the FUSE library.");
        }
    }

    [TestMethod]
    public void IsFuseLibraryName_UnrelatedNames_DoNotMatch()
    {
        var type = GetTypeOrInconclusive();
        var method = GetStaticMethod(type, "IsFuseLibraryName");

        // The runtime falls back to its own probing for every name that is not FUSE, so a false
        // positive here would break unrelated native dependencies of the same assembly.
        foreach (var name in new[] { "libc", "libc.so.6", "fuse", "libfuse.so.2", string.Empty })
        {
            var matched = (bool)method.Invoke(null, [name])!;
            Assert.IsFalse(matched, $"'{name}' must not be mapped to FUSE 3.");
        }
    }

    [TestMethod]
    public void EnsureResolver_CalledTwice_DoesNotThrow()
    {
        var type = GetTypeOrInconclusive();
        var method = GetStaticMethod(type, "EnsureResolver");

        // Initialization runs once per process; a second startup (new sync context) must not fault
        // because a resolver is already installed.
        method.Invoke(null, null);
        method.Invoke(null, null);
    }

    [TestMethod]
    public void Resolve_OnLinux_MapsFuse3ImportToVersionedSoname()
    {
        if (!OperatingSystem.IsLinux())
            Assert.Inconclusive("FUSE 3 resolution is Linux-only.");

        // The regression this guards: only the versioned runtime library is installed (no
        // libfuse3.so development symlink), and the import must still resolve.
        if (!NativeLibrary.TryLoad("libfuse3.so.3", out var probe))
            Assert.Inconclusive("The FUSE 3 runtime library is not installed on this host.");

        NativeLibrary.Free(probe);

        var type = GetTypeOrInconclusive();
        var resolve = GetStaticMethod(type, "Resolve");

        var handle = (IntPtr)resolve.Invoke(
            null, ["fuse3", typeof(IVirtualFileProvider).Assembly, null])!;

        Assert.AreNotEqual(
            IntPtr.Zero,
            handle,
            "The declared 'fuse3' import should resolve to the installed libfuse3.so.3.");

        NativeLibrary.Free(handle);
    }

    private static MethodInfo GetStaticMethod(Type type, string name) =>
        type.GetMethod(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)
        ?? throw new InvalidOperationException($"{TypeName}.{name} not found.");

    private static Type GetTypeOrInconclusive()
    {
        var type = typeof(IVirtualFileProvider).Assembly.GetType(TypeName);
        if (type is null)
            Assert.Inconclusive("FuseNativeLibrary is not compiled in on this platform.");

        return type!;
    }
}
