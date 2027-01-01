namespace DotNetCloud.Modules.AI.Models;

/// <summary>
/// Represents a single message within an AI conversation.
/// </summary>
public sealed class ConversationMessage
{
    /// <summary>Unique identifier for the message.</summary>
    public Guid Id { get; set; }

    /// <summary>The conversation this message belongs to.</summary>
    public Guid ConversationId { get; set; }

    /// <summary>
    /// The role of the message author: "system", "user", "assistant" or "tool".
    /// </summary>
    public string Role { get; set; } = string.Empty;

    /// <summary>The text content of the message (for "tool": the tool result payload).</summary>
    public string Content { get; set; } = string.Empty;

    /// <summary>
    /// Tool invocations requested by an assistant message, serialized as a JSON array of
    /// <c>{ id, name, arguments }</c>; null when the message made no tool calls.
    /// </summary>
    public string? ToolCallsJson { get; set; }

    /// <summary>The id of the tool call a "tool" message answers; null for other roles.</summary>
    public string? ToolCallId { get; set; }

    /// <summary>The name of the tool a "tool" message answers; null for other roles.</summary>
    public string? ToolName { get; set; }

    /// <summary>Number of tokens in this message, if known (generated tokens for assistant messages).</summary>
    public int? TokenCount { get; set; }

    /// <summary>
    /// Number of prompt tokens reported by the provider while generating this assistant message.
    /// </summary>
    public int? PromptTokens { get; set; }

    /// <summary>When this message was created.</summary>
    public DateTime CreatedAt { get; set; }

    /// <summary>Navigation property: the parent conversation.</summary>
    public Conversation? Conversation { get; set; }
}
