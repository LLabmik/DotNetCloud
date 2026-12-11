using DotNetCloud.Core.Authorization;
using DotNetCloud.Modules.Files.DTOs;
using DotNetCloud.Modules.Files.Host.Controllers;
using DotNetCloud.Modules.Files.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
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

        var controller = new PublicShareController(shares.Object, files.Object, downloads.Object)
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
    public async Task DownloadAsync_RangeContinuingTransfer_DoesNotCountAgain()
    {
        var (controller, shares) = CreateController();
        controller.HttpContext.Request.Headers.Range = "bytes=1024-2047";

        var result = await controller.DownloadAsync(Token, password: null);

        Assert.IsInstanceOfType(result, typeof(FileStreamResult));
        shares.Verify(s => s.TryIncrementDownloadCountAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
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
}
