using System.Security.Claims;
using DotNetCloud.Core.Authorization;
using DotNetCloud.Core.Events;
using DotNetCloud.Modules.Files.Data;
using DotNetCloud.Modules.Files.Data.Services;
using DotNetCloud.Modules.Files.DTOs;
using FileShare = DotNetCloud.Modules.Files.Models.FileShare;
using DotNetCloud.Modules.Files.Host.Protos;
using DotNetCloud.Modules.Files.Host.Services;
using DotNetCloud.Modules.Files.Models;
using DotNetCloud.Modules.Files.Services;
using Grpc.Core;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace DotNetCloud.Modules.Files.Tests.Host;

[TestClass]
public class FilesGrpcServiceSecurityTests
{
    private static FilesDbContext CreateContext(string? name = null)
    {
        var options = new DbContextOptionsBuilder<FilesDbContext>()
            .UseInMemoryDatabase(name ?? Guid.CreateVersion7().ToString())
            .Options;
        return new FilesDbContext(options);
    }

    private static FilesGrpcService CreateService(
        FilesDbContext db,
        IDownloadService? downloadService = null,
        ITrashService? trashService = null,
        Microsoft.Extensions.Logging.ILogger<FilesGrpcService>? logger = null,
        IPermissionService? permissionService = null,
        IFileService? fileService = null,
        IShareAccessMembershipResolver? membershipResolver = null)
    {
        return new FilesGrpcService(
            db,
            new Mock<IEventBus>().Object,
            new Mock<IFileStorageEngine>().Object,
            Mock.Of<DotNetCloud.Core.Capabilities.IAuditLogger>(),
            logger ?? NullLogger<FilesGrpcService>.Instance,
            TestFileVersioningSettings.Default,
            downloadService: downloadService,
            trashService: trashService,
            permissionService: permissionService ?? new PermissionService(db),
            fileService: fileService,
            shareAccessMembershipResolver: membershipResolver);
    }

    [TestMethod]
    public async Task CreateFolder_HostileName_LogIsSanitizedAndCarriesNoAccountId()
    {
        using var db = CreateContext();
        var userId = Guid.CreateVersion7();
        var logger = new CapturingLogger<FilesGrpcService>();
        var service = CreateService(db, logger: logger);

        var response = await service.CreateFolder(
            new CreateFolderRequest
            {
                Name = "evil\r\nforged log line",
                UserId = userId.ToString(),
            },
            CreateContextWithAuthenticatedUser(userId));

        Assert.IsTrue(response.Success);
        Assert.IsTrue(logger.Messages.Count > 0);
        Assert.IsFalse(logger.Messages.Any(m => m.Contains('\r') || m.Contains('\n')));
        Assert.IsFalse(
            logger.Messages.Any(m => m.Contains(userId.ToString(), StringComparison.OrdinalIgnoreCase)),
            "the account id must not be written to the log");
    }

    private sealed class CapturingLogger<T> : Microsoft.Extensions.Logging.ILogger<T>
    {
        public List<string> Messages { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel logLevel) => true;

        public void Log<TState>(
            Microsoft.Extensions.Logging.LogLevel logLevel,
            Microsoft.Extensions.Logging.EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter) => Messages.Add(formatter(state, exception));
    }

    [TestMethod]
    public async Task GetNode_NonOwnerCaller_ReturnsNotFound()
    {
        using var db = CreateContext();
        var ownerId = Guid.CreateVersion7();
        var callerId = Guid.CreateVersion7();

        var node = new FileNode
        {
            Name = "secret.txt",
            NodeType = FileNodeType.File,
            OwnerId = ownerId
        };
        db.FileNodes.Add(node);
        await db.SaveChangesAsync();

        var service = CreateService(db);
        var response = await service.GetNode(new GetNodeRequest
        {
            NodeId = node.Id.ToString(),
            UserId = callerId.ToString()
        }, CreateContextWithAuthenticatedUser(callerId));

        Assert.IsFalse(response.Found);
    }

    [TestMethod]
    public async Task GetNode_UserIdSpoofingAttempt_ReturnsNotFound()
    {
        using var db = CreateContext();
        var ownerId = Guid.CreateVersion7();
        var attackerId = Guid.CreateVersion7();

        var node = new FileNode
        {
            Name = "private.docx",
            NodeType = FileNodeType.File,
            OwnerId = ownerId
        };
        db.FileNodes.Add(node);
        await db.SaveChangesAsync();

        var service = CreateService(db);
        var response = await service.GetNode(new GetNodeRequest
        {
            NodeId = node.Id.ToString(),
            UserId = ownerId.ToString()
        }, CreateContextWithAuthenticatedUser(attackerId));

        Assert.IsFalse(response.Found);
    }

    [TestMethod]
    public async Task GetNode_SharedWithCaller_ReturnsNode()
    {
        using var db = CreateContext();
        var ownerId = Guid.CreateVersion7();
        var shareeId = Guid.CreateVersion7();
        var node = new FileNode
        {
            Name = "shared.txt",
            NodeType = FileNodeType.File,
            OwnerId = ownerId
        };
        db.FileNodes.Add(node);
        db.FileShares.Add(new FileShare
        {
            FileNodeId = node.Id,
            ShareType = ShareType.User,
            SharedWithUserId = shareeId,
            Permission = SharePermission.Read,
            CreatedByUserId = ownerId
        });
        await db.SaveChangesAsync();

        var service = CreateService(db);
        var response = await service.GetNode(new GetNodeRequest
        {
            NodeId = node.Id.ToString(),
            UserId = shareeId.ToString()
        }, CreateContextWithAuthenticatedUser(shareeId));

        Assert.IsTrue(response.Found);
        Assert.AreEqual("shared.txt", response.Node.Name);
    }

