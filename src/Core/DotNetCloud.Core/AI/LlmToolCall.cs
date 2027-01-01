namespace DotNetCloud.Core.AI;

/// <summary>
/// A tool invocation requested by an LLM.
/// </summary>
public sealed record LlmToolCall
{
    /// <summary>
    /// Server-side call identifier used to correlate the result with this call.
    /// </summary>
    public string Id { get; init; } = string.Empty;

    /// <summary>The name of the tool to invoke.</summary>
    public required string Name { get; init; }

    /// <summary>The JSON object containing the tool's arguments.</summary>
    public string ArgumentsJson { get; init; } = "{}";
}
