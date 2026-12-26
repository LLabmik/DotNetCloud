using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using System.Text.Json.Serialization;
using DotNetCloud.Core.AI;
using DotNetCloud.Core.Authorization;
using DotNetCloud.Core.Grpc;
using DotNetCloud.Modules.AI.Services;
using DotNetCloud.Modules.Sdk.Api;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;

namespace DotNetCloud.Modules.AI.Host.Controllers;

/// <summary>
/// REST API controller for AI chat operations.
/// </summary>
/// <remarks>
/// The module is sandboxed: the core proxy strips the browser's session cookie and sends a
/// short-lived assertion bound to this module. There is no cookie scheme, so <c>[Authorize]</c>
/// cannot be the gate — <see cref="GetCallerContext"/> is, and a request without a verifiable
/// assertion is answered with 401 by <see cref="AiExceptionFilter"/>.
/// </remarks>
[ApiController]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
[Route("api/v1/ai")]
public sealed class AiChatController : ControllerBase
{
    // Web defaults camelCase nested DTO members (for example LlmToolCall.Id) to match every other
    // response the module emits.
    private static readonly JsonSerializerOptions SseJsonOptions = new(JsonSerializerDefaults.Web);
    private readonly IAiChatService _chatService;
    private readonly IAiSettingsProvider _settingsProvider;
    private readonly IAiContextManager _contextManager;
    private readonly IAiAdminConfirmationService? _adminConfirmations;
    private readonly IAiFileWriteConfirmationService? _fileWriteConfirmations;
    private readonly IDncModuleApi? _moduleApi;

    /// <summary>
    /// Initializes a new instance of the <see cref="AiChatController"/> class.
    /// </summary>
    public AiChatController(
        IAiChatService chatService,
        IAiSettingsProvider settingsProvider,
        IAiContextManager contextManager,
        IAiAdminConfirmationService? adminConfirmations = null,
        IDncModuleApi? moduleApi = null,
        IAiFileWriteConfirmationService? fileWriteConfirmations = null)
    {
        _chatService = chatService;
        _settingsProvider = settingsProvider;
        _contextManager = contextManager;
        _adminConfirmations = adminConfirmations;
        _moduleApi = moduleApi;
        _fileWriteConfirmations = fileWriteConfirmations;
    }

    /// <summary>Creates a new conversation.</summary>
    [HttpPost("conversations")]
    public async Task<IActionResult> CreateConversation(
        [FromBody] CreateConversationRequest request,
        CancellationToken cancellationToken)
    {
        var caller = GetCallerContext();

        var conversation = await _chatService.CreateConversationAsync(
            caller, request.Title, request.SystemPrompt, cancellationToken);
        var usage = await _contextManager.GetUsageAsync(conversation, cancellationToken);

        return Ok(ApplyUsage(new ConversationDto
        {
            Id = conversation.Id,
            Title = conversation.Title,
            Model = conversation.Model,
            Mode = ConversationModes.Normalize(conversation.Mode),
            SystemPrompt = conversation.SystemPrompt,
            CreatedAt = conversation.CreatedAt,
            UpdatedAt = conversation.UpdatedAt
        }, usage));
    }

    /// <summary>Gets a conversation by ID with its messages.</summary>
    [HttpGet("conversations/{conversationId:guid}")]
    public async Task<IActionResult> GetConversation(Guid conversationId, CancellationToken cancellationToken)
    {
        var caller = GetCallerContext();
        var conversation = await _chatService.GetConversationAsync(caller, conversationId, cancellationToken);

        if (conversation is null)
        {
            return NotFound();
        }

        var usage = await _contextManager.GetUsageAsync(conversation, cancellationToken);

        return Ok(ApplyUsage(new ConversationDto
        {
            Id = conversation.Id,
            Title = conversation.Title,
            Model = conversation.Model,
            Mode = ConversationModes.Normalize(conversation.Mode),
            SystemPrompt = conversation.SystemPrompt,
            CreatedAt = conversation.CreatedAt,
            UpdatedAt = conversation.UpdatedAt,
            Messages = conversation.Messages.Select(m => new MessageDto
            {
                Id = m.Id,
                Role = m.Role,
                Content = m.Content,
                TokenCount = m.TokenCount,
                PromptTokens = m.PromptTokens,
                ToolCalls = AiToolCallSerialization.Deserialize(m.ToolCallsJson),
                ToolCallId = m.ToolCallId,
                ToolName = m.ToolName,
                CreatedAt = m.CreatedAt
            }).ToList()
        }, usage));
    }

