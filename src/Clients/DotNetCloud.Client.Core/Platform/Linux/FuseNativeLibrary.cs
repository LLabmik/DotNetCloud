// Licensed under the Apache License, Version 2.0.

#if !WINDOWS_BUILD

using System.Reflection;
using System.Runtime.InteropServices;
using FuseDotNet;

namespace DotNetCloud.Client.Core.Platform.Linux;

/// <summary>
/// Resolves FuseDotNet's native library name to the FUSE 3 library that is actually installed.
/// </summary>
/// <remarks>
/// <para>
/// FuseDotNet declares its native entry points against <c>fuse3</c>, which the runtime probes as
/// <c>libfuse3.so</c> and <c>fuse3.so</c>. Distributions that install only the FUSE 3 runtime
/// package ship the versioned <c>libfuse3.so.3</c>; the unversioned <c>libfuse3.so</c> link belongs
/// to the <c>libfuse3-dev</c> package. Without the development package the mount fails with
/// <c>DllNotFoundException: Unable to load shared library 'fuse3'</c>.
/// </para>
/// <para>
/// The resolver installed here answers the import from the versioned soname, which the dynamic
/// loader finds through <c>ld.so.cache</c>, so neither the development package nor a hand-made
/// symlink is required. A FUSE 3 installation that really is absent still fails with the runtime's
/// own error, listing every name it tried.
/// </para>
/// </remarks>
internal static class FuseNativeLibrary
{
    /// <summary>The runtime soname every Linux distribution installs for FUSE 3.</summary>
    private const string RuntimeLibraryName = "libfuse3.so.3";

    /// <summary>
    /// Names the runtime (or a host application) may use for the same library. They are all
    /// resolved to <see cref="RuntimeLibraryName"/>.
    /// </summary>
    private static readonly string[] AlsoAcceptedNames =
    [
        "fuse3",
        "fuse3.so",
        "libfuse3",
        "libfuse3.so",
    ];

    /// <summary>
    /// Absolute locations used when the dynamic loader's cache does not know the soname (minimal
    /// containers, unusual prefixes). The first candidate normally succeeds through the cache.
    /// </summary>
    private static readonly string[] FallbackPaths =
    [
        "/lib/x86_64-linux-gnu/libfuse3.so.3",
        "/usr/lib/x86_64-linux-gnu/libfuse3.so.3",
        "/lib/aarch64-linux-gnu/libfuse3.so.3",
        "/usr/lib/aarch64-linux-gnu/libfuse3.so.3",
        "/lib/arm-linux-gnueabihf/libfuse3.so.3",
        "/usr/lib/arm-linux-gnueabihf/libfuse3.so.3",
        "/usr/lib64/libfuse3.so.3",
        "/usr/lib/libfuse3.so.3",
        "/usr/local/lib/libfuse3.so.3",
    ];

    private static int _resolverInstalled;

    /// <summary>
    /// Installs the resolver on the FuseDotNet assembly. Safe to call more than once, and safe to
    /// call before the first mount: the runtime consults the resolver when it first resolves a
    /// native entry point.
    /// </summary>
    public static void EnsureResolver()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        if (Interlocked.Exchange(ref _resolverInstalled, 1) == 1)
        {
            return;
        }

        try
        {
            NativeLibrary.SetDllImportResolver(typeof(Fuse).Assembly, Resolve);
        }
        catch (InvalidOperationException)
        {
            // A host application already installed a resolver for FuseDotNet. Keep it and let the
            // runtime's default probing rules apply instead of replacing someone else's policy.
        }
    }

    private static IntPtr Resolve(string libraryName, Assembly assembly, DllImportSearchPath? searchPath)
    {
        if (!IsFuseLibraryName(libraryName))
        {
            return IntPtr.Zero;
        }

        if (NativeLibrary.TryLoad(RuntimeLibraryName, assembly, searchPath, out var handle))
        {
            return handle;
        }

        foreach (var path in FallbackPaths)
        {
            if (NativeLibrary.TryLoad(path, out handle))
            {
                return handle;
            }
        }

        // Zero hands control back to the runtime, which raises DllNotFoundException with the list
        // of names it tried — the diagnostic that points the user at the missing fuse3 package.
        return IntPtr.Zero;
    }

    /// <summary>
    /// Whether a P/Invoke library name refers to FUSE 3 and should be mapped to the runtime soname.
    /// </summary>
    /// <param name="libraryName">The name declared by the import.</param>
    /// <returns>True when the name denotes the FUSE 3 library.</returns>
    internal static bool IsFuseLibraryName(string libraryName) =>
        string.Equals(libraryName, RuntimeLibraryName, StringComparison.Ordinal)
        || AlsoAcceptedNames.Contains(libraryName, StringComparer.Ordinal);
}

#endif
