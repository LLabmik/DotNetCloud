// Licensed under the Apache License, Version 2.0.

#if !WINDOWS_BUILD

using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using DotNetCloud.Client.Core.LocalState;
using DotNetCloud.Client.Core.Platform.Linux;
using DotNetCloud.Client.Core.Transfer;
using DotNetCloud.Client.Core.VirtualFiles;
using FuseDotNet;
using LTRData.Extensions.Native.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Moq;

namespace DotNetCloud.Client.Core.Tests.VirtualFiles;

/// <summary>
/// Regression tests for the Linux FUSE operations layer. These cover the files-on-demand
/// failure mode where every placeholder was reported as a 0-byte, freshly-modified file:
/// GetAttr must report the recorded size/mtime, and reads must fall back to on-disk content
/// or hydrate instead of returning EIO.
/// </summary>
[TestClass]
[SupportedOSPlatform("linux")]
public sealed class FuseOperationsTests
{
    private string _root = null!;
    private string _contentRoot = null!;
    private string _dbPath = null!;
    private LocalStateDb _db = null!;
    private Mock<IChunkedTransferClient> _transfer = null!;
    private VfsContentStore _contentStore = null!;
    private DotNetCloudFuseOperations _ops = null!;

    [TestInitialize]
    public async Task Initialize()
    {
        _root = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
        Directory.CreateDirectory(_root);
        _dbPath = Path.Combine(_root, "state.db");

        // Content must live outside the mount root, matching production.
        _contentRoot = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
        _contentStore = new VfsContentStore(_contentRoot);

        _db = new LocalStateDb(NullLogger<LocalStateDb>.Instance);
        await _db.InitializeAsync(_dbPath);

        _transfer = new Mock<IChunkedTransferClient>();
        var settings = new VirtualFileSettings();
        _ops = new DotNetCloudFuseOperations(
            _db,
            _transfer.Object,
            settings,
            new LruCacheManager(settings, NullLogger<LruCacheManager>.Instance),
            _contentStore,
            NullLogger<DotNetCloudFuseOperations>.Instance);
        _ops.SetContextPaths(_root, _dbPath);
    }

    [TestCleanup]
    public void Cleanup()
    {
        _ops.Dispose();
        foreach (var dir in new[] { _root, _contentRoot })
        {
            try
            {
                if (Directory.Exists(dir))
                    Directory.Delete(dir, recursive: true);
            }
            catch (IOException)
            {
                // Best effort — temp content is cleaned by the OS.
            }
        }
    }

    [TestMethod]
    public async Task GetAttr_CloudOnlyPlaceholder_ReportsRecordedSizeAndModifiedTime()
    {
        var modified = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        await _db.UpsertFileRecordAsync(_dbPath, new LocalFileRecord
        {
            LocalPath = Path.Combine(_root, "file.bin"),
            NodeId = Guid.CreateVersion7(),
            SyncStateTag = "Synced",
            HydrationState = HydrationState.CloudOnly,
            ContentHash = "manifest-hash",
            FileSize = 1234,
            LastSyncedAt = modified,
            LocalModifiedAt = modified,
        });

        var arg = PathArg("/file.bin", out var handle);
        try
        {
            var info = default(FuseFileInfo);
            var result = _ops.GetAttr(arg, out var stat, ref info);

            Assert.AreEqual(PosixResult.Success, result);
            Assert.AreEqual(1234, stat.st_size, "A placeholder must report its recorded size, not 0.");
            Assert.AreEqual(modified, stat.st_mtim.ToDateTime().UtcDateTime,
                "A placeholder must report the recorded mtime, not 'now'.");
        }
        finally
        {
            Marshal.FreeHGlobal(handle);
        }
    }

