namespace DotNetCloud.Modules.AI.Services;

/// <summary>
/// Estimates token usage for prompt planning when the provider has not reported an exact count.
/// </summary>
/// <remarks>
/// This is a planning heuristic only: prose uses a conservative <c>chars / 3.8</c> factor and
/// structured output (JSON, tabular CLI output) uses <c>chars / 2.5</c>. The first response after a
/// request recalibrates against the provider's <c>prompt_eval_count</c>; never use this estimate as
/// the reported usage figure.
/// </remarks>
public static class AiTokenEstimator
{
    /// <summary>Default characters-per-token ratio for prose.</summary>
    public const double ProseCharsPerToken = 3.8;

    /// <summary>Default characters-per-token ratio for JSON/CLI output.</summary>
    public const double StructuredCharsPerToken = 2.5;

    /// <summary>
    /// Estimates the number of tokens represented by <paramref name="text"/>.
    /// </summary>
    /// <param name="text">The text to estimate.</param>
    /// <returns>The estimated token count; zero for null or empty text.</returns>
    public static int EstimateTokens(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return 0;
        }

        var charsPerToken = LooksStructured(text) ? StructuredCharsPerToken : ProseCharsPerToken;
        return Math.Max(1, (int)Math.Ceiling(text.Length / charsPerToken));
    }

    /// <summary>
    /// Gets the characters-per-token factor the estimator applies to <paramref name="text"/>.
    /// </summary>
    /// <param name="text">The text to inspect.</param>
    /// <returns>The ratio used by <see cref="EstimateTokens"/>.</returns>
    public static double CharsPerTokenFor(string? text)
        => !string.IsNullOrEmpty(text) && LooksStructured(text) ? StructuredCharsPerToken : ProseCharsPerToken;

    /// <summary>
    /// Truncates <paramref name="content"/> so its estimated token count does not exceed
    /// <paramref name="maxTokens"/>, appending <paramref name="suffix"/> when shortening is needed.
    /// </summary>
    /// <param name="content">The text to shorten.</param>
    /// <param name="maxTokens">The maximum estimated token count.</param>
    /// <param name="suffix">Marker appended to the truncated text.</param>
    /// <returns>The shortened text.</returns>
    public static string TruncateToTokenBudget(string content, int maxTokens, string suffix = "…")
    {
        if (maxTokens <= 0)
        {
            return string.Empty;
        }

        if (EstimateTokens(content) <= maxTokens)
        {
            return content;
        }

        var low = 0;
        var high = content.Length;
        var best = string.Empty;

        while (low <= high)
        {
            var mid = low + ((high - low) / 2);
            var cut = mid;
            if (cut > 0 && cut < content.Length && char.IsLowSurrogate(content[cut]))
            {
                cut--;
            }

            var candidate = content[..cut].TrimEnd() + suffix;
            if (EstimateTokens(candidate) <= maxTokens)
            {
                best = candidate;
                low = mid + 1;
            }
            else
            {
                high = mid - 1;
            }
        }

        return best.Length > 0 ? best : "…";
    }

    private static bool LooksStructured(string text)
    {
        var trimmed = text.AsSpan().TrimStart();
        if (trimmed.Length > 0 && (trimmed[0] == '{' || trimmed[0] == '['))
        {
            return true;
        }

        if (text.Length < 40)
        {
            return false;
        }

        // Compact JSON and tabular CLI output carry a noticeably higher density of structural
        // punctuation than prose.
        var structural = 0;
        foreach (var c in text)
        {
            if (c is '{' or '}' or '[' or ']' or '"' or ':' or '|' or '\t')
            {
                structural++;
            }
        }

        return structural * 100 >= text.Length * 15;
    }
}
