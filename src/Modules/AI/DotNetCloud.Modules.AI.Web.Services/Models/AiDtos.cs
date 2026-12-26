namespace DotNetCloud.Modules.AI.Web.Services;

/// <summary>
/// A conversation as the AI module's own REST API returns it.
/// </summary>
public sealed record AiConversationDto
{
    /// <summary>Gets the conversation id.</summary>
    public Guid Id { get; init; }

    /// <summary>Gets the conversation title.</summary>
    public string Title { get; init; } = string.Empty;

    /// <summary>Gets the model the conversation uses.</summary>
    public string? Model { get; init; }

    /// <summary>Gets the conversation mode (<c>chat</c> or <c>admin</c>).</summary>
    public string? Mode { get; init; }

    /// <summary>Gets the optional system prompt.</summary>
    public string? SystemPrompt { get; init; }

    /// <summary>Gets when the conversation was created.</summary>
    public DateTime CreatedAt { get; init; }

    /// <summary>Gets when the conversation was last changed.</summary>
    public DateTime UpdatedAt { get; init; }

    /// <summary>Gets the current context usage in tokens (server-computed).</summary>
    public int? ContextTokens { get; init; }

    /// <summary>Gets the model's context window size in tokens.</summary>
    public int? ContextWindowTokens { get; init; }

    /// <summary>Gets the high-water mark that triggers compaction.</summary>
    public int? HighWaterTokens { get; init; }

    /// <summary>Gets the compaction state (<c>idle</c>, <c>queued</c> or <c>running</c>).</summary>
    public string? CompactionState { get; init; }

    /// <summary>Gets the last message covered by the rolling summary, if any.</summary>
    public Guid? SummaryThroughMessageId { get; init; }

    /// <summary>Gets a value indicating whether a manual compaction is available.</summary>
    public bool CanCompact { get; init; }

    /// <summary>Gets the conversation's messages; empty for the list endpoint.</summary>
    public IReadOnlyList<AiMessageDto> Messages { get; init; } = [];
}

/// <summary>
/// The result of a manual compaction request.
/// </summary>
public sealed record AiCompactionDto
{
    /// <summary>Gets the request status (<c>queued</c>).</summary>
    public string? Status { get; init; }

    /// <summary>Gets the 1-based position of the queued compaction job.</summary>
    public int Position { get; init; }

    /// <summary>Gets the total queue length when the job was queued.</summary>
    public int Total { get; init; }

    /// <summary>Gets the compaction state the server accepted (<c>queued</c>).</summary>
    public string? CompactionState { get; init; }
}

/// <summary>
/// One message in a conversation.
/// </summary>
public sealed record AiMessageDto
{
    /// <summary>Gets the message id.</summary>
    public Guid Id { get; init; }

    /// <summary>Gets the author role (<c>user</c> or <c>assistant</c>).</summary>
    public string Role { get; init; } = string.Empty;

    /// <summary>Gets the message text. Assistant text is Markdown.</summary>
    public string Content { get; init; } = string.Empty;

    /// <summary>Gets when the message was created.</summary>
    public DateTime CreatedAt { get; init; }
}

/// <summary>
/// The AI settings the module exposes for display.
/// </summary>
public sealed record AiSettingsDto
{
    /// <summary>Gets the default model.</summary>
    public string? DefaultModel { get; init; }

    /// <summary>Gets the provider name.</summary>
    public string? Provider { get; init; }

    /// <summary>Gets a value indicating whether the acting user holds the Administrator role.</summary>
    public bool IsAdministrator { get; init; }
}

/// <summary>
/// The outcome of confirming or declining a pending administration operation.
/// </summary>
public sealed record AiAdminDecisionDto
{
    /// <summary>Gets whether the decision succeeded (confirmation executed successfully or decline accepted).</summary>
    public bool Success { get; init; }

    /// <summary>Gets the outcome status (<c>confirmed</c>, <c>declined</c>, <c>expired</c>, <c>forbidden</c>, ...).</summary>
    public string? Status { get; init; }

    /// <summary>Gets the operation output when a confirmed operation succeeded.</summary>
    public string? Output { get; init; }

