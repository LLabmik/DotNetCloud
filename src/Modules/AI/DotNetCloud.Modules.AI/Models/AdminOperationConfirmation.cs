namespace DotNetCloud.Modules.AI.Models;

/// <summary>
/// A mutating administration operation proposed by the assistant and awaiting the user's
/// explicit confirmation. The request is stored server-side and executed by its tool-call id.
/// </summary>
public sealed class AdminOperationConfirmation
{
    /// <summary>Unique identifier of this pending confirmation.</summary>
    public Guid Id { get; set; }

    /// <summary>The conversation that proposed the operation.</summary>
    public Guid ConversationId { get; set; }

    /// <summary>The model/tool-call identifier this proposal is bound to.</summary>
    public string ToolCallId { get; set; } = string.Empty;

    /// <summary>The administrator who proposed the operation.</summary>
    public Guid RequestedByUserId { get; set; }

    /// <summary>The allowlisted operation name.</summary>
    public string Operation { get; set; } = string.Empty;

    /// <summary>Target module id, when the operation takes one.</summary>
    public string? ModuleId { get; set; }

    /// <summary>Optional log line count.</summary>
    public int? Lines { get; set; }

    /// <summary>Optional log level filter.</summary>
    public string? Level { get; set; }

    /// <summary>Short human-readable proposal summary shown in the chat UI.</summary>
    public string Summary { get; set; } = string.Empty;

    /// <summary>Decision state: <c>pending</c>, <c>running</c>, <c>confirmed</c>, <c>declined</c> or <c>expired</c>.</summary>
    public string Status { get; set; } = AdminOperationConfirmationStatus.Pending;

    /// <summary>The user who confirmed or declined the proposal.</summary>
    public Guid? DecidedByUserId { get; set; }

    /// <summary>When the proposal was proposed.</summary>
    public DateTime CreatedAt { get; set; }

    /// <summary>When the proposal expires and can no longer be confirmed.</summary>
    public DateTime ExpiresAt { get; set; }

    /// <summary>When the proposal was confirmed or declined.</summary>
    public DateTime? DecidedAt { get; set; }

    /// <summary>Outcome status name after confirmation (for example <c>Succeeded</c> or <c>Failed</c>).</summary>
    public string? OutcomeStatus { get; set; }

    /// <summary>Error message recorded for a failed or denied confirmation.</summary>
    public string? OutcomeError { get; set; }

    /// <summary>Navigation property: the conversation.</summary>
    public Conversation? Conversation { get; set; }
}

/// <summary>Status values stored in <see cref="AdminOperationConfirmation.Status"/>.</summary>
public static class AdminOperationConfirmationStatus
{
    /// <summary>The proposal is waiting for the user's confirmation.</summary>
    public const string Pending = "pending";

    /// <summary>The proposal has been claimed by a confirmation and its operation is executing.</summary>
    public const string Running = "running";

    /// <summary>The user confirmed the exact proposal and it was executed.</summary>
    public const string Confirmed = "confirmed";

    /// <summary>The user declined the proposal; nothing ran.</summary>
    public const string Declined = "declined";

    /// <summary>The proposal expired before a decision was made.</summary>
    public const string Expired = "expired";
}
