using System.Collections.Concurrent;
using DotNetCloud.Core.Auth.Configuration;
using DotNetCloud.Core.DTOs;
using DotNetCloud.Core.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace DotNetCloud.Core.Auth.Services;

/// <summary>
/// Sends the "Send test email" message to the calling administrator's own address.
/// </summary>
public interface IAdminEmailTestSender
{
    /// <summary>
    /// Sends a test email. Rate-limited to one attempt per minute per administrator.
    /// </summary>
    /// <param name="adminUserId">The calling administrator's user id (rate-limit key).</param>
    /// <param name="emailAddress">The calling administrator's email address.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    Task<AdminEmailTestResultDto> SendTestAsync(Guid adminUserId, string emailAddress, CancellationToken cancellationToken = default);
}

/// <summary>
/// Default <see cref="IAdminEmailTestSender"/> using the SMTP transport and shared template.
/// </summary>
public sealed class AdminEmailTestSender : IAdminEmailTestSender
{
    /// <summary>Minimum interval between test emails for one administrator.</summary>
    public static readonly TimeSpan RateLimitWindow = TimeSpan.FromMinutes(1);

    private readonly IAdminEmailRuntimeSettingsProvider _runtimeSettings;
    private readonly IAdminEmailSettingsProvider _statusProvider;
    private readonly IAdminEmailTransport _transport;
    private readonly AdminEmailTemplateRenderer _renderer;
    private readonly IConfiguration? _configuration;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<AdminEmailTestSender> _logger;
    private readonly IAdminEmailRelayCounter? _relays;
    private readonly ConcurrentDictionary<Guid, DateTimeOffset> _lastAttemptByAdmin = new();

    /// <summary>Initializes a new instance of <see cref="AdminEmailTestSender"/>.</summary>
    public AdminEmailTestSender(
        IAdminEmailRuntimeSettingsProvider runtimeSettings,
        IAdminEmailSettingsProvider statusProvider,
        IAdminEmailTransport transport,
        AdminEmailTemplateRenderer renderer,
        IConfiguration? configuration,
        TimeProvider timeProvider,
        ILogger<AdminEmailTestSender> logger,
        IAdminEmailRelayCounter? relays = null)
    {
        _runtimeSettings = runtimeSettings ?? throw new ArgumentNullException(nameof(runtimeSettings));
        _statusProvider = statusProvider ?? throw new ArgumentNullException(nameof(statusProvider));
        _transport = transport ?? throw new ArgumentNullException(nameof(transport));
        _renderer = renderer ?? throw new ArgumentNullException(nameof(renderer));
        _configuration = configuration;
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _relays = relays;
    }

    /// <inheritdoc />
    public async Task<AdminEmailTestResultDto> SendTestAsync(
        Guid adminUserId,
        string emailAddress,
        CancellationToken cancellationToken = default)
    {
        var now = _timeProvider.GetUtcNow();

        if (_lastAttemptByAdmin.TryGetValue(adminUserId, out var lastAttempt)
            && now - lastAttempt < RateLimitWindow)
        {
            return new AdminEmailTestResultDto
            {
                AttemptedAtUtc = now.UtcDateTime,
                Success = false,
                RateLimited = true,
                Message = "A test email was sent recently. Please wait a minute before trying again.",
            };
        }

        _lastAttemptByAdmin[adminUserId] = now;

        var runtime = await _runtimeSettings.GetRuntimeAsync(cancellationToken);
        if (!runtime.IsConfigured)
        {
            var notConfigured = new AdminEmailTestResultDto
            {
                AttemptedAtUtc = now.UtcDateTime,
                Success = false,
                Message = "SMTP is not configured yet.",
            };
            _statusProvider.RecordTestResult(notConfigured);
            return notConfigured;
        }

        var model = new AdminEmailTemplateModel
        {
            Title = "Test email",
            Summary = "This is a test email from the DotNetCloud administrator email notifications settings.",
            DetailRows =
            [
                new AdminEmailDetailRow("SMTP server", $"{runtime.Host}:{runtime.Port}"),
                new AdminEmailDetailRow("Security", runtime.Security),
                new AdminEmailDetailRow("From", runtime.FromAddress),
            ],
            ActionUrl = "/admin/email-notifications",
            BaseUrl = runtime.EffectiveBaseUrl,
            OrganizationName = AdminEmailTemplateRenderer.ResolveOrganizationName(_configuration),
            OccurredAtUtc = now.UtcDateTime,
        };

        AdminEmailTestResultDto result;
        IAdminEmailRelayReservation? reservation = null;
        if (_relays is not null)
        {
            reservation = await _relays.TryReserveAsync(runtime.DailyRelayLimit, cancellationToken);
            if (reservation is null)
            {
                var usage = await _relays.GetUsageAsync(runtime.DailyRelayLimit, cancellationToken);
                var nextFree = usage.NextFreeAt is { } next
                    ? next.UtcDateTime.ToString("yyyy-MM-dd HH:mm 'UTC'", System.Globalization.CultureInfo.InvariantCulture)
                    : "later";
                var limited = new AdminEmailTestResultDto
                {
                    AttemptedAtUtc = now.UtcDateTime,
                    Success = false,
                    Message = $"The daily SMTP relay limit ({runtime.DailyRelayLimit}) is reached for the last 24 hours. The next relay is available at {nextFree}.",
                };
                _statusProvider.RecordTestResult(limited);
                return limited;
            }
        }

        try
        {
            await _transport.SendAsync(
                runtime,
                emailAddress,
                string.Empty,
                _renderer.RenderSubject(model),
                _renderer.RenderHtml(model),
                cancellationToken);

            if (reservation is not null)
            {
                await reservation.CommitAsync(cancellationToken);
            }

            result = new AdminEmailTestResultDto
            {
                AttemptedAtUtc = now.UtcDateTime,
                Success = true,
                Message = "Test email accepted by the SMTP server.",
            };
        }
        catch (OperationCanceledException)
        {
            // The send was aborted (request cancelled): free the reserved relay so a relay that
            // never sent anything does not count against the daily quota.
            if (reservation is not null)
            {
                await reservation.ReleaseAsync().ConfigureAwait(false);
            }

            throw;
        }
        catch (Exception ex)
        {
            if (reservation is not null)
            {
                await reservation.ReleaseAsync().ConfigureAwait(false);
            }

            _logger.LogWarning(
                ex,
                "Test administrator email failed ({ErrorType}).",
                ex.GetType().Name);

            var detail = ex.Message.Length > 200 ? ex.Message[..200] : ex.Message;
            result = new AdminEmailTestResultDto
            {
                AttemptedAtUtc = now.UtcDateTime,
                Success = false,
                Message = ex is TimeoutException
                    ? detail
                    : $"SMTP error ({ex.GetType().Name}): {detail}",
            };
        }

        _statusProvider.RecordTestResult(result);
        return result;
    }
}
