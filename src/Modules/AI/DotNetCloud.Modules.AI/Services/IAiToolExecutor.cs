using DotNetCloud.Core.AI;

namespace DotNetCloud.Modules.AI.Services;

/// <summary>
/// Owns the tool schema surface and executes tool calls with server-side caps.
/// </summary>
public interface IAiToolExecutor
{
    /// <summary>
    /// Gets the tool definitions to advertise to the model, capped to the schema surface budget.
    /// </summary>
    /// <param name="context">Optional request context used to filter unavailable tools.</param>
    IReadOnlyList<LlmToolDefinition> GetToolDefinitions(AiToolExecutionContext? context = null);

    /// <summary>
    /// Executes a model-requested tool call and applies the configured result cap.
    /// </summary>
    Task<AiToolExecutionResult> ExecuteAsync(
        LlmToolCall call,
        AiToolExecutionContext context,
        CancellationToken cancellationToken = default);
}
