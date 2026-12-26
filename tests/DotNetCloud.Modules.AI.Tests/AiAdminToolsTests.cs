using System.Text.Json;
using DotNetCloud.Core.AI;
using DotNetCloud.Core.Authorization;
using DotNetCloud.Core.Capabilities;
using DotNetCloud.Core.Errors;
using DotNetCloud.Modules.AI.Data;
using DotNetCloud.Modules.AI.Data.Services;
using DotNetCloud.Modules.AI.Data.Services.Tools;
using DotNetCloud.Modules.AI.Models;
using DotNetCloud.Modules.AI.Services;
using DotNetCloud.Modules.Sdk.Api;
using Grpc.Core;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using AuditAction = DotNetCloud.Core.Capabilities.AuditAction;
using AuditEntry = DotNetCloud.Core.Capabilities.AuditEntry;

namespace DotNetCloud.Modules.AI.Tests;

/// <summary>
/// Tests for the Phase 8 administration tools: mode/role gating, the per-message budget,
/// the confirmation gate for mutating operations, audit rows and the chat-service wiring.
/// </summary>
[TestClass]
public class AiAdminToolsTests
{
    private CallerContext _caller;
    private Guid _conversationId;
    private Mock<IDncModuleApi> _api;
    private Mock<IAiAdminConfirmationService> _confirmations;
    private List<AuditEntry> _auditEntries;
    private Mock<IAuditLogger> _auditLogger;

    [TestInitialize]
    public void Setup()
    {
        _caller = new CallerContext(Guid.CreateVersion7(), [], CallerType.User);
        _conversationId = Guid.CreateVersion7();
        _api = new Mock<IDncModuleApi>();
        _confirmations = new Mock<IAiAdminConfirmationService>();

        _auditEntries = [];
        _auditLogger = new Mock<IAuditLogger>();
        _auditLogger
            .Setup(a => a.LogAsync(It.IsAny<AuditEntry>(), It.IsAny<CancellationToken>()))
            .Callback<AuditEntry, CancellationToken>((entry, _) => _auditEntries.Add(entry))
            .Returns(Task.CompletedTask);
    }

    [TestMethod]
    public void AdminTool_InChatMode_IsUnavailableEvenForAdministrator()
    {
        var tool = CreateModuleTool();

        Assert.IsFalse(tool.IsAvailable(Context(ConversationModes.Chat, isAdmin: true)));
        Assert.IsTrue(tool.IsAvailable(Context(ConversationModes.Admin, isAdmin: true)));
    }

    [TestMethod]
    public void AdminTool_InAdminMode_IsUnavailableWithoutAdministratorRole()
    {
        var tool = CreateModuleTool();

        Assert.IsFalse(tool.IsAvailable(Context(ConversationModes.Admin, isAdmin: false)));
    }

