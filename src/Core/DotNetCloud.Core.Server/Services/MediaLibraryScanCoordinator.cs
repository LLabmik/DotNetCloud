using System.Collections.Concurrent;
using DotNetCloud.Core.DTOs.Media;
using DotNetCloud.Core.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace DotNetCloud.Core.Server.Services;

/// <summary>
/// A point-in-time view of one media-library scan.
/// </summary>
/// <param name="ScanId">The scan handle.</param>
/// <param name="Running">Whether the scan is still working.</param>
/// <param name="Canceled">Whether the scan stopped because cancellation was requested.</param>
/// <param name="Failed">Whether the scan ended in an error.</param>
/// <param name="ErrorMessage">A caller-safe reason when <paramref name="Failed"/> is set.</param>
/// <param name="Phase">The current phase label.</param>
/// <param name="CurrentFile">The file currently being indexed, when known.</param>
/// <param name="FilesDiscovered">Files found during discovery.</param>
/// <param name="FilesProcessed">Files processed so far.</param>
/// <param name="TotalFiles">Files scheduled for indexing.</param>
/// <param name="Imported">Files imported so far.</param>
/// <param name="FailedCount">Files that failed so far.</param>
/// <param name="Removed">Items removed because their files are gone.</param>
/// <param name="TotalFound">Total candidates found (final).</param>
/// <param name="Skipped">Candidates already indexed (final).</param>
/// <param name="PercentComplete">Progress percentage, 0–100.</param>
public sealed record MediaScanStatusSnapshot(
    Guid ScanId,
    bool Running,
    bool Canceled,
    bool Failed,
    string? ErrorMessage,
    string Phase,
    string? CurrentFile,
    int FilesDiscovered,
    int FilesProcessed,
    int TotalFiles,
    int Imported,
    int FailedCount,
    int Removed,
    int TotalFound,
    int Skipped,
    int PercentComplete);

/// <summary>
/// Runs media-library scans requested through the <c>IMediaLibrary</c> capability and lets each
/// module poll its own scan.
/// </summary>
/// <remarks>
/// A scan is long-running and a module call must return immediately, so the work runs beside the
/// request and the module polls the returned handle. Jobs are scoped to the authenticated module and
/// the acting user: a handle is only answered for the same pair, so a leaked id is useless to anyone
/// else. Only one scan runs per module and user; asking again while one is running returns the
/// existing handle instead of starting a second scan over the same library.
/// </remarks>
internal sealed class MediaLibraryScanCoordinator
{
    private static readonly TimeSpan CompletedJobRetention = TimeSpan.FromMinutes(10);

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<MediaLibraryScanCoordinator> _logger;
    private readonly ConcurrentDictionary<Guid, ScanJob> _jobs = new();
    private readonly object _startGate = new();

    /// <summary>Initializes a new instance of the <see cref="MediaLibraryScanCoordinator"/> class.</summary>
    /// <param name="scopeFactory">Scope factory used to resolve the scoped scanner per job.</param>
    /// <param name="logger">Logger.</param>
    public MediaLibraryScanCoordinator(
        IServiceScopeFactory scopeFactory,
        ILogger<MediaLibraryScanCoordinator> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    /// <summary>
    /// Starts a scan for one module and user, or returns the handle of the scan already running.
    /// </summary>
    /// <param name="moduleId">The authenticated module.</param>
    /// <param name="mediaType">The media type: <c>Photos</c>, <c>Music</c> or <c>Video</c>.</param>
    /// <param name="userId">The acting user.</param>
    /// <param name="sources">The sources to scan.</param>
    /// <returns>The scan handle.</returns>
    public Guid Start(
        string moduleId,
        string mediaType,
        Guid userId,
        IReadOnlyList<MediaLibrarySource> sources)
    {
        lock (_startGate)
        {
            var running = _jobs.Values.FirstOrDefault(job =>
                job.IsFor(moduleId, userId) && !job.IsFinished);

            if (running is not null)
            {
                return running.ScanId;
            }

            PruneCompletedJobs();

            var job = new ScanJob(Guid.CreateVersion7(), moduleId, mediaType, userId, sources);
            _jobs[job.ScanId] = job;

            _ = Task.Run(() => RunAsync(job));
            return job.ScanId;
        }
    }

    /// <summary>
    /// Gets a snapshot of one scan, when it belongs to the calling module and user.
    /// </summary>
    /// <param name="moduleId">The authenticated module.</param>
    /// <param name="userId">The acting user.</param>
    /// <param name="scanId">The scan handle.</param>
    /// <returns>The snapshot, or <see langword="null"/> when the handle is unknown.</returns>
    public MediaScanStatusSnapshot? GetStatus(string moduleId, Guid userId, Guid scanId) =>
        _jobs.TryGetValue(scanId, out var job) && job.IsFor(moduleId, userId)
            ? job.Snapshot()
            : null;

    /// <summary>
    /// Requests cancellation of one scan, when it belongs to the calling module and user.
    /// </summary>
    /// <param name="moduleId">The authenticated module.</param>
    /// <param name="userId">The acting user.</param>
    /// <param name="scanId">The scan handle.</param>
    /// <returns><see langword="true"/> when a matching scan was found.</returns>
    public bool Cancel(string moduleId, Guid userId, Guid scanId)
    {
        if (!_jobs.TryGetValue(scanId, out var job) || !job.IsFor(moduleId, userId))
        {
            return false;
        }

        job.RequestCancel();
        return true;
    }

    private async Task RunAsync(ScanJob job)
    {
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var scanner = scope.ServiceProvider.GetRequiredService<IMediaLibraryScanner>();

            var progress = new Progress<MediaScanProgress>(job.ApplyProgress);
            var result = await scanner.ScanSourcesAsync(
                job.Sources,
                job.UserId,
                job.MediaType,
                progress,
                job.CancellationToken);

            job.Complete(result);
        }
        catch (OperationCanceledException) when (job.CancellationToken.IsCancellationRequested)
        {
            job.Cancel();
        }
        catch (Exception ex)
        {
            // Never log the sources or file names: they identify the user's personal library.
            _logger.LogWarning(ex, "Media library scan failed for one module request");
            job.Fail("The library scan failed.");
        }
    }

