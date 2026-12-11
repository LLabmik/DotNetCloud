using DotNetCloud.Core.Authorization;
using DotNetCloud.Core.Events;
using DotNetCloud.Modules.Files.Data;
using DotNetCloud.Modules.Files.Data.Services;
using DotNetCloud.Modules.Files.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using FileShare = DotNetCloud.Modules.Files.Models.FileShare;

namespace DotNetCloud.Modules.Files.Tests.Services;

/// <summary>
/// Regression tests for the public-link download counter. The old implementation counted every
/// HTTP request (including ranges and failed transfers) and updated the counter with a
/// read-then-write that lost concurrent increments.
/// </summary>
[TestClass]
public class PublicShareDownloadCountTests
{
    private static FilesDbContext CreateContext(string databaseName)
    {
        var options = new DbContextOptionsBuilder<FilesDbContext>()
            .UseInMemoryDatabase(databaseName)
            .Options;
        return new FilesDbContext(options);
    }

    private static ShareService CreateService(FilesDbContext db) =>
        new(db, Mock.Of<IEventBus>(), NullLogger<ShareService>.Instance, new PermissionService(db));

    private static async Task<FileShare> SeedShareAsync(FilesDbContext db, int downloadCount, int? maxDownloads = null, DateTime? expiresAt = null)
    {
        var node = new FileNode
        {
            Name = "public.txt",
            NodeType = FileNodeType.File,
            Size = 3,
            MimeType = "text/plain",
            OwnerId = Guid.CreateVersion7()
        };
        db.FileNodes.Add(node);

        var share = new FileShare
        {
            FileNodeId = node.Id,
            ShareType = ShareType.PublicLink,
            LinkToken = Guid.NewGuid().ToString("N"),
            DownloadCount = downloadCount,
            MaxDownloads = maxDownloads,
            ExpiresAt = expiresAt,
            CreatedByUserId = node.OwnerId
        };
        db.FileShares.Add(share);
        await db.SaveChangesAsync();
        return share;
    }

    [TestMethod]
    public async Task TryIncrementDownloadCountAsync_UnderLimit_IncrementsAndReturnsTrue()
    {
        using var db = CreateContext(nameof(TryIncrementDownloadCountAsync_UnderLimit_IncrementsAndReturnsTrue));
        var share = await SeedShareAsync(db, downloadCount: 1, maxDownloads: 5);

        var incremented = await CreateService(db).TryIncrementDownloadCountAsync(share.Id);

        Assert.IsTrue(incremented);
        Assert.AreEqual(2, (await db.FileShares.FindAsync(share.Id))!.DownloadCount);
    }

    [TestMethod]
    public async Task TryIncrementDownloadCountAsync_AtLimit_ReturnsFalseAndKeepsCount()
    {
        using var db = CreateContext(nameof(TryIncrementDownloadCountAsync_AtLimit_ReturnsFalseAndKeepsCount));
        var share = await SeedShareAsync(db, downloadCount: 3, maxDownloads: 3);

        var incremented = await CreateService(db).TryIncrementDownloadCountAsync(share.Id);

        Assert.IsFalse(incremented);
        Assert.AreEqual(3, (await db.FileShares.FindAsync(share.Id))!.DownloadCount);
    }

    [TestMethod]
    public async Task TryIncrementDownloadCountAsync_Expired_ReturnsFalseAndKeepsCount()
    {
        using var db = CreateContext(nameof(TryIncrementDownloadCountAsync_Expired_ReturnsFalseAndKeepsCount));
        var share = await SeedShareAsync(db, downloadCount: 0, expiresAt: DateTime.UtcNow.AddMinutes(-1));

        var incremented = await CreateService(db).TryIncrementDownloadCountAsync(share.Id);

        Assert.IsFalse(incremented);
        Assert.AreEqual(0, (await db.FileShares.FindAsync(share.Id))!.DownloadCount);
    }

    [TestMethod]
    public async Task TryIncrementDownloadCountAsync_TwoConcurrentDownloads_CountsBoth()
    {
        var databaseName = nameof(TryIncrementDownloadCountAsync_TwoConcurrentDownloads_CountsBoth);
        Guid shareId;

        using (var seedDb = CreateContext(databaseName))
        {
            shareId = (await SeedShareAsync(seedDb, downloadCount: 0, maxDownloads: 2)).Id;
        }

        using var firstDb = CreateContext(databaseName);
        using var secondDb = CreateContext(databaseName);

        var results = await Task.WhenAll(
            CreateService(firstDb).TryIncrementDownloadCountAsync(shareId),
            CreateService(secondDb).TryIncrementDownloadCountAsync(shareId));

        Assert.IsTrue(results[0] && results[1], "both downloads are under the limit and must be counted");

        using var verifyDb = CreateContext(databaseName);
        Assert.AreEqual(2, (await verifyDb.FileShares.FindAsync(shareId))!.DownloadCount,
            "two concurrent downloads must each be counted once");
    }
}
