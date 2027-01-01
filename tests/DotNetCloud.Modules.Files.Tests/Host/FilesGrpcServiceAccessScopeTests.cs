using System.Security.Claims;
using DotNetCloud.Core.Authorization;
using DotNetCloud.Core.Events;
using DotNetCloud.Modules.Files.Data;
using DotNetCloud.Modules.Files.Data.Services;
using DotNetCloud.Modules.Files.Host.Protos;
using DotNetCloud.Modules.Files.Host.Services;
using DotNetCloud.Modules.Files.Models;
using DotNetCloud.Modules.Files.Options;
using DotNetCloud.Modules.Files.Services;
using Grpc.Core;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using FileShare = DotNetCloud.Modules.Files.Models.FileShare;

namespace DotNetCloud.Modules.Files.Tests.Host;

/// <summary>
/// Module-facing listing and node lookup resolve visibility through <see cref="IPermissionService"/>
/// (owner, direct user share, team/group share, folder inheritance, expiry) once a scope other
/// than <c>own</c> is requested.
/// </summary>
[TestClass]
public class FilesGrpcServiceAccessScopeTests
{
    private static FilesDbContext CreateContext() =>
        new(new DbContextOptionsBuilder<FilesDbContext>()
            .UseInMemoryDatabase(Guid.CreateVersion7().ToString())
            .Options);

    private static FilesGrpcService CreateService(
        FilesDbContext db, IShareAccessMembershipResolver? membershipResolver = null)
    {
        var permissions = new PermissionService(db, membershipResolver);
        var fileService = new FileService(
            db,
            Mock.Of<IEventBus>(),
            NullLogger<FileService>.Instance,
            permissions,
            new DeviceContext(),
            Mock.Of<IQuotaService>(),
            Microsoft.Extensions.Options.Options.Create(new FileSystemOptions()),
            Mock.Of<ISyncChangeNotifier>(),
            membershipResolver);

        return new FilesGrpcService(
            db,
            Mock.Of<IEventBus>(),
            Mock.Of<IFileStorageEngine>(),
            Mock.Of<DotNetCloud.Core.Capabilities.IAuditLogger>(),
            NullLogger<FilesGrpcService>.Instance,
            TestFileVersioningSettings.Default,
            fileService: fileService);
    }

    private static FileNode NewNode(Guid ownerId, string name, FileNodeType type = FileNodeType.File,
        Guid? parentId = null, string? materializedPath = null)
    {
        var node = new FileNode
        {
            Name = name,
            NodeType = type,
            OwnerId = ownerId,
            ParentId = parentId,
        };
        node.MaterializedPath = materializedPath ?? $"/{node.Id}";
        return node;
    }

    private static FileShare UserShare(Guid nodeId, Guid ownerId, Guid shareeId, DateTime? expiresAt = null) => new()
    {
        FileNodeId = nodeId,
        ShareType = ShareType.User,
        SharedWithUserId = shareeId,
        Permission = SharePermission.Read,
        CreatedByUserId = ownerId,
        ExpiresAt = expiresAt,
    };

    [TestMethod]
    public async Task ListNodes_SharedScope_ShowsDirectUserShareToSharee()
    {
        using var db = CreateContext();
        var ownerId = Guid.CreateVersion7();
        var shareeId = Guid.CreateVersion7();
        var node = NewNode(ownerId, "report.pdf");
        db.FileNodes.Add(node);
        db.FileShares.Add(UserShare(node.Id, ownerId, shareeId));
        await db.SaveChangesAsync();

        var service = CreateService(db);
        var response = await service.ListNodes(
            new ListNodesRequest { UserId = shareeId.ToString(), Scope = "shared" },
            CreateContextWithAuthenticatedUser(shareeId));

        Assert.AreEqual(1, response.TotalCount);
        Assert.AreEqual("report.pdf", response.Nodes[0].Name);
    }

