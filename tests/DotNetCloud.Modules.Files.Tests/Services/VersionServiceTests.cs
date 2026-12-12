using DotNetCloud.Core.Authorization;
using DotNetCloud.Core.Errors;
using DotNetCloud.Core.Events;
using DotNetCloud.Modules.Files.Data;
using DotNetCloud.Modules.Files.Data.Services;
using DotNetCloud.Modules.Files.Events;
using DotNetCloud.Modules.Files.Models;
using DotNetCloud.Modules.Files.Options;
using DotNetCloud.Modules.Files.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace DotNetCloud.Modules.Files.Tests.Services;

[TestClass]
public class VersionServiceTests
{
    private static FilesDbContext CreateContext(string? name = null)
    {
        var options = new DbContextOptionsBuilder<FilesDbContext>()
            .UseInMemoryDatabase(name ?? Guid.CreateVersion7().ToString())
            .Options;
        return new FilesDbContext(options);
    }

    private static VersionService CreateService(
        FilesDbContext db,
        IEventBus? eventBus = null,
        VersionRetentionOptions? retention = null) =>
        new(
            db,
            eventBus ?? Mock.Of<IEventBus>(),
            NullLoggerFactory.Instance.CreateLogger<VersionService>(),
            new PermissionService(db),
            TestFileVersioningSettings.From(retention ?? new VersionRetentionOptions { MaxVersionCount = 0 }),
            Mock.Of<ISyncChangeNotifier>());

    private static CallerContext UserCaller(Guid userId) => new(userId, Array.Empty<string>(), CallerType.User);

    private static (FileNode Node, FileVersion Version, FileChunk Chunk) SeedFileWithVersion(FilesDbContext db, Guid userId)
    {
        var node = new FileNode
        {
            Name = "file.txt",
            NodeType = FileNodeType.File,
            OwnerId = userId,
            CurrentVersion = 1,
            ContentHash = "hash_v1",
            StoragePath = "files/v1"
        };
        db.FileNodes.Add(node);

        var chunk = new FileChunk { ChunkHash = "chunk_hash", StoragePath = "chunks/ch/un/chunk_hash", Size = 100, ReferenceCount = 1 };
        db.FileChunks.Add(chunk);

        var version = new FileVersion
        {
            FileNodeId = node.Id,
            VersionNumber = 1,
            Size = 100,
            ContentHash = "hash_v1",
            StoragePath = "files/v1",
            CreatedByUserId = userId
        };
        db.FileVersions.Add(version);

        db.FileVersionChunks.Add(new FileVersionChunk
        {
            FileVersionId = version.Id,
            FileChunkId = chunk.Id,
            SequenceIndex = 0
        });

        return (node, version, chunk);
    }

    [TestMethod]
    public async Task ListVersionsAsync_ReturnsVersionsDescending()
    {
        using var db = CreateContext();
        var userId = Guid.CreateVersion7();
        var node = new FileNode { Name = "file.txt", NodeType = FileNodeType.File, OwnerId = userId };
        db.FileNodes.Add(node);
        db.FileVersions.Add(new FileVersion { FileNodeId = node.Id, VersionNumber = 1, Size = 100, ContentHash = "h1", StoragePath = "p1", CreatedByUserId = userId });
        db.FileVersions.Add(new FileVersion { FileNodeId = node.Id, VersionNumber = 2, Size = 200, ContentHash = "h2", StoragePath = "p2", CreatedByUserId = userId });
        await db.SaveChangesAsync();

        var service = CreateService(db);
        var versions = await service.ListVersionsAsync(node.Id, UserCaller(userId));

        Assert.AreEqual(2, versions.Count);
        Assert.AreEqual(2, versions[0].VersionNumber);
        Assert.AreEqual(1, versions[1].VersionNumber);
    }

