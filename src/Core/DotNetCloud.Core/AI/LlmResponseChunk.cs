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

    /// <summary>
    /// Tool invocations reported by the model in this chunk, if any. Ollama reports them on the
    /// final chunk of a tool-using response.
    /// </summary>
    public IReadOnlyList<LlmToolCall>? ToolCalls { get; init; }
}
