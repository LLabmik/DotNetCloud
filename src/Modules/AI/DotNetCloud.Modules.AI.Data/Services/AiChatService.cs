using System.Runtime.CompilerServices;
using System.Text;
using DotNetCloud.Core.AI;
using DotNetCloud.Core.Authorization;
using DotNetCloud.Core.Capabilities;
using DotNetCloud.Modules.AI.Data.Services.Tools;
using DotNetCloud.Modules.AI.Models;
using DotNetCloud.Modules.AI.Services;
using DotNetCloud.Modules.Sdk.Api;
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
    private readonly IAiToolExecutor? _toolExecutor;
    private readonly IDncModuleApi? _moduleApi;
    private readonly IAiFileWriteConfirmationService? _fileWriteConfirmations;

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
        ILogger<AiChatService> logger,
        IAiToolExecutor? toolExecutor = null,
        IDncModuleApi? moduleApi = null,
        IAiFileWriteConfirmationService? fileWriteConfirmations = null)
    {
        _db = db;
        _ollamaClient = ollamaClient;
        _queue = queue;
        _settingsProvider = settingsProvider;
        _contextManager = contextManager;
        _auditLogger = auditLogger;
        _logger = logger;
        _toolExecutor = toolExecutor;
        _moduleApi = moduleApi;
        _fileWriteConfirmations = fileWriteConfirmations;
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
    public async Task<AiConversationModeOutcome> SetConversationModeAsync(
        CallerContext caller,
        Guid conversationId,
        string mode,
        CancellationToken cancellationToken = default)
    {
        if (!ConversationModes.IsValid(mode))
        {
            return AiConversationModeOutcome.InvalidMode;
        }

        var conversation = await _db.Conversations
            .FirstOrDefaultAsync(c => c.Id == conversationId && c.OwnerId == caller.UserId, cancellationToken);

        if (conversation is null)
        {
            return AiConversationModeOutcome.NotFound;
        }

        var normalized = ConversationModes.Normalize(mode);
        if (string.Equals(normalized, ConversationModes.Admin, StringComparison.Ordinal))
        {
            var roles = await ResolveRolesAsync(cancellationToken);
            if (!IsAdministrator(roles))
            {
                await _auditLogger.LogAsync(new AuditEntry
                {
                    Caller = caller,
                    ModuleId = "dotnetcloud.ai",
                    Action = AuditAction.AdminOperationDenied,
                    EntityType = "Conversation",
                    EntityId = conversationId,
                    Description = "conversation-mode=admin; outcome=forbidden"
                }, cancellationToken);
                return AiConversationModeOutcome.Forbidden;
            }
        }

        var modeChanged = !string.Equals(conversation.Mode, normalized, StringComparison.Ordinal);
        conversation.Mode = normalized;
        conversation.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync(cancellationToken);

        if (modeChanged)
        {
            // Pending proposals belong to the old mode; a mode switch invalidates them so they
            // cannot be confirmed afterwards.
            await ExpirePendingAdminConfirmationsAsync(conversationId, cancellationToken);
            await ExpirePendingFileWritesAsync(conversationId, "ModeChanged", cancellationToken);
        }

        await _auditLogger.LogAsync(new AuditEntry
        {
            Caller = caller,
            ModuleId = "dotnetcloud.ai",
            Action = AuditAction.Update,
            EntityType = "Conversation",
            EntityId = conversationId,
            Description = $"conversation-mode={normalized}"
        }, cancellationToken);

        return AiConversationModeOutcome.Updated;
    }

    private async Task ExpirePendingFileWritesAsync(
        Guid conversationId,
        string reason,
        CancellationToken cancellationToken)
    {
        if (_fileWriteConfirmations is null)
        {
            return;
        }

        try
        {
            await _fileWriteConfirmations.ExpirePendingAsync(conversationId, reason, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(
                "Expiring pending AI file writes failed with {ExceptionType}",
                ex.GetType().Name);
        }
    }

    private async Task ExpirePendingAdminConfirmationsAsync(
        Guid conversationId,
        CancellationToken cancellationToken)
    {
        var pending = await _db.AdminOperationConfirmations
            .Where(c => c.ConversationId == conversationId
                        && c.Status == AdminOperationConfirmationStatus.Pending)
            .ToListAsync(cancellationToken);
        if (pending.Count == 0)
        {
            return;
        }

        var now = DateTime.UtcNow;
        foreach (var confirmation in pending)
        {
            confirmation.Status = AdminOperationConfirmationStatus.Expired;
            confirmation.DecidedAt = now;
            confirmation.OutcomeStatus = "ModeChanged";
        }

        try
        {
            await _db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            // A concurrent confirm/decline already transitioned a row; the mode check in
            // ConfirmAsync is the authoritative gate, so a lost expiry race is harmless.
            _db.ChangeTracker.Clear();
        }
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
            CreatedAt = NextMessageTimestamp(conversation)
        };
        AddMessage(conversation, userMsg);
        // Persist the user turn before calling the provider (matching the streaming path), so a
        // failure or disconnect cannot leave the question unrecorded.
        await _db.SaveChangesAsync(cancellationToken);

        // A new user turn supersedes any file write the previous turn proposed but the user did
        // not confirm.
        await ExpirePendingFileWritesAsync(conversationId, "NewTurn", cancellationToken);

        var roles = await ResolveRolesAsync(cancellationToken);
        var toolContext = CreateToolContext(caller, conversation, roles);
        var toolSchemaTokens = GetToolSchemaTokens(toolContext);
        var fit = await _contextManager.EnsureFitsAsync(
            conversation, userMsg, AiContextCallSite.ChatTurn, toolSchemaTokens, cancellationToken);
        var decision = fit.Decision;
        var requiredScopes = new HashSet<string>(StringComparer.Ordinal);
        var adminConfirmations = new List<AiToolExecutionResult>();
        var fileWriteConfirmations = new List<AiToolExecutionResult>();
        var assistantPersisted = false;
        var partialContent = string.Empty;
        var consecutiveErrorRounds = 0;

        try
        {
            LlmResponse response;
            ConversationMessage assistantMsg;
            for (var round = 0; ; round++)
            {
                var completion = await CompleteNonStreamingRoundAsync(
                    conversation, toolContext, decision, cancellationToken);
                response = completion.Response;
                decision = completion.Decision;
                partialContent = response.Message.Content ?? string.Empty;

                if (response.PromptEvalCount.HasValue)
                    conversation.ContextTokens = response.PromptEvalCount;

                var toolCalls = response.Message.ToolCalls ?? [];
                if (toolCalls.Count > 0
                    && round < AiToolDefaults.MaxToolRounds
                    && consecutiveErrorRounds < AiToolDefaults.MaxConsecutiveErrorRounds)
                {
                    AddToolCallMessage(conversation, response, toolCalls);
                    await _db.SaveChangesAsync(cancellationToken);

                    var toolBatch = await ExecuteToolCallsAsync(
                        conversation, toolContext, toolCalls, cancellationToken);
                    consecutiveErrorRounds = toolBatch.ErrorCount > 0
                        && toolBatch.ErrorCount == toolBatch.ResultCount
                            ? consecutiveErrorRounds + 1
                            : 0;
                    foreach (var scope in toolBatch.RequiredScopes)
                    {
                        requiredScopes.Add(scope);
                    }

                    adminConfirmations.AddRange(toolBatch.AdminConfirmations);
                    fileWriteConfirmations.AddRange(toolBatch.FileWriteConfirmations);

                    var nextFit = await _contextManager.EnsureFitsAsync(
                        conversation, toolBatch.LastResultMessage, AiContextCallSite.AgentLoopIteration, toolSchemaTokens, cancellationToken);
                    decision = nextFit.Decision;
                    continue;
                }

                var content = response.Message.Content;
                if (toolCalls.Count > 0)
                {
                    content = AppendNotice(
                        content,
                        consecutiveErrorRounds >= AiToolDefaults.MaxConsecutiveErrorRounds
                            ? ToolFailureLimitNotice
                            : ToolRoundLimitNotice);
                    response = response with
                    {
                        Message = new LlmMessage("assistant", content) { ToolCalls = toolCalls }
                    };
                    // The calls were never executed, so the persisted assistant message must not
                    // carry tool_calls without matching tool results.
                    toolCalls = [];
                }
                else if (string.Equals(response.DoneReason, "length", StringComparison.OrdinalIgnoreCase))
                {
                    // Output truncated by num_predict (not a prompt overflow): keep the answer and say so.
                    content = AppendNotice(content, OutputTokenLimitNotice);
                    response = response with
                    {
                        Message = new LlmMessage("assistant", content) { ToolCalls = toolCalls }
                    };
                }

                content ??= string.Empty;
                partialContent = content;
                assistantMsg = new ConversationMessage
                {
                    Id = Guid.CreateVersion7(),
                    ConversationId = conversationId,
                    Role = "assistant",
                    Content = content,
                    ToolCallsJson = toolCalls.Count > 0 ? SerializeToolCalls(toolCalls) : null,
                    TokenCount = response.EvalCount,
                    PromptTokens = response.PromptEvalCount,
                    CreatedAt = NextMessageTimestamp(conversation)
                };
                AddMessage(conversation, assistantMsg);
                assistantPersisted = true;
                break;
            }

            // Auto-title from first user message if still default
            UpdateTitleFromFirstMessage(conversation, userMessage);

            // Update conversation timestamp
            conversation.UpdatedAt = DateTime.UtcNow;

            await _db.SaveChangesAsync(CancellationToken.None);

            _logger.LogInformation(
                "Chat completion for conversation {ConversationId}: {PromptTokens} prompt tokens, {EvalTokens} eval tokens",
                conversationId, response.PromptEvalCount, response.EvalCount);
            _logger.LogInformation(
                "AI model call for conversation {ConversationId}: projected={ProjectedTokens} actual={PromptTokens} decision={Decision}",
                conversationId, fit.ProjectedTokens, response.PromptEvalCount, decision);

            await NotifyTurnCompletedSafelyAsync(conversation, userMsg, assistantMsg, cancellationToken);

            if (adminConfirmations.Count > 0)
            {
                var last = adminConfirmations[^1];
                return response with
                {
                    RequiredScopes = requiredScopes.ToList(),
                    AdminConfirmationRequired = true,
                    AdminConfirmationId = last.AdminConfirmationId,
                    AdminOperation = last.AdminOperation,
                    AdminOperationSummary = last.AdminOperationSummary,
                    AdminConfirmations = adminConfirmations
                        .Select(c => new LlmAdminConfirmation(
                            c.AdminConfirmationId,
                            c.AdminOperation,
                            c.AdminOperationSummary))
                        .ToList()
                };
            }

            if (fileWriteConfirmations.Count > 0)
            {
                var last = fileWriteConfirmations[^1];
                return response with
                {
                    RequiredScopes = requiredScopes.ToList(),
                    FileWriteConfirmationRequired = true,
                    FileWriteConfirmationId = last.FileWriteConfirmationId,
                    FileWriteAction = last.FileWriteAction,
                    FileWriteFileName = last.FileWriteFileName,
                    FileWriteSummary = last.FileWriteSummary,
                    FileWriteConfirmations = fileWriteConfirmations
                        .Select(c => new LlmFileWriteConfirmation(
                            c.FileWriteConfirmationId,
                            c.FileWriteAction,
                            c.FileWriteFileName,
                            c.FileWriteSummary))
                        .ToList()
                };
            }

            return requiredScopes.Count > 0
                ? response with { RequiredScopes = requiredScopes.ToList() }
                : response;
        }
        finally
        {
            // Persist the partial turn even when the provider failed or the client disconnected.
            if (!assistantPersisted)
            {
                AddMessage(conversation, new ConversationMessage
                {
                    Id = Guid.CreateVersion7(),
                    ConversationId = conversationId,
                    Role = "assistant",
                    Content = partialContent,
                    TokenCount = AiTokenEstimator.EstimateTokens(partialContent),
                    CreatedAt = NextMessageTimestamp(conversation)
                });
                conversation.UpdatedAt = DateTime.UtcNow;
                await _db.SaveChangesAsync(CancellationToken.None);
            }
        }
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
            CreatedAt = NextMessageTimestamp(conversation)
        };
        AddMessage(conversation, userMsg);
        await _db.SaveChangesAsync(cancellationToken);

        // A new user turn supersedes any file write the previous turn proposed but the user did
        // not confirm.
        await ExpirePendingFileWritesAsync(conversationId, "NewTurn", cancellationToken);

        var roles = await ResolveRolesAsync(cancellationToken);
        var toolContext = CreateToolContext(caller, conversation, roles);
        var toolSchemaTokens = GetToolSchemaTokens(toolContext);
        var fit = await _contextManager.EnsureFitsAsync(
            conversation, userMsg, AiContextCallSite.ChatTurn, toolSchemaTokens, cancellationToken);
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

        var decision = fit.Decision;
        var activeContent = new StringBuilder();
        var activeToolCalls = new List<LlmToolCall>();
        int? activeEvalCount = null;
        int? activePromptEvalCount = null;
        ConversationMessage? lastAssistantMsg = null;
        var currentRoundPersisted = false;
        var consecutiveErrorRounds = 0;

        try
        {
            for (var round = 0; ; round++)
            {
                var llmRequest = await BuildLlmRequestAsync(conversation, toolContext, cancellationToken);
                currentRoundPersisted = false;
                activeContent.Clear();
                activeToolCalls.Clear();
                activeEvalCount = null;
                activePromptEvalCount = null;

                // Enqueue the Ollama streaming call through the FIFO queue. The queue serializes
                // inference and emits a Generating marker once this request reaches the front.
                var entry = _queue.EnqueueStreaming(
                    ct => _ollamaClient.ChatStreamingAsync(llmRequest, ct),
                    cancellationToken);

                var reader = entry.Reader;
                var startedGenerating = false;
                LlmResponseChunk? finalChunk = null;
                var contextLimitRetried = false;
                var contextLimitExhausted = false;
                var pollDelay = Task.Delay(500, cancellationToken);

                // Interleave live queue-position updates while waiting for the turn, then
                // forward the streamed content once generation begins.
                while (!cancellationToken.IsCancellationRequested)
                {
                    var readTask = reader.WaitToReadAsync(cancellationToken).AsTask();
                    var completed = await Task.WhenAny(readTask, pollDelay);
                    pollDelay = Task.Delay(500, cancellationToken);

                    if (completed == readTask)
                    {
                        bool hasMore;
                        try
                        {
                            hasMore = await readTask;
                            if (!hasMore)
                            {
                                // Surface any error that terminated generation instead of silently
                                // ending the stream (the queue worker completes the channel with it).
                                await reader.Completion;
                            }
                        }
                        catch (AiContextLimitException ex) when (!cancellationToken.IsCancellationRequested)
                        {
                            _logger.LogWarning(
                                ex,
                                "Provider reported a context-limit error while streaming conversation {ConversationId}",
                                conversationId);

                            if (activeContent.Length == 0 && !contextLimitRetried)
                            {
                                // Nothing reached the client yet: hard-drop the oldest history and
                                // retry the round once with a rebuilt request.
                                contextLimitRetried = true;
                                var recovery = await _contextManager.RecoverFromProviderErrorAsync(
                                    conversation, cancellationToken);
                                decision = recovery.Decision;
                                llmRequest = await BuildLlmRequestAsync(conversation, toolContext, cancellationToken);
                                entry = _queue.EnqueueStreaming(
                                    ct => _ollamaClient.ChatStreamingAsync(llmRequest, ct),
                                    cancellationToken);
                                reader = entry.Reader;
                                startedGenerating = false;
                                finalChunk = null;
                                activeContent.Clear();
                                activeToolCalls.Clear();
                                activeEvalCount = null;
                                activePromptEvalCount = null;
                                continue;
                            }

                            // Content is already on the client (or the retry also overflowed):
                            // reclaim the context so the next turn fits, and finish this answer
                            // with a truncation notice instead of replaying it.
                            await _contextManager.RecoverFromProviderErrorAsync(conversation, cancellationToken);
                            contextLimitExhausted = true;
                            break;
                        }

                        if (!hasMore)
                        {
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
                            activeContent.Append(chunk.Content);
                            MergeToolCalls(activeToolCalls, chunk.ToolCalls);

                            if (chunk.Done)
                            {
                                activeEvalCount = chunk.EvalCount;
                                activePromptEvalCount = chunk.PromptEvalCount;
                                finalChunk = chunk;
                            }
                            else
                            {
                                yield return chunk;
                            }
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

                if (activePromptEvalCount.HasValue)
                    conversation.ContextTokens = activePromptEvalCount;

                if (activeToolCalls.Count > 0
                    && round < AiToolDefaults.MaxToolRounds
                    && consecutiveErrorRounds < AiToolDefaults.MaxConsecutiveErrorRounds)
                {
                    var toolCalls = activeToolCalls.ToList();
                    var toolResponse = new LlmResponse
                    {
                        Model = llmRequest.Model,
                        Message = new LlmMessage("assistant", activeContent.ToString())
                        {
                            ToolCalls = toolCalls
                        },
                        Done = true,
                        EvalCount = activeEvalCount,
                        PromptEvalCount = activePromptEvalCount,
                        DoneReason = finalChunk?.DoneReason
                    };

                    lastAssistantMsg = AddToolCallMessage(conversation, toolResponse, toolCalls);
                    currentRoundPersisted = true;
                    await _db.SaveChangesAsync(cancellationToken);

                    yield return new LlmResponseChunk
                    {
                        Model = llmRequest.Model,
                        Content = string.Empty,
                        Status = LlmStreamStatus.ToolCall,
                        Done = false,
                        ToolCalls = toolCalls
                    };

                    var toolBatch = await ExecuteToolCallsAsync(
                        conversation, toolContext, toolCalls, cancellationToken);
                    consecutiveErrorRounds = toolBatch.ErrorCount > 0
                        && toolBatch.ErrorCount == toolBatch.ResultCount
                            ? consecutiveErrorRounds + 1
                            : 0;
                    if (toolBatch.RequiredScopes.Count > 0)
                    {
                        yield return new LlmResponseChunk
                        {
                            Model = llmRequest.Model,
                            Content = string.Empty,
                            Status = LlmStreamStatus.ConsentRequired,
                            Done = false,
                            RequiredScopes = toolBatch.RequiredScopes
                        };
                    }

                    foreach (var confirmation in toolBatch.AdminConfirmations)
                    {
                        yield return new LlmResponseChunk
                        {
                            Model = llmRequest.Model,
                            Content = string.Empty,
                            Status = LlmStreamStatus.AdminConfirmationRequired,
                            Done = false,
                            AdminConfirmationRequired = true,
                            AdminConfirmationId = confirmation.AdminConfirmationId,
                            AdminOperation = confirmation.AdminOperation,
                            AdminOperationSummary = confirmation.AdminOperationSummary
                        };
                    }

                    foreach (var confirmation in toolBatch.FileWriteConfirmations)
                    {
                        yield return new LlmResponseChunk
                        {
                            Model = llmRequest.Model,
                            Content = string.Empty,
                            Status = LlmStreamStatus.FileWriteConfirmationRequired,
                            Done = false,
                            FileWriteConfirmationRequired = true,
                            FileWriteConfirmationId = confirmation.FileWriteConfirmationId,
                            FileWriteAction = confirmation.FileWriteAction,
                            FileWriteFileName = confirmation.FileWriteFileName,
                            FileWriteSummary = confirmation.FileWriteSummary
                        };
                    }

                    var nextFit = await _contextManager.EnsureFitsAsync(
                        conversation, toolBatch.LastResultMessage, AiContextCallSite.AgentLoopIteration, toolSchemaTokens, cancellationToken);
                    decision = nextFit.Decision;
                    if (decision == AiContextDecision.Compact)
                    {
                        yield return new LlmResponseChunk
                        {
                            Model = conversation.Model,
                            Content = string.Empty,
                            Status = LlmStreamStatus.Compacting,
                            Done = false
                        };
                    }

                    continue;
                }

                var finalContent = activeContent.ToString();
                var hitToolLimit = activeToolCalls.Count > 0;
                var notice = string.Empty;
                if (hitToolLimit)
                {
                    notice = consecutiveErrorRounds >= AiToolDefaults.MaxConsecutiveErrorRounds
                        ? ToolFailureLimitNotice
                        : ToolRoundLimitNotice;
                }
                else if (contextLimitExhausted)
                {
                    notice = ContextLimitNotice;
                }
                else if (finalChunk is not null
                         && string.Equals(finalChunk.DoneReason, "length", StringComparison.OrdinalIgnoreCase))
                {
                    notice = OutputTokenLimitNotice;
                }

                if (notice.Length > 0)
                {
                    finalContent = AppendNotice(finalContent, notice);
                }

                var assistantMsg = new ConversationMessage
                {
                    Id = Guid.CreateVersion7(),
                    ConversationId = conversationId,
                    Role = "assistant",
                    Content = finalContent,
                    // Calls past the round limit were never executed: persisting them would leave
                    // an assistant tool_calls message with no matching tool results.
                    ToolCallsJson = null,
                    TokenCount = activeEvalCount,
                    PromptTokens = activePromptEvalCount,
                    CreatedAt = NextMessageTimestamp(conversation)
                };
                AddMessage(conversation, assistantMsg);
                lastAssistantMsg = assistantMsg;
                currentRoundPersisted = true;

                if (finalChunk is not null && notice.Length == 0)
                {
                    yield return finalChunk;
                }
                else
                {
                    yield return new LlmResponseChunk
                    {
                        Model = llmRequest.Model,
                        // The answer text was already streamed chunk by chunk: send only the
                        // trailing notice so the client does not concatenate the answer twice.
                        Content = notice,
                        Done = true,
                        EvalCount = activeEvalCount,
                        PromptEvalCount = activePromptEvalCount,
                        DoneReason = finalChunk?.DoneReason,
                        Status = LlmStreamStatus.Done
                    };
                }

                break;
            }
        }
        finally
        {
            // Persist whatever was produced, even when the client disconnected or the provider
            // errored. Otherwise the user turn stays in the history with no answer, and a retry
            // appends a second copy of the same question.
            if (!currentRoundPersisted)
            {
                var partialMsg = new ConversationMessage
                {
                    Id = Guid.CreateVersion7(),
                    ConversationId = conversationId,
                    Role = "assistant",
                    Content = activeContent.ToString(),
                    TokenCount = activeEvalCount,
                    PromptTokens = activePromptEvalCount,
                    CreatedAt = NextMessageTimestamp(conversation)
                };
                AddMessage(conversation, partialMsg);
                lastAssistantMsg = partialMsg;
            }

            if (activePromptEvalCount.HasValue)
                conversation.ContextTokens = activePromptEvalCount;

            UpdateTitleFromFirstMessage(conversation, userMessage);
            conversation.UpdatedAt = DateTime.UtcNow;

            await _db.SaveChangesAsync(CancellationToken.None);

            _logger.LogInformation(
                "AI model call for conversation {ConversationId}: projected={ProjectedTokens} actual={PromptTokens} decision={Decision}",
                conversationId, fit.ProjectedTokens, lastAssistantMsg?.PromptTokens, decision);

            if (lastAssistantMsg is not null)
            {
                try
                {
                    var completion = await _contextManager.OnTurnCompletedAsync(
                        conversation, userMsg, lastAssistantMsg, CancellationToken.None);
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
        AiToolExecutionContext? toolContext,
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

        var systemPrompt = AiContextPromptBuilder.BuildSystemPrompt(
            conversation,
            isAdministrator: toolContext?.IsAdministrator == true);
        var toolDefinitions = toolContext is not null && _toolExecutor is not null
            ? _toolExecutor.GetToolDefinitions(toolContext) ?? []
            : [];
        var systemTokens = AiTokenEstimator.EstimateTokens(systemPrompt)
            + toolDefinitions.Sum(EstimateToolDefinitionTokens);
        var historyBudget = Math.Max(1, promptBudget - systemTokens);

        // Active context: messages after the rolling-summary watermark, including the newest
        // user/tool messages already attached to the conversation.
        var ordered = AiContextPromptBuilder.GetActiveMessages(conversation, pendingMessage: null);

        var selected = new List<LlmMessage>();
        var usedTokens = 0;
        for (var i = ordered.Count - 1; i >= 0; i--)
        {
            var message = ordered[i];
            var content = message.Content ?? string.Empty;
            var metadataTokens = AiTokenEstimator.EstimateTokens(message.ToolCallsJson)
                + AiTokenEstimator.EstimateTokens(message.ToolName);
            var tokens = metadataTokens + AiTokenEstimator.EstimateTokens(content);

            if (selected.Count == 0 && tokens > historyBudget)
            {
                // The previous character walk kept an oversized newest message whole, which
                // permanently overflowed the window. Truncate it and say so in the content.
                var contentBudget = Math.Max(1, historyBudget - metadataTokens);
                content = AiTokenEstimator.TruncateToTokenBudget(content, contentBudget, TruncationNotice);
                tokens = metadataTokens + AiTokenEstimator.EstimateTokens(content);
                _logger.LogInformation(
                    "Truncated newest message in conversation {ConversationId} to fit the context budget ({Budget} tokens)",
                    conversation.Id, historyBudget);
            }
            else if (usedTokens + tokens > historyBudget)
            {
                break;
            }

            selected.Add(ToLlmMessage(message, content));
            usedTokens += tokens;
        }

        selected.Reverse();

        // Trimming by budget can cut between an assistant tool-call message and its tool results.
        // Providers reject a tool result without its matching call (and vice versa), so drop
        // whichever half ended up orphaned.
        selected = TrimOrphanToolMessages(selected);

        var maxTokens = await _settingsProvider.GetMaxTokensAsync(cancellationToken);

        return new LlmRequest
        {
            Model = conversation.Model,
            Messages = selected,
            SystemPrompt = systemPrompt,
            MaxTokens = maxTokens > 0 ? maxTokens : null,
            Think = false,
            Tools = toolDefinitions.Count > 0 ? toolDefinitions : null
        };
    }

    private static List<LlmMessage> TrimOrphanToolMessages(List<LlmMessage> messages)
    {
        var kept = new List<LlmMessage>(messages.Count);
        HashSet<string>? pendingToolCallIds = null;

        foreach (var message in messages)
        {
            if (string.Equals(message.Role, "tool", StringComparison.OrdinalIgnoreCase))
            {
                if (pendingToolCallIds is null
                    || message.ToolCallId is null
                    || !pendingToolCallIds.Contains(message.ToolCallId))
                {
                    // Orphan tool result: its assistant tool-call message was trimmed away.
                    continue;
                }

                kept.Add(message);
                continue;
            }

            pendingToolCallIds = string.Equals(message.Role, "assistant", StringComparison.OrdinalIgnoreCase)
                                   && message.ToolCalls is { Count: > 0 }
                ? new HashSet<string>(message.ToolCalls.Select(call => call.Id), StringComparer.Ordinal)
                : null;
            kept.Add(message);
        }

        // A trailing assistant tool-call message without results is equally invalid.
        while (kept.Count > 0
               && string.Equals(kept[^1].Role, "assistant", StringComparison.OrdinalIgnoreCase)
               && kept[^1].ToolCalls is { Count: > 0 })
        {
            kept.RemoveAt(kept.Count - 1);
        }

        return kept;
    }

    private async Task<(LlmResponse Response, AiContextDecision Decision)> CompleteNonStreamingRoundAsync(
        Conversation conversation,
        AiToolExecutionContext toolContext,
        AiContextDecision decision,
        CancellationToken cancellationToken)
    {
        var llmRequest = await BuildLlmRequestAsync(conversation, toolContext, cancellationToken);
        try
        {
            var response = await _queue.EnqueueTaskAsync(
                ct => _ollamaClient.ChatAsync(llmRequest, ct),
                cancellationToken);
            return (response, decision);
        }
        catch (AiContextLimitException ex)
        {
            _logger.LogWarning(
                ex,
                "Provider reported a context-limit error for conversation {ConversationId}; hard-dropping and retrying once",
                conversation.Id);
            var recovery = await _contextManager.RecoverFromProviderErrorAsync(conversation, cancellationToken);
            llmRequest = await BuildLlmRequestAsync(conversation, toolContext, cancellationToken);
            var response = await _queue.EnqueueTaskAsync(
                ct => _ollamaClient.ChatAsync(llmRequest, ct),
                cancellationToken);
            return (response, recovery.Decision);
        }
    }

    private ConversationMessage AddToolCallMessage(
        Conversation conversation,
        LlmResponse response,
        IReadOnlyList<LlmToolCall> toolCalls)
    {
        var message = new ConversationMessage
        {
            Id = Guid.CreateVersion7(),
            ConversationId = conversation.Id,
            Role = "assistant",
            Content = response.Message.Content ?? string.Empty,
            ToolCallsJson = SerializeToolCalls(toolCalls),
            TokenCount = response.EvalCount,
            PromptTokens = response.PromptEvalCount,
            CreatedAt = NextMessageTimestamp(conversation)
        };
        AddMessage(conversation, message);
        return message;
    }

    private async Task<AiToolExecutionBatch> ExecuteToolCallsAsync(
        Conversation conversation,
        AiToolExecutionContext toolContext,
        IReadOnlyList<LlmToolCall> toolCalls,
        CancellationToken cancellationToken)
    {
        ConversationMessage? lastResultMessage = null;
        var requiredScopes = new HashSet<string>(StringComparer.Ordinal);
        var adminConfirmations = new List<AiToolExecutionResult>();
        var fileWriteConfirmations = new List<AiToolExecutionResult>();
        var resultCount = 0;
        var errorCount = 0;
        for (var callIndex = 0; callIndex < toolCalls.Count; callIndex++)
        {
            var call = toolCalls[callIndex];
            AiToolExecutionResult result;
            if (callIndex >= AiToolDefaults.MaxToolCallsPerRound)
            {
                var limitMessage =
                    $"Too many tool calls in one assistant message (limit {AiToolDefaults.MaxToolCallsPerRound}); this call was not executed.";
                result = new AiToolExecutionResult
                {
                    CallId = call.Id,
                    ToolName = call.Name,
                    Content = limitMessage,
                    IsError = true,
                    Truncated = false,
                    OriginalTokens = AiTokenEstimator.EstimateTokens(limitMessage)
                };
            }
            else if (_toolExecutor is null)
            {
                result = new AiToolExecutionResult
                {
                    CallId = call.Id,
                    ToolName = call.Name,
                    Content = "Tool execution is not configured.",
                    IsError = true,
                    Truncated = false,
                    OriginalTokens = AiTokenEstimator.EstimateTokens("Tool execution is not configured.")
                };
            }
            else
            {
                result = await _toolExecutor.ExecuteAsync(call, toolContext, cancellationToken);
            }

            resultCount++;
            if (result.IsError)
            {
                errorCount++;
            }

            foreach (var scope in result.RequiredScopes)
            {
                requiredScopes.Add(scope);
            }

            if (result.AdminConfirmationRequired)
            {
                adminConfirmations.Add(result);
            }

            if (result.FileWriteConfirmationRequired)
            {
                fileWriteConfirmations.Add(result);
            }

            var resultMessage = new ConversationMessage
            {
                Id = Guid.CreateVersion7(),
                ConversationId = conversation.Id,
                Role = "tool",
                Content = result.Content,
                ToolCallId = call.Id,
                ToolName = call.Name,
                TokenCount = AiTokenEstimator.EstimateTokens(result.Content),
                CreatedAt = NextMessageTimestamp(conversation)
            };
            AddMessage(conversation, resultMessage);
            lastResultMessage = resultMessage;
        }

        if (lastResultMessage is not null)
        {
            await _db.SaveChangesAsync(cancellationToken);
        }

        return new AiToolExecutionBatch(
            lastResultMessage ?? throw new InvalidOperationException("At least one tool call is required."),
            requiredScopes.ToList(),
            adminConfirmations,
            fileWriteConfirmations,
            resultCount,
            errorCount);
    }

    private sealed record AiToolExecutionBatch(
        ConversationMessage LastResultMessage,
        IReadOnlyList<string> RequiredScopes,
        IReadOnlyList<AiToolExecutionResult> AdminConfirmations,
        IReadOnlyList<AiToolExecutionResult> FileWriteConfirmations,
        int ResultCount,
        int ErrorCount);

    private static readonly string ToolRoundLimitNotice =
        $"(Stopped after {AiToolDefaults.MaxToolRounds} tool rounds.)";

    private static readonly string ToolFailureLimitNotice =
        $"(Stopped after {AiToolDefaults.MaxConsecutiveErrorRounds} failed tool rounds.)";

    private const string OutputTokenLimitNotice =
        "(The reply reached the output token limit and was cut short.)";

    private const string ContextLimitNotice =
        "(The reply was interrupted because the context window was full; older history was dropped for the next turn.)";

    private static string AppendNotice(string? content, string notice)
        => string.IsNullOrWhiteSpace(content) ? notice : content + "\n\n" + notice;

    private AiToolExecutionContext CreateToolContext(
        CallerContext caller,
        Conversation conversation,
        IReadOnlyList<string> roles)
        => new()
        {
            Caller = caller,
            ConversationId = conversation.Id,
            Mode = ConversationModes.Normalize(conversation.Mode),
            Roles = roles,
            AdminBudget = new AiAdminOperationBudget(AdminOperationLimits.MaxOperationsPerMessage),
            FileWriteBudget = new AiFileWriteBudget(AiFileWriteDefaults.WritesPerMessage),
            FileReadBudget = new AiFileReadBudget(AiFileReadDefaults.ReadsPerMessage)
        };

    /// <summary>
    /// Resolves the acting user's roles from the core identity store for this request only.
    /// A failure fails closed: no role is granted and no admin tool is exposed.
    /// </summary>
    private async Task<IReadOnlyList<string>> ResolveRolesAsync(CancellationToken cancellationToken)
    {
        if (_moduleApi is null)
        {
            return [];
        }

        try
        {
            var user = await _moduleApi.GetCurrentUserAsync(cancellationToken);
            return user.Roles ?? [];
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(
                "Could not resolve the caller's roles for the AI tool gate ({ExceptionType}).",
                ex.GetType().Name);
            return [];
        }
    }

    private static bool IsAdministrator(IReadOnlyList<string> roles) => roles.Any(role =>
        string.Equals(role, SystemRoleNames.Administrator, StringComparison.OrdinalIgnoreCase));

    private void AddMessage(Conversation conversation, ConversationMessage message)
    {
        _db.ConversationMessages.Add(message);
        if (conversation.Messages.All(m => m.Id != message.Id))
        {
            conversation.Messages.Add(message);
        }
    }

    private static DateTime NextMessageTimestamp(Conversation conversation)
    {
        var now = DateTime.UtcNow;
        var latest = conversation.Messages.Count == 0
            ? DateTime.MinValue
            : conversation.Messages.Max(m => m.CreatedAt);
        return now > latest ? now : latest.AddTicks(1);
    }

    private static LlmMessage ToLlmMessage(ConversationMessage message, string content)
    {
        var toolCalls = DeserializeToolCalls(message.ToolCallsJson);
        return new LlmMessage(message.Role, content)
        {
            ToolCalls = toolCalls.Count > 0 ? toolCalls : null,
            ToolCallId = message.ToolCallId,
            ToolName = message.ToolName
        };
    }

    private static int EstimateMessageTokens(ConversationMessage message)
        => AiTokenEstimator.EstimateTokens(message.Content)
            + AiTokenEstimator.EstimateTokens(message.ToolCallsJson)
            + AiTokenEstimator.EstimateTokens(message.ToolName);

    /// <summary>
    /// Estimated tokens the tool schemas add to every prompt in this turn, so the context
    /// projection accounts for them instead of under-counting.
    /// </summary>
    private int GetToolSchemaTokens(AiToolExecutionContext? toolContext)
    {
        if (toolContext is null || _toolExecutor is null)
        {
            return 0;
        }

        var definitions = _toolExecutor.GetToolDefinitions(toolContext) ?? [];
        return definitions.Sum(EstimateToolDefinitionTokens);
    }

    private static int EstimateToolDefinitionTokens(LlmToolDefinition definition)
        => AiTokenEstimator.EstimateTokens(
            string.Concat(definition.Name, "\n", definition.Description, "\n", definition.ParametersJson));

    private static string SerializeToolCalls(IReadOnlyList<LlmToolCall> toolCalls)
        => AiToolCallSerialization.Serialize(toolCalls);

    private static IReadOnlyList<LlmToolCall> DeserializeToolCalls(string? json)
        => AiToolCallSerialization.Deserialize(json);

    private static void MergeToolCalls(List<LlmToolCall> target, IReadOnlyList<LlmToolCall>? incoming)
    {
        if (incoming is not { Count: > 0 })
        {
            return;
        }

        foreach (var call in incoming)
        {
            if (!string.IsNullOrEmpty(call.Id))
            {
                var index = target.FindIndex(existing =>
                    string.Equals(existing.Id, call.Id, StringComparison.Ordinal));
                if (index >= 0)
                {
                    target[index] = call;
                    continue;
                }
            }

            target.Add(call);
        }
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