    [TestMethod]
    public async Task GetVersionAsync_ExistingVersion_ReturnsDto()
    {
        using var db = CreateContext();
        var userId = Guid.CreateVersion7();
        var node = new FileNode
        {
            Name = "versioned.txt",
            NodeType = FileNodeType.File,
            OwnerId = userId
        };
        db.FileNodes.Add(node);
        var version = new FileVersion
        {
            FileNodeId = node.Id,
            VersionNumber = 1,
            Size = 100,
            ContentHash = "hash",
            StoragePath = "path",
            CreatedByUserId = userId,
            Label = "Draft"
        };
        db.FileVersions.Add(version);
        await db.SaveChangesAsync();

        var service = CreateService(db);
        var result = await service.GetVersionAsync(version.Id, UserCaller(userId));

        Assert.IsNotNull(result);
        Assert.AreEqual("Draft", result.Label);
    }

    [TestMethod]
    public async Task GetVersionAsync_NonExistent_ReturnsNull()
    {
        using var db = CreateContext();
        var service = CreateService(db);

        var result = await service.GetVersionAsync(Guid.CreateVersion7(), UserCaller(Guid.CreateVersion7()));
        Assert.IsNull(result);
    }

    [TestMethod]
    public async Task RestoreVersionAsync_CreatesNewVersionFromOld()
    {
        using var db = CreateContext();
        var userId = Guid.CreateVersion7();
        var (node, version, chunk) = SeedFileWithVersion(db, userId);
        await db.SaveChangesAsync();

        var service = CreateService(db);
        var result = await service.RestoreVersionAsync(node.Id, version.Id, UserCaller(userId));

        Assert.AreEqual(2, result.VersionNumber);
        Assert.AreEqual(version.ContentHash, result.ContentHash);
        Assert.IsTrue(result.Label!.Contains("Restored"));

        // Chunk refcount should have incremented
        var updatedChunk = await db.FileChunks.FindAsync(chunk.Id);
        Assert.AreEqual(2, updatedChunk!.ReferenceCount);
    }

