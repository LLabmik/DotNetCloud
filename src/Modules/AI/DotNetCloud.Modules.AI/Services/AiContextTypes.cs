namespace DotNetCloud.Modules.AI.Services;

/// <summary>Where a context check is being made before a model call.</summary>
public enum AiContextCallSite
{
    /// <summary>A normal user chat turn.</summary>
    ChatTurn = 0,

    /// <summary>The top of an agent-loop iteration (before the next model call inside a tool-using turn).</summary>
    AgentLoopIteration = 1
}

/// <summary>The allowed points at which compaction (or a hard drop) can be triggered.</summary>
public enum AiCompactionTrigger
{
    /// <summary>Task boundary after the answer is delivered (background lane).</summary>
    TaskBoundary = 0,

    /// <summary>Top of an agent-loop iteration.</summary>
    AgentLoopIteration = 1,

    /// <summary>Natural completion of a task (goal reached or abandoned).</summary>
    TaskCompletion = 2,

    /// <summary>Fallback after an Ollama context-length error.</summary>
    ProviderErrorFallback = 3,

    /// <summary>Manual compaction requested by the user.</summary>
    Manual = 4
}

/// <summary>Context decision taken for a model call or a compaction.</summary>
public enum AiContextDecision
{
    /// <summary>No change; the context fits within the budget.</summary>
    Normal = 0,

    /// <summary>The context exceeds the high-water mark and will be trimmed for the next request.</summary>
    Trim = 1,

    /// <summary>Old exchanges were compacted into a rolling summary.</summary>
    Compact = 2,

    /// <summary>Old exchanges were dropped without a summary (fallback).</summary>
    HardDrop = 3
}

/// <summary>Current compaction state of a conversation (for UI and deduplication).</summary>
public enum AiCompactionState
{
    /// <summary>No compaction is queued or running.</summary>
    Idle = 0,

    /// <summary>A background compaction job is waiting for the queue.</summary>
    Queued = 1,

    /// <summary>A compaction job is running.</summary>
    Running = 2
}

/// <summary>Result of a context check, turn completion or compaction operation.</summary>
public sealed record AiContextFitResult
{
    /// <summary>The decision taken.</summary>
    public AiContextDecision Decision { get; init; } = AiContextDecision.Normal;

    /// <summary>Projected prompt token count before the operation.</summary>
    public int ProjectedTokens { get; init; }

    /// <summary>Estimated prompt token count before the operation.</summary>
    public int TokensBefore { get; init; }

    /// <summary>Estimated prompt token count after the operation.</summary>
    public int TokensAfter { get; init; }

    /// <summary>Whether a background compaction job was enqueued.</summary>
    public bool QueuedBackgroundCompaction { get; init; }

    /// <summary>The watermark after compaction or hard-drop, if one was set.</summary>
    public Guid? SummaryThroughMessageId { get; init; }
}

/// <summary>Server-computed context usage for the chat header indicator.</summary>
public sealed record AiContextUsage
{
    /// <summary>Measured or estimated tokens currently in the context.</summary>
    public int ContextTokens { get; init; }

    /// <summary>The model's context window size in tokens.</summary>
    public int ContextWindowTokens { get; init; }

    /// <summary>The high-water mark that triggers compaction.</summary>
    public int HighWaterTokens { get; init; }

    /// <summary>Current compaction state of the conversation.</summary>
    public AiCompactionState CompactionState { get; init; }

    /// <summary>Identifier of the last message covered by the rolling summary.</summary>
    public Guid? SummaryThroughMessageId { get; init; }

    /// <summary>Whether there is enough history for a manual compaction to do anything.</summary>
    public bool CanCompact { get; init; }
}

/// <summary>Outcome of a manual compaction request.</summary>
public enum AiCompactionRequestOutcome
{
    /// <summary>The conversation does not exist or is not owned by the caller.</summary>
    NotFound = 0,

    /// <summary>There is too little history to compact.</summary>
    NothingToCompact = 1,

    /// <summary>A compaction job is already queued or running for this conversation.</summary>
    AlreadyBusy = 2,

    /// <summary>A background compaction job was queued.</summary>
    Queued = 3
}

/// <summary>Result of requesting a manual compaction.</summary>
public sealed record AiCompactionRequestResult
{
    /// <summary>The outcome of the request.</summary>
    public AiCompactionRequestOutcome Outcome { get; init; }

    /// <summary>1-based queue position of the queued compaction job.</summary>
    public int QueuedPosition { get; init; }

    /// <summary>Total items in the queue when the job was enqueued.</summary>
    public int QueueTotal { get; init; }
}
