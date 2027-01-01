using DotNetCloud.Core.AI;
using DotNetCloud.Core.Authorization;
using DotNetCloud.Core.Capabilities;
using DotNetCloud.Modules.AI.Data;
using DotNetCloud.Modules.AI.Data.Services;
using DotNetCloud.Modules.AI.Models;
using DotNetCloud.Modules.AI.Services;
using DotNetCloud.Modules.Sdk.Api;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace DotNetCloud.Modules.AI.Tests;

/// <summary>
/// Tests for admin-mode conversations: switching modes (administrator only), the two-phase
/// confirmation of a mutating admin operation (approve executes exactly the recorded proposal,
/// decline changes nothing, a decided proposal cannot be replayed) and the per-message cap on
/// administration operations.
/// </summary>
[TestClass]
public class AiChatAdminModeTests
{
    private DbContextOptions<AiDbContext> _dbOptions = null!;
    private AiDbContext _db = null!;
    private Mock<IOllamaClient> _ollama = null!;
    private Mock<IAiSettingsProvider> _settings = null!;
    private Mock<IAiContextManager> _contextManager = null!;
    private Mock<IAiToolRegistry> _registry = null!;
    private Mock<IAiToolExecutor> _executor = null!;
    private Mock<IDncModuleApi> _coreApi = null!;
    private AiCompletionQueue _queue = null!;
    private AiChatService _service = null!;
    private CallerContext _adminCaller = null!;
    private CallerContext _userCaller = null!;

    private static readonly string[] AdminRoles = ["Administrator"];
    private static readonly string[] UserRoles = ["User"];

