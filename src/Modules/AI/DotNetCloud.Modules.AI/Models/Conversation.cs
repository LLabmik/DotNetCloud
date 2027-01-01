namespace DotNetCloud.Modules.AI.Models;

/// <summary>
/// Represents an AI chat conversation belonging to a user.
/// </summary>
public sealed class Conversation
{
    /// <summary>Unique identifier for the conversation.</summary>
    public Guid Id { get; set; }

    /// <summary>The user who owns this conversation.</summary>
    public Guid OwnerId { get; set; }

    /// <summary>Display title for the conversation.</summary>
    public string Title { get; set; } = string.Empty;

    /// <summary>The model used for this conversation (e.g., "gpt-oss:20b").</summary>
    public string Model { get; set; } = string.Empty;

    /// <summary>System prompt for the conversation, if any.</summary>
    public string? SystemPrompt { get; set; }

    /// <summary>When the conversation was created.</summary>
    public DateTime CreatedAt { get; set; }

    /// <summary>When the last message was added.</summary>
    public DateTime UpdatedAt { get; set; }

    /// <summary>
    /// Prompt token count reported by the provider for the last completed model call; the baseline
    /// for the next turn's context projection.
    /// </summary>
    public int? ContextTokens { get; set; }

    /// <summary>
    /// Rolling summary written by the model during compaction. Replaces the messages at or before
    /// <see cref="SummaryThroughMessageId"/> when the context is rebuilt.
    /// </summary>
    public string? Summary { get; set; }

    /// <summary>Identifier of the last message covered by the rolling <see cref="Summary"/>.</summary>
    public Guid? SummaryThroughMessageId { get; set; }

    /// <summary>When the rolling summary (or a hard-drop watermark) was last updated.</summary>
    public DateTime? SummaryUpdatedAt { get; set; }

    /// <summary>
    /// Conversation mode: <c>normal</c> (default) or <c>admin</c>. Admin mode is enabled by an
    /// explicit user action visible only to administrators and re-checked on every use; admin and
    /// file tools have disjoint tool sets.
    /// </summary>
    public string Mode { get; set; } = "normal";

    /// <summary>Whether this conversation has been soft-deleted.</summary>
    public bool IsDeleted { get; set; }

    /// <summary>Navigation property: messages in this conversation.</summary>
    public ICollection<ConversationMessage> Messages { get; set; } = new List<ConversationMessage>();
}