    private void PruneCompletedJobs()
    {
        var cutoff = DateTimeOffset.UtcNow - CompletedJobRetention;
        foreach (var (id, job) in _jobs)
        {
            if (job.IsFinished && job.FinishedAtUtc is { } finished && finished < cutoff)
            {
                _jobs.TryRemove(id, out _);
            }
        }
    }

    private sealed class ScanJob
    {
        private readonly object _gate = new();
        private readonly CancellationTokenSource _cts = new();
        private MediaScanProgress? _progress;
        private MediaScanResult? _result;
        private string? _errorMessage;
        private bool _running = true;
        private bool _canceled;
        private bool _failed;

        public ScanJob(
            Guid scanId,
            string moduleId,
            string mediaType,
            Guid userId,
            IReadOnlyList<MediaLibrarySource> sources)
        {
            ScanId = scanId;
            ModuleId = moduleId;
            MediaType = mediaType;
            UserId = userId;
            Sources = sources;
        }

        public Guid ScanId { get; }

        public string ModuleId { get; }

        public string MediaType { get; }

        public Guid UserId { get; }

        public IReadOnlyList<MediaLibrarySource> Sources { get; }

        public CancellationToken CancellationToken => _cts.Token;

        public bool IsFinished
        {
            get
            {
                lock (_gate)
                {
                    return !_running;
                }
            }
        }

        public DateTimeOffset? FinishedAtUtc { get; private set; }

        public bool IsFor(string moduleId, Guid userId) =>
            string.Equals(ModuleId, moduleId, StringComparison.OrdinalIgnoreCase) && UserId == userId;

        public void ApplyProgress(MediaScanProgress progress)
        {
            lock (_gate)
            {
                if (_running)
                {
                    _progress = progress;
                }
            }
        }

        public void Complete(MediaScanResult result)
        {
            lock (_gate)
            {
                _result = result;
                _progress = new MediaScanProgress
                {
                    Phase = "Complete",
                    FilesDiscovered = result.TotalFound,
                    FilesProcessed = result.TotalFound - result.Skipped,
                    TotalFiles = result.TotalFound,
                    Imported = result.Imported,
                    Failed = result.Failed,
                    Removed = result.Removed,
                    PercentComplete = 100,
                };
                _running = false;
                FinishedAtUtc = DateTimeOffset.UtcNow;
            }
        }

        public void Cancel()
        {
            lock (_gate)
            {
                _canceled = true;
                _running = false;
                FinishedAtUtc = DateTimeOffset.UtcNow;
            }
        }

        public void Fail(string message)
        {
            lock (_gate)
            {
                _failed = true;
                _errorMessage = message;
                _running = false;
                FinishedAtUtc = DateTimeOffset.UtcNow;
            }
        }

        public void RequestCancel()
        {
            try
            {
                _cts.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // The scan already finished; nothing to cancel.
            }
        }

        public MediaScanStatusSnapshot Snapshot()
        {
            lock (_gate)
            {
                var progress = _progress;
                var result = _result;

                return new MediaScanStatusSnapshot(
                    ScanId,
                    _running,
                    _canceled,
                    _failed,
                    _errorMessage,
                    progress?.Phase ?? "Starting",
                    progress?.CurrentFile,
                    progress?.FilesDiscovered ?? 0,
                    progress?.FilesProcessed ?? 0,
                    progress?.TotalFiles ?? 0,
                    result?.Imported ?? progress?.Imported ?? 0,
                    result?.Failed ?? progress?.Failed ?? 0,
                    result?.Removed ?? progress?.Removed ?? 0,
                    result?.TotalFound ?? 0,
                    result?.Skipped ?? 0,
                    _running ? (progress?.PercentComplete ?? 0) : 100);
            }
        }
    }
}
