using Api = DotNetCloud.Core.Grpc.ModuleApi.V1;
using DotNetCloud.Admin.Operations;
using DotNetCloud.Core.Admin;
using DotNetCloud.Core.Authorization;
using DotNetCloud.Core.Capabilities;
using DotNetCloud.Core.Constants;
using DotNetCloud.Core.Data.Entities.Identity;
using DotNetCloud.Core.Modules;
using DotNetCloud.Core.Server.Grpc.Services;
using DotNetCloud.Core.Server.ModuleLoading;
using DotNetCloud.Core.Server.Services;
using DotNetCloud.Core.Server.Tests.Consent;
using DotNetCloud.Core.Server.Tests.Services;
using DotNetCloud.Core.Services.ModuleApis;
using Grpc.Core;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace DotNetCloud.Core.Server.Tests.Grpc;

/// <summary>
/// Tests for <c>ExecuteAdminOperation</c> on the canonical module API: the acting user must hold
/// the Administrator role on every call, every call (including refusals) is audited, a hanging
/// operation is bounded by the timeout, and the validated invocation reaches the operations service.
/// </summary>
[TestClass]
public class ModuleApiAdminOperationRpcTests
{
    private const string ModuleId = "dotnetcloud.ai";
    private const string Method = "/dotnetcloud.moduleapi.v1.ModuleApi/ExecuteAdminOperation";

    private static readonly Guid UserId = Guid.CreateVersion7();
    private static readonly Guid AdminUserId = Guid.CreateVersion7();

    [TestMethod]
    public async Task ExecuteAdminOperation_NoUserAssertion_ThrowsUnauthenticated()
    {
        var harness = new Harness();
        var context = new TestServerCallContext(Method, []);
        context.UserState["ModuleId"] = ModuleId;
        context.UserState["CallerContext"] = CallerContext.CreateSystemContext();

        var ex = await Assert.ThrowsExactlyAsync<RpcException>(
            () => harness.Service.ExecuteAdminOperation(
                new Api.ExecuteAdminOperationRequest { Operation = "version" },
                context));

        Assert.AreEqual(StatusCode.Unauthenticated, ex.StatusCode);
        harness.Admin.VerifyNoOtherCalls();
        Assert.AreEqual(0, harness.Entries.Count);
    }

    [TestMethod]
    public async Task ExecuteAdminOperation_NonAdministrator_ThrowsPermissionDeniedAndAuditsRefusal()
    {
        var harness = new Harness { IsAdmin = false };

        var ex = await Assert.ThrowsExactlyAsync<RpcException>(
            () => harness.Service.ExecuteAdminOperation(
                new Api.ExecuteAdminOperationRequest { Operation = "version" },
                UserContext()));

        Assert.AreEqual(StatusCode.PermissionDenied, ex.StatusCode, "a non-admin is refused with 403");
        Assert.AreEqual("ADMIN_REQUIRED", ex.Trailers.GetValue("error-code"));
        harness.Admin.VerifyNoOtherCalls();

        var entry = harness.Entries.Single();
        Assert.AreEqual(AuditAction.AdminOperationDenied, entry.Action);
        StringAssert.Contains(entry.Description, "outcome=denied:not-administrator");
    }

