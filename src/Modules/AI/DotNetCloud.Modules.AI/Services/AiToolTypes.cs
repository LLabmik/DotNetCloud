using DotNetCloud.Core.AI;

namespace DotNetCloud.Modules.AI.Services;

/// <summary>
/// The outcome of executing one tool call.
/// </summary>
public sealed record AiToolResult
{
    /// <summary>The payload handed back to the model (usually a JSON object).</summary>
    public required string Content { get; init; }

    /// <summary>
    /// True when the tool failed. The model is told the failure and must report it, never
    /// substitute a guessed value.
    /// </summary>
    public bool IsError { get; init; }

    /// <summary>True when the result was truncated to the per-tool token cap.</summary>
    public bool Truncated { get; init; }

    /// <summary>Creates an error result whose content is a JSON error object.</summary>
    /// <param name="code">Short machine-readable error code.</param>
    /// <param name="message">Human-readable explanation.</param>
    public static AiToolResult Error(string code, string message) => new()
    {
        IsError = true,
        Content = System.Text.Json.JsonSerializer.Serialize(new { error = new { code, message } }),
    };
}

/// <summary>
/// Per-request context every tool availability check and execution is bound to.
/// </summary>
public sealed record AiToolRequestContext
{
    /// <summary>The acting user (from the verified assertion, never from model arguments).</summary>
    public required Guid UserId { get; init; }

    /// <summary>Conversation mode: <c>normal</c> or <c>admin</c>.</summary>
    public string Mode { get; init; } = "normal";
}

/// <summary>Outcome of running one batch of tool calls requested by the model.</summary>
public sealed record AiToolExecutionOutcome
{
    /// <summary>The tool-result messages to append to the conversation, one per call.</summary>
    public required IReadOnlyList<LlmMessage> Messages { get; init; }

    /// <summary>True when at least one call failed (unknown tool, invalid arguments or tool error).</summary>
    public bool HadError { get; init; }
}

/// <summary>
/// Raised when the model keeps requesting tools that cannot be executed (unknown name or invalid
/// arguments) or exceeds the per-turn iteration cap. The turn is aborted with a user-visible
/// error instead of looping or inventing a result.
/// </summary>
public sealed class AiToolLoopException : Exception
{
    /// <summary>Initializes a new instance of <see cref="AiToolLoopException"/>.</summary>
    /// <param name="message">User-visible explanation.</param>
    public AiToolLoopException(string message) : base(message)
    {
    }
}
