using System.Text;
using DotNetCloud.Core.Authorization;
using DotNetCloud.Core.Events;
using DotNetCloud.Modules.Files.Data;
using DotNetCloud.Modules.Files.Data.Services;
using DotNetCloud.Modules.Files.Models;
using DotNetCloud.Modules.Files.Options;
using DotNetCloud.Modules.Files.Services;
using IUserDirectory = DotNetCloud.Core.Capabilities.IUserDirectory;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using FileShare = DotNetCloud.Modules.Files.Models.FileShare;

namespace DotNetCloud.Modules.Files.Tests.Services;

[TestClass]
public class WopiServiceTests
{
    private static FilesDbContext CreateContext() =>
        new(new DbContextOptionsBuilder<FilesDbContext>()
            .UseInMemoryDatabase(Guid.CreateVersion7().ToString())
            .Options);

    private static CallerContext UserCaller(Guid userId) =>
        new(userId, Array.Empty<string>(), CallerType.User);

    private static WopiService CreateService(
        FilesDbContext db,
        IFileStorageEngine? storage = null,
        IDownloadService? download = null,
        IEventBus? eventBus = null,
        VersionRetentionOptions? retention = null,
        ISyncChangeNotifier? syncNotifier = null,
        IUserDirectory? userDirectory = null,
        IQuotaService? quota = null)
    {
        return new WopiService(
            db,
            download ?? CreateMockDownloadService(),
            storage ?? Mock.Of<IFileStorageEngine>(),
            new PermissionService(db),
            eventBus ?? Mock.Of<IEventBus>(),
            NullLogger<WopiService>.Instance,
            TestFileVersioningSettings.From(retention ?? new VersionRetentionOptions { MaxVersionCount = 0 }),
            syncNotifier ?? Mock.Of<ISyncChangeNotifier>(),
            userDirectory,
            quota);
    }