    /// <summary>Gets a caller-safe error message otherwise.</summary>
    public string? ErrorMessage { get; init; }
}

/// <summary>
/// The outcome of confirming or declining a pending file write.
/// </summary>
public sealed record AiFileWriteDecisionDto
{
    /// <summary>Gets whether the decision succeeded (confirmation wrote the file or decline was accepted).</summary>
    public bool Success { get; init; }

    /// <summary>Gets the outcome status (<c>confirmed</c>, <c>declined</c>, <c>expired</c>, <c>forbidden</c>, ...).</summary>
    public string? Status { get; init; }

    /// <summary>Gets the written file node id when the confirmed write succeeded.</summary>
    public string? NodeId { get; init; }

    /// <summary>Gets a short summary of the executed write when successful.</summary>
    public string? Output { get; init; }

    /// <summary>Gets a caller-safe error message otherwise.</summary>
    public string? ErrorMessage { get; init; }

    /// <summary>Gets the consent scopes the user must approve before the write can succeed.</summary>
    public IReadOnlyList<string> RequiredScopes { get; init; } = [];
}

/// <summary>
/// The outcome of a conversation mode change.
/// </summary>
public sealed record AiConversationModeDto
{
    /// <summary>Gets a value indicating whether the mode was changed.</summary>
    public bool Success { get; init; }

    /// <summary>Gets the accepted mode.</summary>
    public string? Mode { get; init; }
}

/// <summary>
/// One Server-Sent-Events payload from the streaming chat endpoint.
/// </summary>
public sealed record AiStreamChunk
{
    /// <summary>Gets the generation status (<c>queued</c>, <c>generating</c> or <c>done</c>).</summary>
    public string? Status { get; init; }

    /// <summary>Gets the queue position, when the request is queued.</summary>
    public int? Position { get; init; }

    /// <summary>Gets the queue size, when the request is queued.</summary>
    public int? Total { get; init; }

    /// <summary>Gets the answer text produced by this chunk.</summary>
    public string? Content { get; init; }

    /// <summary>Gets the reasoning text produced by this chunk.</summary>
    public string? Thinking { get; init; }

    /// <summary>Gets a value indicating whether the model reported completion.</summary>
    public bool Done { get; init; }

    /// <summary>Gets the context usage on <c>context</c> frames.</summary>
    public int? ContextTokens { get; init; }

    /// <summary>Gets the context window on <c>context</c> frames.</summary>
    public int? ContextWindowTokens { get; init; }

    /// <summary>Gets the high-water mark on <c>context</c> frames.</summary>
    public int? HighWaterTokens { get; init; }

    /// <summary>Gets the compaction state on <c>context</c> frames.</summary>
    public string? CompactionState { get; init; }

    /// <summary>Gets the summary watermark on <c>context</c> frames.</summary>
    public Guid? SummaryThroughMessageId { get; init; }

    /// <summary>Gets whether a manual compaction is available on <c>context</c> frames.</summary>
    public bool CanCompact { get; init; }

    /// <summary>Gets whether an administration operation awaits confirmation.</summary>
    public bool AdminConfirmationRequired { get; init; }

    /// <summary>Gets the tool-call bound confirmation identifier.</summary>
    public string? AdminConfirmationId { get; init; }

    /// <summary>Gets the allowlisted operation proposed for confirmation.</summary>
    public string? AdminOperation { get; init; }

    /// <summary>Gets the short proposal summary shown in the confirmation prompt.</summary>
    public string? AdminOperationSummary { get; init; }

    /// <summary>Gets whether a file write proposed by a tool awaits confirmation.</summary>
    public bool FileWriteConfirmationRequired { get; init; }

    /// <summary>Gets the tool-call bound identifier of the proposed file write.</summary>
    public string? FileWriteConfirmationId { get; init; }

    /// <summary>Gets the proposed write action: <c>create</c>, <c>append</c> or <c>update</c>.</summary>
    public string? FileWriteAction { get; init; }

    /// <summary>Gets the target file name of the proposed write.</summary>
    public string? FileWriteFileName { get; init; }

    /// <summary>Gets the short proposal summary shown in the confirmation prompt.</summary>
    public string? FileWriteSummary { get; init; }
}
