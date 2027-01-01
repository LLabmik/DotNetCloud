namespace DotNetCloud.Modules.AI.Services;

/// <summary>
/// Built-in limits for AI tool calling.
/// </summary>
public static class AiToolDefaults
{
    /// <summary>
    /// Maximum number of tools advertised to the model in one request. Chat mode advertises the
    /// file tools plus the two deterministic arithmetic tools; admin mode the admin tools.
    /// </summary>
    public const int MaxSchemaTools = 14;

    /// <summary>Estimated token budget for the full tool schema surface.</summary>
    public const int MaxSchemaTokens = 2_000;

    /// <summary>Maximum agent-loop model rounds before tool calling is stopped.</summary>
    public const int MaxToolRounds = 25;

    /// <summary>
    /// Maximum consecutive rounds in which every tool call failed before the loop stops calling
    /// tools. The model still gets the round's error results to answer with.
    /// </summary>
    public const int MaxConsecutiveErrorRounds = 3;

    /// <summary>Maximum tool calls executed from one assistant message.</summary>
    public const int MaxToolCallsPerRound = 8;
}