    private static IDownloadService CreateMockDownloadService()
    {
        var mock = new Mock<IDownloadService>();
        mock.Setup(d => d.DownloadCurrentAsync(It.IsAny<Guid>(), It.IsAny<CallerContext>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MemoryStream(Encoding.UTF8.GetBytes("file content")));
        return mock.Object;
    }

    // --- CheckFileInfoAsync ---

    [TestMethod]
    public async Task CheckFileInfoAsync_ExistingFile_ReturnsInfo()
    {
        using var db = CreateContext();
        var userId = Guid.CreateVersion7();
        var node = new FileNode
        {
            Name = "report.docx",
            NodeType = FileNodeType.File,
            OwnerId = userId,
            Size = 1024,
            ContentHash = "abc123",
            CurrentVersion = 3
        };
        db.FileNodes.Add(node);
        await db.SaveChangesAsync();

        var service = CreateService(db);
        var result = await service.CheckFileInfoAsync(node.Id, UserCaller(userId));

        Assert.IsNotNull(result);
        Assert.AreEqual("report.docx", result.BaseFileName);
        Assert.AreEqual(userId.ToString(), result.OwnerId);
        Assert.AreEqual(1024, result.Size);
        Assert.IsTrue(result.UserCanWrite);
        Assert.AreEqual("abc123", result.SHA256);
    }

    [TestMethod]
    public async Task CheckFileInfoAsync_NonexistentFile_ReturnsNull()
    {
        using var db = CreateContext();
        var service = CreateService(db);

        var result = await service.CheckFileInfoAsync(Guid.CreateVersion7(), UserCaller(Guid.CreateVersion7()));

        Assert.IsNull(result);
    }

    [TestMethod]
    public async Task CheckFileInfoAsync_DeletedFile_ReturnsNull()
    {
        using var db = CreateContext();
        var userId = Guid.CreateVersion7();
        var node = new FileNode { Name = "deleted.docx", NodeType = FileNodeType.File, OwnerId = userId, IsDeleted = true };
        db.FileNodes.Add(node);
        await db.SaveChangesAsync();

        var service = CreateService(db);
        var result = await service.CheckFileInfoAsync(node.Id, UserCaller(userId));

        Assert.IsNull(result);
    }

    [TestMethod]
    public async Task CheckFileInfoAsync_NoPermission_ReturnsNull()
    {
        using var db = CreateContext();
        var ownerId = Guid.CreateVersion7();
        var otherId = Guid.CreateVersion7();
        var node = new FileNode { Name = "private.docx", NodeType = FileNodeType.File, OwnerId = ownerId };
        db.FileNodes.Add(node);
        await db.SaveChangesAsync();

        var service = CreateService(db);
        var result = await service.CheckFileInfoAsync(node.Id, UserCaller(otherId));

        Assert.IsNull(result);
    }

    [TestMethod]
    public async Task CheckFileInfoAsync_ReadOnlyShare_UserCanWriteIsFalse()
    {
        using var db = CreateContext();
        var ownerId = Guid.CreateVersion7();
        var viewerId = Guid.CreateVersion7();
        var node = new FileNode { Name = "shared.docx", NodeType = FileNodeType.File, OwnerId = ownerId };
        db.FileNodes.Add(node);
        db.FileShares.Add(new FileShare
        {
            FileNodeId = node.Id,
            ShareType = ShareType.User,
            SharedWithUserId = viewerId,
            Permission = SharePermission.Read,
            CreatedByUserId = ownerId
        });
        await db.SaveChangesAsync();

        var service = CreateService(db);
        var result = await service.CheckFileInfoAsync(node.Id, UserCaller(viewerId));

        Assert.IsNotNull(result);
        Assert.IsFalse(result.UserCanWrite);
    }

    [TestMethod]
    public async Task CheckFileInfoAsync_UserDirectoryAvailable_ReportsDisplayNameAsUserFriendlyName()
    {
        using var db = CreateContext();
        var userId = Guid.CreateVersion7();
        var node = new FileNode { Name = "report.docx", NodeType = FileNodeType.File, OwnerId = userId };
        db.FileNodes.Add(node);
        await db.SaveChangesAsync();

        var userDirectory = new Mock<IUserDirectory>();
        userDirectory
            .Setup(d => d.GetDisplayNamesAsync(It.IsAny<IEnumerable<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<Guid, string> { [userId] = "Ada Lovelace" });

        var service = CreateService(db, userDirectory: userDirectory.Object);
        var result = await service.CheckFileInfoAsync(node.Id, UserCaller(userId));

        Assert.IsNotNull(result);
        Assert.AreEqual("Ada Lovelace", result.UserFriendlyName);
        Assert.AreEqual(userId.ToString(), result.UserId);
    }

    [TestMethod]
    public async Task CheckFileInfoAsync_NoUserDirectory_FallsBackToUserId()
    {
        using var db = CreateContext();
        var userId = Guid.CreateVersion7();
        var node = new FileNode { Name = "report.docx", NodeType = FileNodeType.File, OwnerId = userId };
        db.FileNodes.Add(node);
        await db.SaveChangesAsync();

        var service = CreateService(db);
        var result = await service.CheckFileInfoAsync(node.Id, UserCaller(userId));

        Assert.IsNotNull(result);
        Assert.AreEqual(userId.ToString(), result.UserFriendlyName);
    }

    [TestMethod]
    public async Task CheckFileInfoAsync_UserNotInDirectory_FallsBackToUserId()
    {
        using var db = CreateContext();
        var userId = Guid.CreateVersion7();
        var node = new FileNode { Name = "report.docx", NodeType = FileNodeType.File, OwnerId = userId };
        db.FileNodes.Add(node);
        await db.SaveChangesAsync();

        var userDirectory = new Mock<IUserDirectory>();
        userDirectory
            .Setup(d => d.GetDisplayNamesAsync(It.IsAny<IEnumerable<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<Guid, string>());

        var service = CreateService(db, userDirectory: userDirectory.Object);
        var result = await service.CheckFileInfoAsync(node.Id, UserCaller(userId));

        Assert.IsNotNull(result);
        Assert.AreEqual(userId.ToString(), result.UserFriendlyName);
    }

    [TestMethod]
    public async Task CheckFileInfoAsync_UserDirectoryThrows_FallsBackToUserId()
    {
        using var db = CreateContext();
        var userId = Guid.CreateVersion7();
        var node = new FileNode { Name = "report.docx", NodeType = FileNodeType.File, OwnerId = userId };
        db.FileNodes.Add(node);
        await db.SaveChangesAsync();

        var userDirectory = new Mock<IUserDirectory>();
        userDirectory
            .Setup(d => d.GetDisplayNamesAsync(It.IsAny<IEnumerable<Guid>>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("directory offline"));

        var service = CreateService(db, userDirectory: userDirectory.Object);
        var result = await service.CheckFileInfoAsync(node.Id, UserCaller(userId));

        Assert.IsNotNull(result);
        Assert.AreEqual(userId.ToString(), result.UserFriendlyName);
    }

    [TestMethod]
    public async Task CheckFileInfoAsync_VeryLongDisplayName_TruncatedToWopiLimit()
    {
        using var db = CreateContext();
        var userId = Guid.CreateVersion7();
        var node = new FileNode { Name = "report.docx", NodeType = FileNodeType.File, OwnerId = userId };
        db.FileNodes.Add(node);
        await db.SaveChangesAsync();

        var userDirectory = new Mock<IUserDirectory>();
        userDirectory
            .Setup(d => d.GetDisplayNamesAsync(It.IsAny<IEnumerable<Guid>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<Guid, string> { [userId] = new string('a', 200) });

        var service = CreateService(db, userDirectory: userDirectory.Object);
        var result = await service.CheckFileInfoAsync(node.Id, UserCaller(userId));

        Assert.IsNotNull(result);
        Assert.AreEqual(128, result.UserFriendlyName?.Length);
    }

    // --- GetFileAsync ---

    [TestMethod]
    public async Task GetFileAsync_ExistingFile_ReturnsStreamAndMime()
    {
        using var db = CreateContext();
        var userId = Guid.CreateVersion7();
        var node = new FileNode { Name = "test.txt", NodeType = FileNodeType.File, OwnerId = userId, MimeType = "text/plain" };
        db.FileNodes.Add(node);
        await db.SaveChangesAsync();

        var service = CreateService(db);
        var result = await service.GetFileAsync(node.Id, UserCaller(userId));

        Assert.IsNotNull(result);
        Assert.AreEqual("text/plain", result.Value.MimeType);
        Assert.AreEqual("test.txt", result.Value.FileName);
        Assert.IsNotNull(result.Value.Content);
    }

    [TestMethod]
    public async Task GetFileAsync_NonexistentFile_ReturnsNull()
    {
        using var db = CreateContext();
        var service = CreateService(db);

        var result = await service.GetFileAsync(Guid.CreateVersion7(), UserCaller(Guid.CreateVersion7()));

        Assert.IsNull(result);
    }

    [TestMethod]
    public async Task GetFileAsync_NullMimeType_DefaultsToOctetStream()
    {
        using var db = CreateContext();
        var userId = Guid.CreateVersion7();
        var node = new FileNode { Name = "unknown.bin", NodeType = FileNodeType.File, OwnerId = userId, MimeType = null };
        db.FileNodes.Add(node);
        await db.SaveChangesAsync();

        var service = CreateService(db);
        var result = await service.GetFileAsync(node.Id, UserCaller(userId));

        Assert.IsNotNull(result);
        Assert.AreEqual("application/octet-stream", result.Value.MimeType);
    }

    [TestMethod]
    public async Task GetFileAsync_EmptyMimeType_DefaultsToOctetStream()
    {
        // Files uploaded through gRPC with an unmapped extension were stored with MimeType = "".
        // ControllerBase.File parses the content type strictly, so "" made WOPI GetFile return
        // 500 and Collabora closed the editor with its generic "reverse proxy" banner.
        using var db = CreateContext();
        var userId = Guid.CreateVersion7();
        var node = new FileNode { Name = "Checkbook.ods", NodeType = FileNodeType.File, OwnerId = userId, MimeType = "" };
        db.FileNodes.Add(node);
        await db.SaveChangesAsync();

        var service = CreateService(db);
        var result = await service.GetFileAsync(node.Id, UserCaller(userId));

        Assert.IsNotNull(result);
        Assert.AreEqual("application/octet-stream", result.Value.MimeType);
    }

    // --- PutFileAsync ---

    [TestMethod]
    public async Task PutFileAsync_ValidFile_CreatesNewVersion()
    {
        using var db = CreateContext();
        var userId = Guid.CreateVersion7();
        var node = new FileNode
        {
            Name = "editable.docx",
            NodeType = FileNodeType.File,
            OwnerId = userId,
            CurrentVersion = 1,
            MimeType = "application/vnd.openxmlformats-officedocument.wordprocessingml.document"
        };
        db.FileNodes.Add(node);
        await db.SaveChangesAsync();

        var storageMock = new Mock<IFileStorageEngine>();
        storageMock.Setup(s => s.WriteChunkAsync(It.IsAny<string>(), It.IsAny<ReadOnlyMemory<byte>>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var eventBusMock = new Mock<IEventBus>();

        var service = CreateService(db, storageMock.Object, eventBus: eventBusMock.Object);

        using var content = new MemoryStream(Encoding.UTF8.GetBytes("Updated document content"));
        await service.PutFileAsync(node.Id, content, UserCaller(userId));

        // Reload node
        var updatedNode = await db.FileNodes.FindAsync(node.Id);
        Assert.IsNotNull(updatedNode);
        Assert.AreEqual(2, updatedNode.CurrentVersion);
        Assert.IsTrue(updatedNode.Size > 0);
        Assert.IsNotNull(updatedNode.ContentHash);

        // Verify version was created
        var versions = await db.FileVersions.Where(v => v.FileNodeId == node.Id).ToListAsync();
        Assert.AreEqual(1, versions.Count);
        Assert.AreEqual(2, versions[0].VersionNumber);

        // Verify event was published
        eventBusMock.Verify(
            e => e.PublishAsync(It.IsAny<Events.FileUploadedEvent>(), It.IsAny<CallerContext>(), It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [TestMethod]
    public async Task PutFileAsync_NewContent_StampsSyncSequenceAndNotifies()
    {
        using var db = CreateContext();
        var userId = Guid.CreateVersion7();
        var lastUploadingDeviceId = Guid.CreateVersion7();
        var node = new FileNode
        {
            Name = "sync-me.docx",
            NodeType = FileNodeType.File,
            OwnerId = userId,
            CurrentVersion = 1,
            // The device that last uploaded the file must not have this change suppressed as
            // self-origin, so a server-side save has to clear the stamp.
            OriginatingDeviceId = lastUploadingDeviceId,
        };
        db.FileNodes.Add(node);
        await db.SaveChangesAsync();

        var storageMock = new Mock<IFileStorageEngine>();
        storageMock.Setup(s => s.WriteChunkAsync(It.IsAny<string>(), It.IsAny<ReadOnlyMemory<byte>>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        var notifierMock = new Mock<ISyncChangeNotifier>();

        var service = CreateService(db, storageMock.Object, syncNotifier: notifierMock.Object);

        using var content = new MemoryStream(Encoding.UTF8.GetBytes("web editor save"));
        await service.PutFileAsync(node.Id, content, UserCaller(userId));

        var updatedNode = await db.FileNodes.FindAsync(node.Id);
        Assert.IsNotNull(updatedNode);
        Assert.IsNotNull(updatedNode.SyncSequence, "A WOPI save must stamp the owner's sync sequence.");
        Assert.IsTrue(updatedNode.SyncSequence > 0);
        Assert.IsNull(updatedNode.OriginatingDeviceId, "A server-side save must clear the originating device stamp.");

        notifierMock.Verify(
            n => n.NotifyAsync(userId, updatedNode.SyncSequence!.Value, It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [TestMethod]
    public async Task PutFileAsync_IdenticalContent_SkipsNewVersionAndRefreshesUpdatedAt()
    {
        using var db = CreateContext();
        var userId = Guid.CreateVersion7();
        var data = Encoding.UTF8.GetBytes("byte-identical document content");
        var manifestHash = ContentHasher.ComputeManifestHash([ContentHasher.ComputeHash(data)]);
        var originalUpdatedAt = DateTime.UtcNow.AddHours(-1);

        var node = new FileNode
        {
            Name = "unchanged.docx",
            NodeType = FileNodeType.File,
            OwnerId = userId,
            CurrentVersion = 3,
            Size = data.Length,
            ContentHash = manifestHash,
            UpdatedAt = originalUpdatedAt,
        };
        db.FileNodes.Add(node);
        await db.SaveChangesAsync();

        var storageMock = new Mock<IFileStorageEngine>();
        var eventBusMock = new Mock<IEventBus>();
        var service = CreateService(db, storageMock.Object, eventBus: eventBusMock.Object);

        using var content = new MemoryStream(data);
        var lastModified = await service.PutFileAsync(node.Id, content, UserCaller(userId));

        var updatedNode = await db.FileNodes.FindAsync(node.Id);
        Assert.IsNotNull(updatedNode);
        Assert.AreEqual(3, updatedNode.CurrentVersion, "the version counter must not advance");
        Assert.AreEqual(manifestHash, updatedNode.ContentHash);
        Assert.IsTrue(updatedNode.UpdatedAt > originalUpdatedAt, "UpdatedAt must be refreshed");
        Assert.AreEqual(updatedNode.UpdatedAt.ToString("O"), lastModified);

        Assert.AreEqual(0, await db.FileVersions.CountAsync(v => v.FileNodeId == node.Id), "no new version row");
        storageMock.Verify(
            s => s.WriteChunkAsync(It.IsAny<string>(), It.IsAny<ReadOnlyMemory<byte>>(), It.IsAny<CancellationToken>()),
            Times.Never);
        eventBusMock.Verify(
            e => e.PublishAsync(It.IsAny<Events.FileUploadedEvent>(), It.IsAny<CallerContext>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [TestMethod]
    public async Task PutFileAsync_FileGrows_ReservesQuotaForOwner()
    {
        using var db = CreateContext();
        var userId = Guid.CreateVersion7();
        var node = new FileNode
        {
            Name = "grow.docx",
            NodeType = FileNodeType.File,
            OwnerId = userId,
            Size = 5,
            ContentHash = "old-hash",
            CurrentVersion = 1
        };
        db.FileNodes.Add(node);
        await db.SaveChangesAsync();

        var quota = new Mock<IQuotaService>();
        quota.Setup(q => q.TryReserveQuotaAsync(userId, 5, It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        var service = CreateService(db, quota: quota.Object);
        using var content = new MemoryStream(Encoding.UTF8.GetBytes("0123456789"));

        await service.PutFileAsync(node.Id, content, UserCaller(userId));

        quota.Verify(q => q.TryReserveQuotaAsync(userId, 5, It.IsAny<CancellationToken>()), Times.Once);
        quota.Verify(q => q.AdjustUsedBytesAsync(It.IsAny<Guid>(), It.IsAny<long>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [TestMethod]
    public async Task PutFileAsync_FileShrinks_ReleasesQuotaForOwner()
    {
        using var db = CreateContext();
        var userId = Guid.CreateVersion7();
        var node = new FileNode
        {
            Name = "shrink.docx",
            NodeType = FileNodeType.File,
            OwnerId = userId,
            Size = 100,
            ContentHash = "old-hash",
            CurrentVersion = 1
        };
        db.FileNodes.Add(node);
        await db.SaveChangesAsync();

        var quota = new Mock<IQuotaService>();

        var service = CreateService(db, quota: quota.Object);
        using var content = new MemoryStream(Encoding.UTF8.GetBytes("0123456789"));

        await service.PutFileAsync(node.Id, content, UserCaller(userId));

        quota.Verify(q => q.TryReserveQuotaAsync(It.IsAny<Guid>(), It.IsAny<long>(), It.IsAny<CancellationToken>()), Times.Never);
        quota.Verify(q => q.AdjustUsedBytesAsync(userId, -90, It.IsAny<CancellationToken>()), Times.Once);
    }

    [TestMethod]
    public async Task PutFileAsync_QuotaExceeded_ThrowsAndDoesNotCreateVersion()
    {
        using var db = CreateContext();
        var userId = Guid.CreateVersion7();
        var node = new FileNode
        {
            Name = "too-big.docx",
            NodeType = FileNodeType.File,
            OwnerId = userId,
            Size = 5,
            ContentHash = "old-hash",
            CurrentVersion = 1
        };
        db.FileNodes.Add(node);
        await db.SaveChangesAsync();

        var quota = new Mock<IQuotaService>();
        quota.Setup(q => q.TryReserveQuotaAsync(userId, 5, It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);

        var service = CreateService(db, quota: quota.Object);
        using var content = new MemoryStream(Encoding.UTF8.GetBytes("0123456789"));

        await Assert.ThrowsExactlyAsync<Core.Errors.ValidationException>(
            () => service.PutFileAsync(node.Id, content, UserCaller(userId)));

        var unchanged = await db.FileNodes.FindAsync(node.Id);
        Assert.AreEqual(1, unchanged!.CurrentVersion);
    }

    [TestMethod]
    public async Task PutFileAsync_NonexistentFile_ThrowsNotFoundException()
    {
        using var db = CreateContext();
        var service = CreateService(db);

        using var content = new MemoryStream(Encoding.UTF8.GetBytes("data"));

        await Assert.ThrowsExactlyAsync<Core.Errors.NotFoundException>(
            () => service.PutFileAsync(Guid.CreateVersion7(), content, UserCaller(Guid.CreateVersion7())));
    }

    [TestMethod]
    public async Task PutFileAsync_Folder_ThrowsInvalidOperationException()
    {
        using var db = CreateContext();
        var userId = Guid.CreateVersion7();
        var folder = new FileNode { Name = "Folder", NodeType = FileNodeType.Folder, OwnerId = userId };
        db.FileNodes.Add(folder);
        await db.SaveChangesAsync();

        var service = CreateService(db);
        using var content = new MemoryStream(Encoding.UTF8.GetBytes("data"));

        await Assert.ThrowsExactlyAsync<Core.Errors.InvalidOperationException>(
            () => service.PutFileAsync(folder.Id, content, UserCaller(userId)));
    }

    [TestMethod]
    public async Task PutFileAsync_NoWritePermission_ThrowsForbiddenException()
    {
        using var db = CreateContext();
        var ownerId = Guid.CreateVersion7();
        var viewerId = Guid.CreateVersion7();
        var node = new FileNode { Name = "readonly.docx", NodeType = FileNodeType.File, OwnerId = ownerId };
        db.FileNodes.Add(node);
        db.FileShares.Add(new FileShare
        {
            FileNodeId = node.Id,
            ShareType = ShareType.User,
            SharedWithUserId = viewerId,
            Permission = SharePermission.Read,
            CreatedByUserId = ownerId
        });
        await db.SaveChangesAsync();

        var service = CreateService(db);
        using var content = new MemoryStream(Encoding.UTF8.GetBytes("data"));

        await Assert.ThrowsExactlyAsync<Core.Errors.ForbiddenException>(
            () => service.PutFileAsync(node.Id, content, UserCaller(viewerId)));
    }

    [TestMethod]
    public async Task PutFileAsync_ChunkDeduplication_ReusesExistingChunk()
    {
        using var db = CreateContext();
        var userId = Guid.CreateVersion7();
        var node = new FileNode { Name = "dedup.docx", NodeType = FileNodeType.File, OwnerId = userId, CurrentVersion = 1 };
        db.FileNodes.Add(node);

        // Pre-create a chunk with known hash
        var data = Encoding.UTF8.GetBytes("chunk content for dedup test");
        var hash = ContentHasher.ComputeHash(data);
        var existingChunk = new FileChunk
        {
            ChunkHash = hash,
            StoragePath = ContentHasher.GetChunkStoragePath(hash),
            Size = data.Length,
            ReferenceCount = 1
        };
        db.FileChunks.Add(existingChunk);
        await db.SaveChangesAsync();

        var storageMock = new Mock<IFileStorageEngine>();
        var service = CreateService(db, storageMock.Object, eventBus: Mock.Of<IEventBus>());

        using var content = new MemoryStream(data);
        await service.PutFileAsync(node.Id, content, UserCaller(userId));

        // The chunk's reference count should be incremented, not a new chunk created
        var chunk = await db.FileChunks.FirstAsync(c => c.ChunkHash == hash);
        Assert.AreEqual(2, chunk.ReferenceCount);

        // Storage should NOT be called since the chunk already exists
        storageMock.Verify(
            s => s.WriteChunkAsync(It.IsAny<string>(), It.IsAny<ReadOnlyMemory<byte>>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }
}