    [TestMethod]
    public async Task ExecuteAdminOperation_Administrator_ReadOnlyOperation_ReturnsOutput()
    {
        var harness = new Harness { IsAdmin = true };
        harness.Admin
            .Setup(service => service.ExecuteAsync(
                It.Is<AdminOperationInvocation>(invocation =>
                    invocation.Operation == "version" && invocation.ModuleId == null),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(AdminOperationResult.Ok("2.0.4"));

        var response = await harness.Service.ExecuteAdminOperation(
            new Api.ExecuteAdminOperationRequest { Operation = "version" },
            UserContext(AdminUserId));

        Assert.IsTrue(response.Success);
        Assert.AreEqual("2.0.4", response.Output);
        Assert.AreEqual(string.Empty, response.ErrorCode);

        var entry = harness.Entries.Single();
        Assert.AreEqual(AuditAction.AdminOperationExecuted, entry.Action);
        Assert.AreEqual(AdminUserId, entry.Caller.UserId);
        StringAssert.Contains(entry.Description, "operation=version");
        StringAssert.Contains(entry.Description, "outcome=ok");
    }

    [TestMethod]
    public async Task ExecuteAdminOperation_Administrator_MutatingOperation_PassesModuleAndLines()
    {
        var harness = new Harness { IsAdmin = true };
        harness.Admin
            .Setup(service => service.ExecuteAsync(
                It.Is<AdminOperationInvocation>(invocation =>
                    invocation.Operation == "module.restart"
                    && invocation.ModuleId == "dotnetcloud.notes"),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(AdminOperationResult.Ok("restart requested"));

        var response = await harness.Service.ExecuteAdminOperation(
            new Api.ExecuteAdminOperationRequest
            {
                Operation = "module.restart",
                TargetModuleId = "dotnetcloud.notes",
            },
            UserContext(AdminUserId));

        Assert.IsTrue(response.Success);
        Assert.AreEqual("restart requested", response.Output);
        harness.Admin.Verify(
            service => service.ExecuteAsync(
                It.Is<AdminOperationInvocation>(invocation =>
                    invocation.Operation == "module.restart"
                    && invocation.ModuleId == "dotnetcloud.notes"
                    && invocation.Lines == null),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [TestMethod]
    public async Task ExecuteAdminOperation_OperationRefused_ReturnsStableCodeAndAuditsFailure()
    {
        var harness = new Harness { IsAdmin = true };
        harness.Admin
            .Setup(service => service.ExecuteAsync(It.IsAny<AdminOperationInvocation>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(AdminOperationResult.Error(
                AdminOperationResult.Refused,
                "Module 'dotnetcloud.files' is architecturally required and cannot be stopped."));

        var response = await harness.Service.ExecuteAdminOperation(
            new Api.ExecuteAdminOperationRequest { Operation = "module.stop", TargetModuleId = "dotnetcloud.files" },
            UserContext(AdminUserId));

        Assert.IsFalse(response.Success);
        Assert.AreEqual("REFUSED", response.ErrorCode);
        StringAssert.Contains(response.ErrorMessage, "architecturally required");

        var entry = harness.Entries.Single();
        Assert.AreEqual(AuditAction.AdminOperationDenied, entry.Action);
        StringAssert.Contains(entry.Description, "outcome=error:REFUSED");
    }

    [TestMethod]
    public async Task ExecuteAdminOperation_HangingOperation_TimesOutAtTheBound()
    {
        var harness = new Harness { IsAdmin = true };
        harness.Service.AdminOperationTimeout = TimeSpan.FromMilliseconds(50);
        harness.Admin
            .Setup(service => service.ExecuteAsync(It.IsAny<AdminOperationInvocation>(), It.IsAny<CancellationToken>()))
            .Returns(async (AdminOperationInvocation _, CancellationToken ct) =>
            {
                await Task.Delay(Timeout.Infinite, ct);
                return AdminOperationResult.Ok(string.Empty);
            });

        var response = await harness.Service.ExecuteAdminOperation(
            new Api.ExecuteAdminOperationRequest { Operation = "logs.tail", Lines = 10 },
            UserContext(AdminUserId));

        Assert.IsFalse(response.Success);
        Assert.AreEqual("TIMEOUT", response.ErrorCode);
        Assert.AreEqual(string.Empty, response.Output);

        var entry = harness.Entries.Single();
        Assert.AreEqual(AuditAction.AdminOperationDenied, entry.Action);
        StringAssert.Contains(entry.Description, "outcome=error:TIMEOUT");
    }

    [TestMethod]
    public async Task ExecuteAdminOperation_NotWired_ThrowsUnimplemented()
    {
        var harness = new Harness(includeAdminOperations: false);

        var ex = await Assert.ThrowsExactlyAsync<RpcException>(
            () => harness.Service.ExecuteAdminOperation(
                new Api.ExecuteAdminOperationRequest { Operation = "version" },
                UserContext(AdminUserId)));

        Assert.AreEqual(StatusCode.Unimplemented, ex.StatusCode);
    }

    private static TestServerCallContext UserContext(Guid? userId = null)
    {
        var context = new TestServerCallContext(Method, []);
        context.UserState["ModuleId"] = ModuleId;
        context.UserState["CallerContext"] = new CallerContext(
            userId ?? UserId,
            [],
            CallerType.User);
        return context;
    }

    private sealed class Harness
    {
        public Harness(bool includeAdminOperations = true)
        {
            var userManagerStore = new Mock<IUserStore<ApplicationUser>>();
            UserManager = new Mock<UserManager<ApplicationUser>>(
                userManagerStore.Object, null!, null!, null!, null!, null!, null!, null!, null!);

            UserManager
                .Setup(manager => manager.FindByIdAsync(It.IsAny<string>()))
                .ReturnsAsync((string id) => new ApplicationUser { Id = Guid.Parse(id), UserName = "user", DisplayName = "User" });
            UserManager
                .Setup(manager => manager.IsInRoleAsync(It.IsAny<ApplicationUser>(), It.IsAny<string>()))
                .ReturnsAsync((ApplicationUser _, string role) =>
                    IsAdmin && string.Equals(role, SystemRoleNames.Administrator, StringComparison.Ordinal));

            Audit
                .Setup(logger => logger.LogAsync(It.IsAny<AuditEntry>(), It.IsAny<CancellationToken>()))
                .Callback((AuditEntry entry, CancellationToken _) => Entries.Add(entry))
                .Returns(Task.CompletedTask);

            var services = new ServiceCollection();
            services.AddScoped(_ => UserManager.Object);
            services.AddScoped(_ => Audit.Object);
            var provider = services.BuildServiceProvider();

            var manifests = new ModuleManifestRegistry();
            manifests.Record(ModuleId, new ModuleManifestData
            {
                Id = ModuleId,
                Name = "AI Assistant",
                Version = "2.0.4",
                ManifestVersion = 2,
            });

            var policy = ConsentTestDoubles.Policy(manifests, new ConsentTestDoubles.FakeConsentService([]));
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
                policy);

            Service = new ModuleApiV1Service(
                legacy.Object,
                new ModuleHealthRegistry(TimeProvider.System),
                policy,
                fileAccess,
                NullLogger<ModuleApiV1Service>.Instance,
                media: null,
                shareLinks: null,
                scopeFactory: provider.GetRequiredService<IServiceScopeFactory>(),
                adminOperations: includeAdminOperations ? Admin.Object : null);
        }

        public bool IsAdmin { get; set; } = true;

        public Mock<IAdminOperationsService> Admin { get; } = new();

        public Mock<UserManager<ApplicationUser>> UserManager { get; private set; } = null!;

        public Mock<IAuditLogger> Audit { get; } = new();

        public List<AuditEntry> Entries { get; } = [];

        public ModuleApiV1Service Service { get; }
    }
}
