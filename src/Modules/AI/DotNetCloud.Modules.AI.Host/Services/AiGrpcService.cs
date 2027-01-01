using DotNetCloud.Core.AI;
using DotNetCloud.Core.Authorization;
using DotNetCloud.Core.Grpc;
using DotNetCloud.Modules.AI.Host.Protos;
using DotNetCloud.Modules.AI.Services;
using Grpc.Core;

namespace DotNetCloud.Modules.AI.Host.Services;

/// <summary>
/// gRPC service for the AI module — provides LLM-powered chat, conversation management,
/// model listing, and settings via gRPC.
/// </summary>
public sealed class AiGrpcService : AiService.AiServiceBase
{
    private const string AuthenticationRequiredMessage = "Authentication is required.";

    private readonly IAiChatService _chatService;
    private readonly IAiSettingsProvider _settingsProvider;
    private readonly IOllamaClient _ollamaClient;
    private readonly IModuleUserAssertionAccessor _userAssertions;
    private readonly ILogger<AiGrpcService> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="AiGrpcService"/> class.
    /// </summary>
    public AiGrpcService(
        IAiChatService chatService,
        IAiSettingsProvider settingsProvider,
        IOllamaClient ollamaClient,
        IModuleUserAssertionAccessor userAssertions,
        ILogger<AiGrpcService> logger)
    {
        _chatService = chatService;
        _settingsProvider = settingsProvider;
        _ollamaClient = ollamaClient;
        _userAssertions = userAssertions;
        _logger = logger;
    }

