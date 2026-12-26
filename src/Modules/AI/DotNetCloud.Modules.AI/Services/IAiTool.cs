using System.Text.Json;
using DotNetCloud.Core.AI;
using DotNetCloud.Core.Authorization;

namespace DotNetCloud.Modules.AI.Services;

/// <summary>
/// A server-side tool that the AI assistant may invoke.
/// </summary>
public interface IAiTool
{
    /// <summary>The schema advertised to the model for this tool.</summary>
    LlmToolDefinition Definition { get; }

    /// <summary>
    /// Whether this tool is available for the supplied request context.
    /// Implementations must base this on server-side identity and mode, never on model output.
    /// </summary>
    bool IsAvailable(AiToolExecutionContext context) => true;

    /// <summary>
    /// Executes the tool for the supplied asserted context and JSON arguments.
    /// </summary>
    Task<AiToolResult> ExecuteAsync(
        AiToolExecutionContext context,
        JsonElement arguments,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Server-side context for a single tool execution. The acting user comes from the
/// asserted caller, never from model-supplied arguments.
/// </summary>
public sealed record AiToolExecutionContext
{
    /// <summary>The asserted caller on whose behalf the tool runs.</summary>
    public required CallerContext Caller { get; init; }

    /// <summary>The conversation that requested the tool call.</summary>
    public required Guid ConversationId { get; init; }

    /// <summary>Optional conversation mode used to separate disjoint tool sets.</summary>
    public string? Mode { get; init; }

    /// <summary>Roles resolved from the identity store for this request.</summary>
    public IReadOnlyList<string> Roles { get; init; } = [];

    /// <summary>Shared budget for administration operations in the current user message.</summary>
    public AiAdminOperationBudget? AdminBudget { get; init; }

    /// <summary>Shared budget for file writes in the current user message.</summary>
    public AiFileWriteBudget? FileWriteBudget { get; init; }

    /// <summary>Shared budget for file content reads in the current user message.</summary>
    public AiFileReadBudget? FileReadBudget { get; init; }

    /// <summary>The tool-call identifier supplied by the executor for this invocation.</summary>
    public string? ToolCallId { get; init; }

    /// <summary>Whether the request carries the Administrator role.</summary>
    public bool IsAdministrator => Roles.Any(role =>
        string.Equals(role, SystemRoleNames.Administrator, StringComparison.OrdinalIgnoreCase));
}

/// <summary>
/// Result returned by an <see cref="IAiTool"/> before executor caps are applied.
/// </summary>
public sealed record AiToolResult
{
    /// <summary>The text returned to the model. Error text must not reveal hidden resource existence.</summary>
    public required string Content { get; init; }

    /// <summary>Whether the tool call failed.</summary>
    public bool IsError { get; init; }

    /// <summary>Whether the tool needs user consent before it can access the resource.</summary>
    public bool ConsentRequired { get; init; }

    /// <summary>Consent scopes the user must approve when <see cref="ConsentRequired"/> is true.</summary>
    public IReadOnlyList<string> RequiredScopes { get; init; } = [];

    /// <summary>
    /// Optional offset at which <see cref="Content"/> starts (for example a file read offset).
    /// </summary>
    public int? StartOffset { get; init; }

    /// <summary>
    /// Optional offset that continues after the complete <see cref="Content"/>.
    /// Used to build a continuation hint when the executor truncates the result.
    /// </summary>
    public int? ContinueOffset { get; init; }

    /// <summary>Name of the argument used to continue from an offset.</summary>
    public string ContinueParameter { get; init; } = "offset";

    /// <summary>
    /// Number of leading characters in <see cref="Content"/> that are wrapper framing (for
    /// example an untrusted-document header) rather than payload. They do not advance the
    /// continuation offset when a result is truncated.
    /// </summary>
    public int WrapperPrefixChars { get; init; }

    /// <summary>
    /// Closing wrapper framing appended before a truncation notice when the executor shortens
    /// <see cref="Content"/>.
    /// </summary>
    public string WrapperSuffix { get; init; } = string.Empty;

    /// <summary>Whether a mutating administration operation needs user confirmation.</summary>
    public bool AdminConfirmationRequired { get; init; }

    /// <summary>The confirmation identifier bound to the tool-call id.</summary>
    public string? AdminConfirmationId { get; init; }

    /// <summary>The allowlisted operation proposed for confirmation.</summary>
    public string? AdminOperation { get; init; }

    /// <summary>Short summary shown in the confirmation prompt.</summary>
    public string? AdminOperationSummary { get; init; }

    /// <summary>Whether a file write proposed by this tool needs user confirmation.</summary>
    public bool FileWriteConfirmationRequired { get; init; }

    /// <summary>The confirmation identifier bound to the tool-call id.</summary>
    public string? FileWriteConfirmationId { get; init; }

    /// <summary>The proposed write action: <c>create</c>, <c>append</c> or <c>update</c>.</summary>
    public string? FileWriteAction { get; init; }

    /// <summary>The target file name of the proposed write.</summary>
    public string? FileWriteFileName { get; init; }

    /// <summary>Short summary shown in the confirmation prompt.</summary>
    public string? FileWriteSummary { get; init; }
}

/// <summary>
/// Result returned by the tool executor after schema and size caps are applied.
/// </summary>
public sealed record AiToolExecutionResult
{
    /// <summary>The tool call identifier this result answers.</summary>
    public required string CallId { get; init; }

    /// <summary>The invoked tool name.</summary>
    public required string ToolName { get; init; }

    /// <summary>The model-facing content, capped to the configured token budget.</summary>
    public required string Content { get; init; }

    /// <summary>Whether the tool call failed.</summary>
    public bool IsError { get; init; }

    /// <summary>Whether the tool needs user consent before it can access the resource.</summary>
    public bool ConsentRequired { get; init; }

    /// <summary>Consent scopes the user must approve when <see cref="ConsentRequired"/> is true.</summary>
    public IReadOnlyList<string> RequiredScopes { get; init; } = [];

    /// <summary>Whether the executor truncated the tool's original content.</summary>
    public bool Truncated { get; init; }

    /// <summary>Estimated token count of the original, uncapped result.</summary>
    public int OriginalTokens { get; init; }

    /// <summary>Whether a mutating administration operation needs user confirmation.</summary>
    public bool AdminConfirmationRequired { get; init; }

    /// <summary>The confirmation identifier bound to the tool-call id.</summary>
    public string? AdminConfirmationId { get; init; }

    /// <summary>The allowlisted operation proposed for confirmation.</summary>
    public string? AdminOperation { get; init; }

    /// <summary>Short summary shown in the confirmation prompt.</summary>
    public string? AdminOperationSummary { get; init; }

    /// <summary>Whether a file write proposed by the tool needs user confirmation.</summary>
    public bool FileWriteConfirmationRequired { get; init; }

    /// <summary>The confirmation identifier bound to the tool-call id.</summary>
    public string? FileWriteConfirmationId { get; init; }

    /// <summary>The proposed write action: <c>create</c>, <c>append</c> or <c>update</c>.</summary>
    public string? FileWriteAction { get; init; }

    /// <summary>The target file name of the proposed write.</summary>
    public string? FileWriteFileName { get; init; }

    /// <summary>Short summary shown in the confirmation prompt.</summary>
    public string? FileWriteSummary { get; init; }
}
