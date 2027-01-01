using DotNetCloud.Core.Authorization;

namespace DotNetCloud.Modules.AI.Services;

/// <summary>Action names stored on a file-write confirmation.</summary>
public static class AiFileWriteActions
{
    /// <summary>Create a new file.</summary>
    public const string Create = "create";

    /// <summary>Append text to an existing file.</summary>
    public const string Append = "append";

    /// <summary>Replace text inside an existing file.</summary>
    public const string Update = "update";

    /// <summary>Returns whether the action name is recognised.</summary>
    /// <param name="action">The action value.</param>
    /// <returns><see langword="true"/> for <c>create</c>, <c>append</c> or <c>update</c>.</returns>
    public static bool IsValid(string? action) =>
        action is Create or Append or Update;
}

/// <summary>
/// Per-user-message budget for AI file writes (at most three writes per message).
/// </summary>
public sealed class AiFileWriteBudget
{
    private int _used;

    /// <summary>Initializes a new budget.</summary>
    /// <param name="maxWrites">Maximum writes allowed for this user message.</param>
    public AiFileWriteBudget(int maxWrites = 3)
    {
        MaxWrites = Math.Max(1, maxWrites);
    }

    /// <summary>Gets the maximum writes allowed for this message.</summary>
    public int MaxWrites { get; }

    /// <summary>Gets how many writes have been consumed.</summary>
    public int Used => Volatile.Read(ref _used);

    /// <summary>Tries to consume one write slot.</summary>
    /// <returns><see langword="true"/> when a slot was available.</returns>
    public bool TryConsume() => Interlocked.Increment(ref _used) <= MaxWrites;
}

/// <summary>
/// Per-user-message budget for AI file reads (at most six content reads per message).
/// </summary>
public sealed class AiFileReadBudget
{
    private int _used;

    /// <summary>Initializes a new budget.</summary>
    /// <param name="maxReads">Maximum content reads allowed for this user message.</param>
    public AiFileReadBudget(int maxReads = 6)
    {
        MaxReads = Math.Max(1, maxReads);
    }

    /// <summary>Gets the maximum reads allowed for this message.</summary>
    public int MaxReads { get; }

    /// <summary>Gets how many reads have been consumed.</summary>
    public int Used => Volatile.Read(ref _used);

    /// <summary>Tries to consume one read slot.</summary>
    /// <returns><see langword="true"/> when a slot was available.</returns>
    public bool TryConsume() => Interlocked.Increment(ref _used) <= MaxReads;
}

/// <summary>
/// The exact, fully-resolved write a tool proposes. The stored payload is what the confirmation
/// executes, so it is never re-interpreted from the model's arguments.
/// </summary>
public sealed record AiFileWriteProposal
{
    /// <summary>The proposed action: <c>create</c>, <c>append</c> or <c>update</c>.</summary>
    public required string Action { get; init; }

    /// <summary>Target folder for a create; <see langword="null"/> means the user's root.</summary>
    public Guid? ParentId { get; init; }

    /// <summary>The target file node for an append or update.</summary>
    public Guid? NodeId { get; init; }

    /// <summary>The file name (one path segment, already validated).</summary>
    public required string FileName { get; init; }

    /// <summary>The MIME type to store.</summary>
    public required string ContentType { get; init; }

    /// <summary>The full new file content (UTF-8 text) to upload when confirmed.</summary>
    public required string Payload { get; init; }

    /// <summary>Short human-readable summary shown in the confirmation prompt.</summary>
    public required string Summary { get; init; }
}

/// <summary>A stored, pending file write.</summary>
/// <param name="Id">The confirmation identifier.</param>
/// <param name="ToolCallId">The tool-call identifier this proposal is bound to.</param>
/// <param name="Action">The proposed action.</param>
/// <param name="FileName">The target file name.</param>
/// <param name="Summary">Short human-readable summary.</param>
public sealed record AiFileWriteConfirmationProposal(
    Guid Id,
    string ToolCallId,
    string Action,
    string FileName,
    string Summary);

/// <summary>Outcome of confirming or declining a pending file write.</summary>
/// <param name="Success">Whether the decision was accepted and (for confirmation) succeeded.</param>
/// <param name="Status">Outcome status: <c>confirmed</c>, <c>declined</c>, <c>expired</c>,
/// <c>not_found</c>, <c>forbidden</c>, or a failure status.</param>
/// <param name="NodeId">The written node id when the confirmed write succeeded.</param>
/// <param name="Output">A short summary of the executed write, when successful.</param>
/// <param name="ErrorMessage">Caller-safe error message otherwise.</param>
/// <param name="RequiredScopes">
/// Consent scopes the user must approve before the write can succeed, when the failure was a
/// missing consent (for example <c>files:write</c>).
/// </param>
public sealed record AiFileWriteConfirmationResult(
    bool Success,
    string Status,
    string? NodeId,
    string? Output,
    string? ErrorMessage,
    IReadOnlyList<string>? RequiredScopes = null)
{
    /// <summary>Whether the request was forbidden (owner mismatch or mode mismatch).</summary>
    public bool IsForbidden => string.Equals(Status, "forbidden", StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether the proposal was not found.</summary>
    public bool IsNotFound => string.Equals(Status, "not_found", StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether the user must approve a consent scope before the write can succeed.</summary>
    public bool ConsentRequired => RequiredScopes is { Count: > 0 };
}

/// <summary>
/// Stores proposed file writes and executes them only after the user confirms the exact stored
/// proposal bound to its tool-call id.
/// </summary>
public interface IAiFileWriteConfirmationService
{
    /// <summary>Creates (or reuses) a pending confirmation for a write proposal.</summary>
    /// <param name="conversationId">The conversation that proposed the write.</param>
    /// <param name="userId">The user on whose behalf the write was proposed.</param>
    /// <param name="toolCallId">The tool-call identifier.</param>
    /// <param name="proposal">The exact resolved write.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The stored proposal.</returns>
    Task<AiFileWriteConfirmationProposal> ProposeAsync(
        Guid conversationId,
        Guid userId,
        string toolCallId,
        AiFileWriteProposal proposal,
        CancellationToken cancellationToken = default);

    /// <summary>Confirms and executes the exact stored proposal.</summary>
    /// <param name="caller">The asserted caller.</param>
    /// <param name="conversationId">The conversation.</param>
    /// <param name="toolCallId">The tool-call identifier binding the proposal.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The outcome; nothing runs for an unknown, expired, already-decided or foreign proposal.</returns>
    Task<AiFileWriteConfirmationResult> ConfirmAsync(
        CallerContext caller,
        Guid conversationId,
        string toolCallId,
        CancellationToken cancellationToken = default);

    /// <summary>Declines the stored proposal without writing anything.</summary>
    /// <param name="caller">The asserted caller.</param>
    /// <param name="conversationId">The conversation.</param>
    /// <param name="toolCallId">The tool-call identifier binding the proposal.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The outcome.</returns>
    Task<AiFileWriteConfirmationResult> DeclineAsync(
        CallerContext caller,
        Guid conversationId,
        string toolCallId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Expires every pending write proposal for a conversation (for example when a new user turn
    /// starts or the conversation mode changes). Returns how many rows were expired.
    /// </summary>
    /// <param name="conversationId">The conversation.</param>
    /// <param name="reason">Short outcome reason recorded on the expired rows.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The number of rows expired.</returns>
    Task<int> ExpirePendingAsync(
        Guid conversationId,
        string reason,
        CancellationToken cancellationToken = default);
}
