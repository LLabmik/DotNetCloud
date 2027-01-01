using DotNetCloud.Core.Authorization;
using DotNetCloud.Core.Events;
using DotNetCloud.Modules.Files.Data;
using DotNetCloud.Modules.Files.Data.Services;
using DotNetCloud.Modules.Files.Models;
using DotNetCloud.Modules.Files.Options;
using DotNetCloud.Modules.Files.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using FilesFileShare = DotNetCloud.Modules.Files.Models.FileShare;

namespace DotNetCloud.Modules.Files.Tests.Services;

/// <summary>
/// Covers <see cref="FileService.ListVisibleAsync"/> and the permission-based visibility rules used
/// by the module-facing <c>IFileDirectory</c> path: owner, user/team/group shares, folder
/// inheritance and expiry.
/// </summary>
[TestClass]
public class FileVisibilityTests
{
    private static FilesDbContext CreateContext() =>
        new(new DbContextOptionsBuilder<FilesDbContext>()
            .UseInMemoryDatabase(Guid.CreateVersion7().ToString())
            .Options);

    private static FileService CreateService(
        FilesDbContext db,
        IShareAccessMembershipResolver? membershipResolver = null) =>
        new(
            db,
            Mock.Of<IEventBus>(),
            NullLogger<FileService>.Instance,
            new PermissionService(db, membershipResolver),
            new DeviceContext(),
            Mock.Of<IQuotaService>(),
            Microsoft.Extensions.Options.Options.Create(new FileSystemOptions()),
            Mock.Of<ISyncChangeNotifier>(),
            membershipResolver);

    private static CallerContext UserCaller(Guid userId) =>
        new(userId, Array.Empty<string>(), CallerType.User);

    private static async Task<FileNode> AddNodeAsync(
        FilesDbContext db,
        Guid ownerId,
        string name,
        FileNodeType nodeType = FileNodeType.File,
        FileNode? parent = null)
    {
        var node = new FileNode
        {
            Name = name,
            NodeType = nodeType,
            OwnerId = ownerId,
            ParentId = parent?.Id
        };
        node.MaterializedPath = parent is null
            ? $"/{node.Id}"
            : $"{parent.MaterializedPath}/{node.Id}";
        db.FileNodes.Add(node);
        await db.SaveChangesAsync();
        return node;
    }

    private static FilesFileShare Share(
        FileNode node,
        Guid ownerId,
        ShareType type,
        Guid? userId = null,
        Guid? teamId = null,
        Guid? groupId = null,
        DateTime? expiresAt = null) => new()
    {
        FileNodeId = node.Id,
        ShareType = type,
        SharedWithUserId = userId,
        SharedWithTeamId = teamId,
        SharedWithGroupId = groupId,
        Permission = SharePermission.Read,
        ExpiresAt = expiresAt,
        CreatedByUserId = ownerId
    };

    [TestMethod]
    public async Task ListVisibleAsync_OwnScope_ReturnsOnlyOwnRootNodes()
    {
        using var db = CreateContext();
        var ownerId = Guid.CreateVersion7();
        var otherId = Guid.CreateVersion7();
        var own = await AddNodeAsync(db, ownerId, "own.txt");
        var shared = await AddNodeAsync(db, otherId, "shared.txt");
        db.FileShares.Add(Share(shared, otherId, ShareType.User, userId: ownerId));
        await db.SaveChangesAsync();

        var page = await CreateService(db).ListVisibleAsync(
            UserCaller(ownerId), null, "own", 1, 100);

        Assert.AreEqual(1, page.TotalCount);
        Assert.AreEqual(own.Id, page.Items.Single().Id);
    }

    [TestMethod]
    public async Task ListVisibleAsync_SharedScope_WithOwnFolder_IsRejected()
    {
        using var db = CreateContext();
        var ownerId = Guid.CreateVersion7();
        var folder = await AddNodeAsync(db, ownerId, "own-folder", FileNodeType.Folder);
        await AddNodeAsync(db, ownerId, "child.txt", FileNodeType.File, folder);

        await Assert.ThrowsExactlyAsync<DotNetCloud.Core.Errors.ValidationException>(() =>
            CreateService(db).ListVisibleAsync(UserCaller(ownerId), folder.Id, "shared", 1, 100));
    }

    [TestMethod]
    public async Task ListVisibleAsync_VisibleScope_WithOwnFolder_ReturnsChildren()
    {
        using var db = CreateContext();
        var ownerId = Guid.CreateVersion7();
        var folder = await AddNodeAsync(db, ownerId, "own-folder", FileNodeType.Folder);
        var child = await AddNodeAsync(db, ownerId, "child.txt", FileNodeType.File, folder);

        var page = await CreateService(db).ListVisibleAsync(UserCaller(ownerId), folder.Id, "visible", 1, 100);

        Assert.AreEqual(1, page.TotalCount);
        Assert.AreEqual(child.Id, page.Items.Single().Id);
    }

    [TestMethod]
    public async Task ListVisibleAsync_SharedScope_DirectUserShare_IsVisibleToShareeOnly()
    {
        using var db = CreateContext();
        var ownerId = Guid.CreateVersion7();
        var shareeId = Guid.CreateVersion7();
        var thirdId = Guid.CreateVersion7();
        var file = await AddNodeAsync(db, ownerId, "report.pdf");
        db.FileShares.Add(Share(file, ownerId, ShareType.User, userId: shareeId));
        await db.SaveChangesAsync();

        var service = CreateService(db);

        var shareePage = await service.ListVisibleAsync(
            UserCaller(shareeId), null, "shared", 1, 100);
        var thirdPage = await service.ListVisibleAsync(
            UserCaller(thirdId), null, "shared", 1, 100);

        Assert.AreEqual(1, shareePage.TotalCount);
        Assert.AreEqual(file.Id, shareePage.Items.Single().Id);
        Assert.AreEqual(0, thirdPage.TotalCount);
    }

