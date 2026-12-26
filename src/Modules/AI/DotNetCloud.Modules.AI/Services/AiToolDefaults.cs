namespace DotNetCloud.Modules.AI.Services;

/// <summary>
/// Built-in limits for AI tool calling.
/// </summary>
public static class AiToolDefaults
{
    /// <summary>Maximum number of tools advertised to the model in one request.</summary>
    public const int MaxSchemaTools = 12;

    /// <summary>Estimated token budget for the full tool schema surface.</summary>
    public const int MaxSchemaTokens = 2_000;

    /// <summary>Maximum agent-loop model rounds before tool calling is stopped.</summary>
    public const int MaxToolRounds = 25;

    /// <summary>Maximum tool calls executed from one assistant message.</summary>
    public const int MaxToolCallsPerRound = 8;
}
