using DotNetCloud.Core.DTOs;

namespace DotNetCloud.Core.Auth.Configuration;

/// <summary>
/// Internal runtime view of the administrator email notification settings, including the
/// decrypted SMTP password. Never serialized to clients and never logged.
/// </summary>
public sealed class AdminEmailRuntimeSettings
{
    /// <summary>Master switch.</summary>
    public bool Enabled { get; init; }

    /// <summary>SMTP hostname.</summary>
    public string Host { get; init; } = string.Empty;

    /// <summary>SMTP port.</summary>
    public int Port { get; init; } = 587;

    /// <summary>SMTP security mode (<c>StartTls</c>, <c>SslOnConnect</c> or <c>None</c>).</summary>
    public string Security { get; init; } = "StartTls";

    /// <summary>SMTP authentication username (empty = no SMTP AUTH).</summary>
    public string Username { get; init; } = string.Empty;

    /// <summary>Decrypted SMTP password; empty when unset or undecryptable.</summary>
    public string Password { get; init; } = string.Empty;

    /// <summary>Whether a usable SMTP password is stored.</summary>
    public bool HasPassword { get; init; }

    /// <summary>From address.</summary>
    public string FromAddress { get; init; } = string.Empty;

    /// <summary>From display name.</summary>
    public string FromName { get; init; } = "DotNetCloud";

    /// <summary>Stored <c>AdminEmail:BaseUrl</c> value (may be empty).</summary>
    public string BaseUrl { get; init; } = string.Empty;

    /// <summary>Effective base URL: stored value, then <c>SmtpOptions.BaseUrl</c>, then empty.</summary>
    public string EffectiveBaseUrl { get; init; } = string.Empty;

    /// <summary>Security event group toggle.</summary>
    public bool NotifySecurity { get; init; } = true;

    /// <summary>User lifecycle event group toggle.</summary>
    public bool NotifyUsers { get; init; } = true;

    /// <summary>Module / store event group toggle.</summary>
    public bool NotifyModules { get; init; } = true;

    /// <summary>System event group toggle.</summary>
    public bool NotifySystem { get; init; } = true;

    /// <summary>Optional extra recipient addresses (validated, trimmed, de-duplicated).</summary>
    public IReadOnlyList<string> ExtraRecipients { get; init; } = [];

    /// <summary>
    /// SMTP provider daily relay limit for the rolling 24-hour window (0 = no limit). Every
    /// recipient counts as one relay.
    /// </summary>
    public int DailyRelayLimit { get; init; } = 500;

    /// <summary>Whether SMTP is ready to send.</summary>
    public bool IsConfigured { get; init; }

    /// <summary>Whether the master switch and the group toggle of the given group are both on.</summary>
    /// <param name="group">The event group.</param>
    public bool IsGroupEnabled(AdminEmailGroup group) => group switch
    {
        AdminEmailGroup.Users => NotifyUsers,
        AdminEmailGroup.Security => NotifySecurity,
        AdminEmailGroup.Modules => NotifyModules,
        AdminEmailGroup.System => NotifySystem,
        _ => false,
    };

    /// <inheritdoc />
    public override string ToString() =>
        $"AdminEmailRuntimeSettings {{ Enabled = {Enabled}, Host = {Host}:{Port}, Security = {Security}, " +
        $"Username = {Username}, HasPassword = {HasPassword}, FromAddress = {FromAddress}, IsConfigured = {IsConfigured} }}";
}