    [TestMethod]
    public async Task ListVisibleAsync_SharedScope_TeamShare_IsVisibleToTeamMemberOnly()
    {
        using var db = CreateContext();
        var ownerId = Guid.CreateVersion7();
        var memberId = Guid.CreateVersion7();
        var outsiderId = Guid.CreateVersion7();
        var teamId = Guid.CreateVersion7();
        var file = await AddNodeAsync(db, ownerId, "team.txt");
        db.FileShares.Add(Share(file, ownerId, ShareType.Team, teamId: teamId));
        await db.SaveChangesAsync();

        var resolver = new Mock<IShareAccessMembershipResolver>();
        resolver.Setup(r => r.ResolveAsync(memberId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ShareAccessMembership { TeamIds = [teamId] });
        resolver.Setup(r => r.ResolveAsync(outsiderId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(ShareAccessMembership.Empty);
        var service = CreateService(db, resolver.Object);

        var memberPage = await service.ListVisibleAsync(
            UserCaller(memberId), null, "shared", 1, 100);
        var outsiderPage = await service.ListVisibleAsync(
            UserCaller(outsiderId), null, "shared", 1, 100);

        Assert.AreEqual(1, memberPage.TotalCount);
        Assert.AreEqual(0, outsiderPage.TotalCount);
    }

    [TestMethod]
    public async Task ListVisibleAsync_SharedScope_GroupShare_IsVisibleToGroupMemberOnly()
    {
        using var db = CreateContext();
        var ownerId = Guid.CreateVersion7();
        var memberId = Guid.CreateVersion7();
        var outsiderId = Guid.CreateVersion7();
        var groupId = Guid.CreateVersion7();
        var file = await AddNodeAsync(db, ownerId, "group.txt");
        db.FileShares.Add(Share(file, ownerId, ShareType.Group, groupId: groupId));
        await db.SaveChangesAsync();

        var resolver = new Mock<IShareAccessMembershipResolver>();
        resolver.Setup(r => r.ResolveAsync(memberId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ShareAccessMembership { GroupIds = [groupId] });
        resolver.Setup(r => r.ResolveAsync(outsiderId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(ShareAccessMembership.Empty);
        var service = CreateService(db, resolver.Object);

        var memberPage = await service.ListVisibleAsync(
            UserCaller(memberId), null, "shared", 1, 100);
        var outsiderPage = await service.ListVisibleAsync(
            UserCaller(outsiderId), null, "shared", 1, 100);

        Assert.AreEqual(1, memberPage.TotalCount);
        Assert.AreEqual(0, outsiderPage.TotalCount);
    }

    [TestMethod]
    public async Task ListVisibleAsync_SharedScope_ExpiredShare_IsHidden()
    {
        using var db = CreateContext();
        var ownerId = Guid.CreateVersion7();
        var shareeId = Guid.CreateVersion7();
        var file = await AddNodeAsync(db, ownerId, "expired.txt");
        db.FileShares.Add(Share(file, ownerId, ShareType.User, userId: shareeId,
            expiresAt: DateTime.UtcNow.AddMinutes(-1)));
        await db.SaveChangesAsync();

        var page = await CreateService(db).ListVisibleAsync(
            UserCaller(shareeId), null, "shared", 1, 100);

        Assert.AreEqual(0, page.TotalCount);
    }

    [TestMethod]
    public async Task ListVisibleAsync_SharedScope_FolderShare_ListsSharedRootAndItsChildren()
    {
        using var db = CreateContext();
        var ownerId = Guid.CreateVersion7();
        var shareeId = Guid.CreateVersion7();
        var folder = await AddNodeAsync(db, ownerId, "Shared Folder", FileNodeType.Folder);
        var child = await AddNodeAsync(db, ownerId, "inside.txt", FileNodeType.File, folder);
        db.FileShares.Add(Share(folder, ownerId, ShareType.User, userId: shareeId));
        await db.SaveChangesAsync();

        var service = CreateService(db);

        var roots = await service.ListVisibleAsync(
            UserCaller(shareeId), null, "shared", 1, 100);
        var children = await service.ListVisibleAsync(
            UserCaller(shareeId), folder.Id, "shared", 1, 100);

        Assert.AreEqual(1, roots.TotalCount);
        Assert.AreEqual(folder.Id, roots.Items.Single().Id);
        Assert.AreEqual(1, children.TotalCount);
        Assert.AreEqual(child.Id, children.Items.Single().Id);
    }

    [TestMethod]
    public async Task ListVisibleAsync_VisibleScope_CombinesOwnAndSharedRoots()
    {
        using var db = CreateContext();
        var ownerId = Guid.CreateVersion7();
        var otherId = Guid.CreateVersion7();
        var own = await AddNodeAsync(db, ownerId, "mine.txt");
        var shared = await AddNodeAsync(db, otherId, "theirs.txt");
        db.FileShares.Add(Share(shared, otherId, ShareType.User, userId: ownerId));
        await db.SaveChangesAsync();

        var page = await CreateService(db).ListVisibleAsync(
            UserCaller(ownerId), null, "visible", 1, 100);

        CollectionAssert.AreEquivalent(
            new[] { own.Id, shared.Id },
            page.Items.Select(item => item.Id).ToArray());
    }

    [TestMethod]
    public async Task ListVisibleAsync_InvalidScope_ThrowsValidationException()
    {
        using var db = CreateContext();

        await Assert.ThrowsExactlyAsync<DotNetCloud.Core.Errors.ValidationException>(
            () => CreateService(db).ListVisibleAsync(
                UserCaller(Guid.CreateVersion7()), null, "everything", 1, 100));
    }
}
