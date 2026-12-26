using DotNetCloud.Core.Capabilities;
using DotNetCloud.Core.Modules;
using DotNetCloud.Core.Server.Grpc.ModuleAccess;
using DotNetCloud.Core.Server.ModuleLoading;
using DotNetCloud.Core.Server.Services;
using DotNetCloud.Core.Server.Tests.Consent;
using DotNetCloud.Core.Services.ModuleApis;
using Grpc.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace DotNetCloud.Core.Server.Tests.Services;

/// <summary>
/// Tests for <see cref="ModuleFileAccessService"/>: the core brokers a module's file request to the
/// Files module, and both gates — the user's consent scope and the acting user's presence — decide
/// whether the Files module is called at all.
/// </summary>
[TestClass]
public class ModuleFileAccessServiceTests
{
    private const string ModuleId = "dotnetcloud.email";

    private static readonly Guid UserId = Guid.CreateVersion7();

    [TestMethod]
    public async Task ListAsync_WithoutFilesReadConsent_ThrowsConsentRequiredAndDoesNotCallFiles()
    {
        var files = new Mock<IFilesApiClient>(MockBehavior.Strict);
        var service = CreateService(files, grantedScopes: []);

        var ex = await Assert.ThrowsExactlyAsync<RpcException>(
            () => service.ListAsync(ModuleId, UserId, parentId: null, page: 1, pageSize: 50, scope: null, CancellationToken.None));

        Assert.AreEqual(StatusCode.PermissionDenied, ex.StatusCode);
        Assert.AreEqual("MODULE_CONSENT_REQUIRED", ex.Trailers.GetValue("error-code"));
        StringAssert.Contains(ex.Trailers.GetValue("consent-scopes"), "files:read");
        files.VerifyNoOtherCalls();
    }

    [TestMethod]
    public async Task ListAsync_WithoutActingUser_ThrowsUnauthenticated()
    {
        var files = new Mock<IFilesApiClient>(MockBehavior.Strict);
        var service = CreateService(files, grantedScopes: [ModuleScopes.FilesRead]);

        var ex = await Assert.ThrowsExactlyAsync<RpcException>(
            () => service.ListAsync(ModuleId, Guid.Empty, parentId: null, page: 1, pageSize: 50, scope: null, CancellationToken.None));

        Assert.AreEqual(StatusCode.Unauthenticated, ex.StatusCode);
        files.VerifyNoOtherCalls();
    }

