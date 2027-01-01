namespace DotNetCloud.Modules.AI.Services;

/// <summary>
/// Built-in defaults for the AI context-management settings.
/// </summary>
public static class AiContextDefaults
{
    /// <summary>Default context window in tokens (must match the configured Ollama window).</summary>
    public const int ContextWindowTokens = 65_536;

    /// <summary>Default number of tokens reserved for the model's reply.</summary>
    public const int OutputReserveTokens = 4_096;

    /// <summary>Default estimator-error allowance in tokens.</summary>
    public const int SafetyMarginTokens = 2_048;

    /// <summary>Default prompt size (in tokens) at which compaction becomes due.</summary>
    public const int HighWaterTokens = 45_000;

    /// <summary>Default target prompt size (in tokens) after compaction.</summary>
    public const int LowWaterTokens = 30_000;

    /// <summary>Default minimum token growth before another compaction is due.</summary>
    public const int MinGrowthSinceCompaction = 4_000;

    /// <summary>Default maximum tokens returned by a single tool call.</summary>
    public const int ToolResultMaxTokens = 1_500;

    /// <summary>
    /// Default maximum characters read from a file excerpt. Sized so the excerpt fits inside
    /// <see cref="ToolResultMaxTokens"/> at the prose estimate (5 000 / 3.8 ≈ 1 316 tokens): a
    /// default read is never truncated by the per-tool result cap.
    /// </summary>
    public const int FileExcerptMaxChars = 5_000;
}
