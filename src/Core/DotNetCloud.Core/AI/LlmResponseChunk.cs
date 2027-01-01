namespace DotNetCloud.Core.AI;

/// <summary>
/// Represents a single chunk of a streaming LLM response.
/// </summary>
public sealed record LlmResponseChunk
{
    /// <summary>The model generating the response.</summary>
    public required string Model { get; init; }

    /// <summary>The partial content of the current chunk.</summary>
    public required string Content { get; init; }

    /// <summary>Whether this is the final chunk in the stream.</summary>
    public bool Done { get; init; }

    /// <summary>Total duration in nanoseconds (only present on the final chunk).</summary>
    public long? TotalDurationNs { get; init; }

    /// <summary>Number of tokens generated (only present on the final chunk).</summary>
    public int? EvalCount { get; init; }

    /// <summary>Number of prompt tokens evaluated (only present on the final chunk, when reported).</summary>
    public int? PromptEvalCount { get; init; }

    /// <summary>The model's reasoning text (present on chunks produced during the thinking phase).</summary>
    public string Thinking { get; init; } = string.Empty;

    /// <summary>Tool calls returned by the model on this chunk, if any.</summary>
    public IReadOnlyList<LlmToolCall> ToolCalls { get; init; } = [];

    /// <summary>Consent scopes the user must approve (only on ConsentRequired status chunks).</summary>
    public IReadOnlyList<string> RequiredScopes { get; init; } = [];

    /// <summary>The provider's finish reason on the final chunk, if reported.</summary>
    public string? DoneReason { get; init; }

    /// <summary>Stream lifecycle status. Defaults to Generating (existing content chunks).</summary>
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
    public bool? CanCompact { get; init; }

    /// <summary>Whether a mutating administration operation is waiting for user confirmation.</summary>
    public bool AdminConfirmationRequired { get; init; }

    /// <summary>The tool-call bound confirmation identifier.</summary>
    public string? AdminConfirmationId { get; init; }

    /// <summary>The allowlisted operation proposed for confirmation.</summary>
    public string? AdminOperation { get; init; }

    /// <summary>Short proposal summary shown in the confirmation prompt.</summary>
    public string? AdminOperationSummary { get; init; }

    /// <summary>Whether a file write proposed by a tool awaits user confirmation.</summary>
    public bool FileWriteConfirmationRequired { get; init; }

    /// <summary>The tool-call bound identifier of the proposed file write.</summary>
    public string? FileWriteConfirmationId { get; init; }

    /// <summary>The proposed file write action: <c>create</c>, <c>append</c> or <c>update</c>.</summary>
    public string? FileWriteAction { get; init; }

    /// <summary>The target file name of the proposed write.</summary>
    public string? FileWriteFileName { get; init; }

    /// <summary>Short human-readable summary of the proposed write.</summary>
    public string? FileWriteSummary { get; init; }
}
