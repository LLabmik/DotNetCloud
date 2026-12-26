using System.Text.Json;
using DotNetCloud.Core.Authorization;
using DotNetCloud.Core.Grpc;
using DotNetCloud.Modules.AI.Host.Controllers;
using DotNetCloud.Modules.AI.Models;
using DotNetCloud.Modules.AI.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Moq;

namespace DotNetCloud.Modules.AI.Tests;

/// <summary>
/// Covers the Phase 3 context-visibility endpoints on <see cref="AiChatController"/>: the
/// conversation context fields, the stats context query and the manual compaction response.
/// </summary>
[TestClass]
public class AiChatControllerContextTests
{
    private Mock<IAiChatService> _chatService = null!;
    private Mock<IAiSettingsProvider> _settingsProvider = null!;
    private Mock<IAiContextManager> _contextManager = null!;
    private Guid _userId;
    private AiChatController _controller = null!;

    [TestInitialize]
    public void Setup()
    {
        _userId = Guid.CreateVersion7();
        _chatService = new Mock<IAiChatService>();
        _settingsProvider = new Mock<IAiSettingsProvider>();
        _contextManager = new Mock<IAiContextManager>();
        _controller = new AiChatController(_chatService.Object, _settingsProvider.Object, _contextManager.Object)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    RequestServices = new StubServiceProvider(new StubAssertionAccessor(_userId))
                }
            }
        };
    }

    [TestMethod]
    public async Task GetConversation_ReturnsContextUsageFields()
    {
        var conversation = BuildConversation();
        _chatService
            .Setup(s => s.GetConversationAsync(It.IsAny<CallerContext>(), conversation.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(conversation);
        _contextManager
            .Setup(m => m.GetUsageAsync(conversation, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AiContextUsage
            {
                ContextTokens = 12480,
                ContextWindowTokens = 65536,
                HighWaterTokens = 45000,
                CompactionState = AiCompactionState.Idle,
                SummaryThroughMessageId = Guid.CreateVersion7(),
                CanCompact = true
            });

        var result = await _controller.GetConversation(conversation.Id, CancellationToken.None);

        var ok = result as OkObjectResult;
        Assert.IsNotNull(ok);
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(ok.Value));
        Assert.AreEqual(12480, json.RootElement.GetProperty("ContextTokens").GetInt32());
        Assert.AreEqual(65536, json.RootElement.GetProperty("ContextWindowTokens").GetInt32());
        Assert.AreEqual(45000, json.RootElement.GetProperty("HighWaterTokens").GetInt32());
        Assert.AreEqual("idle", json.RootElement.GetProperty("CompactionState").GetString());
        Assert.AreEqual(JsonValueKind.String, json.RootElement.GetProperty("SummaryThroughMessageId").ValueKind);
        Assert.IsTrue(json.RootElement.GetProperty("CanCompact").GetBoolean());
    }

    [TestMethod]
    public async Task GetConversationStats_WithOwnedConversation_ReturnsContextFields()
    {
        var conversation = BuildConversation();
        _chatService
            .Setup(s => s.GetConversationStatsAsync(_userId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AiConversationStatsDto
            {
                TotalConversations = 3,
                LastActivityAt = DateTime.UtcNow
            });
        _chatService
            .Setup(s => s.GetConversationAsync(It.IsAny<CallerContext>(), conversation.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(conversation);
        _contextManager
            .Setup(m => m.GetUsageAsync(conversation, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AiContextUsage
            {
                ContextTokens = 900,
                ContextWindowTokens = 65536,
                HighWaterTokens = 45000,
                CompactionState = AiCompactionState.Running,
                SummaryThroughMessageId = null,
                CanCompact = false
            });

        var result = await _controller.GetConversationStats(conversation.Id, CancellationToken.None);

        var ok = result as OkObjectResult;
        Assert.IsNotNull(ok);
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(ok.Value));
        Assert.AreEqual(3, json.RootElement.GetProperty("totalConversations").GetInt32());
        Assert.AreEqual(900, json.RootElement.GetProperty("contextTokens").GetInt32());
        Assert.AreEqual(65536, json.RootElement.GetProperty("contextWindowTokens").GetInt32());
        Assert.AreEqual(45000, json.RootElement.GetProperty("highWaterTokens").GetInt32());
        Assert.AreEqual("running", json.RootElement.GetProperty("compactionState").GetString());
        Assert.AreEqual(JsonValueKind.Null, json.RootElement.GetProperty("summaryThroughMessageId").ValueKind);
        Assert.IsFalse(json.RootElement.GetProperty("canCompact").GetBoolean());
    }

    [TestMethod]
    public async Task GetConversationStats_NoConversation_ReturnsWindowFromSettings()
    {
        _chatService
            .Setup(s => s.GetConversationStatsAsync(_userId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AiConversationStatsDto { TotalConversations = 0 });
        _settingsProvider
            .Setup(s => s.GetContextWindowTokensAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(65536);
        _settingsProvider
            .Setup(s => s.GetHighWaterTokensAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(45000);

        var result = await _controller.GetConversationStats(null, CancellationToken.None);

        var ok = result as OkObjectResult;
        Assert.IsNotNull(ok);
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(ok.Value));
        Assert.AreEqual(65536, json.RootElement.GetProperty("contextWindowTokens").GetInt32());
        Assert.AreEqual(45000, json.RootElement.GetProperty("highWaterTokens").GetInt32());
        Assert.AreEqual("idle", json.RootElement.GetProperty("compactionState").GetString());
        Assert.AreEqual(JsonValueKind.Null, json.RootElement.GetProperty("contextTokens").ValueKind);
    }

    [TestMethod]
    public async Task CompactConversation_Queued_ReturnsPositionAndCompactionState()
    {
        var conversationId = Guid.CreateVersion7();
        _chatService
            .Setup(s => s.RequestCompactionAsync(It.IsAny<CallerContext>(), conversationId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AiCompactionRequestResult
            {
                Outcome = AiCompactionRequestOutcome.Queued,
                QueuedPosition = 2,
                QueueTotal = 3
            });

        var result = await _controller.CompactConversation(conversationId, CancellationToken.None);

        var ok = result as OkObjectResult;
        Assert.IsNotNull(ok);
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(ok.Value));
        Assert.AreEqual("queued", json.RootElement.GetProperty("status").GetString());
        Assert.AreEqual(2, json.RootElement.GetProperty("position").GetInt32());
        Assert.AreEqual(3, json.RootElement.GetProperty("total").GetInt32());
        Assert.AreEqual("queued", json.RootElement.GetProperty("compactionState").GetString());
    }

    [TestMethod]
    public async Task CompactConversation_AlreadyBusy_ReturnsConflict()
    {
        var conversationId = Guid.CreateVersion7();
        _chatService
            .Setup(s => s.RequestCompactionAsync(It.IsAny<CallerContext>(), conversationId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AiCompactionRequestResult { Outcome = AiCompactionRequestOutcome.AlreadyBusy });

        var result = await _controller.CompactConversation(conversationId, CancellationToken.None);

        Assert.IsInstanceOfType<ConflictObjectResult>(result);
        Assert.AreEqual(StatusCodes.Status409Conflict, ((ConflictObjectResult)result).StatusCode);
    }

    [TestMethod]
    public async Task CompactConversation_NothingToCompact_ReturnsConflict()
    {
        var conversationId = Guid.CreateVersion7();
        _chatService
            .Setup(s => s.RequestCompactionAsync(It.IsAny<CallerContext>(), conversationId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AiCompactionRequestResult { Outcome = AiCompactionRequestOutcome.NothingToCompact });

        var result = await _controller.CompactConversation(conversationId, CancellationToken.None);

        Assert.IsInstanceOfType<ConflictObjectResult>(result);
        Assert.AreEqual(StatusCodes.Status409Conflict, ((ConflictObjectResult)result).StatusCode);
    }

    [TestMethod]
    public async Task CompactConversation_NotOwned_ReturnsNotFound()
    {
        var conversationId = Guid.CreateVersion7();
        _chatService
            .Setup(s => s.RequestCompactionAsync(It.IsAny<CallerContext>(), conversationId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AiCompactionRequestResult { Outcome = AiCompactionRequestOutcome.NotFound });

        var result = await _controller.CompactConversation(conversationId, CancellationToken.None);

        Assert.IsInstanceOfType<NotFoundResult>(result);
    }

    private Conversation BuildConversation()
    {
        var now = DateTime.UtcNow;
        var conversation = new Conversation
        {
            Id = Guid.CreateVersion7(),
            OwnerId = _userId,
            Title = "Context",
            Model = "gpt-oss:20b",
            CreatedAt = now.AddMinutes(-5),
            UpdatedAt = now
        };
        conversation.Messages.Add(new ConversationMessage
        {
            Id = Guid.CreateVersion7(),
            ConversationId = conversation.Id,
            Role = "user",
            Content = "hello",
            CreatedAt = now.AddMinutes(-2)
        });
        conversation.Messages.Add(new ConversationMessage
        {
            Id = Guid.CreateVersion7(),
            ConversationId = conversation.Id,
            Role = "assistant",
            Content = "world",
            CreatedAt = now.AddMinutes(-1)
        });
        return conversation;
    }

    private sealed class StubServiceProvider(IModuleUserAssertionAccessor accessor) : IServiceProvider
    {
        public object? GetService(Type serviceType) =>
            serviceType == typeof(IModuleUserAssertionAccessor) ? accessor : null;
    }

    private sealed class StubAssertionAccessor(Guid? userId) : IModuleUserAssertionAccessor
    {
        public Guid? GetCurrentUserId() => userId;
    }
}
