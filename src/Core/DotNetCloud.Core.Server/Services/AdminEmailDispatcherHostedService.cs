using DotNetCloud.Core.Auth.Services;
using DotNetCloud.Core.Authorization;
using DotNetCloud.Core.Capabilities;
using DotNetCloud.Core.DTOs;
using DotNetCloud.Core.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace DotNetCloud.Core.Server.Services;

/// <summary>
/// Delivers queued administrator notification emails: applies the master switch, group toggles,
/// dedupe window and flood cap, resolves recipients, renders the shared template and retries
/// failed sends on due times (5 s / 30 s / 2 min) without blocking other queued events.
/// </summary>
internal sealed class AdminEmailDispatcherHostedService : BackgroundService
{
    /// <summary>Name reported to <see cref="IBackgroundServiceTracker"/>.</summary>
    internal const string ServiceName = "Admin Email Dispatcher";

    /// <summary>Fixed dedupe window for bursty events, per event key.</summary>
    internal static readonly TimeSpan DedupeWindow = TimeSpan.FromMinutes(15);

    /// <summary>Maximum emails per event key per hour before extras collapse into one summary mail.</summary>
    internal const int FloodCapPerHour = 10;

    /// <summary>Length of the flood-cap window.</summary>
    internal static readonly TimeSpan FloodWindow = TimeSpan.FromHours(1);

    /// <summary>Delay before each retry after a failed attempt.</summary>
    internal static readonly TimeSpan[] RetryDelays =
    [
        TimeSpan.FromSeconds(5),
        TimeSpan.FromSeconds(30),
        TimeSpan.FromMinutes(2),
    ];

    private readonly AdminEmailDispatcher _dispatcher;
    private readonly IAdminEmailRuntimeSettingsProvider _runtimeSettings;
    private readonly IAdminEmailSettingsProvider _statusProvider;
    private readonly IAdminEmailRecipientResolver _recipients;
    private readonly IAdminEmailTransport _transport;
    private readonly AdminEmailTemplateRenderer _renderer;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IBackgroundServiceTracker _tracker;
    private readonly TimeProvider _timeProvider;
    private readonly IConfiguration? _configuration;
    private readonly ILogger<AdminEmailDispatcherHostedService> _logger;
    private readonly IAdminEmailRelayCounter? _relays;

    private readonly Dictionary<string, DateTimeOffset> _lastBurstSend = new(StringComparer.Ordinal);
    private readonly Dictionary<string, FloodWindowState> _floodWindows = new(StringComparer.Ordinal);
    private readonly List<PendingDelivery> _deliveries = [];
    private bool _relayLimitLogged;

