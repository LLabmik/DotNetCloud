namespace DotNetCloud.Core.Server.Services;

/// <summary>
/// Cadence of the core-driven Email account sync, bound from the <c>Email:Sync</c> configuration
/// section.
/// </summary>
/// <remarks>
/// <para>
/// The defaults match the behaviour that shipped when the cadence was hard-coded: a scan every five
/// minutes, accounts due once they have not synced for five minutes, a 45-second delay before the
/// first scan (module hosts register with the supervisor slightly after the core starts) and a
/// two-minute deadline per sync. An administrator can lower the interval through configuration; doing
/// so multiplies IMAP logins, so a value below roughly two minutes is only sensible once a sync reuses
/// a single IMAP session per account.
/// </para>
/// <para>
/// Every value is validated on read: a zero or negative entry falls back to its default instead of
/// producing a busy loop or an instantly-expiring deadline.
/// </para>
/// </remarks>
public sealed class EmailSyncOptions
{
    /// <summary>The configuration section the options bind from.</summary>
    public const string SectionName = "Email:Sync";

    /// <summary>The default scan interval, in seconds.</summary>
    public const int DefaultScanIntervalSeconds = 300;

    /// <summary>The default minimum account age before it is considered due, in seconds.</summary>
    public const int DefaultMinAgeSeconds = 300;

    /// <summary>The default delay before the first scan, in seconds.</summary>
    public const int DefaultStartupDelaySeconds = 45;

    /// <summary>The default per-sync deadline, in seconds.</summary>
    public const int DefaultSyncCallTimeoutSeconds = 120;

    /// <summary>Gets or sets how often the scheduler looks for accounts that are due.</summary>
    public int ScanIntervalSeconds { get; set; } = DefaultScanIntervalSeconds;

    /// <summary>
    /// Gets or sets how old an account's last sync must be for it to be considered due. Defaults to the
    /// scan interval so an account syncs about once per scan.
    /// </summary>
    public int MinAgeSeconds { get; set; } = DefaultMinAgeSeconds;

    /// <summary>Gets or sets the delay before the first scan.</summary>
    public int StartupDelaySeconds { get; set; } = DefaultStartupDelaySeconds;

    /// <summary>Gets or sets the per-call deadline for one account's sync.</summary>
    public int SyncCallTimeoutSeconds { get; set; } = DefaultSyncCallTimeoutSeconds;

    /// <summary>Gets the scan interval as a positive duration.</summary>
    public TimeSpan ScanInterval => ToDuration(ScanIntervalSeconds, DefaultScanIntervalSeconds);

    /// <summary>Gets the minimum account age as a non-negative duration.</summary>
    public TimeSpan MinAge => ToDuration(MinAgeSeconds, DefaultMinAgeSeconds);

    /// <summary>Gets the startup delay as a non-negative duration.</summary>
    public TimeSpan StartupDelay => ToDuration(StartupDelaySeconds, DefaultStartupDelaySeconds);

    /// <summary>Gets the per-sync deadline as a positive duration.</summary>
    public TimeSpan SyncCallTimeout => ToDuration(SyncCallTimeoutSeconds, DefaultSyncCallTimeoutSeconds);

    private static TimeSpan ToDuration(int seconds, int fallbackSeconds) =>
        TimeSpan.FromSeconds(seconds > 0 ? seconds : fallbackSeconds);
}
