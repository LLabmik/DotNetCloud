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
using FilesFileShare = DotNetCloud.Modules.Files.Models.FileShare;

namespace DotNetCloud.Modules.Files.Tests.Services;

[TestClass]
public class FileServiceTests
{
    private static FilesDbContext CreateContext(string? name = null)
    {
        var options = new DbContextOptionsBuilder<FilesDbContext>()
            .UseInMemoryDatabase(name ?? Guid.CreateVersion7().ToString())
            .Options;
        return new FilesDbContext(options);
    }

    private static FileService CreateService(FilesDbContext db, IQuotaService? quotaService = null, FileSystemOptions? fileSystemOptions = null, IShareAccessMembershipResolver? shareAccessMembershipResolver = null, ILogger<FileService>? logger = null) =>
        new(db, Mock.Of<IEventBus>(), logger ?? NullLoggerFactory.Instance.CreateLogger<FileService>(), new PermissionService(db), new DeviceContext(), quotaService ?? Mock.Of<IQuotaService>(),
            Microsoft.Extensions.Options.Options.Create(fileSystemOptions ?? new FileSystemOptions()),
            Mock.Of<ISyncChangeNotifier>(),
            shareAccessMembershipResolver);

    private static CallerContext UserCaller(Guid userId) => new(userId, Array.Empty<string>(), CallerType.User);

