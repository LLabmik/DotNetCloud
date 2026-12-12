using System.Security.Claims;
using DotNetCloud.Core.Capabilities;
using DotNetCloud.Modules.Files.Data;
using DotNetCloud.Modules.Files.Data.Services;
using DotNetCloud.Modules.Files.DTOs;
using DotNetCloud.Modules.Files.Host.Controllers;
using Microsoft.EntityFrameworkCore;
using DotNetCloud.Modules.Files.Options;
using DotNetCloud.Modules.Files.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;

namespace DotNetCloud.Modules.Files.Tests.Host;

/// <summary>
/// Security regression tests for the controller security audit fixes:
///   - WopiController.EndSessionAsync uses authenticated caller (not user-supplied userId)
///   - WopiController.GenerateTokenAsync uses authenticated caller
///   - TrashController actions use authenticated caller
///   - ShareController/MySharesController actions use authenticated caller
///   - Unauthenticated requests return 403 (via ExecuteAsync exception handler)
/// </summary>
[TestClass]
public class ControllerSecurityAuditTests
{
    #region WopiController: EndSession uses authenticated caller

    [TestMethod]
    public void EndSession_UsesAuthenticatedCallerId_NotSpoofable()
    {
        // The critical fix: EndSession previously accepted a userId query param,
        // allowing any authenticated user to terminate another user's editing session.
        // Now it derives the userId from the bearer token via GetAuthenticatedCaller().
        var authenticatedUserId = Guid.CreateVersion7();
        var fileId = Guid.CreateVersion7();
        var sessionTrackerMock = new Mock<IWopiSessionTracker>();
        var controller = CreateWopiController(sessionTrackerMock: sessionTrackerMock);
        SetAuthenticatedUser(controller, authenticatedUserId);

        var result = controller.EndSessionAsync(fileId);

        sessionTrackerMock.Verify(
            s => s.EndSession(fileId, authenticatedUserId),
            Times.Once,
            "EndSession must use the authenticated caller's ID from the bearer token");
        Assert.IsInstanceOfType<NoContentResult>(result);
    }

    [TestMethod]
    public void EndSession_Unauthenticated_Throws()
    {
        // EndSession is not wrapped in ExecuteAsync, so ForbiddenException propagates directly
        var controller = CreateWopiController();
        SetUnauthenticatedUser(controller);

        Assert.ThrowsExactly<DotNetCloud.Core.Errors.ForbiddenException>(
            () => controller.EndSessionAsync(Guid.CreateVersion7()));
    }

    #endregion

    #region WopiController: concurrent-session cap returns 503

    [TestMethod]
    public async Task CheckFileInfo_AtConcurrencyCapacity_Returns503()
    {
        // WopiSessionTracker.TryBeginSession returns false when the (file,user) cap is reached;
        // CheckFileInfo must translate that into 503 (the Collabora "server busy" signal).
        var fileId = Guid.CreateVersion7();
        var userId = Guid.CreateVersion7();

        var tokenMock = ValidToken(fileId, userId);
        var trackerMock = new Mock<IWopiSessionTracker>();
        trackerMock.Setup(t => t.TryBeginSession(fileId, userId)).Returns(false);

        var controller = CreateWopiController(sessionTrackerMock: trackerMock, tokenServiceMock: tokenMock);
        SetAnonymousRequestContext(controller);

        var result = await controller.CheckFileInfoAsync(fileId, "token");

        var statusResult = result as StatusCodeResult;
        Assert.IsNotNull(statusResult);
        Assert.AreEqual(503, statusResult!.StatusCode);
    }

    [TestMethod]
    public async Task CheckFileInfo_ProofValidationEnabled_NoProofHeaders_ReturnsUnauthorized()
    {
        // Proof validation used to return true when both headers were absent, so anyone who got
        // the access_token from the editor URL could read or overwrite the file with no signature.
        var fileId = Guid.CreateVersion7();
        var userId = Guid.CreateVersion7();
        var tokenMock = ValidToken(fileId, userId);

        var controller = CreateWopiController(
            tokenServiceMock: tokenMock,
            proofValidationEnabled: true);
        SetAnonymousRequestContext(controller);

        var result = await controller.CheckFileInfoAsync(fileId, "token");

        Assert.IsInstanceOfType<UnauthorizedResult>(result);
    }