    [TestMethod]
    public async Task RestoreVersionAsync_PublishesFileVersionRestoredEvent()
    {
        using var db = CreateContext();
        var userId = Guid.CreateVersion7();
        var (node, version, _) = SeedFileWithVersion(db, userId);
        await db.SaveChangesAsync();

        var eventBusMock = new Mock<IEventBus>();
        var service = CreateService(db, eventBusMock.Object);
        var restored = await service.RestoreVersionAsync(node.Id, version.Id, UserCaller(userId));

        eventBusMock.Verify(bus => bus.PublishAsync(
            It.Is<FileVersionRestoredEvent>(e =>
                e.FileNodeId == node.Id &&
                e.SourceVersionId == version.Id &&
                e.SourceVersionNumber == version.VersionNumber &&
                e.NewVersionNumber == restored.VersionNumber &&
                e.RestoredByUserId == userId),
            It.IsAny<CallerContext>(),
            It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [TestMethod]
    public async Task RestoreVersionAsync_Folder_ThrowsInvalidOperationException()
    {
        using var db = CreateContext();
        var userId = Guid.CreateVersion7();
        var folder = new FileNode { Name = "Folder", NodeType = FileNodeType.Folder, OwnerId = userId };
        db.FileNodes.Add(folder);
        await db.SaveChangesAsync();

        var service = CreateService(db);

        await Assert.ThrowsExactlyAsync<Core.Errors.InvalidOperationException>(
            () => service.RestoreVersionAsync(folder.Id, Guid.CreateVersion7(), UserCaller(userId)));
    }

    [TestMethod]
    public async Task LabelVersionAsync_UpdatesLabel()
    {
        using var db = CreateContext();
        var userId = Guid.CreateVersion7();
        var node = new FileNode
        {
            Name = "labeled.txt",
            NodeType = FileNodeType.File,
            OwnerId = userId
        };
        db.FileNodes.Add(node);
        var version = new FileVersion
        {
            FileNodeId = node.Id,
            VersionNumber = 1,
            Size = 100,
            ContentHash = "hash",
            StoragePath = "path",
            CreatedByUserId = userId
        };
        db.FileVersions.Add(version);
        await db.SaveChangesAsync();

        var service = CreateService(db);
        var result = await service.LabelVersionAsync(version.Id, "Final", UserCaller(userId));

        Assert.AreEqual("Final", result.Label);
    }

    [TestMethod]
    public async Task DeleteVersionAsync_WithMultipleVersions_DeletesAndDecrementsRefcount()
    {
        using var db = CreateContext();
        var userId = Guid.CreateVersion7();
        var (node, v1, chunk) = SeedFileWithVersion(db, userId);

        // Add a second version
        var v2 = new FileVersion
        {
            FileNodeId = node.Id,
            VersionNumber = 2,
            Size = 200,
            ContentHash = "hash_v2",
            StoragePath = "files/v2",
            CreatedByUserId = userId
        };
        db.FileVersions.Add(v2);
        await db.SaveChangesAsync();

        var service = CreateService(db);
        await service.DeleteVersionAsync(v1.Id, UserCaller(userId));

        // Version should be deleted
        var deleted = await db.FileVersions.FindAsync(v1.Id);
        Assert.IsNull(deleted);

        // Chunk refcount should have decremented
        var updatedChunk = await db.FileChunks.FindAsync(chunk.Id);
        Assert.AreEqual(0, updatedChunk!.ReferenceCount);
    }

    [TestMethod]
    public async Task DeleteVersionAsync_OnlyVersion_ThrowsInvalidOperationException()
    {
        using var db = CreateContext();
        var userId = Guid.CreateVersion7();
        var (_, version, _) = SeedFileWithVersion(db, userId);
        await db.SaveChangesAsync();

        var service = CreateService(db);

        await Assert.ThrowsExactlyAsync<Core.Errors.InvalidOperationException>(
            () => service.DeleteVersionAsync(version.Id, UserCaller(userId)));
    }

    [TestMethod]
    public async Task DeleteVersionAsync_NewestVersion_ThrowsInvalidOperationException()
    {
        using var db = CreateContext();
        var userId = Guid.CreateVersion7();
        var (node, _, _) = SeedFileWithVersion(db, userId);

        var v2 = new FileVersion
        {
            FileNodeId = node.Id,
            VersionNumber = 2,
            Size = 200,
            ContentHash = "hash_v2",
            StoragePath = "files/v2",
            CreatedByUserId = userId
        };
        db.FileVersions.Add(v2);
        await db.SaveChangesAsync();

        var service = CreateService(db);

        // The newest version is what a download serves; deleting it silently fell back to v1.
        await Assert.ThrowsExactlyAsync<Core.Errors.InvalidOperationException>(
            () => service.DeleteVersionAsync(v2.Id, UserCaller(userId)));

        Assert.IsNotNull(await db.FileVersions.FindAsync(v2.Id));
    }

    [TestMethod]
    public async Task DeleteAllVersionsAsync_MultipleVersions_KeepsNewestAndDecrementsRefcount()
    {
        using var db = CreateContext();
        var userId = Guid.CreateVersion7();
        var (node, v1, chunk1) = SeedFileWithVersion(db, userId);

        var chunk2 = new FileChunk { ChunkHash = "chunk_hash_v2", StoragePath = "chunks/ch/un/chunk_hash_v2", Size = 200, ReferenceCount = 1 };
        db.FileChunks.Add(chunk2);
        var v2 = new FileVersion
        {
            FileNodeId = node.Id,
            VersionNumber = 2,
            Size = 200,
            ContentHash = "hash_v2",
            StoragePath = "files/v2",
            CreatedByUserId = userId
        };
        db.FileVersions.Add(v2);
        db.FileVersionChunks.Add(new FileVersionChunk { FileVersionId = v2.Id, FileChunkId = chunk2.Id, SequenceIndex = 0 });
        await db.SaveChangesAsync();

        var service = CreateService(db);
        var deleted = await service.DeleteAllVersionsAsync(node.Id, UserCaller(userId));

        Assert.AreEqual(1, deleted);

        // The current (newest) version survives; only past versions are removed.
        Assert.IsNull(await db.FileVersions.FindAsync(v1.Id));
        Assert.IsNotNull(await db.FileVersions.FindAsync(v2.Id));
        Assert.AreEqual(1, await db.FileVersionChunks.CountAsync());

        // Only the deleted version's chunk refcount drops.
        Assert.AreEqual(0, (await db.FileChunks.FindAsync(chunk1.Id))!.ReferenceCount);
        Assert.AreEqual(1, (await db.FileChunks.FindAsync(chunk2.Id))!.ReferenceCount);
    }

    [TestMethod]
    public async Task DeleteAllVersionsAsync_OnlyVersion_ReturnsZeroAndKeepsVersion()
    {
        using var db = CreateContext();
        var userId = Guid.CreateVersion7();
        var (node, version, _) = SeedFileWithVersion(db, userId);
        await db.SaveChangesAsync();

        var service = CreateService(db);
        var deleted = await service.DeleteAllVersionsAsync(node.Id, UserCaller(userId));

        Assert.AreEqual(0, deleted);
        Assert.IsNotNull(await db.FileVersions.FindAsync(version.Id));
    }

    [TestMethod]
    public async Task DeleteAllVersionsAsync_Folder_ThrowsInvalidOperationException()
    {
        using var db = CreateContext();
        var userId = Guid.CreateVersion7();
        var folder = new FileNode { Name = "Folder", NodeType = FileNodeType.Folder, OwnerId = userId };
        db.FileNodes.Add(folder);
        await db.SaveChangesAsync();

        var service = CreateService(db);

        await Assert.ThrowsExactlyAsync<Core.Errors.InvalidOperationException>(
            () => service.DeleteAllVersionsAsync(folder.Id, UserCaller(userId)));
    }

    [TestMethod]
    public async Task DeleteAllVersionsAsync_NonOwner_ThrowsForbiddenException()
    {
        using var db = CreateContext();
        var ownerId = Guid.CreateVersion7();
        var (node, _, _) = SeedFileWithVersion(db, ownerId);
        await db.SaveChangesAsync();

        var service = CreateService(db);

        await Assert.ThrowsExactlyAsync<Core.Errors.ForbiddenException>(
            () => service.DeleteAllVersionsAsync(node.Id, UserCaller(Guid.CreateVersion7())));
    }

    [TestMethod]
    public async Task GetVersionByNumberAsync_ExistingVersion_ReturnsDto()
    {
        using var db = CreateContext();
        var userId = Guid.CreateVersion7();
        var node = new FileNode
        {
            Name = "release.txt",
            NodeType = FileNodeType.File,
            OwnerId = userId
        };
        db.FileNodes.Add(node);
        var version = new FileVersion
        {
            FileNodeId = node.Id,
            VersionNumber = 3,
            Size = 500,
            ContentHash = "hash3",
            StoragePath = "path3",
            CreatedByUserId = userId,
            Label = "Release"
        };
        db.FileVersions.Add(version);
        await db.SaveChangesAsync();

        var service = CreateService(db);
        var result = await service.GetVersionByNumberAsync(node.Id, 3, UserCaller(userId));

        Assert.IsNotNull(result);
        Assert.AreEqual(3, result.VersionNumber);
        Assert.AreEqual("Release", result.Label);
        Assert.AreEqual(500, result.Size);
    }

    [TestMethod]
    public async Task GetVersionByNumberAsync_WrongVersionNumber_ReturnsNull()
    {
        using var db = CreateContext();
        var userId = Guid.CreateVersion7();
        var nodeId = Guid.CreateVersion7();
        db.FileVersions.Add(new FileVersion
        {
            FileNodeId = nodeId,
            VersionNumber = 1,
            Size = 100,
            ContentHash = "hash",
            StoragePath = "path",
            CreatedByUserId = userId
        });
        await db.SaveChangesAsync();

        var service = CreateService(db);
        var result = await service.GetVersionByNumberAsync(nodeId, 99, UserCaller(userId));

        Assert.IsNull(result);
    }

    [TestMethod]
    public async Task GetVersionByNumberAsync_WrongFileNode_ReturnsNull()
    {
        using var db = CreateContext();
        var userId = Guid.CreateVersion7();
        db.FileVersions.Add(new FileVersion
        {
            FileNodeId = Guid.CreateVersion7(),
            VersionNumber = 1,
            Size = 100,
            ContentHash = "hash",
            StoragePath = "path",
            CreatedByUserId = userId
        });
        await db.SaveChangesAsync();

        var service = CreateService(db);
        var result = await service.GetVersionByNumberAsync(Guid.CreateVersion7(), 1, UserCaller(userId));

        Assert.IsNull(result);
    }
}
