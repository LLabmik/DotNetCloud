namespace DotNetCloud.Modules.AI.Services;

/// <summary>
/// Provides resolved AI module settings (API URL, model, auth) from the system settings store.
/// Falls back to <c>IConfiguration</c> (appsettings.json) when a DB setting is not present.
/// </summary>
public interface IAiSettingsProvider
{
    /// <summary>Gets the LLM provider type (ollama, openai, anthropic).</summary>
    Task<string> GetProviderAsync(CancellationToken cancellationToken = default);

    /// <summary>Gets the base URL of the LLM API.</summary>
    Task<string> GetApiBaseUrlAsync(CancellationToken cancellationToken = default);

    /// <summary>Gets the API key (empty for providers that don't require one).</summary>
    Task<string> GetApiKeyAsync(CancellationToken cancellationToken = default);

    /// <summary>Gets the optional organization ID.</summary>
    Task<string> GetOrganizationIdAsync(CancellationToken cancellationToken = default);

    /// <summary>Gets the default LLM model name.</summary>
    Task<string> GetDefaultModelAsync(CancellationToken cancellationToken = default);

    /// <summary>Gets the max tokens per response (0 = provider default).</summary>
    Task<int> GetMaxTokensAsync(CancellationToken cancellationToken = default);

    /// <summary>Gets the request timeout in seconds.</summary>
    Task<int> GetRequestTimeoutSecondsAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Reads an integer setting from the module settings plane, falling back to configuration and
    /// then <paramref name="defaultValue"/>.
    /// </summary>
    /// <param name="key">The module setting key.</param>
    /// <param name="configKey">The configuration key used as a fallback.</param>
    /// <param name="defaultValue">The value returned when the setting is missing or invalid.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    Task<int> GetIntSettingAsync(string key, string configKey, int defaultValue, CancellationToken cancellationToken = default);

    /// <summary>Gets the configured model context window in tokens.</summary>
    Task<int> GetContextWindowTokensAsync(CancellationToken cancellationToken = default);

    /// <summary>Gets the number of tokens reserved for the model's reply.</summary>
    Task<int> GetOutputReserveTokensAsync(CancellationToken cancellationToken = default);

    /// <summary>Gets the estimator-error allowance in tokens.</summary>
    Task<int> GetSafetyMarginTokensAsync(CancellationToken cancellationToken = default);

    /// <summary>Gets the prompt size (in tokens) at which compaction becomes due.</summary>
    Task<int> GetHighWaterTokensAsync(CancellationToken cancellationToken = default);

    /// <summary>Gets the target prompt size (in tokens) after compaction.</summary>
    Task<int> GetLowWaterTokensAsync(CancellationToken cancellationToken = default);

    /// <summary>Gets the minimum token growth before another compaction is due.</summary>
    Task<int> GetMinGrowthSinceCompactionAsync(CancellationToken cancellationToken = default);

    /// <summary>Gets the maximum tokens returned by a single tool call.</summary>
    Task<int> GetToolResultMaxTokensAsync(CancellationToken cancellationToken = default);

    /// <summary>Gets the maximum characters read from a file excerpt.</summary>
    Task<int> GetFileExcerptMaxCharsAsync(CancellationToken cancellationToken = default);
}
