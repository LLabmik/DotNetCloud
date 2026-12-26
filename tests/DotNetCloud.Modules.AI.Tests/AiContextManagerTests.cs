using DotNetCloud.Core.AI;
using DotNetCloud.Core.Capabilities;
using DotNetCloud.Modules.AI.Data;
using DotNetCloud.Modules.AI.Data.Services;
using DotNetCloud.Modules.AI.Models;
using DotNetCloud.Modules.AI.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace DotNetCloud.Modules.AI.Tests;

/// <summary>
/// Tests for <see cref="AiContextManager"/> — context projection, compaction triggers, summary
/// watermark, hard-drop fallback and session state.
/// </summary>
[TestClass]
public class AiContextManagerTests
{
    private string _dbName = null!;
    private DbContextOptions<AiDbContext> _dbOptions = null!;
    private AiDbContext _db = null!;
    private Mock<IOllamaClient> _ollamaMock = null!;
    private Mock<IAiSettingsProvider> _settingsMock = null!;
    private Mock<IAuditLogger> _auditMock = null!;
    private Mock<IServiceScopeFactory> _scopeFactoryMock = null!;
    private AiCompactionTracker _tracker = null!;
    private AiCompletionQueue _queue = null!;
    private AiContextManager _manager = null!;

    [TestInitialize]
    public void Setup()
    {
        _dbName = Guid.CreateVersion7().ToString();
        _dbOptions = new DbContextOptionsBuilder<AiDbContext>()
            .UseInMemoryDatabase(_dbName)
            .Options;
        _db = new AiDbContext(_dbOptions);
        _ollamaMock = new Mock<IOllamaClient>();
        _settingsMock = new Mock<IAiSettingsProvider>();
        _auditMock = new Mock<IAuditLogger>();
        _scopeFactoryMock = new Mock<IServiceScopeFactory>();
        _tracker = new AiCompactionTracker();
        _queue = new AiCompletionQueue(TimeSpan.Zero);
        SetupSettings();
        _manager = CreateManager(_queue);
    }

    [TestCleanup]
    public void Cleanup()
    {
        _queue.Dispose();
        _db.Dispose();
    }

