using System.Runtime.CompilerServices;
using DotNetCloud.Core.AI;
using DotNetCloud.Core.Authorization;
using DotNetCloud.Modules.AI.Models;
using DotNetCloud.Modules.AI.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using IAuditLogger = DotNetCloud.Core.Capabilities.IAuditLogger;
using AuditEntry = DotNetCloud.Core.Capabilities.AuditEntry;
using AuditAction = DotNetCloud.Core.Capabilities.AuditAction;

namespace DotNetCloud.Modules.AI.Data.Services;

/// <summary>
/// Service implementation for AI chat operations.
/// Manages conversations, persists history, and routes requests to the Ollama provider.
/// </summary>
public sealed class AiChatService : IAiChatService
{
    private readonly AiDbContext _db;
    private readonly IOllamaClient _ollamaClient;
    private readonly IAiCompletionQueue _queue;
    private readonly IAiSettingsProvider _settingsProvider;
    private readonly IAiContextManager _contextManager;
    private readonly IAuditLogger _auditLogger;
    private readonly ILogger<AiChatService> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="AiChatService"/> class.
    /// </summary>
    public AiChatService(
        AiDbContext db,
        IOllamaClient ollamaClient,
        IAiCompletionQueue queue,
        IAiSettingsProvider settingsProvider,
        IAiContextManager contextManager,
        IAuditLogger auditLogger,
        ILogger<AiChatService> logger)
    {
        _db = db;
        _ollamaClient = ollamaClient;
        _queue = queue;
        _settingsProvider = settingsProvider;
        _contextManager = contextManager;
        _auditLogger = auditLogger;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task<Conversation> CreateConversationAsync(
        CallerContext caller,
        string? title,
        string? systemPrompt,
        CancellationToken cancellationToken = default)
    {
        // Users cannot choose a model — always use the admin-configured default.
        var model = await _settingsProvider.GetDefaultModelAsync(cancellationToken);

        var conversation = new Conversation
        {
            Id = Guid.CreateVersion7(),
            OwnerId = caller.UserId,
            Title = title ?? "New Conversation",
            Model = model,
            SystemPrompt = systemPrompt,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };

        _db.Conversations.Add(conversation);
        await _db.SaveChangesAsync(cancellationToken);

        await _auditLogger.LogAsync(new AuditEntry
        {
            Caller = caller,
            ModuleId = "dotnetcloud.ai",
            Action = AuditAction.Create,
            EntityType = "Conversation",
            EntityId = conversation.Id,
            Description = "create-conversation",
        }, cancellationToken);

        _logger.LogInformation("Created conversation {ConversationId} for user {UserId} with model {Model}",
            conversation.Id, caller.UserId, model);

        return conversation;
    }

    /// <inheritdoc />
    public async Task<Conversation?> GetConversationAsync(
        CallerContext caller,
        Guid conversationId,
        CancellationToken cancellationToken = default)
    {
        return await _db.Conversations
            .Include(c => c.Messages.OrderBy(m => m.CreatedAt))
            .FirstOrDefaultAsync(c => c.Id == conversationId && c.OwnerId == caller.UserId, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<Conversation>> ListConversationsAsync(
        CallerContext caller,
        CancellationToken cancellationToken = default)
    {
        return await _db.Conversations
            .Where(c => c.OwnerId == caller.UserId)
            .OrderByDescending(c => c.UpdatedAt)
            .ToListAsync(cancellationToken);
    }

    /// <inheritdoc />
    public async Task<AiConversationStatsDto> GetConversationStatsAsync(
        Guid userId,
        CancellationToken cancellationToken = default)
    {
        // Soft-deleted conversations are excluded automatically by the entity's global query filter.
        var totalConversations = await _db.Conversations
            .CountAsync(c => c.OwnerId == userId, cancellationToken);

        var lastActivityAt = await _db.Conversations
            .Where(c => c.OwnerId == userId)
            .MaxAsync(c => (DateTime?)c.UpdatedAt, cancellationToken);

        return new AiConversationStatsDto
        {
            TotalConversations = totalConversations,
            LastActivityAt = lastActivityAt
        };
    }

    /// <inheritdoc />
    public async Task<bool> DeleteConversationAsync(
        CallerContext caller,
        Guid conversationId,
        CancellationToken cancellationToken = default)
    {
        var conversation = await _db.Conversations
            .FirstOrDefaultAsync(c => c.Id == conversationId && c.OwnerId == caller.UserId, cancellationToken);

        if (conversation is null)
        {
            return false;
        }

        conversation.IsDeleted = true;
        await _db.SaveChangesAsync(cancellationToken);

        _logger.LogInformation("Soft-deleted conversation {ConversationId} for user {UserId}",
            conversationId, caller.UserId);

        return true;
    }

    /// <inheritdoc />
    public async Task<bool> RenameConversationAsync(
        CallerContext caller,
        Guid conversationId,
        string newTitle,
        CancellationToken cancellationToken = default)
    {
        var conversation = await _db.Conversations
            .FirstOrDefaultAsync(c => c.Id == conversationId && c.OwnerId == caller.UserId, cancellationToken);

        if (conversation is null)
        {
            return false;
        }

        conversation.Title = newTitle.Trim();
        conversation.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync(cancellationToken);

        _logger.LogInformation("Renamed conversation {ConversationId} for user {UserId}",
            conversationId, caller.UserId);

        return true;
    }

    /// <inheritdoc />
    public async Task<AiCompactionRequestResult> RequestCompactionAsync(
        CallerContext caller,
        Guid conversationId,
        CancellationToken cancellationToken = default)
    {
        var owned = await _db.Conversations
            .AnyAsync(c => c.Id == conversationId && c.OwnerId == caller.UserId, cancellationToken);

        if (!owned)
        {
            return new AiCompactionRequestResult { Outcome = AiCompactionRequestOutcome.NotFound };
        }

        return await _contextManager.RequestManualCompactionAsync(conversationId, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<LlmResponse> SendMessageAsync(
        CallerContext caller,
        Guid conversationId,
        string userMessage,
        CancellationToken cancellationToken = default)
    {
        var conversation = await GetConversationAsync(caller, conversationId, cancellationToken)
            ?? throw new InvalidOperationException($"Conversation {conversationId} not found or not owned by caller.");

        // Persist the user message
        var userMsg = new ConversationMessage
        {
            Id = Guid.CreateVersion7(),
            ConversationId = conversationId,
            Role = "user",
            Content = userMessage,
            TokenCount = AiTokenEstimator.EstimateTokens(userMessage),
            CreatedAt = DateTime.UtcNow
        };
        _db.ConversationMessages.Add(userMsg);

        var fit = await _contextManager.EnsureFitsAsync(
            conversation, userMsg, AiContextCallSite.ChatTurn, cancellationToken);

        // Build LLM request from conversation history
        var llmRequest = await BuildLlmRequestAsync(conversation, userMsg, cancellationToken);

        // Call Ollama through the FIFO queue so only one inference runs at a time.
        var decision = fit.Decision;
        LlmResponse response;
        try
        {
            response = await _queue.EnqueueTaskAsync(
                ct => _ollamaClient.ChatAsync(llmRequest, ct),
                cancellationToken);
        }
        catch (AiContextLimitException ex)
        {
            _logger.LogWarning(
                ex,
                "Provider reported a context-limit error for conversation {ConversationId}; hard-dropping and retrying once",
                conversationId);
            var recovery = await _contextManager.RecoverFromProviderErrorAsync(conversation, cancellationToken);
            decision = recovery.Decision;
            llmRequest = await BuildLlmRequestAsync(conversation, userMsg, cancellationToken);
            response = await _queue.EnqueueTaskAsync(
                ct => _ollamaClient.ChatAsync(llmRequest, ct),
                cancellationToken);
        }

        // Persist the assistant response
        var assistantMsg = new ConversationMessage
        {
            Id = Guid.CreateVersion7(),
            ConversationId = conversationId,
            Role = "assistant",
            Content = response.Message.Content,
            TokenCount = response.EvalCount,
            PromptTokens = response.PromptEvalCount,
            CreatedAt = DateTime.UtcNow
        };
        _db.ConversationMessages.Add(assistantMsg);

        if (response.PromptEvalCount.HasValue)
            conversation.ContextTokens = response.PromptEvalCount;

        // Auto-title from first user message if still default
        UpdateTitleFromFirstMessage(conversation, userMessage);

        // Update conversation timestamp
        conversation.UpdatedAt = DateTime.UtcNow;

        await _db.SaveChangesAsync(cancellationToken);

        _logger.LogInformation(
            "Chat completion for conversation {ConversationId}: {PromptTokens} prompt tokens, {EvalTokens} eval tokens",
            conversationId, response.PromptEvalCount, response.EvalCount);
        _logger.LogInformation(
            "AI model call for conversation {ConversationId}: projected={ProjectedTokens} actual={PromptTokens} decision={Decision}",
            conversationId, fit.ProjectedTokens, response.PromptEvalCount, decision);

        await NotifyTurnCompletedSafelyAsync(conversation, userMsg, assistantMsg, cancellationToken);

        return response;
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<LlmResponseChunk> SendMessageStreamingAsync(
        CallerContext caller,
        Guid conversationId,
        string userMessage,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var conversation = await GetConversationAsync(caller, conversationId, cancellationToken)
            ?? throw new InvalidOperationException($"Conversation {conversationId} not found or not owned by caller.");

        // Persist the user message
        var userMsg = new ConversationMessage
        {
            Id = Guid.CreateVersion7(),
            ConversationId = conversationId,
            Role = "user",
            Content = userMessage,
            TokenCount = AiTokenEstimator.EstimateTokens(userMessage),
            CreatedAt = DateTime.UtcNow
        };
        _db.ConversationMessages.Add(userMsg);
        await _db.SaveChangesAsync(cancellationToken);

        var fit = await _contextManager.EnsureFitsAsync(
            conversation, userMsg, AiContextCallSite.ChatTurn, cancellationToken);
        var contextBefore = await _contextManager.GetUsageAsync(conversation, cancellationToken);
        yield return BuildContextChunk(conversation.Model, contextBefore);
        if (fit.Decision == AiContextDecision.Compact
            || contextBefore.CompactionState != AiCompactionState.Idle
            || _contextManager.GetCompactionState(conversationId) != AiCompactionState.Idle)
        {
            yield return new LlmResponseChunk
            {
                Model = conversation.Model,
                Content = string.Empty,
                Status = LlmStreamStatus.Compacting,
                Done = false
            };
        }

        // Build LLM request from conversation history
        var llmRequest = await BuildLlmRequestAsync(conversation, userMsg, cancellationToken);

        // Enqueue the Ollama streaming call through the FIFO queue. The queue serializes
        // inference and emits a Generating marker once this request reaches the front.
        var entry = _queue.EnqueueStreaming(
            ct => _ollamaClient.ChatStreamingAsync(llmRequest, ct),
            cancellationToken);

        var reader = entry.Reader;
        var fullContent = new System.Text.StringBuilder();
        int? evalCount = null;
        int? promptEvalCount = null;
        var startedGenerating = false;

        try
        {
        // Interleave live queue-position updates while waiting for the turn, then
        // forward the streamed content once generation begins.
        while (!cancellationToken.IsCancellationRequested)
        {
            var readTask = reader.WaitToReadAsync(cancellationToken).AsTask();
            var delayTask = Task.Delay(500, cancellationToken);
            var completed = await Task.WhenAny(readTask, delayTask);

            if (completed == readTask)
            {
                // Channel completed with no more data — done.
                if (!await readTask)
                {
                    // Surface any error that terminated generation instead of silently
                    // ending the stream (the queue worker completes the channel with it).
                    await reader.Completion;
                    break;
                }

                while (reader.TryRead(out var chunk))
                {
                    if (chunk.Status == LlmStreamStatus.Queued)
                    {
                        yield return chunk;
                        continue;
                    }

                    startedGenerating = true;

                    fullContent.Append(chunk.Content);
                    if (chunk.Done)
                    {
                        evalCount = chunk.EvalCount;
                        promptEvalCount = chunk.PromptEvalCount;
                    }

                    yield return chunk;
                }
            }
            else if (!startedGenerating)
            {
                // Still waiting for the queue turn — report the live position.
                yield return new LlmResponseChunk
                {
                    Model = llmRequest.Model,
                    Content = string.Empty,
                    Status = LlmStreamStatus.Queued,
                    Done = false,
                    QueuedPosition = entry.Position,
                    QueueTotal = entry.Total
                };
            }
            // else: generating is in flight but the first token hasn't arrived yet —
            // keep waiting silently so the client stays in its "thinking" state.
        }
        }
        finally
        {
            // Persist whatever was produced, even when the client disconnected or the provider
            // errored. Otherwise the user turn stays in the history with no answer, and a retry
            // appends a second copy of the same question.
            var assistantMsg = new ConversationMessage
            {
                Id = Guid.CreateVersion7(),
                ConversationId = conversationId,
                Role = "assistant",
                Content = fullContent.ToString(),
                TokenCount = evalCount,
                PromptTokens = promptEvalCount,
                CreatedAt = DateTime.UtcNow
            };
            _db.ConversationMessages.Add(assistantMsg);

            if (promptEvalCount.HasValue)
                conversation.ContextTokens = promptEvalCount;

            UpdateTitleFromFirstMessage(conversation, userMessage);
            conversation.UpdatedAt = DateTime.UtcNow;

            await _db.SaveChangesAsync(CancellationToken.None);

            _logger.LogInformation(
                "AI model call for conversation {ConversationId}: projected={ProjectedTokens} actual={PromptTokens} decision={Decision}",
                conversationId, fit.ProjectedTokens, promptEvalCount, fit.Decision);

            try
            {
                var completion = await _contextManager.OnTurnCompletedAsync(
                    conversation, userMsg, assistantMsg, CancellationToken.None);
                if (completion.QueuedBackgroundCompaction)
                {
                    _logger.LogInformation(
                        "Queued background context compaction for conversation {ConversationId}",
                        conversationId);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(
                    ex,
                    "Context turn-completion handling failed for conversation {ConversationId}",
                    conversationId);
            }
        }

        // The final context frame lets the chat header update the measured prompt size (and any
        // compaction queued by OnTurnCompletedAsync) without waiting for the next turn.
        var contextAfter = await _contextManager.GetUsageAsync(conversation, CancellationToken.None);
        yield return BuildContextChunk(conversation.Model, contextAfter);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<LlmModelInfo>> ListModelsAsync(
        CallerContext caller,
        CancellationToken cancellationToken = default)
    {
        return await _ollamaClient.ListModelsAsync(cancellationToken);
    }

    // Appended to an oversized newest message that had to be shortened to fit the context budget.
    private const string TruncationNotice = "\n\n[… message truncated to fit the context window]";

    private static LlmResponseChunk BuildContextChunk(string model, AiContextUsage usage) => new()
    {
        Model = model,
        Content = string.Empty,
        Status = LlmStreamStatus.Context,
        Done = false,
        ContextTokens = usage.ContextTokens,
        ContextWindowTokens = usage.ContextWindowTokens,
        HighWaterTokens = usage.HighWaterTokens,
        CompactionState = usage.CompactionState.ToString().ToLowerInvariant(),
        SummaryThroughMessageId = usage.SummaryThroughMessageId,
        CanCompact = usage.CanCompact
    };

    private async Task<LlmRequest> BuildLlmRequestAsync(
        Conversation conversation,
        ConversationMessage pendingMessage,
        CancellationToken cancellationToken)
    {
        var contextWindow = await _settingsProvider.GetContextWindowTokensAsync(cancellationToken);
        if (contextWindow <= 0)
            contextWindow = AiContextDefaults.ContextWindowTokens;

        var outputReserve = await _settingsProvider.GetOutputReserveTokensAsync(cancellationToken);
        if (outputReserve < 0)
            outputReserve = AiContextDefaults.OutputReserveTokens;

        var safetyMargin = await _settingsProvider.GetSafetyMarginTokensAsync(cancellationToken);
        if (safetyMargin < 0)
            safetyMargin = AiContextDefaults.SafetyMarginTokens;

        var highWater = await _settingsProvider.GetHighWaterTokensAsync(cancellationToken);
        if (highWater <= 0)
            highWater = AiContextDefaults.HighWaterTokens;

        // Never exceed either the behavioural high-water mark or the space left in the window
        // after reserving the reply and the estimator margin.
        var windowBudget = contextWindow - outputReserve - safetyMargin;
        if (windowBudget < 1)
            windowBudget = Math.Max(1, contextWindow - outputReserve);

        var promptBudget = Math.Min(highWater, windowBudget);
        if (promptBudget < 1)
            promptBudget = Math.Max(1, contextWindow);

        var systemPrompt = AiContextPromptBuilder.BuildSystemPrompt(conversation);
        var systemTokens = AiTokenEstimator.EstimateTokens(systemPrompt);
        var historyBudget = Math.Max(1, promptBudget - systemTokens);

        // Active context: messages after the rolling-summary watermark plus the pending user
        // message (whether it was already attached to the navigation collection or only added to
        // the change tracker).
        var ordered = AiContextPromptBuilder.GetActiveMessages(conversation, pendingMessage);

        var selected = new List<LlmMessage>();
        var usedTokens = 0;
        for (var i = ordered.Count - 1; i >= 0; i--)
        {
            var message = ordered[i];
            var content = message.Content ?? string.Empty;
            var tokens = AiTokenEstimator.EstimateTokens(content);

            if (selected.Count == 0 && tokens > historyBudget)
            {
                // The previous character walk kept an oversized newest message whole, which
                // permanently overflowed the window. Truncate it and say so in the content.
                content = AiTokenEstimator.TruncateToTokenBudget(content, historyBudget, TruncationNotice);
                tokens = AiTokenEstimator.EstimateTokens(content);
                _logger.LogInformation(
                    "Truncated newest message in conversation {ConversationId} to fit the context budget ({Budget} tokens)",
                    conversation.Id, historyBudget);
            }
            else if (usedTokens + tokens > historyBudget)
            {
                break;
            }

            selected.Add(new LlmMessage(message.Role, content));
            usedTokens += tokens;
        }

        selected.Reverse();

        var maxTokens = await _settingsProvider.GetMaxTokensAsync(cancellationToken);

        return new LlmRequest
        {
            Model = conversation.Model,
            Messages = selected,
            SystemPrompt = systemPrompt,
            MaxTokens = maxTokens > 0 ? maxTokens : null
        };
    }

    private async Task NotifyTurnCompletedSafelyAsync(
        Conversation conversation,
        ConversationMessage userMsg,
        ConversationMessage assistantMsg,
        CancellationToken cancellationToken)
    {
        try
        {
            var completion = await _contextManager.OnTurnCompletedAsync(
                conversation, userMsg, assistantMsg, cancellationToken);
            if (completion.QueuedBackgroundCompaction)
            {
                _logger.LogInformation(
                    "Queued background context compaction for conversation {ConversationId}",
                    conversation.Id);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(
                ex,
                "Context turn-completion handling failed for conversation {ConversationId}",
                conversation.Id);
        }
    }

    /// <summary>
    /// Sets the conversation title from the first user message if the title is still a default placeholder.
    /// </summary>
    private static void UpdateTitleFromFirstMessage(Conversation conversation, string userMessage)
    {
        if (string.IsNullOrWhiteSpace(conversation.Title)
            || conversation.Title is "New Chat" or "New Conversation"
            || conversation.Title.StartsWith("New ", StringComparison.OrdinalIgnoreCase))
        {
            // Only auto-title on the first user message (no prior user messages persisted yet,
            // since the current one was just added)
            var userMessageCount = conversation.Messages.Count(m => m.Role == "user");
            if (userMessageCount <= 1)
            {
                conversation.Title = userMessage.Length > 60
                    ? userMessage[..60].TrimEnd() + "\u2026"
                    : userMessage;
            }
        }
    }
}
