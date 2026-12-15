using Api = DotNetCloud.Core.Grpc.ModuleApi.V1;
using DotNetCloud.Core.Authorization;
using DotNetCloud.Core.Modules;
using DotNetCloud.Core.Modules.ShareLinks;
using DotNetCloud.Core.Server.Grpc.Services;
using DotNetCloud.Core.Server.ModuleLoading;
using DotNetCloud.Core.Server.Services;
using DotNetCloud.Core.Server.Tests.Services;
using DotNetCloud.Core.Services.ModuleApis;
using Grpc.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace DotNetCloud.Core.Server.Tests.Grpc;

/// <summary>
/// Anonymous-share RPC enforcement on the canonical module API: the acting user comes from the
/// verified assertion, a share created by module A cannot be revoked/rotated by module B, and the
/// raw token is returned only by create/rotate.
/// </summary>
[TestClass]
public class ModuleApiShareLinkRpcTests
{
    private const string ModuleId = "net.llabmik.whiteboard";

    private static readonly Guid UserId = Guid.CreateVersion7();

    [TestMethod]
    public async Task CreateAnonymousShare_WithoutActingUser_ThrowsUnauthenticated()
    {
        var links = new Mock<IModuleShareLinkService>(MockBehavior.Strict);
        var service = CreateService(links.Object);

        var context = new TestServerCallContext("/dotnetcloud.moduleapi.v1.ModuleApi/CreateAnonymousShare", []);
        context.UserState["ModuleId"] = ModuleId;
        context.UserState["CallerContext"] = CallerContext.CreateSystemContext();

        var ex = await Assert.ThrowsExactlyAsync<RpcException>(
            () => service.CreateAnonymousShare(
                new Api.CreateAnonymousShareRequest { ResourceId = "board-1" },
                context));

        Assert.AreEqual(StatusCode.Unauthenticated, ex.StatusCode);
        links.VerifyNoOtherCalls();
    }

    [TestMethod]
    public async Task CreateAnonymousShare_WithActingUser_ReturnsTheTokenOnce()
    {
        var created = new ModuleShareLinkCreated
        {
            ShareId = Guid.CreateVersion7(),
            ModuleId = ModuleId,
            ResourceId = "board-1",
            Scope = ModuleShareScopes.Viewer,
            Token = "raw-token",
            RelativeUrl = "/s/raw-token",
            IssuedAtUtc = DateTime.UtcNow,
        };
        var links = new Mock<IModuleShareLinkService>();
        links
            .Setup(l => l.CreateAsync(
                ModuleId,
                "board-1",
                UserId,
                null,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(created);
        var service = CreateService(links.Object);

        var response = await service.CreateAnonymousShare(
            new Api.CreateAnonymousShareRequest { ResourceId = "board-1" },
            UserContext("/dotnetcloud.moduleapi.v1.ModuleApi/CreateAnonymousShare"));

        Assert.IsTrue(response.Success);
        Assert.AreEqual("raw-token", response.Link.Token);
        Assert.AreEqual($"/s/raw-token", response.Link.RelativeUrl);
    }

    [TestMethod]
    public async Task RevokeAnonymousShare_UnknownOrCrossModule_ReturnsNotFound()
    {
        var shareId = Guid.CreateVersion7();
        var links = new Mock<IModuleShareLinkService>();
        links
            .Setup(l => l.RevokeAsync(shareId, ModuleId, UserId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);
        var service = CreateService(links.Object);

        var response = await service.RevokeAnonymousShare(
            new Api.RevokeAnonymousShareRequest { ShareId = shareId.ToString() },
            UserContext("/dotnetcloud.moduleapi.v1.ModuleApi/RevokeAnonymousShare"));

        Assert.IsFalse(response.Success);
        Assert.AreEqual("Share link not found.", response.ErrorMessage);
    }

    [TestMethod]
    public async Task RotateAnonymousShare_UnknownOrCrossModule_ReturnsNotFound()
    {
        var shareId = Guid.CreateVersion7();
        var links = new Mock<IModuleShareLinkService>();
        links
            .Setup(l => l.RotateAsync(shareId, ModuleId, UserId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((ModuleShareLinkCreated?)null);
        var service = CreateService(links.Object);

        var response = await service.RotateAnonymousShare(
            new Api.RotateAnonymousShareRequest { ShareId = shareId.ToString() },
            UserContext("/dotnetcloud.moduleapi.v1.ModuleApi/RotateAnonymousShare"));

        Assert.IsFalse(response.Success);
        Assert.AreEqual("Share link not found or no longer active.", response.ErrorMessage);
    }

    private static ModuleApiV1Service CreateService(IModuleShareLinkService shareLinks)
    {
        var provider = new ServiceCollection().BuildServiceProvider();
        var manifests = new ModuleManifestRegistry();
        var consentPolicy = ConsentTestDoubles.Policy(manifests, new ConsentTestDoubles.NoopConsentService());
        var legacy = new Mock<CoreCapabilitiesServiceImpl>(
            NullLogger<CoreCapabilitiesServiceImpl>.Instance,
            provider,
            null!,
            null!,
            ConsentTestDoubles.NoConsent());
        var fileAccess = new ModuleFileAccessService(
            provider.GetRequiredService<IServiceScopeFactory>(),
            consentPolicy,
            manifests,
            NullLogger<ModuleFileAccessService>.Instance);

        return new ModuleApiV1Service(
            legacy.Object,
            new ModuleHealthRegistry(TimeProvider.System),
            consentPolicy,
            fileAccess,
            NullLogger<ModuleApiV1Service>.Instance,
            media: null,
            shareLinks: shareLinks);
    }

    private static TestServerCallContext UserContext(string method)
    {
        var context = new TestServerCallContext(method, []);
        context.UserState["ModuleId"] = ModuleId;
        context.UserState["CallerContext"] = new CallerContext(UserId, [], CallerType.User);
        return context;
    }
}