    [TestInitialize]
    public void Setup()
    {
        _dbOptions = new DbContextOptionsBuilder<AiDbContext>()
            .UseInMemoryDatabase(Guid.CreateVersion7().ToString())
            .Options;
        _db = new AiDbContext(_dbOptions);

        _ollama = new Mock<IOllamaClient>();
        _settings = new Mock<IAiSettingsProvider>();
        _settings.Setup(s => s.GetDefaultModelAsync(It.IsAny<CancellationToken>())).ReturnsAsync("gpt-oss:20b");

        _contextManager = new Mock<IAiContextManager>();
        _contextManager
            .Setup(m => m.EnsureFitsAsync(
                It.IsAny<Conversation>(), It.IsAny<ConversationMessage>(), It.IsAny<AiContextCallSite>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AiContextFitResult());
        _contextManager
            .Setup(m => m.OnTurnCompletedAsync(
                It.IsAny<Conversation>(), It.IsAny<ConversationMessage>(), It.IsAny<ConversationMessage>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AiContextFitResult());
        _contextManager
            .Setup(m => m.GetCompactionState(It.IsAny<Guid>()))
            .Returns(AiCompactionState.Idle);

        _queue = new AiCompletionQueue();
        _registry = new Mock<IAiToolRegistry>();
        _registry
            .Setup(r => r.GetAvailableAsync(It.IsAny<AiToolRequestContext>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Array.Empty<IAiTool>());
        _executor = new Mock<IAiToolExecutor>();

        _adminCaller = new CallerContext(Guid.CreateVersion7(), AdminRoles, CallerType.User);
        _userCaller = new CallerContext(Guid.CreateVersion7(), UserRoles, CallerType.User);

        _coreApi = new Mock<IDncModuleApi>();
        _coreApi
            .Setup(api => api.GetCurrentUserAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => _currentUser!);

        _service = CreateService(_db);
    }

    private AiChatService CreateService(AiDbContext db) => new(
        db,
        _ollama.Object,
        _queue,
        _settings.Object,
        _contextManager.Object,
        _registry.Object,
        _executor.Object,
        Mock.Of<IAuditLogger>(),
        NullLogger<AiChatService>.Instance,
        _coreApi.Object,
        assertions: null);

    [TestCleanup]
    public void Cleanup()
    {
        _queue.Dispose();
        _db.Dispose();
    }

    private DncCurrentUser? _currentUser;

    private void ActAs(CallerContext caller, string[] roles)
        => _currentUser = new DncCurrentUser(caller.UserId.ToString(), "User", string.Empty, "en-US", "UTC", roles);

    [TestMethod]
    public async Task SetConversationModeAsync_Administrator_SwitchesToAdmin()
    {
        ActAs(_adminCaller, AdminRoles);
        var conversation = await SeedConversationAsync(_adminCaller.UserId, "normal");

        var result = await _service.SetConversationModeAsync(_adminCaller, conversation.Id, "admin");

        Assert.AreEqual(AiConversationModeOutcome.Updated, result.Outcome);
        Assert.AreEqual("admin", result.Mode);
        Assert.AreEqual("admin", await ReadModeAsync(conversation.Id));
    }

    [TestMethod]
    public async Task SetConversationModeAsync_NonAdministrator_IsRefused()
    {
        ActAs(_userCaller, UserRoles);
        var conversation = await SeedConversationAsync(_userCaller.UserId, "normal");

        var result = await _service.SetConversationModeAsync(_userCaller, conversation.Id, "admin");

        Assert.AreEqual(AiConversationModeOutcome.AdministratorRequired, result.Outcome);
        Assert.AreEqual("normal", await ReadModeAsync(conversation.Id));
    }

    [TestMethod]
    public async Task SetConversationModeAsync_UnknownMode_IsInvalid()
    {
        ActAs(_adminCaller, AdminRoles);
        var conversation = await SeedConversationAsync(_adminCaller.UserId, "normal");

        var result = await _service.SetConversationModeAsync(_adminCaller, conversation.Id, "sudo");

        Assert.AreEqual(AiConversationModeOutcome.InvalidMode, result.Outcome);
        Assert.AreEqual("normal", await ReadModeAsync(conversation.Id));
    }

    [TestMethod]
    public async Task SetConversationModeAsync_OtherUsersConversation_IsNotFound()
    {
        ActAs(_adminCaller, AdminRoles);
        var conversation = await SeedConversationAsync(_userCaller.UserId, "normal");

        var result = await _service.SetConversationModeAsync(_adminCaller, conversation.Id, "admin");

        Assert.AreEqual(AiConversationModeOutcome.NotFound, result.Outcome);
        Assert.AreEqual("normal", await ReadModeAsync(conversation.Id));
    }

    [TestMethod]
    public async Task ConfirmAdminOperationAsync_Declined_LeavesSystemUnchanged()
    {
        ActAs(_adminCaller, AdminRoles);
        var conversation = await SeedConversationAsync(_adminCaller.UserId, "admin");
        await SeedProposalAsync(conversation.Id, "call-1", "module.restart", "dotnetcloud.notes");

        var result = await _service.ConfirmAdminOperationAsync(_adminCaller, conversation.Id, "call-1", approved: false);

        Assert.AreEqual(AiAdminConfirmationOutcome.Declined, result.Outcome);
        Assert.AreEqual("module.restart", result.Operation);
        _coreApi.Verify(
            api => api.ExecuteAdminOperationAsync(It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<int?>(), It.IsAny<CancellationToken>()),
            Times.Never);
        StringAssert.Contains(await ReadProposalContentAsync(conversation.Id, "call-1"), "\"status\":\"declined\"");
    }

    [TestMethod]
    public async Task ConfirmAdminOperationAsync_Approved_RunsTheRecordedProposal()
    {
        ActAs(_adminCaller, AdminRoles);
        var conversation = await SeedConversationAsync(_adminCaller.UserId, "admin");
        await SeedProposalAsync(conversation.Id, "call-1", "module.restart", "dotnetcloud.notes");
        _coreApi
            .Setup(api => api.ExecuteAdminOperationAsync("module.restart", "dotnetcloud.notes", null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DncAdminOperationResult(true, "restart requested", string.Empty, string.Empty, 8));

        var result = await _service.ConfirmAdminOperationAsync(_adminCaller, conversation.Id, "call-1", approved: true);

        Assert.AreEqual(AiAdminConfirmationOutcome.Executed, result.Outcome);
        Assert.IsTrue(result.Success);
        StringAssert.Contains(result.Message, "restart requested");
        _coreApi.Verify(
            api => api.ExecuteAdminOperationAsync("module.restart", "dotnetcloud.notes", null, It.IsAny<CancellationToken>()),
            Times.Once);
        StringAssert.Contains(await ReadProposalContentAsync(conversation.Id, "call-1"), "\"status\":\"executed\"");
    }

    [TestMethod]
    public async Task ConfirmAdminOperationAsync_SecondConfirmation_IsAlreadyDecidedAndRunsNothing()
    {
        ActAs(_adminCaller, AdminRoles);
        var conversation = await SeedConversationAsync(_adminCaller.UserId, "admin");
        await SeedProposalAsync(conversation.Id, "call-1", "module.restart", "dotnetcloud.notes");
        _coreApi
            .Setup(api => api.ExecuteAdminOperationAsync("module.restart", "dotnetcloud.notes", null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DncAdminOperationResult(true, "restart requested", string.Empty, string.Empty, 8));

        await _service.ConfirmAdminOperationAsync(_adminCaller, conversation.Id, "call-1", approved: true);
        var second = await _service.ConfirmAdminOperationAsync(_adminCaller, conversation.Id, "call-1", approved: true);

        Assert.AreEqual(AiAdminConfirmationOutcome.AlreadyDecided, second.Outcome);
        _coreApi.Verify(
            api => api.ExecuteAdminOperationAsync("module.restart", "dotnetcloud.notes", null, It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [TestMethod]
    public async Task ConfirmAdminOperationAsync_SecondConfirmationWhileFirstIsRunning_IsAlreadyDecided()
    {
        ActAs(_adminCaller, AdminRoles);
        var conversation = await SeedConversationAsync(_adminCaller.UserId, "admin");
        await SeedProposalAsync(conversation.Id, "call-1", "module.restart", "dotnetcloud.notes");

        AiAdminConfirmationResult? concurrent = null;
        _coreApi
            .Setup(api => api.ExecuteAdminOperationAsync("module.restart", "dotnetcloud.notes", null, It.IsAny<CancellationToken>()))
            .Returns(async () =>
            {
                // While the approved operation is running, a second confirmation arrives from
                // another request: the proposal is already claimed and must not run again.
                await using var secondDb = new AiDbContext(_dbOptions);
                var secondService = CreateService(secondDb);
                concurrent = await secondService.ConfirmAdminOperationAsync(
                    _adminCaller, conversation.Id, "call-1", approved: true);
                return new DncAdminOperationResult(true, "restart requested", string.Empty, string.Empty, 8);
            });

        var first = await _service.ConfirmAdminOperationAsync(_adminCaller, conversation.Id, "call-1", approved: true);

        Assert.AreEqual(AiAdminConfirmationOutcome.Executed, first.Outcome);
        Assert.IsNotNull(concurrent);
        Assert.AreEqual(AiAdminConfirmationOutcome.AlreadyDecided, concurrent!.Outcome);
        _coreApi.Verify(
            api => api.ExecuteAdminOperationAsync("module.restart", "dotnetcloud.notes", null, It.IsAny<CancellationToken>()),
            Times.Once);
        StringAssert.Contains(await ReadProposalContentAsync(conversation.Id, "call-1"), "\"status\":\"executed\"");
    }

    [TestMethod]
    public async Task ConversationMessage_ContentIsConcurrencyToken_StaleClaimIsRejected()
    {
        ActAs(_adminCaller, AdminRoles);
        var conversation = await SeedConversationAsync(_adminCaller.UserId, "admin");
        await SeedProposalAsync(conversation.Id, "call-1", "module.restart", "dotnetcloud.notes");

        // A request that read the pending proposal before another request decided it.
        await using var staleDb = new AiDbContext(_dbOptions);
        var stale = await staleDb.Conversations
            .Include(c => c.Messages)
            .SingleAsync(c => c.Id == conversation.Id);
        var staleProposal = stale.Messages.Single();

        var winner = await _db.ConversationMessages.SingleAsync(m => m.Id == staleProposal.Id);
        winner.Content = "{\"status\":\"executed\"}";
        await _db.SaveChangesAsync();

        staleProposal.Content = "{\"status\":\"executing\"}";
        await Assert.ThrowsExactlyAsync<DbUpdateConcurrencyException>(() => staleDb.SaveChangesAsync());
    }

    [TestMethod]
    public async Task ConfirmAdminOperationAsync_NormalModeConversation_IsNotInAdminMode()
    {
        ActAs(_adminCaller, AdminRoles);
        var conversation = await SeedConversationAsync(_adminCaller.UserId, "normal");
        await SeedProposalAsync(conversation.Id, "call-1", "module.restart", "dotnetcloud.notes");

        var result = await _service.ConfirmAdminOperationAsync(_adminCaller, conversation.Id, "call-1", approved: true);

        Assert.AreEqual(AiAdminConfirmationOutcome.NotInAdminMode, result.Outcome);
        _coreApi.Verify(
            api => api.ExecuteAdminOperationAsync(It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<int?>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [TestMethod]
    public async Task ConfirmAdminOperationAsync_NonAdministrator_IsRefused()
    {
        ActAs(_userCaller, UserRoles);
        var conversation = await SeedConversationAsync(_userCaller.UserId, "admin");
        await SeedProposalAsync(conversation.Id, "call-1", "module.restart", "dotnetcloud.notes");

        var result = await _service.ConfirmAdminOperationAsync(_userCaller, conversation.Id, "call-1", approved: true);

        Assert.AreEqual(AiAdminConfirmationOutcome.AdministratorRequired, result.Outcome);
        _coreApi.Verify(
            api => api.ExecuteAdminOperationAsync(It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<int?>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [TestMethod]
    public async Task ConfirmAdminOperationAsync_ReadOnlyProposalIsNotConfirmable()
    {
        ActAs(_adminCaller, AdminRoles);
        var conversation = await SeedConversationAsync(_adminCaller.UserId, "admin");
        await SeedProposalAsync(conversation.Id, "call-1", "version", null);

        var result = await _service.ConfirmAdminOperationAsync(_adminCaller, conversation.Id, "call-1", approved: true);

        Assert.AreEqual(AiAdminConfirmationOutcome.InvalidProposal, result.Outcome);
        _coreApi.Verify(
            api => api.ExecuteAdminOperationAsync(It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<int?>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [TestMethod]
    public async Task SendMessageAsync_MoreThanThreeAdminOperations_ThrowsToolLoopException()
    {
        ActAs(_adminCaller, AdminRoles);
        var conversation = await SeedConversationAsync(_adminCaller.UserId, "admin");
        _ollama
            .Setup(o => o.ChatAsync(It.IsAny<LlmRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new LlmResponse
            {
                Model = "gpt-oss:20b",
                Message = new LlmMessage("assistant", string.Empty),
                Done = true,
                ToolCalls =
                [
                    new LlmToolCall("call-1", AdminOperationsTool.ToolName, "{\"operation\":\"version\"}"),
                    new LlmToolCall("call-2", AdminOperationsTool.ToolName, "{\"operation\":\"version\"}"),
                    new LlmToolCall("call-3", AdminOperationsTool.ToolName, "{\"operation\":\"version\"}"),
                    new LlmToolCall("call-4", AdminOperationsTool.ToolName, "{\"operation\":\"version\"}"),
                ],
            });

        await Assert.ThrowsExactlyAsync<AiToolLoopException>(
            () => _service.SendMessageAsync(_adminCaller, conversation.Id, "run four admin operations"));

        _executor.Verify(
            e => e.ExecuteAsync(It.IsAny<AiToolRequestContext>(), It.IsAny<IReadOnlyList<LlmToolCall>>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    private async Task<Conversation> SeedConversationAsync(Guid ownerId, string mode)
    {
        var conversation = new Conversation
        {
            Id = Guid.CreateVersion7(),
            OwnerId = ownerId,
            Title = "Test",
            Model = "gpt-8b",
            Mode = mode,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow,
        };
        _db.Conversations.Add(conversation);
        await _db.SaveChangesAsync();
        return conversation;
    }

    private async Task SeedProposalAsync(Guid conversationId, string toolCallId, string operation, string? moduleId)
    {
        var content = System.Text.Json.JsonSerializer.Serialize(new
        {
            status = "confirmation_required",
            operation,
            module = moduleId,
            lines = (int?)null,
            message = "awaiting confirmation",
        });

        _db.ConversationMessages.Add(new ConversationMessage
        {
            Id = Guid.CreateVersion7(),
            ConversationId = conversationId,
            Role = "tool",
            Content = content,
            ToolCallId = toolCallId,
            ToolName = AdminOperationsTool.ToolName,
            CreatedAt = DateTime.UtcNow,
        });
        await _db.SaveChangesAsync();
    }

    private async Task<string> ReadModeAsync(Guid conversationId)
        => await _db.Conversations.AsNoTracking()
            .Where(c => c.Id == conversationId)
            .Select(c => c.Mode)
            .SingleAsync();

    private async Task<string> ReadProposalContentAsync(Guid conversationId, string toolCallId)
        => await _db.ConversationMessages.AsNoTracking()
            .Where(m => m.ConversationId == conversationId && m.ToolCallId == toolCallId)
            .Select(m => m.Content)
            .SingleAsync();
}
