namespace DotNetCloud.Core.DTOs;

/// <summary>
/// Event group of an administrator notification email; maps to one of the
/// <c>AdminEmail:Notify*</c> toggles in <see cref="Constants.SystemSettingKeys"/>.
/// </summary>
public enum AdminEmailGroup
{
    /// <summary>User lifecycle events (new user, user deleted).</summary>
    Users,

    /// <summary>Security and access events.</summary>
    Security,

    /// <summary>Module and store events.</summary>
    Modules,

    /// <summary>System events (backup, database availability, restart, key rotation).</summary>
    System,
}

/// <summary>A label/value row shown in the detail table of an administrator email.</summary>
/// <param name="Label">Row label.</param>
/// <param name="Value">Row value (HTML-encoded by the renderer).</param>
public sealed record AdminEmailDetailRow(string Label, string Value);

/// <summary>
/// An event queued for administrator notification email delivery.
/// </summary>
public sealed record AdminEmailEvent
{
    /// <summary>Stable event key (for example <c>user.created</c>); used for dedupe, flood cap and audit.</summary>
    public required string EventKey { get; init; }

    /// <summary>Group toggle that gates this event.</summary>
    public required AdminEmailGroup Group { get; init; }

    /// <summary>Short email title / subject line.</summary>
    public required string Title { get; init; }

    /// <summary>One or two sentence summary shown under the title.</summary>
    public required string Summary { get; init; }

    /// <summary>Optional detail rows rendered as a key/value table.</summary>
    public IReadOnlyList<AdminEmailDetailRow>? DetailRows { get; init; }

    /// <summary>Optional relative or absolute URL for the "Open in DotNetCloud" button.</summary>
    public string? ActionUrl { get; init; }

    /// <summary>
    /// Whether the event is bursty (database outage/recovery, repeated failures). Bursty events
    /// are suppressed for 15 minutes after a send with the same <see cref="EventKey"/>; one-off
    /// events bypass the dedupe window.
    /// </summary>
    public bool IsBursty { get; init; }

    /// <summary>When the event happened (UTC); filled in by the dispatcher when left at default.</summary>
    public DateTime OccurredAtUtc { get; init; }
}

/// <summary>A resolved administrator email recipient.</summary>
/// <param name="UserId">The administrator's user id, or <see langword="null"/> for an extra mailbox.</param>
/// <param name="Email">The recipient email address.</param>
public sealed record AdminEmailRecipient(Guid? UserId, string Email);

/// <summary>
/// Effective administrator email notification settings returned by the admin API.
/// </summary>
/// <remarks>
/// The SMTP password is never included: only <see cref="HasPassword"/> is exposed.
/// <see cref="LastTest"/> and <see cref="LastSendError"/> are in-memory and reset on restart.
/// </remarks>
public sealed class AdminEmailSettingsDto
{
    /// <summary>Master switch. Off means every event is a silent no-op.</summary>
    public bool Enabled { get; set; }

    /// <summary>SMTP hostname.</summary>
    public string Host { get; set; } = string.Empty;

    /// <summary>SMTP port.</summary>
    public int Port { get; set; } = 587;

    /// <summary>SMTP security mode (<c>StartTls</c>, <c>SslOnConnect</c> or <c>None</c>).</summary>
    public string Security { get; set; } = "StartTls";

    /// <summary>SMTP authentication username (empty = no SMTP AUTH).</summary>
    public string Username { get; set; } = string.Empty;

    /// <summary>Whether a SMTP password is stored (the value is never returned).</summary>
    public bool HasPassword { get; set; }

    /// <summary>From address of administrator emails.</summary>
    public string FromAddress { get; set; } = string.Empty;

    /// <summary>From display name of administrator emails.</summary>
    public string FromName { get; set; } = "DotNetCloud";

    /// <summary>Public base URL used for links in administrator emails.</summary>
    public string BaseUrl { get; set; } = string.Empty;

    /// <summary>Whether security &amp; access events are emailed.</summary>
    public bool NotifySecurity { get; set; } = true;

    /// <summary>Whether user lifecycle events are emailed.</summary>
    public bool NotifyUsers { get; set; } = true;