    /// <inheritdoc />
    public override async Task<ConversationResponse> CreateConversation(
        CreateConversationRequest request, ServerCallContext context)
    {
        if (ResolveCaller() is not { } caller)
        {
            return new ConversationResponse { Success = false, ErrorMessage = AuthenticationRequiredMessage };
        }

        try
        {
            var conversation = await _chatService.CreateConversationAsync(
                caller,
                string.IsNullOrWhiteSpace(request.Title) ? null : request.Title,
                string.IsNullOrWhiteSpace(request.SystemPrompt) ? null : request.SystemPrompt,
                context.CancellationToken);

            return new ConversationResponse
            {
                Success = true,
                Conversation = MapConversation(conversation)
            };
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "CreateConversation failed");
            return new ConversationResponse { Success = false, ErrorMessage = ex.Message };
        }
    }

    /// <inheritdoc />
    public override async Task<ConversationResponse> GetConversation(
        GetConversationRequest request, ServerCallContext context)
    {
        if (ResolveCaller() is not { } caller)
        {
            return new ConversationResponse { Success = false, ErrorMessage = AuthenticationRequiredMessage };
        }

        try
        {
            var conversation = await _chatService.GetConversationAsync(
                caller,
                Guid.Parse(request.ConversationId),
                context.CancellationToken);

            if (conversation is null)
                return new ConversationResponse { Success = false, ErrorMessage = "Not found" };

            return new ConversationResponse
            {
                Success = true,
                Conversation = MapConversationWithMessages(conversation)
            };
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "GetConversation failed");
            return new ConversationResponse { Success = false, ErrorMessage = ex.Message };
        }
    }

    /// <inheritdoc />
    public override async Task<ListConversationsResponse> ListConversations(
        ListConversationsRequest request, ServerCallContext context)
    {
        if (ResolveCaller() is not { } caller)
        {
            return new ListConversationsResponse { Success = false, ErrorMessage = AuthenticationRequiredMessage };
        }

        try
        {
            var list = await _chatService.ListConversationsAsync(
                caller,
                context.CancellationToken);

            var response = new ListConversationsResponse { Success = true };
            foreach (var c in list)
                response.Conversations.Add(MapSummary(c));

            return response;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "ListConversations failed");
            return new ListConversationsResponse { Success = false, ErrorMessage = ex.Message };
        }
    }

    /// <inheritdoc />
    public override async Task<GetConversationStatsResponse> GetConversationStats(
        GetConversationStatsRequest request, ServerCallContext context)
    {
        if (ResolveCaller() is not { } caller)
        {
            return new GetConversationStatsResponse { Success = false, ErrorMessage = AuthenticationRequiredMessage };
        }

        try
        {
            var stats = await _chatService.GetConversationStatsAsync(caller.UserId, context.CancellationToken);

            return new GetConversationStatsResponse
            {
                Success = true,
                TotalConversations = stats.TotalConversations,
                LastActivityUtc = stats.LastActivityAt?.ToString("O") ?? string.Empty
            };
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "GetConversationStats failed");
            return new GetConversationStatsResponse { Success = false, ErrorMessage = ex.Message };
        }
    }

    /// <inheritdoc />
    public override async Task<DeleteConversationResponse> DeleteConversation(
        DeleteConversationRequest request, ServerCallContext context)
    {
        if (ResolveCaller() is not { } caller)
        {
            return new DeleteConversationResponse { Success = false, ErrorMessage = AuthenticationRequiredMessage };
        }

        try
        {
            var deleted = await _chatService.DeleteConversationAsync(
                caller,
                Guid.Parse(request.ConversationId),
                context.CancellationToken);

            return new DeleteConversationResponse { Success = true, Deleted = deleted };
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "DeleteConversation failed");
            return new DeleteConversationResponse { Success = false, ErrorMessage = ex.Message };
        }
    }

    /// <inheritdoc />
    public override async Task<ConversationResponse> RenameConversation(
        RenameConversationRequest request, ServerCallContext context)
    {
        if (ResolveCaller() is not { } caller)
        {
            return new ConversationResponse { Success = false, ErrorMessage = AuthenticationRequiredMessage };
        }

        try
        {
            var ok = await _chatService.RenameConversationAsync(
                caller,
                Guid.Parse(request.ConversationId),
                request.NewTitle,
                context.CancellationToken);

            return new ConversationResponse { Success = ok };
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "RenameConversation failed");
            return new ConversationResponse { Success = false, ErrorMessage = ex.Message };
        }
    }

    /// <inheritdoc />
    public override async Task<ChatResponse> SendMessage(
        SendMessageRequest request, ServerCallContext context)
    {
        if (ResolveCaller() is not { } caller)
        {
            return new ChatResponse { Success = false, ErrorMessage = AuthenticationRequiredMessage };
        }

        try
        {
            var response = await _chatService.SendMessageAsync(
                caller,
                Guid.Parse(request.ConversationId),
                request.Message,
                context.CancellationToken);

            var chatResponse = new ChatResponse
            {
                Success = true,
                Model = response.Model,
                Content = response.Message.Content,
                Done = response.Done,
                PromptEvalCount = response.PromptEvalCount ?? 0,
                EvalCount = response.EvalCount ?? 0,
                AdminConfirmationRequired = response.AdminConfirmationRequired,
                AdminConfirmationId = response.AdminConfirmationId ?? string.Empty,
                AdminOperation = response.AdminOperation ?? string.Empty,
                AdminOperationSummary = response.AdminOperationSummary ?? string.Empty,
                FileWriteConfirmationRequired = response.FileWriteConfirmationRequired,
                FileWriteConfirmationId = response.FileWriteConfirmationId ?? string.Empty,
                FileWriteAction = response.FileWriteAction ?? string.Empty,
                FileWriteFileName = response.FileWriteFileName ?? string.Empty,
                FileWriteSummary = response.FileWriteSummary ?? string.Empty
            };
            chatResponse.ToolCalls.AddRange(MapToolCalls(response.Message.ToolCalls));
            chatResponse.RequiredScopes.AddRange(response.RequiredScopes);
            return chatResponse;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "SendMessage failed");
            return new ChatResponse { Success = false, ErrorMessage = ex.Message };
        }
    }

    /// <inheritdoc />
    public override async Task SendMessageStream(
        SendMessageRequest request,
        IServerStreamWriter<MessageChunk> stream,
        ServerCallContext context)
    {
        if (ResolveCaller() is not { } caller)
        {
            throw new RpcException(new Status(StatusCode.Unauthenticated, AuthenticationRequiredMessage));
        }

        await foreach (var chunk in _chatService.SendMessageStreamingAsync(
            caller,
            Guid.Parse(request.ConversationId),
            request.Message,
            context.CancellationToken))
        {
            var messageChunk = new MessageChunk
            {
                Content = chunk.Content,
                Done = chunk.Done,
                EvalCount = chunk.EvalCount ?? 0,
                PromptEvalCount = chunk.PromptEvalCount ?? 0,
                Thinking = chunk.Thinking,
                Status = (AiStreamStatus)(int)chunk.Status,
                QueuedPosition = chunk.QueuedPosition ?? 0,
                QueueTotal = chunk.QueueTotal ?? 0,
                ContextTokens = chunk.ContextTokens ?? 0,
                ContextWindowTokens = chunk.ContextWindowTokens ?? 0,
                HighWaterTokens = chunk.HighWaterTokens ?? 0,
                CompactionState = chunk.CompactionState ?? string.Empty,
                SummaryThroughMessageId = chunk.SummaryThroughMessageId?.ToString("D") ?? string.Empty,
                CanCompact = chunk.CanCompact ?? false,
                AdminConfirmationRequired = chunk.AdminConfirmationRequired,
                AdminConfirmationId = chunk.AdminConfirmationId ?? string.Empty,
                AdminOperation = chunk.AdminOperation ?? string.Empty,
                AdminOperationSummary = chunk.AdminOperationSummary ?? string.Empty,
                FileWriteConfirmationRequired = chunk.FileWriteConfirmationRequired,
                FileWriteConfirmationId = chunk.FileWriteConfirmationId ?? string.Empty,
                FileWriteAction = chunk.FileWriteAction ?? string.Empty,
                FileWriteFileName = chunk.FileWriteFileName ?? string.Empty,
                FileWriteSummary = chunk.FileWriteSummary ?? string.Empty
            };
            messageChunk.ToolCalls.AddRange(MapToolCalls(chunk.ToolCalls));
            messageChunk.RequiredScopes.AddRange(chunk.RequiredScopes);
            await stream.WriteAsync(messageChunk);
        }
    }

    /// <inheritdoc />
    public override async Task<ListModelsResponse> ListModels(
        ListModelsRequest request, ServerCallContext context)
    {
        if (ResolveCaller() is not { } caller)
        {
            return new ListModelsResponse { Success = false, ErrorMessage = AuthenticationRequiredMessage };
        }

        try
        {
            var models = await _chatService.ListModelsAsync(
                caller,
                context.CancellationToken);

            var response = new ListModelsResponse { Success = true };
            foreach (var m in models)
                response.Models.Add(new ModelInfoMessage { Name = m.Name, Provider = m.Provider });

            return response;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "ListModels failed");
            return new ListModelsResponse { Success = false, ErrorMessage = ex.Message };
        }
    }

    /// <inheritdoc />
    public override async Task<OllamaHealthResponse> GetOllamaHealth(
        GetOllamaHealthRequest request, ServerCallContext context)
    {
        if (ResolveCaller() is null)
        {
            throw new RpcException(new Status(StatusCode.Unauthenticated, AuthenticationRequiredMessage));
        }

        try
        {
            var healthy = await _ollamaClient.IsHealthyAsync(context.CancellationToken);
            return new OllamaHealthResponse { Healthy = healthy };
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "GetOllamaHealth failed");
            return new OllamaHealthResponse { Healthy = false };
        }
    }

    /// <inheritdoc />
    public override async Task<SettingsResponse> GetSettings(
        GetSettingsRequest request, ServerCallContext context)
    {
        if (ResolveCaller() is null)
        {
            return new SettingsResponse { Success = false, ErrorMessage = AuthenticationRequiredMessage };
        }

        try
        {
            return new SettingsResponse
            {
                Success = true,
                Provider = await _settingsProvider.GetProviderAsync(context.CancellationToken),
                ApiBaseUrl = await _settingsProvider.GetApiBaseUrlAsync(context.CancellationToken),
                DefaultModel = await _settingsProvider.GetDefaultModelAsync(context.CancellationToken),
                MaxTokens = await _settingsProvider.GetMaxTokensAsync(context.CancellationToken),
                RequestTimeoutSeconds = await _settingsProvider.GetRequestTimeoutSecondsAsync(context.CancellationToken)
            };
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "GetSettings failed");
            return new SettingsResponse { Success = false, ErrorMessage = ex.Message };
        }
    }

    /// <inheritdoc />
    public override Task<SettingsResponse> UpdateSettings(
        UpdateSettingsRequest request, ServerCallContext context)
    {
        if (ResolveCaller() is null)
        {
            return Task.FromResult(new SettingsResponse
            {
                Success = false,
                ErrorMessage = AuthenticationRequiredMessage
            });
        }

        // Settings live in the core's module-settings plane (encrypted at rest); this module has
        // no writable store for them, so reporting success without saving would mislead callers.
        return Task.FromResult(new SettingsResponse
        {
            Success = false,
            ErrorMessage =
                "AI settings are managed by the core module settings API and cannot be updated through this endpoint."
        });
    }

    /// <summary>
    /// Builds the acting user from the verified end-user assertion; the RPC payload never names a user.
    /// </summary>
    private CallerContext? ResolveCaller()
        => _userAssertions.GetCurrentUserId() is { } userId && userId != Guid.Empty
            ? new CallerContext(userId, Array.Empty<string>(), CallerType.User)
            : null;

    private static ConversationMessage MapConversation(Models.Conversation c)
        => new()
        {
            Id = c.Id.ToString(),
            Title = c.Title,
            Model = c.Model,
            SystemPrompt = c.SystemPrompt ?? "",
            CreatedAt = c.CreatedAt.ToString("O"),
            UpdatedAt = c.UpdatedAt.ToString("O"),
            ContextTokens = c.ContextTokens ?? 0
        };

    private static ConversationMessage MapConversationWithMessages(Models.Conversation c)
    {
        var msg = MapConversation(c);
        foreach (var x in c.Messages)
        {
            var message = new MessageDtoMessage
            {
                Id = x.Id.ToString(),
                Role = x.Role,
                Content = x.Content,
                CreatedAt = x.CreatedAt.ToString("O"),
                TokenCount = x.TokenCount ?? 0,
                PromptTokens = x.PromptTokens ?? 0,
                ToolCallId = x.ToolCallId ?? string.Empty,
                ToolName = x.ToolName ?? string.Empty
            };
            message.ToolCalls.AddRange(MapToolCalls(AiToolCallSerialization.Deserialize(x.ToolCallsJson)));
            msg.Messages.Add(message);
        }
        return msg;
    }

    private static IEnumerable<ToolCallMessage> MapToolCalls(IReadOnlyList<LlmToolCall>? toolCalls)
        => toolCalls is { Count: > 0 }
            ? toolCalls.Select(call => new ToolCallMessage
            {
                Id = call.Id,
                Name = call.Name,
                ArgumentsJson = call.ArgumentsJson
            })
            : [];

    private static ConversationSummaryMessage MapSummary(Models.Conversation c)
        => new()
        {
            Id = c.Id.ToString(),
            Title = c.Title,
            Model = c.Model,
            CreatedAt = c.CreatedAt.ToString("O"),
            UpdatedAt = c.UpdatedAt.ToString("O")
        };
}
