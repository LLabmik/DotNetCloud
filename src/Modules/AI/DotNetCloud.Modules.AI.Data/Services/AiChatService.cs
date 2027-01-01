using System.Runtime.CompilerServices;
using System.Text.Json;
using DotNetCloud.Core.Admin;
using DotNetCloud.Core.AI;
using DotNetCloud.Core.Authorization;
using DotNetCloud.Core.Grpc;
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
    /// <summary>Maximum number of model calls in one tool-using turn.</summary>
    public const int MaxToolIterations = 8;

    /// <summary>Consecutive tool-error iterations after which the turn is aborted.</summary>
    public const int MaxConsecutiveToolErrors = 2;

    private readonly AiDbContext _db;
    private readonly IOllamaClient _ollamaClient;
    private readonly IAiCompletionQueue _queue;
    private readonly IAiSettingsProvider _settingsProvider;
    private readonly IAiContextManager _contextManager;
    private readonly IAiToolRegistry _toolRegistry;
    private readonly IAiToolExecutor _toolExecutor;
    private readonly IAuditLogger _auditLogger;
    private readonly IDncModuleApi? _coreApi;
    private readonly IModuleUserAssertionAccessor? _assertions;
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
        IAiToolRegistry toolRegistry,
        IAiToolExecutor toolExecutor,
        IAuditLogger auditLogger,
        ILogger<AiChatService> logger,
        IDncModuleApi? coreApi = null,
        IModuleUserAssertionAccessor? assertions = null)
    {
        _db = db;
        _ollamaClient = ollamaClient;
        _queue = queue;
        _settingsProvider = settingsProvider;
        _contextManager = contextManager;
        _toolRegistry = toolRegistry;
        _toolExecutor = toolExecutor;
        _auditLogger = auditLogger;
        _logger = logger;
        _coreApi = coreApi;
        _assertions = assertions;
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
    public async Task<AiConversationModeResult> SetConversationModeAsync(
        CallerContext caller,
        Guid conversationId,
        string mode,
        CancellationToken cancellationToken = default)
    {
        var normalized = NormalizeMode(mode);
        var requestedAdmin = string.Equals(mode, "admin", StringComparison.OrdinalIgnoreCase);
        if (requestedAdmin != string.Equals(normalized, "admin", StringComparison.Ordinal)
            || (!requestedAdmin && !string.Equals(mode, "normal", StringComparison.OrdinalIgnoreCase)))
        {
            return new AiConversationModeResult(AiConversationModeOutcome.InvalidMode, string.Empty);
        }

        var conversation = await _db.Conversations
            .FirstOrDefaultAsync(c => c.Id == conversationId && c.OwnerId == caller.UserId, cancellationToken);

        if (conversation is null)
        {
            return new AiConversationModeResult(AiConversationModeOutcome.NotFound, string.Empty);
        }

        if (requestedAdmin
            && (_coreApi is null
                || !await AdminOperationRunner.IsAdministratorAsync(
                    _coreApi, _assertions, caller.UserId, cancellationToken)))
        {
            await AuditAdminActionAsync(caller, AuditAction.AdminOperationDenied, conversationId, "mode:admin:denied", cancellationToken);
            return new AiConversationModeResult(
                AiConversationModeOutcome.AdministratorRequired,
                NormalizeMode(conversation.Mode));
        }

        conversation.Mode = normalized;
        conversation.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync(cancellationToken);

        await AuditAdminActionAsync(caller, AuditAction.Update, conversationId, $"mode:{normalized}", cancellationToken);

        return new AiConversationModeResult(AiConversationModeOutcome.Updated, normalized);
    }

    /// <inheritdoc />
    public async Task<AiAdminConfirmationResult> ConfirmAdminOperationAsync(
        CallerContext caller,
        Guid conversationId,
        string toolCallId,
        bool approved,
        CancellationToken cancellationToken = default)
    {
        var conversation = await _db.Conversations
            .Include(c => c.Messages)
            .FirstOrDefaultAsync(c => c.Id == conversationId && c.OwnerId == caller.UserId, cancellationToken);

        if (conversation is null)
        {
            return new AiAdminConfirmationResult(AiAdminConfirmationOutcome.NotFound, string.Empty, false, string.Empty);
        }

        if (!string.Equals(NormalizeMode(conversation.Mode), "admin", StringComparison.Ordinal))
        {
            return new AiAdminConfirmationResult(AiAdminConfirmationOutcome.NotInAdminMode, string.Empty, false, string.Empty);
        }

        if (_coreApi is null
            || !await AdminOperationRunner.IsAdministratorAsync(
                _coreApi, _assertions, caller.UserId, cancellationToken))
        {
            await AuditAdminActionAsync(caller, AuditAction.AdminOperationDenied, conversationId, "confirm:denied", cancellationToken);
            return new AiAdminConfirmationResult(AiAdminConfirmationOutcome.AdministratorRequired, string.Empty, false, string.Empty);
        }

        var proposal = conversation.Messages
            .Where(m => m.Role == "tool"
                && string.Equals(m.ToolName, AdminOperationsTool.ToolName, StringComparison.OrdinalIgnoreCase)
                && string.Equals(m.ToolCallId, toolCallId, StringComparison.Ordinal))
            .OrderByDescending(m => m.CreatedAt)
            .FirstOrDefault();

        if (proposal is null)
        {
            return new AiAdminConfirmationResult(AiAdminConfirmationOutcome.NotFound, string.Empty, false, string.Empty);
        }

        if (!TryReadPendingProposal(proposal.Content, out var invocation))
        {
            // Either the proposal was already confirmed/declined, a confirmation is running, or
            // the content is not a valid mutating allowlisted operation. All refuse to run anything.
            var alreadyDecided = IsConfirmationStatus(proposal.Content, "declined", "executed", "executing");
            return new AiAdminConfirmationResult(
                alreadyDecided ? AiAdminConfirmationOutcome.AlreadyDecided : AiAdminConfirmationOutcome.InvalidProposal,
                string.Empty,
                false,
                string.Empty);
        }

        // Claim the proposal before anything runs. Content is a concurrency token, so this UPDATE
        // matches only while the row still holds the pending proposal: a second confirmation that
        // read the same proposal before this write fails the concurrency check and runs nothing.
        proposal.Content = JsonSerializer.Serialize(new
        {
            status = "executing",
            operation = invocation.Operation,
            module = invocation.ModuleId,
        });
        try
        {
            await _db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return new AiAdminConfirmationResult(
                AiAdminConfirmationOutcome.AlreadyDecided,
                invocation.Operation,
                false,
                string.Empty);
        }

        var outcomeContent = JsonSerializer.Serialize(new
        {
            status = "executed",
            success = false,
            error_code = "INTERRUPTED",
            error_message = "The confirmation was interrupted before the operation finished.",
        });
        var success = false;
        var message = string.Empty;

        try
        {
            if (!approved)
            {
                outcomeContent = JsonSerializer.Serialize(new
                {
                    status = "declined",
                    operation = invocation.Operation,
                    module = invocation.ModuleId,
                    message = "The administrator declined the operation. Nothing was changed.",
                });
            }
            else if (_coreApi is null)
            {
                outcomeContent = JsonSerializer.Serialize(new
                {
                    status = "executed",
                    success = false,
                    error_code = "UNAVAILABLE",
                    error_message = "The core module API is not available.",
                });
                message = "The core module API is not available.";
            }
            else
            {
                var result = await AdminOperationRunner.RunAsync(_coreApi, invocation, cancellationToken);
                var (resultSuccess, resultMessage, resultCode) = DescribeRunnerResult(result);
                success = resultSuccess;
                message = resultMessage;
                outcomeContent = result.IsError
                    ? JsonSerializer.Serialize(new
                    {
                        status = "executed",
                        success = false,
                        error_code = resultCode,
                        error_message = resultMessage,
                    })
                    : JsonSerializer.Serialize(new
                    {
                        status = "executed",
                        success = true,
                        output = resultMessage,
                    });
            }
        }
        finally
        {
            // Record the outcome in place — or the interrupted marker when the run was cancelled or
            // failed — so the proposal is decided exactly once and can never be replayed.
            try
            {
                proposal.Content = outcomeContent;
                proposal.TokenCount = AiTokenEstimator.EstimateTokens(outcomeContent);
                conversation.UpdatedAt = DateTime.UtcNow;
                await _db.SaveChangesAsync(CancellationToken.None);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(
                    ex,
                    "Could not record the outcome of the admin confirmation for conversation {ConversationId}",
                    conversationId);
            }
        }

        await AuditAdminActionAsync(
            caller,
            approved ? AuditAction.AdminOperationExecuted : AuditAction.AdminOperationDenied,
            conversationId,
            $"confirm:{(approved ? "approved" : "declined")}:{invocation.Operation}:{(approved && !success ? "failed" : "ok")}",
            cancellationToken);

        return approved
            ? new AiAdminConfirmationResult(AiAdminConfirmationOutcome.Executed, invocation.Operation, success, message)
            : new AiAdminConfirmationResult(AiAdminConfirmationOutcome.Declined, invocation.Operation, false, message);
    }

    private static bool TryReadPendingProposal(string? content, out AdminOperationInvocation invocation)
    {
        invocation = null!;
        if (string.IsNullOrWhiteSpace(content))
        {
            return false;
        }

        try
        {
            using var document = JsonDocument.Parse(content);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !TryGetString(root, "status", out var status)
                || !string.Equals(status, AdminOperationRunner.ConfirmationRequiredStatus, StringComparison.Ordinal)
                || !TryGetString(root, "operation", out var operation))
            {
                return false;
            }

            TryGetString(root, "module", out var moduleId);
            int? lines = null;
            if (root.TryGetProperty("lines", out var linesElement) && linesElement.ValueKind == JsonValueKind.Number
                && linesElement.TryGetInt32(out var parsedLines))
            {
                lines = parsedLines;
            }

            var candidate = new AdminOperationInvocation(
                operation,
                string.IsNullOrWhiteSpace(moduleId) ? null : moduleId,
                lines);

            if (AdminOperationCatalog.Validate(candidate, out var definition) is not null
                || definition.Kind != AdminOperationKind.Mutating)
            {
                return false;
            }

            invocation = candidate;
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool IsConfirmationStatus(string? content, params string[] statuses)
    {
        if (string.IsNullOrWhiteSpace(content))
        {
            return false;
        }

        try
        {
            using var document = JsonDocument.Parse(content);
            return document.RootElement.ValueKind == JsonValueKind.Object
                && TryGetString(document.RootElement, "status", out var status)
                && statuses.Any(candidate => string.Equals(candidate, status, StringComparison.Ordinal));
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool TryGetString(JsonElement element, string property, out string value)
    {
        value = string.Empty;
        if (!element.TryGetProperty(property, out var propertyElement)
            || propertyElement.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        value = propertyElement.GetString() ?? string.Empty;
        return true;
    }

    private static (bool Success, string Message, string ErrorCode) DescribeRunnerResult(AiToolResult result)
    {
        try
        {
            using var document = JsonDocument.Parse(result.Content);
            var root = document.RootElement;
            if (!result.IsError
                && root.ValueKind == JsonValueKind.Object
                && TryGetString(root, "output", out var output))
            {
                return (true, output, string.Empty);
            }

            if (root.ValueKind == JsonValueKind.Object
                && root.TryGetProperty("error", out var error)
                && error.ValueKind == JsonValueKind.Object
                && TryGetString(error, "message", out var message))
            {
                TryGetString(error, "code", out var code);
                return (false, message, code);
            }
        }
        catch (JsonException)
        {
            // Fall through to the generic answer below.
        }

        return (false, result.IsError ? "The administration operation failed." : string.Empty, "ADMIN_OPERATION_FAILED");
    }

    private async Task AuditAdminActionAsync(
        CallerContext caller,
        AuditAction action,
        Guid conversationId,
        string description,
        CancellationToken cancellationToken)
    {
        try
        {
            await _auditLogger.LogAsync(new AuditEntry
            {
                Caller = caller,
                ModuleId = "dotnetcloud.ai",
                Action = action,
                EntityType = "Conversation",
                EntityId = conversationId,
                Description = description,
            }, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Failed to audit an AI admin action");
        }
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
        AddMessage(conversation, userMsg);

        var toolContext = CreateToolContext(caller, conversation);
        var fit = await _contextManager.EnsureFitsAsync(
            conversation, userMsg, AiContextCallSite.ChatTurn, cancellationToken);
        var decision = fit.Decision;
        var consecutiveToolErrors = 0;
        var adminOperationsRequested = 0;

        LlmResponse response;
        for (var iteration = 0; ; iteration++)
        {
            if (iteration > 0)
            {
                // Top of an agent-loop iteration: never between a tool_call and its result.
                fit = await _contextManager.EnsureFitsAsync(
                    conversation, userMsg, AiContextCallSite.AgentLoopIteration, cancellationToken);
            }

            // Build LLM request from conversation history (including available tools).
            var llmRequest = await BuildLlmRequestAsync(conversation, userMsg, toolContext, cancellationToken);

            // Call Ollama through the FIFO queue so only one inference runs at a time.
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
                llmRequest = await BuildLlmRequestAsync(conversation, userMsg, toolContext, cancellationToken);
                response = await _queue.EnqueueTaskAsync(
                    ct => _ollamaClient.ChatAsync(llmRequest, ct),
                    cancellationToken);
            }

            var toolCalls = response.ToolCalls;
            if (toolCalls is null || toolCalls.Count == 0)
            {
                break;
            }

            if (iteration >= MaxToolIterations - 1)
            {
                throw new AiToolLoopException(
                    "The assistant exceeded the maximum number of tool calls for one message.");
            }

            ThrowIfTooManyAdminOperations(ref adminOperationsRequested, toolCalls);

            // Record the assistant's tool-call message and the tool results, then loop for the
            // next model call. A tool failure is reported back to the model, never guessed around.
            await RecordAssistantToolCallsAsync(
                conversation, response.Message.Content, toolCalls, response.PromptEvalCount, response.EvalCount, cancellationToken);
            var outcome = await _toolExecutor.ExecuteAsync(toolContext, toolCalls, cancellationToken);
            RecordToolResults(conversation, outcome);
            await _db.SaveChangesAsync(cancellationToken);

            consecutiveToolErrors = outcome.HadError ? consecutiveToolErrors + 1 : 0;
            if (consecutiveToolErrors >= MaxConsecutiveToolErrors)
            {
                throw new AiToolLoopException(
                    "The assistant could not complete the tool calls (invalid arguments or a failing tool).");
            }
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
        AddMessage(conversation, assistantMsg);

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
        AddMessage(conversation, userMsg);
        await _db.SaveChangesAsync(cancellationToken);

        var toolContext = CreateToolContext(caller, conversation);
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

        var fullContent = new System.Text.StringBuilder();
        int? evalCount = null;
        int? promptEvalCount = null;
        var consecutiveToolErrors = 0;
        var adminOperationsRequested = 0;

        try
        {
        for (var iteration = 0; ; iteration++)
        {
            if (iteration > 0)
            {
                // Top of an agent-loop iteration: never between a tool_call and its result.
                fit = await _contextManager.EnsureFitsAsync(
                    conversation, userMsg, AiContextCallSite.AgentLoopIteration, cancellationToken);
            }

            // Build LLM request from conversation history (including available tools).
            var llmRequest = await BuildLlmRequestAsync(conversation, userMsg, toolContext, cancellationToken);

            // Enqueue the Ollama streaming call through the FIFO queue. The queue serializes
            // inference and emits a Generating marker once this request reaches the front.
            var entry = _queue.EnqueueStreaming(
                ct => _ollamaClient.ChatStreamingAsync(llmRequest, ct),
                cancellationToken);

            var reader = entry.Reader;
            var iterationContent = new System.Text.StringBuilder();
            IReadOnlyList<DotNetCloud.Core.AI.LlmToolCall>? iterationToolCalls = null;
            int? iterationEvalCount = null;
            int? iterationPromptEvalCount = null;
            var startedGenerating = false;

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

                        iterationContent.Append(chunk.Content);
                        if (chunk.ToolCalls is { Count: > 0 })
                        {
                            iterationToolCalls = chunk.ToolCalls;
                        }

                        if (chunk.Done)
                        {
                            iterationEvalCount = chunk.EvalCount;
                            iterationPromptEvalCount = chunk.PromptEvalCount;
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

            if (iterationToolCalls is null || iterationToolCalls.Count == 0)
            {
                fullContent.Append(iterationContent);
                evalCount = iterationEvalCount;
                promptEvalCount = iterationPromptEvalCount;
                break;
            }

            if (iteration >= MaxToolIterations - 1)
            {
                throw new AiToolLoopException(
                    "The assistant exceeded the maximum number of tool calls for one message.");
            }

            ThrowIfTooManyAdminOperations(ref adminOperationsRequested, iterationToolCalls);

            // Execute the requested tools, then loop for the next model call. The tool call is
            // surfaced as a status frame so the conversation shows it; it never leaks into the
            // answer content.
            await RecordAssistantToolCallsAsync(
                conversation,
                iterationContent.ToString(),
                iterationToolCalls,
                iterationPromptEvalCount,
                iterationEvalCount,
                cancellationToken);

            yield return new LlmResponseChunk
            {
                Model = conversation.Model,
                Content = string.Empty,
                Status = LlmStreamStatus.ToolCall,
                Done = false,
                ToolCalls = iterationToolCalls,
            };

            var outcome = await _toolExecutor.ExecuteAsync(toolContext, iterationToolCalls, cancellationToken);
            RecordToolResults(conversation, outcome);
            await _db.SaveChangesAsync(cancellationToken);

            consecutiveToolErrors = outcome.HadError ? consecutiveToolErrors + 1 : 0;
            if (consecutiveToolErrors >= MaxConsecutiveToolErrors)
            {
                throw new AiToolLoopException(
                    "The assistant could not complete the tool calls (invalid arguments or a failing tool).");
            }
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
            AddMessage(conversation, assistantMsg);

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
        AiToolRequestContext toolContext,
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

            selected.Add(ToLlmMessage(message, content));
            usedTokens += tokens;
        }

        selected.Reverse();

        // Never send a tool result without its tool call, or a tool call whose results were cut
        // off: a (tool_call, tool_result) pair is kept or dropped as a whole.
        while (selected.Count > 0 && string.Equals(selected[0].Role, "tool", StringComparison.OrdinalIgnoreCase))
        {
            selected.RemoveAt(0);
        }

        while (selected.Count > 0
               && selected[0].ToolCalls is { Count: > 0 }
               && (selected.Count == 1 || !string.Equals(selected[1].Role, "tool", StringComparison.OrdinalIgnoreCase)))
        {
            selected.RemoveAt(0);
        }

        var tools = await _toolRegistry.GetAvailableAsync(toolContext, cancellationToken);

        var maxTokens = await _settingsProvider.GetMaxTokensAsync(cancellationToken);

        return new LlmRequest
        {
            Model = conversation.Model,
            Messages = selected,
            SystemPrompt = systemPrompt,
            MaxTokens = maxTokens > 0 ? maxTokens : null,
            Tools = tools.Count > 0
                ? tools.Select(t => new LlmToolDefinition(t.Name, t.Description, t.ParametersJsonSchema)).ToList()
                : null,
        };
    }

    private static AiToolRequestContext CreateToolContext(CallerContext caller, Conversation conversation) => new()
    {
        UserId = caller.UserId,
        Mode = NormalizeMode(conversation.Mode),
    };

    /// <summary>
    /// Counts the administration tool calls the model requested for this user message and aborts
    /// the turn when the cap is exceeded.
    /// </summary>
    private static void ThrowIfTooManyAdminOperations(
        ref int adminOperationsRequested,
        IReadOnlyList<LlmToolCall> toolCalls)
    {
        adminOperationsRequested += toolCalls.Count(call =>
            string.Equals(call.Name, AdminOperationsTool.ToolName, StringComparison.OrdinalIgnoreCase));

        if (adminOperationsRequested > AiAdminOperationLimits.MaxPerUserMessage)
        {
            throw new AiToolLoopException(
                $"The assistant exceeded the maximum of {AiAdminOperationLimits.MaxPerUserMessage} administration operations for one message.");
        }
    }

    private static string NormalizeMode(string? mode) =>
        string.Equals(mode, "admin", StringComparison.OrdinalIgnoreCase) ? "admin" : "normal";

    /// <summary>
    /// Adds a message to both the change tracker and the conversation's loaded navigation
    /// collection, so the next request build and the next loop iteration see it.
    /// </summary>
    private void AddMessage(Conversation conversation, ConversationMessage message)
    {
        _db.ConversationMessages.Add(message);
        if (!conversation.Messages.Contains(message))
        {
            conversation.Messages.Add(message);
        }
    }

    /// <summary>
    /// Persists the assistant message that carries the model's tool calls (before the tool
    /// results), so the conversation history replays as (assistant.tool_calls, tool results).
    /// </summary>
    private async Task RecordAssistantToolCallsAsync(
        Conversation conversation,
        string content,
        IReadOnlyList<LlmToolCall> toolCalls,
        int? promptTokens,
        int? evalTokens,
        CancellationToken cancellationToken)
    {
        var message = new ConversationMessage
        {
            Id = Guid.CreateVersion7(),
            ConversationId = conversation.Id,
            Role = "assistant",
            Content = content,
            ToolCallsJson = SerializeToolCalls(toolCalls),
            TokenCount = evalTokens ?? AiTokenEstimator.EstimateTokens(content),
            PromptTokens = promptTokens,
            CreatedAt = DateTime.UtcNow,
        };
        AddMessage(conversation, message);

        if (promptTokens.HasValue)
        {
            conversation.ContextTokens = promptTokens;
        }

        await _db.SaveChangesAsync(cancellationToken);
    }

    private void RecordToolResults(Conversation conversation, AiToolExecutionOutcome outcome)
    {
        foreach (var result in outcome.Messages)
        {
            AddMessage(conversation, new ConversationMessage
            {
                Id = Guid.CreateVersion7(),
                ConversationId = conversation.Id,
                Role = "tool",
                Content = result.Content,
                ToolCallId = result.ToolCallId,
                ToolName = result.ToolName,
                TokenCount = AiTokenEstimator.EstimateTokens(result.Content),
                CreatedAt = DateTime.UtcNow,
            });
        }
    }

    private static LlmMessage ToLlmMessage(ConversationMessage message, string content)
    {
        var llmMessage = new LlmMessage(message.Role, content);

        if (!string.IsNullOrWhiteSpace(message.ToolCallsJson)
            && DeserializeToolCalls(message.ToolCallsJson) is { Count: > 0 } toolCalls)
        {
            llmMessage = llmMessage with { ToolCalls = toolCalls };
        }

        if (!string.IsNullOrWhiteSpace(message.ToolCallId) || !string.IsNullOrWhiteSpace(message.ToolName))
        {
            llmMessage = llmMessage with
            {
                ToolCallId = message.ToolCallId,
                ToolName = message.ToolName,
            };
        }

        return llmMessage;
    }

    private static string SerializeToolCalls(IReadOnlyList<LlmToolCall> toolCalls) =>
        System.Text.Json.JsonSerializer.Serialize(toolCalls.Select(c => new
        {
            id = c.Id,
            name = c.Name,
            arguments = c.ArgumentsJson,
        }));

    private static IReadOnlyList<LlmToolCall>? DeserializeToolCalls(string json)
    {
        try
        {
            using var document = System.Text.Json.JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != System.Text.Json.JsonValueKind.Array)
            {
                return null;
            }

            var calls = new List<LlmToolCall>();
            foreach (var element in document.RootElement.EnumerateArray())
            {
                var id = element.TryGetProperty("id", out var idElement) ? idElement.GetString() ?? string.Empty : string.Empty;
                var name = element.TryGetProperty("name", out var nameElement) ? nameElement.GetString() ?? string.Empty : string.Empty;
                var arguments = element.TryGetProperty("arguments", out var argsElement)
                    && argsElement.ValueKind == System.Text.Json.JsonValueKind.String
                        ? argsElement.GetString() ?? "{}"
                        : "{}";
                if (!string.IsNullOrWhiteSpace(name))
                {
                    calls.Add(new LlmToolCall(id, name, arguments));
                }
            }

            return calls.Count == 0 ? null : calls;
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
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
