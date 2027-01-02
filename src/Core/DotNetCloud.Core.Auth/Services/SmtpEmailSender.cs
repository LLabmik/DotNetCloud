using DotNetCloud.Core.Auth.Configuration;
using DotNetCloud.Core.Services;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MimeKit;

namespace DotNetCloud.Core.Auth.Services;

/// <summary>
/// Sends transactional emails via SMTP using MailKit.
/// </summary>
/// <remarks>
/// <para>
/// The administrator configured <c>AdminEmail:*</c> settings are the primary SMTP source: when
/// <c>AdminEmail:Host</c> is set, the host, port, security, credentials and From address come
/// from them. Otherwise the legacy <c>Smtp</c> configuration section (<see cref="SmtpOptions"/>)
/// is used and an empty <see cref="SmtpOptions.Host"/> no-ops with a warning.
/// </para>
/// <para>
/// MailKit SMTP pattern borrowed from the Email module's <c>ImapSmtpEmailProvider</c>.
/// </para>
/// </remarks>
public sealed class SmtpEmailSender : ITransactionalEmailSender
{
    private readonly SmtpOptions _options;
    private readonly IAdminEmailRuntimeSettingsProvider? _adminEmailSettings;
    private readonly ILogger<SmtpEmailSender> _logger;
    private readonly IAdminEmailRelayCounter? _relays;

    /// <summary>
    /// Initializes a new instance of <see cref="SmtpEmailSender"/>.
    /// </summary>
    /// <param name="options">Legacy <c>Smtp</c> configuration section.</param>
    /// <param name="logger">Logger.</param>
    /// <param name="adminEmailSettings">
    /// Administrator email settings (preferred source when <c>AdminEmail:Host</c> is set).
    /// </param>
    /// <param name="relays">
    /// Rolling 24-hour relay counter; applied only when the administrator email settings provide
    /// the SMTP server (the same mailbox and quota).
    /// </param>
    public SmtpEmailSender(
        IOptions<SmtpOptions> options,
        ILogger<SmtpEmailSender> logger,
        IAdminEmailRuntimeSettingsProvider? adminEmailSettings = null,
        IAdminEmailRelayCounter? relays = null)
    {
        _options = options.Value;
        _logger = logger;
        _adminEmailSettings = adminEmailSettings;
        _relays = relays;
    }

    /// <inheritdoc/>
    public async Task SendAsync(string toEmail, string toName, string subject, string htmlBody, CancellationToken ct = default)
    {
        var settings = await ResolveSmtpSettingsAsync(ct);
        if (settings is null)
        {
            _logger.LogWarning(
                "SMTP not configured (Smtp:Host is empty and no AdminEmail:Host is set). Skipping email.");
            return;
        }

        IAdminEmailRelayReservation? reservation = null;
        try
        {
            var message = new MimeMessage();
            var from = new MailboxAddress(settings.FromName, settings.FromAddress);
            message.From.Add(from);
            message.ReplyTo.Add(from);
            message.To.Add(new MailboxAddress(toName, toEmail));
            message.Subject = subject;

            var builder = new BodyBuilder { HtmlBody = htmlBody };
            message.Body = builder.ToMessageBody();

            // Transactional mail sent through the administrator email SMTP settings uses the same
            // mailbox and therefore the same daily relay quota (one relay per recipient).
            if (settings.FromAdminSettings && _relays is not null)
            {
                reservation = await _relays.TryReserveAsync(settings.DailyRelayLimit, ct);
                if (reservation is null)
                {
                    _logger.LogWarning(
                        "SMTP daily relay limit ({Limit}) reached; skipping transactional email.",
                        settings.DailyRelayLimit);
                    return;
                }
            }

            using var client = new SmtpClient();

            _logger.LogInformation(
                "SMTP Send: connecting to {Host}:{Port}", settings.Host, settings.Port);
            await client.ConnectAsync(settings.Host, settings.Port,
                settings.Security, ct);

            if (!string.IsNullOrEmpty(settings.Username))
            {
                _logger.LogDebug("SMTP Send: authenticating");
                await client.AuthenticateAsync(settings.Username, settings.Password, ct);
            }

            _logger.LogDebug("SMTP Send: sending");
            await client.SendAsync(message, ct);

            await client.DisconnectAsync(true, ct);

            if (reservation is not null)
            {
                await reservation.CommitAsync(ct);
            }

            _logger.LogInformation("SMTP Send: completed");
        }
        catch (Exception ex)
        {
            if (reservation is not null)
            {
                await reservation.ReleaseAsync().ConfigureAwait(false);
            }

            _logger.LogError(ex, "Failed to send email");
            throw;
        }
    }