    [TestMethod]
    public async Task GetAttr_ReportsCurrentUserAsOwner()
    {
        // The mount runs with -o default_permissions, so the kernel enforces the ownership the
        // filesystem reports. Reporting uid/gid 0 made every entry root-owned, leaving the user
        // who mounted the filesystem read-only (EACCES on create/write/delete/mkdir/rename).
        await _db.UpsertFileRecordAsync(_dbPath, new LocalFileRecord
        {
            LocalPath = Path.Combine(_root, "doc.txt"),
            NodeId = Guid.CreateVersion7(),
            SyncStateTag = "Synced",
            HydrationState = HydrationState.CloudOnly,
            FileSize = 5,
            LastSyncedAt = DateTime.UtcNow,
            LocalModifiedAt = DateTime.UtcNow,
        });
        await _db.UpsertFileRecordAsync(_dbPath, new LocalFileRecord
        {
            LocalPath = Path.Combine(_root, "docs"),
            NodeId = Guid.CreateVersion7(),
            SyncStateTag = "Directory",
            HydrationState = HydrationState.CloudOnly,
            LastSyncedAt = DateTime.UtcNow,
            LocalModifiedAt = DateTime.UtcNow,
        });

        var fileArg = PathArg("/doc.txt", out var fileHandle);
        var dirArg = PathArg("/docs", out var dirHandle);
        try
        {
            var info = default(FuseFileInfo);

            var fileResult = _ops.GetAttr(fileArg, out var fileStat, ref info);
            Assert.AreEqual(PosixResult.Success, fileResult);
            Assert.AreEqual(NativeGetEuid(), fileStat.st_uid, "A file must be owned by the user running the mount.");
            Assert.AreEqual(NativeGetEgid(), fileStat.st_gid);

            var dirResult = _ops.GetAttr(dirArg, out var dirStat, ref info);
            Assert.AreEqual(PosixResult.Success, dirResult);
            Assert.AreEqual(NativeGetEuid(), dirStat.st_uid, "A directory must be owned by the user running the mount.");
            Assert.AreEqual(NativeGetEgid(), dirStat.st_gid);
            Assert.IsTrue(dirStat.st_mode.HasFlag(PosixFileMode.OwnerWrite),
                "The owner must be allowed to create entries in a directory.");
        }
        finally
        {
            Marshal.FreeHGlobal(fileHandle);
            Marshal.FreeHGlobal(dirHandle);
        }
    }

    [TestMethod]
    public async Task GetAttr_HydratedRecordWithBackingFile_ReportsRealSize()
    {
        var localPath = Path.Combine(_root, "doc.txt");
        var nodeId = Guid.CreateVersion7();
        _contentStore.Write(localPath, nodeId, Encoding.UTF8.GetBytes("hello"));

        await _db.UpsertFileRecordAsync(_dbPath, new LocalFileRecord
        {
            LocalPath = localPath,
            NodeId = nodeId,
            SyncStateTag = "Synced",
            HydrationState = HydrationState.Hydrated,
            LocalModifiedAt = DateTime.UtcNow,
        });

        var arg = PathArg("/doc.txt", out var handle);
        try
        {
            var info = default(FuseFileInfo);
            var result = _ops.GetAttr(arg, out var stat, ref info);

            Assert.AreEqual(PosixResult.Success, result);
            Assert.AreEqual(5, stat.st_size);
        }
        finally
        {
            Marshal.FreeHGlobal(handle);
        }
    }

