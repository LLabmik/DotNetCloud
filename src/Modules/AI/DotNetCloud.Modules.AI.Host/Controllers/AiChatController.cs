using System.Text.Json.Serialization;
using DotNetCloud.Core.AI;
using DotNetCloud.Core.Authorization;
using DotNetCloud.Core.Grpc;
using DotNetCloud.Modules.AI.Services;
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
    private readonly IAiChatService _chatService;
    private readonly IAiSettingsProvider _settingsProvider;
    private readonly IAiContextManager _contextManager;

    /// <summary>
    /// Initializes a new instance of the <see cref="AiChatController"/> class.
    /// </summary>
    public AiChatController(
        IAiChatService chatService,
        IAiSettingsProvider settingsProvider,
        IAiContextManager contextManager)
    {
        _chatService = chatService;
        _settingsProvider = settingsProvider;
        _contextManager = contextManager;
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
                ToolCalls = ParseToolCalls(m.ToolCallsJson),
                ToolCallId = m.ToolCallId,
                ToolName = m.ToolName,
                CreatedAt = m.CreatedAt
            }).ToList(),
            Mode = conversation.Mode,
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
            Mode = c.Mode,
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
                EvalCount = response.EvalCount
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

        Response.ContentType = "text/event-stream";
        Response.Headers.CacheControl = "no-cache";
        Response.Headers.Connection = "keep-alive";

        try
        {
            await foreach (var chunk in _chatService.SendMessageStreamingAsync(
                caller, conversationId, request.Message, cancellationToken))
            {
                var data = System.Text.Json.JsonSerializer.Serialize(new
                {
                    status = chunk.Status switch
                    {
                        LlmStreamStatus.Queued => "queued",
                        LlmStreamStatus.Compacting => "compacting",
                        LlmStreamStatus.Context => "context",
                        LlmStreamStatus.Done => "done",
                        LlmStreamStatus.ToolCall => "tool",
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
                    toolCalls = chunk.ToolCalls?.Select(c => new
                    {
                        id = c.Id,
                        name = c.Name,
                        arguments = c.ArgumentsJson
                    }).ToArray()
                });

                await Response.WriteAsync($"data: {data}\n\n", cancellationToken);
                await Response.Body.FlushAsync(cancellationToken);
            }

            await Response.WriteAsync("data: [DONE]\n\n", cancellationToken);
            await Response.Body.FlushAsync(cancellationToken);
        }
        catch (InvalidOperationException)
        {
            Response.StatusCode = 404;
        }
        catch (AiToolLoopException ex)
        {
            // The stream is already open: report the abort as an error frame the UI shows.
            var data = System.Text.Json.JsonSerializer.Serialize(new
            {
                status = "error",
                error = ex.Message,
                done = true
            });
            await Response.WriteAsync($"data: {data}\n\n", cancellationToken);
            await Response.Body.FlushAsync(cancellationToken);
            await Response.WriteAsync("data: [DONE]\n\n", cancellationToken);
            await Response.Body.FlushAsync(cancellationToken);
        }
    }

    /// <summary>Gets the resolved AI settings (default model, provider) for static display.</summary>
    [HttpGet("settings")]
    public async Task<IActionResult> GetSettings(CancellationToken cancellationToken)
    {
        return Ok(new
        {
            defaultModel = await _settingsProvider.GetDefaultModelAsync(cancellationToken),
            provider = await _settingsProvider.GetProviderAsync(cancellationToken)
        });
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

    /// <summary>
    /// Switches a conversation between normal mode (files and arithmetic tools) and admin mode
    /// (allowlisted administration operations, shown only to administrators).
    /// </summary>
    [HttpPost("conversations/{conversationId:guid}/mode")]
    public async Task<IActionResult> SetConversationMode(
        Guid conversationId,
        [FromBody] SetConversationModeRequest request,
        CancellationToken cancellationToken)
    {
        var caller = GetCallerContext();
        var result = await _chatService.SetConversationModeAsync(
            caller, conversationId, request.Mode ?? string.Empty, cancellationToken);

        return result.Outcome switch
        {
            AiConversationModeOutcome.Updated => Ok(new { mode = result.Mode }),
            AiConversationModeOutcome.AdministratorRequired => StatusCode(
                StatusCodes.Status403Forbidden,
                new { error = "ADMIN_REQUIRED", message = "Administrator role is required for admin mode." }),
            AiConversationModeOutcome.InvalidMode => BadRequest(new
            {
                error = "INVALID_MODE",
                message = "The mode must be 'normal' or 'admin'.",
            }),
            _ => NotFound(),
        };
    }

    /// <summary>
    /// Confirms or declines a mutating administration operation the assistant proposed. Approving
    /// runs exactly the recorded proposal; declining changes nothing.
    /// </summary>
    [HttpPost("conversations/{conversationId:guid}/confirmations/{toolCallId}")]
    public async Task<IActionResult> ConfirmAdminOperation(
        Guid conversationId,
        string toolCallId,
        [FromBody] AdminConfirmationRequest request,
        CancellationToken cancellationToken)
    {
        var caller = GetCallerContext();
        var result = await _chatService.ConfirmAdminOperationAsync(
            caller, conversationId, toolCallId, request.Approved, cancellationToken);

        return result.Outcome switch
        {
            AiAdminConfirmationOutcome.Executed => Ok(new
            {
                outcome = "executed",
                operation = result.Operation,
                success = result.Success,
                message = result.Message,
            }),
            AiAdminConfirmationOutcome.Declined => Ok(new
            {
                outcome = "declined",
                operation = result.Operation,
                success = false,
                message = "The operation was declined. Nothing was changed.",
            }),
            AiAdminConfirmationOutcome.AdministratorRequired => StatusCode(
                StatusCodes.Status403Forbidden,
                new { error = "ADMIN_REQUIRED", message = "Administrator role is required." }),
            AiAdminConfirmationOutcome.NotInAdminMode => StatusCode(
                StatusCodes.Status403Forbidden,
                new { error = "NOT_ADMIN_MODE", message = "Confirmations are only accepted in an admin-mode conversation." }),
            AiAdminConfirmationOutcome.AlreadyDecided => Conflict(new
            {
                error = "ALREADY_DECIDED",
                message = "This proposal was already confirmed or declined.",
            }),
            AiAdminConfirmationOutcome.InvalidProposal => BadRequest(new
            {
                error = "INVALID_PROPOSAL",
                message = "The recorded proposal is not a valid administration operation.",
            }),
            _ => NotFound(),
        };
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

    private static System.Text.Json.JsonElement? ParseToolCalls(string? toolCallsJson)
    {
        if (string.IsNullOrWhiteSpace(toolCallsJson))
        {
            return null;
        }

        try
        {
            using var document = System.Text.Json.JsonDocument.Parse(toolCallsJson);
            return document.RootElement.Clone();
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }
    }

    private CallerContext GetCallerContext()
    {
        var accessor = HttpContext.RequestServices.GetService<IModuleUserAssertionAccessor>();
        if (accessor?.GetCurrentUserId() is not { } userId || userId == Guid.Empty)
        {
            throw new UnauthorizedAccessException("Authentication is required.");
        }

        // The acting user comes from the core-signed assertion, never from the payload. Roles are
        // not part of the assertion: the module never grants anything role-based — admin tool
        // availability is resolved by the core (GetCurrentUserAsync roles) on every call.
        return new CallerContext(userId, [], CallerType.User);
    }
}

/// <summary>Request to create a new conversation.</summary>
public sealed class CreateConversationRequest
{
    /// <summary>Optional title for the conversation.</summary>
    public string? Title { get; set; }

    /// <summary>Optional system prompt.</summary>
    public string? SystemPrompt { get; set; }
}

/// <summary>Request to send a message.</summary>
public sealed class SendMessageRequest
{
    /// <summary>The user message text.</summary>
    public required string Message { get; set; }
}

/// <summary>Request to rename a conversation.</summary>
public sealed class RenameConversationRequest
{
    /// <summary>The new title.</summary>
    public required string Title { get; set; }
}

/// <summary>Request to switch a conversation's mode.</summary>
public sealed class SetConversationModeRequest
{
    /// <summary><c>normal</c> or <c>admin</c>.</summary>
    public string? Mode { get; set; }
}

/// <summary>Request to confirm or decline a proposed admin operation.</summary>
public sealed class AdminConfirmationRequest
{
    /// <summary>True to execute the recorded proposal; false to decline it.</summary>
    public bool Approved { get; set; }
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

    /// <summary>Conversation mode: <c>normal</c> or <c>admin</c>.</summary>
    public string Mode { get; set; } = "normal";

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

    /// <summary>Tool calls requested by this assistant message, if any (JSON array of id/name/arguments).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public System.Text.Json.JsonElement? ToolCalls { get; set; }

    /// <summary>The tool call id a tool-result message answers, if any.</summary>
    public string? ToolCallId { get; set; }

    /// <summary>The tool name a tool-result message answers, if any.</summary>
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
}