    [TestMethod]
    public async Task GetNode_ThirdUserOnSharedFile_ReturnsNotFound()
    {
        using var db = CreateContext();
        var ownerId = Guid.CreateVersion7();
        var shareeId = Guid.CreateVersion7();
        var thirdId = Guid.CreateVersion7();
        var node = new FileNode
        {
            Name = "shared.txt",
            NodeType = FileNodeType.File,
            OwnerId = ownerId
        };
        db.FileNodes.Add(node);
        db.FileShares.Add(new FileShare
        {
            FileNodeId = node.Id,
            ShareType = ShareType.User,
            SharedWithUserId = shareeId,
            Permission = SharePermission.Read,
            CreatedByUserId = ownerId
        });
        await db.SaveChangesAsync();

        var service = CreateService(db);
        var response = await service.GetNode(new GetNodeRequest
        {
            NodeId = node.Id.ToString(),
            UserId = thirdId.ToString()
        }, CreateContextWithAuthenticatedUser(thirdId));

        Assert.IsFalse(response.Found);
    }

    [TestMethod]
    public async Task GetNode_ExpiredShare_ReturnsNotFound()
    {
        using var db = CreateContext();
        var ownerId = Guid.CreateVersion7();
        var shareeId = Guid.CreateVersion7();
        var node = new FileNode
        {
            Name = "expired.txt",
            NodeType = FileNodeType.File,
            OwnerId = ownerId
        };
        db.FileNodes.Add(node);
        db.FileShares.Add(new FileShare
        {
            FileNodeId = node.Id,
            ShareType = ShareType.User,
            SharedWithUserId = shareeId,
            Permission = SharePermission.Read,
            ExpiresAt = DateTime.UtcNow.AddMinutes(-1),
            CreatedByUserId = ownerId
        });
        await db.SaveChangesAsync();

        var service = CreateService(db);
        var response = await service.GetNode(new GetNodeRequest
        {
            NodeId = node.Id.ToString(),
            UserId = shareeId.ToString()
        }, CreateContextWithAuthenticatedUser(shareeId));

        Assert.IsFalse(response.Found);
    }