    /// <summary>
    /// Resolves the effective SMTP settings: the administrator configured <c>AdminEmail:*</c>
    /// settings when a host is set there, otherwise the legacy <c>Smtp</c> configuration section.
    /// Returns <see langword="null"/> when neither has a host.
    /// </summary>
    /// <param name="ct">Cancellation token.</param>
    public async Task<SmtpResolvedSettings?> ResolveSmtpSettingsAsync(CancellationToken ct = default)
    {
        if (_adminEmailSettings is not null)
        {
            try
            {
                var runtime = await _adminEmailSettings.GetRuntimeAsync(ct);
                if (!string.IsNullOrWhiteSpace(runtime.Host))
                {
                    var fromAddress = string.IsNullOrWhiteSpace(runtime.FromAddress)
                        ? _options.FromEmail
                        : runtime.FromAddress;
                    var fromName = string.IsNullOrWhiteSpace(runtime.FromName)
                        ? _options.FromName
                        : runtime.FromName;
                    return new SmtpResolvedSettings(
                        runtime.Host,
                        runtime.Port,
                        SmtpAdminEmailTransport.MapSecurity(runtime.Security),
                        runtime.Username,
                        runtime.Password,
                        fromAddress,
                        fromName,
                        FromAdminSettings: true,
                        DailyRelayLimit: runtime.DailyRelayLimit);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(
                    ex,
                    "Administrator email settings could not be read; falling back to the Smtp configuration section.");
            }
        }

        if (string.IsNullOrWhiteSpace(_options.Host))
        {
            return null;
        }

        // Honour the legacy Smtp:UseStartTls switch. Port 465 is implicit TLS (SMTPS) where
        // STARTTLS cannot be negotiated; and when UseStartTls is off keep Auto (opportunistic
        // upgrade) rather than dropping encryption completely.
        var security = _options.Port == 465
            ? SecureSocketOptions.SslOnConnect
            : _options.UseStartTls
                ? SecureSocketOptions.StartTls
                : SecureSocketOptions.Auto;
        return new SmtpResolvedSettings(
            _options.Host,
            _options.Port,
            security,
            _options.Username,
            _options.Password,
            _options.FromEmail,
            _options.FromName);
    }
}

/// <summary>Resolved SMTP connection settings used by <see cref="SmtpEmailSender"/>.</summary>
/// <param name="Host">SMTP hostname.</param>
/// <param name="Port">SMTP port.</param>
/// <param name="Security">Connection security mode.</param>
/// <param name="Username">SMTP AUTH username (empty = no AUTH).</param>
/// <param name="Password">SMTP AUTH password.</param>
/// <param name="FromAddress">From address.</param>
/// <param name="FromName">From display name.</param>
/// <param name="FromAdminSettings">Whether these came from the administrator email settings (shared relay quota).</param>
/// <param name="DailyRelayLimit">Daily relay limit for the rolling 24-hour window (0 = no limit).</param>
public sealed record SmtpResolvedSettings(
    string Host,
    int Port,
    SecureSocketOptions Security,
    string Username,
    string Password,
    string FromAddress,
    string FromName,
    bool FromAdminSettings = false,
    int DailyRelayLimit = 0);
