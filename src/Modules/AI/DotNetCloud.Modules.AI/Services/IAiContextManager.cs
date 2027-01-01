using DotNetCloud.Modules.AI.Models;

namespace DotNetCloud.Modules.AI.Services;

/// <summary>
/// Owns the AI module's context budget, compaction triggers, rolling summary, watermark and
/// session-state block (plan B1-B6).
/// </summary>
public interface IAiContextManager
{
    /// <summary>Gets the current compaction state for a conversation.</summary>
    AiCompactionState GetCompactionState(Guid conversationId);

    /// <summary>Computes the server-side context usage shown by the chat UI.</summary>
    Task<AiContextUsage> GetUsageAsync(
        Conversation conversation,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Queues a manual compaction job (always allowed regardless of thresholds) on the background
    /// lane. Returns <see cref="AiCompactionRequestOutcome.AlreadyBusy"/> when one is queued/running
    /// and <see cref="AiCompactionRequestOutcome.NothingToCompact"/> when there is too little history.
    /// </summary>
    Task<AiCompactionRequestResult> RequestManualCompactionAsync(
        Guid conversationId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Checks whether the next model call fits the context budget. Called before building the
    /// request. On an agent-loop iteration it may compact synchronously; on a normal chat turn it
    /// only reports <see cref="AiContextDecision.Trim"/> when the high-water mark is crossed.
    /// </summary>
    /// <param name="conversation">The conversation about to call the model.</param>
    /// <param name="pendingMessage">The newest message that will be included in the prompt.</param>
    /// <param name="callSite">Where in the turn the check runs.</param>
    /// <param name="toolSchemaTokens">
    /// Estimated tokens the tool schemas add to the prompt, when the model will be given tools.
    /// </param>
    /// <param name="cancellationToken">Cancellation token.</param>
    Task<AiContextFitResult> EnsureFitsAsync(
        Conversation conversation,
        ConversationMessage pendingMessage,
        AiContextCallSite callSite,
        int toolSchemaTokens = 0,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Called after an answer has been delivered. At this task boundary an excessive next prompt
    /// enqueues a background compaction job (unless it is still within the hysteresis band).
    /// </summary>
    Task<AiContextFitResult> OnTurnCompletedAsync(
        Conversation conversation,
        ConversationMessage userMessage,
        ConversationMessage assistantMessage,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Compacts to the low-water mark when a task completes or is abandoned (trigger point 3).
    /// </summary>
    Task<AiContextFitResult> OnTaskCompletedAsync(
        Conversation conversation,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Fallback for an Ollama context-length error: hard-drops the oldest exchanges to the
    /// low-water mark so the caller can retry the model call once.
    /// </summary>
    Task<AiContextFitResult> RecoverFromProviderErrorAsync(
        Conversation conversation,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Compacts a conversation in the current scope. Callers must already own the inference lane
    /// (for example a background-lane job or a synchronous queue task); use
    /// <see cref="OnTurnCompletedAsync"/> or <see cref="EnsureFitsAsync"/> otherwise.
    /// </summary>
    Task<AiContextFitResult> CompactConversationAsync(
        Guid conversationId,
        AiCompactionTrigger trigger,
        CancellationToken cancellationToken = default);
}
