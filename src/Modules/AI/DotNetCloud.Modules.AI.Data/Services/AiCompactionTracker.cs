using System.Collections.Concurrent;
using DotNetCloud.Modules.AI.Services;

namespace DotNetCloud.Modules.AI.Data.Services;

/// <summary>
/// Tracks the compaction state (idle/queued/running) of each conversation so only one compaction
/// job can be scheduled at a time and the UI can show progress. Registered as a singleton.
/// </summary>
public sealed class AiCompactionTracker
{
    private readonly ConcurrentDictionary<Guid, AiCompactionState> _states = new();

    /// <summary>Gets the current compaction state of a conversation.</summary>
    public AiCompactionState GetState(Guid conversationId)
        => _states.TryGetValue(conversationId, out var state) ? state : AiCompactionState.Idle;

    /// <summary>
    /// Attempts to move a conversation from idle to queued. Returns false when a compaction job is
    /// already queued or running for that conversation.
    /// </summary>
    public bool TryBeginQueued(Guid conversationId)
    {
        while (true)
        {
            if (_states.TryGetValue(conversationId, out var current))
            {
                if (current != AiCompactionState.Idle)
                {
                    return false;
                }

                if (_states.TryUpdate(conversationId, AiCompactionState.Queued, AiCompactionState.Idle))
                {
                    return true;
                }
            }
            else if (_states.TryAdd(conversationId, AiCompactionState.Queued))
            {
                return true;
            }
        }
    }

    /// <summary>Marks the conversation's compaction job as running.</summary>
    public void MarkRunning(Guid conversationId)
        => _states[conversationId] = AiCompactionState.Running;

    /// <summary>Marks the conversation's compaction job as finished (idle).</summary>
    public void MarkIdle(Guid conversationId)
        => _states.TryRemove(conversationId, out _);
}