    [TestMethod]
    public async Task ListNodes_SharedScope_ThirdUserGetsNothing()
    {
        using var db = CreateContext();
        var ownerId = Guid.CreateVersion7();
        var shareeId = Guid.CreateVersion7();
        var thirdId = Guid.CreateVersion7();
        var node = NewNode(ownerId, "report.pdf");
        db.FileNodes.Add(node);
        db.FileShares.Add(UserShare(node.Id, ownerId, shareeId));
        await db.SaveChangesAsync();

        var service = CreateService(db);
        var response = await service.ListNodes(
            new ListNodesRequest { UserId = thirdId.ToString(), Scope = "shared" },
            CreateContextWithAuthenticatedUser(thirdId));

        Assert.AreEqual(0, response.TotalCount);
        Assert.AreEqual(0, response.Nodes.Count);
    }

    [TestMethod]
    public async Task ListNodes_GroupShare_ShowsNodeToGroupMember()
    {
        using var db = CreateContext();
        var ownerId = Guid.CreateVersion7();
        var memberId = Guid.CreateVersion7();
        var groupId = Guid.CreateVersion7();
        var node = NewNode(ownerId, "team-plans.docx");
        db.FileNodes.Add(node);
        db.FileShares.Add(new FileShare
        {
            FileNodeId = node.Id,
            ShareType = ShareType.Group,
            SharedWithGroupId = groupId,
            Permission = SharePermission.Read,
            CreatedByUserId = ownerId,
        });
        await db.SaveChangesAsync();

        var resolver = new Mock<IShareAccessMembershipResolver>();
        resolver
            .Setup(r => r.ResolveAsync(memberId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ShareAccessMembership { GroupIds = [groupId] });

        var service = CreateService(db, resolver.Object);
        var response = await service.ListNodes(
            new ListNodesRequest { UserId = memberId.ToString(), Scope = "shared" },
            CreateContextWithAuthenticatedUser(memberId));

        Assert.AreEqual(1, response.TotalCount);
        Assert.AreEqual("team-plans.docx", response.Nodes[0].Name);
    }

    [TestMethod]
    public async Task ListNodes_SharedScope_ExpiredShareIsNotVisible()
    {
        using var db = CreateContext();
        var ownerId = Guid.CreateVersion7();
        var shareeId = Guid.CreateVersion7();
        var node = NewNode(ownerId, "old.pdf");
        db.FileNodes.Add(node);
        db.FileShares.Add(UserShare(node.Id, ownerId, shareeId, expiresAt: DateTime.UtcNow.AddDays(-1)));
        await db.SaveChangesAsync();

        var service = CreateService(db);
        var response = await service.ListNodes(
            new ListNodesRequest { UserId = shareeId.ToString(), Scope = "shared" },
            CreateContextWithAuthenticatedUser(shareeId));

        Assert.AreEqual(0, response.TotalCount);
    }

    [TestMethod]
    public async Task ListNodes_SharedScope_FolderInheritedShareListsChildren()
    {
        using var db = CreateContext();
        var ownerId = Guid.CreateVersion7();
        var shareeId = Guid.CreateVersion7();

        var folder = NewNode(ownerId, "Projects", FileNodeType.Folder);
        var child = NewNode(ownerId, "plan.txt", parentId: folder.Id, materializedPath: $"/{folder.Id}/{Guid.Empty}");
        child.MaterializedPath = $"/{folder.Id}/{child.Id}";
        db.FileNodes.AddRange(folder, child);
        db.FileShares.Add(UserShare(folder.Id, ownerId, shareeId));
        await db.SaveChangesAsync();

        var service = CreateService(db);
        var response = await service.ListNodes(
            new ListNodesRequest { UserId = shareeId.ToString(), ParentId = folder.Id.ToString(), Scope = "visible" },
            CreateContextWithAuthenticatedUser(shareeId));

        Assert.AreEqual(1, response.TotalCount);
        Assert.AreEqual("plan.txt", response.Nodes[0].Name);
    }

    [TestMethod]
    public async Task ListNodes_VisibleScope_ReturnsOwnAndSharedRootsDeduplicated()
    {
        using var db = CreateContext();
        var ownerId = Guid.CreateVersion7();
        var shareeId = Guid.CreateVersion7();
        var own = NewNode(shareeId, "mine.txt");
        var shared = NewNode(ownerId, "theirs.txt");
        db.FileNodes.AddRange(own, shared);
        db.FileShares.Add(UserShare(shared.Id, ownerId, shareeId));
        await db.SaveChangesAsync();

        var service = CreateService(db);
        var response = await service.ListNodes(
            new ListNodesRequest { UserId = shareeId.ToString(), Scope = "visible" },
            CreateContextWithAuthenticatedUser(shareeId));

        Assert.AreEqual(2, response.TotalCount);
        CollectionAssert.AreEquivalent(
            new[] { "mine.txt", "theirs.txt" },
            response.Nodes.Select(n => n.Name).ToArray());
    }

    [TestMethod]
    public async Task ListNodes_OwnScope_StillShowsOnlyOwnNodes()
    {
        using var db = CreateContext();
        var ownerId = Guid.CreateVersion7();
        var shareeId = Guid.CreateVersion7();
        var own = NewNode(shareeId, "mine.txt");
        var shared = NewNode(ownerId, "theirs.txt");
        db.FileNodes.AddRange(own, shared);
        db.FileShares.Add(UserShare(shared.Id, ownerId, shareeId));
        await db.SaveChangesAsync();

        var service = CreateService(db);
        var response = await service.ListNodes(
            new ListNodesRequest { UserId = shareeId.ToString(), Scope = "own" },
            CreateContextWithAuthenticatedUser(shareeId));

        Assert.AreEqual(1, response.TotalCount);
        Assert.AreEqual("mine.txt", response.Nodes[0].Name);
    }

    [TestMethod]
    public async Task GetNode_SharedNode_IsFoundForSharee()
    {
        using var db = CreateContext();
        var ownerId = Guid.CreateVersion7();
        var shareeId = Guid.CreateVersion7();
        var node = NewNode(ownerId, "report.pdf");
        db.FileNodes.Add(node);
        db.FileShares.Add(UserShare(node.Id, ownerId, shareeId));
        await db.SaveChangesAsync();

        var service = CreateService(db);
        var response = await service.GetNode(
            new GetNodeRequest { NodeId = node.Id.ToString(), UserId = shareeId.ToString() },
            CreateContextWithAuthenticatedUser(shareeId));

        Assert.IsTrue(response.Found);
        Assert.AreEqual("report.pdf", response.Node.Name);
    }

    [TestMethod]
    public async Task GetNode_ForSharedNode_ThirdUserAnswerMatchesNonexistentNode()
    {
        using var db = CreateContext();
        var ownerId = Guid.CreateVersion7();
        var shareeId = Guid.CreateVersion7();
        var thirdId = Guid.CreateVersion7();
        var node = NewNode(ownerId, "report.pdf");
        db.FileNodes.Add(node);
        db.FileShares.Add(UserShare(node.Id, ownerId, shareeId));
        await db.SaveChangesAsync();

        var service = CreateService(db);
        var denied = await service.GetNode(
            new GetNodeRequest { NodeId = node.Id.ToString(), UserId = thirdId.ToString() },
            CreateContextWithAuthenticatedUser(thirdId));
        var missing = await service.GetNode(
            new GetNodeRequest { NodeId = Guid.CreateVersion7().ToString(), UserId = thirdId.ToString() },
            CreateContextWithAuthenticatedUser(thirdId));

        Assert.IsFalse(denied.Found);
        Assert.AreEqual(missing.Found, denied.Found);
        Assert.AreEqual(missing.Node, denied.Node);
    }

    private static ServerCallContext CreateContextWithAuthenticatedUser(Guid userId)
    {
        var identity = new ClaimsIdentity(
            [new Claim(ClaimTypes.NameIdentifier, userId.ToString())],
            authenticationType: "TestAuth");
        var httpContext = new DefaultHttpContext { User = new ClaimsPrincipal(identity) };
        return new FakeServerCallContext(httpContext);
    }

    private sealed class FakeServerCallContext : ServerCallContext
    {
        private readonly Metadata _requestHeaders = new();
        private readonly Metadata _responseTrailers = new();
        private readonly Dictionary<object, object> _userState;
        private Status _status;

        public FakeServerCallContext(HttpContext httpContext)
        {
            _userState = new Dictionary<object, object>
            {
                ["__HttpContext"] = httpContext,
                ["HttpContext"] = httpContext,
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

        protected override WriteOptions? WriteOptionsCore { get; set; }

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

        protected override ContextPropagationToken CreatePropagationTokenCore(ContextPropagationOptions? options) =>
            throw new NotSupportedException();

        protected override IDictionary<object, object> UserStateCore => _userState;
    }
}
