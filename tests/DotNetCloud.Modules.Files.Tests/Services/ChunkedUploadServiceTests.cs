using System.Text;
using System.Text.Json;
using DotNetCloud.Core.Authorization;
using DotNetCloud.Core.Errors;
using DotNetCloud.Core.Events;
using DotNetCloud.Modules.Files.Data;
using DotNetCloud.Modules.Files.Data.Services;
using DotNetCloud.Modules.Files.DTOs;
using DotNetCloud.Modules.Files.Models;
using DotNetCloud.Modules.Files.Options;
using DotNetCloud.Modules.Files.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;

namespace DotNetCloud.Modules.Files.Tests.Services;

[TestClass]
public class ChunkedUploadServiceTests
{
    private static FilesDbContext CreateContext(string? name = null)
    {
        var options = new DbContextOptionsBuilder<FilesDbContext>()
            .UseInMemoryDatabase(name ?? Guid.CreateVersion7().ToString())
            .Options;
        return new FilesDbContext(options);
    }

    private static ChunkedUploadService CreateService(
        FilesDbContext db,
        IFileStorageEngine? storageEngine = null,
        IQuotaService? quotaService = null,
        VersionRetentionOptions? retention = null,
        IPermissionService? permissionService = null)
    {
        var storageMock = storageEngine ?? Mock.Of<IFileStorageEngine>();
        var quotaMock = quotaService ?? CreateMockQuotaService(true);
        return new ChunkedUploadService(
            db, storageMock, quotaMock,
            Mock.Of<IEventBus>(), new DeviceContext(), Mock.Of<ISyncChangeNotifier>(), NullLoggerFactory.Instance.CreateLogger<ChunkedUploadService>(),
            Microsoft.Extensions.Options.Options.Create(new FileUploadOptions()),
            Microsoft.Extensions.Options.Options.Create(new FileSystemOptions()),
            TestFileVersioningSettings.From(retention ?? new VersionRetentionOptions { MaxVersionCount = 0 }),
            permissionService ?? Mock.Of<IPermissionService>());
    }

