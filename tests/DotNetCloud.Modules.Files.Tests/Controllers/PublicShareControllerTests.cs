using DotNetCloud.Core.Authorization;
using DotNetCloud.Modules.Files.DTOs;
using DotNetCloud.Modules.Files.Host.Controllers;
using DotNetCloud.Modules.Files.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Caching.Memory;
using Moq;

namespace DotNetCloud.Modules.Files.Tests.Controllers;

/// <summary>
/// Tests for the anonymous public-link download endpoint: which requests count against the
/// download limit, and what happens when the limit is reached.
/// </summary>
[TestClass]
public class PublicShareControllerTests
{
    private const string Token = "public-token";

    private static (PublicShareController Controller, Mock<IShareService> Shares) CreateController()
    {
        var share = new FileShareDto
        {
            Id = Guid.CreateVersion7(),
            FileNodeId = Guid.CreateVersion7(),
            ShareType = "PublicLink",
            Permission = "Read",
            NodeName = "public.txt"
        };

        var shares = new Mock<IShareService>();
        shares.Setup(s => s.ResolvePublicLinkAsync(Token, It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(share);

        var files = new Mock<IFileService>();
        files.Setup(f => f.GetNodeAsync(share.FileNodeId, It.IsAny<CallerContext>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new FileNodeDto
            {
                Id = share.FileNodeId,
                Name = "public.txt",
                NodeType = "File",
                MimeType = "text/plain"
            });

        var downloads = new Mock<IDownloadService>();
        downloads.Setup(d => d.DownloadCurrentAsync(share.FileNodeId, It.IsAny<CallerContext>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MemoryStream());

        var controller = new PublicShareController(
            shares.Object,
            files.Object,
            downloads.Object,
            new MemoryCache(new MemoryCacheOptions()))
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() }
        };

        return (controller, shares);
    }

    [TestMethod]
    public async Task DownloadAsync_WithoutRangeHeader_CountsOneDownload()
    {
        var (controller, shares) = CreateController();
        shares.Setup(s => s.TryIncrementDownloadCountAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        var result = await controller.DownloadAsync(Token, password: null);

        Assert.IsInstanceOfType(result, typeof(FileStreamResult));
        shares.Verify(s => s.TryIncrementDownloadCountAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [TestMethod]
    public async Task DownloadAsync_RangeStartingAtZero_CountsOneDownload()
    {
        var (controller, shares) = CreateController();
        controller.HttpContext.Request.Headers.Range = "bytes=0-1023";
        shares.Setup(s => s.TryIncrementDownloadCountAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        var result = await controller.DownloadAsync(Token, password: null);

        Assert.IsInstanceOfType(result, typeof(FileStreamResult));
        shares.Verify(s => s.TryIncrementDownloadCountAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [TestMethod]
    public async Task DownloadAsync_RangeWithoutCountedTransfer_CountsOneDownload()
    {
        // A forged Range header used to skip the counter entirely, so a one-download link was
        // unlimited. Without a server-issued transfer cookie the request must count.
        var (controller, shares) = CreateController();
        controller.HttpContext.Request.Headers.Range = "bytes=1024-2047";
        shares.Setup(s => s.TryIncrementDownloadCountAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        var result = await controller.DownloadAsync(Token, password: null);

        Assert.IsInstanceOfType(result, typeof(FileStreamResult));
        shares.Verify(s => s.TryIncrementDownloadCountAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [TestMethod]
    public async Task DownloadAsync_RangeContinuingCountedTransfer_DoesNotCountAgain()
    {
        var (controller, shares) = CreateController();
        shares.Setup(s => s.TryIncrementDownloadCountAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        // First request starts and counts the transfer, and receives a transfer cookie.
        await controller.DownloadAsync(Token, password: null);
        var setCookie = controller.HttpContext.Response.Headers.SetCookie.ToString();
        var cookiePair = setCookie.Split(';', 2)[0];
        Assert.IsFalse(string.IsNullOrWhiteSpace(cookiePair));

        // The continuation presents the cookie and a non-zero range, so it does not count again.
        controller.HttpContext.Request.Headers.Cookie = cookiePair;
        controller.HttpContext.Request.Headers.Range = "bytes=1024-2047";

        var result = await controller.DownloadAsync(Token, password: null);

        Assert.IsInstanceOfType(result, typeof(FileStreamResult));
        shares.Verify(s => s.TryIncrementDownloadCountAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [TestMethod]
    public async Task DownloadAsync_WhenLimitReached_ReturnsNotFound()
    {
        var (controller, shares) = CreateController();
        shares.Setup(s => s.TryIncrementDownloadCountAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);

        var result = await controller.DownloadAsync(Token, password: null);

        Assert.IsInstanceOfType(result, typeof(NotFoundObjectResult));
    }

    [TestMethod]
    public async Task DownloadWithPasswordAsync_WithPassword_PassesPasswordToResolveAndStreamsFile()
    {
        // The public-share page posts the password in the form body; the endpoint must accept it
        // and hand it to the share service (a silent binding break would 404 every protected link).
        var (controller, shares) = CreateController();
        shares.Setup(s => s.TryIncrementDownloadCountAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        var result = await controller.DownloadWithPasswordAsync(Token, password: "secret");

        Assert.IsInstanceOfType(result, typeof(FileStreamResult));
        shares.Verify(
            s => s.ResolvePublicLinkAsync(Token, "secret", It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [TestMethod]
    public async Task DownloadWithPasswordAsync_WhenShareCannotBeResolved_ReturnsNotFound()
    {
        var (controller, shares) = CreateController();
        shares.Setup(s => s.ResolvePublicLinkAsync(Token, "wrong", It.IsAny<CancellationToken>()))
            .ReturnsAsync((FileShareDto?)null);

        var result = await controller.DownloadWithPasswordAsync(Token, password: "wrong");

        Assert.IsInstanceOfType(result, typeof(NotFoundObjectResult));
    }
}
