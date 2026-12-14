// Licensed under the Apache License, Version 2.0.

#if !WINDOWS_BUILD

using System.Text;
using DotNetCloud.Client.Core.Platform.Linux;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DotNetCloud.Client.Core.Tests.VirtualFiles;

/// <summary>
/// Tests for the files-on-demand backing store. Content must never be written inside the FUSE
/// mount: doing so from a FUSE callback deadlocks the mount (the `ls` never returns regression).
/// </summary>
[TestClass]
[System.Runtime.Versioning.SupportedOSPlatform("linux")]
public sealed class VfsContentStoreTests
{
    private string _root = null!;
    private VfsContentStore _store = null!;

    [TestInitialize]
    public void Initialize()
    {
        _root = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
        _store = new VfsContentStore(Path.Combine(_root, "store"));
    }

    [TestCleanup]
    public void Cleanup()
    {
        try
        {
            if (Directory.Exists(_root))
                Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
            // Best effort.
        }
    }

    [TestMethod]
    public void Write_ThenRead_ReturnsSameBytes()
    {
        var payload = Encoding.UTF8.GetBytes("hello");
        var nodeId = Guid.CreateVersion7();

        _store.Write("/home/benk/synctray/doc.txt", nodeId, payload);

        CollectionAssert.AreEqual(payload, _store.TryRead("/home/benk/synctray/doc.txt", nodeId));
        Assert.AreEqual(payload.Length, _store.TryGetLength("/home/benk/synctray/doc.txt", nodeId));
    }

    [TestMethod]
    public void TryRead_UnknownFile_ReturnsNull()
    {
        Assert.IsNull(_store.TryRead("/home/benk/synctray/missing.txt", Guid.CreateVersion7()));
        Assert.IsNull(_store.TryGetLength("/home/benk/synctray/missing.txt", Guid.CreateVersion7()));
    }

    [TestMethod]
    public void Delete_RemovesContent()
    {
        var nodeId = Guid.CreateVersion7();
        _store.Write("/home/benk/synctray/doc.txt", nodeId, [1, 2, 3]);

        _store.Delete("/home/benk/synctray/doc.txt", nodeId);

        Assert.IsNull(_store.TryRead("/home/benk/synctray/doc.txt", nodeId));
    }

    [TestMethod]
    public void Move_UnsavedFile_RelocatesPathKeyedContent()
    {
        var payload = Encoding.UTF8.GetBytes("draft");
        _store.Write("/home/benk/synctray/draft.txt", Guid.Empty, payload);

        _store.Move("/home/benk/synctray/draft.txt", "/home/benk/synctray/final.txt", Guid.Empty);

        Assert.IsNull(_store.TryRead("/home/benk/synctray/draft.txt", Guid.Empty));
        CollectionAssert.AreEqual(payload, _store.TryRead("/home/benk/synctray/final.txt", Guid.Empty));
    }

    [TestMethod]
    public void Move_NodeKeyedFile_KeepsSingleEntry()
    {
        var payload = Encoding.UTF8.GetBytes("node");
        var nodeId = Guid.CreateVersion7();
        _store.Write("/home/benk/synctray/a.txt", nodeId, payload);

        _store.Move("/home/benk/synctray/a.txt", "/home/benk/synctray/b.txt", nodeId);

        CollectionAssert.AreEqual(payload, _store.TryRead("/home/benk/synctray/b.txt", nodeId));
    }

    [TestMethod]
    public void Resolve_HostilePath_StaysUnderStoreRoot()
    {
        var hostile = "/home/benk/synctray/../../../../etc/passwd";

        var resolved = _store.Resolve(hostile, Guid.Empty);

        var rootPrefix = _store.Root.EndsWith(Path.DirectorySeparatorChar)
            ? _store.Root
            : _store.Root + Path.DirectorySeparatorChar;
        Assert.IsTrue(
            resolved.IndexOf(rootPrefix, StringComparison.Ordinal) == 0,
            "Resolved content path must stay inside the content store root.");
        Assert.IsFalse(resolved.Contains("passwd", StringComparison.Ordinal),
            "Hostile path segments must not influence the resolved file name.");
    }

    [TestMethod]
    public void Resolve_NodeKeyedContent_IsNotUnderSyncRoot()
    {
        var syncRoot = Path.Combine(_root, "synctray");
        Directory.CreateDirectory(syncRoot);

        var resolved = _store.Resolve(Path.Combine(syncRoot, "doc.txt"), Guid.CreateVersion7());

        Assert.IsFalse(
            resolved.IndexOf(Path.GetFullPath(syncRoot) + Path.DirectorySeparatorChar, StringComparison.Ordinal) == 0,
            "Content must be stored outside the FUSE mount, or the daemon will deadlock.");
    }
}

#endif
