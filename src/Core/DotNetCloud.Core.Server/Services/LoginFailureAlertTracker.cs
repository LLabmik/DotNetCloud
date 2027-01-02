using DotNetCloud.Core.DTOs;
using DotNetCloud.Core.Services;

namespace DotNetCloud.Core.Server.Services;

/// <summary>
/// Watches failed sign-in attempts and raises one <c>security.login_failures</c> administrator
/// email when attempts cross a threshold in a short window (brute-force / credential-stuffing
/// signal).
/// </summary>
/// <remarks>
/// Failures are counted in a rolling window. When the threshold is crossed the tracker enqueues
/// one bursty event (the dispatcher's 15-minute dedupe window then prevents spam) and resets the
/// count, so a sustained attack produces at most one alert per window.
/// </remarks>
public sealed class LoginFailureAlertTracker
{
    /// <summary>Number of failed sign-in attempts within <see cref="FailureWindow"/> that triggers an alert.</summary>
    public const int FailureThreshold = 5;

    /// <summary>Rolling window used to count failures.</summary>
    public static readonly TimeSpan FailureWindow = TimeSpan.FromMinutes(15);

    private readonly IAdminEmailDispatcher _dispatcher;
    private readonly TimeProvider _timeProvider;
    private readonly object _gate = new();
    private readonly Queue<DateTimeOffset> _failures = new();
    private DateTimeOffset _lastAlertAt = DateTimeOffset.MinValue;

    /// <summary>Initializes a new instance of <see cref="LoginFailureAlertTracker"/>.</summary>
    /// <param name="dispatcher">Dispatcher that queues the administrator email event.</param>
    /// <param name="timeProvider">Clock.</param>
    public LoginFailureAlertTracker(IAdminEmailDispatcher dispatcher, TimeProvider timeProvider)
    {
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
    }

    /// <summary>
    /// Records one failed sign-in attempt. When the threshold is crossed within the window an
    /// alert event is queued (non-blocking).
    /// </summary>
    /// <param name="username">The attempted username (may be null or attacker-supplied).</param>
    public void RecordFailure(string? username)
    {
        var now = _timeProvider.GetUtcNow();
        int count;

        lock (_gate)
        {
            var cutoff = now - FailureWindow;
            while (_failures.Count > 0 && _failures.Peek() <= cutoff)
            {
                _failures.Dequeue();
            }

            _failures.Enqueue(now);

            if (_failures.Count < FailureThreshold || now - _lastAlertAt < FailureWindow)
            {
                return;
            }

            count = _failures.Count;
            _failures.Clear();
            _lastAlertAt = now;
        }

        // Attacker-supplied usernames are untrusted: truncate, and the template HTML-encodes it.
        var trimmed = username?.Trim() ?? string.Empty;
        var safeAttempt = trimmed.Length == 0
            ? "(not supplied)"
            : trimmed.Length > 64 ? trimmed[..64] + "…" : trimmed;

        _ = _dispatcher.EnqueueAsync(new AdminEmailEvent
        {
            EventKey = AdminEmailEventKeys.LoginFailures,
            Group = AdminEmailGroup.Security,
            Title = "Repeated failed sign-in attempts",
            Summary = $"{count} failed sign-in attempts were recorded in the last {FailureWindow.TotalMinutes:F0} minutes.",
            DetailRows =
            [
                new AdminEmailDetailRow("Failed attempts", count.ToString(System.Globalization.CultureInfo.InvariantCulture)),
                new AdminEmailDetailRow("Window", $"{FailureWindow.TotalMinutes:F0} minutes"),
                new AdminEmailDetailRow("Last attempted username", safeAttempt),
            ],
            ActionUrl = "/admin/health",
            IsBursty = true,
        });
    }
}
