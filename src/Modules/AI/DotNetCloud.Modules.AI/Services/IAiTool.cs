using System.Text.Json;

namespace DotNetCloud.Modules.AI.Services;

/// <summary>
/// A deterministic tool the AI assistant can call during a turn.
/// </summary>
/// <remarks>
/// Tool availability is decided server-side per request (consent, role, conversation mode); no
/// model output or document content can add a tool. The executor re-checks availability and
/// permission on every call, and arguments are validated against
/// <see cref="ParametersJsonSchema"/> before <see cref="ExecuteAsync"/> runs.
/// </remarks>
public interface IAiTool
{
    /// <summary>Tool name (unique; lower snake case, for example <c>calculate</c>).</summary>
    string Name { get; }

    /// <summary>Description that says <em>when</em> to use the tool, not just what it does.</summary>
    string Description { get; }

    /// <summary>JSON-schema document describing the tool's parameters object.</summary>
    string ParametersJsonSchema { get; }

    /// <summary>
    /// Whether this tool is offered to and executable for the given request. Re-checked on each
    /// call; nothing is cached across requests.
    /// </summary>
    /// <param name="context">The request context (acting user, conversation mode).</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    Task<bool> IsAvailableAsync(AiToolRequestContext context, CancellationToken cancellationToken = default);

    /// <summary>
    /// Executes the tool. Never throws for tool-level failures: return an error
    /// <see cref="AiToolResult"/> so the model is told the failure and can report it.
    /// </summary>
    /// <param name="userId">The acting user (from the verified assertion).</param>
    /// <param name="args">The validated arguments object.</param>
    /// <param name="ct">Cancellation token.</param>
    Task<AiToolResult> ExecuteAsync(Guid userId, JsonElement args, CancellationToken ct);
}