    /// <summary>Lists all conversations for the current user.</summary>
    [HttpGet("conversations")]
    public async Task<IActionResult> ListConversations(CancellationToken cancellationToken)
    {
        var caller = GetCallerContext();
        var conversations = await _chatService.ListConversationsAsync(caller, cancellationToken);

        return Ok(conversations.Select(c => new ConversationDto
        {
            Id = c.Id,
            Title = c.Title,
            Model = c.Model,
            Mode = ConversationModes.Normalize(c.Mode),
            CreatedAt = c.CreatedAt,
            UpdatedAt = c.UpdatedAt,
            ContextTokens = c.ContextTokens
        }));
    }

    /// <summary>
    /// Gets the conversation count and last activity for the acting user (Home-page widget).
    /// </summary>
    /// <remarks>
    /// The user comes from the core-signed assertion, never from the query string: the old gRPC shape
    /// took a user id from the payload, which a module UI must not be able to choose.
    /// </remarks>
    [HttpGet("conversations/stats")]
    public async Task<IActionResult> GetConversationStats(
        [FromQuery] Guid? conversationId,
        CancellationToken cancellationToken)
    {
        var caller = GetCallerContext();
        var stats = await _chatService.GetConversationStatsAsync(caller.UserId, cancellationToken);

        AiContextUsage? usage = null;
        if (conversationId is { } id)
        {
            var conversation = await _chatService.GetConversationAsync(caller, id, cancellationToken);
            if (conversation is null)
            {
                return NotFound();
            }

            usage = await _contextManager.GetUsageAsync(conversation, cancellationToken);
        }

        return Ok(new
        {
            totalConversations = stats.TotalConversations,
            lastActivityUtc = stats.LastActivityAt,
            contextTokens = usage?.ContextTokens,
            contextWindowTokens = usage?.ContextWindowTokens
                ?? await _settingsProvider.GetContextWindowTokensAsync(cancellationToken),
            highWaterTokens = usage?.HighWaterTokens
                ?? await _settingsProvider.GetHighWaterTokensAsync(cancellationToken),
            compactionState = usage?.CompactionState.ToString().ToLowerInvariant() ?? "idle",
            summaryThroughMessageId = usage?.SummaryThroughMessageId,
            canCompact = usage?.CanCompact ?? false
        });
    }

    /// <summary>
    /// Queues a manual context compaction for a conversation. Always allowed regardless of the
    /// high-water threshold; returns the queue position so the existing queue UI can show it.
    /// </summary>
    [HttpPost("conversations/{conversationId:guid}/compact")]
    public async Task<IActionResult> CompactConversation(Guid conversationId, CancellationToken cancellationToken)
    {
        var caller = GetCallerContext();
        var result = await _chatService.RequestCompactionAsync(caller, conversationId, cancellationToken);

        return result.Outcome switch
        {
            AiCompactionRequestOutcome.NotFound => NotFound(),
            AiCompactionRequestOutcome.NothingToCompact => Conflict(new
            {
                success = false,
                error = new
                {
                    code = "NOTHING_TO_COMPACT",
                    message = "There is nothing to compact in this conversation."
                }
            }),
            AiCompactionRequestOutcome.AlreadyBusy => Conflict(new
            {
                success = false,
                error = new
                {
                    code = "COMPACTION_IN_PROGRESS",
                    message = "A compaction is already queued or running."
                }
            }),
            _ => Ok(new
            {
                status = "queued",
                position = result.QueuedPosition,
                total = result.QueueTotal,
                compactionState = "queued"
            })
        };
    }

    /// <summary>Deletes a conversation (soft-delete).</summary>
    [HttpDelete("conversations/{conversationId:guid}")]
    public async Task<IActionResult> DeleteConversation(Guid conversationId, CancellationToken cancellationToken)
    {
        var caller = GetCallerContext();
        var deleted = await _chatService.DeleteConversationAsync(caller, conversationId, cancellationToken);

        return deleted ? NoContent() : NotFound();
    }

