using Api = DotNetCloud.Core.Grpc.ModuleApi.V1;
using DotNetCloud.Core.Authorization;
using DotNetCloud.Core.Capabilities;
using DotNetCloud.Core.Modules;
using DotNetCloud.Core.Server.Grpc.Services;
using DotNetCloud.Core.Server.ModuleLoading;
using DotNetCloud.Core.Server.Services;
using DotNetCloud.Core.Server.Tests.Consent;
using DotNetCloud.Core.Server.Tests.Services;
using DotNetCloud.Core.Services.ModuleApis;
using Grpc.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace DotNetCloud.Core.Server.Tests.Grpc;

/// <summary>
/// Tests for the <c>ExecuteAdminOperation</c> RPC on the canonical module API: the acting user
/// comes from the verified assertion, the request arguments map onto the typed operation, and
/// result statuses are translated for the module.
/// </summary>
[TestClass]
public class ModuleApiAdminOperationRpcTests
{
    private const string ModuleId = "dotnetcloud.ai";
    private static readonly Guid UserId = Guid.CreateVersion7();

    [TestMethod]
    public async Task ExecuteAdminOperation_ForwardsAssertedUserAndTypedRequest()
    {
        var harness = new Harness();
        Guid? actingUser = null;
        AdminOperationRequest? captured = null;
        harness.Admin
            .Setup(a => a.ExecuteAsync(
                It.IsAny<Guid>(),
                It.IsAny<AdminOperationRequest>(),
                It.IsAny<CancellationToken>()))
            .Callback<Guid, AdminOperationRequest, CancellationToken>((user, request, _) =>
            {
                actingUser = user;
                captured = request;
            })
            .ReturnsAsync(AdminOperationResult.Success(AdminOperationNames.ModuleRestart, "restarted"));
        var conversationId = Guid.CreateVersion7();

        var response = await harness.Service.ExecuteAdminOperation(
            new Api.ExecuteAdminOperationRequest
            {
                Operation = AdminOperationNames.ModuleRestart,
                TargetModuleId = "dotnetcloud.files",
                ConversationId = conversationId.ToString()
            },
            UserContext("/dotnetcloud.moduleapi.v1.ModuleApi/ExecuteAdminOperation"));

        Assert.IsTrue(response.Succeeded);
        Assert.AreEqual(Api.AdminOperationResultStatus.Succeeded, response.Status);
        Assert.AreEqual("restarted", response.Output);
        Assert.AreEqual(UserId, actingUser);
        Assert.IsNotNull(captured);
        Assert.AreEqual(AdminOperationNames.ModuleRestart, captured.Operation);
        Assert.AreEqual("dotnetcloud.files", captured.ModuleId);
        Assert.AreEqual(conversationId, captured.ConversationId);
    }

    [TestMethod]
    public async Task ExecuteAdminOperation_ForwardsComponentArgument()
    {
        var harness = new Harness();
        AdminOperationRequest? captured = null;
        harness.Admin
            .Setup(a => a.ExecuteAsync(
                It.IsAny<Guid>(),
                It.IsAny<AdminOperationRequest>(),
                It.IsAny<CancellationToken>()))
            .Callback<Guid, AdminOperationRequest, CancellationToken>((_, request, _) => captured = request)
            .ReturnsAsync(AdminOperationResult.Success(AdminOperationNames.ComponentStatus, "Database: Healthy"));

        var response = await harness.Service.ExecuteAdminOperation(
            new Api.ExecuteAdminOperationRequest
            {
                Operation = AdminOperationNames.ComponentStatus,
                Component = "database"
            },
            UserContext("/dotnetcloud.moduleapi.v1.ModuleApi/ExecuteAdminOperation"));

        Assert.IsTrue(response.Succeeded);
        Assert.IsNotNull(captured);
        Assert.AreEqual(AdminOperationNames.ComponentStatus, captured.Operation);
        Assert.AreEqual("database", captured.Component);
    }