    [TestMethod]
    public async Task ListAsync_WithConsent_ReturnsTheFilesModulesNodes()
    {
        var nodes = new[]
        {
            new FileNodeInfo { Id = Guid.CreateVersion7(), Name = "Report.pdf", NodeType = "File", Size = 42 },
        };

        var files = new Mock<IFilesApiClient>();
        files
            .Setup(client => client.ListChildrenAsync(UserId, null, 1, 50, FileListScopes.Own, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new FileListResult { Status = FilesAccessStatus.Success, Nodes = nodes, TotalCount = 1 });

        var service = CreateService(files, grantedScopes: [ModuleScopes.FilesRead]);

        var result = await service.ListAsync(ModuleId, UserId, parentId: null, page: 1, pageSize: 50, scope: null, CancellationToken.None);

        Assert.AreEqual(1, result.TotalCount);
        Assert.AreEqual("Report.pdf", result.Nodes[0].Name);
    }

    [TestMethod]
    public async Task ListAsync_FilesModuleUnavailable_ThrowsUnavailable()
    {
        var files = new Mock<IFilesApiClient>();
        files
            .Setup(client => client.ListChildrenAsync(It.IsAny<Guid>(), It.IsAny<Guid?>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new FileListResult { Status = FilesAccessStatus.Unavailable, ErrorMessage = "not running" });

        var service = CreateService(files, grantedScopes: [ModuleScopes.FilesRead]);

        var ex = await Assert.ThrowsExactlyAsync<RpcException>(
            () => service.ListAsync(ModuleId, UserId, parentId: null, page: 1, pageSize: 50, scope: null, CancellationToken.None));

        Assert.AreEqual(StatusCode.Unavailable, ex.StatusCode);
    }

    [TestMethod]
    public async Task ListAsync_SharedScope_ForwardsNormalizedScopeToFiles()
    {
        string? capturedScope = null;
        var files = new Mock<IFilesApiClient>();
        files
            .Setup(client => client.ListChildrenAsync(UserId, null, 1, 50, FileListScopes.Shared, It.IsAny<CancellationToken>()))
            .Callback<Guid, Guid?, int, int, string?, CancellationToken>((_, _, _, _, scope, _) => capturedScope = scope)
            .ReturnsAsync(new FileListResult { Status = FilesAccessStatus.Success, TotalCount = 0 });

        var service = CreateService(files, grantedScopes: [ModuleScopes.FilesRead]);

        await service.ListAsync(ModuleId, UserId, parentId: null, page: 1, pageSize: 50, scope: " Shared ", CancellationToken.None);

        Assert.AreEqual(FileListScopes.Shared, capturedScope);
    }

    [TestMethod]
    public async Task ListAsync_InvalidScope_ThrowsInvalidArgumentAndDoesNotCallFiles()
    {
        var files = new Mock<IFilesApiClient>(MockBehavior.Strict);
        var service = CreateService(files, grantedScopes: [ModuleScopes.FilesRead]);

        var ex = await Assert.ThrowsExactlyAsync<RpcException>(
            () => service.ListAsync(ModuleId, UserId, parentId: null, page: 1, pageSize: 50, scope: "everything", CancellationToken.None));

        Assert.AreEqual(StatusCode.InvalidArgument, ex.StatusCode);
        files.VerifyNoOtherCalls();
    }

    [TestMethod]
    public async Task OpenReadAsync_FileGone_ThrowsNotFound()
    {
        var files = new Mock<IFilesApiClient>();
        files
            .Setup(client => client.OpenReadAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new FileReadResult { Status = FilesAccessStatus.NotFound });

        var service = CreateService(files, grantedScopes: [ModuleScopes.FilesRead]);

        var ex = await Assert.ThrowsExactlyAsync<RpcException>(
            () => service.OpenReadAsync(ModuleId, UserId, Guid.CreateVersion7(), CancellationToken.None));

        Assert.AreEqual(StatusCode.NotFound, ex.StatusCode);
    }

    [TestMethod]
    public async Task SaveAsync_WithoutFilesWriteConsent_ThrowsConsentRequired()
    {
        var files = new Mock<IFilesApiClient>(MockBehavior.Strict);
        var service = CreateService(files, grantedScopes: [ModuleScopes.FilesRead]);

        await using var content = new MemoryStream([1, 2, 3]);

        var ex = await Assert.ThrowsExactlyAsync<RpcException>(
            () => service.SaveAsync(ModuleId, UserId, parentId: null, "notes.txt", "text/plain", content, CancellationToken.None));

        Assert.AreEqual(StatusCode.PermissionDenied, ex.StatusCode);
        StringAssert.Contains(ex.Trailers.GetValue("consent-scopes"), "files:write");
        files.VerifyNoOtherCalls();
    }

    [TestMethod]
    public async Task SaveAsync_ContentAboveUploadCap_ThrowsInvalidArgument()
    {
        var files = new Mock<IFilesApiClient>();
        files
            .Setup(client => client.UploadFileAsync(
                It.IsAny<Guid>(),
                It.IsAny<Guid?>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<Stream>(),
                It.IsAny<CancellationToken>()))
            .Returns<Guid, Guid?, string, string, Stream, CancellationToken>(async (_, _, _, _, stream, ct) =>
            {
                await stream.CopyToAsync(Stream.Null, ct);
                return new FileWriteResult
                {
                    Status = FilesAccessStatus.Success,
                    Node = new FileNodeInfo { Id = Guid.CreateVersion7(), Name = "big.bin", NodeType = "File" },
                };
            });

        var service = CreateService(files, grantedScopes: [ModuleScopes.FilesRead, ModuleScopes.FilesWrite]);
        await using var content = new ZeroStream(ModuleFileAccessService.MaxUploadBytes + 1);

        var ex = await Assert.ThrowsExactlyAsync<RpcException>(
            () => service.SaveAsync(
                ModuleId, UserId, null, "big.bin", "application/octet-stream", content, CancellationToken.None));

        Assert.AreEqual(StatusCode.InvalidArgument, ex.StatusCode);
    }

    /// <summary>Generates <c>length</c> zero bytes without allocating them.</summary>
    private sealed class ZeroStream : Stream
    {
        private long _remaining;

        public ZeroStream(long length) => _remaining = length;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            var read = (int)Math.Min(count, _remaining);
            Array.Clear(buffer, offset, read);
            _remaining -= read;
            return read;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            => Task.FromResult(Read(buffer, offset, count));

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var read = (int)Math.Min(buffer.Length, _remaining);
            buffer.Span[..read].Clear();
            _remaining -= read;
            return ValueTask.FromResult(read);
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    [TestMethod]
    public async Task SaveAsync_HostileFileName_IsReducedToOneSegment()
    {
        string? capturedName = null;

        var files = new Mock<IFilesApiClient>();
        files
            .Setup(client => client.UploadFileAsync(
                It.IsAny<Guid>(),
                It.IsAny<Guid?>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<Stream>(),
                It.IsAny<CancellationToken>()))
            .Callback<Guid, Guid?, string, string, Stream, CancellationToken>((_, _, name, _, _, _) => capturedName = name)
            .ReturnsAsync(new FileWriteResult
            {
                Status = FilesAccessStatus.Success,
                Node = new FileNodeInfo { Id = Guid.CreateVersion7(), Name = "passwd", NodeType = "File" },
            });

        var service = CreateService(files, grantedScopes: [ModuleScopes.FilesRead, ModuleScopes.FilesWrite]);

        await using var content = new MemoryStream([1]);
        await service.SaveAsync(ModuleId, UserId, null, "../../etc/passwd", "text/plain", content, CancellationToken.None);

        Assert.AreEqual("passwd", capturedName);
    }

    [TestMethod]
    public async Task SaveAsync_WithoutContentType_FallsBackToOctetStream()
    {
        string? capturedType = null;

        var files = new Mock<IFilesApiClient>();
        files
            .Setup(client => client.UploadFileAsync(
                It.IsAny<Guid>(),
                It.IsAny<Guid?>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<Stream>(),
                It.IsAny<CancellationToken>()))
            .Callback<Guid, Guid?, string, string, Stream, CancellationToken>((_, _, _, type, _, _) => capturedType = type)
            .ReturnsAsync(new FileWriteResult
            {
                Status = FilesAccessStatus.Success,
                Node = new FileNodeInfo { Id = Guid.CreateVersion7(), Name = "f.bin", NodeType = "File" },
            });

        var service = CreateService(files, grantedScopes: [ModuleScopes.FilesWrite]);

        await using var content = new MemoryStream([1]);
        await service.SaveAsync(ModuleId, UserId, null, "f.bin", "  ", content, CancellationToken.None);

        Assert.AreEqual("application/octet-stream", capturedType);
    }

    [TestMethod]
    public async Task DeleteAsync_WithoutFilesWriteConsent_ThrowsConsentRequiredAndDoesNotCallFiles()
    {
        var files = new Mock<IFilesApiClient>(MockBehavior.Strict);
        var service = CreateService(files, grantedScopes: [ModuleScopes.FilesRead]);

        var ex = await Assert.ThrowsExactlyAsync<RpcException>(
            () => service.DeleteAsync(ModuleId, UserId, Guid.CreateVersion7(), CancellationToken.None));

        Assert.AreEqual(StatusCode.PermissionDenied, ex.StatusCode);
        StringAssert.Contains(ex.Trailers.GetValue("consent-scopes"), "files:write");
        files.VerifyNoOtherCalls();
    }

    [TestMethod]
    public async Task DeleteAsync_NodeAlreadyGone_ReturnsNotFoundInsteadOfThrowing()
    {
        var files = new Mock<IFilesApiClient>();
        files
            .Setup(client => client.DeleteNodeAsync(UserId, It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new FileDeleteResult { Status = FilesAccessStatus.NotFound });

        var service = CreateService(files, grantedScopes: [ModuleScopes.FilesWrite]);

        var result = await service.DeleteAsync(ModuleId, UserId, Guid.CreateVersion7(), CancellationToken.None);

        Assert.AreEqual(FilesAccessStatus.NotFound, result.Status);
    }

    [TestMethod]
    public async Task DeleteAsync_WithConsent_DeletesTheNodeForTheActingUser()
    {
        var nodeId = Guid.CreateVersion7();

        var files = new Mock<IFilesApiClient>();
        files
            .Setup(client => client.DeleteNodeAsync(UserId, nodeId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new FileDeleteResult { Status = FilesAccessStatus.Success });

        var service = CreateService(files, grantedScopes: [ModuleScopes.FilesWrite]);

        var result = await service.DeleteAsync(ModuleId, UserId, nodeId, CancellationToken.None);

        Assert.AreEqual(FilesAccessStatus.Success, result.Status);
        files.Verify(client => client.DeleteNodeAsync(UserId, nodeId, It.IsAny<CancellationToken>()), Times.Once);
    }

    [TestMethod]
    public async Task CreateFolderAsync_HostileName_IsReducedToOneSegment()
    {
        string? capturedName = null;

        var files = new Mock<IFilesApiClient>();
        files
            .Setup(client => client.CreateFolderAsync(
                It.IsAny<Guid>(),
                It.IsAny<Guid?>(),
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()))
            .Callback<Guid, Guid?, string, CancellationToken>((_, _, name, _) => capturedName = name)
            .ReturnsAsync(new FileWriteResult
            {
                Status = FilesAccessStatus.Success,
                Node = new FileNodeInfo { Id = Guid.CreateVersion7(), Name = "Whiteboards", NodeType = "Folder" },
            });

        var service = CreateService(files, grantedScopes: [ModuleScopes.FilesWrite]);

        await service.CreateFolderAsync(ModuleId, UserId, null, "../../Whiteboards", CancellationToken.None);

        Assert.AreEqual("Whiteboards", capturedName);
    }

    [TestMethod]
    public async Task CreateFolderAsync_UnusableName_ThrowsInvalidArgumentAndDoesNotCallFiles()
    {
        var files = new Mock<IFilesApiClient>(MockBehavior.Strict);
        var service = CreateService(files, grantedScopes: [ModuleScopes.FilesWrite]);

        var ex = await Assert.ThrowsExactlyAsync<RpcException>(
            () => service.CreateFolderAsync(ModuleId, UserId, null, "..", CancellationToken.None));

        Assert.AreEqual(StatusCode.InvalidArgument, ex.StatusCode);
        files.VerifyNoOtherCalls();
    }

    [TestMethod]
    public async Task GetNodeInfoAsync_WithoutFilesReadConsent_ThrowsConsentRequired()
    {
        var files = new Mock<IFilesApiClient>(MockBehavior.Strict);
        var service = CreateService(files, grantedScopes: [ModuleScopes.FilesWrite]);

        var ex = await Assert.ThrowsExactlyAsync<RpcException>(
            () => service.GetNodeInfoAsync(ModuleId, UserId, Guid.CreateVersion7(), CancellationToken.None));

        Assert.AreEqual(StatusCode.PermissionDenied, ex.StatusCode);
        Assert.AreEqual("MODULE_CONSENT_REQUIRED", ex.Trailers.GetValue("error-code"));
        StringAssert.Contains(ex.Trailers.GetValue("consent-scopes"), "files:read");
        files.VerifyNoOtherCalls();
    }

    [TestMethod]
    public async Task GetNodeInfoAsync_NodeNotOwned_ReturnsNull()
    {
        var files = new Mock<IFilesApiClient>();
        files
            .Setup(client => client.GetNodeAsync(UserId, It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new FileNodeResult { Status = FilesAccessStatus.NotFound });

        var service = CreateService(files, grantedScopes: [ModuleScopes.FilesRead]);

        var result = await service.GetNodeInfoAsync(ModuleId, UserId, Guid.CreateVersion7(), CancellationToken.None);

        Assert.IsNull(result);
    }

    [TestMethod]
    public async Task GetNodeInfoAsync_OwnedFolder_ReturnsNode()
    {
        var folderId = Guid.CreateVersion7();
        var files = new Mock<IFilesApiClient>();
        files
            .Setup(client => client.GetNodeAsync(UserId, folderId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new FileNodeResult
            {
                Status = FilesAccessStatus.Success,
                Node = new FileNodeInfo { Id = folderId, Name = "Boards", NodeType = "Folder" },
            });

        var service = CreateService(files, grantedScopes: [ModuleScopes.FilesRead]);

        var result = await service.GetNodeInfoAsync(ModuleId, UserId, folderId, CancellationToken.None);

        Assert.IsNotNull(result);
        Assert.AreEqual("Folder", result!.NodeType);
        Assert.AreEqual("Boards", result.Name);
    }

    [TestMethod]
    public async Task CreateModuleFileAsync_UndeclaredMime_IsRejected()
    {
        var files = new Mock<IFilesApiClient>(MockBehavior.Strict);
        var service = CreateService(files, grantedScopes: [ModuleScopes.FilesRead, ModuleScopes.FilesWrite]);

        var ex = await Assert.ThrowsExactlyAsync<RpcException>(
            () => service.CreateModuleFileAsync(
                ModuleId,
                UserId,
                parentId: null,
                "board.pdf",
                "application/pdf",
                "board-1",
                CancellationToken.None));

        Assert.AreEqual(StatusCode.FailedPrecondition, ex.StatusCode);
        files.VerifyNoOtherCalls();
    }

    [TestMethod]
    public async Task CreateModuleFileAsync_DeclaredMime_CallsFilesModule()
    {
        var node = new FileNodeInfo
        {
            Id = Guid.CreateVersion7(),
            Name = "board.whiteboard.json",
            NodeType = "File",
            MimeType = "application/vnd.dotnetcloud.whiteboard+json",
        };
        var files = new Mock<IFilesApiClient>();
        files
            .Setup(client => client.CreateModuleFileAsync(
                UserId,
                null,
                "board.whiteboard.json",
                "application/vnd.dotnetcloud.whiteboard+json",
                ModuleId,
                "board-1",
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new FileWriteResult { Status = FilesAccessStatus.Success, Node = node });

        var service = CreateService(files, grantedScopes: [ModuleScopes.FilesWrite]);

        var result = await service.CreateModuleFileAsync(
            ModuleId,
            UserId,
            parentId: null,
            "board.whiteboard.json",
            "application/vnd.dotnetcloud.whiteboard+json",
            "board-1",
            CancellationToken.None);

        Assert.AreEqual(FilesAccessStatus.Success, result.Status);
        Assert.AreEqual(node.Id, result.Node!.Id);
    }

    [TestMethod]
    public async Task CreateModuleFileShareAsync_WithoutFilesWriteConsent_ThrowsConsentRequired()
    {
        var files = new Mock<IFilesApiClient>(MockBehavior.Strict);
        var service = CreateService(files, grantedScopes: [ModuleScopes.FilesRead]);

        var ex = await Assert.ThrowsExactlyAsync<RpcException>(
            () => service.CreateModuleFileShareAsync(
                ModuleId,
                UserId,
                Guid.CreateVersion7(),
                ModuleFileShareType.User,
                Guid.CreateVersion7(),
                ModuleFileSharePermission.Read,
                expiresAt: null,
                CancellationToken.None));

        Assert.AreEqual(StatusCode.PermissionDenied, ex.StatusCode);
        Assert.AreEqual("MODULE_CONSENT_REQUIRED", ex.Trailers.GetValue("error-code"));
        StringAssert.Contains(ex.Trailers.GetValue("consent-scopes"), "files:write");
        files.VerifyNoOtherCalls();
    }

    [TestMethod]
    public async Task CreateModuleFileShareAsync_NodeNotOwned_ThrowsNotFound()
    {
        var files = new Mock<IFilesApiClient>();
        files
            .Setup(client => client.CreateModuleFileShareAsync(
                UserId,
                It.IsAny<Guid>(),
                ModuleId,
                It.IsAny<ModuleFileShareType>(),
                It.IsAny<Guid>(),
                It.IsAny<ModuleFileSharePermission>(),
                It.IsAny<DateTimeOffset?>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new FileShareResult { Status = FilesAccessStatus.NotFound });

        var service = CreateService(files, grantedScopes: [ModuleScopes.FilesWrite]);

        var ex = await Assert.ThrowsExactlyAsync<RpcException>(
            () => service.CreateModuleFileShareAsync(
                ModuleId,
                UserId,
                Guid.CreateVersion7(),
                ModuleFileShareType.User,
                Guid.CreateVersion7(),
                ModuleFileSharePermission.Read,
                expiresAt: null,
                CancellationToken.None));

        Assert.AreEqual(StatusCode.NotFound, ex.StatusCode);
    }

    [TestMethod]
    public async Task CreateModuleFileShareAsync_WithConsent_ReturnsShare()
    {
        var nodeId = Guid.CreateVersion7();
        var targetId = Guid.CreateVersion7();
        var shareId = Guid.CreateVersion7();
        var files = new Mock<IFilesApiClient>();
        files
            .Setup(client => client.CreateModuleFileShareAsync(
                UserId,
                nodeId,
                ModuleId,
                ModuleFileShareType.Team,
                targetId,
                ModuleFileSharePermission.ReadWrite,
                null,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new FileShareResult
            {
                Status = FilesAccessStatus.Success,
                Share = new ModuleFileShareInfo
                {
                    ShareId = shareId,
                    NodeId = nodeId,
                    ShareType = ModuleFileShareType.Team,
                    SharedWithId = targetId,
                    Permission = ModuleFileSharePermission.ReadWrite,
                    CreatedAt = DateTimeOffset.UtcNow,
                },
            });

        var service = CreateService(files, grantedScopes: [ModuleScopes.FilesWrite]);

        var share = await service.CreateModuleFileShareAsync(
            ModuleId,
            UserId,
            nodeId,
            ModuleFileShareType.Team,
            targetId,
            ModuleFileSharePermission.ReadWrite,
            expiresAt: null,
            CancellationToken.None);

        Assert.AreEqual(shareId, share.ShareId);
        Assert.AreEqual(targetId, share.SharedWithId);
    }

    [TestMethod]
    public async Task DeleteModuleFileSharesAsync_NodeNotOwned_ReturnsZero()
    {
        var files = new Mock<IFilesApiClient>();
        files
            .Setup(client => client.DeleteModuleFileSharesAsync(
                UserId,
                It.IsAny<Guid>(),
                ModuleId,
                ModuleFileShareType.User,
                It.IsAny<Guid>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new FileShareDeleteResult { Status = FilesAccessStatus.NotFound });

        var service = CreateService(files, grantedScopes: [ModuleScopes.FilesWrite]);

        var removed = await service.DeleteModuleFileSharesAsync(
            ModuleId,
            UserId,
            Guid.CreateVersion7(),
            ModuleFileShareType.User,
            Guid.CreateVersion7(),
            CancellationToken.None);

        Assert.AreEqual(0, removed);
    }

    private static ModuleFileAccessService CreateService(
        Mock<IFilesApiClient> files,
        IReadOnlyList<string> grantedScopes)
    {
        var services = new ServiceCollection();
        services.AddScoped(_ => files.Object);
        var provider = services.BuildServiceProvider();

        var manifests = new ModuleManifestRegistry();
        manifests.Record(ModuleId, new ModuleManifestData
        {
            Id = ModuleId,
            Name = "Email",
            Version = "1.2.0",
            ManifestVersion = 2,
            UserConsentScopes = [ModuleScopes.FilesRead, ModuleScopes.FilesWrite],
            FileHandlers =
            [
                new DotNetCloud.Core.Server.ModuleLoading.ManifestFileHandler
                {
                    MimeType = "application/vnd.dotnetcloud.whiteboard+json",
                    Extensions = [".whiteboard.json"],
                    OpenPath = "boards/{externalId}",
                },
            ],
        });

        var policy = ConsentTestDoubles.Policy(
            manifests,
            new ConsentTestDoubles.GrantingConsentService(grantedScopes));

        return new ModuleFileAccessService(
            provider.GetRequiredService<IServiceScopeFactory>(),
            policy,
            manifests,
            NullLogger<ModuleFileAccessService>.Instance);
    }
}
