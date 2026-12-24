namespace DotNetCloud.Core.Server.AdminCli;

/// <summary>
/// Configuration for the Admin CLI web console (<c>AdminCli</c> section).
/// </summary>
public sealed class AdminCliOptions
{
    /// <summary>Configuration section name.</summary>
    public const string SectionName = "AdminCli";

    /// <summary>Whether the Admin CLI page and API are enabled.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Explicit path to the <c>dotnetcloud</c> CLI executable. When unset the default install
    /// layout is used (Linux <c>/opt/dotnetcloud/dotnetcloud</c>; Windows sibling
    /// <c>dotnetcloud.exe</c> next to the server directory).
    /// </summary>
    public string? CliPath { get; set; }

    /// <summary>
    /// Explicit configuration directory passed to the CLI as <c>--config-dir</c>. When unset the
    /// server's <c>DOTNETCLOUD_CONFIG_DIR</c> environment variable is forwarded.
    /// </summary>
    public string? ConfigDir { get; set; }

    /// <summary>
    /// Optional narrowing allowlist of command paths (e.g. <c>module list</c>). Empty means all
    /// built-in catalog commands are available. Values can only narrow, never widen, the catalog.
    /// </summary>
    public List<string> AllowedCommands { get; set; } = [];

    /// <summary>
    /// Additional directories allowed for path-valued command arguments
    /// (<c>backup</c>, <c>restore</c>, export/import, package paths). The configured backup
    /// directory under the data directory is always included.
    /// </summary>
    public List<string> AllowedPathRoots { get; set; } = [];

    /// <summary>Hard runtime cap in minutes; <c>0</c> means unlimited.</summary>
    public int MaxRuntimeMinutes { get; set; }

    /// <summary>Idle timeout while waiting for input, in minutes.</summary>
    public int IdleTimeoutMinutes { get; set; } = 30;

    /// <summary>Per-session output replay ring buffer size in bytes.</summary>
    public int OutputRingBufferBytes { get; set; } = 256 * 1024;

    /// <summary>Directory for rotating full-output logs; defaults under the log directory.</summary>
    public string? OutputLogDirectory { get; set; }

    /// <summary>Maximum concurrent Admin CLI sessions across all admins.</summary>
    public int MaxConcurrentSessions { get; set; } = 4;

    /// <summary>Maximum history rows retained per admin.</summary>
    public int HistoryMaxEntries { get; set; } = 50;

    /// <summary>How long a finished session's output/exit status stays attachable.</summary>
    public int FinishedSessionRetentionMinutes { get; set; } = 60;
}