    [TestMethod]
    public async Task Read_HydratedRecordWithBackingFile_ReturnsDiskContent()
    {
        // This is the exact regression: a record marked Hydrated whose content is not in the
        // in-memory cache used to return EIO instead of the bytes in the backing store.
        var localPath = Path.Combine(_root, "doc.txt");
        var nodeId = Guid.CreateVersion7();
        _contentStore.Write(localPath, nodeId, Encoding.UTF8.GetBytes("hello"));

        await _db.UpsertFileRecordAsync(_dbPath, new LocalFileRecord
        {
            LocalPath = localPath,
            NodeId = nodeId,
            SyncStateTag = "Synced",
            HydrationState = HydrationState.Hydrated,
            LocalModifiedAt = DateTime.UtcNow,
        });

        var (pathArg, pathHandle) = MakePathArg("/doc.txt");
        var bufferHandle = Marshal.AllocHGlobal(16);
        try
        {
            var buffer = new NativeMemory<byte>(bufferHandle, 16);
            var info = default(FuseFileInfo);

            var result = _ops.Read(pathArg, buffer, 0, out var readLength, ref info);

            Assert.AreEqual(PosixResult.Success, result);
            Assert.AreEqual(5, readLength);
            Assert.AreEqual("hello", Encoding.UTF8.GetString(buffer.Span[..readLength]));
            _transfer.Verify(t => t.DownloadAsync(
                It.IsAny<Guid>(), It.IsAny<IProgress<TransferProgress>?>(), It.IsAny<CancellationToken>()), Times.Never);
        }
        finally
        {
            Marshal.FreeHGlobal(pathHandle);
            Marshal.FreeHGlobal(bufferHandle);
        }
    }

    [TestMethod]
    public async Task Read_CloudOnlyPlaceholder_DownloadsAndPersistsContent()
    {
        var nodeId = Guid.CreateVersion7();
        var localPath = Path.Combine(_root, "remote.txt");
        var payload = Encoding.UTF8.GetBytes("downloaded content");

        await _db.UpsertFileRecordAsync(_dbPath, new LocalFileRecord
        {
            LocalPath = localPath,
            NodeId = nodeId,
            SyncStateTag = "Synced",
            HydrationState = HydrationState.CloudOnly,
            FileSize = payload.Length,
            LastSyncedAt = DateTime.UtcNow,
            LocalModifiedAt = DateTime.UtcNow,
        });

        _transfer
            .Setup(t => t.DownloadAsync(nodeId, It.IsAny<IProgress<TransferProgress>?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MemoryStream(payload));

        var (pathArg, pathHandle) = MakePathArg("/remote.txt");
        var bufferHandle = Marshal.AllocHGlobal(payload.Length);
        try
        {
            var buffer = new NativeMemory<byte>(bufferHandle, payload.Length);
            var info = default(FuseFileInfo);

            var result = _ops.Read(pathArg, buffer, 0, out var readLength, ref info);

            Assert.AreEqual(PosixResult.Success, result);
            Assert.AreEqual(payload.Length, readLength);
            CollectionAssert.AreEqual(payload, buffer.Span[..readLength].ToArray());

            Assert.IsNotNull(_contentStore.TryRead(localPath, nodeId),
                "Hydrated content must be persisted in the backing store outside the mount.");
            CollectionAssert.AreEqual(payload, _contentStore.TryRead(localPath, nodeId));
            var record = await _db.GetFileRecordAsync(_dbPath, localPath);
            Assert.IsNotNull(record);
            Assert.AreEqual(HydrationState.Hydrated, record.HydrationState);
            Assert.AreEqual(payload.Length, record.FileSize);
        }
        finally
        {
            Marshal.FreeHGlobal(pathHandle);
            Marshal.FreeHGlobal(bufferHandle);
        }
    }

    [DllImport("libc", EntryPoint = "geteuid")]
    private static extern uint NativeGetEuid();

    [DllImport("libc", EntryPoint = "getegid")]
    private static extern uint NativeGetEgid();

    private static ReadOnlyNativeMemory<byte> PathArg(string path, out IntPtr handle)
    {
        var (arg, localHandle) = MakePathArg(path);
        handle = localHandle;
        return arg;
    }

    private static (ReadOnlyNativeMemory<byte> Arg, IntPtr Handle) MakePathArg(string path)
    {
        var bytes = Encoding.UTF8.GetBytes(path + "\0");
        var handle = Marshal.AllocHGlobal(bytes.Length);
        Marshal.Copy(bytes, 0, handle, bytes.Length);
        return (new ReadOnlyNativeMemory<byte>(handle, bytes.Length), handle);
    }
}

#endif
