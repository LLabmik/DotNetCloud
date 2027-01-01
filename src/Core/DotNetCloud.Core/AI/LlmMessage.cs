namespace DotNetCloud.Core.AI;

/// <summary>
/// Represents a single message in an LLM conversation.
/// </summary>
/// <param name="Role">
/// The role of the message author: "system", "user", "assistant" or "tool".
/// </param>
/// <param name="Content">The text content of the message (for "tool": the tool result payload).</param>
public sealed record LlmMessage(string Role, string Content)
{
    /// <summary>
    /// Tool invocations requested by an assistant message ("assistant" role), if any.
    /// </summary>
    public IReadOnlyList<LlmToolCall>? ToolCalls { get; init; }

    /// <summary>
    /// The id of the tool call this message answers ("tool" role), when known.
    /// </summary>
    public string? ToolCallId { get; init; }

    /// <summary>
    /// The name of the tool this message answers ("tool" role), when known.
    /// </summary>
    public string? ToolName { get; init; }
}
