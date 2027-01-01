using System.Text.Json;
using DotNetCloud.Core.AI;
using DotNetCloud.Core.Authorization;
using DotNetCloud.Core.Capabilities;
using DotNetCloud.Modules.AI.Data.Services;
using DotNetCloud.Modules.AI.Data.Services.Tools;
using DotNetCloud.Modules.AI.Services;
using DotNetCloud.Modules.Sdk.Api;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace DotNetCloud.Modules.AI.Tests;

/// <summary>
/// Tests for the grouped administration tools (schema budget), the <c>admin.cli.help</c>
/// discovery tool and the catalogue-driven validation.
/// </summary>
[TestClass]
public class AiAdminGroupedToolsTests
{
    private CallerContext _caller = null!;
    private Guid _conversationId;
    private Mock<IDncModuleApi> _api = null!;
    private Mock<IAiAdminConfirmationService> _confirmations = null!;

    [TestInitialize]
    public void Setup()
    {
        _caller = new CallerContext(Guid.CreateVersion7(), [], CallerType.User);
        _conversationId = Guid.CreateVersion7();
        _api = new Mock<IDncModuleApi>();
        _confirmations = new Mock<IAiAdminConfirmationService>();
    }

    private AiToolExecutionContext Context() => new()
    {
        Caller = _caller,
        ConversationId = _conversationId,
        Mode = ConversationModes.Admin,
        Roles = [SystemRoleNames.Administrator],
    };

    private static JsonElement Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    private AiAdminSystemTool CreateSystemTool() =>
        new(_api.Object, _confirmations.Object, NullLogger<AiAdminSystemTool>.Instance);

    private AiAdminLogsTool CreateLogsTool() =>
        new(_api.Object, NullLogger<AiAdminLogsTool>.Instance);

    private AiAdminMaintenanceTool CreateMaintenanceTool() =>
        new(_api.Object, _confirmations.Object, NullLogger<AiAdminMaintenanceTool>.Instance);

    private AdminCliHelpTool CreateHelpTool() =>
        new(_api.Object, NullLogger<AdminCliHelpTool>.Instance);

    // ── grouping + validation ───────────────────────────────

    [TestMethod]
    public async Task ModuleTool_OperationFromAnotherGroup_IsRefused()
    {
        var tool = new AiAdminModuleTool(
            _api.Object,
            _confirmations.Object,
            NullLogger<AiAdminModuleTool>.Instance);

        var result = await tool.ExecuteAsync(
            Context(),
            Parse("""{"operation":"datastore.provision","moduleId":"dotnetcloud.ai"}"""));

        Assert.IsTrue(result.IsError);
        StringAssert.Contains(result.Content, "admin.system");
        _api.VerifyNoOtherCalls();
        _confirmations.VerifyNoOtherCalls();
    }

    [TestMethod]
    public async Task ModuleTool_UnknownOperation_IsRefusedAndPointsAtHelp()
    {
        var tool = new AiAdminModuleTool(
            _api.Object,
            _confirmations.Object,
            NullLogger<AiAdminModuleTool>.Instance);

        var result = await tool.ExecuteAsync(Context(), Parse("""{"operation":"shell.exec"}"""));

        Assert.IsTrue(result.IsError);
        StringAssert.Contains(result.Content, "admin.cli.help");
        _api.VerifyNoOtherCalls();
    }

