using DotNetCloud.Core.Authorization;
using DotNetCloud.Core.Capabilities;

namespace DotNetCloud.Modules.AI.Services;

/// <summary>Conversation modes that select disjoint tool sets.</summary>
public static class ConversationModes
{
    /// <summary>Normal chat mode: read-only file tools.</summary>
    public const string Chat = "chat";

    /// <summary>Administration mode: allowlisted administration tools only.</summary>
    public const string Admin = "admin";

    /// <summary>Returns whether a mode name is recognised.</summary>
    /// <param name="mode">The mode value.</param>
    /// <returns><see langword="true"/> for <c>chat</c> or <c>admin</c>.</returns>
    public static bool IsValid(string? mode) =>
        string.Equals(mode, Chat, StringComparison.OrdinalIgnoreCase)
        || string.Equals(mode, Admin, StringComparison.OrdinalIgnoreCase);

    /// <summary>Normalises a mode value, defaulting missing values to chat.</summary>
    /// <param name="mode">The raw mode.</param>
    /// <returns>The canonical lowercase mode.</returns>
    public static string Normalize(string? mode) =>
        string.Equals(mode, Admin, StringComparison.OrdinalIgnoreCase) ? Admin : Chat;
}

/// <summary>
/// Per-user-message budget for administration operations (at most three per message).
/// </summary>
public sealed class AiAdminOperationBudget
{
    private int _used;

    /// <summary>Initializes a new budget.</summary>
    /// <param name="maxOperations">Maximum operations allowed for this user message.</param>
    public AiAdminOperationBudget(int maxOperations = 3)
    {
        MaxOperations = Math.Max(1, maxOperations);
    }

    /// <summary>Gets the maximum operations allowed for this message.</summary>
    public int MaxOperations { get; }

    /// <summary>Gets how many operations have been consumed.</summary>
    public int Used => Volatile.Read(ref _used);

    /// <summary>Tries to consume one operation slot.</summary>
    /// <returns><see langword="true"/> when a slot was available.</returns>
    public bool TryConsume() => Interlocked.Increment(ref _used) <= MaxOperations;
}

/// <summary>Outcome of a request to change a conversation's mode.</summary>
public enum AiConversationModeOutcome
{
    /// <summary>The mode was changed and persisted.</summary>
    Updated = 0,

    /// <summary>The conversation does not exist or is not owned by the caller.</summary>
    NotFound = 1,

    /// <summary>Admin mode requires the caller's Administrator role.</summary>
    Forbidden = 2,

    /// <summary>The supplied mode is not <c>chat</c> or <c>admin</c>.</summary>
    InvalidMode = 3
}

/// <summary>A pending mutating administration operation awaiting confirmation.</summary>
/// <param name="Id">The confirmation identifier.</param>
/// <param name="ToolCallId">The tool-call identifier this proposal is bound to.</param>
/// <param name="Operation">The allowlisted operation name.</param>
/// <param name="Summary">A short human-readable summary.</param>
public sealed record AiAdminConfirmationProposal(
    Guid Id,
    string ToolCallId,
    string Operation,
    string Summary);

/// <summary>Outcome of confirming or declining a pending administration operation.</summary>
/// <param name="Success">Whether the decision was accepted and (for confirmation) succeeded.</param>
/// <param name="Status">Outcome status: <c>pending</c>, <c>confirmed</c>, <c>declined</c>,
/// <c>expired</c>, <c>not_found</c>, <c>forbidden</c> or a core operation status.</param>
/// <param name="Output">Operation output, when the confirmed operation succeeded.</param>
/// <param name="ErrorMessage">Caller-safe error message otherwise.</param>
public sealed record AiAdminConfirmationResult(
    bool Success,
    string Status,
    string? Output,
    string? ErrorMessage)
{
    /// <summary>Whether the request was forbidden (missing role or owner mismatch).</summary>
    public bool IsForbidden => string.Equals(Status, "forbidden", StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether the proposal was not found.</summary>
    public bool IsNotFound => string.Equals(Status, "not_found", StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// Stores mutating administration proposals and executes them only after the user confirms the
/// exact proposal bound to its tool-call id.
/// </summary>
public interface IAiAdminConfirmationService
{
    /// <summary>Creates a pending confirmation for a mutating proposal.</summary>
    /// <param name="conversationId">The conversation that proposed the operation.</param>
    /// <param name="userId">The administrator who proposed it.</param>
    /// <param name="toolCallId">The tool-call identifier.</param>
    /// <param name="request">The exact typed operation request.</param>
    /// <param name="summary">Short human-readable summary.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The stored proposal.</returns>
    Task<AiAdminConfirmationProposal> ProposeAsync(
        Guid conversationId,
        Guid userId,
        string toolCallId,
        AdminOperationRequest request,
        string summary,
        CancellationToken cancellationToken = default);

    /// <summary>Confirms and executes the exact stored proposal.</summary>
    /// <param name="caller">The asserted caller.</param>
    /// <param name="conversationId">The conversation.</param>
    /// <param name="toolCallId">The tool-call identifier binding the proposal.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The outcome; nothing runs for an unknown, expired, already-decided or foreign proposal.</returns>
    Task<AiAdminConfirmationResult> ConfirmAsync(
        CallerContext caller,
        Guid conversationId,
        string toolCallId,
        CancellationToken cancellationToken = default);

    /// <summary>Declines the stored proposal without running it.</summary>
    /// <param name="caller">The asserted caller.</param>
    /// <param name="conversationId">The conversation.</param>
    /// <param name="toolCallId">The tool-call identifier binding the proposal.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The outcome.</returns>
    Task<AiAdminConfirmationResult> DeclineAsync(
        CallerContext caller,
        Guid conversationId,
        string toolCallId,
        CancellationToken cancellationToken = default);
}