    private static IQuotaService CreateMockQuotaService(bool hasSufficientQuota)
    {
        var mock = new Mock<IQuotaService>();
        mock.Setup(q => q.HasSufficientQuotaAsync(It.IsAny<Guid>(), It.IsAny<long>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(hasSufficientQuota);
        mock.Setup(q => q.TryReserveQuotaAsync(It.IsAny<Guid>(), It.IsAny<long>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(hasSufficientQuota);
        return mock.Object;
    }

    private static IQuotaService CreateQuotaService(FilesDbContext db) =>
        new QuotaService(
            db,
            Mock.Of<IEventBus>(),
            Microsoft.Extensions.Options.Options.Create(new QuotaOptions()),
            NullLogger<QuotaService>.Instance);

    private static CallerContext UserCaller(Guid userId) => new(userId, Array.Empty<string>(), CallerType.User);

    private static Guid RegisterMountedFolder(Guid sharedFolderId)
    {
        return VirtualMountedNodeRegistry.GetAdminSharedFolderRootId(sharedFolderId);
    }

    [TestMethod]
    public async Task InitiateUploadAsync_ManifestExceedsMaximumChunks_Throws()
    {
        using var db = CreateContext();
        var userId = Guid.CreateVersion7();
        var service = CreateService(db);

        var uploadOptions = new FileUploadOptions();
        var maxChunks = (int)(uploadOptions.MaxFileSizeBytes / uploadOptions.MaxChunkSizeBytes) + 1;
        var hashes = Enumerable.Range(0, maxChunks + 1).Select(i => $"hash-{i}").ToList();

        var dto = new InitiateUploadDto
        {
            FileName = "oversized-manifest.bin",
            TotalSize = 1,
            ChunkHashes = hashes
        };

        await Assert.ThrowsExactlyAsync<ValidationException>(
            () => service.InitiateUploadAsync(dto, UserCaller(userId)));
    }

    [TestMethod]
    public async Task InitiateUploadAsync_WithDedup_IdentifiesExistingChunks()
    {
        using var db = CreateContext();
        var userId = Guid.CreateVersion7();

        // Pre-existing chunk
        db.FileChunks.Add(new FileChunk { ChunkHash = "hash1", StoragePath = "chunks/ha/sh/hash1", Size = 100 });
        db.FileQuotas.Add(new FileQuota { UserId = userId, MaxBytes = 10000, UsedBytes = 0 });
        await db.SaveChangesAsync();

        // Mock storage engine confirms blob exists on disk for "hash1"
        var storageMock = new Mock<IFileStorageEngine>();
        storageMock.Setup(s => s.ExistsAsync("chunks/ha/sh/hash1", It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        var service = CreateService(db, storageMock.Object);
        var result = await service.InitiateUploadAsync(new InitiateUploadDto
        {
            FileName = "test.txt",
            TotalSize = 200,
            ChunkHashes = ["hash1", "hash2"]
        }, UserCaller(userId));

        Assert.AreNotEqual(Guid.Empty, result.SessionId);
        Assert.AreEqual(1, result.ExistingChunks.Count);
        Assert.AreEqual(1, result.MissingChunks.Count);
        Assert.IsTrue(result.ExistingChunks.Contains("hash1"));
        Assert.IsTrue(result.MissingChunks.Contains("hash2"));
    }

    [TestMethod]
    public async Task InitiateUploadAsync_CallerWithoutWritePermission_ThrowsForbiddenAndCreatesNoSession()
    {
        // A read-only sharee must not be able to escalate to write by naming the folder in an
        // upload request. The permission service rejects them before anything is persisted.
        using var db = CreateContext();
        var folderId = Guid.CreateVersion7();

        var permissions = new Mock<IPermissionService>();
        permissions
            .Setup(p => p.RequirePermissionAsync(
                folderId,
                It.IsAny<CallerContext>(),
                SharePermission.ReadWrite,
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(new Core.Errors.ForbiddenException("Read-only share."));

        var service = CreateService(db, permissionService: permissions.Object);

        await Assert.ThrowsExactlyAsync<Core.Errors.ForbiddenException>(
            () => service.InitiateUploadAsync(new InitiateUploadDto
            {
                FileName = "intruder.txt",
                TotalSize = 10,
                ParentId = folderId,
                ChunkHashes = ["hash1"],
            }, UserCaller(Guid.CreateVersion7())));

        Assert.AreEqual(0, await db.UploadSessions.CountAsync(),
            "No upload session may be created for a caller without write permission.");
    }

    [TestMethod]
    public async Task InitiateUploadAsync_InsufficientQuota_ThrowsValidationException()
    {
        using var db = CreateContext();
        var service = CreateService(db, quotaService: CreateMockQuotaService(false));

        await Assert.ThrowsExactlyAsync<Core.Errors.ValidationException>(
            () => service.InitiateUploadAsync(new InitiateUploadDto
            {
                FileName = "big.bin",
                TotalSize = 999999999,
                ChunkHashes = ["hash1"]
            }, UserCaller(Guid.CreateVersion7())));
    }

    [TestMethod]
    public async Task InitiateUploadAsync_ZeroByteFileWithEmptyManifest_CreatesSession()
    {
        // The "create new document" action initiates a 0-byte session with no chunks and completes
        // it immediately. The manifest guard must not reject that flow.
        using var db = CreateContext();

        var service = CreateService(db);
        var result = await service.InitiateUploadAsync(new InitiateUploadDto
        {
            FileName = "Untitled.docx",
            TotalSize = 0,
            ChunkHashes = []
        }, UserCaller(Guid.CreateVersion7()));

        Assert.AreNotEqual(Guid.Empty, result.SessionId);
        Assert.AreEqual(0, result.TotalChunks);
        Assert.AreEqual(0, result.MissingChunks.Count);
        Assert.AreEqual(UploadSessionStatus.InProgress, result.Status);
    }

    [TestMethod]
    public async Task InitiateUploadAsync_EmptyMimeType_GuessesFromFileName()
    {
        // A client that sends "" instead of null must still get the extension guess; storing ""
        // leaves the node with a content type that breaks WOPI GetFile.
        using var db = CreateContext();

        var service = CreateService(db);
        var result = await service.InitiateUploadAsync(new InitiateUploadDto
        {
            FileName = "Checkbook Register.ods",
            TotalSize = 0,
            MimeType = "",
            ChunkHashes = []
        }, UserCaller(Guid.CreateVersion7()));

        var session = await db.UploadSessions.FirstAsync(s => s.Id == result.SessionId);
        Assert.AreEqual("application/vnd.oasis.opendocument.spreadsheet", session.MimeType);
    }

    [TestMethod]
    public async Task InitiateUploadAsync_NonZeroSizeWithEmptyManifest_ThrowsValidationException()
    {
        // A declared size with no manifest is the attack the guard exists for: it would reserve
        // quota without pinning the bytes that may be streamed into the session.
        using var db = CreateContext();

        var service = CreateService(db);

        await Assert.ThrowsExactlyAsync<Core.Errors.ValidationException>(
            () => service.InitiateUploadAsync(new InitiateUploadDto
            {
                FileName = "sneaky.bin",
                TotalSize = 1,
                ChunkHashes = []
            }, UserCaller(Guid.CreateVersion7())));

        Assert.AreEqual(0, await db.UploadSessions.CountAsync(),
            "No upload session may be created when a non-empty file declares no chunks.");
    }

    [TestMethod]
    public async Task InitiateUploadAsync_MountedAdminSharedFolderParent_ThrowsInvalidOperationException()
    {
        using var db = CreateContext();
        var sharedFolderId = Guid.CreateVersion7();
        db.AdminSharedFolders.Add(new AdminSharedFolderDefinition
        {
            Id = sharedFolderId,
            DisplayName = "Mounted",
            SourcePath = Path.GetTempPath(),
            CreatedByUserId = Guid.CreateVersion7(),
        });
        await db.SaveChangesAsync();

        var service = CreateService(db);

        await Assert.ThrowsExactlyAsync<Core.Errors.InvalidOperationException>(
            () => service.InitiateUploadAsync(new InitiateUploadDto
            {
                FileName = "blocked.txt",
                TotalSize = 10,
                ParentId = RegisterMountedFolder(sharedFolderId),
                ChunkHashes = ["hash1"]
            }, UserCaller(Guid.CreateVersion7())));
    }

    [TestMethod]
    public async Task UploadChunkAsync_CorrectHash_StoresChunk()
    {
        using var db = CreateContext();
        var userId = Guid.CreateVersion7();
        var data = Encoding.UTF8.GetBytes("hello world");
        var hash = ContentHasher.ComputeHash(data);

        var session = new ChunkedUploadSession
        {
            FileName = "test.txt",
            TotalSize = data.Length,
            TotalChunks = 1,
            ChunkManifest = JsonSerializer.Serialize(new[] { hash }),
            UserId = userId,
            Status = UploadSessionStatus.InProgress
        };
        db.UploadSessions.Add(session);
        await db.SaveChangesAsync();

        var storageMock = new Mock<IFileStorageEngine>();
        var service = CreateService(db, storageMock.Object);

        await service.UploadChunkAsync(session.Id, hash, data, UserCaller(userId));

        var chunk = await db.FileChunks.FirstOrDefaultAsync(c => c.ChunkHash == hash);
        Assert.IsNotNull(chunk);
        storageMock.Verify(s => s.WriteChunkAsync(It.IsAny<string>(), It.IsAny<ReadOnlyMemory<byte>>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [TestMethod]
    public async Task InitiateUploadAsync_DeclaredChunkSizesDoNotSumToTotalSize_ThrowsValidationException()
    {
        // TotalSize = 1 with four 16 MiB chunks used to be accepted and reserved one byte of
        // quota while 64 MiB landed on the shared data volume.
        using var db = CreateContext();
        var service = CreateService(db);
        var chunkSize = 16 * 1024 * 1024;

        await Assert.ThrowsExactlyAsync<Core.Errors.ValidationException>(
            () => service.InitiateUploadAsync(new InitiateUploadDto
            {
                FileName = "liar.bin",
                TotalSize = 1,
                ChunkHashes = ["h1", "h2", "h3", "h4"],
                ChunkSizes = [chunkSize, chunkSize, chunkSize, chunkSize],
            }, UserCaller(Guid.CreateVersion7())));
    }

    [TestMethod]
    public async Task InitiateUploadAsync_ChunkSizesCountMismatch_ThrowsValidationException()
    {
        using var db = CreateContext();
        var service = CreateService(db);

        await Assert.ThrowsExactlyAsync<Core.Errors.ValidationException>(
            () => service.InitiateUploadAsync(new InitiateUploadDto
            {
                FileName = "mismatch.bin",
                TotalSize = 10,
                ChunkHashes = ["h1", "h2"],
                ChunkSizes = [10],
            }, UserCaller(Guid.CreateVersion7())));
    }

    [TestMethod]
    public async Task UploadChunkAsync_ChunkLargerThanMaxChunkSize_ThrowsValidationException()
    {
        using var db = CreateContext();
        var userId = Guid.CreateVersion7();
        var data = new byte[(16 * 1024 * 1024) + 1];
        var hash = ContentHasher.ComputeHash(data);

        var session = new ChunkedUploadSession
        {
            FileName = "oversized.bin",
            TotalSize = 512L * 1024 * 1024,
            TotalChunks = 1,
            ChunkManifest = JsonSerializer.Serialize(new[] { hash }),
            UserId = userId,
            Status = UploadSessionStatus.InProgress,
        };
        db.UploadSessions.Add(session);
        await db.SaveChangesAsync();

        var storageMock = new Mock<IFileStorageEngine>();
        var service = CreateService(db, storageMock.Object);

        await Assert.ThrowsExactlyAsync<Core.Errors.ValidationException>(
            () => service.UploadChunkAsync(session.Id, hash, data, UserCaller(userId)));

        storageMock.Verify(
            s => s.WriteChunkAsync(It.IsAny<string>(), It.IsAny<ReadOnlyMemory<byte>>(), It.IsAny<CancellationToken>()),
            Times.Never,
            "An oversized chunk must be rejected before anything is written to disk.");
    }

    [TestMethod]
    public async Task UploadChunkAsync_ChunkLargerThanDeclaredFile_ThrowsValidationException()
    {
        using var db = CreateContext();
        var userId = Guid.CreateVersion7();
        var data = Encoding.UTF8.GetBytes("far more than one byte");
        var hash = ContentHasher.ComputeHash(data);

        var session = new ChunkedUploadSession
        {
            FileName = "one-byte.bin",
            TotalSize = 1,
            TotalChunks = 1,
            ChunkManifest = JsonSerializer.Serialize(new[] { hash }),
            UserId = userId,
            Status = UploadSessionStatus.InProgress,
        };
        db.UploadSessions.Add(session);
        await db.SaveChangesAsync();

        var service = CreateService(db);

        await Assert.ThrowsExactlyAsync<Core.Errors.ValidationException>(
            () => service.UploadChunkAsync(session.Id, hash, data, UserCaller(userId)));
    }

    [TestMethod]
    public async Task UploadChunkAsync_HashMismatch_ThrowsValidationException()
    {
        using var db = CreateContext();
        var userId = Guid.CreateVersion7();
        var session = new ChunkedUploadSession
        {
            FileName = "test.txt",
            TotalChunks = 1,
            ChunkManifest = JsonSerializer.Serialize(new[] { "declared_hash" }),
            UserId = userId,
            Status = UploadSessionStatus.InProgress
        };
        db.UploadSessions.Add(session);
        await db.SaveChangesAsync();

        var service = CreateService(db);
        var data = Encoding.UTF8.GetBytes("data");

        await Assert.ThrowsExactlyAsync<Core.Errors.ValidationException>(
            () => service.UploadChunkAsync(session.Id, "declared_hash", data, UserCaller(userId)));
    }

    [TestMethod]
    public async Task CompleteUploadAsync_AllChunksPresent_CreatesFileAndVersion()
    {
        using var db = CreateContext();
        var userId = Guid.CreateVersion7();
        var chunkHash = "abc123def456";

        // Create parent folder
        var parent = new FileNode
        {
            Name = "Root",
            NodeType = FileNodeType.Folder,
            OwnerId = userId,
            Depth = 0
        };
        parent.MaterializedPath = $"/{parent.Id}";
        db.FileNodes.Add(parent);

        // Create chunk
        db.FileChunks.Add(new FileChunk { ChunkHash = chunkHash, StoragePath = "chunks/ab/c1/abc123def456", Size = 100 });

        // Create session
        var session = new ChunkedUploadSession
        {
            FileName = "uploaded.txt",
            TotalSize = 100,
            MimeType = "text/plain",
            TotalChunks = 1,
            ReceivedChunks = 1,
            ChunkManifest = JsonSerializer.Serialize(new[] { chunkHash }),
            UserId = userId,
            TargetParentId = parent.Id,
            Status = UploadSessionStatus.InProgress
        };
        db.UploadSessions.Add(session);
        await db.SaveChangesAsync();

        var service = CreateService(db);
        var result = await service.CompleteUploadAsync(session.Id, UserCaller(userId));

        Assert.AreEqual("uploaded.txt", result.Name);
        Assert.AreEqual(100, result.Size);
        Assert.AreEqual("text/plain", result.MimeType);
        Assert.AreEqual(parent.Id, result.ParentId);

        // Verify version was created
        var version = await db.FileVersions.FirstOrDefaultAsync(v => v.FileNodeId == result.Id);
        Assert.IsNotNull(version);
        Assert.AreEqual(1, version.VersionNumber);

        // Verify chunk refcount incremented
        var chunk = await db.FileChunks.FirstAsync(c => c.ChunkHash == chunkHash);
        Assert.AreEqual(2, chunk.ReferenceCount); // Was 1, now incremented
    }

    [TestMethod]
    public async Task CompleteUploadAsync_RepeatedChunkHash_CompletesAndCountsEachReference()
    {
        using var db = CreateContext();
        var userId = Guid.CreateVersion7();
        const string chunkHash = "repeatedchunk";

        var parent = new FileNode { Name = "Root", NodeType = FileNodeType.Folder, OwnerId = userId, Depth = 0 };
        parent.MaterializedPath = $"/{parent.Id}";
        db.FileNodes.Add(parent);
        db.FileChunks.Add(new FileChunk { ChunkHash = chunkHash, StoragePath = "chunks/re/pe/repeatedchunk", Size = 100 });

        var session = new ChunkedUploadSession
        {
            FileName = "repeated.bin",
            TotalSize = 200,
            MimeType = "application/octet-stream",
            TotalChunks = 2,
            ReceivedChunks = 1,
            ChunkManifest = JsonSerializer.Serialize(new[] { chunkHash, chunkHash }),
            UserId = userId,
            TargetParentId = parent.Id,
            Status = UploadSessionStatus.InProgress
        };
        db.UploadSessions.Add(session);
        await db.SaveChangesAsync();

        var service = CreateService(db);
        var result = await service.CompleteUploadAsync(session.Id, UserCaller(userId));

        Assert.AreEqual(200, result.Size);
        var version = await db.FileVersions.FirstAsync(v => v.FileNodeId == result.Id);
        Assert.AreEqual(2, await db.FileVersionChunks.CountAsync(vc => vc.FileVersionId == version.Id),
            "One version-chunk row per manifest position.");

        var chunk = await db.FileChunks.FirstAsync(c => c.ChunkHash == chunkHash);
        Assert.AreEqual(3, chunk.ReferenceCount, "Two positions reference the chunk; each must be counted.");
    }

    [TestMethod]
    public async Task UploadFlow_CompletedUpload_QuotaReflectsUploadedSize()
    {
        using var db = CreateContext();
        var userId = Guid.CreateVersion7();
        var data = Encoding.UTF8.GetBytes("quota-check");
        var hash = ContentHasher.ComputeHash(data);

        db.FileQuotas.Add(new FileQuota { UserId = userId, MaxBytes = 10_000_000, UsedBytes = 0 });
        await db.SaveChangesAsync();

        // Real quota service: the browser sidebar re-reads the quota as soon as the upload dialog
        // reports completion, so UsedBytes must already reflect the upload by the time
        // CompleteUploadAsync returns — not only after the background recalculation runs.
        var service = CreateService(db, quotaService: CreateQuotaService(db));

        var session = await service.InitiateUploadAsync(new InitiateUploadDto
        {
            FileName = "quota.txt",
            TotalSize = data.Length,
            MimeType = "text/plain",
            ChunkHashes = [hash]
        }, UserCaller(userId));

        await service.UploadChunkAsync(session.SessionId, hash, data, UserCaller(userId));
        var file = await service.CompleteUploadAsync(session.SessionId, UserCaller(userId));

        Assert.AreEqual(data.Length, file.Size);

        var quota = await db.FileQuotas.AsNoTracking().FirstAsync(q => q.UserId == userId);
        Assert.AreEqual((long)data.Length, quota.UsedBytes);
    }

    [TestMethod]
    public async Task CancelUploadAsync_ActiveSession_CancelsSuccessfully()
    {
        using var db = CreateContext();
        var userId = Guid.CreateVersion7();
        var session = new ChunkedUploadSession
        {
            FileName = "cancel-me.txt",
            TotalChunks = 1,
            ChunkManifest = "[]",
            UserId = userId,
            Status = UploadSessionStatus.InProgress
        };
        db.UploadSessions.Add(session);
        await db.SaveChangesAsync();

        var service = CreateService(db);
        await service.CancelUploadAsync(session.Id, UserCaller(userId));

        var updated = await db.UploadSessions.FindAsync(session.Id);
        Assert.AreEqual(UploadSessionStatus.Cancelled, updated!.Status);
    }

    [TestMethod]
    public async Task CompleteUploadAsync_ZeroByteManifest_CreatesEmptyFile()
    {
        using var db = CreateContext();
        var userId = Guid.CreateVersion7();

        var session = new ChunkedUploadSession
        {
            FileName = "empty.docx",
            TotalSize = 0,
            MimeType = "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
            TotalChunks = 0,
            ReceivedChunks = 0,
            ChunkManifest = "[]",
            UserId = userId,
            Status = UploadSessionStatus.InProgress
        };
        db.UploadSessions.Add(session);
        await db.SaveChangesAsync();

        var service = CreateService(db);
        var result = await service.CompleteUploadAsync(session.Id, UserCaller(userId));

        Assert.AreEqual("empty.docx", result.Name);
        Assert.AreEqual(0, result.Size);
        Assert.AreEqual("application/vnd.openxmlformats-officedocument.wordprocessingml.document", result.MimeType);

        var version = await db.FileVersions.FirstOrDefaultAsync(v => v.FileNodeId == result.Id);
        Assert.IsNotNull(version);
        Assert.AreEqual(0, version.Size);

        var versionChunkCount = await db.FileVersionChunks.CountAsync(vc => vc.FileVersionId == version!.Id);
        Assert.AreEqual(0, versionChunkCount);
    }

    [TestMethod]
    public async Task GetSessionAsync_WrongUser_ReturnsNull()
    {
        using var db = CreateContext();
        var session = new ChunkedUploadSession
        {
            FileName = "private.txt",
            TotalChunks = 1,
            ChunkManifest = "[]",
            UserId = Guid.CreateVersion7(),
            Status = UploadSessionStatus.InProgress
        };
        db.UploadSessions.Add(session);
        await db.SaveChangesAsync();

        var service = CreateService(db);
        var result = await service.GetSessionAsync(session.Id, UserCaller(Guid.CreateVersion7()));

        Assert.IsNull(result);
    }

    [TestMethod]
    public async Task CompleteUploadAsync_WithCdcChunkSizes_StoresOffsetAndSizeOnVersionChunks()
    {
        using var db = CreateContext();
        var userId = Guid.CreateVersion7();

        const int chunk1Size = 524288; // 512 KB
        const int chunk2Size = 786432; // 768 KB
        var hash1 = "deadbeef" + new string('1', 56); // fake but well-formed 64-char hex
        var hash2 = "cafebabe" + new string('2', 56);

        db.FileChunks.Add(new FileChunk { ChunkHash = hash1, StoragePath = $"chunks/de/ad/{hash1}", Size = chunk1Size });
        db.FileChunks.Add(new FileChunk { ChunkHash = hash2, StoragePath = $"chunks/ca/fe/{hash2}", Size = chunk2Size });

        var session = new ChunkedUploadSession
        {
            FileName = "cdc-file.bin",
            TotalSize = chunk1Size + chunk2Size,
            TotalChunks = 2,
            ReceivedChunks = 2,
            ChunkManifest = JsonSerializer.Serialize(new[] { hash1, hash2 }),
            ChunkSizesManifest = JsonSerializer.Serialize(new[] { chunk1Size, chunk2Size }),
            UserId = userId,
            Status = UploadSessionStatus.InProgress
        };
        db.UploadSessions.Add(session);
        await db.SaveChangesAsync();

        var service = CreateService(db);
        await service.CompleteUploadAsync(session.Id, UserCaller(userId));

        var version = await db.FileVersions.FirstAsync();
        var versionChunks = await db.FileVersionChunks
            .Where(vc => vc.FileVersionId == version.Id)
            .OrderBy(vc => vc.SequenceIndex)
            .ToListAsync();

        Assert.AreEqual(2, versionChunks.Count);

        Assert.AreEqual(0L, versionChunks[0].Offset);
        Assert.AreEqual(chunk1Size, versionChunks[0].ChunkSize);

        Assert.AreEqual((long)chunk1Size, versionChunks[1].Offset);
        Assert.AreEqual(chunk2Size, versionChunks[1].ChunkSize);
    }

    [TestMethod]
    public async Task InitiateUploadAsync_WithCdcChunkSizes_StoresSizesManifestOnSession()
    {
        using var db = CreateContext();
        var userId = Guid.CreateVersion7();
        db.FileQuotas.Add(new FileQuota { UserId = userId, MaxBytes = 10_000_000, UsedBytes = 0 });
        await db.SaveChangesAsync();

        var chunkSizes = new[] { 524288, 786432 };
        var service = CreateService(db);
        await service.InitiateUploadAsync(new InitiateUploadDto
        {
            FileName = "cdc.bin",
            TotalSize = chunkSizes.Sum(),
            ChunkHashes = ["hash-a", "hash-b"],
            ChunkSizes = chunkSizes
        }, UserCaller(userId));

        var session = await db.UploadSessions.FirstAsync();
        Assert.IsNotNull(session.ChunkSizesManifest);
        var stored = JsonSerializer.Deserialize<int[]>(session.ChunkSizesManifest)!;
        CollectionAssert.AreEqual(chunkSizes, stored);
    }

    [TestMethod]
    public async Task InitiateUploadAsync_WithoutCdcChunkSizes_LeavesManifestNull()
    {
        using var db = CreateContext();
        var userId = Guid.CreateVersion7();
        db.FileQuotas.Add(new FileQuota { UserId = userId, MaxBytes = 10_000_000, UsedBytes = 0 });
        await db.SaveChangesAsync();

        var service = CreateService(db);
        await service.InitiateUploadAsync(new InitiateUploadDto
        {
            FileName = "legacy.bin",
            TotalSize = 1024,
            ChunkHashes = ["hash-x"]
        }, UserCaller(userId));

        var session = await db.UploadSessions.FirstAsync();
        Assert.IsNull(session.ChunkSizesManifest, "Legacy uploads must not have a ChunkSizesManifest.");
    }

    [TestMethod]
    public async Task CompleteUploadAsync_VersioningDisabled_ReleasesPreviousVersionsImmediately()
    {
        using var db = CreateContext();
        var userId = Guid.CreateVersion7();
        var oldChunkHash = "oldchunk0000001";
        var newChunkHash = "newchunk0000002";

        // Existing file that already has three versions
        var node = new FileNode
        {
            Name = "doc.txt",
            NodeType = FileNodeType.File,
            OwnerId = userId,
            CurrentVersion = 3,
            ContentHash = "hash_v3",
            StoragePath = "files/v3"
        };
        node.MaterializedPath = $"/{node.Id}";
        db.FileNodes.Add(node);

        var oldChunk = new FileChunk { ChunkHash = oldChunkHash, StoragePath = "chunks/ol/dc/oldchunk0000001", Size = 100, ReferenceCount = 3 };
        db.FileChunks.Add(oldChunk);
        for (var i = 1; i <= 3; i++)
        {
            var v = new FileVersion
            {
                FileNodeId = node.Id,
                VersionNumber = i,
                Size = 100,
                ContentHash = $"hash_v{i}",
                StoragePath = $"files/v{i}",
                CreatedByUserId = userId
            };
            db.FileVersions.Add(v);
            db.FileVersionChunks.Add(new FileVersionChunk { FileVersionId = v.Id, FileChunkId = oldChunk.Id, SequenceIndex = 0 });
        }

        db.FileChunks.Add(new FileChunk { ChunkHash = newChunkHash, StoragePath = "chunks/ne/wc/newchunk0000002", Size = 120 });

        var session = new ChunkedUploadSession
        {
            FileName = "doc.txt",
            TotalSize = 120,
            MimeType = "text/plain",
            TotalChunks = 1,
            ReceivedChunks = 1,
            ChunkManifest = JsonSerializer.Serialize(new[] { newChunkHash }),
            UserId = userId,
            Status = UploadSessionStatus.InProgress
        };
        db.UploadSessions.Add(session);
        await db.SaveChangesAsync();

        // Versioning switched off, with the count limit left at "unlimited": the policy must still
        // reduce the file to its current version as soon as the new content lands.
        var service = CreateService(db, retention: new VersionRetentionOptions { Enabled = false, MaxVersionCount = 0 });
        await service.CompleteUploadAsync(session.Id, UserCaller(userId));

        var versions = await db.FileVersions.Where(v => v.FileNodeId == node.Id).ToListAsync();
        Assert.AreEqual(1, versions.Count, "Only the current version should remain when versioning is disabled.");

        var current = await db.FileNodes.FirstAsync(n => n.Id == node.Id);
        Assert.AreEqual(current.CurrentVersion, versions[0].VersionNumber);
        Assert.AreEqual(current.ContentHash, versions[0].ContentHash);

        // The released versions no longer hold references to the shared chunk.
        Assert.AreEqual(0, (await db.FileChunks.FirstAsync(c => c.ChunkHash == oldChunkHash)).ReferenceCount);
    }

    [TestMethod]
    public async Task CompleteUploadAsync_NewFile_CaseInsensitiveSiblingExists_ThrowsNameConflictException()
    {
        using var db = CreateContext();
        var userId = Guid.CreateVersion7();
        var chunkHash = "aabbccdd1122";

        // Existing sibling with different casing
        var parent = new FileNode
        {
            Name = "MyFolder",
            NodeType = FileNodeType.Folder,
            OwnerId = userId,
            Depth = 0
        };
        parent.MaterializedPath = $"/{parent.Id}";
        db.FileNodes.Add(parent);
        db.FileNodes.Add(new FileNode
        {
            Name = "Report.pdf",
            NodeType = FileNodeType.File,
            OwnerId = userId,
            ParentId = parent.Id
        });

        db.FileChunks.Add(new FileChunk { ChunkHash = chunkHash, StoragePath = "chunks/aa/bb/aabbccdd1122", Size = 50 });

        var session = new ChunkedUploadSession
        {
            FileName = "report.pdf",   // lowercase — case-insensitive conflict with "Report.pdf"
            TotalSize = 50,
            MimeType = "application/pdf",
            TotalChunks = 1,
            ReceivedChunks = 1,
            ChunkManifest = System.Text.Json.JsonSerializer.Serialize(new[] { chunkHash }),
            UserId = userId,
            TargetParentId = parent.Id,
            Status = UploadSessionStatus.InProgress
        };
        db.UploadSessions.Add(session);
        await db.SaveChangesAsync();

        var service = CreateService(db);

        await Assert.ThrowsExactlyAsync<Core.Errors.NameConflictException>(
            () => service.CompleteUploadAsync(session.Id, UserCaller(userId)));
    }

    [TestMethod]
    public async Task CompleteUploadAsync_NewRootFile_ExactNameExists_CreatesNewVersion()
    {
        using var db = CreateContext();
        var userId = Guid.CreateVersion7();
        var chunkHash = "rootdupe001";

        var existingNode = new FileNode
        {
            Name = "BenK Toy Package.png",
            NodeType = FileNodeType.File,
            OwnerId = userId,
            Size = 10
        };
        db.FileNodes.Add(existingNode);
        db.FileChunks.Add(new FileChunk { ChunkHash = chunkHash, StoragePath = "chunks/ro/ot/rootdupe001", Size = 50 });

        var session = new ChunkedUploadSession
        {
            FileName = "BenK Toy Package.png",
            TotalSize = 50,
            MimeType = "image/png",
            TotalChunks = 1,
            ReceivedChunks = 1,
            ChunkManifest = JsonSerializer.Serialize(new[] { chunkHash }),
            UserId = userId,
            Status = UploadSessionStatus.InProgress
        };
        db.UploadSessions.Add(session);
        await db.SaveChangesAsync();

        var service = CreateService(db);

        var result = await service.CompleteUploadAsync(session.Id, UserCaller(userId));

        Assert.AreEqual(existingNode.Id, result.Id, "Should update existing file, not create new one.");
        Assert.AreEqual(50, result.Size, "Size should be updated.");
        Assert.AreEqual(2, existingNode.CurrentVersion, "Version should be incremented.");
    }

    [TestMethod]
    public async Task CompleteUploadAsync_NewChildFile_ExactNameExists_CreatesNewVersion()
    {
        using var db = CreateContext();
        var userId = Guid.CreateVersion7();
        var chunkHash = "childdupe001";

        var parent = new FileNode
        {
            Name = "Clients",
            NodeType = FileNodeType.Folder,
            OwnerId = userId,
            Depth = 0
        };
        parent.MaterializedPath = $"/{parent.Id}";
        db.FileNodes.Add(parent);
        var existingChild = new FileNode
        {
            Name = "report.pdf",
            NodeType = FileNodeType.File,
            OwnerId = userId,
            ParentId = parent.Id,
            Size = 10
        };
        db.FileNodes.Add(existingChild);
        db.FileChunks.Add(new FileChunk { ChunkHash = chunkHash, StoragePath = "chunks/ch/il/childdupe001", Size = 50 });

        var session = new ChunkedUploadSession
        {
            FileName = "report.pdf",
            TotalSize = 50,
            MimeType = "application/pdf",
            TotalChunks = 1,
            ReceivedChunks = 1,
            ChunkManifest = JsonSerializer.Serialize(new[] { chunkHash }),
            UserId = userId,
            TargetParentId = parent.Id,
            Status = UploadSessionStatus.InProgress
        };
        db.UploadSessions.Add(session);
        await db.SaveChangesAsync();

        var service = CreateService(db);

        var result = await service.CompleteUploadAsync(session.Id, UserCaller(userId));

        Assert.AreEqual(existingChild.Id, result.Id, "Should update existing file, not create new one.");
        Assert.AreEqual(50, result.Size, "Size should be updated.");
        Assert.AreEqual(2, existingChild.CurrentVersion, "Version should be incremented.");
    }

    [TestMethod]
    public async Task InitiateUploadAsync_WithPosixMode_StoresPosixModeOnSession()
    {
        using var db = CreateContext();
        var userId = Guid.CreateVersion7();
        db.FileQuotas.Add(new FileQuota { UserId = userId, MaxBytes = 10_000_000, UsedBytes = 0 });
        await db.SaveChangesAsync();

        var service = CreateService(db);
        await service.InitiateUploadAsync(new InitiateUploadDto
        {
            FileName = "script.sh",
            TotalSize = 512,
            ChunkHashes = ["hashA"],
            PosixMode = 493,
            PosixOwnerHint = "alice:developers"
        }, UserCaller(userId));

        var session = await db.UploadSessions.FirstAsync();
        Assert.AreEqual(493, session.PosixMode);
        Assert.AreEqual("alice:developers", session.PosixOwnerHint);
    }

    [TestMethod]
    public async Task CompleteUploadAsync_NewFile_WithPosixMode_StoresPosixModeOnNodeAndVersion()
    {
        using var db = CreateContext();
        var userId = Guid.CreateVersion7();
        var chunkHash = "posixhash001";

        db.FileChunks.Add(new FileChunk { ChunkHash = chunkHash, StoragePath = $"chunks/po/si/{chunkHash}", Size = 256 });

        var session = new ChunkedUploadSession
        {
            FileName = "deploy.sh",
            TotalSize = 256,
            MimeType = "text/x-shellscript",
            TotalChunks = 1,
            ReceivedChunks = 1,
            ChunkManifest = JsonSerializer.Serialize(new[] { chunkHash }),
            UserId = userId,
            Status = UploadSessionStatus.InProgress,
            PosixMode = 493,
            PosixOwnerHint = "deploy:ops"
        };
        db.UploadSessions.Add(session);
        await db.SaveChangesAsync();

        var service = CreateService(db);
        var result = await service.CompleteUploadAsync(session.Id, UserCaller(userId));

        Assert.AreEqual(493, result.PosixMode);
        Assert.AreEqual("deploy:ops", result.PosixOwnerHint);

        var node = await db.FileNodes.FindAsync(result.Id);
        Assert.IsNotNull(node);
        Assert.AreEqual(493, node.PosixMode);
        Assert.AreEqual("deploy:ops", node.PosixOwnerHint);

        var version = await db.FileVersions.FirstAsync(v => v.FileNodeId == result.Id);
        Assert.AreEqual(493, version.PosixMode);
    }

    [TestMethod]
    public async Task CompleteUploadAsync_ReUpload_NullPosixModePreservesExistingPosixMode()
    {
        // Windows client re-uploads a file originally uploaded by Linux — PosixMode must survive.
        using var db = CreateContext();
        var userId = Guid.CreateVersion7();
        var chunkHash = "posixhash002";

        var existingNode = new FileNode
        {
            Name = "config.json",
            NodeType = FileNodeType.File,
            OwnerId = userId,
            Size = 100,
            ContentHash = "oldhash",
            StoragePath = "files/ol/dh/oldhash",
            Depth = 0,
            PosixMode = 416,
            PosixOwnerHint = "bob:staff"
        };
        existingNode.MaterializedPath = $"/{existingNode.Id}";
        db.FileNodes.Add(existingNode);
        db.FileChunks.Add(new FileChunk { ChunkHash = chunkHash, StoragePath = $"chunks/po/si/{chunkHash}", Size = 200 });

        // Session has null PosixMode — simulates a Windows client upload
        var session = new ChunkedUploadSession
        {
            FileName = "config.json",
            TotalSize = 200,
            MimeType = "application/json",
            TotalChunks = 1,
            ReceivedChunks = 1,
            ChunkManifest = JsonSerializer.Serialize(new[] { chunkHash }),
            UserId = userId,
            TargetFileNodeId = existingNode.Id,
            Status = UploadSessionStatus.InProgress,
            PosixMode = null,
            PosixOwnerHint = null
        };
        db.UploadSessions.Add(session);
        await db.SaveChangesAsync();

        var service = CreateService(db);
        var result = await service.CompleteUploadAsync(session.Id, UserCaller(userId));

        Assert.AreEqual(416, result.PosixMode, "PosixMode must be preserved when Windows client sends null.");
        Assert.AreEqual("bob:staff", result.PosixOwnerHint, "PosixOwnerHint must be preserved when Windows client sends null.");
    }

    [TestMethod]
    public async Task CompleteUploadAsync_ReUpload_NewPosixModeUpdatesExistingPosixMode()
    {
        // Linux client re-uploads with changed permissions — server must update the stored PosixMode.
        using var db = CreateContext();
        var userId = Guid.CreateVersion7();
        var chunkHash = "posixhash003";

        var existingNode = new FileNode
        {
            Name = "run.sh",
            NodeType = FileNodeType.File,
            OwnerId = userId,
            Size = 512,
            ContentHash = "oldhash2",
            StoragePath = "files/ol/dh/oldhash2",
            Depth = 0,
            PosixMode = 420,
            PosixOwnerHint = "alice:staff"
        };
        existingNode.MaterializedPath = $"/{existingNode.Id}";
        db.FileNodes.Add(existingNode);
        db.FileChunks.Add(new FileChunk { ChunkHash = chunkHash, StoragePath = $"chunks/po/si/{chunkHash}", Size = 600 });

        var session = new ChunkedUploadSession
        {
            FileName = "run.sh",
            TotalSize = 600,
            MimeType = "text/x-shellscript",
            TotalChunks = 1,
            ReceivedChunks = 1,
            ChunkManifest = JsonSerializer.Serialize(new[] { chunkHash }),
            UserId = userId,
            TargetFileNodeId = existingNode.Id,
            Status = UploadSessionStatus.InProgress,
            PosixMode = 493,   // Linux client changed permissions to executable
            PosixOwnerHint = "alice:staff"
        };
        db.UploadSessions.Add(session);
        await db.SaveChangesAsync();

        var service = CreateService(db);
        var result = await service.CompleteUploadAsync(session.Id, UserCaller(userId));

        Assert.AreEqual(493, result.PosixMode, "PosixMode must be updated when Linux client sends a new value.");
        Assert.AreEqual("alice:staff", result.PosixOwnerHint);

        var version = await db.FileVersions.FirstAsync(v => v.FileNodeId == result.Id);
        Assert.AreEqual(493, version.PosixMode, "FileVersion must capture the updated PosixMode.");
    }

    [TestMethod]
    public async Task CompleteUploadAsync_ChunkMissingFromDatabase_ThrowsValidationException()
    {
        // If a chunk hash exists in the session manifest but the FileChunk row is missing
        // from the database (e.g. deleted by GC between verify and iteration), the service
        // must throw a clear ValidationException instead of an unhandled InvalidOperationException.
        using var db = CreateContext();
        var userId = Guid.CreateVersion7();
        var chunkHash = "abc123def456";

        var parent = new FileNode
        {
            Name = "Root",
            NodeType = FileNodeType.Folder,
            OwnerId = userId,
            Depth = 0
        };
        parent.MaterializedPath = $"/{parent.Id}";
        db.FileNodes.Add(parent);

        // Seed the chunk for the verification query (availableHashes check)
        // but delete it before CompleteUploadAsync iterates the manifest.
        // Simulating GC race: we intentionally do NOT add the chunk to the DB.
        // The verification query passes because we match 0 of 1 → caught by "Missing chunks" guard.
        // So instead, we seed the chunk for the initial verification but remove it before iteration.

        // Approach: seed the chunk so the initial check passes, then use a hook to remove it.
        // With InMemory DB we can't do a mid-method hook, so we test the path by NOT seeding
        // the chunk at all — the earlier "Missing N chunk(s)" path should also throw ValidationException.
        var session = new ChunkedUploadSession
        {
            FileName = "orphan.txt",
            TotalSize = 100,
            MimeType = "text/plain",
            TotalChunks = 1,
            ReceivedChunks = 1,
            ChunkManifest = JsonSerializer.Serialize(new[] { chunkHash }),
            UserId = userId,
            TargetParentId = parent.Id,
            Status = UploadSessionStatus.InProgress
        };
        db.UploadSessions.Add(session);
        await db.SaveChangesAsync();

        var service = CreateService(db);

        var ex = await Assert.ThrowsExactlyAsync<ValidationException>(
            () => service.CompleteUploadAsync(session.Id, UserCaller(userId)));
        Assert.IsTrue(ex.Message.Contains("Missing") || ex.Message.Contains("Chunk"),
            $"Expected chunk-related validation error, got: {ex.Message}");
    }
}