    [TestMethod]
    public async Task SystemTool_ComponentStatus_PassesComponentAndReturnsOutput()
    {
        _api.Setup(a => a.ExecuteAdminOperationAsync(It.IsAny<DncAdminOperationRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DncAdminOperationResult(true, "Succeeded", "Database: Healthy", null));
        var tool = CreateSystemTool();

        var result = await tool.ExecuteAsync(
            Context(),
            Parse("""{"operation":"component.status","component":"database"}"""));

        Assert.IsFalse(result.IsError);
        Assert.AreEqual("Database: Healthy", result.Content);
        _api.Verify(
            a => a.ExecuteAdminOperationAsync(
                It.Is<DncAdminOperationRequest>(r =>
                    r.Operation == AdminOperationNames.ComponentStatus
                    && r.Component == "database"),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [TestMethod]
    public async Task SystemTool_ComponentStatus_InvalidComponent_IsRefused()
    {
        var tool = CreateSystemTool();

        var result = await tool.ExecuteAsync(
            Context(),
            Parse("""{"operation":"component.status","component":"files"}"""));

        Assert.IsTrue(result.IsError);
        StringAssert.Contains(result.Content, "component");
        _api.VerifyNoOtherCalls();
    }

    [TestMethod]
    public async Task SystemTool_DatastoreProvisionWithoutModuleId_IsRefused()
    {
        var tool = CreateSystemTool();

        var result = await tool.ExecuteAsync(Context(), Parse("""{"operation":"datastore.provision"}"""));

        Assert.IsTrue(result.IsError);
        StringAssert.Contains(result.Content, "moduleId");
        _confirmations.VerifyNoOtherCalls();
    }

    [TestMethod]
    public async Task LogsTool_TailsLogsWithoutOperationArgument()
    {
        _api.Setup(a => a.ExecuteAdminOperationAsync(It.IsAny<DncAdminOperationRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DncAdminOperationResult(true, "Succeeded", "log line", null));
        var tool = CreateLogsTool();

        var result = await tool.ExecuteAsync(Context(), Parse("""{"lines":20,"level":"Error"}"""));

        Assert.IsFalse(result.IsError);
        Assert.AreEqual("log line", result.Content);
        _api.Verify(
            a => a.ExecuteAdminOperationAsync(
                It.Is<DncAdminOperationRequest>(r =>
                    r.Operation == AdminOperationNames.LogsTail
                    && r.Lines == 20
                    && r.Level == "Error"),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [TestMethod]
    public async Task MaintenanceTool_BackupCreate_ProposesConfirmation()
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
                AdminOperationNames.BackupCreate,
                "Start a background backup of DotNetCloud"));
        var tool = CreateMaintenanceTool();
        var context = Context() with { ToolCallId = "call-1" };

        var result = await tool.ExecuteAsync(
            context,
            Parse("""{"operation":"backup.create"}"""));

        Assert.IsFalse(result.IsError);
        Assert.IsTrue(result.AdminConfirmationRequired);
        Assert.AreEqual(AdminOperationNames.BackupCreate, result.AdminOperation);
        _api.Verify(
            a => a.ExecuteAdminOperationAsync(It.IsAny<DncAdminOperationRequest>(), It.IsAny<CancellationToken>()),
            Times.Never);
        _confirmations.Verify(
            c => c.ProposeAsync(
                _conversationId,
                _caller.UserId,
                "call-1",
                It.Is<AdminOperationRequest>(r =>
                    r.Operation == AdminOperationNames.BackupCreate),
                "Start a background backup of DotNetCloud",
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    // ── discovery tool ──────────────────────────────────────

    [TestMethod]
    public async Task HelpTool_ListsEveryAllowlistedOperationWithRisk()
    {
        var tool = CreateHelpTool();

        var result = await tool.ExecuteAsync(Context(), Parse("{}"));

        Assert.IsFalse(result.IsError);
        foreach (var operation in AdminOperationCatalog.Allowed)
        {
            StringAssert.Contains(result.Content, operation);
        }

        StringAssert.Contains(result.Content, "ReadOnly");
        StringAssert.Contains(result.Content, "Mutating");
        StringAssert.Contains(result.Content, "admin.module");
        StringAssert.Contains(result.Content, "admin.system");
        StringAssert.Contains(result.Content, "admin.maintenance");
        StringAssert.Contains(result.Content, "admin.logs");
        _api.VerifyNoOtherCalls();
    }

    [TestMethod]
    public async Task HelpTool_CategoryFilter_ReturnsOnlyThatGroup()
    {
        var tool = CreateHelpTool();

        var result = await tool.ExecuteAsync(Context(), Parse("""{"category":"maintenance"}"""));

        Assert.IsFalse(result.IsError);
        StringAssert.Contains(result.Content, AdminOperationNames.BackupCreate);
        StringAssert.Contains(result.Content, AdminOperationNames.DefaultContentReconcile);
        Assert.IsFalse(result.Content.Contains(AdminOperationNames.ModuleList, StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task HelpTool_UnknownCategory_NamesTheCategories()
    {
        var tool = CreateHelpTool();

        var result = await tool.ExecuteAsync(Context(), Parse("""{"category":"shell"}"""));

        Assert.IsFalse(result.IsError);
        StringAssert.Contains(result.Content, "Unknown category");
        StringAssert.Contains(result.Content, "maintenance");
    }

    [TestMethod]
    public void AdminToolCatalog_NoDestructiveOperationIsOffered()
    {
        Assert.IsFalse(
            AdminOperationCatalog.All.Any(op => op.Risk == AdminOperationRisk.Destructive),
            "Destructive operations must not be on the assistant allowlist in v1.");
        Assert.IsFalse(AdminOperationCatalog.Allowed.Contains("datastore.destroy"));
        Assert.IsFalse(AdminOperationCatalog.Allowed.Contains("module.uninstall"));
        Assert.IsFalse(AdminOperationCatalog.Allowed.Contains("backup.restore"));
    }

    // ── session-state hint ──────────────────────────────────

    [TestMethod]
    public void SessionStateBlock_AdministratorInChatMode_ReportsToolsUnavailable()
    {
        var conversation = new DotNetCloud.Modules.AI.Models.Conversation
        {
            Id = Guid.CreateVersion7(),
            OwnerId = _caller.UserId,
            Title = "Chat",
            Model = "test-model",
            Mode = ConversationModes.Chat
        };

        var block = AiContextPromptBuilder.BuildSessionStateBlock(conversation, isAdministrator: true);

        StringAssert.Contains(block, "Admin CLI tools: unavailable in chat mode");
    }

    [TestMethod]
    public void SessionStateBlock_AdministratorInAdminMode_ReportsToolsAvailable()
    {
        var conversation = new DotNetCloud.Modules.AI.Models.Conversation
        {
            Id = Guid.CreateVersion7(),
            OwnerId = _caller.UserId,
            Title = "Admin",
            Model = "test-model",
            Mode = ConversationModes.Admin
        };

        var block = AiContextPromptBuilder.BuildSessionStateBlock(conversation, isAdministrator: true);

        StringAssert.Contains(block, "Admin CLI tools: available");
        StringAssert.Contains(block, "admin.cli.help");
    }

    [TestMethod]
    public void SessionStateBlock_NonAdministrator_OmitsAdminToolsHint()
    {
        var conversation = new DotNetCloud.Modules.AI.Models.Conversation
        {
            Id = Guid.CreateVersion7(),
            OwnerId = _caller.UserId,
            Title = "Chat",
            Model = "test-model",
            Mode = ConversationModes.Admin
        };

        var block = AiContextPromptBuilder.BuildSessionStateBlock(conversation);

        Assert.IsFalse(block.Contains("Admin CLI tools", StringComparison.Ordinal));
    }

    [TestMethod]
    public void SystemPrompt_Administrator_IncludesAdminCliKnowledge()
    {
        var conversation = new DotNetCloud.Modules.AI.Models.Conversation
        {
            Id = Guid.CreateVersion7(),
            OwnerId = _caller.UserId,
            Title = "Chat",
            Model = "test-model",
            Mode = ConversationModes.Chat
        };

        var prompt = AiContextPromptBuilder.BuildSystemPrompt(conversation, isAdministrator: true);

        StringAssert.Contains(prompt, AiContextPromptBuilder.AdminCliKnowledge);
        StringAssert.Contains(prompt, "dotnetcloud");
        StringAssert.Contains(prompt, "admin.cli.help");
    }

    [TestMethod]
    public void SystemPrompt_NonAdministrator_OmitsAdminCliKnowledge()
    {
        var conversation = new DotNetCloud.Modules.AI.Models.Conversation
        {
            Id = Guid.CreateVersion7(),
            OwnerId = _caller.UserId,
            Title = "Chat",
            Model = "test-model",
            Mode = ConversationModes.Chat
        };

        var prompt = AiContextPromptBuilder.BuildSystemPrompt(conversation);

        Assert.IsFalse(prompt.Contains("DOTNETCLOUD ADMIN CLI", StringComparison.Ordinal));
        Assert.IsFalse(prompt.Contains("admin.cli.help", StringComparison.Ordinal));
    }

    [TestMethod]
    public void AdminModeToolSurface_FitsSchemaCap()
    {
        var settings = new Mock<IAiSettingsProvider>();
        settings
            .Setup(s => s.GetToolResultMaxTokensAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(1500);
        var executor = new AiToolExecutor(
            [
                new AiAdminModuleTool(
                    _api.Object,
                    _confirmations.Object,
                    NullLogger<AiAdminModuleTool>.Instance),
                CreateLogsTool(),
                CreateSystemTool(),
                CreateMaintenanceTool(),
                CreateHelpTool()
            ],
            settings.Object,
            NullLogger<AiToolExecutor>.Instance);

        var definitions = executor.GetToolDefinitions(Context());

        Assert.HasCount(5, definitions);
        Assert.IsTrue(definitions.Count <= AiToolDefaults.MaxSchemaTools);
        var tokens = definitions.Sum(d => AiTokenEstimator.EstimateTokens(
            string.Concat(d.Name, "\n", d.Description, "\n", d.ParametersJson)));
        Assert.IsTrue(
            tokens <= AiToolDefaults.MaxSchemaTokens,
            $"The admin-mode tool schema surface uses {tokens} estimated tokens (cap {AiToolDefaults.MaxSchemaTokens}).");
    }
}