    /// <summary>Whether module / store events are emailed.</summary>
    public bool NotifyModules { get; set; } = true;

    /// <summary>Whether system events (backup, DB, restart, OIDC) are emailed.</summary>
    public bool NotifySystem { get; set; } = true;

    /// <summary>Optional comma-separated extra recipient addresses.</summary>
    public string ExtraRecipients { get; set; } = string.Empty;

    /// <summary>
    /// SMTP provider daily relay limit for the rolling 24-hour window (0 = no limit). Every
    /// recipient counts as one relay; unused relays do not carry over.
    /// </summary>
    public int DailyRelayLimit { get; set; } = 500;

    /// <summary>Relays used in the current rolling 24-hour window.</summary>
    public int RelaysUsedLast24Hours { get; set; }

    /// <summary>When the next relay becomes available (UTC), or <see langword="null"/> when one is free now.</summary>
    public DateTime? NextRelayFreeAtUtc { get; set; }

    /// <summary>Whether SMTP is ready to send: host and From address set, and either no username or a stored password.</summary>
    public bool IsConfigured { get; set; }

    /// <summary>Result of the last test email (in-memory, resets on restart).</summary>
    public AdminEmailTestResultDto? LastTest { get; set; }

    /// <summary>Last delivery failure (in-memory, resets on restart).</summary>
    public AdminEmailSendErrorDto? LastSendError { get; set; }
}

/// <summary>
/// Update payload for the administrator email notification settings.
/// </summary>
public sealed class AdminEmailSettingsUpdateDto
{
    /// <summary>Master switch.</summary>
    public bool Enabled { get; set; }

    /// <summary>SMTP hostname.</summary>
    public string? Host { get; set; }

    /// <summary>SMTP port (1–65535).</summary>
    public int Port { get; set; } = 587;

    /// <summary>SMTP security mode.</summary>
    public string? Security { get; set; }

    /// <summary>SMTP authentication username.</summary>
    public string? Username { get; set; }

    /// <summary>
    /// New SMTP password. Blank means "keep the stored password" unless
    /// <see cref="ClearPassword"/> is set.
    /// </summary>
    public string? Password { get; set; }

    /// <summary>Clears the stored SMTP password.</summary>
    public bool ClearPassword { get; set; }

    /// <summary>From address.</summary>
    public string? FromAddress { get; set; }

    /// <summary>From display name.</summary>
    public string? FromName { get; set; }

    /// <summary>Public base URL for links.</summary>
    public string? BaseUrl { get; set; }

    /// <summary>Security event group toggle.</summary>
    public bool NotifySecurity { get; set; } = true;

    /// <summary>User lifecycle event group toggle.</summary>
    public bool NotifyUsers { get; set; } = true;

    /// <summary>Module / store event group toggle.</summary>
    public bool NotifyModules { get; set; } = true;

    /// <summary>System event group toggle.</summary>
    public bool NotifySystem { get; set; } = true;

    /// <summary>Optional comma-separated extra recipient addresses.</summary>
    public string? ExtraRecipients { get; set; }

    /// <summary>SMTP provider daily relay limit for the rolling 24-hour window (0 = no limit).</summary>
    public int DailyRelayLimit { get; set; } = 500;
}

/// <summary>Result of a test email send.</summary>
public sealed class AdminEmailTestResultDto
{
    /// <summary>When the test was attempted (UTC).</summary>
    public DateTime AttemptedAtUtc { get; set; }

    /// <summary>Whether the test email was accepted by the SMTP server.</summary>
    public bool Success { get; set; }

    /// <summary>Whether the send was refused by the per-administrator rate limit.</summary>
    public bool RateLimited { get; set; }

    /// <summary>Human-readable detail message.</summary>
    public string Message { get; set; } = string.Empty;
}

/// <summary>Last administrator email delivery failure surfaced on the admin pages.</summary>
public sealed class AdminEmailSendErrorDto
{
    /// <summary>When the failure happened (UTC).</summary>
    public DateTime AtUtc { get; set; }

    /// <summary>The event key that failed.</summary>
    public string EventKey { get; set; } = string.Empty;

    /// <summary>The exception type name of the failure.</summary>
    public string ErrorType { get; set; } = string.Empty;
}