    [TestMethod]
    public async Task AdminReadTool_ModuleList_CallsCoreAndReturnsOutput()
    {
        _api.Setup(a => a.ExecuteAdminOperationAsync(It.IsAny<DncAdminOperationRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DncAdminOperationResult(true, "Succeeded", "Module ID | Version", null));
        var tool = CreateModuleTool();

        var result = await tool.ExecuteAsync(Context(), Parse("""{"operation":"module.list"}"""));

        Assert.IsFalse(result.IsError);
        Assert.AreEqual("Module ID | Version", result.Content);
        _api.Verify(
            a => a.ExecuteAdminOperationAsync(
                It.Is<DncAdminOperationRequest>(r =>
                    r.Operation == AdminOperationNames.ModuleList
                    && r.ModuleId == null
                    && r.ConversationId == _conversationId.ToString()),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [TestMethod]
    public async Task AdminReadTool_NamedModuleOperation_RequiresModuleId()
    {
        var tool = CreateModuleTool();

        var result = await tool.ExecuteAsync(Context(), Parse("""{"operation":"module.info"}"""));

        Assert.IsTrue(result.IsError);
        StringAssert.Contains(result.Content, "moduleId");
        _api.Verify(
            a => a.ExecuteAdminOperationAsync(It.IsAny<DncAdminOperationRequest>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [TestMethod]
    public async Task AdminReadTool_Budget_AllowsThreePerMessage()
    {
        var calls = 0;
        _api.Setup(a => a.ExecuteAdminOperationAsync(It.IsAny<DncAdminOperationRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() =>
            {
                calls++;
                return new DncAdminOperationResult(true, "Succeeded", "ok", null);
            });
        var budget = new AiAdminOperationBudget(AdminOperationLimits.MaxOperationsPerMessage);
        var tool = CreateModuleTool();
        var context = Context(budget: budget);

        for (var i = 0; i < AdminOperationLimits.MaxOperationsPerMessage; i++)
        {
            var allowed = await tool.ExecuteAsync(context, Parse("""{"operation":"module.list"}"""));
            Assert.IsFalse(allowed.IsError);
        }

        var refused = await tool.ExecuteAsync(context, Parse("""{"operation":"module.list"}"""));

        Assert.IsTrue(refused.IsError);
        StringAssert.Contains(refused.Content, "At most 3");
        Assert.AreEqual(AdminOperationLimits.MaxOperationsPerMessage, calls);
    }

    [TestMethod]
    public async Task AdminReadTool_InvalidOperation_DoesNotConsumeBudget()
    {
        _api.Setup(a => a.ExecuteAdminOperationAsync(It.IsAny<DncAdminOperationRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DncAdminOperationResult(true, "Succeeded", "ok", null));
        var budget = new AiAdminOperationBudget(AdminOperationLimits.MaxOperationsPerMessage);
        var tool = CreateModuleTool();
        var context = Context(budget: budget);

        var missing = await tool.ExecuteAsync(context, Parse("""{}"""));
        var bareKey = await tool.ExecuteAsync(context, Parse("""{"status":"status"}"""));

        Assert.IsTrue(missing.IsError);
        Assert.IsTrue(bareKey.IsError);
        Assert.AreEqual(0, budget.Used, "malformed calls must not use up the operation budget");

        for (var i = 0; i < AdminOperationLimits.MaxOperationsPerMessage; i++)
        {
            var allowed = await tool.ExecuteAsync(context, Parse("""{"operation":"module.list"}"""));
            Assert.IsFalse(allowed.IsError);
        }
    }

    [TestMethod]
    public async Task AdminReadTool_MissingOperation_NamesArgumentAndAllowedOperations()
    {
        var tool = CreateModuleTool();

        var result = await tool.ExecuteAsync(Context(), Parse("""{}"""));

        Assert.IsTrue(result.IsError);
        StringAssert.Contains(result.Content, "\"operation\"");
        StringAssert.Contains(result.Content, "module.list");
        StringAssert.Contains(result.Content, "admin.cli.help");
    }

    [TestMethod]
    public async Task AdminSystemTool_BareOperationKey_ResolvesOperation()
    {
        _api.Setup(a => a.ExecuteAdminOperationAsync(It.IsAny<DncAdminOperationRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DncAdminOperationResult(true, "Succeeded", "Healthy", null));
        var tool = new AiAdminSystemTool(
            _api.Object,
            _confirmations.Object,
            NullLogger<AiAdminSystemTool>.Instance);

        var result = await tool.ExecuteAsync(Context(), Parse("""{"status":"status"}"""));

        Assert.IsFalse(result.IsError);
        _api.Verify(
            a => a.ExecuteAdminOperationAsync(
                It.Is<DncAdminOperationRequest>(r => r.Operation == AdminOperationNames.Status),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [TestMethod]
    public async Task AdminHelpTool_DoesNotConsumeBudget()
    {
        var budget = new AiAdminOperationBudget(AdminOperationLimits.MaxOperationsPerMessage);
        var tool = new AdminCliHelpTool(_api.Object, NullLogger<AdminCliHelpTool>.Instance);

        var result = await tool.ExecuteAsync(Context(budget: budget), Parse("""{}"""));

        Assert.IsFalse(result.IsError);
        Assert.AreEqual(0, budget.Used);
    }

    [TestMethod]
    public async Task AdminReadTool_CapabilityNotGrantedRpc_ReturnsCapabilityMessage()
    {
        _api.Setup(a => a.ExecuteAdminOperationAsync(It.IsAny<DncAdminOperationRequest>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new RpcException(
                new Status(
                    StatusCode.PermissionDenied,
                    "[CAP_NOT_GRANTED] Capability 'IAdminOperations' is not granted for module 'dotnetcloud.ai'."),
                new Metadata { { "error-code", ErrorCodes.CapabilityNotGranted } }));
        var tool = CreateModuleTool();

        var result = await tool.ExecuteAsync(Context(), Parse("""{"operation":"module.list"}"""));

        Assert.IsTrue(result.IsError);
        Assert.AreEqual(AiAdminToolDefinitions.CapabilityNotGrantedMessage, result.Content);
        StringAssert.Contains(result.Content, "IAdminOperations");
    }

    [TestMethod]
    public async Task AdminReadTool_PermissionDeniedWithoutCapabilityCode_RequiresAdminRole()
    {
        _api.Setup(a => a.ExecuteAdminOperationAsync(It.IsAny<DncAdminOperationRequest>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new RpcException(new Status(StatusCode.PermissionDenied, "Administrator role is required.")));
        var tool = CreateModuleTool();

        var result = await tool.ExecuteAsync(Context(), Parse("""{"operation":"module.list"}"""));

        Assert.IsTrue(result.IsError);
        StringAssert.Contains(result.Content, "Administrator role");
    }

    [TestMethod]
    public async Task AdminReadTool_CapabilityNotGranted_ReturnsClearMessage()
    {
        _api.Setup(a => a.ExecuteAdminOperationAsync(It.IsAny<DncAdminOperationRequest>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new DncModuleApiException("CAP_NOT_GRANTED", "denied", 403));
        var tool = CreateModuleTool();

        var result = await tool.ExecuteAsync(Context(), Parse("""{"operation":"module.list"}"""));

        Assert.IsTrue(result.IsError);
        Assert.AreEqual(AiAdminToolDefinitions.CapabilityNotGrantedMessage, result.Content);
    }

    [TestMethod]
    public async Task AdminReadTool_NonAdministrator_RefusedWithoutCallingCore()
    {
        var tool = CreateModuleTool();

        var result = await tool.ExecuteAsync(
            Context(ConversationModes.Admin, isAdmin: false),
            Parse("""{"operation":"module.list"}"""));

        Assert.IsTrue(result.IsError);
        Assert.AreEqual(AiAdminToolDefinitions.AdminRequiredMessage, result.Content);
        _api.Verify(
            a => a.ExecuteAdminOperationAsync(It.IsAny<DncAdminOperationRequest>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [TestMethod]
    public async Task AdminMutatingTool_ProposesWithoutExecuting()
    {
        _confirmations
            .Setup(c => c.ProposeAsync(
                _conversationId,
                _caller.UserId,
                "call-1",
                It.IsAny<AdminOperationRequest>(),
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AiAdminConfirmationProposal(
                Guid.CreateVersion7(),
                "call-1",
                AdminOperationNames.ModuleRestart,
                "Restart module 'dotnetcloud.files'"));
        var tool = CreateModuleTool();
        var context = Context() with { ToolCallId = "call-1" };

        var result = await tool.ExecuteAsync(
            context,
            Parse("""{"operation":"module.restart","moduleId":"dotnetcloud.files"}"""));

        Assert.IsFalse(result.IsError);
        Assert.IsTrue(result.AdminConfirmationRequired);
        Assert.AreEqual("call-1", result.AdminConfirmationId);
        Assert.AreEqual(AdminOperationNames.ModuleRestart, result.AdminOperation);
        Assert.AreEqual("Restart module 'dotnetcloud.files'", result.AdminOperationSummary);
        Assert.AreEqual(AiAdminToolDefinitions.ConfirmationRequiredMessage, result.Content);
        _api.Verify(
            a => a.ExecuteAdminOperationAsync(It.IsAny<DncAdminOperationRequest>(), It.IsAny<CancellationToken>()),
            Times.Never);
        _confirmations.Verify(
            c => c.ProposeAsync(
                _conversationId,
                _caller.UserId,
                "call-1",
                It.Is<AdminOperationRequest>(r =>
                    r.Operation == AdminOperationNames.ModuleRestart
                    && r.ModuleId == "dotnetcloud.files"),
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [TestMethod]
    public async Task AdminMutatingTool_MissingModuleId_ReturnsError()
    {
        var tool = CreateModuleTool();

        var result = await tool.ExecuteAsync(Context(), Parse("""{"operation":"module.stop"}"""));

        Assert.IsTrue(result.IsError);
        StringAssert.Contains(result.Content, "moduleId");
        _confirmations.VerifyNoOtherCalls();
    }

    [TestMethod]
    public void ToolExecutor_AdminSchemas_AreDisjointFromChatTools()
    {
        var fileTool = new StubTool("files.list", ConversationModes.Chat);
        var adminTool = CreateModuleTool();
        var executor = CreateExecutor(fileTool, adminTool);

        var chatDefinitions = executor.GetToolDefinitions(Context(ConversationModes.Chat, isAdmin: true));
        var adminDefinitions = executor.GetToolDefinitions(Context(ConversationModes.Admin, isAdmin: true));
        var nonAdminDefinitions = executor.GetToolDefinitions(Context(ConversationModes.Admin, isAdmin: false));

        CollectionAssert.AreEqual(new[] { "files.list" }, chatDefinitions.Select(d => d.Name).ToArray());
        CollectionAssert.AreEqual(new[] { adminTool.Definition.Name }, adminDefinitions.Select(d => d.Name).ToArray());
        Assert.IsEmpty(nonAdminDefinitions);
    }

    [TestMethod]
    public async Task ConfirmationService_Confirm_ExecutesExactProposalOnceAndUpdatesToolMessage()
    {
        using var db = CreateDb();
        var confirmations = ConfirmationHarness(db);
        var confirmation = await confirmations.ProposeAsync(
            _conversationId,
            _caller.UserId,
            "call-1",
            new AdminOperationRequest
            {
                Operation = AdminOperationNames.ModuleRestart,
                ModuleId = "dotnetcloud.files",
                ConversationId = _conversationId
            },
            "Restart module 'dotnetcloud.files'");
        await SeedToolMessageAsync(db, "call-1");

        var first = await confirmations.ConfirmAsync(_caller, _conversationId, "call-1");
        var second = await confirmations.ConfirmAsync(_caller, _conversationId, "call-1");

        Assert.IsTrue(first.Success);
        Assert.AreEqual("confirmed", first.Status);
        Assert.AreEqual("restarted", first.Output);
        Assert.IsFalse(second.Success);
        _api.Verify(
            a => a.ExecuteAdminOperationAsync(
                It.Is<DncAdminOperationRequest>(r =>
                    r.Operation == AdminOperationNames.ModuleRestart
                    && r.ModuleId == "dotnetcloud.files"
                    && r.ConversationId == _conversationId.ToString()),
                It.IsAny<CancellationToken>()),
            Times.Once);
        var stored = await db.ConversationMessages.SingleAsync(m => m.ToolCallId == "call-1");
        Assert.AreEqual("restarted", stored.Content);
        Assert.IsTrue(_auditEntries.Any(e => e.Action == AuditAction.AdminOperationExecuted));
        Assert.AreEqual("call-1", confirmation.ToolCallId);
    }

    [TestMethod]
    public async Task ConfirmationService_Decline_NeverExecutes()
    {
        using var db = CreateDb();
        var confirmations = ConfirmationHarness(db);
        await confirmations.ProposeAsync(
            _conversationId,
            _caller.UserId,
            "call-1",
            new AdminOperationRequest { Operation = AdminOperationNames.ModuleStop, ModuleId = "dotnetcloud.files" },
            "Stop module 'dotnetcloud.files'");
        await SeedToolMessageAsync(db, "call-1");

        var result = await confirmations.DeclineAsync(_caller, _conversationId, "call-1");

        Assert.IsTrue(result.Success);
        Assert.AreEqual("declined", result.Status);
        _api.Verify(
            a => a.ExecuteAdminOperationAsync(It.IsAny<DncAdminOperationRequest>(), It.IsAny<CancellationToken>()),
            Times.Never);
        var stored = await db.ConversationMessages.SingleAsync(m => m.ToolCallId == "call-1");
        StringAssert.Contains(stored.Content, "declined");
    }

    [TestMethod]
    public async Task ConfirmationService_ForeignUser_IsNotFoundAndAudited()
    {
        using var db = CreateDb();
        var confirmations = ConfirmationHarness(db);
        await confirmations.ProposeAsync(
            _conversationId,
            _caller.UserId,
            "call-1",
            new AdminOperationRequest { Operation = AdminOperationNames.ModuleStart, ModuleId = "dotnetcloud.files" },
            "Start module 'dotnetcloud.files'");
        var other = new CallerContext(Guid.CreateVersion7(), [], CallerType.User);

        var result = await confirmations.ConfirmAsync(other, _conversationId, "call-1");

        // A foreign caller gets the same answer as a nonexistent proposal (no existence oracle).
        Assert.IsTrue(result.IsNotFound);
        _api.Verify(
            a => a.ExecuteAdminOperationAsync(It.IsAny<DncAdminOperationRequest>(), It.IsAny<CancellationToken>()),
            Times.Never);
        Assert.IsTrue(_auditEntries.Any(e => e.Action == AuditAction.AdminOperationDenied));
    }

    [TestMethod]
    public async Task ConfirmationService_ExpiredProposal_IsRejected()
    {
        using var db = CreateDb();
        var clock = new FakeTimeProvider(DateTimeOffset.Parse("2026-12-26T00:00:00Z"));
        var confirmations = ConfirmationHarness(db, clock);
        await confirmations.ProposeAsync(
            _conversationId,
            _caller.UserId,
            "call-1",
            new AdminOperationRequest { Operation = AdminOperationNames.ModuleRestart, ModuleId = "dotnetcloud.files" },
            "Restart module 'dotnetcloud.files'");
        clock.Now = clock.Now.AddMinutes(30);

        var result = await confirmations.ConfirmAsync(_caller, _conversationId, "call-1");

        Assert.AreEqual("expired", result.Status);
        _api.Verify(
            a => a.ExecuteAdminOperationAsync(It.IsAny<DncAdminOperationRequest>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [TestMethod]
    public async Task ConfirmationService_ConversationSwitchedToChatMode_ConfirmIsForbidden()
    {
        using var db = CreateDb();
        var confirmations = ConfirmationHarness(db);
        await confirmations.ProposeAsync(
            _conversationId,
            _caller.UserId,
            "call-1",
            new AdminOperationRequest { Operation = AdminOperationNames.ModuleRestart, ModuleId = "dotnetcloud.files" },
            "Restart module 'dotnetcloud.files'");
        var conversation = await db.Conversations.SingleAsync(c => c.Id == _conversationId);
        conversation.Mode = ConversationModes.Chat;
        await db.SaveChangesAsync();

        var result = await confirmations.ConfirmAsync(_caller, _conversationId, "call-1");

        Assert.IsFalse(result.Success);
        Assert.AreEqual("forbidden", result.Status);
        _api.Verify(
            a => a.ExecuteAdminOperationAsync(It.IsAny<DncAdminOperationRequest>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [TestMethod]
    public async Task ConfirmationService_SecondConfirmWhileFirstIsExecuting_DoesNotExecuteTwice()
    {
        var options = new DbContextOptionsBuilder<AiDbContext>()
            .UseInMemoryDatabase(Guid.CreateVersion7().ToString())
            .Options;
        using var db1 = new AiDbContext(options);
        SeedAdminConversation(db1);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _api.Setup(a => a.ExecuteAdminOperationAsync(It.IsAny<DncAdminOperationRequest>(), It.IsAny<CancellationToken>()))
            .Returns(async () =>
            {
                started.TrySetResult();
                await release.Task;
                return new DncAdminOperationResult(true, "Succeeded", "restarted", null);
            });
        var harness1 = new AiAdminConfirmationService(
            db1, _api.Object, _auditLogger.Object, NullLogger<AiAdminConfirmationService>.Instance);
        await harness1.ProposeAsync(
            _conversationId,
            _caller.UserId,
            "call-1",
            new AdminOperationRequest { Operation = AdminOperationNames.ModuleRestart, ModuleId = "dotnetcloud.files" },
            "Restart module 'dotnetcloud.files'");
        await SeedToolMessageAsync(db1, "call-1");

        using var db2 = new AiDbContext(options);
        var harness2 = new AiAdminConfirmationService(
            db2, _api.Object, _auditLogger.Object, NullLogger<AiAdminConfirmationService>.Instance);

        var firstTask = harness1.ConfirmAsync(_caller, _conversationId, "call-1");
        await started.Task;
        var second = await harness2.ConfirmAsync(_caller, _conversationId, "call-1");
        release.SetResult();
        var first = await firstTask;

        Assert.IsTrue(first.Success);
        Assert.IsFalse(second.Success);
        _api.Verify(
            a => a.ExecuteAdminOperationAsync(It.IsAny<DncAdminOperationRequest>(), It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [TestMethod]
    public async Task ConfirmationService_DeclineWhileConfirmIsExecuting_DoesNotOverwriteOutcome()
    {
        var options = new DbContextOptionsBuilder<AiDbContext>()
            .UseInMemoryDatabase(Guid.CreateVersion7().ToString())
            .Options;
        using var db1 = new AiDbContext(options);
        SeedAdminConversation(db1);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _api.Setup(a => a.ExecuteAdminOperationAsync(It.IsAny<DncAdminOperationRequest>(), It.IsAny<CancellationToken>()))
            .Returns(async () =>
            {
                started.TrySetResult();
                await release.Task;
                return new DncAdminOperationResult(true, "Succeeded", "restarted", null);
            });
        var harness1 = new AiAdminConfirmationService(
            db1, _api.Object, _auditLogger.Object, NullLogger<AiAdminConfirmationService>.Instance);
        await harness1.ProposeAsync(
            _conversationId,
            _caller.UserId,
            "call-1",
            new AdminOperationRequest { Operation = AdminOperationNames.ModuleRestart, ModuleId = "dotnetcloud.files" },
            "Restart module 'dotnetcloud.files'");

        using var db2 = new AiDbContext(options);
        var harness2 = new AiAdminConfirmationService(
            db2, _api.Object, _auditLogger.Object, NullLogger<AiAdminConfirmationService>.Instance);

        var confirmTask = harness1.ConfirmAsync(_caller, _conversationId, "call-1");
        await started.Task;
        var decline = await harness2.DeclineAsync(_caller, _conversationId, "call-1");
        release.SetResult();
        var confirmed = await confirmTask;

        Assert.IsTrue(confirmed.Success);
        Assert.IsFalse(decline.Success);
        var stored = await db1.AdminOperationConfirmations.AsNoTracking().SingleAsync();
        Assert.AreEqual(AdminOperationConfirmationStatus.Confirmed, stored.Status);
    }

    [TestMethod]
    public async Task ConfirmationService_ReusedToolCallIdAfterDecision_CreatesNewPendingProposal()
    {
        using var db = CreateDb();
        var confirmations = ConfirmationHarness(db);
        var first = await confirmations.ProposeAsync(
            _conversationId,
            _caller.UserId,
            "call_0",
            new AdminOperationRequest { Operation = AdminOperationNames.ModuleStop, ModuleId = "dotnetcloud.files" },
            "Stop module 'dotnetcloud.files'");
        await confirmations.DeclineAsync(_caller, _conversationId, "call_0");

        var second = await confirmations.ProposeAsync(
            _conversationId,
            _caller.UserId,
            "call_0",
            new AdminOperationRequest { Operation = AdminOperationNames.ModuleRestart, ModuleId = "dotnetcloud.files" },
            "Restart module 'dotnetcloud.files'");

        Assert.AreNotEqual(first.Id, second.Id);
        Assert.AreEqual("call_0", second.ToolCallId);
        var confirmed = await confirmations.ConfirmAsync(_caller, _conversationId, "call_0");
        Assert.IsTrue(confirmed.Success);
        Assert.AreEqual("confirmed", confirmed.Status);
    }

    [TestMethod]
    public async Task ChatService_SetConversationMode_ExpiresPendingConfirmations()
    {
        var moduleApi = new Mock<IDncModuleApi>();
        moduleApi
            .Setup(a => a.GetCurrentUserAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DncCurrentUser(
                _caller.UserId.ToString(),
                "Admin",
                "admin@example.com",
                "en-US",
                "UTC",
                [SystemRoleNames.Administrator]));
        var (service, _, db, queue) = CreateChatService(moduleApi.Object);
        using var _ = db;
        using var __ = queue;
        var conversation = await service.CreateConversationAsync(_caller, "Admin chat", null);
        conversation.Mode = ConversationModes.Admin;
        db.AdminOperationConfirmations.Add(new AdminOperationConfirmation
        {
            Id = Guid.CreateVersion7(),
            ConversationId = conversation.Id,
            ToolCallId = "call_1",
            RequestedByUserId = _caller.UserId,
            Operation = AdminOperationNames.ModuleRestart,
            ModuleId = "dotnetcloud.files",
            Summary = "Restart module 'dotnetcloud.files'",
            Status = AdminOperationConfirmationStatus.Pending,
            CreatedAt = DateTime.UtcNow,
            ExpiresAt = DateTime.UtcNow.AddMinutes(15)
        });
        await db.SaveChangesAsync();

        var outcome = await service.SetConversationModeAsync(_caller, conversation.Id, ConversationModes.Chat);

        Assert.AreEqual(AiConversationModeOutcome.Updated, outcome);
        var stored = await db.AdminOperationConfirmations.AsNoTracking().SingleAsync();
        Assert.AreEqual(AdminOperationConfirmationStatus.Expired, stored.Status);
    }

    [TestMethod]
    public async Task ChatService_AdminMode_ResolvesRolesAndPassesAdminContextToTools()
    {
        var moduleApi = new Mock<IDncModuleApi>();
        moduleApi
            .Setup(a => a.GetCurrentUserAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DncCurrentUser(
                _caller.UserId.ToString(),
                "Admin",
                "admin@example.com",
                "en-US",
                "UTC",
                [SystemRoleNames.Administrator]));
        var captured = new List<AiToolExecutionContext>();
        var (service, ollama, db, queue) = CreateChatService(moduleApi.Object, context =>
        {
            captured.Add(context);
            return [];
        });
        using var _ = db;
        using var __ = queue;
        ollama.Setup(o => o.ChatAsync(It.IsAny<LlmRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(AnswerResponse());

        var conversation = await service.CreateConversationAsync(_caller, "Admin chat", null);
        conversation.Mode = ConversationModes.Admin;
        await db.SaveChangesAsync();
        await service.SendMessageAsync(_caller, conversation.Id, "list modules");

        // The executor is consulted once for tool-schema token projection and once per request.
        var context = captured[0];
        Assert.AreEqual(ConversationModes.Admin, context.Mode);
        Assert.IsTrue(context.IsAdministrator);
        Assert.IsNotNull(context.AdminBudget);
        moduleApi.Verify(a => a.GetCurrentUserAsync(It.IsAny<CancellationToken>()), Times.AtLeastOnce);
    }

    [TestMethod]
    public async Task ChatService_AdminModeForNonAdministrator_DoesNotGrantAdminRole()
    {
        var moduleApi = new Mock<IDncModuleApi>();
        moduleApi
            .Setup(a => a.GetCurrentUserAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DncCurrentUser(
                _caller.UserId.ToString(), "User", "user@example.com", "en-US", "UTC", ["User"]));
        AiToolExecutionContext? captured = null;
        var (service, ollama, db, queue) = CreateChatService(moduleApi.Object, context =>
        {
            captured = context;
            return [];
        });
        using var _ = db;
        using var __ = queue;
        ollama.Setup(o => o.ChatAsync(It.IsAny<LlmRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(AnswerResponse());

        var conversation = await service.CreateConversationAsync(_caller, "Admin chat", null);
        conversation.Mode = ConversationModes.Admin;
        await db.SaveChangesAsync();
        await service.SendMessageAsync(_caller, conversation.Id, "restart everything");

        Assert.IsNotNull(captured);
        Assert.IsFalse(captured.IsAdministrator);
    }

    [TestMethod]
    public async Task ChatService_AdminConfirmation_PropagatesToResponse()
    {
        var toolResult = new AiToolExecutionResult
        {
            CallId = "call-1",
            ToolName = AdminOperationNames.ModuleRestart,
            Content = AiAdminToolDefinitions.ConfirmationRequiredMessage,
            OriginalTokens = 10,
            AdminConfirmationRequired = true,
            AdminConfirmationId = "call-1",
            AdminOperation = AdminOperationNames.ModuleRestart,
            AdminOperationSummary = "Restart module 'dotnetcloud.files'"
        };
        var (service, ollama, db, queue) = CreateChatService(
            moduleApi: null,
            toolDefinitions: [new LlmToolDefinition { Name = "admin.module.restart", Description = "Restart" }],
            toolResult: toolResult);
        using var _ = db;
        using var __ = queue;
        var calls = 0;
        ollama.Setup(o => o.ChatAsync(It.IsAny<LlmRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => ++calls == 1
                ? ToolCallResponse("admin.module.restart")
                : AnswerResponse());

        var conversation = await service.CreateConversationAsync(_caller, "Admin", null);
        var response = await service.SendMessageAsync(_caller, conversation.Id, "restart files");

        Assert.IsTrue(response.AdminConfirmationRequired);
        Assert.AreEqual("call-1", response.AdminConfirmationId);
        Assert.AreEqual(AdminOperationNames.ModuleRestart, response.AdminOperation);
        Assert.AreEqual("Restart module 'dotnetcloud.files'", response.AdminOperationSummary);
    }

    [TestMethod]
    public async Task ChatService_StreamingAdminConfirmation_EmitsConfirmationFrame()
    {
        var toolResult = new AiToolExecutionResult
        {
            CallId = "call-1",
            ToolName = AdminOperationNames.ModuleRestart,
            Content = AiAdminToolDefinitions.ConfirmationRequiredMessage,
            OriginalTokens = 10,
            AdminConfirmationRequired = true,
            AdminConfirmationId = "call-1",
            AdminOperation = AdminOperationNames.ModuleRestart,
            AdminOperationSummary = "Restart module 'dotnetcloud.files'"
        };
        var (service, ollama, db, queue) = CreateChatService(
            moduleApi: null,
            toolDefinitions: [new LlmToolDefinition { Name = "admin.module.restart", Description = "Restart" }],
            toolResult: toolResult);
        using var _ = db;
        using var __ = queue;
        var calls = 0;
        ollama.Setup(o => o.ChatStreamingAsync(It.IsAny<LlmRequest>(), It.IsAny<CancellationToken>()))
            .Returns(() => ++calls == 1
                ? StreamToolCallChunks("admin.module.restart")
                : StreamFinalAnswerChunks());

        var conversation = await service.CreateConversationAsync(_caller, "Admin stream", null);
        var chunks = new List<LlmResponseChunk>();
        await foreach (var chunk in service.SendMessageStreamingAsync(_caller, conversation.Id, "restart files"))
        {
            chunks.Add(chunk);
        }

        var frame = chunks.SingleOrDefault(c => c.Status == LlmStreamStatus.AdminConfirmationRequired);
        Assert.IsNotNull(frame);
        Assert.IsTrue(frame.AdminConfirmationRequired);
        Assert.AreEqual("call-1", frame.AdminConfirmationId);
        Assert.AreEqual(AdminOperationNames.ModuleRestart, frame.AdminOperation);
    }

    [TestMethod]
    public async Task ChatService_SetConversationMode_AdminRequiresAdministratorRole()
    {
        var moduleApi = new Mock<IDncModuleApi>();
        moduleApi
            .Setup(a => a.GetCurrentUserAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DncCurrentUser(
                _caller.UserId.ToString(), "User", "user@example.com", "en-US", "UTC", ["User"]));
        var (service, _, db, queue) = CreateChatService(moduleApi.Object);
        using var _ = db;
        using var __ = queue;
        var conversation = await service.CreateConversationAsync(_caller, "Chat", null);

        var forbidden = await service.SetConversationModeAsync(_caller, conversation.Id, ConversationModes.Admin);
        var invalid = await service.SetConversationModeAsync(_caller, conversation.Id, "something");

        Assert.AreEqual(AiConversationModeOutcome.Forbidden, forbidden);
        Assert.AreEqual(AiConversationModeOutcome.InvalidMode, invalid);
        var stored = await db.Conversations.SingleAsync(c => c.Id == conversation.Id);
        Assert.AreEqual(ConversationModes.Chat, stored.Mode);
    }

    [TestMethod]
    public async Task ChatService_SetConversationMode_AdministratorSwitchesToAdminMode()
    {
        var moduleApi = new Mock<IDncModuleApi>();
        moduleApi
            .Setup(a => a.GetCurrentUserAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DncCurrentUser(
                _caller.UserId.ToString(), "Admin", "admin@example.com", "en-US", "UTC",
                [SystemRoleNames.Administrator]));
        var (service, _, db, queue) = CreateChatService(moduleApi.Object);
        using var _ = db;
        using var __ = queue;
        var conversation = await service.CreateConversationAsync(_caller, "Chat", null);

        var outcome = await service.SetConversationModeAsync(_caller, conversation.Id, ConversationModes.Admin);

        Assert.AreEqual(AiConversationModeOutcome.Updated, outcome);
        var stored = await db.Conversations.SingleAsync(c => c.Id == conversation.Id);
        Assert.AreEqual(ConversationModes.Admin, stored.Mode);
    }

    // ── helpers ──────────────────────────────────────────────

    private AiToolExecutionContext Context(
        string mode = ConversationModes.Admin,
        bool isAdmin = true,
        AiAdminOperationBudget? budget = null) => new()
        {
            Caller = _caller,
            ConversationId = _conversationId,
            Mode = mode,
            Roles = isAdmin ? [SystemRoleNames.Administrator] : ["User"],
            AdminBudget = budget
        };

    private AiAdminModuleTool CreateModuleTool() => new(
        _api.Object,
        _confirmations.Object,
        NullLogger<AiAdminModuleTool>.Instance);

    private AiToolExecutor CreateExecutor(params IAiTool[] tools)
    {
        var settings = new Mock<IAiSettingsProvider>();
        settings
            .Setup(s => s.GetToolResultMaxTokensAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(1500);
        return new AiToolExecutor(tools, settings.Object, NullLogger<AiToolExecutor>.Instance);
    }

    private static JsonElement Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    private AiDbContext CreateDb()
    {
        var options = new DbContextOptionsBuilder<AiDbContext>()
            .UseInMemoryDatabase(Guid.CreateVersion7().ToString())
            .Options;
        var db = new AiDbContext(options);
        SeedAdminConversation(db);
        return db;
    }

    private void SeedAdminConversation(AiDbContext db)
    {
        db.Conversations.Add(new Conversation
        {
            Id = _conversationId,
            OwnerId = _caller.UserId,
            Title = "Admin test",
            Model = "test-model",
            Mode = ConversationModes.Admin,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        });
        db.SaveChanges();
    }

    private IAiAdminConfirmationService ConfirmationHarness(AiDbContext db, TimeProvider? clock = null)
    {
        _api.Setup(a => a.ExecuteAdminOperationAsync(It.IsAny<DncAdminOperationRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DncAdminOperationResult(true, "Succeeded", "restarted", null));
        var service = new AiAdminConfirmationService(
            db,
            _api.Object,
            _auditLogger.Object,
            NullLogger<AiAdminConfirmationService>.Instance,
            clock);
        return service;
    }

    private static async Task SeedToolMessageAsync(AiDbContext db, string toolCallId)
    {
        var conversation = await db.Conversations.FirstAsync();
        db.ConversationMessages.Add(new ConversationMessage
        {
            Id = Guid.CreateVersion7(),
            ConversationId = conversation.Id,
            Role = "tool",
            Content = "confirmation required",
            ToolCallId = toolCallId,
            ToolName = "admin.module.restart",
            CreatedAt = DateTime.UtcNow
        });
        await db.SaveChangesAsync();
    }

    private (AiChatService Service, Mock<IOllamaClient> Ollama, AiDbContext Db, AiCompletionQueue Queue) CreateChatService(
        IDncModuleApi? moduleApi,
        Func<AiToolExecutionContext, IReadOnlyList<LlmToolDefinition>>? definitions = null,
        IReadOnlyList<LlmToolDefinition>? toolDefinitions = null,
        AiToolExecutionResult? toolResult = null)
    {
        var options = new DbContextOptionsBuilder<AiDbContext>()
            .UseInMemoryDatabase(Guid.CreateVersion7().ToString())
            .Options;
        var db = new AiDbContext(options);
        var ollama = new Mock<IOllamaClient>();
        var settings = new Mock<IAiSettingsProvider>();
        settings.Setup(s => s.GetDefaultModelAsync(It.IsAny<CancellationToken>())).ReturnsAsync("test-model");
        var contextManager = new Mock<IAiContextManager>();
        contextManager
            .Setup(m => m.EnsureFitsAsync(
                It.IsAny<Conversation>(), It.IsAny<ConversationMessage>(), It.IsAny<AiContextCallSite>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AiContextFitResult());
        contextManager
            .Setup(m => m.OnTurnCompletedAsync(
                It.IsAny<Conversation>(), It.IsAny<ConversationMessage>(), It.IsAny<ConversationMessage>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AiContextFitResult());
        contextManager
            .Setup(m => m.GetCompactionState(It.IsAny<Guid>()))
            .Returns(AiCompactionState.Idle);
        contextManager
            .Setup(m => m.GetUsageAsync(It.IsAny<Conversation>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AiContextUsage
            {
                ContextTokens = 10,
                ContextWindowTokens = 65536,
                HighWaterTokens = 45000
            });

        var tools = new Mock<IAiToolExecutor>();
        tools
            .Setup(t => t.GetToolDefinitions(It.IsAny<AiToolExecutionContext?>()))
            .Returns((AiToolExecutionContext? context) =>
                definitions is not null && context is not null
                    ? definitions(context)
                    : toolDefinitions ?? []);
        if (toolResult is not null)
        {
            tools
                .Setup(t => t.ExecuteAsync(
                    It.IsAny<LlmToolCall>(), It.IsAny<AiToolExecutionContext>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(toolResult);
        }

        var queue = new AiCompletionQueue();
        var service = new AiChatService(
            db,
            ollama.Object,
            queue,
            settings.Object,
            contextManager.Object,
            _auditLogger.Object,
            NullLogger<AiChatService>.Instance,
            tools.Object,
            moduleApi);

        return (service, ollama, db, queue);
    }

    private static LlmResponse AnswerResponse() => new()
    {
        Model = "test-model",
        Message = new LlmMessage("assistant", "Done."),
        Done = true
    };

    private static LlmResponse ToolCallResponse(string toolName) => new()
    {
        Model = "test-model",
        Message = new LlmMessage("assistant", string.Empty)
        {
            ToolCalls =
            [
                new LlmToolCall
                {
                    Id = "call-1",
                    Name = toolName,
                    ArgumentsJson = """{"moduleId":"dotnetcloud.files"}"""
                }
            ]
        },
        Done = true
    };

    private static async IAsyncEnumerable<LlmResponseChunk> StreamToolCallChunks(string toolName)
    {
        await Task.Yield();
        yield return new LlmResponseChunk
        {
            Model = "test-model",
            Content = string.Empty,
            ToolCalls =
            [
                new LlmToolCall
                {
                    Id = "call-1",
                    Name = toolName,
                    ArgumentsJson = """{"moduleId":"dotnetcloud.files"}"""
                }
            ],
            Done = false
        };
        yield return new LlmResponseChunk
        {
            Model = "test-model",
            Content = string.Empty,
            Done = true,
            EvalCount = 2,
            PromptEvalCount = 20
        };
    }

    private static async IAsyncEnumerable<LlmResponseChunk> StreamFinalAnswerChunks()
    {
        await Task.Yield();
        yield return new LlmResponseChunk
        {
            Model = "test-model",
            Content = "Awaiting confirmation.",
            Done = true,
            EvalCount = 3,
            PromptEvalCount = 30
        };
    }

    private sealed class StubTool : IAiTool
    {
        private readonly string _mode;

        public StubTool(string name, string mode)
        {
            Definition = new LlmToolDefinition { Name = name, Description = name };
            _mode = mode;
        }

        public LlmToolDefinition Definition { get; }

        public bool IsAvailable(AiToolExecutionContext context) =>
            string.Equals(ConversationModes.Normalize(context.Mode), _mode, StringComparison.Ordinal);

        public Task<AiToolResult> ExecuteAsync(
            AiToolExecutionContext context,
            JsonElement arguments,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new AiToolResult { Content = "ok" });
    }

    private sealed class FakeTimeProvider : TimeProvider
    {
        public FakeTimeProvider(DateTimeOffset now) => Now = now;

        public DateTimeOffset Now { get; set; }

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
