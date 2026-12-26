namespace DotNetCloud.Core.AI;

/// <summary>
/// Represents a complete response from an LLM provider.
/// </summary>
public sealed record LlmResponse
{
    /// <summary>The model that generated the response.</summary>
    public required string Model { get; init; }

    /// <summary>The assistant's response message.</summary>
    public required LlmMessage Message { get; init; }

    /// <summary>Whether the response generation is complete.</summary>
    public bool Done { get; init; }

    /// <summary>Total duration of the request in nanoseconds, if reported by the provider.</summary>
    public long? TotalDurationNs { get; init; }

    /// <summary>Number of tokens in the prompt evaluation.</summary>
    public int? PromptEvalCount { get; init; }

    /// <summary>Number of tokens generated in the response.</summary>
    public int? EvalCount { get; init; }

    /// <summary>The provider's finish reason (for example <c>stop</c> or <c>length</c>), if reported.</summary>
    public string? DoneReason { get; init; }

    /// <summary>Consent scopes the user must approve for a tool the model requested, if any.</summary>
    public IReadOnlyList<string> RequiredScopes { get; init; } = [];

    /// <summary>Whether a mutating administration operation is waiting for user confirmation.</summary>
    public bool AdminConfirmationRequired { get; init; }

    /// <summary>The tool-call bound confirmation identifier, when confirmation is required.</summary>
    public string? AdminConfirmationId { get; init; }

    /// <summary>The allowlisted operation proposed for confirmation.</summary>
    public string? AdminOperation { get; init; }

    /// <summary>Short proposal summary shown in the confirmation prompt.</summary>
    public string? AdminOperationSummary { get; init; }

    /// <summary>Every mutating administration operation awaiting confirmation in this turn.</summary>
    public IReadOnlyList<LlmAdminConfirmation> AdminConfirmations { get; init; } = [];

    /// <summary>Whether a file write proposed by a tool is waiting for user confirmation.</summary>
    public bool FileWriteConfirmationRequired { get; init; }

    /// <summary>The tool-call bound identifier of the proposed file write.</summary>
    public string? FileWriteConfirmationId { get; init; }

    /// <summary>The proposed file write action: <c>create</c>, <c>append</c> or <c>update</c>.</summary>
    public string? FileWriteAction { get; init; }

    /// <summary>The target file name of the proposed write.</summary>
    public string? FileWriteFileName { get; init; }

    /// <summary>Short human-readable summary of the proposed write.</summary>
    public string? FileWriteSummary { get; init; }

    /// <summary>Every file write awaiting confirmation in this turn.</summary>
    public IReadOnlyList<LlmFileWriteConfirmation> FileWriteConfirmations { get; init; } = [];
}

/// <summary>A mutating administration operation awaiting the user's explicit confirmation.</summary>
/// <param name="ConfirmationId">The tool-call bound confirmation identifier.</param>
/// <param name="Operation">The allowlisted operation name.</param>
/// <param name="Summary">Short human-readable summary shown in the confirmation prompt.</param>
public sealed record LlmAdminConfirmation(
    string? ConfirmationId,
    string? Operation,
    string? Summary);

/// <summary>A file write proposed by a tool awaiting the user's explicit confirmation.</summary>
/// <param name="ConfirmationId">The tool-call bound confirmation identifier.</param>
/// <param name="Action">The write action: <c>create</c>, <c>append</c> or <c>update</c>.</param>
/// <param name="FileName">The target file name.</param>
/// <param name="Summary">Short human-readable summary shown in the confirmation prompt.</param>
public sealed record LlmFileWriteConfirmation(
    string? ConfirmationId,
    string? Action,
    string? FileName,
    string? Summary);