    [TestMethod]
    public async Task CheckFileInfo_WithinCapacity_StartsSessionAndReturnsOk()
    {
        var fileId = Guid.CreateVersion7();
        var userId = Guid.CreateVersion7();

        var tokenMock = ValidToken(fileId, userId);
        var trackerMock = new Mock<IWopiSessionTracker>();
        trackerMock.Setup(t => t.TryBeginSession(fileId, userId)).Returns(true);

        var wopiMock = new Mock<IWopiService>();
        wopiMock.Setup(s => s.CheckFileInfoAsync(fileId, It.IsAny<DotNetCloud.Core.Authorization.CallerContext>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new WopiCheckFileInfoResponse
            {
                BaseFileName = "Test.docx",
                OwnerId = Guid.CreateVersion7().ToString(),
                Size = 10,
                Version = "1_1",
                LastModifiedTime = DateTime.UtcNow.ToString("O"),
            });

        var controller = CreateWopiController(sessionTrackerMock: trackerMock, wopiServiceMock: wopiMock, tokenServiceMock: tokenMock);
        SetAnonymousRequestContext(controller);

        var result = await controller.CheckFileInfoAsync(fileId, "token");

        Assert.IsInstanceOfType<OkObjectResult>(result);
        trackerMock.Verify(t => t.TryBeginSession(fileId, userId), Times.Once);
    }

    private static Mock<IWopiTokenService> ValidToken(Guid fileId, Guid userId)
    {
        var tokenMock = new Mock<IWopiTokenService>();
        tokenMock.Setup(t => t.ValidateToken(It.IsAny<string>(), fileId))
            .Returns(new WopiTokenContext
            {
                UserId = userId,
                FileId = fileId,
                CanWrite = true,
                ExpiresAt = DateTime.UtcNow.AddHours(1),
            });
        return tokenMock;
    }

    #endregion

    #region TrashController: all actions use authenticated caller

    [TestMethod]
    public async Task TrashList_UsesAuthenticatedCaller()
    {
        var userId = Guid.CreateVersion7();
        var trashMock = new Mock<ITrashService>();
        trashMock.Setup(t => t.ListTrashAsync(
            It.Is<DotNetCloud.Core.Authorization.CallerContext>(c => c.UserId == userId),
            It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);

        var controller = CreateTrashController(trashMock);
        SetAuthenticatedUser(controller, userId);

        var result = await controller.ListAsync();

        trashMock.Verify(
            t => t.ListTrashAsync(
                It.Is<DotNetCloud.Core.Authorization.CallerContext>(c => c.UserId == userId),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [TestMethod]
    public async Task TrashList_Unauthenticated_Returns403()
    {
        var controller = CreateTrashController();
        SetUnauthenticatedUser(controller);

        var result = await controller.ListAsync() as ObjectResult;

        Assert.IsNotNull(result);
        Assert.AreEqual(403, result.StatusCode);
    }

    [TestMethod]
    public async Task TrashGetSize_UsesAuthenticatedCaller()
    {
        var userId = Guid.CreateVersion7();
        var trashMock = new Mock<ITrashService>();
        trashMock.Setup(t => t.GetTrashSizeAsync(
            It.Is<DotNetCloud.Core.Authorization.CallerContext>(c => c.UserId == userId),
            It.IsAny<CancellationToken>()))
            .ReturnsAsync(0L);

        var controller = CreateTrashController(trashMock);
        SetAuthenticatedUser(controller, userId);

        await controller.GetSizeAsync();

        trashMock.Verify(
            t => t.GetTrashSizeAsync(
                It.Is<DotNetCloud.Core.Authorization.CallerContext>(c => c.UserId == userId),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [TestMethod]
    public async Task TrashRestore_UsesAuthenticatedCaller()
    {
        var userId = Guid.CreateVersion7();
        var nodeId = Guid.CreateVersion7();
        var trashMock = new Mock<ITrashService>();
        trashMock.Setup(t => t.RestoreAsync(
            nodeId,
            It.Is<DotNetCloud.Core.Authorization.CallerContext>(c => c.UserId == userId),
            It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DotNetCloud.Modules.Files.DTOs.FileNodeDto
            {
                Id = nodeId,
                Name = "restored.txt",
                NodeType = "file"
            });

        var controller = CreateTrashController(trashMock);
        SetAuthenticatedUser(controller, userId);

        await controller.RestoreAsync(nodeId);

        trashMock.Verify(
            t => t.RestoreAsync(
                nodeId,
                It.Is<DotNetCloud.Core.Authorization.CallerContext>(c => c.UserId == userId),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [TestMethod]
    public async Task TrashPurge_UsesAuthenticatedCaller()
    {
        var userId = Guid.CreateVersion7();
        var nodeId = Guid.CreateVersion7();
        var trashMock = new Mock<ITrashService>();

        var controller = CreateTrashController(trashMock);
        SetAuthenticatedUser(controller, userId);

        await controller.PurgeAsync(nodeId);

        trashMock.Verify(
            t => t.PermanentDeleteAsync(
                nodeId,
                It.Is<DotNetCloud.Core.Authorization.CallerContext>(c => c.UserId == userId),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [TestMethod]
    public async Task TrashEmpty_UsesAuthenticatedCaller()
    {
        var userId = Guid.CreateVersion7();
        var trashMock = new Mock<ITrashService>();

        var controller = CreateTrashController(trashMock);
        SetAuthenticatedUser(controller, userId);

        await controller.EmptyAsync();

        trashMock.Verify(
            t => t.EmptyTrashAsync(
                It.Is<DotNetCloud.Core.Authorization.CallerContext>(c => c.UserId == userId),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    #endregion

    #region ShareController: uses authenticated caller

    [TestMethod]
    public async Task ShareList_Unauthenticated_Returns403()
    {
        var controller = CreateShareController();
        SetUnauthenticatedUser(controller);

        var result = await controller.ListAsync(Guid.CreateVersion7()) as ObjectResult;

        Assert.IsNotNull(result);
        Assert.AreEqual(403, result.StatusCode);
    }

    #endregion

    #region MySharesController: uses authenticated caller

    [TestMethod]
    public async Task MyShares_Unauthenticated_Returns403()
    {
        var controller = CreateMySharesController();
        SetUnauthenticatedUser(controller);

        var result = await controller.GetAsync() as ObjectResult;

        Assert.IsNotNull(result);
        Assert.AreEqual(403, result.StatusCode);
    }

    [TestMethod]
    public async Task FilesMountedAccess_UsesAuthenticatedCaller()
    {
        var userId = Guid.CreateVersion7();
        var fileMock = new Mock<IFileService>();
        fileMock.Setup(service => service.ListMountedAccessAsync(
                It.Is<DotNetCloud.Core.Authorization.CallerContext>(caller => caller.UserId == userId),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);

        var controller = CreateFilesController(fileMock);
        SetAuthenticatedUser(controller, userId);

        await controller.ListMountedAccessAsync();

        fileMock.Verify(service => service.ListMountedAccessAsync(
                It.Is<DotNetCloud.Core.Authorization.CallerContext>(caller => caller.UserId == userId),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [TestMethod]
    public async Task FilesMountedAccess_Unauthenticated_Returns403()
    {
        var controller = CreateFilesController();
        SetUnauthenticatedUser(controller);

        var result = await controller.ListMountedAccessAsync() as ObjectResult;

        Assert.IsNotNull(result);
        Assert.AreEqual(403, result.StatusCode);
    }

    [TestMethod]
    public async Task AdminSharedFoldersList_UsesAuthenticatedCaller()
    {
        var userId = Guid.CreateVersion7();
        var serviceMock = new Mock<IAdminSharedFolderService>();
        serviceMock.Setup(service => service.GetSharedFoldersAsync(
                It.Is<DotNetCloud.Core.Authorization.CallerContext>(caller => caller.UserId == userId),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);

        var controller = CreateAdminSharedFoldersController(serviceMock);
        SetAuthenticatedUser(controller, userId);

        await controller.ListAsync();

        serviceMock.Verify(service => service.GetSharedFoldersAsync(
                It.Is<DotNetCloud.Core.Authorization.CallerContext>(caller => caller.UserId == userId),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [TestMethod]
    public async Task AdminSharedFoldersList_Unauthenticated_Returns403()
    {
        var controller = CreateAdminSharedFoldersController();
        SetUnauthenticatedUser(controller);

        var result = await controller.ListAsync() as ObjectResult;

        Assert.IsNotNull(result);
        Assert.AreEqual(403, result.StatusCode);
    }

    [TestMethod]
    public async Task AdminSharedFoldersBrowse_UsesAuthenticatedCaller()
    {
        var userId = Guid.CreateVersion7();
        var serviceMock = new Mock<IAdminSharedFolderService>();
        serviceMock.Setup(service => service.BrowseDirectoriesAsync(
                It.Is<string?>(path => path == "design-assets"),
                It.Is<DotNetCloud.Core.Authorization.CallerContext>(caller => caller.UserId == userId),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DotNetCloud.Modules.Files.DTOs.AdminSharedFolderDirectoryBrowseDto
            {
                RootPath = "/mnt/shared",
                CurrentPath = "/mnt/shared/design-assets",
                RelativePath = "design-assets",
                Directories = [],
            });

        var controller = CreateAdminSharedFoldersController(serviceMock);
        SetAuthenticatedUser(controller, userId);

        await controller.BrowseAsync("design-assets");

        serviceMock.Verify(service => service.BrowseDirectoriesAsync(
                It.Is<string?>(path => path == "design-assets"),
                It.Is<DotNetCloud.Core.Authorization.CallerContext>(caller => caller.UserId == userId),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    #endregion

    #region Helpers

    private static WopiController CreateWopiController(
        Mock<IWopiSessionTracker>? sessionTrackerMock = null,
        Mock<IWopiService>? wopiServiceMock = null,
        Mock<IWopiTokenService>? tokenServiceMock = null,
        bool proofValidationEnabled = false)
    {
        return new WopiController(
            wopiServiceMock?.Object ?? Mock.Of<IWopiService>(),
            tokenServiceMock?.Object ?? Mock.Of<IWopiTokenService>(),
            Mock.Of<ICollaboraDiscoveryService>(),
            Mock.Of<IWopiProofKeyValidator>(),
            sessionTrackerMock?.Object ?? Mock.Of<IWopiSessionTracker>(),
            // Most tests exercise token/session behaviour, not proof-key signatures. Proof
            // validation is on by default and now correctly rejects requests without the headers.
            TestCollaboraSettings.From(Microsoft.Extensions.Options.Options.Create(
                new CollaboraOptions { EnableProofKeyValidation = proofValidationEnabled })),
            NullLogger<WopiController>.Instance);
    }

    private static TrashController CreateTrashController(Mock<ITrashService>? trashMock = null)
    {
        return new TrashController(trashMock?.Object ?? Mock.Of<ITrashService>());
    }

    private static ShareController CreateShareController(Mock<IShareService>? shareMock = null)
    {
        return new ShareController(shareMock?.Object ?? Mock.Of<IShareService>());
    }

    private static MySharesController CreateMySharesController(Mock<IShareService>? shareMock = null)
    {
        return new MySharesController(shareMock?.Object ?? Mock.Of<IShareService>());
    }

    private static FilesController CreateFilesController(Mock<IFileService>? fileMock = null)
    {
        return new FilesController(
            fileMock?.Object ?? Mock.Of<IFileService>(),
            Mock.Of<IChunkedUploadService>(),
            Mock.Of<IDownloadService>(),
            Mock.Of<IVersionService>(),
            Mock.Of<IShareService>(),
            Mock.Of<IThumbnailService>(),
            Mock.Of<IMediaCaptureTimeService>(),
            Enumerable.Empty<IMediaMetadataExtractor>(),
            NullLogger<FilesController>.Instance,
            Microsoft.Extensions.Options.Options.Create(new FileSystemOptions()),
            Microsoft.Extensions.Options.Options.Create(new FileUploadOptions()));
    }

    private static AdminSharedFoldersController CreateAdminSharedFoldersController(Mock<IAdminSharedFolderService>? serviceMock = null)
    {
        var dbOptions = new DbContextOptionsBuilder<FilesDbContext>()
            .UseInMemoryDatabase($"test-{Guid.NewGuid()}")
            .Options;
        return new AdminSharedFoldersController(
            serviceMock?.Object ?? Mock.Of<IAdminSharedFolderService>(),
            new FilesDbContext(dbOptions));
    }

    private static void SetAuthenticatedUser(ControllerBase controller, Guid userId)
    {
        var identity = new ClaimsIdentity(
        [
            new Claim(ClaimTypes.NameIdentifier, userId.ToString()),
        ], authenticationType: "TestAuth");

        var services = new ServiceCollection();
        services.AddSingleton<ILoggerFactory>(NullLoggerFactory.Instance);

        controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(identity),
                RequestServices = services.BuildServiceProvider()
            }
        };
    }

    private static void SetUnauthenticatedUser(ControllerBase controller)
    {
        var services = new ServiceCollection();
        services.AddSingleton<ILoggerFactory>(NullLoggerFactory.Instance);

        controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext
            {
                RequestServices = services.BuildServiceProvider()
            }
        };
    }

    /// <summary>Sets a minimal anonymous HTTP context — WOPI endpoints authenticate via the access_token query parameter.</summary>
    private static void SetAnonymousRequestContext(ControllerBase controller)
    {
        var services = new ServiceCollection();
        services.AddSingleton<ILoggerFactory>(NullLoggerFactory.Instance);

        controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext
            {
                RequestServices = services.BuildServiceProvider()
            }
        };
    }

    #endregion
}
