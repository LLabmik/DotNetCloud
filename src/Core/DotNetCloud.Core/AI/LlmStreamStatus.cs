namespace DotNetCloud.Core.AI;

/// <summary>
/// Lifecycle status of a streamed LLM response chunk.
/// </summary>
public enum LlmStreamStatus
{
    /// <summary>No status (default).</summary>
    Unknown = 0,

    /// <summary>The request is waiting in the inference queue.</summary>
    Queued = 1,

    /// <summary>The model is actively generating tokens.</summary>
    Generating = 2,

    /// <summary>Generation finished.</summary>
    Done = 3,

    /// <summary>The assistant is compacting the conversation context; content is not being generated yet.</summary>
    Compacting = 4,

    /// <summary>Context-usage metadata frame (not model output); sent before and after generation.</summary>
    Context = 5
}
