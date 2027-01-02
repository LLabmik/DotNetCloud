using DotNetCloud.Core.DTOs;

namespace DotNetCloud.Core.Services;

/// <summary>
/// Queues administrator notification emails for delivery.
/// </summary>
/// <remarks>
/// <see cref="EnqueueAsync"/> is non-blocking and never throws into the caller: a full queue
/// drops the newest message with a warning.
/// </remarks>
public interface IAdminEmailDispatcher
{
    /// <summary>Queues an administrator notification email.</summary>
    /// <param name="adminEvent">The event to deliver.</param>
    /// <param name="cancellationToken">Cancellation token (does not cancel the enqueue).</param>
    Task EnqueueAsync(AdminEmailEvent adminEvent, CancellationToken cancellationToken = default);
}

/// <summary>
/// Counts administrator email recipients in the rolling 24-hour SMTP provider window
/// (for example 500 relays per day per mailbox; unused relays do not carry over).
/// </summary>
/// <remarks>
/// Every recipient is one relay — the dispatcher sends one message per recipient, so CC/BCC
/// accounting matches the provider rule. A relay is reserved before sending and only counted
/// when the SMTP server accepts the message (a failed send releases its reservation).
/// </remarks>
public interface IAdminEmailRelayCounter
{
    /// <summary>Gets the current relay usage snapshot for the rolling 24-hour window.</summary>
    /// <param name="dailyLimit">The daily relay limit used to report when a relay is free; <c>0</c> or less means no limit.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    Task<AdminEmailRelayUsage> GetUsageAsync(int dailyLimit, CancellationToken cancellationToken = default);

    /// <summary>
    /// Reserves one relay in the rolling 24-hour window.
    /// </summary>
    /// <param name="dailyLimit">The daily relay limit; <c>0</c> or less means no limit.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>
    /// A reservation to commit after a successful send (or release after a failure), or
    /// <see langword="null"/> when the window is full for the given limit.
    /// </returns>
    Task<IAdminEmailRelayReservation?> TryReserveAsync(int dailyLimit, CancellationToken cancellationToken = default);
}

/// <summary>A snapshot of the rolling 24-hour SMTP relay usage.</summary>
/// <param name="UsedLast24Hours">Relays reserved or sent in the current window.</param>
/// <param name="NextFreeAt">
/// When the oldest relay leaves the window (the next free relay), or <see langword="null"/> when a
/// relay is free now.
/// </param>
public sealed record AdminEmailRelayUsage(int UsedLast24Hours, DateTimeOffset? NextFreeAt);

/// <summary>
/// A relay slot reserved by <see cref="IAdminEmailRelayCounter.TryReserveAsync"/>.
/// </summary>
public interface IAdminEmailRelayReservation
{
    /// <summary>When the relay was reserved.</summary>
    DateTimeOffset ReservedAt { get; }

    /// <summary>Keeps the relay (the SMTP server accepted the message) and persists the usage.</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    Task CommitAsync(CancellationToken cancellationToken = default);

    /// <summary>Frees the relay after a failed send (never reached the SMTP server).</summary>
    /// <param name="cancellationToken">
    /// Cancellation token; callers pass <see cref="CancellationToken.None"/> when the send itself was
    /// cancelled so the slot is always freed.
    /// </param>
    Task ReleaseAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Resolves administrator email recipients: active users in the Administrator role with a
/// non-empty email address, plus the configured extra mailboxes.
/// </summary>
public interface IAdminEmailRecipientResolver
{
    /// <summary>
    /// Resolves the deduped recipient list. Falls back to the last successfully resolved list
    /// when the database cannot be read.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    Task<IReadOnlyList<AdminEmailRecipient>> ResolveAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// Reads, validates and saves the administrator email notification settings
/// (<c>AdminEmail:*</c> system settings in the <c>dotnetcloud.core</c> module).
/// </summary>
public interface IAdminEmailSettingsProvider
{
    /// <summary>Gets the effective settings (never includes the SMTP password).</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    Task<AdminEmailSettingsDto> GetSettingsAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Validates and stores the settings in one transaction, encrypting the SMTP password.
    /// </summary>
    /// <param name="dto">The submitted settings.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The keys whose stored value changed (for the audit trail).</returns>
    Task<IReadOnlyList<string>> SaveAsync(AdminEmailSettingsUpdateDto dto, CancellationToken cancellationToken = default);

    /// <summary>
    /// Resolves the effective public base URL for email links: <c>AdminEmail:BaseUrl</c>, then
    /// <c>SmtpOptions.BaseUrl</c>, then an empty string.
    /// </summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    Task<string> GetEffectiveBaseUrlAsync(CancellationToken cancellationToken = default);

    /// <summary>Drops the cached settings so the next read loads from the database.</summary>
    void Invalidate();

    /// <summary>The last settings snapshot loaded or saved in this process (no database read).</summary>
    AdminEmailSettingsDto? LastKnown { get; }

    /// <summary>The last test email result (in-memory; resets on restart).</summary>
    AdminEmailTestResultDto? LastTest { get; }

    /// <summary>The last delivery failure (in-memory; resets on restart).</summary>
    AdminEmailSendErrorDto? LastSendError { get; }

    /// <summary>Records the result of a test email send.</summary>
    /// <param name="result">The test result.</param>
    void RecordTestResult(AdminEmailTestResultDto result);

    /// <summary>Records a delivery failure for the admin page pill and the system page.</summary>
    /// <param name="eventKey">The event key that failed.</param>
    /// <param name="errorType">The exception type name of the failure.</param>
    void RecordSendError(string eventKey, string errorType);
}