    [TestMethod]
    public async Task ExecuteAdminOperation_ForbiddenResult_MapsStatusAndMessage()
    {
        var harness = new Harness();
        harness.Admin
            .Setup(a => a.ExecuteAsync(
                It.IsAny<Guid>(),
                It.IsAny<AdminOperationRequest>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(AdminOperationResult.Denied(
                AdminOperationNames.ModuleList,
                AdminOperationStatus.Forbidden,
                "The Administrator role is required."));

        var response = await harness.Service.ExecuteAdminOperation(
            new Api.ExecuteAdminOperationRequest { Operation = AdminOperationNames.ModuleList },
            UserContext("/dotnetcloud.moduleapi.v1.ModuleApi/ExecuteAdminOperation"));

        Assert.IsFalse(response.Succeeded);
        Assert.AreEqual(Api.AdminOperationResultStatus.Forbidden, response.Status);
        Assert.AreEqual("The Administrator role is required.", response.ErrorMessage);
    }

    [TestMethod]
    public async Task ExecuteAdminOperation_ModuleScopedCall_IsRejectedAsUnauthenticated()
    {
        var harness = new Harness();
        harness.Admin
            .Setup(a => a.ExecuteAsync(
                It.IsAny<Guid>(),
                It.IsAny<AdminOperationRequest>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(AdminOperationResult.Denied(
                AdminOperationNames.ModuleList,
                AdminOperationStatus.Forbidden,
                "The Administrator role is required."));
        var context = UserContext("/dotnetcloud.moduleapi.v1.ModuleApi/ExecuteAdminOperation");
        context.UserState["CallerContext"] = CallerContext.CreateSystemContext();

        var ex = await Assert.ThrowsExactlyAsync<RpcException>(
            () => harness.Service.ExecuteAdminOperation(
                new Api.ExecuteAdminOperationRequest { Operation = AdminOperationNames.ModuleList },
                context));

        Assert.AreEqual(StatusCode.Unauthenticated, ex.StatusCode);
        harness.Admin.Verify(
            a => a.ExecuteAsync(
                It.IsAny<Guid>(),
                It.IsAny<AdminOperationRequest>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [TestMethod]
    public async Task ExecuteAdminOperation_NotWired_ThrowsUnimplemented()
    {
        var harness = new Harness(includeAdminOperations: false);

        var ex = await Assert.ThrowsExactlyAsync<RpcException>(
            () => harness.Service.ExecuteAdminOperation(
                new Api.ExecuteAdminOperationRequest { Operation = AdminOperationNames.ModuleList },
                UserContext("/dotnetcloud.moduleapi.v1.ModuleApi/ExecuteAdminOperation")));

        Assert.AreEqual(StatusCode.Unimplemented, ex.StatusCode);
    }

    private static TestServerCallContext UserContext(string method)
    {
        var context = new TestServerCallContext(method, []);
        context.UserState["ModuleId"] = ModuleId;
        context.UserState["CallerContext"] = new CallerContext(UserId, [], CallerType.User);
        return context;
    }

    private sealed class Harness
    {
        public Harness(bool includeAdminOperations = true)
        {
            var services = new ServiceCollection();
            services.AddScoped(_ => Files.Object);
            var provider = services.BuildServiceProvider();

            var manifests = new ModuleManifestRegistry();
            manifests.Record(ModuleId, new ModuleManifestData
            {
                Id = ModuleId,
                Name = "AI Assistant",
                Version = "2.0.4",
                ManifestVersion = 2,
                UserConsentScopes = [ModuleScopes.FilesRead]
            });

            var policy = ConsentTestDoubles.Policy(
                manifests,
                new ConsentTestDoubles.GrantingConsentService([ModuleScopes.FilesRead]));

            var fileAccess = new ModuleFileAccessService(
                provider.GetRequiredService<IServiceScopeFactory>(),
                policy,
                manifests,
                NullLogger<ModuleFileAccessService>.Instance);

            var legacy = new Mock<CoreCapabilitiesServiceImpl>(
                NullLogger<CoreCapabilitiesServiceImpl>.Instance,
                provider,
                null!,
                null!,
                ConsentTestDoubles.NoConsent());

            Service = new ModuleApiV1Service(
                legacy.Object,
                new ModuleHealthRegistry(TimeProvider.System),
                policy,
                fileAccess,
                NullLogger<ModuleApiV1Service>.Instance,
                adminOperations: includeAdminOperations ? Admin.Object : null);
        }

        public Mock<IFilesApiClient> Files { get; } = new();

        public Mock<IAdminOperations> Admin { get; } = new();

        public ModuleApiV1Service Service { get; }
    }
}