    /// <summary>Sends a message and gets the full response.</summary>
    [HttpPost("conversations/{conversationId:guid}/messages")]
    public async Task<IActionResult> SendMessage(
        Guid conversationId,
        [FromBody] SendMessageRequest request,
        CancellationToken cancellationToken)
    {
        var caller = GetCallerContext();

        try
        {
            var response = await _chatService.SendMessageAsync(caller, conversationId, request.Message, cancellationToken);

            return Ok(new ChatResponseDto
            {
                Model = response.Model,
                Content = response.Message.Content,
                Done = response.Done,
                PromptEvalCount = response.PromptEvalCount,
                EvalCount = response.EvalCount,
                ToolCalls = response.Message.ToolCalls ?? [],
                RequiredScopes = response.RequiredScopes,
                AdminConfirmationRequired = response.AdminConfirmationRequired,
                AdminConfirmationId = response.AdminConfirmationId,
                AdminOperation = response.AdminOperation,
                AdminOperationSummary = response.AdminOperationSummary,
                AdminConfirmations = response.AdminConfirmations,
                FileWriteConfirmationRequired = response.FileWriteConfirmationRequired,
                FileWriteConfirmationId = response.FileWriteConfirmationId,
                FileWriteAction = response.FileWriteAction,
                FileWriteFileName = response.FileWriteFileName,
                FileWriteSummary = response.FileWriteSummary,
                FileWriteConfirmations = response.FileWriteConfirmations
            });
        }
        catch (InvalidOperationException)
        {
            return NotFound();
        }
    }