    [TestMethod]
    public async Task EnsureFitsAsync_BelowHighWater_ReturnsNormalWithoutCompaction()
    {
        var conversation = await SeedConversationAsync("Small", MakeMessage("user", "hello"));
        var pending = MakeMessage("user", "hi");

        var result = await _manager.EnsureFitsAsync(conversation, pending, AiContextCallSite.AgentLoopIteration);

        Assert.AreEqual(AiContextDecision.Normal, result.Decision);
        Assert.IsNull(conversation.Summary);
        _ollamaMock.Verify(o => o.ChatAsync(It.IsAny<LlmRequest>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [TestMethod]
    public async Task EnsureFitsAsync_AgentLoopIteration_AboveHighWater_CompactsSynchronously()
    {
        SetupSettings(highWater: 300, lowWater: 250, minGrowth: 0);
        LlmRequest? summaryRequest = null;
        _ollamaMock.Setup(o => o.ChatAsync(It.IsAny<LlmRequest>(), It.IsAny<CancellationToken>()))
            .Callback<LlmRequest, CancellationToken>((request, _) => summaryRequest = request)
            .ReturnsAsync(SummaryResponse("Goal: test\nState: compacted"));

        var messages = Enumerable.Range(0, 6)
            .Select(i => MakeMessage(i % 2 == 0 ? "user" : "assistant", new string('a', 380), offsetMinutes: i - 6))
            .ToArray();
        var conversation = await SeedConversationAsync("Long context", messages);
        var pending = MakeMessage("user", "continue");

        var result = await _manager.EnsureFitsAsync(conversation, pending, AiContextCallSite.AgentLoopIteration);

        Assert.AreEqual(AiContextDecision.Compact, result.Decision);
        Assert.IsNotNull(conversation.Summary);
        StringAssert.Contains(conversation.Summary, "compacted");
        Assert.IsNotNull(conversation.SummaryThroughMessageId);
        Assert.IsNotNull(conversation.SummaryUpdatedAt);
        Assert.IsNull(conversation.ContextTokens);

        Assert.IsNotNull(summaryRequest);
        Assert.AreEqual(0.2, summaryRequest.Temperature);
        Assert.AreEqual(AiContextManager.SummaryMaxTokens, summaryRequest.MaxTokens);
        Assert.IsFalse(summaryRequest.Think ?? true);
        StringAssert.Contains(summaryRequest.SystemPrompt, "compact record");
    }

    [TestMethod]
    public async Task EnsureFitsAsync_ChatTurn_AboveHighWater_DoesNotCompactSynchronously()
    {
        SetupSettings(highWater: 100, lowWater: 50, minGrowth: 0);
        var messages = Enumerable.Range(0, 4)
            .Select(i => MakeMessage(i % 2 == 0 ? "user" : "assistant", new string('b', 380), offsetMinutes: i - 4))
            .ToArray();
        var conversation = await SeedConversationAsync("Busy", messages);
        var pending = MakeMessage("user", "next");

        var result = await _manager.EnsureFitsAsync(conversation, pending, AiContextCallSite.ChatTurn);

        Assert.AreEqual(AiContextDecision.Trim, result.Decision);
        Assert.IsNull(conversation.Summary);
        _ollamaMock.Verify(o => o.ChatAsync(It.IsAny<LlmRequest>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [TestMethod]
    public async Task OnTurnCompletedAsync_AboveHighWater_EnqueuesBackgroundCompactionOnce()
    {
        SetupSettings(highWater: 300, lowWater: 200, minGrowth: 0, toolReserve: 0);
        var mockQueue = new Mock<IAiCompletionQueue>();
        mockQueue
            .Setup(q => q.EnqueueBackgroundAsync(It.IsAny<Func<CancellationToken, Task>>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        var manager = CreateManager(mockQueue.Object, new AiCompactionTracker());

        var conversation = await SeedConversationAsync("Boundary", MakeMessage("user", "earlier"));
        conversation.ContextTokens = 400;
        var user = MakeMessage("user", "now");
        var assistant = MakeMessage("assistant", "answer");

        var first = await manager.OnTurnCompletedAsync(conversation, user, assistant);
        var second = await manager.OnTurnCompletedAsync(conversation, user, assistant);

        Assert.IsTrue(first.QueuedBackgroundCompaction);
        Assert.IsFalse(second.QueuedBackgroundCompaction);
        mockQueue.Verify(
            q => q.EnqueueBackgroundAsync(It.IsAny<Func<CancellationToken, Task>>(), It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [TestMethod]
    public async Task OnTurnCompletedAsync_BelowHighWater_DoesNotEnqueue()
    {
        SetupSettings(highWater: 300, lowWater: 200, minGrowth: 0, toolReserve: 0);
        var mockQueue = new Mock<IAiCompletionQueue>();
        var manager = CreateManager(mockQueue.Object, new AiCompactionTracker());

        var conversation = await SeedConversationAsync("Short");
        conversation.ContextTokens = 50;
        var user = MakeMessage("user", "hi");
        var assistant = MakeMessage("assistant", "ok");

        var result = await manager.OnTurnCompletedAsync(conversation, user, assistant);

        Assert.IsFalse(result.QueuedBackgroundCompaction);
        mockQueue.Verify(
            q => q.EnqueueBackgroundAsync(It.IsAny<Func<CancellationToken, Task>>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [TestMethod]
    public async Task OnTurnCompletedAsync_Hysteresis_DoesNotEnqueueWithinMinGrowth()
    {
        SetupSettings(highWater: 100, lowWater: 50, minGrowth: 1000, toolReserve: 0);
        var mockQueue = new Mock<IAiCompletionQueue>();
        var manager = CreateManager(mockQueue.Object, new AiCompactionTracker());

        var conversation = await SeedConversationAsync("Hysteresis");
        conversation.ContextTokens = 400;
        conversation.SummaryUpdatedAt = DateTime.UtcNow.AddMinutes(-1);
        var user = MakeMessage("user", "hi");
        var assistant = MakeMessage("assistant", "ok");

        var result = await manager.OnTurnCompletedAsync(conversation, user, assistant);

        Assert.IsFalse(result.QueuedBackgroundCompaction);
        mockQueue.Verify(
            q => q.EnqueueBackgroundAsync(It.IsAny<Func<CancellationToken, Task>>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [TestMethod]
    public async Task OnTaskCompletedAsync_AboveLowWater_CompactsToLowWater()
    {
        SetupSettings(highWater: 500, lowWater: 250, minGrowth: 0);
        _ollamaMock.Setup(o => o.ChatAsync(It.IsAny<LlmRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(SummaryResponse("Goal: done\nState: complete"));

        var messages = Enumerable.Range(0, 6)
            .Select(i => MakeMessage(i % 2 == 0 ? "user" : "assistant", new string('c', 380), offsetMinutes: i - 6))
            .ToArray();
        var conversation = await SeedConversationAsync("Task", messages);

        var result = await _manager.OnTaskCompletedAsync(conversation);

        Assert.AreEqual(AiContextDecision.Compact, result.Decision);
        Assert.IsNotNull(conversation.Summary);
    }

    [TestMethod]
    public async Task RecoverFromProviderErrorAsync_HardDropsOldestExchanges()
    {
        SetupSettings(highWater: 100, lowWater: 80, minGrowth: 0);
        var messages = Enumerable.Range(0, 6)
            .Select(i => MakeMessage(i % 2 == 0 ? "user" : "assistant", new string('d', 380), offsetMinutes: i - 6))
            .ToArray();
        var conversation = await SeedConversationAsync("Recover", messages);

        var result = await _manager.RecoverFromProviderErrorAsync(conversation);

        Assert.AreEqual(AiContextDecision.HardDrop, result.Decision);
        Assert.IsNull(conversation.Summary);
        Assert.IsNotNull(conversation.SummaryThroughMessageId);
        Assert.IsNull(conversation.ContextTokens);
        var active = AiContextPromptBuilder.GetActiveMessages(conversation, null);
        Assert.IsTrue(active.Count < messages.Length);
        Assert.AreEqual(messages[^1].Id, active[^1].Id);
        _ollamaMock.Verify(o => o.ChatAsync(It.IsAny<LlmRequest>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [TestMethod]
    public async Task CompactCore_SummaryDoesNotReduceContext_HardDropsInstead()
    {
        SetupSettings(highWater: 100, lowWater: 250, minGrowth: 0);
        _ollamaMock.Setup(o => o.ChatAsync(It.IsAny<LlmRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(SummaryResponse(new string('s', 4000)));

        var messages = Enumerable.Range(0, 4)
            .Select(i => MakeMessage(i % 2 == 0 ? "user" : "assistant", new string('e', 380), offsetMinutes: i - 4))
            .ToArray();
        var conversation = await SeedConversationAsync("No reduction", messages);

        var result = await _manager.OnTaskCompletedAsync(conversation);

        Assert.AreEqual(AiContextDecision.HardDrop, result.Decision);
        Assert.IsNull(conversation.Summary);
        Assert.IsNotNull(conversation.SummaryThroughMessageId);
    }

    [TestMethod]
    public async Task Compaction_SurvivesReload_WithWatermarkAndRollingSummary()
    {
        SetupSettings(highWater: 300, lowWater: 250, minGrowth: 0);
        _ollamaMock.Setup(o => o.ChatAsync(It.IsAny<LlmRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(SummaryResponse("Goal: durable\nState: compacted"));

        var messages = Enumerable.Range(0, 6)
            .Select(i => MakeMessage(i % 2 == 0 ? "user" : "assistant", new string('f', 380), offsetMinutes: i - 6))
            .ToArray();
        var conversation = await SeedConversationAsync("Durable", messages);

        await _manager.EnsureFitsAsync(conversation, MakeMessage("user", "go"), AiContextCallSite.AgentLoopIteration);

        _db.Dispose();
        _db = new AiDbContext(_dbOptions);
        var reloaded = await _db.Conversations
            .Include(c => c.Messages)
            .SingleAsync(c => c.Id == conversation.Id);
        var active = AiContextPromptBuilder.GetActiveMessages(reloaded, null);
        var prompt = AiContextPromptBuilder.BuildSystemPrompt(reloaded);

        Assert.IsNotNull(reloaded.Summary);
        Assert.IsNotNull(reloaded.SummaryThroughMessageId);
        StringAssert.Contains(prompt, "ROLLING SUMMARY");
        StringAssert.Contains(prompt, "Goal: durable");
        StringAssert.Contains(prompt, "SESSION STATE");
        Assert.IsTrue(active.Count < messages.Length);
        Assert.IsFalse(active.Any(m => m.Id == reloaded.SummaryThroughMessageId));
    }

    [TestMethod]
    public async Task HardDrop_NeverSplitsToolResultFromItsAssistantMessage()
    {
        var messages = new[]
        {
            ("user", new string('g', 38)),
            ("assistant", new string('h', 38)),
            ("tool", new string('i', 38)),
            ("user", new string('j', 38)),
            ("assistant", new string('k', 38))
        }
        .Select((m, i) => MakeMessage(m.Item1, m.Item2, offsetMinutes: i - 5))
        .ToArray();
        var conversation = await SeedConversationAsync("Pair", messages);
        var stateTokens = AiTokenEstimator.EstimateTokens(AiContextPromptBuilder.BuildSessionStateBlock(conversation));
        SetupSettings(highWater: 100, lowWater: stateTokens + 30, minGrowth: 0);

        await _manager.RecoverFromProviderErrorAsync(conversation);

        Assert.AreEqual(messages[2].Id, conversation.SummaryThroughMessageId, "the watermark must end on the tool result, not inside the pair");
    }

    [TestMethod]
    public async Task HardDrop_NothingDropped_KeepsExistingSummary()
    {
        var covered = MakeMessage("user", "covered by summary", offsetMinutes: -5);
        var activeMessage = MakeMessage("user", "recent message", offsetMinutes: -1);
        var conversation = await SeedConversationAsync("Single unit", covered, activeMessage);
        conversation.Summary = "Goal: keep me";
        conversation.SummaryThroughMessageId = covered.Id;
        conversation.SummaryUpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();
        SetupSettings(highWater: 100, lowWater: 200, minGrowth: 0);

        var result = await _manager.RecoverFromProviderErrorAsync(conversation);

        Assert.AreEqual(AiContextDecision.HardDrop, result.Decision);
        Assert.AreEqual("Goal: keep me", conversation.Summary,
            "a hard drop that drops nothing must not erase the summary covering earlier messages");
        Assert.AreEqual(covered.Id, conversation.SummaryThroughMessageId);
    }

    [TestMethod]
    public async Task EnsureFitsAsync_ToolSchemaTokens_CountTowardProjection()
    {
        SetupSettings(highWater: 300, lowWater: 250, minGrowth: 0);
        var conversation = await SeedConversationAsync("Schema", MakeMessage("user", "hello"));
        var pending = MakeMessage("user", "hi");

        var result = await _manager.EnsureFitsAsync(
            conversation, pending, AiContextCallSite.ChatTurn, toolSchemaTokens: 400);

        Assert.IsTrue(result.ProjectedTokens >= 400);
        Assert.AreEqual(AiContextDecision.Trim, result.Decision);
    }

    [TestMethod]
    public async Task EnsureFitsAsync_MeasuredPrompt_IncludesNewMessagesSinceMeasurement()
    {
        SetupSettings(highWater: 300, lowWater: 250, minGrowth: 0);
        var assistant = MakeMessage("assistant", "answer", offsetMinutes: -2);
        var toolResult = MakeMessage("tool", new string('t', 800), offsetMinutes: -1);
        var conversation = await SeedConversationAsync("Measured", assistant, toolResult);
        conversation.ContextTokens = 100;
        conversation.SummaryThroughMessageId = null;
        await _db.SaveChangesAsync();
        var pending = MakeMessage("user", "next", offsetMinutes: 1);

        var result = await _manager.EnsureFitsAsync(conversation, pending, AiContextCallSite.ChatTurn);

        Assert.IsTrue(result.ProjectedTokens > 200,
            "the tool result added after the measured prompt must be projected");
        Assert.AreEqual(AiContextDecision.Trim, result.Decision);
    }

    [TestMethod]
    public void SessionStateBlock_IsBoundedAndIncludesGoal()
    {
        var conversation = new Conversation
        {
            Id = Guid.CreateVersion7(),
            Title = new string('x', 5000),
            Model = "gpt-oss:20b"
        };

        var block = AiContextPromptBuilder.BuildSessionStateBlock(conversation);

        Assert.IsTrue(AiTokenEstimator.EstimateTokens(block) <= AiContextPromptBuilder.SessionStateMaxTokens);
        StringAssert.Contains(block, "SESSION STATE");
        StringAssert.Contains(block, "Goal:");
    }

    [TestMethod]
    public async Task GetUsageAsync_UsesConversationContextTokensAndSettings()
    {
        SetupSettings(highWater: 45000, lowWater: 30000);
        var messages = new[]
        {
            MakeMessage("user", "hello"),
            MakeMessage("assistant", "world")
        };
        var conversation = await SeedConversationAsync("Usage", messages);
        conversation.ContextTokens = 900;

        var usage = await _manager.GetUsageAsync(conversation);

        Assert.AreEqual(900, usage.ContextTokens);
        Assert.AreEqual(2000, usage.ContextWindowTokens);
        Assert.AreEqual(45000, usage.HighWaterTokens);
        Assert.AreEqual(AiCompactionState.Idle, usage.CompactionState);
        Assert.IsNull(usage.SummaryThroughMessageId);
        Assert.IsTrue(usage.CanCompact);
    }

    [TestMethod]
    public async Task GetUsageAsync_FallsBackToLastAssistantPromptTokens()
    {
        var assistant = MakeMessage("assistant", "answer");
        assistant.PromptTokens = 1234;
        var messages = new[]
        {
            MakeMessage("user", "question"),
            assistant
        };
        var conversation = await SeedConversationAsync("Prompt tokens", messages);

        var usage = await _manager.GetUsageAsync(conversation);

        Assert.AreEqual(1234, usage.ContextTokens);
    }

    [TestMethod]
    public async Task GetUsageAsync_ReportsQueuedStateAndWatermark()
    {
        var messages = new[]
        {
            MakeMessage("user", "old"),
            MakeMessage("assistant", "reply")
        };
        var conversation = await SeedConversationAsync("Queued", messages);
        conversation.SummaryThroughMessageId = messages[0].Id;
        _tracker.TryBeginQueued(conversation.Id);

        var usage = await _manager.GetUsageAsync(conversation);

        Assert.AreEqual(AiCompactionState.Queued, usage.CompactionState);
        Assert.AreEqual(messages[0].Id, usage.SummaryThroughMessageId);
    }

    [TestMethod]
    public async Task RequestManualCompactionAsync_OnlyOneMessage_ReturnsNothingToCompact()
    {
        var conversation = await SeedConversationAsync("Single", MakeMessage("user", "hello"));

        var result = await _manager.RequestManualCompactionAsync(conversation.Id);

        Assert.AreEqual(AiCompactionRequestOutcome.NothingToCompact, result.Outcome);
    }

    [TestMethod]
    public async Task RequestManualCompactionAsync_AlreadyQueued_ReturnsAlreadyBusy()
    {
        var messages = new[]
        {
            MakeMessage("user", "one"),
            MakeMessage("assistant", "two")
        };
        var conversation = await SeedConversationAsync("Busy", messages);
        _tracker.TryBeginQueued(conversation.Id);

        var result = await _manager.RequestManualCompactionAsync(conversation.Id);

        Assert.AreEqual(AiCompactionRequestOutcome.AlreadyBusy, result.Outcome);
        Assert.IsTrue(_tracker.GetState(conversation.Id) == AiCompactionState.Queued);
    }

    [TestMethod]
    public async Task RequestManualCompactionAsync_QueuesBackgroundJobAndReturnsPosition()
    {
        var mockQueue = new Mock<IAiCompletionQueue>();
        mockQueue
            .Setup(q => q.EnqueueBackground(It.IsAny<Func<CancellationToken, Task>>(), It.IsAny<CancellationToken>()))
            .Returns(new AiQueuedBackground(Task.CompletedTask, () => 2, () => 3));
        var tracker = new AiCompactionTracker();
        var manager = CreateManager(mockQueue.Object, tracker);
        var messages = new[]
        {
            MakeMessage("user", "one"),
            MakeMessage("assistant", "two")
        };
        var conversation = await SeedConversationAsync("Manual", messages);

        var result = await manager.RequestManualCompactionAsync(conversation.Id);

        Assert.AreEqual(AiCompactionRequestOutcome.Queued, result.Outcome);
        Assert.AreEqual(2, result.QueuedPosition);
        Assert.AreEqual(3, result.QueueTotal);
        Assert.AreEqual(AiCompactionState.Queued, tracker.GetState(conversation.Id));
        mockQueue.Verify(
            q => q.EnqueueBackground(It.IsAny<Func<CancellationToken, Task>>(), It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [TestMethod]
    public async Task CompactConversationAsync_Manual_BelowHighWaterStillCompacts()
    {
        SetupSettings(highWater: 10000, lowWater: 30000, minGrowth: 0);
        _ollamaMock.Setup(o => o.ChatAsync(It.IsAny<LlmRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(SummaryResponse("Goal: manual\nState: compacted"));
        var messages = Enumerable.Range(0, 4)
            .Select(i => MakeMessage(i % 2 == 0 ? "user" : "assistant", new string('m', 380), offsetMinutes: i - 4))
            .ToArray();
        var conversation = await SeedConversationAsync("Manual below high water", messages);

        var result = await _manager.CompactConversationAsync(conversation.Id, AiCompactionTrigger.Manual);

        Assert.AreEqual(AiContextDecision.Compact, result.Decision);
        var reloaded = await _db.Conversations.Include(c => c.Messages).SingleAsync(c => c.Id == conversation.Id);
        Assert.IsNotNull(reloaded.Summary);
        Assert.IsNotNull(reloaded.SummaryThroughMessageId);
        Assert.IsTrue(AiContextPromptBuilder.GetActiveMessages(reloaded, null).Count < messages.Length);
    }

    [TestMethod]
    public async Task GetUsageAsync_AfterCompaction_IgnoresStaleAssistantPromptTokens()
    {
        SetupSettings(highWater: 45000, lowWater: 30000);
        var assistant = MakeMessage("assistant", new string('z', 380), offsetMinutes: -1);
        assistant.PromptTokens = 40000;
        var messages = new[]
        {
            MakeMessage("user", new string('z', 380), offsetMinutes: -2),
            assistant
        };
        var conversation = await SeedConversationAsync("Stale", messages);
        conversation.Summary = "Goal: compact";
        conversation.SummaryUpdatedAt = DateTime.UtcNow;
        conversation.SummaryThroughMessageId = assistant.Id;

        var usage = await _manager.GetUsageAsync(conversation);

        Assert.IsTrue(
            usage.ContextTokens < 40000,
            $"Expected a compacted estimate instead of the stale prompt count, got {usage.ContextTokens}.");
    }

    private AiContextManager CreateManager(IAiCompletionQueue queue, AiCompactionTracker? tracker = null)
        => new(
            _db,
            _ollamaMock.Object,
            queue,
            _settingsMock.Object,
            _auditMock.Object,
            tracker ?? _tracker,
            _scopeFactoryMock.Object,
            NullLogger<AiContextManager>.Instance);

    private void SetupSettings(
        int highWater = 300,
        int lowWater = 200,
        int minGrowth = 0,
        int window = 2000,
        int outputReserve = 0,
        int safetyMargin = 0,
        int toolReserve = 0)
    {
        _settingsMock.Setup(s => s.GetContextWindowTokensAsync(It.IsAny<CancellationToken>())).ReturnsAsync(window);
        _settingsMock.Setup(s => s.GetOutputReserveTokensAsync(It.IsAny<CancellationToken>())).ReturnsAsync(outputReserve);
        _settingsMock.Setup(s => s.GetSafetyMarginTokensAsync(It.IsAny<CancellationToken>())).ReturnsAsync(safetyMargin);
        _settingsMock.Setup(s => s.GetHighWaterTokensAsync(It.IsAny<CancellationToken>())).ReturnsAsync(highWater);
        _settingsMock.Setup(s => s.GetLowWaterTokensAsync(It.IsAny<CancellationToken>())).ReturnsAsync(lowWater);
        _settingsMock.Setup(s => s.GetMinGrowthSinceCompactionAsync(It.IsAny<CancellationToken>())).ReturnsAsync(minGrowth);
        _settingsMock.Setup(s => s.GetToolResultMaxTokensAsync(It.IsAny<CancellationToken>())).ReturnsAsync(toolReserve);
    }

    private async Task<Conversation> SeedConversationAsync(
        string title,
        params ConversationMessage[] messages)
    {
        var now = DateTime.UtcNow;
        var conversation = new Conversation
        {
            Id = Guid.CreateVersion7(),
            OwnerId = Guid.CreateVersion7(),
            Title = title,
            Model = "gpt-oss:20b",
            CreatedAt = now.AddHours(-1),
            UpdatedAt = now
        };

        foreach (var message in messages)
        {
            message.ConversationId = conversation.Id;
            conversation.Messages.Add(message);
        }

        _db.Conversations.Add(conversation);
        await _db.SaveChangesAsync();
        return conversation;
    }

    private static ConversationMessage MakeMessage(string role, string content, double offsetMinutes = 0)
        => new()
        {
            Id = Guid.CreateVersion7(),
            Role = role,
            Content = content,
            CreatedAt = DateTime.UtcNow.AddMinutes(offsetMinutes - 10)
        };

    private static LlmResponse SummaryResponse(string content)
        => new()
        {
            Model = "gpt-oss:20b",
            Message = new LlmMessage("assistant", content),
            Done = true,
            EvalCount = AiTokenEstimator.EstimateTokens(content)
        };
}