    /// <summary>Initializes a new instance of <see cref="AdminEmailDispatcherHostedService"/>.</summary>
    public AdminEmailDispatcherHostedService(
        AdminEmailDispatcher dispatcher,
        IAdminEmailRuntimeSettingsProvider runtimeSettings,
        IAdminEmailSettingsProvider statusProvider,
        IAdminEmailRecipientResolver recipients,
        IAdminEmailTransport transport,
        AdminEmailTemplateRenderer renderer,
        IServiceScopeFactory scopeFactory,
        IBackgroundServiceTracker tracker,
        TimeProvider timeProvider,
        IConfiguration? configuration,
        ILogger<AdminEmailDispatcherHostedService> logger,
        IAdminEmailRelayCounter? relays = null)
    {
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _runtimeSettings = runtimeSettings ?? throw new ArgumentNullException(nameof(runtimeSettings));
        _statusProvider = statusProvider ?? throw new ArgumentNullException(nameof(statusProvider));
        _recipients = recipients ?? throw new ArgumentNullException(nameof(recipients));
        _transport = transport ?? throw new ArgumentNullException(nameof(transport));
        _renderer = renderer ?? throw new ArgumentNullException(nameof(renderer));
        _scopeFactory = scopeFactory ?? throw new ArgumentNullException(nameof(scopeFactory));
        _tracker = tracker ?? throw new ArgumentNullException(nameof(tracker));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _configuration = configuration;
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _relays = relays;
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("AdminEmailDispatcherHostedService started.");

        Task<bool>? pendingRead = null;
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    pendingRead ??= _dispatcher.Reader.WaitToReadAsync(stoppingToken).AsTask();

                    var now = _timeProvider.GetUtcNow();
                    var nextDue = GetNextDueTime();

                    if (nextDue is null)
                    {
                        if (!await pendingRead.ConfigureAwait(false))
                        {
                            break;
                        }

                        pendingRead = null;
                    }
                    else if (nextDue > now)
                    {
                        using var delayCts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                        var delayTask = Task.Delay(nextDue.Value - now, _timeProvider, delayCts.Token);
                        var completed = await Task.WhenAny(pendingRead, delayTask).ConfigureAwait(false);

                        // A new event woke us early: drop the wait timer so it does not linger
                        // until its due time (up to 24 hours for a deferred delivery).
                        delayCts.Cancel();

                        if (completed == pendingRead)
                        {
                            if (!await pendingRead.ConfigureAwait(false))
                            {
                                break;
                            }

                            pendingRead = null;
                        }
                    }

                    while (_dispatcher.Reader.TryRead(out var adminEvent))
                    {
                        await HandleNewEventAsync(adminEvent, stoppingToken).ConfigureAwait(false);
                    }

                    await ProcessDueDeliveriesAsync(stoppingToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Administrator email dispatcher loop error.");
                    try
                    {
                        await Task.Delay(TimeSpan.FromSeconds(1), _timeProvider, stoppingToken).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                }
            }
        }
        finally
        {
            _logger.LogInformation("AdminEmailDispatcherHostedService stopped.");
        }
    }

    private DateTimeOffset? GetNextDueTime()
    {
        DateTimeOffset? next = null;
        foreach (var delivery in _deliveries)
        {
            if (next is null || delivery.NextAttemptAt < next.Value)
            {
                next = delivery.NextAttemptAt;
            }
        }

        return next;
    }

    /// <summary>
    /// Applies the gates (master switch, group toggle, configured, dedupe, flood cap) and queues
    /// the event for immediate delivery when accepted.
    /// </summary>
    private async Task HandleNewEventAsync(AdminEmailEvent adminEvent, CancellationToken cancellationToken)
    {
        var now = _timeProvider.GetUtcNow();
        if (adminEvent.OccurredAtUtc == default)
        {
            adminEvent = adminEvent with { OccurredAtUtc = now.UtcDateTime };
        }

        var runtime = await _runtimeSettings.GetRuntimeAsync(cancellationToken).ConfigureAwait(false);

        if (!runtime.Enabled)
        {
            _logger.LogDebug("Administrator email skipped for {EventKey}: master switch is off.", adminEvent.EventKey);
            return;
        }

        if (!runtime.IsGroupEnabled(adminEvent.Group))
        {
            _logger.LogDebug("Administrator email skipped for {EventKey}: group toggle is off.", adminEvent.EventKey);
            return;
        }

        if (!runtime.IsConfigured)
        {
            _logger.LogDebug("Administrator email skipped for {EventKey}: SMTP is not configured.", adminEvent.EventKey);
            return;
        }

        var flood = GetOrCreateFloodWindow(adminEvent.EventKey, now);
        if (flood.Sent >= FloodCapPerHour)
        {
            flood.PendingExtras++;
            if (!flood.SummaryScheduled)
            {
                flood.SummaryScheduled = true;
                var dueAt = flood.Start + FloodWindow;
                if (dueAt <= now)
                {
                    dueAt = now;
                }

                QueueSummary(adminEvent, flood, dueAt);
            }

            return;
        }

        if (adminEvent.IsBursty
            && _lastBurstSend.TryGetValue(adminEvent.EventKey, out var lastSent)
            && now - lastSent < DedupeWindow)
        {
            _logger.LogDebug("Administrator email skipped for {EventKey}: dedupe window active.", adminEvent.EventKey);
            return;
        }

        if (adminEvent.IsBursty)
        {
            _lastBurstSend[adminEvent.EventKey] = now;
        }

        flood.Sent++;
        _deliveries.Add(new PendingDelivery
        {
            Event = adminEvent,
            NextAttemptAt = now,
        });
    }

    private FloodWindowState GetOrCreateFloodWindow(string eventKey, DateTimeOffset now)
    {
        if (!_floodWindows.TryGetValue(eventKey, out var window) || now >= window.Start + FloodWindow)
        {
            window = new FloodWindowState { Start = now };
            _floodWindows[eventKey] = window;
        }

        return window;
    }

    private void QueueSummary(AdminEmailEvent adminEvent, FloodWindowState window, DateTimeOffset dueAt)
    {
        _deliveries.Add(new PendingDelivery
        {
            Event = adminEvent,
            NextAttemptAt = dueAt,
            IsSummary = true,
            SummaryWindow = window,
        });
    }

    private async Task ProcessDueDeliveriesAsync(CancellationToken cancellationToken)
    {
        var now = _timeProvider.GetUtcNow();
        if (_deliveries.Count == 0)
        {
            return;
        }

        var due = _deliveries
            .Where(d => d.NextAttemptAt <= now)
            .OrderBy(d => d.NextAttemptAt)
            .ToList();

        foreach (var delivery in due)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return;
            }

            await AttemptDeliveryAsync(delivery, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task AttemptDeliveryAsync(PendingDelivery delivery, CancellationToken cancellationToken)
    {
        if (delivery.IsSummary)
        {
            await AttemptSummaryDeliveryAsync(delivery, cancellationToken).ConfigureAwait(false);
            return;
        }

        await AttemptSingleEventDeliveryAsync(delivery, cancellationToken).ConfigureAwait(false);
    }

    private async Task AttemptSummaryDeliveryAsync(PendingDelivery delivery, CancellationToken cancellationToken)
    {
        var window = delivery.SummaryWindow;
        var extras = window?.PendingExtras ?? 0;
        if (window is not null)
        {
            window.PendingExtras = 0;
            window.SummaryScheduled = false;
        }

        if (extras == 0)
        {
            _deliveries.Remove(delivery);
            return;
        }

        var summaryEvent = delivery.Event with
        {
            Title = $"{delivery.Event.Title} — additional occurrences",
            Summary = $"{extras} more occurrence{(extras == 1 ? string.Empty : "s")} of \"{delivery.Event.Title}\" in the last hour. Further occurrences are grouped into a single summary email.",
            ActionUrl = delivery.Event.ActionUrl,
        };

        var summaryDelivery = new PendingDelivery
        {
            Event = summaryEvent,
            NextAttemptAt = _timeProvider.GetUtcNow(),
        };

        _deliveries.Remove(delivery);
        _deliveries.Add(summaryDelivery);
        await AttemptSingleEventDeliveryAsync(summaryDelivery, cancellationToken).ConfigureAwait(false);
    }

    private async Task AttemptSingleEventDeliveryAsync(PendingDelivery delivery, CancellationToken cancellationToken)
    {
        var now = _timeProvider.GetUtcNow();

        var runtime = await _runtimeSettings.GetRuntimeAsync(cancellationToken).ConfigureAwait(false);
        if (!runtime.Enabled || !runtime.IsConfigured || !runtime.IsGroupEnabled(delivery.Event.Group))
        {
            // The feature (or this event group) was switched off, or SMTP was unconfigured, while
            // the delivery was waiting; drop it silently rather than failing.
            _deliveries.Remove(delivery);
            return;
        }

        delivery.Remaining ??= (await _recipients.ResolveAsync(cancellationToken).ConfigureAwait(false))
            .ToList();

        if (delivery.Remaining.Count == 0)
        {
            _logger.LogDebug(
                "Administrator email for {EventKey} has no recipients; skipping.",
                delivery.Event.EventKey);
            _deliveries.Remove(delivery);
            return;
        }

        var model = new AdminEmailTemplateModel
        {
            Title = delivery.Event.Title,
            Summary = delivery.Event.Summary,
            DetailRows = delivery.Event.DetailRows,
            ActionUrl = delivery.Event.ActionUrl,
            BaseUrl = runtime.EffectiveBaseUrl,
            OrganizationName = AdminEmailTemplateRenderer.ResolveOrganizationName(_configuration),
            OccurredAtUtc = delivery.Event.OccurredAtUtc,
        };
        var subject = _renderer.RenderSubject(model);
        var html = _renderer.RenderHtml(model);

        var failed = new List<AdminEmailRecipient>();
        var deferred = new List<AdminEmailRecipient>();
        Exception? lastException = null;
        var sentCount = 0;

        var recipients = delivery.Remaining;
        for (var i = 0; i < recipients.Count; i++)
        {
            var recipient = recipients[i];

            // Every recipient is one SMTP relay. Reserve a slot in the rolling 24-hour window
            // before sending; a full window defers the rest of the recipients until one frees up.
            IAdminEmailRelayReservation? reservation = null;
            if (_relays is not null)
            {
                reservation = await _relays.TryReserveAsync(runtime.DailyRelayLimit, cancellationToken)
                    .ConfigureAwait(false);
                if (reservation is null)
                {
                    deferred.AddRange(recipients.Skip(i));
                    break;
                }
            }

            try
            {
                await _transport.SendAsync(
                    runtime,
                    recipient.Email,
                    string.Empty,
                    subject,
                    html,
                    cancellationToken).ConfigureAwait(false);
                sentCount++;
                _relayLimitLogged = false;
                if (reservation is not null)
                {
                    await reservation.CommitAsync(cancellationToken).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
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

                lastException = ex;
                failed.Add(recipient);
            }
        }

        if (deferred.Count > 0)
        {
            // Daily relay limit reached: keep the unsent (and retry-pending) recipients queued and
            // wake up when the oldest relay leaves the window. This is not a failure: no retry
            // attempt is consumed and no error is recorded.
            var pending = new List<AdminEmailRecipient>(failed);
            pending.AddRange(deferred);
            delivery.Remaining = pending;

            var usage = _relays is null
                ? null
                : await _relays.GetUsageAsync(runtime.DailyRelayLimit, cancellationToken).ConfigureAwait(false);
            delivery.NextAttemptAt = usage?.NextFreeAt ?? _timeProvider.GetUtcNow() + TimeSpan.FromMinutes(5);

            if (!_relayLimitLogged)
            {
                _relayLimitLogged = true;
                _logger.LogWarning(
                    "Administrator email for {EventKey} was deferred: the daily relay limit ({Limit}) is reached; next relay at {NextFreeAt}.",
                    delivery.Event.EventKey,
                    runtime.DailyRelayLimit,
                    delivery.NextAttemptAt);
            }

            return;
        }

        if (failed.Count == 0)
        {
            _tracker.RecordRun(
                ServiceName,
                now,
                _timeProvider.GetUtcNow() - now,
                success: true,
                $"{delivery.Event.EventKey}: sent {sentCount} email(s)");
            _deliveries.Remove(delivery);
            return;
        }

        delivery.Remaining = failed;
        delivery.FailedAttempts++;

        if (delivery.FailedAttempts > RetryDelays.Length)
        {
            await HandleFinalFailureAsync(delivery, lastException, now, cancellationToken).ConfigureAwait(false);
            _deliveries.Remove(delivery);
            return;
        }

        var delay = RetryDelays[delivery.FailedAttempts - 1];
        delivery.NextAttemptAt = now + delay;
        _logger.LogWarning(
            "Administrator email for {EventKey} failed for {Count} recipient(s) ({ErrorType}); retrying in {Delay}.",
            delivery.Event.EventKey,
            failed.Count,
            lastException?.GetType().Name ?? "Unknown",
            delay);
    }

    private async Task HandleFinalFailureAsync(
        PendingDelivery delivery,
        Exception? exception,
        DateTimeOffset attemptStartedAt,
        CancellationToken cancellationToken)
    {
        var eventKey = delivery.Event.EventKey;
        var errorType = exception?.GetType().Name ?? "Unknown";

        // Never log addresses or bodies: the event key and the exception type are enough.
        _logger.LogError(
            exception,
            "Administrator email delivery failed permanently for {EventKey} ({ErrorType}).",
            eventKey,
            errorType);

        _statusProvider.RecordSendError(eventKey, errorType);
        _tracker.RecordRun(
            ServiceName,
            _timeProvider.GetUtcNow(),
            _timeProvider.GetUtcNow() - attemptStartedAt,
            success: false,
            $"{eventKey}: {errorType}");

        try
        {
            using var scope = _scopeFactory.CreateScope();

            var audit = scope.ServiceProvider.GetService<IAuditLogger>();
            if (audit is not null)
            {
                await audit.LogAsync(new AuditEntry
                {
                    Caller = CallerContext.CreateSystemContext(),
                    ModuleId = "dotnetcloud.core",
                    Action = AuditAction.Create,
                    EntityType = "AdminEmail",
                    EntityId = Guid.CreateVersion7(),
                    Description = $"admin-email-failed:{eventKey}:{errorType}",
                }, cancellationToken).ConfigureAwait(false);
            }

            var notifications = scope.ServiceProvider.GetService<INotificationService>();
            var adminIds = (delivery.Remaining ?? [])
                .Where(r => r.UserId.HasValue)
                .Select(r => r.UserId!.Value)
                .Distinct()
                .ToList();

            if (notifications is not null && adminIds.Count > 0)
            {
                // In-app only: a failing mail path must not be able to trigger more email.
                await notifications.SendToManyAsync(
                    adminIds,
                    new NotificationDto
                    {
                        Id = Guid.CreateVersion7(),
                        UserId = Guid.Empty,
                        SourceModuleId = "dotnetcloud.core",
                        Type = NotificationType.SystemAlert,
                        Title = "Administrator email delivery failed",
                        Message = $"An administrator notification email could not be sent ({eventKey}).",
                        Priority = NotificationPriority.High,
                        ActionUrl = "/admin/email-notifications",
                        CreatedAtUtc = _timeProvider.GetUtcNow().UtcDateTime,
                    },
                    cancellationToken).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The database may be down (that is often why mail failed); never let the failure
            // handler break the dispatcher loop.
            _logger.LogWarning(
                ex,
                "Failed to record the administrator email failure side effects for {EventKey}.",
                eventKey);
        }
    }

    private sealed class FloodWindowState
    {
        public DateTimeOffset Start { get; init; }

        public int Sent { get; set; }

        public int PendingExtras { get; set; }

        public bool SummaryScheduled { get; set; }
    }

    private sealed class PendingDelivery
    {
        public required AdminEmailEvent Event { get; init; }

        public List<AdminEmailRecipient>? Remaining { get; set; }

        public int FailedAttempts { get; set; }

        public DateTimeOffset NextAttemptAt { get; set; }

        public bool IsSummary { get; init; }

        public FloodWindowState? SummaryWindow { get; init; }
    }
}
