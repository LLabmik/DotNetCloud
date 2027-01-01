namespace DotNetCloud.Admin.Operations;

/// <summary>
/// Configuration for <see cref="AdminOperationsService"/>.
/// </summary>
public sealed class AdminOperationsOptions
{
    /// <summary>
    /// Directory holding the core rolling log files (<c>dotnetcloud-*.log</c>). When
    /// <see langword="null"/>, the <c>DOTNETCLOUD_LOG_DIR</c> environment variable is used, then
    /// <c>&lt;application&gt;/logs</c>.
    /// </summary>
    public string? LogDirectory { get; init; }

    /// <summary>
    /// Directory holding installed modules (<c>&lt;modules&gt;/&lt;id&gt;/manifest.json</c>). When
    /// <see langword="null"/>, the <c>DOTNETCLOUD_MODULES_DIR</c> environment variable is used, then
    /// <c>&lt;application&gt;/modules</c>.
    /// </summary>
    public string? ModulesDirectory { get; init; }

    /// <summary>
    /// Core version reported by <c>version</c>. When <see langword="null"/>, the informational
    /// version of this assembly is reported.
    /// </summary>
    public string? Version { get; init; }

    /// <summary>Maximum number of characters returned by any single operation.</summary>
    public int MaxOutputChars { get; init; } = 16_000;

    /// <summary>Default line count for <c>logs.tail</c> when the caller did not ask for one.</summary>
    public int DefaultLogLines { get; init; } = 50;
}
