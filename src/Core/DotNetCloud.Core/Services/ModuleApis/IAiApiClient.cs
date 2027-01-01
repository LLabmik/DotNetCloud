using DotNetCloud.Core.AI;

namespace DotNetCloud.Core.Services.ModuleApis;

/// <summary>
/// gRPC API client interface for the AI module.
/// Provides LLM-powered chat, conversation management, model listing, and settings.
/// </summary>
public interface IAiApiClient
{
    /// <summary>Creates a new conversation (uses the admin-configured default model).</summary>
    Task<ConversationDto?> CreateConversationAsync(Guid userId, string? title, string? systemPrompt, CancellationToken ct = default);

    /// <summary>Gets a conversation by ID with all messages.</summary>
    Task<ConversationDetailDto?> GetConversationAsync(Guid userId, Guid conversationId, CancellationToken ct = default);

    /// <summary>Lists all conversations for the current user.</summary>
    Task<IReadOnlyList<ConversationSummaryDto>> ListConversationsAsync(Guid userId, CancellationToken ct = default);

    /// <summary>Gets the given user's AI conversation stats.</summary>
    Task<ConversationStatsDto?> GetConversationStatsAsync(Guid userId, CancellationToken ct = default);

    /// <summary>Deletes a conversation (soft-delete).</summary>
    Task<bool> DeleteConversationAsync(Guid userId, Guid conversationId, CancellationToken ct = default);

    /// <summary>Renames a conversation.</summary>
    Task<bool> RenameConversationAsync(Guid userId, Guid conversationId, string newTitle, CancellationToken ct = default);

    /// <summary>Sends a message and gets the full response.</summary>
    Task<ChatResponseDto?> SendMessageAsync(Guid userId, Guid conversationId, string message, CancellationToken ct = default);

    /// <summary>Sends a message and streams the response.</summary>
    IAsyncEnumerable<MessageChunkDto> SendMessageStreamingAsync(Guid userId, Guid conversationId, string message, CancellationToken ct = default);

    /// <summary>Checks whether the configured Ollama backend is healthy on behalf of a user.</summary>
    Task<bool> IsOllamaHealthyAsync(Guid userId, CancellationToken ct = default);

    /// <summary>Lists available models on behalf of a user.</summary>
    Task<IReadOnlyList<ModelInfoDto>> ListModelsAsync(Guid userId, CancellationToken ct = default);

    /// <summary>Gets AI settings on behalf of a user.</summary>
    Task<SettingsDto?> GetSettingsAsync(Guid userId, CancellationToken ct = default);

    /// <summary>Updates AI settings on behalf of a user.</summary>
    Task<SettingsDto?> UpdateSettingsAsync(Guid userId, SettingsDto dto, CancellationToken ct = default);
}

/// <summary>Conversation DTO with messages.</summary>
public record ConversationDto
{
    /// <summary>Conversation ID.</summary>
    public Guid Id { get; init; }
    /// <summary>Conversation title.</summary>
    public string Title { get; init; } = "";
    /// <summary>AI model name.</summary>
    public string Model { get; init; } = "";
    /// <summary>System prompt.</summary>
    public string? SystemPrompt { get; init; }
    /// <summary>Creation timestamp.</summary>
    public DateTime CreatedAt { get; init; }
    /// <summary>Last update timestamp.</summary>
    public DateTime UpdatedAt { get; init; }
    /// <summary>Prompt tokens reported for the most recent model call, if known.</summary>
    public int? ContextTokens { get; init; }
}

/// <summary>Conversation detail DTO with messages.</summary>
public sealed record ConversationDetailDto : ConversationDto
{
    /// <summary>Messages in the conversation.</summary>
    public IReadOnlyList<MessageDto> Messages { get; init; } = [];
}

/// <summary>Conversation summary DTO.</summary>
public sealed record ConversationSummaryDto
{
    /// <summary>Conversation ID.</summary>
    public Guid Id { get; init; }
    /// <summary>Conversation title.</summary>
    public string Title { get; init; } = "";
    /// <summary>AI model name.</summary>
    public string Model { get; init; } = "";
    /// <summary>Creation timestamp.</summary>
    public DateTime CreatedAt { get; init; }
    /// <summary>Last update timestamp.</summary>
    public DateTime UpdatedAt { get; init; }
}

