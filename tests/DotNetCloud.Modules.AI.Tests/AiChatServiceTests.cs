using DotNetCloud.Core.AI;
using DotNetCloud.Core.Authorization;
using DotNetCloud.Core.Capabilities;
using DotNetCloud.Modules.AI.Data;
using DotNetCloud.Modules.AI.Data.Services;
using DotNetCloud.Modules.AI.Models;
using DotNetCloud.Modules.AI.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace DotNetCloud.Modules.AI.Tests;

/// <summary>
/// Tests for <see cref="AiChatService"/>.
/// </summary>
[TestClass]
public class AiChatServiceTests
{
    private AiDbContext _db;
    private AiChatService _service;
    private Mock<IOllamaClient> _ollamaMock;
    private Mock<IAiSettingsProvider> _settingsMock;
    private Mock<IAiContextManager> _contextManagerMock;
    private Mock<IAiToolExecutor> _toolExecutorMock;
    private AiCompletionQueue _queue;
    private CallerContext _caller;

    [TestInitialize]
    public void Setup()
    {
        var options = new DbContextOptionsBuilder<AiDbContext>()
            .UseInMemoryDatabase(Guid.CreateVersion7().ToString())
            .Options;
        _db = new AiDbContext(options);
        _ollamaMock = new Mock<IOllamaClient>();
        _settingsMock = new Mock<IAiSettingsProvider>();
        _settingsMock.Setup(s => s.GetDefaultModelAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync("gpt-oss:20b");
        _contextManagerMock = new Mock<IAiContextManager>();
        _contextManagerMock
            .Setup(m => m.EnsureFitsAsync(
                It.IsAny<Conversation>(), It.IsAny<ConversationMessage>(), It.IsAny<AiContextCallSite>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AiContextFitResult());
        _contextManagerMock
            .Setup(m => m.OnTurnCompletedAsync(
                It.IsAny<Conversation>(), It.IsAny<ConversationMessage>(), It.IsAny<ConversationMessage>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AiContextFitResult());
        _contextManagerMock
            .Setup(m => m.GetCompactionState(It.IsAny<Guid>()))
            .Returns(AiCompactionState.Idle);
        _contextManagerMock
            .Setup(m => m.GetUsageAsync(It.IsAny<Conversation>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AiContextUsage
            {
                ContextTokens = 10,
                ContextWindowTokens = 65536,
                HighWaterTokens = 45000
            });
        _toolExecutorMock = new Mock<IAiToolExecutor>();
        _toolExecutorMock
            .Setup(e => e.GetToolDefinitions(It.IsAny<AiToolExecutionContext?>()))
            .Returns([]);
        _queue = new AiCompletionQueue();
        _service = new AiChatService(
            _db,
            _ollamaMock.Object,
            _queue,
            _settingsMock.Object,
            _contextManagerMock.Object,
            Mock.Of<IAuditLogger>(),
            NullLogger<AiChatService>.Instance,
            _toolExecutorMock.Object);
        _caller = new CallerContext(Guid.CreateVersion7(), new[] { "user" }, CallerType.User);
    }

    [TestCleanup]
    public void Cleanup()
    {
        _queue.Dispose();
        _db.Dispose();
    }

    [TestMethod]
    public async Task CreateConversation_ValidInput_ReturnsConversation()
    {
        var conversation = await _service.CreateConversationAsync(_caller, "Test Chat", null);

        Assert.IsNotNull(conversation);
        Assert.AreEqual("Test Chat", conversation.Title);
        Assert.AreEqual("gpt-oss:20b", conversation.Model);
        Assert.AreEqual(_caller.UserId, conversation.OwnerId);
    }

    [TestMethod]
    public async Task CreateConversation_NullTitle_DefaultsToNewConversation()
    {
        var conversation = await _service.CreateConversationAsync(_caller, null, null);

        Assert.AreEqual("New Conversation", conversation.Title);
        Assert.AreEqual("gpt-oss:20b", conversation.Model);
    }

    [TestMethod]
    public async Task CreateConversation_WithSystemPrompt_StoresPrompt()
    {
        var prompt = "You are a helpful coding assistant.";
        var conversation = await _service.CreateConversationAsync(_caller, "Code Help", prompt);

        Assert.AreEqual(prompt, conversation.SystemPrompt);
        Assert.AreEqual("gpt-oss:20b", conversation.Model);
    }

    [TestMethod]
    public async Task GetConversation_OwnedByUser_ReturnsConversation()
    {
        var created = await _service.CreateConversationAsync(_caller, "Test", null);

        var result = await _service.GetConversationAsync(_caller, created.Id);

        Assert.IsNotNull(result);
        Assert.AreEqual(created.Id, result.Id);
    }

    [TestMethod]
    public async Task GetConversation_OwnedByOtherUser_ReturnsNull()
    {
        var created = await _service.CreateConversationAsync(_caller, "Test", null);

        var otherCaller = new CallerContext(Guid.CreateVersion7(), new[] { "user" }, CallerType.User);
        var result = await _service.GetConversationAsync(otherCaller, created.Id);

        Assert.IsNull(result);
    }

    [TestMethod]
    public async Task ListConversations_ReturnsOnlyOwnedConversations()
    {
        await _service.CreateConversationAsync(_caller, "Chat 1", null);
        await _service.CreateConversationAsync(_caller, "Chat 2", null);

        var otherCaller = new CallerContext(Guid.CreateVersion7(), new[] { "user" }, CallerType.User);
        await _service.CreateConversationAsync(otherCaller, "Other Chat", null);

        var conversations = await _service.ListConversationsAsync(_caller);

        Assert.AreEqual(2, conversations.Count);
    }

    [TestMethod]
    public async Task DeleteConversation_OwnedByUser_ReturnsTrue()
    {
        var created = await _service.CreateConversationAsync(_caller, "To Delete", null);

        var result = await _service.DeleteConversationAsync(_caller, created.Id);

        Assert.IsTrue(result);
    }

    [TestMethod]
    public async Task DeleteConversation_SoftDeleteHidesFromList()
    {
        var created = await _service.CreateConversationAsync(_caller, "To Delete", null);

        await _service.DeleteConversationAsync(_caller, created.Id);

        var conversations = await _service.ListConversationsAsync(_caller);
        Assert.AreEqual(0, conversations.Count);
    }

    [TestMethod]
    public async Task DeleteConversation_NonExistent_ReturnsFalse()
    {
        var result = await _service.DeleteConversationAsync(_caller, Guid.CreateVersion7());
        Assert.IsFalse(result);
    }

    [TestMethod]
    public async Task SendMessage_PersistsUserAndAssistantMessages()
    {
        var conversation = await _service.CreateConversationAsync(_caller, "Test", null);

        _ollamaMock.Setup(o => o.ChatAsync(It.IsAny<LlmRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new LlmResponse
            {
                Model = "gpt-oss:20b",
                Message = new LlmMessage("assistant", "Hello! How can I help?"),
                Done = true,
                EvalCount = 10,
                PromptEvalCount = 5
            });

        var response = await _service.SendMessageAsync(_caller, conversation.Id, "Hello");

        Assert.AreEqual("Hello! How can I help?", response.Message.Content);

        // Verify messages were persisted
        var loaded = await _service.GetConversationAsync(_caller, conversation.Id);
        Assert.IsNotNull(loaded);
        Assert.AreEqual(2, loaded.Messages.Count); // user + assistant

        var user = loaded.Messages.Single(m => m.Role == "user");
        var assistant = loaded.Messages.Single(m => m.Role == "assistant");
        Assert.IsTrue(user.TokenCount is > 0, "user messages are persisted with an estimated token count");
        Assert.AreEqual(10, assistant.TokenCount);
        Assert.AreEqual(5, assistant.PromptTokens);
        Assert.AreEqual(5, loaded.ContextTokens);
    }

    [TestMethod]
    public async Task SendMessage_OversizedNewestMessage_IsTruncatedToTokenBudget()
    {
        LlmRequest? captured = null;
        _ollamaMock.Setup(o => o.ChatAsync(It.IsAny<LlmRequest>(), It.IsAny<CancellationToken>()))
            .Callback<LlmRequest, CancellationToken>((request, _) => captured = request)
            .ReturnsAsync(new LlmResponse
            {
                Model = "gpt-oss:20b",
                Message = new LlmMessage("assistant", "ok"),
                Done = true
            });

        var conversation = await _service.CreateConversationAsync(_caller, "Budget", null);
        var systemTokens = AiTokenEstimator.EstimateTokens(
            AiContextPromptBuilder.BuildSystemPrompt(conversation));
        SetupContextBudget(
            contextWindow: systemTokens + 300,
            outputReserve: 0,
            safetyMargin: 0,
            highWater: systemTokens + 200);
        var oversized = new string('a', 2000);

        await _service.SendMessageAsync(_caller, conversation.Id, oversized);

        Assert.IsNotNull(captured);
        Assert.AreEqual(1, captured.Messages.Count);
        var content = captured.Messages[0].Content;
        Assert.IsTrue(content.Length < oversized.Length, "the oversized message must be shortened");
        StringAssert.Contains(content, "truncated");
        Assert.IsTrue(
            AiTokenEstimator.EstimateTokens(content) <= 200,
            "truncated content must fit the prompt budget");
    }

    [TestMethod]
    public async Task SendMessage_LongHistory_SelectsNewestMessagesThatFitTheTokenBudget()
    {
        LlmRequest? captured = null;
        _ollamaMock.Setup(o => o.ChatAsync(It.IsAny<LlmRequest>(), It.IsAny<CancellationToken>()))
            .Callback<LlmRequest, CancellationToken>((request, _) => captured = request)
            .ReturnsAsync(new LlmResponse
            {
                Model = "gpt-oss:20b",
                Message = new LlmMessage("assistant", "ok"),
                Done = true
            });

        var conversation = await _service.CreateConversationAsync(_caller, "History", null);
        var systemTokens = AiTokenEstimator.EstimateTokens(
            AiContextPromptBuilder.BuildSystemPrompt(conversation));
        SetupContextBudget(
            contextWindow: systemTokens + 300,
            outputReserve: 0,
            safetyMargin: 0,
            highWater: systemTokens + 100);
        var oldest = new string('a', 380); // ~100 tokens
        var newer = new string('b', 190);  // ~50 tokens
        _db.ConversationMessages.Add(new ConversationMessage
        {
            Id = Guid.CreateVersion7(),
            ConversationId = conversation.Id,
            Role = "user",
            Content = oldest,
            CreatedAt = DateTime.UtcNow.AddMinutes(-2)
        });
        _db.ConversationMessages.Add(new ConversationMessage
        {
            Id = Guid.CreateVersion7(),
            ConversationId = conversation.Id,
            Role = "assistant",
            Content = newer,
            CreatedAt = DateTime.UtcNow.AddMinutes(-1)
        });
        await _db.SaveChangesAsync();

        await _service.SendMessageAsync(_caller, conversation.Id, "Hello");

        Assert.IsNotNull(captured);
        Assert.AreEqual(2, captured.Messages.Count);
        Assert.AreEqual(newer, captured.Messages[0].Content);
        Assert.AreEqual("Hello", captured.Messages[1].Content);
    }

    [TestMethod]
    public async Task SendMessageStreaming_PersistsPromptTokensAndContextTokens()
    {
        _ollamaMock.Setup(o => o.ChatStreamingAsync(It.IsAny<LlmRequest>(), It.IsAny<CancellationToken>()))
            .Returns((LlmRequest _, CancellationToken _) => StreamChunks());

        var conversation = await _service.CreateConversationAsync(_caller, "Stream", null);

        await foreach (var _ in _service.SendMessageStreamingAsync(_caller, conversation.Id, "Hi"))
        {
        }

        var loaded = await _service.GetConversationAsync(_caller, conversation.Id);
        Assert.IsNotNull(loaded);
        var assistant = loaded.Messages.Single(m => m.Role == "assistant");
        Assert.AreEqual(11, assistant.PromptTokens);
        Assert.AreEqual(2, assistant.TokenCount);
        Assert.AreEqual("Hi!", assistant.Content);
        Assert.AreEqual(11, loaded.ContextTokens);
    }

    [TestMethod]
    public async Task SendMessageStreaming_ContextLimitBeforeContent_RecoversAndRetriesOnce()
    {
        var calls = 0;
        _ollamaMock
            .Setup(o => o.ChatStreamingAsync(It.IsAny<LlmRequest>(), It.IsAny<CancellationToken>()))
            .Returns((LlmRequest _, CancellationToken _) =>
            {
                calls++;
                return calls == 1
                    ? ThrowingStream(new AiContextLimitException("The prompt exceeds the model's context length."))
                    : StreamChunks();
            });
        _contextManagerMock
            .Setup(m => m.RecoverFromProviderErrorAsync(It.IsAny<Conversation>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AiContextFitResult { Decision = AiContextDecision.HardDrop });

        var conversation = await _service.CreateConversationAsync(_caller, "Recover stream", null);
        var chunks = new List<LlmResponseChunk>();
        await foreach (var chunk in _service.SendMessageStreamingAsync(_caller, conversation.Id, "too long"))
        {
            chunks.Add(chunk);
        }

        Assert.AreEqual(2, calls);
        Assert.IsTrue(chunks.Any(c => c.Done && c.Content == "!"));
        _contextManagerMock.Verify(
            m => m.RecoverFromProviderErrorAsync(It.IsAny<Conversation>(), It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [TestMethod]
    public async Task SendMessageStreaming_ContextLimitAfterContent_RecoversWithoutReplayingAnswer()
    {
        var calls = 0;
        _ollamaMock
            .Setup(o => o.ChatStreamingAsync(It.IsAny<LlmRequest>(), It.IsAny<CancellationToken>()))
            .Returns((LlmRequest _, CancellationToken _) =>
            {
                calls++;
                return StreamTextThenContextLimit();
            });
        _contextManagerMock
            .Setup(m => m.RecoverFromProviderErrorAsync(It.IsAny<Conversation>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AiContextFitResult { Decision = AiContextDecision.HardDrop });

        var conversation = await _service.CreateConversationAsync(_caller, "Recover mid-stream", null);
        var chunks = new List<LlmResponseChunk>();
        await foreach (var chunk in _service.SendMessageStreamingAsync(_caller, conversation.Id, "too long"))
        {
            chunks.Add(chunk);
        }

        Assert.AreEqual(1, calls, "content was already streamed, so the answer must not be replayed");
        _contextManagerMock.Verify(
            m => m.RecoverFromProviderErrorAsync(It.IsAny<Conversation>(), It.IsAny<CancellationToken>()),
            Times.Once);
        var done = chunks.Last(c => c.Done);
        StringAssert.Contains(done.Content, "context window was full");
        Assert.IsFalse(done.Content.Contains("partial", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task SendMessageStreaming_OutputLengthTruncation_AppendsNoticeWithoutRecovery()
    {
        _ollamaMock
            .Setup(o => o.ChatStreamingAsync(It.IsAny<LlmRequest>(), It.IsAny<CancellationToken>()))
            .Returns((LlmRequest _, CancellationToken _) => StreamLengthTruncatedChunks());

        var conversation = await _service.CreateConversationAsync(_caller, "Truncated", null);
        var chunks = new List<LlmResponseChunk>();
        await foreach (var chunk in _service.SendMessageStreamingAsync(_caller, conversation.Id, "write a lot"))
        {
            chunks.Add(chunk);
        }

        var done = chunks.Last(c => c.Done);
        Assert.AreEqual("length", done.DoneReason);
        StringAssert.Contains(done.Content, "output token limit");
        _contextManagerMock.Verify(
            m => m.RecoverFromProviderErrorAsync(It.IsAny<Conversation>(), It.IsAny<CancellationToken>()),
            Times.Never);
        var persisted = await _service.GetConversationAsync(_caller, conversation.Id);
        StringAssert.Contains(persisted!.Messages.Last(m => m.Role == "assistant").Content, "output token limit");
    }

    [TestMethod]
    public async Task SendMessageStreaming_ToolRoundLimit_DoneChunkCarriesOnlyTheNotice()
    {
        _toolExecutorMock
            .Setup(e => e.GetToolDefinitions(It.IsAny<AiToolExecutionContext?>()))
            .Returns([new LlmToolDefinition { Name = "files.list", Description = "List" }]);
        _toolExecutorMock
            .Setup(e => e.ExecuteAsync(
                It.IsAny<LlmToolCall>(),
                It.IsAny<AiToolExecutionContext>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AiToolExecutionResult
            {
                CallId = "call-1",
                ToolName = "files.list",
                Content = "[]",
                OriginalTokens = 1
            });
        _ollamaMock
            .Setup(o => o.ChatStreamingAsync(It.IsAny<LlmRequest>(), It.IsAny<CancellationToken>()))
            .Returns((LlmRequest _, CancellationToken _) => StreamTextWithToolCallChunks());

        var conversation = await _service.CreateConversationAsync(_caller, "Tool loop", null);
        var chunks = new List<LlmResponseChunk>();
        await foreach (var chunk in _service.SendMessageStreamingAsync(_caller, conversation.Id, "loop"))
        {
            chunks.Add(chunk);
        }

        var done = chunks.Last(c => c.Done);
        StringAssert.Contains(done.Content, "Stopped after");
        Assert.IsFalse(
            done.Content.Contains("Checking.", StringComparison.Ordinal),
            "the Done chunk must carry only the notice — the answer text was already streamed");

        var persisted = await _service.GetConversationAsync(_caller, conversation.Id);
        var assistant = persisted!.Messages.Last(m => m.Role == "assistant");
        StringAssert.Contains(assistant.Content, "Checking.");
        Assert.AreEqual(
            1,
            assistant.Content.Split("Stopped after", StringSplitOptions.None).Length - 1);
    }

    [TestMethod]
    public async Task SendMessageStreaming_ConsecutiveToolErrors_StopsEarly()
    {
        _toolExecutorMock
            .Setup(e => e.GetToolDefinitions(It.IsAny<AiToolExecutionContext?>()))
            .Returns([new LlmToolDefinition { Name = "files.list", Description = "List" }]);
        _toolExecutorMock
            .Setup(e => e.ExecuteAsync(
                It.IsAny<LlmToolCall>(),
                It.IsAny<AiToolExecutionContext>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AiToolExecutionResult
            {
                CallId = "call-1",
                ToolName = "files.list",
                Content = "Unknown or unavailable tool 'files.list'.",
                IsError = true,
                OriginalTokens = 8
            });
        _ollamaMock
            .Setup(o => o.ChatStreamingAsync(It.IsAny<LlmRequest>(), It.IsAny<CancellationToken>()))
            .Returns((LlmRequest _, CancellationToken _) => StreamTextWithToolCallChunks());

        var conversation = await _service.CreateConversationAsync(_caller, "Error loop", null);
        var chunks = new List<LlmResponseChunk>();
        await foreach (var chunk in _service.SendMessageStreamingAsync(_caller, conversation.Id, "loop"))
        {
            chunks.Add(chunk);
        }

        var done = chunks.Last(c => c.Done);
        StringAssert.Contains(done.Content, "failed tool rounds");
        _toolExecutorMock.Verify(
            e => e.ExecuteAsync(
                It.IsAny<LlmToolCall>(),
                It.IsAny<AiToolExecutionContext>(),
                It.IsAny<CancellationToken>()),
            Times.Exactly(AiToolDefaults.MaxConsecutiveErrorRounds));
    }

    [TestMethod]
    public async Task SendMessage_ContextLimitError_RecoversAndRetriesOnce()
    {
        var calls = 0;
        _ollamaMock.Setup(o => o.ChatAsync(It.IsAny<LlmRequest>(), It.IsAny<CancellationToken>()))
            .Returns((LlmRequest _, CancellationToken _) =>
            {
                calls++;
                if (calls == 1)
                {
                    throw new AiContextLimitException("The prompt exceeds the model's context length.");
                }

                return Task.FromResult(new LlmResponse
                {
                    Model = "gpt-oss:20b",
                    Message = new LlmMessage("assistant", "recovered"),
                    Done = true,
                    PromptEvalCount = 20,
                    EvalCount = 3
                });
            });
        _contextManagerMock
            .Setup(m => m.RecoverFromProviderErrorAsync(It.IsAny<Conversation>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AiContextFitResult { Decision = AiContextDecision.HardDrop });

        var conversation = await _service.CreateConversationAsync(_caller, "Recover", null);

        var response = await _service.SendMessageAsync(_caller, conversation.Id, "too long");

        Assert.AreEqual("recovered", response.Message.Content);
        Assert.AreEqual(2, calls);
        _contextManagerMock.Verify(
            m => m.RecoverFromProviderErrorAsync(It.IsAny<Conversation>(), It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [TestMethod]
    public async Task SendMessageStreaming_CompactionRunning_EmitsCompactingStatus()
    {
        _contextManagerMock
            .Setup(m => m.GetCompactionState(It.IsAny<Guid>()))
            .Returns(AiCompactionState.Running);
        _ollamaMock.Setup(o => o.ChatStreamingAsync(It.IsAny<LlmRequest>(), It.IsAny<CancellationToken>()))
            .Returns((LlmRequest _, CancellationToken _) => StreamChunks());

        var conversation = await _service.CreateConversationAsync(_caller, "Compacting", null);
        var chunks = new List<LlmResponseChunk>();
        await foreach (var chunk in _service.SendMessageStreamingAsync(_caller, conversation.Id, "Hi"))
        {
            chunks.Add(chunk);
        }

        Assert.IsNotEmpty(chunks);
        Assert.AreEqual(LlmStreamStatus.Context, chunks[0].Status);
        Assert.IsTrue(chunks.Any(chunk => chunk.Status == LlmStreamStatus.Compacting));
    }

    [TestMethod]
    public async Task SendMessageStreaming_EmitsContextFramesBeforeAndAfterGeneration()
    {
        _ollamaMock.Setup(o => o.ChatStreamingAsync(It.IsAny<LlmRequest>(), It.IsAny<CancellationToken>()))
            .Returns((LlmRequest _, CancellationToken _) => StreamChunks());

        var conversation = await _service.CreateConversationAsync(_caller, "Context frames", null);
        var chunks = new List<LlmResponseChunk>();
        await foreach (var chunk in _service.SendMessageStreamingAsync(_caller, conversation.Id, "Hi"))
        {
            chunks.Add(chunk);
        }

        Assert.IsTrue(chunks.Count >= 3);
        Assert.AreEqual(LlmStreamStatus.Context, chunks[0].Status);
        Assert.AreEqual(65536, chunks[0].ContextWindowTokens);
        Assert.AreEqual(45000, chunks[0].HighWaterTokens);
        Assert.AreEqual("idle", chunks[0].CompactionState);
        Assert.AreEqual(LlmStreamStatus.Context, chunks[^1].Status);
    }

    [TestMethod]
    public async Task RequestCompactionAsync_OwnedConversation_DelegatesToContextManager()
    {
        _contextManagerMock
            .Setup(m => m.RequestManualCompactionAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AiCompactionRequestResult
            {
                Outcome = AiCompactionRequestOutcome.Queued,
                QueuedPosition = 1,
                QueueTotal = 2
            });

        var conversation = await _service.CreateConversationAsync(_caller, "Compact", null);

        var result = await _service.RequestCompactionAsync(_caller, conversation.Id);

        Assert.AreEqual(AiCompactionRequestOutcome.Queued, result.Outcome);
        Assert.AreEqual(1, result.QueuedPosition);
        Assert.AreEqual(2, result.QueueTotal);
        _contextManagerMock.Verify(
            m => m.RequestManualCompactionAsync(conversation.Id, It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [TestMethod]
    public async Task RequestCompactionAsync_OtherUsersConversation_ReturnsNotFound()
    {
        var conversation = await _service.CreateConversationAsync(_caller, "Private", null);
        var otherCaller = new CallerContext(Guid.CreateVersion7(), ["user"], CallerType.User);

        var result = await _service.RequestCompactionAsync(otherCaller, conversation.Id);

        Assert.AreEqual(AiCompactionRequestOutcome.NotFound, result.Outcome);
        _contextManagerMock.Verify(
            m => m.RequestManualCompactionAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [TestMethod]
    public async Task SendMessage_NonExistentConversation_ThrowsInvalidOperation()
    {
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => _service.SendMessageAsync(_caller, Guid.CreateVersion7(), "Hello"));
    }

    [TestMethod]
    public async Task SendMessage_NoToolDefinitions_OmitsToolSchemas()
    {
        LlmRequest? captured = null;
        _ollamaMock.Setup(o => o.ChatAsync(It.IsAny<LlmRequest>(), It.IsAny<CancellationToken>()))
            .Returns((LlmRequest request, CancellationToken _) =>
            {
                captured = request;
                return Task.FromResult(new LlmResponse
                {
                    Model = "gpt-oss:20b",
                    Message = new LlmMessage("assistant", "ok"),
                    Done = true
                });
            });

        var conversation = await _service.CreateConversationAsync(_caller, "No tools", null);
        await _service.SendMessageAsync(_caller, conversation.Id, "Hello");

        Assert.IsNotNull(captured);
        Assert.IsNull(captured.Tools);
    }

    [TestMethod]
    public async Task SendMessage_ToolCallRoundTrip_ExecutesToolAndReturnsFinalAnswer()
    {
        var toolDefinition = new LlmToolDefinition
        {
            Name = "files.list",
            Description = "List files",
            ParametersJson = """{"type":"object","properties":{}}"""
        };
        _toolExecutorMock
            .Setup(e => e.GetToolDefinitions(It.IsAny<AiToolExecutionContext?>()))
            .Returns([toolDefinition]);

        AiToolExecutionContext? observedContext = null;
        _toolExecutorMock
            .Setup(e => e.ExecuteAsync(
                It.IsAny<LlmToolCall>(),
                It.IsAny<AiToolExecutionContext>(),
                It.IsAny<CancellationToken>()))
            .Callback<LlmToolCall, AiToolExecutionContext, CancellationToken>((_, context, _) => observedContext = context)
            .ReturnsAsync(new AiToolExecutionResult
            {
                CallId = "call-1",
                ToolName = "files.list",
                Content = """[]""",
                OriginalTokens = 1
            });

        var requests = new List<LlmRequest>();
        var callCount = 0;
        _ollamaMock
            .Setup(o => o.ChatAsync(It.IsAny<LlmRequest>(), It.IsAny<CancellationToken>()))
            .Returns((LlmRequest request, CancellationToken _) =>
            {
                requests.Add(request);
                callCount++;
                return Task.FromResult(callCount == 1
                    ? new LlmResponse
                    {
                        Model = "gpt-4o",
                        Message = new LlmMessage("assistant", string.Empty)
                        {
                            ToolCalls =
                            [
                                new LlmToolCall
                                {
                                    Id = "call-1",
                                    Name = "files.list",
                                    ArgumentsJson = """{"scope":"own"}"""
                                }
                            ]
                        },
                        Done = true,
                        PromptEvalCount = 50,
                        EvalCount = 5
                    }
                    : new LlmResponse
                    {
                        Model = "gpt-4o",
                        Message = new LlmMessage("assistant", "Here are your files."),
                        Done = true,
                        PromptEvalCount = 80,
                        EvalCount = 4
                    });
            });

        var conversation = await _service.CreateConversationAsync(_caller, "Tools", null);
        var response = await _service.SendMessageAsync(_caller, conversation.Id, "list files");

        Assert.AreEqual("Here are your files.", response.Message.Content);
        Assert.HasCount(2, requests);
        var firstTools = requests[0].Tools;
        Assert.IsNotNull(firstTools);
        Assert.HasCount(1, firstTools);
        Assert.AreEqual("files.list", firstTools[0].Name);

        var secondMessages = requests[1].Messages;
        var assistantToolMessage = secondMessages.Single(m => m.Role == "assistant");
        var assistantToolCalls = assistantToolMessage.ToolCalls;
        Assert.IsNotNull(assistantToolCalls);
        Assert.HasCount(1, assistantToolCalls);
        Assert.AreEqual("files.list", assistantToolCalls[0].Name);
        var toolResultMessage = secondMessages.Single(m => m.Role == "tool");
        Assert.AreEqual("call-1", toolResultMessage.ToolCallId);
        Assert.AreEqual("files.list", toolResultMessage.ToolName);
        Assert.AreEqual("[]", toolResultMessage.Content);

        Assert.IsNotNull(observedContext);
        Assert.AreEqual(_caller.UserId, observedContext.Caller.UserId);
        Assert.AreEqual(conversation.Id, observedContext.ConversationId);

        var loaded = await _service.GetConversationAsync(_caller, conversation.Id);
        Assert.IsNotNull(loaded);
        Assert.HasCount(4, loaded.Messages);
        Assert.IsTrue(loaded.Messages.Any(m => m.Role == "tool" && m.ToolName == "files.list"));
        Assert.IsTrue(loaded.Messages.Any(m => m.Role == "assistant" && !string.IsNullOrWhiteSpace(m.ToolCallsJson)));
        Assert.AreEqual(4, loaded.Messages.Single(m => m.Role == "assistant" && m.Content.Length > 0).TokenCount);

        _contextManagerMock.Verify(
            m => m.EnsureFitsAsync(
                It.IsAny<Conversation>(),
                It.IsAny<ConversationMessage>(),
                AiContextCallSite.AgentLoopIteration,
                It.IsAny<int>(),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [TestMethod]
    public async Task SendMessageStreaming_ToolCallRoundTrip_StreamsFinalAnswer()
    {
        var toolDefinition = new LlmToolDefinition
        {
            Name = "files.list",
            Description = "List files",
            ParametersJson = """{"type":"object","properties":{}}"""
        };
        _toolExecutorMock
            .Setup(e => e.GetToolDefinitions(It.IsAny<AiToolExecutionContext?>()))
            .Returns([toolDefinition]);
        _toolExecutorMock
            .Setup(e => e.ExecuteAsync(
                It.IsAny<LlmToolCall>(),
                It.IsAny<AiToolExecutionContext>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AiToolExecutionResult
            {
                CallId = "call-1",
                ToolName = "files.list",
                Content = """[]""",
                OriginalTokens = 1
            });

        var streamCalls = 0;
        _ollamaMock
            .Setup(o => o.ChatStreamingAsync(It.IsAny<LlmRequest>(), It.IsAny<CancellationToken>()))
            .Returns((LlmRequest _, CancellationToken _) =>
            {
                streamCalls++;
                return streamCalls == 1 ? StreamToolCallChunks() : StreamFinalAnswerChunks();
            });

        var conversation = await _service.CreateConversationAsync(_caller, "Stream tools", null);
        var chunks = new List<LlmResponseChunk>();
        await foreach (var chunk in _service.SendMessageStreamingAsync(_caller, conversation.Id, "list files"))
        {
            chunks.Add(chunk);
        }

        Assert.AreEqual(2, streamCalls);
        Assert.IsTrue(chunks.Any(chunk =>
            chunk.Status == LlmStreamStatus.ToolCall && chunk.ToolCalls.Count == 1));
        Assert.IsTrue(chunks.Any(chunk => chunk.Done && chunk.Content == "done."));

        var loaded = await _service.GetConversationAsync(_caller, conversation.Id);
        Assert.IsNotNull(loaded);
        Assert.HasCount(4, loaded.Messages);
        var finalAssistant = loaded.Messages.Single(m => m.Role == "assistant" && m.Content.Length > 0);
        Assert.AreEqual("Tool done.", finalAssistant.Content);
        Assert.IsTrue(loaded.Messages.Any(m => m.Role == "tool" && m.ToolName == "files.list"));

        _contextManagerMock.Verify(
            m => m.EnsureFitsAsync(
                It.IsAny<Conversation>(),
                It.IsAny<ConversationMessage>(),
                AiContextCallSite.AgentLoopIteration,
                It.IsAny<int>(),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [TestMethod]
    public async Task SendMessage_ToolConsentRequired_ReturnsRequiredScopes()
    {
        _toolExecutorMock
            .Setup(e => e.GetToolDefinitions(It.IsAny<AiToolExecutionContext?>()))
            .Returns([new LlmToolDefinition { Name = "files.read", Description = "Read" }]);
        _toolExecutorMock
            .Setup(e => e.ExecuteAsync(
                It.IsAny<LlmToolCall>(),
                It.IsAny<AiToolExecutionContext>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AiToolExecutionResult
            {
                CallId = "call-1",
                ToolName = "files.read",
                Content = "The assistant needs permission to read your files.",
                ConsentRequired = true,
                RequiredScopes = ["files:read"],
                OriginalTokens = 10
            });

        var callCount = 0;
        _ollamaMock
            .Setup(o => o.ChatAsync(It.IsAny<LlmRequest>(), It.IsAny<CancellationToken>()))
            .Returns((LlmRequest _, CancellationToken _) =>
            {
                callCount++;
                return Task.FromResult(callCount == 1
                    ? ToolCallResponse()
                    : new LlmResponse
                    {
                        Model = "gpt-4o",
                        Message = new LlmMessage("assistant", "Please grant file access."),
                        Done = true
                    });
            });

        var conversation = await _service.CreateConversationAsync(_caller, "Consent", null);
        var response = await _service.SendMessageAsync(_caller, conversation.Id, "read my file");

        Assert.AreEqual("Please grant file access.", response.Message.Content);
        CollectionAssert.AreEquivalent(new[] { "files:read" }, response.RequiredScopes.ToArray());
    }

    [TestMethod]
    public async Task SendMessageStreaming_ToolConsentRequired_EmitsConsentFrame()
    {
        _toolExecutorMock
            .Setup(e => e.GetToolDefinitions(It.IsAny<AiToolExecutionContext?>()))
            .Returns([new LlmToolDefinition { Name = "files.read", Description = "Read" }]);
        _toolExecutorMock
            .Setup(e => e.ExecuteAsync(
                It.IsAny<LlmToolCall>(),
                It.IsAny<AiToolExecutionContext>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AiToolExecutionResult
            {
                CallId = "call-1",
                ToolName = "files.read",
                Content = "The assistant needs permission to read your files.",
                ConsentRequired = true,
                RequiredScopes = ["files:read"],
                OriginalTokens = 10
            });

        var streamCalls = 0;
        _ollamaMock
            .Setup(o => o.ChatStreamingAsync(It.IsAny<LlmRequest>(), It.IsAny<CancellationToken>()))
            .Returns((LlmRequest _, CancellationToken _) =>
            {
                streamCalls++;
                return streamCalls == 1 ? StreamToolCallChunks() : StreamFinalAnswerChunks();
            });

        var conversation = await _service.CreateConversationAsync(_caller, "Consent stream", null);
        var chunks = new List<LlmResponseChunk>();
        await foreach (var chunk in _service.SendMessageStreamingAsync(_caller, conversation.Id, "read my file"))
        {
            chunks.Add(chunk);
        }

        var consentFrame = chunks.SingleOrDefault(chunk => chunk.Status == LlmStreamStatus.ConsentRequired);
        Assert.IsNotNull(consentFrame);
        CollectionAssert.AreEquivalent(new[] { "files:read" }, consentFrame.RequiredScopes.ToArray());
    }

    private static LlmResponse ToolCallResponse()
        => new()
        {
            Model = "gpt-4o",
            Message = new LlmMessage("assistant", string.Empty)
            {
                ToolCalls =
                [
                    new LlmToolCall
                    {
                        Id = "call-1",
                        Name = "files.read",
                        ArgumentsJson = """{"fileId":"00000000-0000-0000-0000-000000000001"}"""
                    }
                ]
            },
            Done = true
        };

    private static async IAsyncEnumerable<LlmResponseChunk> StreamToolCallChunks()
    {
        await Task.Yield();
        yield return new LlmResponseChunk
        {
            Model = "gpt-4o",
            Content = string.Empty,
            ToolCalls =
            [
                new LlmToolCall
                {
                    Id = "call-1",
                    Name = "files.list",
                    ArgumentsJson = """{"scope":"own"}"""
                }
            ],
            Done = false
        };
        yield return new LlmResponseChunk
        {
            Model = "gpt-4o",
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
            Model = "gpt-4o",
            Content = "Tool ",
            Done = false
        };
        yield return new LlmResponseChunk
        {
            Model = "gpt-4o",
            Content = "done.",
            Done = true,
            EvalCount = 3,
            PromptEvalCount = 30
        };
    }

    private void SetupContextBudget(int contextWindow, int outputReserve, int safetyMargin, int highWater)
    {
        _settingsMock.Setup(s => s.GetContextWindowTokensAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(contextWindow);
        _settingsMock.Setup(s => s.GetOutputReserveTokensAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(outputReserve);
        _settingsMock.Setup(s => s.GetSafetyMarginTokensAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(safetyMargin);
        _settingsMock.Setup(s => s.GetHighWaterTokensAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(highWater);
    }

    private static async IAsyncEnumerable<LlmResponseChunk> ThrowingStream(Exception exception)
    {
        await Task.Yield();
        if (exception is not null)
        {
            throw exception;
        }

        yield break;
    }

    private static async IAsyncEnumerable<LlmResponseChunk> StreamTextThenContextLimit()
    {
        await Task.Yield();
        yield return new LlmResponseChunk
        {
            Model = "gpt-4o",
            Content = "partial answer",
            Done = false
        };
        throw new AiContextLimitException("The model stopped because the context window was exhausted.");
    }

    private static async IAsyncEnumerable<LlmResponseChunk> StreamLengthTruncatedChunks()
    {
        await Task.Yield();
        yield return new LlmResponseChunk
        {
            Model = "gpt-4o",
            Content = "partial answer",
            Done = false
        };
        yield return new LlmResponseChunk
        {
            Model = "gpt-4o",
            Content = string.Empty,
            Done = true,
            DoneReason = "length",
            EvalCount = 512,
            PromptEvalCount = 40
        };
    }

    private static async IAsyncEnumerable<LlmResponseChunk> StreamTextWithToolCallChunks()
    {
        await Task.Yield();
        yield return new LlmResponseChunk
        {
            Model = "gpt-4o",
            Content = "Checking. ",
            Done = false
        };
        yield return new LlmResponseChunk
        {
            Model = "gpt-4o",
            Content = string.Empty,
            ToolCalls =
            [
                new LlmToolCall
                {
                    Id = "call-1",
                    Name = "files.list",
                    ArgumentsJson = """{"scope":"own"}"""
                }
            ],
            Done = false
        };
        yield return new LlmResponseChunk
        {
            Model = "gpt-4o",
            Content = string.Empty,
            Done = true,
            EvalCount = 2,
            PromptEvalCount = 20
        };
    }

    private static async IAsyncEnumerable<LlmResponseChunk> StreamChunks()
    {
        await Task.Yield();
        yield return new LlmResponseChunk
        {
            Model = "gpt-oss:20b",
            Content = "Hi",
            Done = false
        };
        yield return new LlmResponseChunk
        {
            Model = "gpt-oss:20b",
            Content = "!",
            Done = true,
            EvalCount = 2,
            PromptEvalCount = 11
        };
    }

    [TestMethod]
    public async Task ListModels_DelegatesToOllamaClient()
    {
        var expected = new List<LlmModelInfo>
        {
            new() { Id = "gpt-oss:20b", Name = "gpt-oss:20b", Provider = "ollama" }
        };

        _ollamaMock.Setup(o => o.ListModelsAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(expected);

        var models = await _service.ListModelsAsync(_caller);

        Assert.AreEqual(1, models.Count);
        Assert.AreEqual("gpt-oss:20b", models[0].Id);
    }
}
