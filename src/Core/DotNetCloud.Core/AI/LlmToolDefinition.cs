namespace DotNetCloud.Core.AI;

/// <summary>
/// Describes a tool the model may call during a completion: a name, a description that says
/// <em>when</em> to use it, and a JSON-schema document for its parameters.
/// </summary>
/// <param name="Name">Tool name (unique per request; lower snake case by convention).</param>
/// <param name="Description">When and why to use the tool (the main lever for the model choosing it).</param>
/// <param name="ParametersJsonSchema">A JSON-schema object describing the tool's parameters.</param>
public sealed record LlmToolDefinition(
    string Name,
    string Description,
    string ParametersJsonSchema);

/// <summary>
/// A tool invocation requested by the model.
/// </summary>
/// <param name="Id">Provider-assigned call id (echoed back on the tool result message).</param>
/// <param name="Name">The name of the tool to call.</param>
/// <param name="ArgumentsJson">The arguments object as raw JSON text (never trusted by the executor).</param>
public sealed record LlmToolCall(
    string Id,
    string Name,
    string ArgumentsJson);
