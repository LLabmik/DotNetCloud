using System.Text.Json;
using DotNetCloud.Core.Grpc;
using DotNetCloud.Modules.AI.Data.Services;
using DotNetCloud.Modules.AI.Services;
using DotNetCloud.Modules.Sdk.Api;
using Grpc.Core;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace DotNetCloud.Modules.AI.Tests;

/// <summary>
/// Tests for the administration tool: admin-mode + role gating, the two-phase confirmation for
/// mutating operations, allowlist validation and core error translation.
/// </summary>
[TestClass]
public class AdminOperationsToolTests
{
    private static readonly Guid AdminId = Guid.CreateVersion7();
    private static readonly Guid UserId = Guid.CreateVersion7();

    private static JsonElement Args(object value) =>
        JsonDocument.Parse(JsonSerializer.Serialize(value)).RootElement.Clone();

    private static Mock<IModuleUserAssertionAccessor> Assertions(Guid? asserted) 
    {
        var accessor = new Mock<IModuleUserAssertionAccessor>();
        accessor.Setup(a => a.GetCurrentUserId()).Returns(asserted);
        return accessor;
    }

    private static Mock<IDncModuleApi> CoreApi(Guid userId, params string[] roles)
    {
        var core = new Mock<IDncModuleApi>();
        core.Setup(api => api.GetCurrentUserAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DncCurrentUser(userId.ToString(), "User", string.Empty, "en-US", "UTC", roles));
        return core;
    }

    private static AdminOperationsTool Tool(Mock<IDncModuleApi> core, Guid? asserted = null)
        => new(core.Object, Assertions(asserted).Object, NullLogger<AdminOperationsTool>.Instance);

    // ── availability ─────────────────────────────────────────────────────────

    [TestMethod]
    public async Task IsAvailableAsync_AdminModeAndAdministratorRole_IsAvailable()
    {
        var tool = Tool(CoreApi(AdminId, "Administrator"), AdminId);

        Assert.IsTrue(await tool.IsAvailableAsync(new AiToolRequestContext { UserId = AdminId, Mode = "admin" }));
    }

    [TestMethod]
    public async Task IsAvailableAsync_NormalMode_EvenForAdministrator_IsNotAvailable()
    {
        var tool = Tool(CoreApi(AdminId, "Administrator"), AdminId);

        Assert.IsFalse(await tool.IsAvailableAsync(new AiToolRequestContext { UserId = AdminId, Mode = "normal" }));
    }

    [TestMethod]
    public async Task IsAvailableAsync_AdminModeWithoutAdministratorRole_IsNotAvailable()
    {
        var tool = Tool(CoreApi(UserId, "User"), UserId);

        Assert.IsFalse(await tool.IsAvailableAsync(new AiToolRequestContext { UserId = UserId, Mode = "admin" }));
    }

    [TestMethod]
    public async Task IsAvailableAsync_AssertionMismatch_IsNotAvailable()
    {
        var tool = Tool(CoreApi(AdminId, "Administrator"), asserted: UserId);

        Assert.IsFalse(await tool.IsAvailableAsync(new AiToolRequestContext { UserId = AdminId, Mode = "admin" }));
    }

    [TestMethod]
    public async Task IsAvailableAsync_ResolvedUserDiffers_IsNotAvailable()
    {
        var tool = Tool(CoreApi(UserId, "Administrator"), asserted: AdminId);

        Assert.IsFalse(await tool.IsAvailableAsync(new AiToolRequestContext { UserId = AdminId, Mode = "admin" }));
    }

    [TestMethod]
    public async Task FileTools_InAdminMode_AreNotAvailable()
    {
        var core = new Mock<IDncModuleApi>();
        var tool = new FilesListTool(
            core.Object,
            Assertions(AdminId).Object,
            NullLogger<FilesListTool>.Instance);

        Assert.IsFalse(await tool.IsAvailableAsync(new AiToolRequestContext { UserId = AdminId, Mode = "admin" }));
        Assert.IsTrue(await tool.IsAvailableAsync(new AiToolRequestContext { UserId = AdminId, Mode = "normal" }));
    }

    // ── execution ───────────────────────────────────────────────────────────

