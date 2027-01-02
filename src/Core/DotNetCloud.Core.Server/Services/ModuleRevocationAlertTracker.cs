using DotNetCloud.Core.DTOs;
using DotNetCloud.Core.Services;

namespace DotNetCloud.Core.Server.Services;

/// <summary>
/// Watches the store revocation warnings returned on the admin store page and raises one
/// <c>module.revocation_warning</c> administrator email per new withdrawn/unlisted module version.
/// </summary>
/// <remarks>
/// The warnings are only computed on demand (when the store page loads), so the tracker
/// remembers each notified signature (<c>module|version|severity</c>) for a day; repeated page
/// loads do not re-email and a restart re-checks the live catalogue on the next visit.
/// </remarks>
public sealed class ModuleRevocationAlertTracker
{
    /// <summary>How long a warning signature is remembered before it can notify again.</summary>
    public static readonly TimeSpan RepeatWindow = TimeSpan.FromHours(24);

    private readonly IAdminEmailDispatcher _dispatcher;
    private readonly TimeProvider _timeProvider;
    private readonly object _gate = new();
    private readonly Dictionary<string, DateTimeOffset> _notified = new(StringComparer.Ordinal);

    /// <summary>Initializes a new instance of <see cref="ModuleRevocationAlertTracker"/>.</summary>
    /// <param name="dispatcher">Dispatcher that queues the administrator email event.</param>
    /// <param name="timeProvider">Clock.</param>
    public ModuleRevocationAlertTracker(IAdminEmailDispatcher dispatcher, TimeProvider timeProvider)
    {
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
    }

    /// <summary>Number of warning signatures currently remembered (exposed for tests).</summary>
    internal int TrackedSignatureCount
    {
        get
        {
            lock (_gate)
            {
                return _notified.Count;
            }
        }
    }

    /// <summary>
    /// Records the warnings the store reported and queues one email for warnings not already
    /// notified in the last <see cref="RepeatWindow"/>.
    /// </summary>
    /// <param name="warnings">The revocation warnings returned by the module store.</param>
    public void Observe(IReadOnlyList<ModuleRevocationWarningDto> warnings)
    {
        if (warnings.Count == 0)
        {
            return;
        }

        var now = _timeProvider.GetUtcNow();
        var fresh = new List<ModuleRevocationWarningDto>();

        lock (_gate)
        {
            // Drop signatures whose repeat window has passed so the map cannot grow forever.
            var cutoff = now - RepeatWindow;
            foreach (var expired in _notified
                         .Where(pair => pair.Value <= cutoff)
                         .Select(pair => pair.Key)
                         .ToList())
            {
                _notified.Remove(expired);
            }

            foreach (var warning in warnings)
            {
                var signature = $"{warning.ModuleId}|{warning.InstalledVersion}|{warning.Severity}";
                if (_notified.TryGetValue(signature, out var lastAt) && now - lastAt < RepeatWindow)
                {
                    continue;
                }

                _notified[signature] = now;
                fresh.Add(warning);
            }
        }

        if (fresh.Count == 0)
        {
            return;
        }

        var rows = fresh
            .Take(10)
            .Select(warning => new AdminEmailDetailRow(
                warning.ModuleId,
                $"{warning.InstalledVersion} — {warning.Severity}"
                + (string.IsNullOrWhiteSpace(warning.Reason) ? string.Empty : $": {warning.Reason}")
                + (warning.AvailableVersion is null ? string.Empty : $" (upgrade to {warning.AvailableVersion})")))
            .ToList();

        if (fresh.Count > rows.Count)
        {
            rows.Add(new AdminEmailDetailRow("More", $"{fresh.Count - rows.Count} more warning(s) on /admin/store"));
        }

        _ = _dispatcher.EnqueueAsync(new AdminEmailEvent
        {
            EventKey = AdminEmailEventKeys.ModuleRevocationWarning,
            Group = AdminEmailGroup.Modules,
            Title = fresh.Count == 1 ? "Module revocation warning" : "Module revocation warnings",
            Summary = $"{fresh.Count} installed module version(s) have a revocation warning from the module store.",
            DetailRows = rows,
            ActionUrl = "/admin/store",
        });
    }
}