    /// <summary>Sends a message and streams the response via Server-Sent Events.</summary>
    [HttpPost("conversations/{conversationId:guid}/messages/stream")]
    public async Task StreamMessage(
        Guid conversationId,
        [FromBody] SendMessageRequest request,
        CancellationToken cancellationToken)
    {
        var caller = GetCallerContext();

        // Resolve the conversation before the SSE response starts so a missing conversation can
        // still answer 404 instead of opening a stream that immediately fails.
        var conversation = await _chatService.GetConversationAsync(caller, conversationId, cancellationToken);
        if (conversation is null)
        {
            Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        Response.ContentType = "text/event-stream";
        Response.Headers.CacheControl = "no-cache";
        Response.Headers.Connection = "keep-alive";

        try
        {
            await foreach (var chunk in _chatService.SendMessageStreamingAsync(
                caller, conversationId, request.Message, cancellationToken))
            {
                var data = JsonSerializer.Serialize(new
                {
                    status = chunk.Status switch
                    {
                        LlmStreamStatus.Queued => "queued",
                        LlmStreamStatus.Compacting => "compacting",
                        LlmStreamStatus.Context => "context",
                        LlmStreamStatus.Done => "done",
                        LlmStreamStatus.ToolCall => "tool_call",
                        LlmStreamStatus.ConsentRequired => "consent_required",
                        LlmStreamStatus.AdminConfirmationRequired => "admin_confirmation",
                        LlmStreamStatus.FileWriteConfirmationRequired => "file_write_confirmation",
                        _ => "generating"
                    },
                    position = chunk.QueuedPosition,
                    total = chunk.QueueTotal,
                    content = chunk.Content,
                    thinking = chunk.Thinking,
                    done = chunk.Done,
                    evalCount = chunk.EvalCount,
                    promptEvalCount = chunk.PromptEvalCount,
                    contextTokens = chunk.ContextTokens,
                    contextWindowTokens = chunk.ContextWindowTokens,
                    highWaterTokens = chunk.HighWaterTokens,
                    compactionState = chunk.CompactionState,
                    summaryThroughMessageId = chunk.SummaryThroughMessageId,
                    canCompact = chunk.CanCompact,
                    toolCalls = chunk.ToolCalls,
                    requiredScopes = chunk.RequiredScopes,
                    adminConfirmationRequired = chunk.AdminConfirmationRequired,
                    adminConfirmationId = chunk.AdminConfirmationId,
                    adminOperation = chunk.AdminOperation,
                    adminOperationSummary = chunk.AdminOperationSummary,
                    fileWriteConfirmationRequired = chunk.FileWriteConfirmationRequired,
                    fileWriteConfirmationId = chunk.FileWriteConfirmationId,
                    fileWriteAction = chunk.FileWriteAction,
                    fileWriteFileName = chunk.FileWriteFileName,
                    fileWriteSummary = chunk.FileWriteSummary
                }, SseJsonOptions);

                await Response.WriteAsync($"data: {data}\n\n", cancellationToken);
                await Response.Body.FlushAsync(cancellationToken);
            }

            await Response.WriteAsync("data: [DONE]\n\n", cancellationToken);
            await Response.Body.FlushAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The client disconnected.
        }
        catch (Exception)
        {
            // The response has already started, so the status cannot change: emit an error frame
            // the client understands instead of killing the stream silently.
            await TryWriteSseErrorFrameAsync();
        }
    }

    private async Task TryWriteSseErrorFrameAsync()
    {
        try
        {
            var data = JsonSerializer.Serialize(
                new { status = "error", error = "The assistant request failed." },
                SseJsonOptions);
            await Response.WriteAsync($"data: {data}\n\n", CancellationToken.None);
            await Response.Body.FlushAsync(CancellationToken.None);
        }
        catch (Exception)
        {
            // The connection is already gone.
        }
    }

    /// <summary>Gets the resolved AI settings (default model, provider) for static display.</summary>
    [HttpGet("settings")]
    public async Task<IActionResult> GetSettings(CancellationToken cancellationToken)
    {
        return Ok(new
        {
            defaultModel = await _settingsProvider.GetDefaultModelAsync(cancellationToken),
            provider = await _settingsProvider.GetProviderAsync(cancellationToken),
            isAdministrator = await IsAdministratorAsync(cancellationToken)
        });
    }

    /// <summary>
    /// Changes the conversation mode (<c>chat</c> or <c>admin</c>). Switching to admin mode is
    /// only allowed for an administrator.
    /// </summary>
    [HttpPatch("conversations/{conversationId:guid}/mode")]
    public async Task<IActionResult> SetConversationMode(
        Guid conversationId,
        [FromBody] SetConversationModeRequest request,
        CancellationToken cancellationToken)
    {
        var caller = GetCallerContext();
        var outcome = await _chatService.SetConversationModeAsync(
            caller, conversationId, request.Mode, cancellationToken);

        return outcome switch
        {
            AiConversationModeOutcome.NotFound => NotFound(),
            AiConversationModeOutcome.Forbidden => StatusCode(
                StatusCodes.Status403Forbidden,
                new
                {
                    success = false,
                    error = new
                    {
                        code = "ADMIN_REQUIRED",
                        message = "Only administrators can enable admin mode."
                    }
                }),
            AiConversationModeOutcome.InvalidMode => BadRequest(new
            {
                success = false,
                error = new
                {
                    code = "INVALID_MODE",
                    message = "The mode must be 'chat' or 'admin'."
                }
            }),
            _ => Ok(new { success = true, mode = ConversationModes.Normalize(request.Mode) })
        };
    }

    /// <summary>Confirms a pending mutating administration operation and executes it.</summary>
    [HttpPost("conversations/{conversationId:guid}/admin-confirmations/{toolCallId}/confirm")]
    public Task<IActionResult> ConfirmAdminOperation(
        Guid conversationId,
        string toolCallId,
        CancellationToken cancellationToken)
    {
        var caller = GetCallerContext();
        if (_adminConfirmations is null)
        {
            return Task.FromResult<IActionResult>(StatusCode(
                StatusCodes.Status503ServiceUnavailable,
                new { success = false, error = new { code = "CONFIRMATIONS_UNAVAILABLE", message = "Confirmation is not available in this host." } }));
        }

        return ConfirmOrDeclineAsync(
            token => _adminConfirmations.ConfirmAsync(caller, conversationId, toolCallId, token),
            cancellationToken);
    }

    /// <summary>Declines a pending mutating administration operation; nothing is executed.</summary>
    [HttpPost("conversations/{conversationId:guid}/admin-confirmations/{toolCallId}/decline")]
    public Task<IActionResult> DeclineAdminOperation(
        Guid conversationId,
        string toolCallId,
        CancellationToken cancellationToken)
    {
        var caller = GetCallerContext();
        if (_adminConfirmations is null)
        {
            return Task.FromResult<IActionResult>(StatusCode(
                StatusCodes.Status503ServiceUnavailable,
                new { success = false, error = new { code = "CONFIRMATIONS_UNAVAILABLE", message = "Confirmation is not available in this host." } }));
        }

        return ConfirmOrDeclineAsync(
            token => _adminConfirmations.DeclineAsync(caller, conversationId, toolCallId, token),
            cancellationToken);
    }

    /// <summary>Confirms a pending file write and uploads the stored content.</summary>
    [HttpPost("conversations/{conversationId:guid}/file-write-confirmations/{toolCallId}/confirm")]
    public Task<IActionResult> ConfirmFileWrite(
        Guid conversationId,
        string toolCallId,
        CancellationToken cancellationToken)
    {
        var caller = GetCallerContext();
        if (_fileWriteConfirmations is null)
        {
            return Task.FromResult<IActionResult>(StatusCode(
                StatusCodes.Status503ServiceUnavailable,
                new { success = false, error = new { code = "CONFIRMATIONS_UNAVAILABLE", message = "Confirmation is not available in this host." } }));
        }

        return ConfirmOrDeclineFileWriteAsync(
            token => _fileWriteConfirmations.ConfirmAsync(caller, conversationId, toolCallId, token),
            cancellationToken);
    }

    /// <summary>Declines a pending file write; nothing is written.</summary>
    [HttpPost("conversations/{conversationId:guid}/file-write-confirmations/{toolCallId}/decline")]
    public Task<IActionResult> DeclineFileWrite(
        Guid conversationId,
        string toolCallId,
        CancellationToken cancellationToken)
    {
        var caller = GetCallerContext();
        if (_fileWriteConfirmations is null)
        {
            return Task.FromResult<IActionResult>(StatusCode(
                StatusCodes.Status503ServiceUnavailable,
                new { success = false, error = new { code = "CONFIRMATIONS_UNAVAILABLE", message = "Confirmation is not available in this host." } }));
        }

        return ConfirmOrDeclineFileWriteAsync(
            token => _fileWriteConfirmations.DeclineAsync(caller, conversationId, toolCallId, token),
            cancellationToken);
    }

    private static async Task<IActionResult> ConfirmOrDeclineFileWriteAsync(
        Func<CancellationToken, Task<AiFileWriteConfirmationResult>> action,
        CancellationToken cancellationToken)
    {
        var result = await action(cancellationToken);

        if (result.IsNotFound)
        {
            return new NotFoundObjectResult(new
            {
                success = false,
                error = new
                {
                    code = "CONFIRMATION_NOT_FOUND",
                    message = result.ErrorMessage ?? "The confirmation was not found."
                }
            });
        }

        if (result.IsForbidden)
        {
            return new ObjectResult(new
            {
                success = false,
                error = new
                {
                    code = "FORBIDDEN",
                    message = result.ErrorMessage ?? "This confirmation is not yours."
                }
            })
            { StatusCode = StatusCodes.Status403Forbidden };
        }

        return new OkObjectResult(new
        {
            success = result.Success,
            status = result.Status,
            nodeId = result.NodeId,
            output = result.Output,
            errorMessage = result.ErrorMessage,
            requiredScopes = result.RequiredScopes ?? []
        });
    }

    private static async Task<IActionResult> ConfirmOrDeclineAsync(
        Func<CancellationToken, Task<AiAdminConfirmationResult>> action,
        CancellationToken cancellationToken)
    {
        var result = await action(cancellationToken);

        // Error responses use the module's standard { error: { code, message } } envelope so the
        // Blazor client surfaces the real reason instead of a generic failure.
        if (result.IsNotFound)
        {
            return new NotFoundObjectResult(new
            {
                success = false,
                error = new
                {
                    code = "CONFIRMATION_NOT_FOUND",
                    message = result.ErrorMessage ?? "The confirmation was not found."
                }
            });
        }

        if (result.IsForbidden)
        {
            return new ObjectResult(new
            {
                success = false,
                error = new
                {
                    code = "FORBIDDEN",
                    message = result.ErrorMessage ?? "This confirmation is not yours."
                }
            })
            { StatusCode = StatusCodes.Status403Forbidden };
        }

        return new OkObjectResult(new
        {
            success = result.Success,
            status = result.Status,
            output = result.Output,
            errorMessage = result.ErrorMessage
        });
    }

    private async Task<bool> IsAdministratorAsync(CancellationToken cancellationToken)
    {
        if (_moduleApi is null)
        {
            return false;
        }

        try
        {
            var user = await _moduleApi.GetCurrentUserAsync(cancellationToken);
            return user.Roles.Any(role =>
                string.Equals(role, SystemRoleNames.Administrator, StringComparison.OrdinalIgnoreCase));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>Lists available models.</summary>
    [HttpGet("models")]
    public async Task<IActionResult> ListModels(CancellationToken cancellationToken)
    {
        var caller = GetCallerContext();
        var models = await _chatService.ListModelsAsync(caller, cancellationToken);
        return Ok(models);
    }

    /// <summary>Checks Ollama health.</summary>
    [HttpGet("health/ollama")]
    public async Task<IActionResult> OllamaHealth(
        [FromServices] IOllamaClient ollamaClient,
        CancellationToken cancellationToken)
    {
        var healthy = await ollamaClient.IsHealthyAsync(cancellationToken);
        return healthy
            ? Ok(new { status = "healthy" })
            : StatusCode(503, new { status = "unhealthy" });
    }

    /// <summary>Renames a conversation.</summary>
    [HttpPatch("conversations/{conversationId:guid}/title")]
    public async Task<IActionResult> RenameConversation(
        Guid conversationId,
        [FromBody] RenameConversationRequest request,
        CancellationToken cancellationToken)
    {
        var caller = GetCallerContext();
        var renamed = await _chatService.RenameConversationAsync(
            caller, conversationId, request.Title, cancellationToken);
        return renamed ? Ok(new { success = true }) : NotFound();
    }

    private static ConversationDto ApplyUsage(ConversationDto dto, AiContextUsage usage)
    {
        dto.ContextTokens = usage.ContextTokens;
        dto.ContextWindowTokens = usage.ContextWindowTokens;
        dto.HighWaterTokens = usage.HighWaterTokens;
        dto.CompactionState = usage.CompactionState.ToString().ToLowerInvariant();
        dto.SummaryThroughMessageId = usage.SummaryThroughMessageId;
        dto.CanCompact = usage.CanCompact;
        return dto;
    }

    private CallerContext GetCallerContext()
    {
        var accessor = HttpContext.RequestServices.GetService<IModuleUserAssertionAccessor>();
        if (accessor?.GetCurrentUserId() is not { } userId || userId == Guid.Empty)
        {
            throw new UnauthorizedAccessException("Authentication is required.");
        }

        // The acting user comes from the core-signed assertion, never from the payload. Roles are
        // not part of the assertion, so the module never grants anything role-based.
        return new CallerContext(userId, [], CallerType.User);
    }
}

/// <summary>Request to create a new conversation.</summary>
public sealed class CreateConversationRequest
{
    /// <summary>Optional title for the conversation.</summary>
    [MaxLength(500)]
    public string? Title { get; set; }

    /// <summary>Optional system prompt.</summary>
    [MaxLength(32_000)]
    public string? SystemPrompt { get; set; }
}

/// <summary>Request to send a message.</summary>
public sealed class SendMessageRequest
{
    /// <summary>The user message text.</summary>
    [Required]
    [MaxLength(100_000)]
    public required string Message { get; set; }
}

/// <summary>Request to rename a conversation.</summary>
public sealed class RenameConversationRequest
{
    /// <summary>The new title.</summary>
    [Required]
    [MaxLength(500)]
    public required string Title { get; set; }
}

/// <summary>DTO for conversation data.</summary>
public sealed class ConversationDto
{
    /// <summary>Conversation ID.</summary>
    public Guid Id { get; set; }

    /// <summary>Conversation title.</summary>
    public string Title { get; set; } = string.Empty;

    /// <summary>Model in use.</summary>
    public string Model { get; set; } = string.Empty;

    /// <summary>Conversation mode: <c>chat</c> or <c>admin</c>.</summary>
    public string Mode { get; set; } = ConversationModes.Chat;

    /// <summary>System prompt, if any.</summary>
    public string? SystemPrompt { get; set; }

    /// <summary>When created.</summary>
    public DateTime CreatedAt { get; set; }

    /// <summary>When last updated.</summary>
    public DateTime UpdatedAt { get; set; }

    /// <summary>Prompt tokens reported by the provider for the most recent model call.</summary>
    public int? ContextTokens { get; set; }

    /// <summary>The model's context window size in tokens.</summary>
    public int? ContextWindowTokens { get; set; }

    /// <summary>The high-water mark that triggers compaction.</summary>
    public int? HighWaterTokens { get; set; }

    /// <summary>Compaction state: idle, queued or running.</summary>
    public string CompactionState { get; set; } = "idle";

    /// <summary>Identifier of the last message covered by the rolling summary, if any.</summary>
    public Guid? SummaryThroughMessageId { get; set; }

    /// <summary>Whether a manual compaction is available for this conversation.</summary>
    public bool CanCompact { get; set; }

    /// <summary>Messages in the conversation (when retrieved with detail).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<MessageDto>? Messages { get; set; }
}

/// <summary>DTO for a single message.</summary>
public sealed class MessageDto
{
    /// <summary>Message ID.</summary>
    public Guid Id { get; set; }

    /// <summary>Role: "user", "assistant", "system".</summary>
    public string Role { get; set; } = string.Empty;

    /// <summary>Message content.</summary>
    public string Content { get; set; } = string.Empty;

    /// <summary>Number of tokens in this message, if known (generated tokens for assistant messages).</summary>
    public int? TokenCount { get; set; }

    /// <summary>Number of prompt tokens reported when this assistant message was generated.</summary>
    public int? PromptTokens { get; set; }

    /// <summary>Tool calls requested by this assistant message, if any.</summary>
    public IReadOnlyList<LlmToolCall> ToolCalls { get; set; } = [];

    /// <summary>Identifier of the tool call a tool-result message answers, if any.</summary>
    public string? ToolCallId { get; set; }

    /// <summary>Name of the tool a tool-result message answers, if any.</summary>
    public string? ToolName { get; set; }

    /// <summary>When created.</summary>
    public DateTime CreatedAt { get; set; }
}

/// <summary>DTO for a non-streaming chat response.</summary>
public sealed class ChatResponseDto
{
    /// <summary>Model that generated the response.</summary>
    public string Model { get; set; } = string.Empty;

    /// <summary>The assistant's response content.</summary>
    public string Content { get; set; } = string.Empty;

    /// <summary>Whether generation is complete.</summary>
    public bool Done { get; set; }

    /// <summary>Prompt tokens evaluated.</summary>
    public int? PromptEvalCount { get; set; }

    /// <summary>Response tokens generated.</summary>
    public int? EvalCount { get; set; }

    /// <summary>Tool calls requested by the assistant, if any.</summary>
    public IReadOnlyList<LlmToolCall> ToolCalls { get; set; } = [];

    /// <summary>Consent scopes the user must approve before tools can continue, if any.</summary>
    public IReadOnlyList<string> RequiredScopes { get; set; } = [];

    /// <summary>Whether a mutating administration operation awaits user confirmation.</summary>
    public bool AdminConfirmationRequired { get; set; }

    /// <summary>The tool-call bound confirmation identifier.</summary>
    public string? AdminConfirmationId { get; set; }

    /// <summary>The allowlisted operation proposed for confirmation.</summary>
    public string? AdminOperation { get; set; }

    /// <summary>Short proposal summary shown in the confirmation prompt.</summary>
    public string? AdminOperationSummary { get; set; }

    /// <summary>Every mutating administration operation awaiting confirmation in this turn.</summary>
    public IReadOnlyList<LlmAdminConfirmation> AdminConfirmations { get; set; } = [];

    /// <summary>Whether a file write proposed by a tool awaits user confirmation.</summary>
    public bool FileWriteConfirmationRequired { get; set; }

    /// <summary>The tool-call bound identifier of the proposed file write.</summary>
    public string? FileWriteConfirmationId { get; set; }

    /// <summary>The proposed file write action: <c>create</c>, <c>append</c> or <c>update</c>.</summary>
    public string? FileWriteAction { get; set; }

    /// <summary>The target file name of the proposed write.</summary>
    public string? FileWriteFileName { get; set; }

    /// <summary>Short human-readable summary of the proposed write.</summary>
    public string? FileWriteSummary { get; set; }

    /// <summary>Every file write awaiting confirmation in this turn.</summary>
    public IReadOnlyList<LlmFileWriteConfirmation> FileWriteConfirmations { get; set; } = [];
}

/// <summary>Request to change a conversation's mode.</summary>
public sealed class SetConversationModeRequest
{
    /// <summary>The requested mode: <c>chat</c> or <c>admin</c>.</summary>
    public required string Mode { get; set; }
}
