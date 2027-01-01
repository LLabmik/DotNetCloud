namespace DotNetCloud.Modules.AI.Models;

/// <summary>
/// A file write proposed by the assistant and awaiting the user's explicit confirmation. The exact
/// resolved payload is stored server-side and uploaded only when the user confirms the proposal.
/// </summary>
public sealed class FileWriteConfirmation
{
    /// <summary>Unique identifier of this pending confirmation.</summary>
    public Guid Id { get; set; }

    /// <summary>The conversation that proposed the write.</summary>
    public Guid ConversationId { get; set; }

    /// <summary>The model/tool-call identifier this proposal is bound to.</summary>
    public string ToolCallId { get; set; } = string.Empty;

    /// <summary>The user on whose behalf the write was proposed.</summary>
    public Guid RequestedByUserId { get; set; }

    /// <summary>The proposed action: <c>create</c>, <c>append</c> or <c>update</c>.</summary>
    public string Action { get; set; } = string.Empty;

    /// <summary>Target folder for a create; <see langword="null"/> means the user's root.</summary>
    public Guid? ParentId { get; set; }

    /// <summary>The target file node for an append or update.</summary>
    public Guid? NodeId { get; set; }

    /// <summary>The target file name (one path segment).</summary>
    public string FileName { get; set; } = string.Empty;

    /// <summary>The MIME type to store.</summary>
    public string ContentType { get; set; } = string.Empty;

    /// <summary>The full UTF-8 text payload to upload when confirmed.</summary>
    public string Payload { get; set; } = string.Empty;

    /// <summary>SHA-256 hex digest of the UTF-8 payload, re-checked before execution.</summary>
    public string PayloadHash { get; set; } = string.Empty;

    /// <summary>Size of the UTF-8 payload in bytes.</summary>
    public int PayloadBytes { get; set; }

    /// <summary>Short human-readable summary shown in the confirmation prompt.</summary>
    public string Summary { get; set; } = string.Empty;

    /// <summary>Decision state: <c>pending</c>, <c>running</c>, <c>confirmed</c>, <c>declined</c> or <c>expired</c>.</summary>
    public string Status { get; set; } = FileWriteConfirmationStatus.Pending;

    /// <summary>The user who confirmed or declined the proposal.</summary>
    public Guid? DecidedByUserId { get; set; }

    /// <summary>When the proposal was created.</summary>
    public DateTime CreatedAt { get; set; }

    /// <summary>When the proposal expires and can no longer be confirmed.</summary>
    public DateTime ExpiresAt { get; set; }

    /// <summary>When the proposal was confirmed or declined.</summary>
    public DateTime? DecidedAt { get; set; }

    /// <summary>Outcome status name after confirmation (for example <c>Succeeded</c> or <c>Failed</c>).</summary>
    public string? OutcomeStatus { get; set; }

    /// <summary>Error message recorded for a failed or denied confirmation.</summary>
    public string? OutcomeError { get; set; }

    /// <summary>The file node created or updated, when the confirmed write succeeded.</summary>
    public Guid? ResultNodeId { get; set; }

    /// <summary>Navigation property: the conversation.</summary>
    public Conversation? Conversation { get; set; }
}

/// <summary>Status values stored in <see cref="FileWriteConfirmation.Status"/>.</summary>
public static class FileWriteConfirmationStatus
{
    /// <summary>The proposal is waiting for the user's confirmation.</summary>
    public const string Pending = "pending";

    /// <summary>The proposal has been claimed by a confirmation and its upload is executing.</summary>
    public const string Running = "running";

    /// <summary>The user confirmed the exact proposal and it was executed.</summary>
    public const string Confirmed = "confirmed";

    /// <summary>The user declined the proposal; nothing was written.</summary>
    public const string Declined = "declined";

    /// <summary>The proposal expired before a decision was made.</summary>
    public const string Expired = "expired";
}