    [TestMethod]
    public async Task ExecuteAsync_ReadOnlyOperation_CallsCoreWithScrubbedResult()
    {
        var core = CoreApi(AdminId, "Administrator");
        core.Setup(api => api.ExecuteAdminOperationAsync("version", null, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DncAdminOperationResult(true, "2.0.4", string.Empty, string.Empty, 12));

        var result = await Tool(core, AdminId).ExecuteAsync(
            AdminId,
            Args(new { operation = "version" }),
            CancellationToken.None);

        Assert.IsFalse(result.IsError);
        StringAssert.Contains(result.Content, "2.0.4");
        StringAssert.Contains(result.Content, "\"success\":true");
        core.Verify(
            api => api.ExecuteAdminOperationAsync("version", null, null, It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [TestMethod]
    public async Task ExecuteAsync_MutatingOperation_ReturnsConfirmationProposalAndNeverCallsCore()
    {
        var core = CoreApi(AdminId, "Administrator");

        var result = await Tool(core, AdminId).ExecuteAsync(
            AdminId,
            Args(new { operation = "module.restart", module = "dotnetcloud.notes" }),
            CancellationToken.None);

        Assert.IsFalse(result.IsError, "a proposal is not an error; the model reports it to the user");
        StringAssert.Contains(result.Content, "\"status\":\"confirmation_required\"");
        StringAssert.Contains(result.Content, "module.restart");
        StringAssert.Contains(result.Content, "dotnetcloud.notes");
        core.Verify(
            api => api.ExecuteAdminOperationAsync(It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<int?>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [TestMethod]
    public async Task ExecuteAsync_NonAdministrator_ReturnsAdminRequiredWithoutCallingCore()
    {
        var core = CoreApi(UserId, "User");

        var result = await Tool(core, UserId).ExecuteAsync(
            UserId,
            Args(new { operation = "version" }),
            CancellationToken.None);

        Assert.IsTrue(result.IsError);
        StringAssert.Contains(result.Content, "ADMIN_REQUIRED");
        core.Verify(
            api => api.ExecuteAdminOperationAsync(It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<int?>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [TestMethod]
    public async Task ExecuteAsync_UnknownOperation_ReturnsErrorWithoutCallingCore()
    {
        var core = CoreApi(AdminId, "Administrator");

        var result = await Tool(core, AdminId).ExecuteAsync(
            AdminId,
            Args(new { operation = "backup.restore" }),
            CancellationToken.None);

        Assert.IsTrue(result.IsError);
        StringAssert.Contains(result.Content, "UNKNOWN_OPERATION");
        core.Verify(
            api => api.ExecuteAdminOperationAsync(It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<int?>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [TestMethod]
    public async Task ExecuteAsync_ModuleOperationMissingModule_ReturnsInvalidArguments()
    {
        var core = CoreApi(AdminId, "Administrator");

        var result = await Tool(core, AdminId).ExecuteAsync(
            AdminId,
            Args(new { operation = "module.info" }),
            CancellationToken.None);

        Assert.IsTrue(result.IsError);
        StringAssert.Contains(result.Content, "INVALID_ARGUMENTS");
    }

    [TestMethod]
    public async Task ExecuteAsync_OperationRefusedByCore_ReturnsStableErrorCode()
    {
        var core = CoreApi(AdminId, "Administrator");
        core.Setup(api => api.ExecuteAdminOperationAsync("module.info", "dotnetcloud.notes", null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DncAdminOperationResult(
                false,
                string.Empty,
                "REFUSED",
                "The operation is refused by policy.",
                5));

        var result = await Tool(core, AdminId).ExecuteAsync(
            AdminId,
            Args(new { operation = "module.info", module = "dotnetcloud.notes" }),
            CancellationToken.None);

        Assert.IsTrue(result.IsError);
        StringAssert.Contains(result.Content, "REFUSED");
    }

    [TestMethod]
    public async Task ExecuteAsync_CoreRefusesNonAdministrator_ReturnsAdminRequired()
    {
        var core = CoreApi(AdminId, "Administrator");
        core.Setup(api => api.ExecuteAdminOperationAsync("version", null, null, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new RpcException(
                new Status(StatusCode.PermissionDenied, "Administrator role is required."),
                new Metadata { { "error-code", "ADMIN_REQUIRED" } }));

        var result = await Tool(core, AdminId).ExecuteAsync(
            AdminId,
            Args(new { operation = "version" }),
            CancellationToken.None);

        Assert.IsTrue(result.IsError);
        StringAssert.Contains(result.Content, "ADMIN_REQUIRED");
    }

    [TestMethod]
    public async Task ExecuteAsync_CapabilityNotGranted_ReturnsCapabilityNotGranted()
    {
        var core = CoreApi(AdminId, "Administrator");
        core.Setup(api => api.ExecuteAdminOperationAsync("version", null, null, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new RpcException(
                new Status(StatusCode.PermissionDenied, "Capability not granted."),
                new Metadata { { "error-code", "CAP_NOT_GRANTED" } }));

        var result = await Tool(core, AdminId).ExecuteAsync(
            AdminId,
            Args(new { operation = "version" }),
            CancellationToken.None);

        Assert.IsTrue(result.IsError);
        StringAssert.Contains(result.Content, "CAPABILITY_NOT_GRANTED");
    }

    [TestMethod]
    public async Task ExecuteAsync_HangingCoreCall_TimesOut()
    {
        var original = AdminOperationRunner.OperationTimeout;
        AdminOperationRunner.OperationTimeout = TimeSpan.FromMilliseconds(50);
        try
        {
            var core = CoreApi(AdminId, "Administrator");
            core.Setup(api => api.ExecuteAdminOperationAsync("version", null, null, It.IsAny<CancellationToken>()))
                .Returns(async (string _, string? _, int? _, CancellationToken ct) =>
                {
                    await Task.Delay(Timeout.Infinite, ct);
                    return new DncAdminOperationResult(true, string.Empty, string.Empty, string.Empty, 0);
                });

            var result = await Tool(core, AdminId).ExecuteAsync(
                AdminId,
                Args(new { operation = "version" }),
                CancellationToken.None);

            Assert.IsTrue(result.IsError);
            StringAssert.Contains(result.Content, "TIMEOUT");
        }
        finally
        {
            AdminOperationRunner.OperationTimeout = original;
        }
    }
}