    [TestMethod]
    public async Task ListNodes_SharedScope_ForwardsScopeToFileService()
    {
        using var db = CreateContext();
        var userId = Guid.CreateVersion7();
        var fileService = new Mock<IFileService>();
        fileService
            .Setup(s => s.ListVisibleAsync(It.IsAny<CallerContext>(), null, "shared", 1, 50, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PagedResult<FileNodeDto>
            {
                Items =
                [
                    new FileNodeDto
                    {
                        Id = Guid.CreateVersion7(),
                        Name = "shared.txt",
                        NodeType = "File",
                        OwnerId = Guid.CreateVersion7()
                    }
                ],
                TotalCount = 1,
                Page = 1,
                PageSize = 50
            });
        var service = CreateService(db, fileService: fileService.Object);

        var response = await service.ListNodes(
            new ListNodesRequest { UserId = userId.ToString(), Scope = "shared" },
            CreateContextWithAuthenticatedUser(userId));

        Assert.AreEqual(1, response.TotalCount);
        Assert.AreEqual("shared.txt", response.Nodes[0].Name);
    }

    [TestMethod]
    public async Task RenameNode_NonOwnerCaller_FailsAndKeepsOriginalName()
    {
        using var db = CreateContext();
        var ownerId = Guid.CreateVersion7();
        var callerId = Guid.CreateVersion7();

        var node = new FileNode
        {
            Name = "original.txt",
            NodeType = FileNodeType.File,
            OwnerId = ownerId
        };
        db.FileNodes.Add(node);
        await db.SaveChangesAsync();

        var service = CreateService(db);
        var result = await service.RenameNode(new RenameNodeRequest
        {
            NodeId = node.Id.ToString(),
            NewName = "hijacked.txt",
            UserId = callerId.ToString()
        }, CreateContextWithAuthenticatedUser(callerId));

        Assert.IsFalse(result.Success);

        var persisted = await db.FileNodes.AsNoTracking().FirstAsync(n => n.Id == node.Id);
        Assert.AreEqual("original.txt", persisted.Name);
    }

    [TestMethod]
    public async Task ListShares_NonOwnerCaller_ReturnsEmpty()
    {
        using var db = CreateContext();
        var ownerId = Guid.CreateVersion7();
        var callerId = Guid.CreateVersion7();

        var node = new FileNode
        {
            Name = "shared.pdf",
            NodeType = FileNodeType.File,
            OwnerId = ownerId
        };

        db.FileNodes.Add(node);
        db.FileShares.Add(new DotNetCloud.Modules.Files.Models.FileShare
        {
            FileNodeId = node.Id,
            ShareType = ShareType.PublicLink,
            Permission = SharePermission.Read,
            LinkToken = "token-123",
            CreatedByUserId = ownerId
        });
        await db.SaveChangesAsync();

        var service = CreateService(db);
        var response = await service.ListShares(new ListSharesRequest
        {
            NodeId = node.Id.ToString(),
            UserId = callerId.ToString()
        }, CreateContextWithAuthenticatedUser(callerId));

        Assert.AreEqual(0, response.Shares.Count);
    }

    [TestMethod]
    public async Task UploadChunk_SessionDoesNotExist_Fails()
    {
        using var db = CreateContext();
        var userId = Guid.CreateVersion7();

        var service = CreateService(db);
        var response = await service.UploadChunk(new UploadChunkRequest
        {
            SessionId = Guid.CreateVersion7().ToString(),
            ChunkHash = "deadbeef",
            ChunkData = Google.Protobuf.ByteString.CopyFrom(new byte[] { 1, 2, 3 })
        }, CreateContextWithAuthenticatedUser(userId));

        Assert.IsFalse(response.Success);
        StringAssert.Contains(response.ErrorMessage, "session", StringComparison.OrdinalIgnoreCase);
    }

    [TestMethod]
    public async Task UploadChunk_SessionOwnerMismatch_Fails()
    {
        using var db = CreateContext();
        var ownerId = Guid.CreateVersion7();
        var attackerId = Guid.CreateVersion7();

        db.UploadSessions.Add(new ChunkedUploadSession
        {
            FileName = "secret.bin",
            TotalSize = 3,
            TotalChunks = 1,
            ReceivedChunks = 0,
            ChunkManifest = "[\"abcd\"]",
            UserId = ownerId,
            Status = UploadSessionStatus.InProgress,
            ExpiresAt = DateTime.UtcNow.AddMinutes(5)
        });
        await db.SaveChangesAsync();

        var session = await db.UploadSessions.AsNoTracking().FirstAsync();

        var service = CreateService(db);
        var response = await service.UploadChunk(new UploadChunkRequest
        {
            SessionId = session.Id.ToString(),
            ChunkHash = "abcd",
            ChunkData = Google.Protobuf.ByteString.CopyFrom(new byte[] { 1, 2, 3 })
        }, CreateContextWithAuthenticatedUser(attackerId));

        Assert.IsFalse(response.Success);
        StringAssert.Contains(response.ErrorMessage, "identity", StringComparison.OrdinalIgnoreCase);
    }

    [TestMethod]
    public async Task UploadChunk_HashMismatch_Fails()
    {
        using var db = CreateContext();
        var userId = Guid.CreateVersion7();

        db.UploadSessions.Add(new ChunkedUploadSession
        {
            FileName = "file.bin",
            TotalSize = 3,
            TotalChunks = 1,
            ReceivedChunks = 0,
            ChunkManifest = "[\"abcd\"]",
            UserId = userId,
            Status = UploadSessionStatus.InProgress,
            ExpiresAt = DateTime.UtcNow.AddMinutes(5)
        });
        await db.SaveChangesAsync();

        var session = await db.UploadSessions.AsNoTracking().FirstAsync();

        var service = CreateService(db);
        var response = await service.UploadChunk(new UploadChunkRequest
        {
            SessionId = session.Id.ToString(),
            ChunkHash = "abcd",
            ChunkData = Google.Protobuf.ByteString.CopyFrom(new byte[] { 4, 5, 6 })
        }, CreateContextWithAuthenticatedUser(userId));

        Assert.IsFalse(response.Success);
        StringAssert.Contains(response.ErrorMessage, "hash", StringComparison.OrdinalIgnoreCase);
    }

    [TestMethod]
    public async Task DownloadFile_HistoricVersionNumber_ThrowsInvalidArgument()
    {
        using var db = CreateContext();
        var userId = Guid.CreateVersion7();
        var service = CreateService(db, Mock.Of<IDownloadService>());

        var ex = await Assert.ThrowsExactlyAsync<RpcException>(() => service.DownloadFile(
            new DownloadFileRequest { NodeId = Guid.CreateVersion7().ToString(), UserId = userId.ToString(), VersionNumber = 3 },
            new CollectingWriter(),
            CreateContextWithAuthenticatedUser(userId)));

        Assert.AreEqual(StatusCode.InvalidArgument, ex.StatusCode);
    }

    [TestMethod]
    public async Task DownloadFile_WithoutDownloadService_ThrowsInternal()
    {
        using var db = CreateContext();
        var userId = Guid.CreateVersion7();
        var service = CreateService(db);

        var ex = await Assert.ThrowsExactlyAsync<RpcException>(() => service.DownloadFile(
            new DownloadFileRequest { NodeId = Guid.CreateVersion7().ToString(), UserId = userId.ToString() },
            new CollectingWriter(),
            CreateContextWithAuthenticatedUser(userId)));

        Assert.AreEqual(StatusCode.Internal, ex.StatusCode);
    }

    [TestMethod]
    public async Task DownloadFile_CurrentVersion_StreamsTheResolvedContent()
    {
        using var db = CreateContext();
        var userId = Guid.CreateVersion7();
        var nodeId = Guid.CreateVersion7();
        var payload = new byte[] { 9, 8, 7 };

        var download = new Mock<IDownloadService>();
        download
            .Setup(service => service.DownloadCurrentAsync(nodeId, It.IsAny<DotNetCloud.Core.Authorization.CallerContext>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MemoryStream(payload));

        var service = CreateService(db, download.Object);
        var writer = new CollectingWriter();

        await service.DownloadFile(
            new DownloadFileRequest { NodeId = nodeId.ToString(), UserId = userId.ToString() },
            writer,
            CreateContextWithAuthenticatedUser(userId));

        CollectionAssert.AreEqual(payload, writer.Items.SelectMany(item => item.ChunkData.ToByteArray()).ToArray());
    }

    [TestMethod]
    public async Task DownloadFileAsync_SharedBoardCollaborator_ReadsOwnerAttachment()
    {
        using var db = CreateContext();
        var ownerId = Guid.CreateVersion7();
        var collaboratorId = Guid.CreateVersion7();
        var payload = new byte[] { 1, 2, 3, 4 };

        var node = new FileNode { Name = "board-image.png", NodeType = FileNodeType.File, OwnerId = ownerId, Size = payload.Length };
        db.FileNodes.Add(node);
        var chunk = new FileChunk { ChunkHash = "chunk-hash", StoragePath = "chunks/ch/chunk-hash", Size = payload.Length };
        db.FileChunks.Add(chunk);
        var version = new FileVersion
        {
            FileNodeId = node.Id,
            VersionNumber = 1,
            Size = payload.Length,
            ContentHash = "chunk-hash",
            StoragePath = "files/board-image",
            CreatedByUserId = ownerId,
        };
        db.FileVersions.Add(version);
        db.FileVersionChunks.Add(new FileVersionChunk
        {
            FileVersionId = version.Id,
            FileChunkId = chunk.Id,
            SequenceIndex = 0,
        });
        // Option A: the module mirrors the board share as a Files FileShare row on the attachment.
        db.FileShares.Add(new DotNetCloud.Modules.Files.Models.FileShare
        {
            FileNodeId = node.Id,
            ShareType = ShareType.User,
            Permission = SharePermission.Read,
            CreatedByUserId = ownerId,
            SharedWithUserId = collaboratorId,
        });
        await db.SaveChangesAsync();

        var storage = new Mock<IFileStorageEngine>();
        storage
            .Setup(engine => engine.OpenReadStreamAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MemoryStream(payload));
        var download = new DotNetCloud.Modules.Files.Data.Services.DownloadService(
            db,
            storage.Object,
            NullLogger<DotNetCloud.Modules.Files.Data.Services.DownloadService>.Instance,
            new DotNetCloud.Modules.Files.Data.Services.PermissionService(db),
            Microsoft.Extensions.Options.Options.Create(new DotNetCloud.Modules.Files.Options.FileUploadOptions()));

        var service = CreateService(db, download);
        var writer = new CollectingWriter();

        await service.DownloadFile(
            new DownloadFileRequest { NodeId = node.Id.ToString(), UserId = collaboratorId.ToString() },
            writer,
            CreateContextWithAuthenticatedUser(collaboratorId));

        CollectionAssert.AreEqual(payload, writer.Items.SelectMany(item => item.ChunkData.ToByteArray()).ToArray());
    }

    [TestMethod]
    public async Task DownloadFile_WithoutShare_ThrowsPermissionDenied()
    {
        using var db = CreateContext();
        var ownerId = Guid.CreateVersion7();
        var collaboratorId = Guid.CreateVersion7();
        var node = new FileNode { Name = "owner-only.txt", NodeType = FileNodeType.File, OwnerId = ownerId };
        db.FileNodes.Add(node);
        await db.SaveChangesAsync();

        var download = new Mock<IDownloadService>();
        download
            .Setup(service => service.DownloadCurrentAsync(node.Id, It.IsAny<CallerContext>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new DotNetCloud.Core.Errors.ForbiddenException("You do not have permission to perform this operation."));
        var service = CreateService(db, download.Object);

        var ex = await Assert.ThrowsExactlyAsync<RpcException>(() => service.DownloadFile(
            new DownloadFileRequest { NodeId = node.Id.ToString(), UserId = collaboratorId.ToString() },
            new CollectingWriter(),
            CreateContextWithAuthenticatedUser(collaboratorId)));

        Assert.AreEqual(StatusCode.PermissionDenied, ex.StatusCode);
    }

    [TestMethod]
    public async Task CreateModuleFileShare_OwnedAttachment_AddsShare()
    {
        using var db = CreateContext();
        var ownerId = Guid.CreateVersion7();
        var targetId = Guid.CreateVersion7();
        var node = new FileNode { Name = "attachment.png", NodeType = FileNodeType.File, OwnerId = ownerId };
        db.FileNodes.Add(node);
        await db.SaveChangesAsync();

        var service = CreateService(db);
        var response = await service.CreateModuleFileShare(
            new CreateModuleFileShareRequest
            {
                NodeId = node.Id.ToString(),
                UserId = ownerId.ToString(),
                ModuleId = "net.llabmik.whiteboard",
                ShareType = "User",
                SharedWithId = targetId.ToString(),
                Permission = "Read",
            },
            CreateContextWithAuthenticatedUser(ownerId));

        Assert.IsTrue(response.Success);
        Assert.IsTrue(response.Found);
        var share = await db.FileShares.SingleAsync(s => s.FileNodeId == node.Id);
        Assert.AreEqual(ShareType.User, share.ShareType);
        Assert.AreEqual(targetId, share.SharedWithUserId);
        Assert.AreEqual(SharePermission.Read, share.Permission);
    }

    [TestMethod]
    public async Task CreateModuleFileShare_OtherUsersNode_ReturnsNotFound()
    {
        using var db = CreateContext();
        var ownerId = Guid.CreateVersion7();
        var callerId = Guid.CreateVersion7();
        var node = new FileNode { Name = "secret.txt", NodeType = FileNodeType.File, OwnerId = ownerId };
        db.FileNodes.Add(node);
        await db.SaveChangesAsync();

        var service = CreateService(db);
        var response = await service.CreateModuleFileShare(
            new CreateModuleFileShareRequest
            {
                NodeId = node.Id.ToString(),
                UserId = callerId.ToString(),
                ModuleId = "net.llabmik.whiteboard",
                ShareType = "User",
                SharedWithId = Guid.CreateVersion7().ToString(),
                Permission = "Read",
            },
            CreateContextWithAuthenticatedUser(callerId));

        Assert.IsFalse(response.Found);
        Assert.IsFalse(response.Success);
        Assert.AreEqual(0, await db.FileShares.CountAsync());
    }

    [TestMethod]
    public async Task CreateModuleFileShare_OtherModulesNode_ReturnsNotFound()
    {
        using var db = CreateContext();
        var ownerId = Guid.CreateVersion7();
        var node = new FileNode
        {
            Name = "other-module.json",
            NodeType = FileNodeType.File,
            OwnerId = ownerId,
            ModuleId = "org.example.other",
            ExternalId = "record-1",
        };
        db.FileNodes.Add(node);
        await db.SaveChangesAsync();

        var service = CreateService(db);
        var response = await service.CreateModuleFileShare(
            new CreateModuleFileShareRequest
            {
                NodeId = node.Id.ToString(),
                UserId = ownerId.ToString(),
                ModuleId = "net.llabmik.whiteboard",
                ShareType = "User",
                SharedWithId = Guid.CreateVersion7().ToString(),
                Permission = "Read",
            },
            CreateContextWithAuthenticatedUser(ownerId));

        Assert.IsFalse(response.Found);
        Assert.AreEqual(0, await db.FileShares.CountAsync());
    }

    [TestMethod]
    public async Task DeleteModuleFileShares_OwnedNode_RemovesMatchingShare()
    {
        using var db = CreateContext();
        var ownerId = Guid.CreateVersion7();
        var targetId = Guid.CreateVersion7();
        var node = new FileNode { Name = "attachment.png", NodeType = FileNodeType.File, OwnerId = ownerId };
        db.FileNodes.Add(node);
        db.FileShares.Add(new DotNetCloud.Modules.Files.Models.FileShare
        {
            FileNodeId = node.Id,
            ShareType = ShareType.User,
            Permission = SharePermission.Read,
            CreatedByUserId = ownerId,
            SharedWithUserId = targetId,
        });
        await db.SaveChangesAsync();

        var service = CreateService(db);
        var response = await service.DeleteModuleFileShares(
            new DeleteModuleFileSharesRequest
            {
                NodeId = node.Id.ToString(),
                UserId = ownerId.ToString(),
                ModuleId = "net.llabmik.whiteboard",
                ShareType = "User",
                SharedWithId = targetId.ToString(),
            },
            CreateContextWithAuthenticatedUser(ownerId));

        Assert.IsTrue(response.Success);
        Assert.AreEqual(1, response.Removed);
        Assert.AreEqual(0, await db.FileShares.CountAsync());
    }

    private sealed class CollectingWriter : IServerStreamWriter<DownloadFileResponse>
    {
        public List<DownloadFileResponse> Items { get; } = [];

        public WriteOptions? WriteOptions { get; set; }

        public Task WriteAsync(DownloadFileResponse message)
        {
            Items.Add(message);
            return Task.CompletedTask;
        }
    }

    [TestMethod]
    public async Task PurgeNode_WithTrashService_DelegatesInsteadOfDeletingTheRow()
    {
        using var db = CreateContext();
        var userId = Guid.CreateVersion7();

        var node = new FileNode
        {
            Name = "trashed.bin",
            NodeType = FileNodeType.File,
            OwnerId = userId,
            IsDeleted = true
        };
        db.FileNodes.Add(node);
        await db.SaveChangesAsync();

        var trash = new Mock<ITrashService>();
        var service = CreateService(db, trashService: trash.Object);

        var response = await service.PurgeNode(new PurgeNodeRequest
        {
            NodeId = node.Id.ToString(),
            UserId = userId.ToString()
        }, CreateContextWithAuthenticatedUser(userId));

        Assert.IsTrue(response.Success);
        trash.Verify(
            t => t.PermanentDeleteAsync(node.Id, It.IsAny<CallerContext>(), It.IsAny<CancellationToken>()),
            Times.Once);

        // The fallback (direct row delete) must not run when TrashService is available; this is what
        // keeps chunk reference counts and quota correct.
        Assert.IsNotNull(await db.FileNodes.IgnoreQueryFilters().FirstOrDefaultAsync(n => n.Id == node.Id));
    }

    [TestMethod]
    public async Task ScanMediaFolders_RelativePathEscapesSharedFolder_ReturnsNoCandidates()
    {
        using var db = CreateContext();
        var userId = Guid.CreateVersion7();

        var root = Path.Combine(Path.GetTempPath(), $"dnc-scan-{Guid.CreateVersion7():N}");
        var shared = Directory.CreateDirectory(Path.Combine(root, "shared")).FullName;
        var outside = Path.Combine(root, "outside.jpg");

        try
        {
            await File.WriteAllBytesAsync(outside, [0xFF, 0xD8, 0xFF, 0xD9]);

            var folder = new AdminSharedFolderDefinition
            {
                DisplayName = "media",
                SourcePath = shared
            };
            db.AdminSharedFolders.Add(folder);
            await db.SaveChangesAsync();

            // RelativePath is a user setting. "../" resolves next to the shared root, where
            // outside.jpg sits; before the containment check the scan listed that file.
            var sourcesJson = System.Text.Json.JsonSerializer.Serialize(new[]
            {
                new
                {
                    sourceKind = "SharedMount",
                    sharedFolderId = folder.Id,
                    relativePath = "../",
                    enabled = true,
                    displayName = "media"
                }
            });

            var service = CreateService(db);
            var response = await service.ScanMediaFolders(new ScanMediaFoldersRequest
            {
                UserId = userId.ToString(),
                MediaType = "photos",
                SourcesJson = sourcesJson
            }, CreateContextWithAuthenticatedUser(userId));

            Assert.IsTrue(response.Success);
            Assert.AreEqual(0, response.TotalFound);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [TestMethod]
    public async Task ScanMediaFolders_SharedFolderNotGrantedToCaller_ReturnsNoCandidates()
    {
        using var db = CreateContext();
        var userId = Guid.CreateVersion7();
        var otherGroupId = Guid.CreateVersion7();

        var root = Path.Combine(Path.GetTempPath(), $"dnc-scan-{Guid.CreateVersion7():N}");
        var shared = Directory.CreateDirectory(Path.Combine(root, "shared")).FullName;

        try
        {
            await File.WriteAllBytesAsync(Path.Combine(shared, "photo.jpg"), [0xFF, 0xD8, 0xFF, 0xD9]);

            var folder = new AdminSharedFolderDefinition
            {
                DisplayName = "media",
                SourcePath = shared,
                Grants = [new AdminSharedFolderGrant { GroupId = otherGroupId }]
            };
            db.AdminSharedFolders.Add(folder);
            await db.SaveChangesAsync();

            var resolver = new Mock<IShareAccessMembershipResolver>();
            resolver
                .Setup(r => r.ResolveAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new ShareAccessMembership { GroupIds = [Guid.CreateVersion7()] });

            var sourcesJson = System.Text.Json.JsonSerializer.Serialize(new[]
            {
                new
                {
                    sourceKind = "SharedMount",
                    sharedFolderId = folder.Id,
                    relativePath = string.Empty,
                    enabled = true,
                    displayName = "media"
                }
            });

            var service = CreateService(db, membershipResolver: resolver.Object);
            var response = await service.ScanMediaFolders(new ScanMediaFoldersRequest
            {
                UserId = userId.ToString(),
                MediaType = "photos",
                SourcesJson = sourcesJson
            }, CreateContextWithAuthenticatedUser(userId));

            Assert.IsTrue(response.Success);
            Assert.AreEqual(0, response.TotalFound, "an ungranted shared folder must not be enumerated");
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [TestMethod]
    public async Task ScanMediaFolders_SharedFolderGrantedToCaller_ReturnsCandidates()
    {
        using var db = CreateContext();
        var userId = Guid.CreateVersion7();
        var groupId = Guid.CreateVersion7();

        var root = Path.Combine(Path.GetTempPath(), $"dnc-scan-{Guid.CreateVersion7():N}");
        var shared = Directory.CreateDirectory(Path.Combine(root, "shared")).FullName;

        try
        {
            await File.WriteAllBytesAsync(Path.Combine(shared, "photo.jpg"), [0xFF, 0xD8, 0xFF, 0xD9]);

            var folder = new AdminSharedFolderDefinition
            {
                DisplayName = "media",
                SourcePath = shared,
                Grants = [new AdminSharedFolderGrant { GroupId = groupId }]
            };
            db.AdminSharedFolders.Add(folder);
            await db.SaveChangesAsync();

            var resolver = new Mock<IShareAccessMembershipResolver>();
            resolver
                .Setup(r => r.ResolveAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new ShareAccessMembership { GroupIds = [groupId] });

            var sourcesJson = System.Text.Json.JsonSerializer.Serialize(new[]
            {
                new
                {
                    sourceKind = "SharedMount",
                    sharedFolderId = folder.Id,
                    relativePath = string.Empty,
                    enabled = true,
                    displayName = "media"
                }
            });

            var service = CreateService(db, membershipResolver: resolver.Object);
            var response = await service.ScanMediaFolders(new ScanMediaFoldersRequest
            {
                UserId = userId.ToString(),
                MediaType = "photos",
                SourcesJson = sourcesJson
            }, CreateContextWithAuthenticatedUser(userId));

            Assert.IsTrue(response.Success);
            Assert.AreEqual(1, response.TotalFound);
            Assert.AreEqual("photo.jpg", response.Candidates[0].Name);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [TestMethod]
    public async Task ScanMediaFolders_SharedMountScan_PersistsMountedNodeEntriesForCandidatesAndFolders()
    {
        // The media scan builds candidate ids from the filesystem walk, never from browsing, so their
        // mounted-node descriptors are not persisted by anything else. DownloadService then had to
        // recover every node by walking the entire shared folder from the root — one full tree walk
        // per imported file. Recording the descriptors here turns that into one indexed lookup.
        using var db = CreateContext();
        var userId = Guid.CreateVersion7();
        var groupId = Guid.CreateVersion7();

        var root = Path.Combine(Path.GetTempPath(), $"dnc-scan-{Guid.CreateVersion7():N}");
        var shared = Directory.CreateDirectory(root).FullName;
        var album = Directory.CreateDirectory(Path.Combine(shared, "Album")).FullName;

        try
        {
            await File.WriteAllBytesAsync(Path.Combine(album, "track.ogg"), [0x4F, 0x67, 0x67, 0x53]);

            var folder = new AdminSharedFolderDefinition
            {
                DisplayName = "music",
                SourcePath = shared,
                Grants = [new AdminSharedFolderGrant { GroupId = groupId }]
            };
            db.AdminSharedFolders.Add(folder);
            await db.SaveChangesAsync();

            var resolver = new Mock<IShareAccessMembershipResolver>();
            resolver
                .Setup(r => r.ResolveAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new ShareAccessMembership { GroupIds = [groupId] });

            var sourcesJson = System.Text.Json.JsonSerializer.Serialize(new[]
            {
                new
                {
                    sourceKind = "SharedMount",
                    sharedFolderId = folder.Id,
                    relativePath = string.Empty,
                    enabled = true,
                    displayName = "music"
                }
            });

            var service = CreateService(db, membershipResolver: resolver.Object);
            var response = await service.ScanMediaFolders(new ScanMediaFoldersRequest
            {
                UserId = userId.ToString(),
                MediaType = "music",
                SourcesJson = sourcesJson
            }, CreateContextWithAuthenticatedUser(userId));

            Assert.IsTrue(response.Success);
            Assert.AreEqual(1, response.TotalFound);

            var expectedFileId = VirtualMountedNodeRegistry.GetMountedNodeId(folder.Id, "Album/track.ogg", isDirectory: false);
            Assert.AreEqual(expectedFileId.ToString(), response.Candidates[0].Id);

            var persistedIds = await db.MountedNodeEntries
                .AsNoTracking()
                .Where(e => e.SharedFolderId == folder.Id)
                .Select(e => e.Id)
                .ToListAsync();

            Assert.IsTrue(persistedIds.Contains(expectedFileId), "the scanned candidate must have a persisted descriptor");
            Assert.IsTrue(
                persistedIds.Contains(VirtualMountedNodeRegistry.GetMountedNodeId(folder.Id, "Album", isDirectory: true)),
                "the candidate's folder must have a persisted descriptor too");

            // A second scan must not insert duplicates.
            await service.ScanMediaFolders(new ScanMediaFoldersRequest
            {
                UserId = userId.ToString(),
                MediaType = "music",
                SourcesJson = sourcesJson
            }, CreateContextWithAuthenticatedUser(userId));

            Assert.AreEqual(2, await db.MountedNodeEntries.CountAsync(e => e.SharedFolderId == folder.Id));
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [TestMethod]
    public async Task ScanMediaFolders_SharedMountSubfolderSource_UsesSharedFolderRelativeNodeId()
    {
        // A subfolder source must still derive candidate ids relative to the shared folder root —
        // that is the path Files browse/download uses. A source-relative id can never be resolved
        // (the download recovery walk never finds it), so such files imported with no metadata.
        using var db = CreateContext();
        var userId = Guid.CreateVersion7();
        var groupId = Guid.CreateVersion7();

        var root = Path.Combine(Path.GetTempPath(), $"dnc-scan-{Guid.CreateVersion7():N}");
        var shared = Directory.CreateDirectory(root).FullName;
        var band = Directory.CreateDirectory(Path.Combine(shared, "Music", "Band")).FullName;

        try
        {
            await File.WriteAllBytesAsync(Path.Combine(band, "song.ogg"), [0x4F, 0x67, 0x67, 0x53]);

            var folder = new AdminSharedFolderDefinition
            {
                DisplayName = "music",
                SourcePath = shared,
                Grants = [new AdminSharedFolderGrant { GroupId = groupId }]
            };
            db.AdminSharedFolders.Add(folder);
            await db.SaveChangesAsync();

            var resolver = new Mock<IShareAccessMembershipResolver>();
            resolver
                .Setup(r => r.ResolveAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new ShareAccessMembership { GroupIds = [groupId] });

            var sourcesJson = System.Text.Json.JsonSerializer.Serialize(new[]
            {
                new
                {
                    sourceKind = "SharedMount",
                    sharedFolderId = folder.Id,
                    relativePath = "Music",
                    enabled = true,
                    displayName = "music"
                }
            });

            var service = CreateService(db, membershipResolver: resolver.Object);
            var response = await service.ScanMediaFolders(new ScanMediaFoldersRequest
            {
                UserId = userId.ToString(),
                MediaType = "music",
                SourcesJson = sourcesJson
            }, CreateContextWithAuthenticatedUser(userId));

            Assert.IsTrue(response.Success);
            Assert.AreEqual(1, response.TotalFound);

            var expectedId = VirtualMountedNodeRegistry.GetMountedNodeId(folder.Id, "Music/Band/song.ogg", isDirectory: false);
            Assert.AreEqual(expectedId.ToString(), response.Candidates[0].Id);
            Assert.AreEqual("Band", response.Candidates[0].SubFolderPath,
                "SubFolderPath stays relative to the source root");

            var persisted = await db.MountedNodeEntries
                .AsNoTracking()
                .Where(e => e.SharedFolderId == folder.Id)
                .ToListAsync();
            Assert.IsTrue(persisted.Any(e => e.Id == expectedId && !e.IsDirectory));
            Assert.IsTrue(persisted.Any(e => e.RelativePath == "Music/Band" && e.IsDirectory));
            Assert.IsTrue(persisted.Any(e => e.RelativePath == "Music" && e.IsDirectory),
                "the source root folder itself must be persisted");
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [TestMethod]
    public async Task CreateFolder_Nested_DoesNotDoubleParentInMaterializedPath()
    {
        using var db = CreateContext();
        var userId = Guid.CreateVersion7();
        var parent = new FileNode
        {
            Name = "parent",
            NodeType = FileNodeType.Folder,
            OwnerId = userId
        };
        parent.MaterializedPath = $"/{parent.Id}";
        db.FileNodes.Add(parent);
        await db.SaveChangesAsync();

        var service = CreateService(db);
        var response = await service.CreateFolder(new CreateFolderRequest
        {
            Name = "child",
            ParentId = parent.Id.ToString(),
            UserId = userId.ToString()
        }, CreateContextWithAuthenticatedUser(userId));

        Assert.IsTrue(response.Success);
        var child = await db.FileNodes.AsNoTracking().SingleAsync(n => n.Name == "child");
        Assert.AreEqual($"{parent.MaterializedPath}/{child.Id}", child.MaterializedPath,
            "the materialized path must not repeat the parent id");
    }

    [TestMethod]
    public async Task CreateFolder_WithFileService_DelegatesAndReturnsCreatedNode()
    {
        using var db = CreateContext();
        var userId = Guid.CreateVersion7();
        var node = new FileNode
        {
            Name = "delegated",
            NodeType = FileNodeType.Folder,
            OwnerId = userId
        };
        node.MaterializedPath = $"/{node.Id}";
        db.FileNodes.Add(node);
        await db.SaveChangesAsync();

        var fileService = new Mock<IFileService>();
        fileService
            .Setup(s => s.CreateFolderAsync(It.IsAny<CreateFolderDto>(), It.IsAny<CallerContext>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new FileNodeDto
            {
                Id = node.Id,
                Name = node.Name,
                NodeType = "Folder",
                OwnerId = userId
            });
        var service = CreateService(db, fileService: fileService.Object);

        var response = await service.CreateFolder(new CreateFolderRequest
        {
            Name = "delegated",
            UserId = userId.ToString()
        }, CreateContextWithAuthenticatedUser(userId));

        Assert.IsTrue(response.Success);
        Assert.AreEqual(node.Id.ToString(), response.Node.Id);
        fileService.Verify(
            s => s.CreateFolderAsync(
                It.Is<CreateFolderDto>(d => d.Name == "delegated"),
                It.IsAny<CallerContext>(),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [TestMethod]
    public async Task MoveNode_WithFileService_DelegatesAndRewritesDescendants()
    {
        using var db = CreateContext();
        var userId = Guid.CreateVersion7();
        var node = new FileNode
        {
            Name = "move-me.txt",
            NodeType = FileNodeType.File,
            OwnerId = userId
        };
        node.MaterializedPath = $"/{node.Id}";
        db.FileNodes.Add(node);
        await db.SaveChangesAsync();
        var targetParentId = Guid.CreateVersion7();

        var fileService = new Mock<IFileService>();
        fileService
            .Setup(s => s.MoveAsync(node.Id, It.IsAny<MoveNodeDto>(), It.IsAny<CallerContext>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new FileNodeDto { Id = node.Id, Name = node.Name, NodeType = "File", OwnerId = userId });
        var service = CreateService(db, fileService: fileService.Object);

        var response = await service.MoveNode(new MoveNodeRequest
        {
            NodeId = node.Id.ToString(),
            TargetParentId = targetParentId.ToString(),
            UserId = userId.ToString()
        }, CreateContextWithAuthenticatedUser(userId));

        Assert.IsTrue(response.Success);
        fileService.Verify(
            s => s.MoveAsync(
                node.Id,
                It.Is<MoveNodeDto>(d => d.TargetParentId == targetParentId),
                It.IsAny<CallerContext>(),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [TestMethod]
    public async Task RenameNode_WithFileService_DelegatesToService()
    {
        using var db = CreateContext();
        var userId = Guid.CreateVersion7();
        var node = new FileNode
        {
            Name = "before.txt",
            NodeType = FileNodeType.File,
            OwnerId = userId
        };
        node.MaterializedPath = $"/{node.Id}";
        db.FileNodes.Add(node);
        await db.SaveChangesAsync();

        var fileService = new Mock<IFileService>();
        fileService
            .Setup(s => s.RenameAsync(node.Id, It.IsAny<RenameNodeDto>(), It.IsAny<CallerContext>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new FileNodeDto { Id = node.Id, Name = "after.txt", NodeType = "File", OwnerId = userId });
        var service = CreateService(db, fileService: fileService.Object);

        var response = await service.RenameNode(new RenameNodeRequest
        {
            NodeId = node.Id.ToString(),
            NewName = "after.txt",
            UserId = userId.ToString()
        }, CreateContextWithAuthenticatedUser(userId));

        Assert.IsTrue(response.Success);
        fileService.Verify(
            s => s.RenameAsync(
                node.Id,
                It.Is<RenameNodeDto>(d => d.Name == "after.txt"),
                It.IsAny<CallerContext>(),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    private static ServerCallContext CreateContextWithAuthenticatedUser(Guid userId)
    {
        var identity = new ClaimsIdentity(
        [
            new Claim(ClaimTypes.NameIdentifier, userId.ToString())
        ],
        authenticationType: "TestAuth");

        var principal = new ClaimsPrincipal(identity);
        var httpContext = new DefaultHttpContext { User = principal };

        return new FakeServerCallContext(httpContext);
    }

    private sealed class FakeServerCallContext : ServerCallContext
    {
        private readonly Metadata _requestHeaders = new();
        private readonly Metadata _responseTrailers = new();
        private readonly Dictionary<object, object> _userState;
        private WriteOptions? _writeOptions;
        private Status _status;

        public FakeServerCallContext(HttpContext httpContext)
        {
            _userState = new Dictionary<object, object>
            {
                ["__HttpContext"] = httpContext,
                ["HttpContext"] = httpContext
            };
        }

        protected override string MethodCore => "/dotnetcloud.files.FilesService/Test";

        protected override string HostCore => "localhost";

        protected override string PeerCore => "ipv4:127.0.0.1:5000";

        protected override DateTime DeadlineCore => DateTime.UtcNow.AddMinutes(1);

        protected override Metadata RequestHeadersCore => _requestHeaders;

        protected override CancellationToken CancellationTokenCore => CancellationToken.None;

        protected override Metadata ResponseTrailersCore => _responseTrailers;

        protected override Status StatusCore
        {
            get => _status;
            set => _status = value;
        }

        protected override WriteOptions? WriteOptionsCore
        {
            get => _writeOptions;
            set => _writeOptions = value;
        }

        protected override AuthContext AuthContextCore =>
            new("insecure", new Dictionary<string, List<AuthProperty>>());

        protected override Task WriteResponseHeadersAsyncCore(Metadata responseHeaders)
        {
            foreach (var header in responseHeaders)
            {
                _responseTrailers.Add(header);
            }

            return Task.CompletedTask;
        }

        protected override ContextPropagationToken CreatePropagationTokenCore(ContextPropagationOptions? options)
        {
            throw new NotSupportedException();
        }

        protected override IDictionary<object, object> UserStateCore => _userState;
    }
}
