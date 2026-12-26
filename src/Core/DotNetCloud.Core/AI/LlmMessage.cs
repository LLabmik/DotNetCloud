namespace DotNetCloud.Core.AI;

/// <summary>
/// Represents a single message in an LLM conversation.
/// </summary>
/// <param name="Role">The role of the message author: "system", "user", "assistant", or "tool".</param>
/// <param name="Content">The text content of the message.</param>
public sealed record LlmMessage(string Role, string Content)
{
    /// <summary>
    /// Tool calls requested by an assistant message, if any.
    /// </summary>
    public IReadOnlyList<LlmToolCall>? ToolCalls { get; init; }

    /// <summary>
    /// Identifier of the tool call this tool-result message answers, when known.
    /// </summary>
    public string? ToolCallId { get; init; }

    /// <summary>
    /// Name of the tool this tool-result message answers, when known.
    /// </summary>
    public string? ToolName { get; init; }
}