    private static async Task<(FileService Service, Guid AdminFolderId, Guid MountedFileId)> CreateMountedAdminFolderScenarioAsync(
        FilesDbContext db,
        Guid callerUserId,
        string tempPath)
    {
        var ownerId = Guid.CreateVersion7();
        var groupId = Guid.CreateVersion7();

        Directory.CreateDirectory(tempPath);
        await File.WriteAllTextAsync(Path.Combine(tempPath, "readme.txt"), "mounted-content");

        db.AdminSharedFolders.Add(new AdminSharedFolderDefinition
        {
            DisplayName = "Read Only Share",
            SourcePath = tempPath,
            CreatedByUserId = ownerId,
            Grants = [new AdminSharedFolderGrant { GroupId = groupId }],
        });
        await db.SaveChangesAsync();

        var membershipResolverMock = new Mock<IShareAccessMembershipResolver>();
        membershipResolverMock
            .Setup(resolver => resolver.ResolveAsync(callerUserId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ShareAccessMembership { GroupIds = [groupId] });

        var service = CreateService(db, shareAccessMembershipResolver: membershipResolverMock.Object);
        var dotNetCloudRoot = (await service.ListRootAsync(UserCaller(callerUserId))).First(node => node.Name == "_DotNetCloud");
        var adminFolder = (await service.ListChildrenAsync(dotNetCloudRoot.Id, UserCaller(callerUserId))).First(node => node.Name == "Read Only Share");
        var mountedFile = (await service.ListChildrenAsync(adminFolder.Id, UserCaller(callerUserId))).First(node => node.Name == "readme.txt");

        return (service, adminFolder.Id, mountedFile.Id);
    }

    [TestMethod]
    public async Task CreateModuleFileAsync_CreatesNodeAndLogsWithoutAccountId()
    {
        using var db = CreateContext();
        var userId = Guid.CreateVersion7();
        var logger = new CapturingLogger<FileService>();
        var service = CreateService(db, logger: logger);

        await service.CreateModuleFileAsync(
            new CreateModuleFileDto
            {
                Name = "board.whiteboard.json",
                MimeType = "application/vnd.dotnetcloud.whiteboard+json",
                ModuleId = "net.llabmik.whiteboard",
                ExternalId = "board-1",
            },
            UserCaller(userId));

        Assert.IsTrue(logger.Messages.Any(m => m.Contains("Module file node", StringComparison.Ordinal)));
        Assert.IsFalse(
            logger.Messages.Any(m => m.Contains(userId.ToString(), StringComparison.OrdinalIgnoreCase)),
            "the account id must not be written to the log");
    }

    [TestMethod]
    public async Task CreateModuleFileAsync_SharedFolderRetry_ReturnsExistingNode()
    {
        using var db = CreateContext();
        var ownerId = Guid.CreateVersion7();
        var collaboratorId = Guid.CreateVersion7();

        var folder = new FileNode
        {
            Name = "Shared",
            NodeType = FileNodeType.Folder,
            OwnerId = ownerId,
            Depth = 0,
        };
        folder.MaterializedPath = $"/{folder.Id}";
        db.FileNodes.Add(folder);
        db.FileShares.Add(new FilesFileShare
        {
            FileNodeId = folder.Id,
            ShareType = ShareType.User,
            Permission = SharePermission.ReadWrite,
            CreatedByUserId = ownerId,
            SharedWithUserId = collaboratorId,
        });
        await db.SaveChangesAsync();

        var service = CreateService(db);
        var dto = new CreateModuleFileDto
        {
            ParentId = folder.Id,
            Name = "board.whiteboard.json",
            MimeType = "application/vnd.dotnetcloud.whiteboard+json",
            ModuleId = "net.llabmik.whiteboard",
            ExternalId = "board-1",
        };

        var first = await service.CreateModuleFileAsync(dto, UserCaller(collaboratorId));
        var second = await service.CreateModuleFileAsync(dto, UserCaller(collaboratorId));

        Assert.AreEqual(first.Id, second.Id, "a retry in a shared folder must return the stable node");
        Assert.AreEqual(ownerId, first.OwnerId, "the node belongs to the shared folder's owner");
        Assert.AreEqual(1, await db.FileNodes.CountAsync(n => n.ExternalId == "board-1"));
    }

    [TestMethod]
    public async Task CreateModuleFileAsync_SameExternalIdDifferentOwner_CreatesSeparateNodes()
    {
        using var db = CreateContext();
        var ownerA = Guid.CreateVersion7();
        var ownerB = Guid.CreateVersion7();
        var service = CreateService(db);

        var first = await CreateModuleNodeAsync(service, ownerA);
        var second = await CreateModuleNodeAsync(service, ownerB);

        Assert.AreNotEqual(first.Id, second.Id);
        Assert.AreEqual(ownerA, first.OwnerId);
        Assert.AreEqual(ownerB, second.OwnerId);
    }

    [TestMethod]
    public async Task CreateFolderAsync_AtRoot_CreatesSuccessfully()
    {
        using var db = CreateContext();
        var userId = Guid.CreateVersion7();
        var service = CreateService(db);

        var result = await service.CreateFolderAsync(
            new CreateFolderDto { Name = "MyFolder" },
            UserCaller(userId));

        Assert.AreEqual("MyFolder", result.Name);
        Assert.AreEqual("Folder", result.NodeType);
        Assert.IsNull(result.ParentId);
        Assert.AreEqual(userId, result.OwnerId);
    }

    [TestMethod]
    public async Task CreateFolderAsync_UnderParent_SetsPathAndDepth()
    {
        using var db = CreateContext();
        var userId = Guid.CreateVersion7();
        var parent = new FileNode
        {
            Name = "Parent",
            NodeType = FileNodeType.Folder,
            OwnerId = userId,
            MaterializedPath = "/parent-id",
            Depth = 0
        };
        parent.MaterializedPath = $"/{parent.Id}";
        db.FileNodes.Add(parent);
        await db.SaveChangesAsync();

        var service = CreateService(db);
        var result = await service.CreateFolderAsync(
            new CreateFolderDto { Name = "Child", ParentId = parent.Id },
            UserCaller(userId));

        Assert.AreEqual(parent.Id, result.ParentId);
        Assert.AreEqual("Child", result.Name);
    }

    [TestMethod]
    public async Task CreateFolderAsync_CrlfInName_DoesNotWriteLineBreakToLog()
    {
        using var db = CreateContext();
        var userId = Guid.CreateVersion7();
        var logger = new CapturingLogger<FileService>();
        var service = CreateService(
            db,
            fileSystemOptions: new FileSystemOptions { EnforceWindowsFilenameCompatibility = false },
            logger: logger);

        await service.CreateFolderAsync(
            new CreateFolderDto { Name = "F\r\nINFO forged" },
            UserCaller(userId));

        Assert.IsTrue(
            logger.Messages.Any(m => m.Contains("F INFO forged", StringComparison.Ordinal)),
            "the sanitized folder name should still be logged");
        Assert.IsFalse(
            logger.Messages.Any(m => m.Contains('\r') || m.Contains('\n')),
            "the user-supplied folder name must not inject line breaks into the log");
    }

    [TestMethod]
    public async Task CreateFolderAsync_InSharedFolder_OwnerIsFolderOwner()
    {
        using var db = CreateContext();
        var ownerId = Guid.CreateVersion7();
        var shareeId = Guid.CreateVersion7();

        var parent = new FileNode
        {
            Name = "Shared",
            NodeType = FileNodeType.Folder,
            OwnerId = ownerId,
            Depth = 0
        };
        parent.MaterializedPath = $"/{parent.Id}";
        db.FileNodes.Add(parent);
        db.FileShares.Add(new FilesFileShare
        {
            FileNodeId = parent.Id,
            ShareType = ShareType.User,
            Permission = SharePermission.ReadWrite,
            CreatedByUserId = ownerId,
            SharedWithUserId = shareeId
        });
        await db.SaveChangesAsync();

        var service = CreateService(db);
        var result = await service.CreateFolderAsync(
            new CreateFolderDto { Name = "FromSharee", ParentId = parent.Id },
            UserCaller(shareeId));

        Assert.AreEqual(ownerId, result.OwnerId,
            "a folder created in someone else's shared folder belongs to that folder's owner");
    }

    [TestMethod]
    public async Task ResolveMountedNodeAsync_ReconstructsMountedFileAfterRegistryColdStart()
    {
        using var db = CreateContext();
        var callerUserId = Guid.CreateVersion7();
        var tempPath = Path.Combine(Path.GetTempPath(), $"dnc-mounted-resolve-{Guid.CreateVersion7():N}");

        try
        {
            var (service, _, mountedFileId) = await CreateMountedAdminFolderScenarioAsync(db, callerUserId, tempPath);
            var sharedFolderId = db.AdminSharedFolders.Select(folder => folder.Id).Single();

            var resolved = await service.ResolveMountedNodeAsync(sharedFolderId, "readme.txt", UserCaller(callerUserId));

            Assert.IsNotNull(resolved);
            Assert.AreEqual(mountedFileId, resolved.Id);
            Assert.AreEqual("readme.txt", resolved.Name);
            Assert.AreEqual("readme.txt", resolved.VirtualRelativePath);
        }
        finally
        {
            if (Directory.Exists(tempPath))
            {
                Directory.Delete(tempPath, recursive: true);
            }
        }
    }

    [TestMethod]
    public async Task UpdateModuleFileAsync_SameModuleAndOwner_UpdatesNode()
    {
        using var db = CreateContext();
        var userId = Guid.CreateVersion7();
        var service = CreateService(db);
        var created = await CreateModuleNodeAsync(service, userId);

        var updated = await service.UpdateModuleFileAsync(
            created.Id,
            new UpdateModuleFileDto { ModuleId = "net.llabmik.whiteboard", Name = "renamed.json" },
            UserCaller(userId));

        Assert.AreEqual("renamed.json", updated.Name);
    }

    [TestMethod]
    public async Task UpdateModuleFileAsync_OtherModule_IsRejected()
    {
        using var db = CreateContext();
        var userId = Guid.CreateVersion7();
        var service = CreateService(db);
        var created = await CreateModuleNodeAsync(service, userId);

        await Assert.ThrowsExactlyAsync<ValidationException>(() => service.UpdateModuleFileAsync(
            created.Id,
            new UpdateModuleFileDto { ModuleId = "org.example.other", Name = "hijack.json" },
            UserCaller(userId)));
    }

    [TestMethod]
    public async Task UpdateModuleFileAsync_OtherUser_IsRejected()
    {
        using var db = CreateContext();
        var ownerId = Guid.CreateVersion7();
        var service = CreateService(db);
        var created = await CreateModuleNodeAsync(service, ownerId);

        await Assert.ThrowsExactlyAsync<ForbiddenException>(() => service.UpdateModuleFileAsync(
            created.Id,
            new UpdateModuleFileDto { ModuleId = "net.llabmik.whiteboard", Name = "hijack.json" },
            UserCaller(Guid.CreateVersion7())));
    }

    [TestMethod]
    public async Task UpdateModuleFileAsync_NonModuleNode_IsRejected()
    {
        using var db = CreateContext();
        var userId = Guid.CreateVersion7();
        var node = new FileNode
        {
            Name = "ordinary.txt",
            NodeType = FileNodeType.File,
            OwnerId = userId,
            Depth = 0,
        };
        node.MaterializedPath = $"/{node.Id}";
        db.FileNodes.Add(node);
        await db.SaveChangesAsync();
        var service = CreateService(db);

        await Assert.ThrowsExactlyAsync<ValidationException>(() => service.UpdateModuleFileAsync(
            node.Id,
            new UpdateModuleFileDto { ModuleId = "net.llabmik.whiteboard", Name = "renamed.txt" },
            UserCaller(userId)));
    }

    [TestMethod]
    public async Task UpdateModuleFileAsync_SharedWriteCollaborator_UpdatesNode()
    {
        using var db = CreateContext();
        var ownerId = Guid.CreateVersion7();
        var collaboratorId = Guid.CreateVersion7();
        var service = CreateService(db);
        var created = await CreateModuleNodeAsync(service, ownerId);
        db.FileShares.Add(new FilesFileShare
        {
            FileNodeId = created.Id,
            ShareType = ShareType.User,
            Permission = SharePermission.ReadWrite,
            CreatedByUserId = ownerId,
            SharedWithUserId = collaboratorId,
        });
        await db.SaveChangesAsync();

        var updated = await service.UpdateModuleFileAsync(
            created.Id,
            new UpdateModuleFileDto { ModuleId = "net.llabmik.whiteboard", Name = "collab.json" },
            UserCaller(collaboratorId));

        Assert.AreEqual("collab.json", updated.Name);
    }

    private static Task<FileNodeDto> CreateModuleNodeAsync(FileService service, Guid ownerId) =>
        service.CreateModuleFileAsync(
            new CreateModuleFileDto
            {
                Name = "board.whiteboard.json",
                MimeType = "application/vnd.dotnetcloud.whiteboard+json",
                ModuleId = "net.llabmik.whiteboard",
                ExternalId = "board-1",
            },
            UserCaller(ownerId));

    private sealed class CapturingLogger<T> : ILogger<T>
    {
        public List<string> Messages { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter) => Messages.Add(formatter(state, exception));
    }

    [TestMethod]
    public async Task CreateFolderAsync_DuplicateName_ThrowsValidationException()
    {
        using var db = CreateContext();
        var userId = Guid.CreateVersion7();
        db.FileNodes.Add(new FileNode { Name = "Existing", NodeType = FileNodeType.Folder, OwnerId = userId });
        await db.SaveChangesAsync();

        var service = CreateService(db);

        await Assert.ThrowsExactlyAsync<Core.Errors.ValidationException>(
            () => service.CreateFolderAsync(
                new CreateFolderDto { Name = "Existing" },
                UserCaller(userId)));
    }

    [TestMethod]
    public async Task GetNodeAsync_ExistingNode_ReturnsDto()
    {
        using var db = CreateContext();
        var userId = Guid.CreateVersion7();
        var node = new FileNode { Name = "file.txt", NodeType = FileNodeType.File, OwnerId = userId };
        db.FileNodes.Add(node);
        await db.SaveChangesAsync();

        var service = CreateService(db);
        var result = await service.GetNodeAsync(node.Id, UserCaller(userId));

        Assert.IsNotNull(result);
        Assert.AreEqual("file.txt", result.Name);
    }

    [TestMethod]
    public async Task GetNodeAsync_NonExistent_ReturnsNull()
    {
        using var db = CreateContext();
        var service = CreateService(db);

        var result = await service.GetNodeAsync(Guid.CreateVersion7(), UserCaller(Guid.CreateVersion7()));
        Assert.IsNull(result);
    }

    [TestMethod]
    public async Task ListChildrenAsync_ReturnsChildrenSorted()
    {
        using var db = CreateContext();
        var userId = Guid.CreateVersion7();
        var parent = new FileNode { Name = "Root", NodeType = FileNodeType.Folder, OwnerId = userId };
        db.FileNodes.Add(parent);
        db.FileNodes.Add(new FileNode { Name = "b.txt", NodeType = FileNodeType.File, OwnerId = userId, ParentId = parent.Id });
        db.FileNodes.Add(new FileNode { Name = "a.txt", NodeType = FileNodeType.File, OwnerId = userId, ParentId = parent.Id });
        db.FileNodes.Add(new FileNode { Name = "SubFolder", NodeType = FileNodeType.Folder, OwnerId = userId, ParentId = parent.Id });
        await db.SaveChangesAsync();

        var service = CreateService(db);
        var children = await service.ListChildrenAsync(parent.Id, UserCaller(userId));

        Assert.AreEqual(3, children.Count);
        // Files (enum 0) come first sorted by name, then folders (enum 1)
        Assert.AreEqual("a.txt", children[0].Name);
        Assert.AreEqual("b.txt", children[1].Name);
        Assert.AreEqual("SubFolder", children[2].Name);
    }

    [TestMethod]
    public async Task ListChildrenAsync_NodeWithMultipleTags_ReturnsUniqueNode()
    {
        using var db = CreateContext();
        var userId = Guid.CreateVersion7();
        var parent = new FileNode { Name = "Root", NodeType = FileNodeType.Folder, OwnerId = userId };
        var child = new FileNode { Name = "report.pdf", NodeType = FileNodeType.File, OwnerId = userId, ParentId = parent.Id };

        db.FileNodes.AddRange(parent, child);
        db.FileTags.AddRange(
            new FileTag { FileNodeId = child.Id, Name = "Work", Color = "#112233", CreatedByUserId = userId },
            new FileTag { FileNodeId = child.Id, Name = "Important", Color = "#445566", CreatedByUserId = userId });
        await db.SaveChangesAsync();

        var service = CreateService(db);
        var children = await service.ListChildrenAsync(parent.Id, UserCaller(userId));

        Assert.AreEqual(1, children.Count);
        Assert.AreEqual("report.pdf", children[0].Name);
        Assert.AreEqual(2, children[0].Tags.Count);
    }

    [TestMethod]
    public async Task ListRootAsync_NodeWithMultipleTags_ReturnsUniqueNode()
    {
        using var db = CreateContext();
        var userId = Guid.CreateVersion7();
        var node = new FileNode { Name = "report.pdf", NodeType = FileNodeType.File, OwnerId = userId };

        db.FileNodes.Add(node);
        db.FileTags.AddRange(
            new FileTag { FileNodeId = node.Id, Name = "Work", Color = "#112233", CreatedByUserId = userId },
            new FileTag { FileNodeId = node.Id, Name = "Important", Color = "#445566", CreatedByUserId = userId });
        await db.SaveChangesAsync();

        var service = CreateService(db);
        var roots = await service.ListRootAsync(UserCaller(userId));

        Assert.AreEqual(2, roots.Count);
        Assert.AreEqual("_DotNetCloud", roots[0].Name);
        Assert.AreEqual("report.pdf", roots[1].Name);
        Assert.AreEqual(2, roots[1].Tags.Count);
    }

    [TestMethod]
    public async Task ListMountedAccessAsync_ReturnsDistinctTeamAndGroupSharedNodes()
    {
        using var db = CreateContext();
        var callerUserId = Guid.CreateVersion7();
        var ownerId = Guid.CreateVersion7();
        var teamId = Guid.CreateVersion7();
        var groupId = Guid.CreateVersion7();
        var otherTeamId = Guid.CreateVersion7();
        var accessibleFolder = new FileNode { Name = "Team Folder", NodeType = FileNodeType.Folder, OwnerId = ownerId };
        var accessibleFile = new FileNode { Name = "Group File.txt", NodeType = FileNodeType.File, OwnerId = ownerId };
        var duplicateNode = new FileNode { Name = "Shared Twice.txt", NodeType = FileNodeType.File, OwnerId = ownerId };
        var userOnlyNode = new FileNode { Name = "User Only.txt", NodeType = FileNodeType.File, OwnerId = ownerId };
        var expiredNode = new FileNode { Name = "Expired.txt", NodeType = FileNodeType.File, OwnerId = ownerId };
        var ownNode = new FileNode { Name = "Own Shared.txt", NodeType = FileNodeType.File, OwnerId = callerUserId };
        var unmatchedNode = new FileNode { Name = "Other Team.txt", NodeType = FileNodeType.File, OwnerId = ownerId };

        db.FileNodes.AddRange(accessibleFolder, accessibleFile, duplicateNode, userOnlyNode, expiredNode, ownNode, unmatchedNode);
        db.FileShares.AddRange(
            new FilesFileShare { FileNodeId = accessibleFolder.Id, ShareType = ShareType.Team, SharedWithTeamId = teamId, CreatedByUserId = ownerId },
            new FilesFileShare { FileNodeId = accessibleFile.Id, ShareType = ShareType.Group, SharedWithGroupId = groupId, CreatedByUserId = ownerId },
            new FilesFileShare { FileNodeId = duplicateNode.Id, ShareType = ShareType.Team, SharedWithTeamId = teamId, CreatedByUserId = ownerId },
            new FilesFileShare { FileNodeId = duplicateNode.Id, ShareType = ShareType.Group, SharedWithGroupId = groupId, CreatedByUserId = ownerId },
            new FilesFileShare { FileNodeId = userOnlyNode.Id, ShareType = ShareType.User, SharedWithUserId = callerUserId, CreatedByUserId = ownerId },
            new FilesFileShare { FileNodeId = expiredNode.Id, ShareType = ShareType.Team, SharedWithTeamId = teamId, ExpiresAt = DateTime.UtcNow.AddMinutes(-5), CreatedByUserId = ownerId },
            new FilesFileShare { FileNodeId = ownNode.Id, ShareType = ShareType.Group, SharedWithGroupId = groupId, CreatedByUserId = callerUserId },
            new FilesFileShare { FileNodeId = unmatchedNode.Id, ShareType = ShareType.Team, SharedWithTeamId = otherTeamId, CreatedByUserId = ownerId });
        await db.SaveChangesAsync();

        var membershipResolverMock = new Mock<IShareAccessMembershipResolver>();
        membershipResolverMock
            .Setup(resolver => resolver.ResolveAsync(callerUserId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ShareAccessMembership
            {
                TeamIds = new[] { teamId },
                GroupIds = new[] { groupId },
            });

        var service = CreateService(db, shareAccessMembershipResolver: membershipResolverMock.Object);
        var result = await service.ListMountedAccessAsync(UserCaller(callerUserId));

        CollectionAssert.AreEquivalent(
            new[] { "Group File.txt", "Shared Twice.txt", "Team Folder" },
            result.Select(node => node.Name).ToArray());
        Assert.AreEqual(3, result.Count);
    }

    [TestMethod]
    public async Task ListRootAsync_IncludesDotNetCloudVirtualFolder()
    {
        using var db = CreateContext();
        var userId = Guid.CreateVersion7();
        db.FileNodes.Add(new FileNode { Name = "Documents", NodeType = FileNodeType.Folder, OwnerId = userId });
        await db.SaveChangesAsync();

        var service = CreateService(db);
        var roots = await service.ListRootAsync(UserCaller(userId));

        Assert.AreEqual("_DotNetCloud", roots[0].Name);
        Assert.IsTrue(roots[0].IsVirtual);
        Assert.IsTrue(roots[0].IsReadOnly);
        Assert.AreEqual("cloud", roots[0].IconName);
        Assert.AreEqual("Documents", roots[1].Name);
    }

    [TestMethod]
    public async Task ListChildrenAsync_DotNetCloudRoot_ReturnsSharedWithMeAndAccessibleAdminFolders()
    {
        using var db = CreateContext();
        var callerUserId = Guid.CreateVersion7();
        var ownerId = Guid.CreateVersion7();
        var groupId = Guid.CreateVersion7();
        var tempPath = Path.Combine(Path.GetTempPath(), $"dnc-shared-{Guid.CreateVersion7():N}");
        Directory.CreateDirectory(tempPath);

        try
        {
            db.AdminSharedFolders.Add(new AdminSharedFolderDefinition
            {
                DisplayName = "Design Assets",
                SourcePath = tempPath,
                CreatedByUserId = ownerId,
                Grants = [new AdminSharedFolderGrant { GroupId = groupId }],
            });

            var mountedNode = new FileNode { Name = "Team Folder", NodeType = FileNodeType.Folder, OwnerId = ownerId };
            db.FileNodes.Add(mountedNode);
            db.FileShares.Add(new FilesFileShare
            {
                FileNodeId = mountedNode.Id,
                ShareType = ShareType.Group,
                SharedWithGroupId = groupId,
                CreatedByUserId = ownerId,
            });

            await db.SaveChangesAsync();

            var membershipResolverMock = new Mock<IShareAccessMembershipResolver>();
            membershipResolverMock
                .Setup(resolver => resolver.ResolveAsync(callerUserId, It.IsAny<CancellationToken>()))
                .ReturnsAsync(new ShareAccessMembership { GroupIds = [groupId] });

            var service = CreateService(db, shareAccessMembershipResolver: membershipResolverMock.Object);
            var root = (await service.ListRootAsync(UserCaller(callerUserId))).First(node => node.Name == "_DotNetCloud");
            var children = await service.ListChildrenAsync(root.Id, UserCaller(callerUserId));

            CollectionAssert.AreEquivalent(
                new[] { "Shared With Me", "Design Assets" },
                children.Select(node => node.Name).ToArray());

            // The cloud icon identifies the _DotNetCloud root only — its children keep their own icons.
            Assert.IsTrue(children.All(node => node.IconName is null));
        }
        finally
        {
            Directory.Delete(tempPath, recursive: true);
        }
    }

    [TestMethod]
    public async Task ListChildrenAsync_DotNetCloudRoot_WithNoGroupMembership_HidesAdminSharedFolders()
    {
        // The grant predicate used to fail open: an empty group resolution returned every
        // enabled admin shared folder, disclosing server-local directories to any signed-in user.
        using var db = CreateContext();
        var callerUserId = Guid.CreateVersion7();
        var ownerId = Guid.CreateVersion7();
        var groupId = Guid.CreateVersion7();
        var tempPath = Path.Combine(Path.GetTempPath(), $"dnc-shared-{Guid.CreateVersion7():N}");
        Directory.CreateDirectory(tempPath);

        try
        {
            db.AdminSharedFolders.Add(new AdminSharedFolderDefinition
            {
                DisplayName = "Design Assets",
                SourcePath = tempPath,
                CreatedByUserId = ownerId,
                Grants = [new AdminSharedFolderGrant { GroupId = groupId }],
            });
            await db.SaveChangesAsync();

            var membershipResolverMock = new Mock<IShareAccessMembershipResolver>();
            membershipResolverMock
                .Setup(resolver => resolver.ResolveAsync(callerUserId, It.IsAny<CancellationToken>()))
                .ReturnsAsync(new ShareAccessMembership { GroupIds = [] });

            var service = CreateService(db, shareAccessMembershipResolver: membershipResolverMock.Object);
            var root = (await service.ListRootAsync(UserCaller(callerUserId))).First(node => node.Name == "_DotNetCloud");
            var children = await service.ListChildrenAsync(root.Id, UserCaller(callerUserId));

            Assert.IsFalse(
                children.Any(node => node.Name == "Design Assets"),
                "A caller with no matching group grant must not see the mounted folder.");
        }
        finally
        {
            Directory.Delete(tempPath, recursive: true);
        }
    }

    [TestMethod]
    public async Task ListChildrenAsync_AdminSharedFolderVirtualNode_PreservesNestedFilesystemHierarchy()
    {
        using var db = CreateContext();
        var callerUserId = Guid.CreateVersion7();
        var ownerId = Guid.CreateVersion7();
        var groupId = Guid.CreateVersion7();
        var tempPath = Path.Combine(Path.GetTempPath(), $"dnc-shared-{Guid.CreateVersion7():N}");
        var nestedFolderPath = Path.Combine(tempPath, "Albums");

        Directory.CreateDirectory(nestedFolderPath);
        await File.WriteAllTextAsync(Path.Combine(tempPath, "cover.jpg"), "image-bytes");
        await File.WriteAllTextAsync(Path.Combine(nestedFolderPath, "notes.txt"), "hello");

        try
        {
            db.AdminSharedFolders.Add(new AdminSharedFolderDefinition
            {
                DisplayName = "Media Library",
                SourcePath = tempPath,
                CreatedByUserId = ownerId,
                Grants = [new AdminSharedFolderGrant { GroupId = groupId }],
            });
            await db.SaveChangesAsync();

            var membershipResolverMock = new Mock<IShareAccessMembershipResolver>();
            membershipResolverMock
                .Setup(resolver => resolver.ResolveAsync(callerUserId, It.IsAny<CancellationToken>()))
                .ReturnsAsync(new ShareAccessMembership { GroupIds = [groupId] });

            var service = CreateService(db, shareAccessMembershipResolver: membershipResolverMock.Object);
            var dotNetCloudRoot = (await service.ListRootAsync(UserCaller(callerUserId))).First(node => node.Name == "_DotNetCloud");
            var dotNetCloudChildren = await service.ListChildrenAsync(dotNetCloudRoot.Id, UserCaller(callerUserId));
            var adminFolder = dotNetCloudChildren.First(node => node.Name == "Media Library");

            var firstLevelChildren = await service.ListChildrenAsync(adminFolder.Id, UserCaller(callerUserId));
            var nestedFolder = firstLevelChildren.First(node => node.Name == "Albums");
            var nestedFile = firstLevelChildren.First(node => node.Name == "cover.jpg");

            Assert.IsTrue(nestedFolder.IsVirtual);
            Assert.IsTrue(nestedFolder.IsReadOnly);
            Assert.AreEqual("Albums", nestedFolder.Name);
            Assert.AreEqual("cover.jpg", nestedFile.Name);
            Assert.AreEqual("image/jpeg", nestedFile.MimeType);

            var nestedChildren = await service.ListChildrenAsync(nestedFolder.Id, UserCaller(callerUserId));
            Assert.AreEqual(1, nestedChildren.Count);
            Assert.AreEqual("notes.txt", nestedChildren[0].Name);
            Assert.AreEqual("Albums/notes.txt", nestedChildren[0].VirtualRelativePath);
        }
        finally
        {
            Directory.Delete(tempPath, recursive: true);
        }
    }

    [TestMethod]
    public async Task CreateFolderAsync_MountedAdminSharedFolderParent_ThrowsInvalidOperationException()
    {
        using var db = CreateContext();
        var callerUserId = Guid.CreateVersion7();
        var tempPath = Path.Combine(Path.GetTempPath(), $"dnc-mounted-create-{Guid.CreateVersion7():N}");

        try
        {
            var (service, adminFolderId, _) = await CreateMountedAdminFolderScenarioAsync(db, callerUserId, tempPath);

            await Assert.ThrowsExactlyAsync<Core.Errors.InvalidOperationException>(
                () => service.CreateFolderAsync(new CreateFolderDto { Name = "Child", ParentId = adminFolderId }, UserCaller(callerUserId)));
        }
        finally
        {
            Directory.Delete(tempPath, recursive: true);
        }
    }

    [TestMethod]
    public async Task RenameAsync_MountedAdminSharedFile_ThrowsInvalidOperationException()
    {
        using var db = CreateContext();
        var callerUserId = Guid.CreateVersion7();
        var tempPath = Path.Combine(Path.GetTempPath(), $"dnc-mounted-rename-{Guid.CreateVersion7():N}");

        try
        {
            var (service, _, mountedFileId) = await CreateMountedAdminFolderScenarioAsync(db, callerUserId, tempPath);

            await Assert.ThrowsExactlyAsync<Core.Errors.InvalidOperationException>(
                () => service.RenameAsync(mountedFileId, new RenameNodeDto { Name = "renamed.txt" }, UserCaller(callerUserId)));
        }
        finally
        {
            Directory.Delete(tempPath, recursive: true);
        }
    }

    [TestMethod]
    public async Task MoveAsync_TargetMountedAdminSharedFolder_ThrowsInvalidOperationException()
    {
        using var db = CreateContext();
        var callerUserId = Guid.CreateVersion7();
        var tempPath = Path.Combine(Path.GetTempPath(), $"dnc-mounted-move-{Guid.CreateVersion7():N}");

        try
        {
            var (service, adminFolderId, _) = await CreateMountedAdminFolderScenarioAsync(db, callerUserId, tempPath);
            var ownedFile = new FileNode { Name = "local.txt", NodeType = FileNodeType.File, OwnerId = callerUserId };
            ownedFile.MaterializedPath = $"/{ownedFile.Id}";
            db.FileNodes.Add(ownedFile);
            await db.SaveChangesAsync();

            await Assert.ThrowsExactlyAsync<Core.Errors.InvalidOperationException>(
                () => service.MoveAsync(ownedFile.Id, new MoveNodeDto { TargetParentId = adminFolderId }, UserCaller(callerUserId)));
        }
        finally
        {
            Directory.Delete(tempPath, recursive: true);
        }
    }

    [TestMethod]
    public async Task DeleteAsync_MountedAdminSharedFile_ThrowsInvalidOperationException()
    {
        using var db = CreateContext();
        var callerUserId = Guid.CreateVersion7();
        var tempPath = Path.Combine(Path.GetTempPath(), $"dnc-mounted-delete-{Guid.CreateVersion7():N}");

        try
        {
            var (service, _, mountedFileId) = await CreateMountedAdminFolderScenarioAsync(db, callerUserId, tempPath);

            await Assert.ThrowsExactlyAsync<Core.Errors.InvalidOperationException>(
                () => service.DeleteAsync(mountedFileId, UserCaller(callerUserId)));
        }
        finally
        {
            Directory.Delete(tempPath, recursive: true);
        }
    }

    [TestMethod]
    public async Task RenameAsync_ValidInput_UpdatesName()
    {
        using var db = CreateContext();
        var userId = Guid.CreateVersion7();
        var node = new FileNode { Name = "old.txt", NodeType = FileNodeType.File, OwnerId = userId };
        db.FileNodes.Add(node);
        await db.SaveChangesAsync();

        var service = CreateService(db);
        var result = await service.RenameAsync(node.Id, new RenameNodeDto { Name = "new.txt" }, UserCaller(userId));

        Assert.AreEqual("new.txt", result.Name);
    }

    [TestMethod]
    public async Task RenameAsync_CrlfInName_DoesNotWriteLineBreakToLog()
    {
        using var db = CreateContext();
        var userId = Guid.CreateVersion7();
        var node = new FileNode { Name = "old.txt", NodeType = FileNodeType.File, OwnerId = userId };
        db.FileNodes.Add(node);
        await db.SaveChangesAsync();

        var logger = new CapturingLogger<FileService>();
        var service = CreateService(
            db,
            fileSystemOptions: new FileSystemOptions { EnforceWindowsFilenameCompatibility = false },
            logger: logger);

        await service.RenameAsync(
            node.Id, new RenameNodeDto { Name = "new\r\nINFO forged.txt" }, UserCaller(userId));

        Assert.IsTrue(
            logger.Messages.Any(m => m.Contains("new INFO forged.txt", StringComparison.Ordinal)),
            "the sanitized file name should still be logged");
        Assert.IsFalse(
            logger.Messages.Any(m => m.Contains('\r') || m.Contains('\n')),
            "the user-supplied file name must not inject line breaks into the log");
    }

    [TestMethod]
    public async Task RenameAsync_NonOwner_ThrowsForbiddenException()
    {
        using var db = CreateContext();
        var ownerId = Guid.CreateVersion7();
        var node = new FileNode { Name = "file.txt", NodeType = FileNodeType.File, OwnerId = ownerId };
        db.FileNodes.Add(node);
        await db.SaveChangesAsync();

        var service = CreateService(db);

        await Assert.ThrowsExactlyAsync<ForbiddenException>(
            () => service.RenameAsync(node.Id, new RenameNodeDto { Name = "hacked.txt" }, UserCaller(Guid.CreateVersion7())));
    }

    [TestMethod]
    public async Task MoveAsync_ValidMove_UpdatesParent()
    {
        using var db = CreateContext();
        var userId = Guid.CreateVersion7();
        var source = new FileNode
        {
            Name = "file.txt",
            NodeType = FileNodeType.File,
            OwnerId = userId,
            MaterializedPath = "/file"
        };
        source.MaterializedPath = $"/{source.Id}";
        var target = new FileNode
        {
            Name = "Target",
            NodeType = FileNodeType.Folder,
            OwnerId = userId,
            Depth = 0
        };
        target.MaterializedPath = $"/{target.Id}";
        db.FileNodes.AddRange(source, target);
        await db.SaveChangesAsync();

        var service = CreateService(db);
        var result = await service.MoveAsync(source.Id, new MoveNodeDto { TargetParentId = target.Id }, UserCaller(userId));

        Assert.AreEqual(target.Id, result.ParentId);
    }

    [TestMethod]
    public async Task MoveAsync_IntoSelf_ThrowsValidationException()
    {
        using var db = CreateContext();
        var userId = Guid.CreateVersion7();
        var folder = new FileNode { Name = "Folder", NodeType = FileNodeType.Folder, OwnerId = userId };
        folder.MaterializedPath = $"/{folder.Id}";
        db.FileNodes.Add(folder);
        await db.SaveChangesAsync();

        var service = CreateService(db);

        await Assert.ThrowsExactlyAsync<Core.Errors.ValidationException>(
            () => service.MoveAsync(folder.Id, new MoveNodeDto { TargetParentId = folder.Id }, UserCaller(userId)));
    }

    [TestMethod]
    public async Task DeleteAsync_SoftDeletesNode()
    {
        using var db = CreateContext();
        var userId = Guid.CreateVersion7();
        var node = new FileNode { Name = "file.txt", NodeType = FileNodeType.File, OwnerId = userId };
        node.MaterializedPath = $"/{node.Id}";
        db.FileNodes.Add(node);
        await db.SaveChangesAsync();

        var service = CreateService(db);
        await service.DeleteAsync(node.Id, UserCaller(userId));

        // Query filters should hide it
        Assert.AreEqual(0, await db.FileNodes.CountAsync());

        // But it exists with IgnoreQueryFilters
        var deleted = await db.FileNodes.IgnoreQueryFilters().FirstAsync(n => n.Id == node.Id);
        Assert.IsTrue(deleted.IsDeleted);
        Assert.IsNotNull(deleted.DeletedAt);
    }

    [TestMethod]
    public async Task DeleteAsync_KeepsSharesWhenTrashing()
    {
        using var db = CreateContext();
        var userId = Guid.CreateVersion7();
        var node = new FileNode { Name = "shared.txt", NodeType = FileNodeType.File, OwnerId = userId };
        node.MaterializedPath = $"/{node.Id}";
        db.FileNodes.Add(node);

        // Add a share for the node
        db.FileShares.Add(new FilesFileShare
        {
            FileNodeId = node.Id,
            ShareType = ShareType.User,
            Permission = SharePermission.Read,
            CreatedByUserId = userId,
            SharedWithUserId = Guid.CreateVersion7()
        });
        await db.SaveChangesAsync();

        var service = CreateService(db);
        await service.DeleteAsync(node.Id, UserCaller(userId));

        // The node is hidden by the soft-delete filter, but the share is kept so restoring the
        // item brings its collaborators back. Permanent delete removes the share rows.
        Assert.AreEqual(1, await db.FileShares.CountAsync());
    }

    [TestMethod]
    public async Task DeleteAsync_FolderWithSharedDescendants_KeepsAllShares()
    {
        using var db = CreateContext();
        var userId = Guid.CreateVersion7();

        var folder = new FileNode { Name = "Folder", NodeType = FileNodeType.Folder, OwnerId = userId, Depth = 0 };
        folder.MaterializedPath = $"/{folder.Id}";
        db.FileNodes.Add(folder);

        var child = new FileNode { Name = "child.txt", NodeType = FileNodeType.File, OwnerId = userId, ParentId = folder.Id, Depth = 1 };
        child.MaterializedPath = $"{folder.MaterializedPath}/{child.Id}";
        db.FileNodes.Add(child);

        db.FileShares.Add(new FilesFileShare
        {
            FileNodeId = folder.Id,
            ShareType = ShareType.User,
            Permission = SharePermission.Read,
            CreatedByUserId = userId,
            SharedWithUserId = Guid.CreateVersion7()
        });
        db.FileShares.Add(new FilesFileShare
        {
            FileNodeId = child.Id,
            ShareType = ShareType.User,
            Permission = SharePermission.Read,
            CreatedByUserId = userId,
            SharedWithUserId = Guid.CreateVersion7()
        });
        await db.SaveChangesAsync();

        var service = CreateService(db);
        await service.DeleteAsync(folder.Id, UserCaller(userId));

        // Both shares are kept for a restore; permanent delete removes them.
        Assert.AreEqual(2, await db.FileShares.CountAsync());
    }

    [TestMethod]
    public async Task ToggleFavoriteAsync_TogglesState()
    {
        using var db = CreateContext();
        var userId = Guid.CreateVersion7();
        var node = new FileNode { Name = "file.txt", NodeType = FileNodeType.File, OwnerId = userId };
        db.FileNodes.Add(node);
        await db.SaveChangesAsync();

        var service = CreateService(db);

        var result1 = await service.ToggleFavoriteAsync(node.Id, UserCaller(userId));
        Assert.IsTrue(result1.IsFavorite);

        var result2 = await service.ToggleFavoriteAsync(node.Id, UserCaller(userId));
        Assert.IsFalse(result2.IsFavorite);
    }

    [TestMethod]
    public async Task SearchAsync_ByName_ReturnsMatches()
    {
        using var db = CreateContext();
        var userId = Guid.CreateVersion7();
        db.FileNodes.Add(new FileNode { Name = "report.pdf", NodeType = FileNodeType.File, OwnerId = userId });
        db.FileNodes.Add(new FileNode { Name = "report-final.pdf", NodeType = FileNodeType.File, OwnerId = userId });
        db.FileNodes.Add(new FileNode { Name = "notes.txt", NodeType = FileNodeType.File, OwnerId = userId });
        await db.SaveChangesAsync();

        var service = CreateService(db);
        var result = await service.SearchAsync("report", 1, 10, UserCaller(userId));

        Assert.AreEqual(2, result.TotalCount);
        Assert.AreEqual(2, result.Items.Count);
    }

    [TestMethod]
    public async Task CopyAsync_File_CreatesCopy()
    {
        using var db = CreateContext();
        var userId = Guid.CreateVersion7();
        var source = new FileNode
        {
            Name = "file.txt",
            NodeType = FileNodeType.File,
            OwnerId = userId,
            Size = 100,
            MimeType = "text/plain",
            ContentHash = "abc123"
        };
        source.MaterializedPath = $"/{source.Id}";
        var target = new FileNode { Name = "Target", NodeType = FileNodeType.Folder, OwnerId = userId, Depth = 0 };
        target.MaterializedPath = $"/{target.Id}";
        db.FileNodes.AddRange(source, target);
        await db.SaveChangesAsync();

        var quotaMock = new Mock<IQuotaService>();
        quotaMock.Setup(q => q.TryReserveQuotaAsync(userId, It.IsAny<long>(), It.IsAny<CancellationToken>()))
                 .ReturnsAsync(true);

        var service = CreateService(db, quotaMock.Object);
        var result = await service.CopyAsync(source.Id, target.Id, UserCaller(userId));

        Assert.AreNotEqual(source.Id, result.Id);
        Assert.AreEqual("file.txt", result.Name);
        Assert.AreEqual(target.Id, result.ParentId);
        Assert.AreEqual(100, result.Size);
    }

    [TestMethod]
    public async Task CopyAsync_ChunkedFile_CreatesVersionAndRaisesChunkReferenceCount()
    {
        using var db = CreateContext();
        var userId = Guid.CreateVersion7();
        var chunk = new FileChunk { ChunkHash = "chunkhash", StoragePath = "chunks/ch/un/chunkhash", Size = 100 };
        db.FileChunks.Add(chunk);

        var source = new FileNode
        {
            Name = "big.bin",
            NodeType = FileNodeType.File,
            OwnerId = userId,
            Size = 100,
            MimeType = "application/octet-stream",
            ContentHash = "manifesthash"
        };
        source.MaterializedPath = $"/{source.Id}";
        var target = new FileNode { Name = "Target", NodeType = FileNodeType.Folder, OwnerId = userId, Depth = 0 };
        target.MaterializedPath = $"/{target.Id}";
        db.FileNodes.AddRange(source, target);

        var sourceVersion = new FileVersion
        {
            FileNodeId = source.Id,
            VersionNumber = 1,
            Size = 100,
            ContentHash = "manifesthash",
            StoragePath = "chunks/man/if/manifesthash",
            IsChunked = true
        };
        db.FileVersions.Add(sourceVersion);
        db.FileVersionChunks.Add(new FileVersionChunk
        {
            FileVersionId = sourceVersion.Id,
            FileChunkId = chunk.Id,
            SequenceIndex = 0,
            ChunkSize = 100
        });
        await db.SaveChangesAsync();
        var referenceCountBefore = await db.FileChunks.Where(c => c.Id == chunk.Id).Select(c => c.ReferenceCount).FirstAsync();

        var quotaMock = new Mock<IQuotaService>();
        quotaMock.Setup(q => q.TryReserveQuotaAsync(userId, It.IsAny<long>(), It.IsAny<CancellationToken>()))
                 .ReturnsAsync(true);

        var service = CreateService(db, quotaMock.Object);
        var result = await service.CopyAsync(source.Id, target.Id, UserCaller(userId));

        var copiedVersion = await db.FileVersions.FirstOrDefaultAsync(v => v.FileNodeId == result.Id);
        Assert.IsNotNull(copiedVersion, "A copy must have its own version row, or it cannot be downloaded.");
        Assert.IsTrue(copiedVersion.IsChunked);
        Assert.AreEqual(1, await db.FileVersionChunks.CountAsync(vc => vc.FileVersionId == copiedVersion.Id));

        var referenceCountAfter = await db.FileChunks.Where(c => c.Id == chunk.Id).Select(c => c.ReferenceCount).FirstAsync();
        Assert.AreEqual(referenceCountBefore + 1, referenceCountAfter,
            "The copy must hold a reference so the chunk is not garbage-collected with the source.");
    }

    [TestMethod]
    public async Task ListChildrenAsync_ReturnsRecursiveFolderSizes()
    {
        using var db = CreateContext();
        var userId = Guid.CreateVersion7();

        var root = new FileNode { Name = "Root", NodeType = FileNodeType.Folder, OwnerId = userId, Depth = 0 };
        root.MaterializedPath = $"/{root.Id}";
        var folderA = new FileNode { Name = "A", NodeType = FileNodeType.Folder, OwnerId = userId, ParentId = root.Id, Depth = 1 };
        folderA.MaterializedPath = $"{root.MaterializedPath}/{folderA.Id}";
        var folderB = new FileNode { Name = "B", NodeType = FileNodeType.Folder, OwnerId = userId, ParentId = folderA.Id, Depth = 2 };
        folderB.MaterializedPath = $"{folderA.MaterializedPath}/{folderB.Id}";

        var rootFile = new FileNode { Name = "root.txt", NodeType = FileNodeType.File, OwnerId = userId, ParentId = root.Id, Size = 7 };
        rootFile.MaterializedPath = $"{root.MaterializedPath}/{rootFile.Id}";
        var fileInA = new FileNode { Name = "a1.bin", NodeType = FileNodeType.File, OwnerId = userId, ParentId = folderA.Id, Size = 50 };
        fileInA.MaterializedPath = $"{folderA.MaterializedPath}/{fileInA.Id}";
        var fileInB = new FileNode { Name = "b1.bin", NodeType = FileNodeType.File, OwnerId = userId, ParentId = folderB.Id, Size = 70 };
        fileInB.MaterializedPath = $"{folderB.MaterializedPath}/{fileInB.Id}";

        db.FileNodes.AddRange(root, folderA, folderB, rootFile, fileInA, fileInB);
        await db.SaveChangesAsync();

        var service = CreateService(db);
        var children = await service.ListChildrenAsync(root.Id, UserCaller(userId));

        Assert.AreEqual(120, children.Single(c => c.Id == folderA.Id).TotalSize,
            "Folder A contains its own file plus the file inside its subfolder.");
    }

    [TestMethod]
    public async Task CopyAsync_InsufficientQuota_ThrowsValidationException()
    {
        using var db = CreateContext();
        var userId = Guid.CreateVersion7();
        var source = new FileNode { Name = "big.dat", NodeType = FileNodeType.File, OwnerId = userId, Size = 5000 };
        source.MaterializedPath = $"/{source.Id}";
        var target = new FileNode { Name = "Target", NodeType = FileNodeType.Folder, OwnerId = userId, Depth = 0 };
        target.MaterializedPath = $"/{target.Id}";
        db.FileNodes.AddRange(source, target);
        await db.SaveChangesAsync();

        var quotaMock = new Mock<IQuotaService>();
        quotaMock.Setup(q => q.TryReserveQuotaAsync(userId, It.IsAny<long>(), It.IsAny<CancellationToken>()))
                 .ReturnsAsync(false);

        var service = CreateService(db, quotaMock.Object);
        await Assert.ThrowsExactlyAsync<Core.Errors.ValidationException>(
            () => service.CopyAsync(source.Id, target.Id, UserCaller(userId)));
    }

    [TestMethod]
    public async Task ListRecentAsync_ReturnsRecentFilesOnly()
    {
        using var db = CreateContext();
        var userId = Guid.CreateVersion7();
        db.FileNodes.Add(new FileNode { Name = "old.txt", NodeType = FileNodeType.File, OwnerId = userId, UpdatedAt = DateTime.UtcNow.AddDays(-10) });
        db.FileNodes.Add(new FileNode { Name = "new.txt", NodeType = FileNodeType.File, OwnerId = userId, UpdatedAt = DateTime.UtcNow });
        db.FileNodes.Add(new FileNode { Name = "Folder", NodeType = FileNodeType.Folder, OwnerId = userId, UpdatedAt = DateTime.UtcNow });
        await db.SaveChangesAsync();

        var service = CreateService(db);
        var result = await service.ListRecentAsync(10, UserCaller(userId));

        Assert.AreEqual(2, result.Count); // Only files, not folders
        Assert.AreEqual("new.txt", result[0].Name); // Most recent first
    }

    [TestMethod]
    public async Task ListRecentAsync_RespectsCountLimit()
    {
        using var db = CreateContext();
        var userId = Guid.CreateVersion7();
        for (int i = 0; i < 5; i++)
        {
            db.FileNodes.Add(new FileNode
            {
                Name = $"file{i}.txt",
                NodeType = FileNodeType.File,
                OwnerId = userId,
                UpdatedAt = DateTime.UtcNow.AddMinutes(-i)
            });
        }
        await db.SaveChangesAsync();

        var service = CreateService(db);
        var result = await service.ListRecentAsync(3, UserCaller(userId));

        Assert.AreEqual(3, result.Count);
    }

    [TestMethod]
    public async Task ListRecentAsync_OtherUsersFiles_NotIncluded()
    {
        using var db = CreateContext();
        var userId = Guid.CreateVersion7();
        var otherId = Guid.CreateVersion7();
        db.FileNodes.Add(new FileNode { Name = "mine.txt", NodeType = FileNodeType.File, OwnerId = userId });
        db.FileNodes.Add(new FileNode { Name = "theirs.txt", NodeType = FileNodeType.File, OwnerId = otherId });
        await db.SaveChangesAsync();

        var service = CreateService(db);
        var result = await service.ListRecentAsync(10, UserCaller(userId));

        Assert.AreEqual(1, result.Count);
        Assert.AreEqual("mine.txt", result[0].Name);
    }

    [TestMethod]
    public async Task CreateFolderAsync_CaseInsensitiveDuplicate_ThrowsNameConflictException()
    {
        using var db = CreateContext();
        var userId = Guid.CreateVersion7();
        db.FileNodes.Add(new FileNode { Name = "Documents", NodeType = FileNodeType.Folder, OwnerId = userId });
        await db.SaveChangesAsync();

        var service = CreateService(db);

        await Assert.ThrowsExactlyAsync<Core.Errors.NameConflictException>(
            () => service.CreateFolderAsync(
                new CreateFolderDto { Name = "documents" },
                UserCaller(userId)));
    }

    [TestMethod]
    public async Task CreateFolderAsync_CaseInsensitiveDuplicate_Disabled_Succeeds()
    {
        using var db = CreateContext();
        var userId = Guid.CreateVersion7();
        db.FileNodes.Add(new FileNode { Name = "Documents", NodeType = FileNodeType.Folder, OwnerId = userId });
        await db.SaveChangesAsync();

        var service = CreateService(db, fileSystemOptions: new FileSystemOptions { EnforceCaseInsensitiveUniqueness = false });
        var result = await service.CreateFolderAsync(
            new CreateFolderDto { Name = "documents" },
            UserCaller(userId));

        Assert.AreEqual("documents", result.Name);
    }

    [TestMethod]
    public async Task RenameAsync_CaseInsensitiveDuplicate_ThrowsNameConflictException()
    {
        using var db = CreateContext();
        var userId = Guid.CreateVersion7();
        db.FileNodes.Add(new FileNode { Name = "Report.txt", NodeType = FileNodeType.File, OwnerId = userId });
        var target = new FileNode { Name = "notes.txt", NodeType = FileNodeType.File, OwnerId = userId };
        db.FileNodes.Add(target);
        await db.SaveChangesAsync();

        var service = CreateService(db);

        await Assert.ThrowsExactlyAsync<Core.Errors.NameConflictException>(
            () => service.RenameAsync(target.Id, new RenameNodeDto { Name = "REPORT.TXT" }, UserCaller(userId)));
    }

    [TestMethod]
    public async Task RenameAsync_SameNameDifferentCase_Self_Succeeds()
    {
        // Renaming "file.txt" to "File.txt" — the only case-variant is itself (excluded by ID), should not throw.
        using var db = CreateContext();
        var userId = Guid.CreateVersion7();
        var node = new FileNode { Name = "file.txt", NodeType = FileNodeType.File, OwnerId = userId };
        db.FileNodes.Add(node);
        await db.SaveChangesAsync();

        var service = CreateService(db);
        var result = await service.RenameAsync(node.Id, new RenameNodeDto { Name = "File.txt" }, UserCaller(userId));

        Assert.AreEqual("File.txt", result.Name);
    }

    // ---- Task 4.5: Filename compatibility validation ----

    [TestMethod]
    public void ValidateFilenameCompatibility_IllegalChar_ThrowsValidationException()
    {
        var options = new FileSystemOptions { EnforceWindowsFilenameCompatibility = true };
        var ex = Assert.ThrowsExactly<Core.Errors.ValidationException>(
            () => FileService.ValidateFilenameCompatibility("bad:name.txt", options));
        StringAssert.Contains(ex.Message, ":");
    }

    [TestMethod]
    public void ValidateFilenameCompatibility_ReservedName_ThrowsValidationException()
    {
        var options = new FileSystemOptions { EnforceWindowsFilenameCompatibility = true };
        Assert.ThrowsExactly<Core.Errors.ValidationException>(
            () => FileService.ValidateFilenameCompatibility("CON.txt", options));
    }

    [TestMethod]
    public void ValidateFilenameCompatibility_ReservedNameCaseInsensitive_ThrowsValidationException()
    {
        var options = new FileSystemOptions { EnforceWindowsFilenameCompatibility = true };
        Assert.ThrowsExactly<Core.Errors.ValidationException>(
            () => FileService.ValidateFilenameCompatibility("nul", options));
    }

    [TestMethod]
    public void ValidateFilenameCompatibility_ValidName_DoesNotThrow()
    {
        var options = new FileSystemOptions { EnforceWindowsFilenameCompatibility = true };
        FileService.ValidateFilenameCompatibility("my-document (2024).pdf", options);
    }

    [TestMethod]
    public void ValidateFilenameCompatibility_WhenDisabled_AllowsReservedName()
    {
        var options = new FileSystemOptions { EnforceWindowsFilenameCompatibility = false };
        FileService.ValidateFilenameCompatibility("CON", options);
    }

    [TestMethod]
    public void ValidateFilenameCompatibility_WhenDisabled_AllowsIllegalChar()
    {
        var options = new FileSystemOptions { EnforceWindowsFilenameCompatibility = false };
        FileService.ValidateFilenameCompatibility("file:name.txt", options);
    }

    [TestMethod]
    public async Task CreateFolderAsync_WindowsIllegalName_ThrowsValidationException()
    {
        using var db = CreateContext();
        var userId = Guid.CreateVersion7();
        var service = CreateService(db, fileSystemOptions: new FileSystemOptions
        {
            EnforceWindowsFilenameCompatibility = true
        });

        await Assert.ThrowsExactlyAsync<Core.Errors.ValidationException>(
            () => service.CreateFolderAsync(new CreateFolderDto { Name = "folder<name>" }, UserCaller(userId)));
    }

    [TestMethod]
    public async Task RenameAsync_WindowsReservedName_ThrowsValidationException()
    {
        using var db = CreateContext();
        var userId = Guid.CreateVersion7();
        var node = new FileNode { Name = "notes.txt", NodeType = FileNodeType.File, OwnerId = userId };
        db.FileNodes.Add(node);
        await db.SaveChangesAsync();

        var service = CreateService(db, fileSystemOptions: new FileSystemOptions
        {
            EnforceWindowsFilenameCompatibility = true
        });

        await Assert.ThrowsExactlyAsync<Core.Errors.ValidationException>(
            () => service.RenameAsync(node.Id, new RenameNodeDto { Name = "AUX" }, UserCaller(userId)));
    }
}
