using System.Security.Claims;
using DotNetCloud.Core.Authorization;
using DotNetCloud.Core.Events;
using DotNetCloud.Modules.Files.Data;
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
        Microsoft.Extensions.Logging.ILogger<FilesGrpcService>? logger = null)
    {
        return new FilesGrpcService(db, new Mock<IEventBus>().Object, new Mock<IFileStorageEngine>().Object, Mock.Of<DotNetCloud.Core.Capabilities.IAuditLogger>(), logger ?? NullLogger<FilesGrpcService>.Instance, TestFileVersioningSettings.Default, downloadService: downloadService, trashService: trashService);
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