/// <summary>Message DTO.</summary>
public sealed record MessageDto
{
    /// <summary>Message ID.</summary>
    public Guid Id { get; init; }
    /// <summary>Message role (user, assistant, system).</summary>
    public string Role { get; init; } = "";
    /// <summary>Message content.</summary>
    public string Content { get; init; } = "";
    /// <summary>Token count for the message, if known.</summary>
    public int? TokenCount { get; init; }
    /// <summary>Prompt tokens reported when this assistant message was generated, if known.</summary>
    public int? PromptTokens { get; init; }
    /// <summary>Tool calls requested by this assistant message, if any.</summary>
    public IReadOnlyList<LlmToolCall> ToolCalls { get; init; } = [];
    /// <summary>Identifier of the tool call this tool-result message answers, if any.</summary>
    public string? ToolCallId { get; init; }
    /// <summary>Name of the tool this tool-result message answers, if any.</summary>
    public string? ToolName { get; init; }
    /// <summary>Creation timestamp.</summary>
    public DateTime CreatedAt { get; init; }
}

/// <summary>Chat response DTO.</summary>
public sealed record ChatResponseDto
{
    /// <summary>Model name.</summary>
    public string Model { get; init; } = "";
    /// <summary>Response content.</summary>
    public string Content { get; init; } = "";
    /// <summary>Whether the response is complete.</summary>
    public bool Done { get; init; }
    /// <summary>Prompt evaluation count.</summary>
    public int PromptEvalCount { get; init; }
    /// <summary>Response evaluation count.</summary>
    public int EvalCount { get; init; }
    /// <summary>Tool calls requested by the assistant, if any.</summary>
    public IReadOnlyList<LlmToolCall> ToolCalls { get; init; } = [];
    /// <summary>Consent scopes the user must approve before tools can continue, if any.</summary>
    public IReadOnlyList<string> RequiredScopes { get; init; } = [];
}

/// <summary>Streaming message chunk DTO.</summary>
public sealed record MessageChunkDto
{
    /// <summary>Content chunk.</summary>
    public string Content { get; init; } = "";
    /// <summary>Whether the response is complete.</summary>
    public bool Done { get; init; }
    /// <summary>Evaluation count.</summary>
    public int EvalCount { get; init; }
    /// <summary>Prompt evaluation count (only on the final chunk, when reported).</summary>
    public int? PromptEvalCount { get; init; }
    /// <summary>The model's reasoning text (present during the thinking phase).</summary>
    public string Thinking { get; init; } = "";
    /// <summary>Tool calls requested by the assistant on this chunk, if any.</summary>
    public IReadOnlyList<LlmToolCall> ToolCalls { get; init; } = [];
    /// <summary>Consent scopes the user must approve (only on ConsentRequired status chunks).</summary>
    public IReadOnlyList<string> RequiredScopes { get; init; } = [];
    /// <summary>Stream lifecycle status (Queued / Generating / Done).</summary>
    public LlmStreamStatus Status { get; init; } = LlmStreamStatus.Generating;
    /// <summary>1-based queue position (only on Queued status chunks).</summary>
    public int? QueuedPosition { get; init; }
    /// <summary>Total items in the queue (only on Queued status chunks).</summary>
    public int? QueueTotal { get; init; }
    /// <summary>Current conversation context usage in tokens (only on Context status chunks).</summary>
    public int? ContextTokens { get; init; }
    /// <summary>The model's context window size in tokens (only on Context status chunks).</summary>
    public int? ContextWindowTokens { get; init; }
    /// <summary>The high-water mark that triggers compaction (only on Context status chunks).</summary>
    public int? HighWaterTokens { get; init; }
    /// <summary>Compaction state: idle, queued or running (only on Context status chunks).</summary>
    public string? CompactionState { get; init; }
    /// <summary>Identifier of the last message covered by the rolling summary (only on Context status chunks).</summary>
    public Guid? SummaryThroughMessageId { get; init; }
    /// <summary>Whether the user can request a manual compaction (only on Context status chunks).</summary>
    public bool CanCompact { get; init; }
}

/// <summary>Model info DTO.</summary>
public sealed record ModelInfoDto
{
    /// <summary>Model name.</summary>
    public string Name { get; init; } = "";
    /// <summary>Provider name.</summary>
    public string Provider { get; init; } = "";
}

/// <summary>Settings DTO.</summary>
public sealed record SettingsDto
{
    /// <summary>AI provider name.</summary>
    public string Provider { get; init; } = "";
    /// <summary>API base URL.</summary>
    public string ApiBaseUrl { get; init; } = "";
    /// <summary>Default model name.</summary>
    public string DefaultModel { get; init; } = "";
    /// <summary>Maximum tokens.</summary>
    public int MaxTokens { get; init; }
    /// <summary>Request timeout in seconds.</summary>
    public int RequestTimeoutSeconds { get; init; }
}

/// <summary>Conversation count and last activity for the AI widget.</summary>
public sealed record ConversationStatsDto
{
    /// <summary>Total number of conversations.</summary>
    public int TotalConversations { get; init; }

    /// <summary>Timestamp of the most recent conversation activity (UTC), if any.</summary>
    public DateTime? LastActivityAt { get; init; }
}
