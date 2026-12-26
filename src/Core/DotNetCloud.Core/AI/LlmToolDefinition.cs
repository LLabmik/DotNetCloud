namespace DotNetCloud.Core.AI;

/// <summary>
/// Describes a tool that an LLM may invoke.
/// </summary>
public sealed record LlmToolDefinition
{
    /// <summary>The tool name as exposed to the model.</summary>
    public required string Name { get; init; }

    /// <summary>Human-readable description of what the tool does.</summary>
    public string Description { get; init; } = string.Empty;

    /// <summary>
    /// JSON schema describing the tool's argument object (for example
    /// <c>{"type":"object","properties":{...},"required":[...]}</c>).
    /// </summary>
    public string ParametersJson { get; init; } = """{"type":"object","properties":{}}""";
}
