using DotNetCloud.Core.AI;

namespace DotNetCloud.Modules.AI.Services;

/// <summary>
/// Validates and runs the tool calls requested by the model in one assistant message, trims each
/// result to the per-tool token cap and audits every call.
/// </summary>
public interface IAiToolExecutor
{
    /// <summary>
    /// Executes each requested tool call and returns the tool-result messages (one per call,
    /// role <c>tool</c>). Never throws for tool-level failures: unknown tools, invalid arguments
    /// and tool errors become error results the model is told about.
    /// </summary>
    /// <param name="context">The request context (acting user, conversation mode).</param>
    /// <param name="calls">The tool calls requested by the model.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    Task<AiToolExecutionOutcome> ExecuteAsync(
        AiToolRequestContext context,
        IReadOnlyList<LlmToolCall> calls,
        CancellationToken cancellationToken = default);
}
