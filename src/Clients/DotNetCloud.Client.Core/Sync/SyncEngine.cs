using DotNetCloud.Client.Core.Api;
using DotNetCloud.Client.Core.Auth;
using DotNetCloud.Client.Core.Conflict;
using DotNetCloud.Client.Core.LocalState;
using DotNetCloud.Client.Core.Platform;
using DotNetCloud.Client.Core.SelectiveSync;
using DotNetCloud.Client.Core.SyncIgnore;
using DotNetCloud.Client.Core.Transfer;
using DotNetCloud.Client.Core.VirtualFiles;
using Microsoft.Extensions.Logging;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Runtime.Versioning;

namespace DotNetCloud.Client.Core.Sync;

/// <summary>
/// Bidirectional sync engine using <see cref="FileSystemWatcher"/> for instant detection
/// and a periodic full scan as a safety net.
/// </summary>
public sealed class SyncEngine : ISyncEngine
{
    private const int DiskFullHResult = unchecked((int)0x80070070);

    private readonly IDotNetCloudApiClient _api;
    private readonly ITokenStore _tokenStore;
    private readonly IChunkedTransferClient _transfer;
    private readonly IConflictResolver _conflictResolver;
    private readonly ILocalStateDb _stateDb;
    private readonly ISelectiveSyncConfig _selectiveSync;
    private readonly ISyncIgnoreParser _syncIgnore;
    private readonly ILockedFileReader _lockedFileReader;
    private readonly SyncStreamListener? _streamListener;
    private readonly ILogger<SyncEngine> _logger;

    /// <summary>
    /// Delay between Tier 2 retry attempts for locked files.
    /// Exposed as internal for test overrides.
    /// </summary>
    internal TimeSpan Tier2RetryDelay { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>
    /// The device ID for this client installation. When set, the engine uses it for
    /// device-aware echo suppression (skips downloading changes originating from this device).
    /// </summary>
    public Guid? DeviceId { get; set; }

    private FileSystemWatcher? _watcher;
    private bool _pollingFallback;
    private CancellationTokenSource? _cts;
    private Task? _periodicScanTask;
    private SyncContext? _activeContext;

    /// <summary>
    /// The remote folder (its <c>FileNode.Id</c>) this engine is scoped to, or <c>null</c>
    /// to sync the whole account. When set, all tree/changes calls are scoped to that folder
    /// and its recursive descendants.
    /// </summary>
    private Guid? _serverFolderId;

    /// <summary>
    /// Relative paths (forward slashes) of folders excluded by the folder size limit for the
    /// current sync pass. Cleared at the start of each pass.
    /// </summary>
    private HashSet<string> _sizeLimitExcludedPaths = new(
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

    /// <summary>
    /// Relative paths (forward slashes) of remote subtrees excluded for the current sync pass
    /// because they are owned by sibling scoped contexts. Cleared and rebuilt at the start of
    /// each pass; used to skip matching local paths in the local scan and deletion detection.
    /// </summary>
    private HashSet<string> _scopedFolderExcludedPaths = new(
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

    /// <summary>
    /// Node ids of the excluded scoped subtrees and everything inside them. The change feed is
    /// account-wide, so changes for these nodes still arrive; without this set they cannot be
    /// resolved to a path (the subtree is pruned from this context's tree) and the old fallback
    /// put the file at the sync root.
    /// </summary>
    private readonly HashSet<Guid> _scopedFolderExcludedNodeIds = [];

    private SyncState _state = SyncState.Idle;
    private string? _lastError;
    private bool _paused;
    private bool _isFullSync;
    private int _fullSyncTotalItems;
    private int _fullSyncCompletedItems;
    private readonly SemaphoreSlim _syncLock = new(1, 1);
    private int _syncRerunRequested;
    private CancellationTokenSource? _fswDebounceCts;
    private readonly object _fswDebounceLock = new();

    /// <summary>
    /// Delay after the last FSW event before triggering a sync pass.
    /// Exposed as internal for test overrides.
    /// </summary>
    internal TimeSpan FswDebounceDelay { get; set; } = TimeSpan.FromMilliseconds(500);

    /// <summary>
    /// Whether the engine's own lifetime token has been cancelled (see <see cref="StartAsync"/>).
    /// Exposed as internal for tests.
    /// </summary>
    internal bool IsLifetimeTokenCancelled => _cts?.IsCancellationRequested == true;

    /// <summary>
    /// Delay for the file-stability check before uploading. If a file's size changes
    /// during this window, the upload is deferred (the file is still being written).
    /// Exposed as internal for test overrides.
    /// </summary>
    internal TimeSpan FileStabilityDelay { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>
    /// When <see langword="true"/>, triggers an initial sync pass immediately after
    /// <see cref="StartAsync"/> completes initialization. Defaults to <see langword="false"/>
    /// so existing unit tests are unaffected.
    /// </summary>
    public bool InitialSyncOnStartup { get; set; }

    /// <summary>
    /// When <see langword="true"/> the sync folder is a virtual (files-on-demand) mount owned
    /// by the platform provider: local change detection is skipped (the mount's write/create/
    /// unlink handlers queue operations directly) and remote files become metadata-only
    /// placeholders instead of being downloaded. Defaults to <see langword="false"/>.
    /// </summary>
    public bool VirtualFileMode { get; set; }

    /// <summary>
    /// Platform VFS provider used to materialise placeholders for remote files discovered while
    /// the engine is running (files-on-demand mode). Set by the context manager once the provider
    /// is initialised; <see langword="null"/> in physical mode.
    /// </summary>
    public IVirtualFileProvider? VirtualFileProvider { get; set; }

    /// <inheritdoc/>
    public event EventHandler<SyncStatusChangedEventArgs>? StatusChanged;

    /// <inheritdoc/>
    public event EventHandler<FileTransferProgressEventArgs>? FileTransferProgress;

    /// <inheritdoc/>
    public event EventHandler<FileTransferCompleteEventArgs>? FileTransferComplete;

    /// <inheritdoc/>
    public bool SizeLimitEnabled { get; set; }

    /// <inheritdoc/>
    public long MaxFolderSizeBytes { get; set; } = 250L * 1024 * 1024;

    /// <summary>
    /// Server folder NodeIds whose subtrees this engine must NOT sync. Used to keep a
    /// whole-account (root) context from syncing remote subtrees that are owned by dedicated
    /// scoped contexts (e.g. an added "Pictures" folder), which would otherwise cause two
    /// contexts to fight over the same remote folder.
    /// </summary>
    public IReadOnlyList<Guid> ExcludedServerFolderIds { get; set; } = [];

    /// <inheritdoc/>
    public event EventHandler<SizeLimitDecisionRequestedEventArgs>? SizeLimitDecisionRequested;

    /// <summary>Initializes a new <see cref="SyncEngine"/>.</summary>
    public SyncEngine(
        IDotNetCloudApiClient api,
        ITokenStore tokenStore,
        IChunkedTransferClient transfer,
        IConflictResolver conflictResolver,
        ILocalStateDb stateDb,
        ISelectiveSyncConfig selectiveSync,
        ISyncIgnoreParser syncIgnore,
        ILockedFileReader lockedFileReader,
        ILogger<SyncEngine> logger,
        SyncStreamListener? streamListener = null)
    {
        _api = api;
        _tokenStore = tokenStore;
        _transfer = transfer;
        _conflictResolver = conflictResolver;
        _stateDb = stateDb;
        _selectiveSync = selectiveSync;
        _syncIgnore = syncIgnore;
        _lockedFileReader = lockedFileReader;
        _logger = logger;
        _streamListener = streamListener;
    }

    /// <inheritdoc/>
    public async Task StartAsync(SyncContext context, CancellationToken cancellationToken = default)
    {
        _activeContext = context;
        _serverFolderId = context.ServerFolderId;

        // The engine's lifetime token is deliberately NOT linked to the caller's token: callers
        // pass start-up-scoped tokens (the tray's add-account flow cancels its token after 30 s),
        // and linking them cancelled the engine moments after it started — the SSE listener, the
        // periodic scan and every later sync pass ended silently (a cancelled WaitAsync(0, token)
        // inside SyncAsync looks exactly like "already syncing"). Tearing the engine down is
        // StopAsync's (and DisposeAsync's) job; the caller's token still cancels the start-up
        // work below.
        _cts = new CancellationTokenSource();

        await _stateDb.InitializeAsync(context.StateDatabasePath, cancellationToken);

        // Clean up stale upload sessions (created > 48 h ago; server TTL is 24 h).
        await _stateDb.DeleteStaleActiveUploadSessionsAsync(
            context.StateDatabasePath, DateTime.UtcNow.AddHours(-48), cancellationToken);

        // Clear all pending operations from a previous session. The initial sync
        // pass will re-discover any files that still need upload/download/delete
        // from the fresh server tree comparison and local file scan. This prevents
        // stale operations (e.g. from a crash) from blocking file detection.
        await _stateDb.ClearPendingOperationsAsync(context.StateDatabasePath, cancellationToken);

        // Also clear active upload sessions from the previous session. Stale sessions
        // (e.g. from a crashed process) block files from being detected as new during
        // the local scan even when no tracking record exists. This is safe because
        // the server-side upload TTL (24h) will eventually clean up orphaned chunks.
        await _stateDb.ClearActiveUploadSessionsAsync(context.StateDatabasePath, cancellationToken);

        _syncIgnore.Initialize(context.LocalFolderPath);

        // Issue #44: check inotify watch limit on Linux before creating the watcher.
        if (OperatingSystem.IsLinux())
            CheckInotifyLimit();

        // Ensure the local sync folder exists before creating the watcher.
        // The tray app pre-creates this, but verify just in case.
        try
        { Directory.CreateDirectory(context.LocalFolderPath); }
        catch (UnauthorizedAccessException ex)
        {
            _logger.LogWarning(ex,
                "Could not create sync folder {Path} — insufficient permissions. " +
                "Ensure the folder is pre-created by the tray app.",
                context.LocalFolderPath);
            if (!Directory.Exists(context.LocalFolderPath))
                throw;
        }

        try
        {
            _watcher = new FileSystemWatcher(context.LocalFolderPath)
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName
                               | NotifyFilters.LastWrite | NotifyFilters.Size,
                InternalBufferSize = 64 * 1024, // 64KB max — prevents buffer overflow event loss
            };

            _watcher.Created += OnFileSystemChanged;
            _watcher.Changed += OnFileSystemChanged;
            _watcher.Deleted += OnFileSystemChanged;
            _watcher.Renamed += OnFileSystemRenamed;
            _watcher.Error += OnFileSystemWatcherError;
            _watcher.EnableRaisingEvents = true;
        }
        catch (IOException ex) when (OperatingSystem.IsLinux())
        {
            _logger.LogWarning(ex,
                "Could not create FileSystemWatcher — inotify limit likely exhausted. Falling back to polling every 30 seconds.");
            _pollingFallback = true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or ArgumentException)
        {
            _logger.LogWarning(ex,
                "Could not create FileSystemWatcher for {Path} — insufficient permissions. Falling back to polling every 30 seconds.",
                context.LocalFolderPath);
            _pollingFallback = true;
        }

        // Load the access token before starting the SSE listener or periodic scan.
        // RefreshAccessTokenAsync reads from the token store and refreshes if expired,
        // ensuring both _api.AccessToken and _streamListener.AccessToken are valid.
        await RefreshAccessTokenAsync(context, cancellationToken);

        // Attempt server-side cursor recovery if local cursor is missing (e.g. after reinstall).
        // Must run AFTER RefreshAccessTokenAsync so the API client has a valid Bearer token.
        await RecoverCursorFromServerAsync(context, cancellationToken);

        // Start on the thread pool so its continuations never marshal to the caller's
        // SynchronizationContext (see SyncStreamListener.Start — StopAsync would deadlock).
        _periodicScanTask = Task.Run(() => RunPeriodicScanAsync(context, _cts.Token));

        // Start SSE listener if available — enables push-based sync
        if (_streamListener is not null)
        {
            _streamListener.AccessToken = _api.AccessToken;
            _streamListener.AccessTokenRefreshCallback = token => RefreshAccessTokenAsync(context, token, forceRefresh: true);
            _streamListener.SyncChanged += OnSseNotification;
            _streamListener.Start(_cts.Token);
            _logger.LogInformation("SSE sync stream listener started for context {ContextId}.", context.Id);
        }

        if (_stateDb.WasRecentlyReset(context.StateDatabasePath))
            _logger.LogWarning("Local state DB was reset due to corruption for context {ContextId}. A full resync will be performed.", context.Id);

        _logger.LogInformation("Sync engine started for context {ContextId} ({LocalFolder}).",
            context.Id, context.LocalFolderPath);

        SetState(SyncState.Idle, context);

        // Initial sync pass immediately after startup to catch up on any changes
        // missed while the engine was offline.
        if (InitialSyncOnStartup)
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    _logger.LogDebug("Triggering initial sync pass for context {ContextId}.", context.Id);
                    await SyncAsync(context, cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    _logger.LogDebug("Initial sync pass cancelled for context {ContextId}.", context.Id);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Initial sync pass failed for context {ContextId}.", context.Id);
                }
            }, cancellationToken);
        }
    }

    /// <inheritdoc/>
    public async Task SyncAsync(SyncContext context, CancellationToken cancellationToken = default)
    {
        if (_paused)
        {
            _logger.LogDebug("Sync requested but engine is paused for context {ContextId}.", context.Id);
            return;
        }

        if (!await _syncLock.WaitAsync(0, cancellationToken))
        {
            Interlocked.Exchange(ref _syncRerunRequested, 1);
            _logger.LogDebug(
                "Sync already in progress for context {ContextId}; coalescing request into one trailing pass.",
                context.Id);
            return;
        }

        var runTrailingPass = false;
        var syncTimer = Stopwatch.StartNew();

        // Reset full-sync progress counters at the start of each pass.
        // _isFullSync is set by RecoverCursorFromServerAsync and persists for
        // the duration of the full sync (which may span multiple passes).
        _fullSyncTotalItems = 0;
        _fullSyncCompletedItems = 0;

        try
        {
            _logger.LogInformation("Sync pass starting for context {ContextId}.", context.Id);

            SetState(SyncState.Syncing, context);
            await RefreshAccessTokenAsync(context, cancellationToken);

            if (_isFullSync)
                ReportFullSyncProgress(context, "Fetching server file list…", 0, 0);
            else
                ReportPhaseProgress(context, "Fetching server file list…", 0, 0);

            var (remoteChangesApplied, serverTree) = await ApplyRemoteChangesAsync(context, cancellationToken);

            if (_isFullSync)
                ReportFullSyncProgress(context, "Scanning local changes…", 0, 0);
            else
                ReportPhaseProgress(context, "Scanning local changes…", 0, 0);

            var localFilesQueued = 0;
            if (VirtualFileMode && VirtualFileProvider?.SupportsLocalChangeScan != true)
            {
                // FUSE: the kernel write/create/unlink handlers queue uploads and deletes directly.
                // Scanning the mount would read placeholder metadata (size 0, synthetic mtime) and
                // mistake every cloud-only file for an empty local edit.
                _logger.LogDebug(
                    "FilesOnDemand: skipping local change scan for context {ContextId}; changes arrive via the virtual filesystem.",
                    context.Id);
            }
            else
            {
                // Includes the Windows Cloud Filter provider: its placeholders carry synthetic
                // size/mtime, but the platform exposes the in-sync state (IVirtualFileProvider
                // .IsPlaceholderInSync) for the scan to skip untouched placeholders. The scan is
                // the only way to notice brand-new local files — Cloud Filter has no
                // "file created" callback.
                localFilesQueued = await ScanLocalDirectoryAsync(context, serverTree, cancellationToken);
            }

            var pendingCount = await _stateDb.GetPendingOperationCountAsync(context.StateDatabasePath, cancellationToken);
            var totalPending = pendingCount.Downloads + pendingCount.Uploads;
            if (totalPending > 0)
            {
                if (_isFullSync)
                {
                    _fullSyncTotalItems = totalPending;
                    _fullSyncCompletedItems = 0;
                    ReportFullSyncProgress(
                        context,
                        $"Syncing {totalPending} files…",
                        0,
                        totalPending,
                        pendingCount.Uploads,
                        pendingCount.Downloads);
                }
                else
                {
                    ReportPhaseProgress(
                        context,
                        $"Syncing {totalPending} files…",
                        0,
                        totalPending,
                        pendingCount.Uploads,
                        pendingCount.Downloads);
                }
            }

            var localOperationsApplied = await ApplyLocalChangesAsync(context, serverTree, cancellationToken);
            await _stateDb.UpdateCheckpointAsync(context.StateDatabasePath, DateTime.UtcNow, cancellationToken);
            await _stateDb.CheckpointWalAsync(context.StateDatabasePath, cancellationToken);

            // Acknowledge cursor to server for per-device tracking and recovery
            await AcknowledgeCursorToServerAsync(context, cancellationToken);

            // If full sync is complete, notify and reset the flag
            if (_isFullSync)
            {
                _logger.LogInformation("Full sync completed for context {ContextId}.", context.Id);
                ReportFullSyncProgress(context, "Full sync complete", _fullSyncTotalItems, _fullSyncTotalItems);

                // If the cursor was recovered from server mid-sync, the next pass
                // will detect it and skip the full sync phase.
                _isFullSync = false;
            }

            SetState(SyncState.Idle, context);
            syncTimer.Stop();

            _logger.LogInformation(
                "Sync pass complete for context {ContextId}: DurationMs={DurationMs}, RemoteChanges={RemoteChanges}, LocalQueued={LocalQueued}, LocalApplied={LocalApplied}.",
                context.Id,
                syncTimer.ElapsedMilliseconds,
                remoteChangesApplied,
                localFilesQueued,
                localOperationsApplied);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            syncTimer.Stop();
            _logger.LogInformation("Sync cancelled for context {ContextId}.", context.Id);
            SetState(SyncState.Idle, context);
        }
        catch (Exception ex)
        {
            syncTimer.Stop();
            if (IsDiskFullException(ex))
            {
                _logger.LogError(ex,
                    "Disk full while syncing context {ContextId}. Pausing sync until user intervention.",
                    context.Id);

                // Prevent repeated failing sync passes until the user resolves disk pressure.
                _paused = true;
                if (_watcher is not null)
                    _watcher.EnableRaisingEvents = false;

                _lastError = "Disk full: local storage is out of space. Free disk space, then resume sync.";
                SetState(SyncState.Error, context);
            }
            else if (IsConnectivityException(ex))
            {
                _logger.LogWarning(ex, "Server unreachable while syncing context {ContextId}.", context.Id);
                _lastError = "Server unreachable. Retrying automatically.";
                SetState(SyncState.Offline, context);
            }
            else
            {
                _logger.LogError(ex, "Sync error for context {ContextId}.", context.Id);
                // Include the inner-exception chain: EF Core reports every failed SaveChanges as
                // the generic "An error occurred while saving the entity changes..." wrapper,
                // which hides the real cause (UNIQUE constraint, database is locked, disk I/O).
                _lastError = SyncExceptionFormatter.DescribeSyncFailure(ex, context.StateDatabasePath);
                SetState(SyncState.Error, context);
            }
        }
        finally
        {
            _lockedFileReader.ReleaseSnapshot();
            runTrailingPass = Interlocked.Exchange(ref _syncRerunRequested, 0) == 1;
            _syncLock.Release();

            if (runTrailingPass && !_paused && _cts?.IsCancellationRequested != true)
            {
                _logger.LogDebug(
                    "Running coalesced trailing sync pass for context {ContextId}.",
                    context.Id);
                _ = Task.Run(() => SyncAsync(context, _cts?.Token ?? default), _cts?.Token ?? default);
            }
        }
    }

    private static bool IsDiskFullException(Exception ex)
    {
        if (ex is IOException ioEx)
        {
            if (ioEx.HResult == DiskFullHResult)
                return true;

            if (ioEx.Message.Contains("No space left on device", StringComparison.OrdinalIgnoreCase)
                || ioEx.Message.Contains("There is not enough space on the disk", StringComparison.OrdinalIgnoreCase)
                || ioEx.Message.Contains("disk full", StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return ex.InnerException is not null && IsDiskFullException(ex.InnerException);
    }

    private static bool IsConnectivityException(Exception ex)
    {
        // OperationCanceledException here is a timeout (user cancellation is
        // filtered in the catch above), so treat it as a connectivity failure.
        return ex is HttpRequestException
            or TaskCanceledException
            or System.Net.Sockets.SocketException
            or IOException { InnerException: System.Net.Sockets.SocketException };
    }

    private static bool IsFileLockedIOException(IOException ex)
    {
        const int SharingViolationHResult = unchecked((int)0x80070020);

        if (ex.HResult == SharingViolationHResult)
            return true;

        var message = ex.Message;
        return message.Contains("being used by another process", StringComparison.OrdinalIgnoreCase)
            || message.Contains("used by another process", StringComparison.OrdinalIgnoreCase)
            || message.Contains("resource temporarily unavailable", StringComparison.OrdinalIgnoreCase)
            || message.Contains("sharing violation", StringComparison.OrdinalIgnoreCase);
    }

    /// <inheritdoc/>
    public async Task<SyncStatus> GetStatusAsync(SyncContext context, CancellationToken cancellationToken = default)
    {
        var pendingOps = await _stateDb.GetPendingOperationCountAsync(context.StateDatabasePath, cancellationToken);
        var failedOperations = await _stateDb.GetFailedOperationCountAsync(context.StateDatabasePath, cancellationToken);
        var checkpoint = await _stateDb.GetCheckpointAsync(context.StateDatabasePath, cancellationToken);
        return new SyncStatus
        {
            State = _state,
            PendingUploads = pendingOps.Uploads,
            PendingDownloads = pendingOps.Downloads,
            Conflicts = pendingOps.Conflicts,
            FailedOperations = failedOperations,
            LastSyncedAt = checkpoint,
            LastError = _lastError,
        };
    }

    /// <inheritdoc/>
    public Task PauseAsync(SyncContext context, CancellationToken cancellationToken = default)
    {
        _paused = true;
        if (_watcher is not null)
            _watcher.EnableRaisingEvents = false;
        SetState(SyncState.Paused, context);
        _logger.LogInformation("Sync paused for context {ContextId}.", context.Id);
        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    public Task ResumeAsync(SyncContext context, CancellationToken cancellationToken = default)
    {
        _paused = false;
        if (_watcher is not null)
            _watcher.EnableRaisingEvents = true;
        SetState(SyncState.Idle, context);
        _logger.LogInformation("Sync resumed for context {ContextId}.", context.Id);

        // Trigger a sync pass to catch up on any changes that occurred while paused
        _ = Task.Run(() => SyncAsync(context, _cts?.Token ?? default), _cts?.Token ?? default);
        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        _cts?.Cancel();

        // Cancel any pending FSW debounce timer.
        lock (_fswDebounceLock)
        {
            _fswDebounceCts?.Cancel();
            _fswDebounceCts?.Dispose();
            _fswDebounceCts = null;
        }

        // Stop SSE listener
        if (_streamListener is not null)
        {
            _streamListener.SyncChanged -= OnSseNotification;
            _streamListener.AccessTokenRefreshCallback = null;
            await _streamListener.StopAsync();
        }

        if (_watcher is not null)
        {
            _watcher.EnableRaisingEvents = false;
            _watcher.Dispose();
            _watcher = null;
        }

        if (_periodicScanTask is not null)
        {
            try
            { await _periodicScanTask; }
            catch (OperationCanceledException) { }
        }

        _logger.LogInformation("Sync engine stopped.");
    }

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        await StopAsync();
        _cts?.Dispose();
        _syncLock.Dispose();
        (_lockedFileReader as IDisposable)?.Dispose();
    }

    // ── Private sync logic ──────────────────────────────────────────────────

    /// <summary>
    /// Scans the local sync folder and queues <see cref="PendingUpload"/> for any new or modified files
    /// not yet reflected on the server. Called once per sync pass, between remote-changes application
    /// and local-operations execution.
    /// </summary>
    private async Task<int> ScanLocalDirectoryAsync(SyncContext context, SyncTreeNodeResponse serverTree, CancellationToken cancellationToken)
    {
        var scanStopwatch = Stopwatch.StartNew();

        // Build a lookup of all tracked file records for O(1) path checks.
        var allRecords = await _stateDb.GetAllFileRecordsAsync(context.StateDatabasePath, cancellationToken);

        // Linux paths are case-sensitive: notes.txt and Notes.txt are two files. An
        // OrdinalIgnoreCase dictionary throws on the duplicate key, and the exception repeats every
        // pass, so sync stays dead until one file is renamed.
        var pathComparer = OperatingSystem.IsLinux() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;
        var trackedByPath = allRecords
            .GroupBy(r => r.LocalPath, pathComparer)
            .ToDictionary(g => g.Key, g => g.First(), pathComparer);

        // Build a set of paths already queued for upload to avoid duplicates.
        var queuedPaths = await _stateDb.GetPendingUploadPathsAsync(context.StateDatabasePath, cancellationToken);

        // Build a set of paths with active upload sessions (in-progress uploads).
        // If a file is currently being uploaded, don't queue another upload.
        var activeUploadPaths = (await _stateDb.GetActiveUploadSessionsAsync(context.StateDatabasePath, cancellationToken))
            .Select(s => s.LocalPath)
            .ToHashSet(pathComparer);

        // Build a lookup of server files by relative path for dedup against the remote tree.
        var serverFilesByRelPath = new Dictionary<string, SyncTreeNodeResponse>(StringComparer.OrdinalIgnoreCase);
        BuildServerFileMap(serverTree, "", serverFilesByRelPath, isRoot: true);

        // Build a set of all server NodeIds (files + folders) to detect stale tracked records.
        var serverNodeIds = new HashSet<Guid>();
        CollectAllServerNodeIds(serverTree, serverNodeIds);

        // Build a mapping of server folder relative paths → NodeId for resolving
        // parent folder IDs when checking server file existence via ListChildrenAsync.
        var serverFolderPaths = new Dictionary<string, Guid>(StringComparer.OrdinalIgnoreCase);
        BuildFolderPathMap(serverTree, "", serverFolderPaths, isRoot: true);

        var dbFetchMs = scanStopwatch.ElapsedMilliseconds;

        IEnumerable<string> localFiles;
        try
        {
            localFiles = Directory.EnumerateFiles(context.LocalFolderPath, "*", SearchOption.AllDirectories);
        }
        catch (DirectoryNotFoundException)
        {
            _logger.LogWarning("Local sync folder {Path} not found during scan.", context.LocalFolderPath);
            return 0;
        }

        var fileEnumerationMs = scanStopwatch.ElapsedMilliseconds;

        var queued = 0;
        var pendingUpserts = new List<LocalFileRecord>();
        var pendingQueues = new List<PendingOperationRecord>();
        var pendingRemoves = new List<string>();
        var newLocalPaths = new List<string>();
        // One listing per server folder for the whole pass: a fresh folder previously issued one
        // HTTP request per local file.
        var serverChildCache = new Dictionary<string, List<FileNodeResponse>>(StringComparer.Ordinal);

        foreach (var localPath in localFiles)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var relativePath = Path.GetRelativePath(context.LocalFolderPath, localPath);

            if (_syncIgnore.IsIgnored(relativePath))
                continue;

            if (IsUnderExcludedScopedFolder(relativePath))
                continue;

            if (!_selectiveSync.IsIncluded(context.Id, relativePath))
                continue;

            // Files On Demand (Windows Cloud Filter): a placeholder the platform still reports as
            // in sync has not been modified locally. Its size/mtime are synthetic and hashing it
            // would hydrate a cloud-only file, so it is never a local edit. A placeholder that
            // lost the in-sync state (user wrote to it) or a plain file that replaced one falls
            // through to the normal comparison.
            if (VirtualFileMode && VirtualFileProvider?.IsPlaceholderInSync(localPath) == true)
                continue;

            // Skip if an upload is already queued for this path, UNLESS the file
            // has no tracking record (e.g. remote-deleted-and-re-queued files whose
            // record was removed but upload failed). In that case, treat as new file.
            if (queuedPaths.Contains(localPath))
            {
                if (trackedByPath.ContainsKey(localPath))
                {
                    // File is tracked and already queued — skip to avoid duplicates.
                    continue;
                }
                // No tracking record exists — the stale pending upload is orphaned.
                // Remove it so this file can be re-queued as new.
                _logger.LogInformation(
                    "Removing stale pending upload for {RelPath} (no tracking record exists). Will re-queue.",
                    relativePath);
                await _stateDb.RemovePendingOperationByPathAsync(
                    context.StateDatabasePath, localPath, cancellationToken);
            }

            if (trackedByPath.TryGetValue(localPath, out var record))
            {
                // A CloudOnly record is leftover virtual-mode metadata (placeholder) — never a
                // user edit. In physical mode drop the placeholder locally and remove the record
                // so the file is re-downloaded; never upload placeholder bytes over the server copy.
                if (!VirtualFileMode && record.HydrationState == HydrationState.CloudOnly)
                {
                    try
                    {
                        File.Delete(localPath);
                        pendingRemoves.Add(localPath);
                        _logger.LogInformation(
                            "Removed leftover cloud-only placeholder and tracking record (physical mode): {RelPath}",
                            relativePath);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        _logger.LogWarning(ex,
                            "Could not delete leftover cloud-only placeholder {Path}; leaving its record in place.",
                            localPath);
                    }

                    continue;
                }

                // Known file — only re-queue if modified since last sync.
                if (!IsLocallyModified(record, localPath))
                {
                    // Skip if this file is currently being uploaded (active upload session).
                    // Prevents duplicate uploads when a sync pass starts while a large
                    // file upload is still in progress. Only applies to unmodified files;
                    // if the file was modified, the stale session is ignored so the
                    // edit gets re-queued.
                    if (activeUploadPaths.Contains(localPath))
                    {
                        _logger.LogDebug(
                            "Skipping {RelPath} — upload already in progress (active session exists).",
                            relativePath);
                        continue;
                    }

                    // If the file has an empty NodeId (e.g. a previous upload got 409
                    // and stored Guid.Empty), it may actually exist on the server.
                    // Check via ListChildrenAsync and update the record if found.
                    if (record.NodeId == Guid.Empty)
                    {
                        var fileName = Path.GetFileName(localPath);
                        var parentRelDir = Path.GetDirectoryName(relativePath);
                        Guid? parentNodeId = null;
                        if (!string.IsNullOrEmpty(parentRelDir)
                            && serverFolderPaths.TryGetValue(parentRelDir, out var resolvedParentId))
                        {
                            parentNodeId = resolvedParentId;
                        }

                        try
                        {
                            var cacheKey = parentNodeId?.ToString("N") ?? "root";
                            if (!serverChildCache.TryGetValue(cacheKey, out var children))
                            {
                                children = (await _api.ListChildrenAsync(parentNodeId, cancellationToken)).ToList();
                                serverChildCache[cacheKey] = children;
                            }

                            var serverChild = children.FirstOrDefault(c =>
                                string.Equals(c.Name, fileName, StringComparison.OrdinalIgnoreCase));

                            if (serverChild is not null)
                            {
                                _logger.LogInformation(
                                    "Stale record for {RelPath} has empty NodeId but file exists on server (NodeId={NodeId}). Updating record.",
                                    relativePath, serverChild.Id);
                                pendingUpserts.Add(new LocalFileRecord
                                {
                                    LocalPath = localPath,
                                    NodeId = serverChild.Id,
                                    ContentHash = serverChild.ContentHash,
                                    LastSyncedAt = DateTime.UtcNow,
                                    LocalModifiedAt = File.GetLastWriteTimeUtc(localPath),
                                });
                            }
                            else
                            {
                                // File not on server — remove stale record so the file
                                // falls through to the new-upload path on next scan.
                                _logger.LogInformation(
                                    "Stale record for {RelPath} has empty NodeId and file not found on server. Removing stale record.",
                                    relativePath);
                                pendingRemoves.Add(localPath);
                                // Queue upload as a genuinely new file.
                                pendingQueues.Add(new PendingUpload { LocalPath = localPath });
                                queued++;
                            }
                        }
                        catch (Exception ex) when (ex is not OperationCanceledException)
                        {
                            _logger.LogDebug(ex,
                                "Could not ListChildrenAsync to resolve empty NodeId for {RelPath}. " +
                                "Removing stale record to re-evaluate on next sync pass.",
                                relativePath);
                            pendingRemoves.Add(localPath);
                            // Queue upload so the file gets another chance.
                            pendingQueues.Add(new PendingUpload { LocalPath = localPath });
                            queued++;
                        }
                    }
                    continue;
                }

                // If the tracked NodeId no longer exists on the server, the file was
                // remotely deleted. Check content hash to decide whether to keep or delete.
                if (record.NodeId != Guid.Empty && !serverNodeIds.Contains(record.NodeId))
                {
                    var contentChanged = true; // Assume modified unless proven otherwise

                    // Fast path: if local mtime hasn't changed since last sync, the file
                    // content cannot have changed — skip the expensive full-file hash.
                    var currentMtime = File.GetLastWriteTimeUtc(localPath);
                    if (currentMtime == record.LocalModifiedAt)
                    {
                        contentChanged = false;
                    }
                    else if (!string.IsNullOrEmpty(record.ContentHash))
                    {
                        try
                        {
                            var currentHash = await ComputeFileHashAsync(localPath, cancellationToken);
                            contentChanged = !string.Equals(currentHash, record.ContentHash, StringComparison.OrdinalIgnoreCase);
                        }
                        catch (Exception ex) when (ex is not OperationCanceledException)
                        {
                            _logger.LogDebug(ex, "Could not compute hash for {Path}; treating as genuinely modified.", localPath);
                        }
                    }

                    if (contentChanged)
                    {
                        // Content genuinely changed — user edited this file. Clear stale tracking
                        // record so the upload path treats it as a brand-new file.
                        _logger.LogInformation(
                            "Tracked file {RelPath} (NodeId={NodeId}) no longer on server but content was modified. Will re-upload as new file.",
                            relativePath, record.NodeId);
                        pendingRemoves.Add(localPath);
                        pendingQueues.Add(new PendingUpload { LocalPath = localPath });
                        queued++;
                    }
                    else
                    {
                        // Content unchanged — false-positive mtime change. Delete locally.
                        _logger.LogInformation(
                            "Tracked file {RelPath} (NodeId={NodeId}) no longer on server, content unchanged. Deleting locally.",
                            relativePath, record.NodeId);
                        try
                        {
                            File.Delete(localPath);
                            pendingRemoves.Add(localPath);
                        }
                        catch (IOException ex)
                        {
                            _logger.LogWarning(ex, "Could not delete stale local file {Path}.", localPath);
                        }
                    }
                    continue;
                }

                _logger.LogDebug(
                    "Local file modified since last sync, queuing upload: {RelPath}", relativePath);
                pendingQueues.Add(new PendingUpload { LocalPath = localPath, NodeId = record.NodeId });
                queued++;
            }
            else if (serverFilesByRelPath.TryGetValue(relativePath, out var serverNode))
            {
                // File exists on server but not tracked locally (e.g. after state.db reset).
                // Fast path: if the file size differs from the server record, the content
                // has definitely changed — queue an update without the expensive full-file hash.
                var localSize = new FileInfo(localPath).Length;
                if (localSize != serverNode.Size)
                {
                    _logger.LogDebug(
                        "Local file size differs from server ({LocalSize} vs {ServerSize}), queuing update: {RelPath}",
                        localSize, serverNode.Size, relativePath);
                    pendingQueues.Add(new PendingUpload { LocalPath = localPath, NodeId = serverNode.NodeId });
                    queued++;
                }
                else
                {
                    // A size match is not proof the bytes match: an edit that keeps the length
                    // (a year, an id, a number) would be recorded as synced and never uploaded.
                    // Queue an upload; the upload path compares hashes and skips the transfer when
                    // the content really is identical.
                    _logger.LogDebug(
                        "Local file matches server size ({Size}) but content is unverified; queuing upload: {RelPath}",
                        localSize, relativePath);
                    pendingQueues.Add(new PendingUpload { LocalPath = localPath, NodeId = serverNode.NodeId });
                    queued++;
                }
            }
            else
            {
                // File exists locally, not tracked, not found in cached server tree.
                // Do a fresh server-side check by listing the parent folder's children
                // via ListChildrenAsync. This catches files that already exist on the
                // server but were missed by the cached tree (e.g., tree fetched before
                // a concurrent upload completed in a previous sync pass).
                var fileName = Path.GetFileName(localPath);
                var parentRelDir = Path.GetDirectoryName(relativePath);
                Guid? parentNodeId = null;
                if (!string.IsNullOrEmpty(parentRelDir)
                    && serverFolderPaths.TryGetValue(parentRelDir, out var resolvedParentId))
                {
                    parentNodeId = resolvedParentId;
                }

                FileNodeResponse? serverChild = null;
                try
                {
                    var cacheKey = parentNodeId?.ToString("N") ?? "root";
                    if (!serverChildCache.TryGetValue(cacheKey, out var children))
                    {
                        children = (await _api.ListChildrenAsync(parentNodeId, cancellationToken)).ToList();
                        serverChildCache[cacheKey] = children;
                    }

                    serverChild = children.FirstOrDefault(c =>
                        string.Equals(c.Name, fileName, StringComparison.OrdinalIgnoreCase));
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogDebug(ex,
                        "Could not ListChildrenAsync for parent {ParentId} to verify {RelPath}. Proceeding as new file.",
                        parentNodeId, relativePath);
                }

                if (serverChild is not null)
                {
                    // Content is unverified even when the size matches. Queue an upload so the
                    // upload path compares hashes; a same-size local edit used to be recorded here
                    // as synced and was never uploaded.
                    var localSize = new FileInfo(localPath).Length;
                    _logger.LogDebug(
                        "Local file exists on server (local {LocalSize} vs server {ServerSize}); queuing upload to verify content: {RelPath}",
                        localSize, serverChild.Size, relativePath);
                    pendingQueues.Add(new PendingUpload { LocalPath = localPath, NodeId = serverChild.Id });
                    queued++;
                }
                else
                {
                    // Confirmed: file doesn't exist on server → genuinely new file.
                    _logger.LogDebug("New local file detected (confirmed via server check), queuing upload: {RelPath}", relativePath);
                    newLocalPaths.Add(localPath);
                    pendingQueues.Add(new PendingUpload { LocalPath = localPath });
                    queued++;
                }
            }
        }

        if (queued > 0)
            _logger.LogInformation(
                "Local scan queued {Count} new/modified file(s) for upload in context {ContextId}.",
                queued, context.Id);

        // Flush accumulated DB operations in batch for performance.
        if (pendingUpserts.Count > 0)
            await _stateDb.UpsertFileRecordsBatchAsync(context.StateDatabasePath, pendingUpserts, cancellationToken);
        if (pendingRemoves.Count > 0)
            await _stateDb.RemoveFileRecordsBatchAsync(context.StateDatabasePath, pendingRemoves, cancellationToken);
        if (pendingQueues.Count > 0)
            await _stateDb.QueueOperationsBatchAsync(context.StateDatabasePath, pendingQueues, cancellationToken);

        var scanLoopMs = scanStopwatch.ElapsedMilliseconds;

        // ── Stale directory cleanup ─────────────────────────────────────────
        // Walk local directories bottom-up. Remove empty directories that don't exist
        // on the server. Non-empty directories are left alone — their files will be
        // uploaded as new files (if untracked) or handled by reverse reconciliation
        // (if tracked with stale NodeIds). We never delete non-empty directories based
        // on timestamp heuristics since filesystem timestamps are unreliable.
        // Note: serverFolderPaths was already built earlier in this method and is reused here.

        try
        {
            foreach (var dirPath in Directory.EnumerateDirectories(context.LocalFolderPath, "*", SearchOption.AllDirectories)
                         .OrderByDescending(d => d.Length))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var relDir = Path.GetRelativePath(context.LocalFolderPath, dirPath);
                if (IsUnderExcludedScopedFolder(relDir))
                    continue;
                if (serverFolderPaths.ContainsKey(relDir))
                    continue; // Folder exists on server — keep

                try
                {
                    if (Directory.Exists(dirPath) && !Directory.EnumerateFileSystemEntries(dirPath).Any())
                    {
                        Directory.Delete(dirPath);
                        _logger.LogInformation("Removed empty local directory not on server: {RelPath}.", relDir);
                    }
                }
                catch (IOException ex)
                {
                    _logger.LogDebug("Could not remove directory {Path}: {Error}", dirPath, ex.Message);
                }
            }
        }
        catch (DirectoryNotFoundException) { /* sync root removed meanwhile */ }

        // ── Local deletion detection ────────────────────────────────────────
        // Check tracked files that no longer exist on disk — these are local deletions
        // that need to be propagated to the server.
        var queuedDeleteNodeIds = await _stateDb.GetPendingDeleteNodeIdsAsync(context.StateDatabasePath, cancellationToken);

        // Build server folder map for folder-level deletion support.
        var serverFoldersByRelPath = new Dictionary<string, SyncTreeNodeResponse>(StringComparer.OrdinalIgnoreCase);
        BuildServerFolderMap(serverTree, "", serverFoldersByRelPath, isRoot: true);

        // Paths with a queued download. Their missing local copy is coming back from the server,
        // not deleted by the user. This is what makes the first physical pass after switching
        // from Files On Demand safe: the virtual records (hydrated placeholders, folders created
        // in the mount) are not on disk yet, and treating them as deletions wiped server folders.
        var pendingDownloadPaths = (await _stateDb.GetPendingOperationsAsync(context.StateDatabasePath, cancellationToken))
            .OfType<PendingDownload>()
            .Select(d => d.LocalPath.TrimEnd('/', '\\'))
            .ToList();
        var pendingDownloadComparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        bool IsPendingDownload(string path)
        {
            var normalized = path.TrimEnd('/', '\\');
            foreach (var pendingPath in pendingDownloadPaths)
            {
                if (string.Equals(normalized, pendingPath, pendingDownloadComparison)
                    || normalized.StartsWith(pendingPath + Path.DirectorySeparatorChar, pendingDownloadComparison)
                    || pendingPath.StartsWith(normalized + Path.DirectorySeparatorChar, pendingDownloadComparison))
                {
                    return true;
                }
            }
            return false;
        }

        // Phase 1: Collect all missing tracked files.
        var missingFiles = new List<LocalFileRecord>();

        // Records whose local copy is gone because the enclosing folder is excluded from sync
        // (selective sync uncheck, or a folder dropped by the size limit). Their absence is
        // intentional client-side cleanup and must NEVER be propagated as a server deletion.
        // The stale records are dropped so that re-including the folder later re-downloads it.
        var excludedRecords = new List<LocalFileRecord>();

        foreach (var record in allRecords)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (record.NodeId == Guid.Empty)
                continue;
            // Folder records (SyncStateTag "Directory") never satisfy File.Exists, so a folder
            // that is still on disk used to be reported as a local deletion and deleted on the
            // server. Directories count as present.
            if (File.Exists(record.LocalPath) || Directory.Exists(record.LocalPath))
                continue;
            if (queuedDeleteNodeIds.Contains(record.NodeId))
                continue;

            // A queued download means the server still has this content and it is on its way
            // back — never a local deletion (covers the first pass after a Files On Demand →
            // Download All switch, where virtual records have no file on disk yet).
            if (IsPendingDownload(record.LocalPath))
                continue;

            var relPath = Path.GetRelativePath(context.LocalFolderPath, record.LocalPath);
            if (_syncIgnore.IsIgnored(relPath))
                continue;

            if (IsUnderExcludedScopedFolder(relPath))
                continue;

            if (!_selectiveSync.IsIncluded(context.Id, relPath))
            {
                _logger.LogInformation(
                    "Local copy of {RelPath} is missing but the folder is excluded from sync — " +
                    "not propagating to the server (context {ContextId}).",
                    relPath, context.Id);
                excludedRecords.Add(record);
                continue;
            }

            if (IsUnderSizeLimitExclusion(relPath))
            {
                _logger.LogDebug(
                    "Local copy of {RelPath} is missing but the folder is over the size limit — " +
                    "not propagating to the server (context {ContextId}).",
                    relPath, context.Id);
                excludedRecords.Add(record);
                continue;
            }

            // A CloudOnly record is leftover metadata from virtual mode — its missing local
            // file is never a user deletion in physical mode and must not be propagated.
            if (!VirtualFileMode && record.HydrationState == HydrationState.CloudOnly)
                continue;

            missingFiles.Add(record);
        }

        // Forget tracking state for excluded paths so it cannot be mistaken for a local
        // deletion on a later pass, and so re-including the folder re-downloads from server.
        if (excludedRecords.Count > 0)
        {
            await _stateDb.RemoveFileRecordsBatchAsync(
                context.StateDatabasePath,
                excludedRecords.Select(r => r.LocalPath).ToList(),
                cancellationToken);

            _logger.LogInformation(
                "Dropped {Count} tracking record(s) for locally-absent files under folders excluded " +
                "from sync (context {ContextId}).",
                excludedRecords.Count, context.Id);
        }

        // ── Local rename detection ──────────────────────────────────────────
        // For each missing tracked file, check if a new local file appeared with
        // the same content. If so, it was a local rename — call server rename API
        // instead of delete+create.
        var renameDetectedCount = 0;
        if (newLocalPaths.Count > 0 && missingFiles.Count > 0)
        {
            var actualDeletions = new List<LocalFileRecord>();

            // Hash each new file once. The old nested loop re-read every candidate for every
            // missing record, which is O(number of files x file size) for a moved folder.
            var newPathHashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var candidate in newLocalPaths)
            {
                cancellationToken.ThrowIfCancellationRequested();

                try
                {
                    var candidateHash = await ComputeFileHashAsync(candidate, cancellationToken);
                    newPathHashes.TryAdd(candidateHash, candidate);
                }
                catch
                {
                    // File may have been deleted/renamed during scan — skip
                }
            }

            foreach (var missing in missingFiles)
            {
                if (string.IsNullOrEmpty(missing.ContentHash))
                {
                    actualDeletions.Add(missing);
                    continue;
                }

                // Hash match = rename. Remove the path so two deleted records with identical
                // content cannot both claim the same new file.
                string? matchedNewPath = newPathHashes.Remove(missing.ContentHash, out var candidatePath)
                    ? candidatePath
                    : null;

                if (matchedNewPath is null)
                {
                    actualDeletions.Add(missing);
                    continue;
                }

                var missingRelPath = Path.GetRelativePath(context.LocalFolderPath, missing.LocalPath);
                var newRelPath = Path.GetRelativePath(context.LocalFolderPath, matchedNewPath);

                _logger.LogInformation(
                    "Local rename detected: {OldPath} → {NewPath} (NodeId={NodeId}).",
                    missingRelPath, newRelPath, missing.NodeId);

                try
                {
                    var newFileName = Path.GetFileName(matchedNewPath);
                    await _api.RenameAsync(missing.NodeId, newFileName, cancellationToken);

                    // Also handle move (parent folder change) if needed
                    var newParentDir = Path.GetDirectoryName(matchedNewPath);
                    if (newParentDir is not null)
                    {
                        var newParentRelDir = Path.GetRelativePath(context.LocalFolderPath, newParentDir);
                        if (!string.IsNullOrEmpty(newParentRelDir) &&
                            serverFoldersByRelPath.TryGetValue(newParentRelDir, out var newParentNode))
                        {
                            await _api.MoveAsync(missing.NodeId, newParentNode.NodeId, cancellationToken);
                        }
                    }

                    // Remove pending upload for the new path (the rename replaced it)
                    await _stateDb.RemovePendingOperationByPathAsync(
                        context.StateDatabasePath, matchedNewPath, cancellationToken);

                    // Remove any stale tracking record at the target path before
                    // updating the old record's path. This prevents UNIQUE constraint
                    // violations when a previous delete+create cycle left a stale
                    // FileRecord for the new path.
                    var existingAtTarget = await _stateDb.GetFileRecordAsync(
                        context.StateDatabasePath, matchedNewPath, cancellationToken);
                    if (existingAtTarget is not null)
                    {
                        await _stateDb.RemoveFileRecordAsync(
                            context.StateDatabasePath, matchedNewPath, cancellationToken);
                    }

                    // Update the existing record in-place by changing its LocalPath.
                    // We CANNOT use UpsertFileRecordAsync here because it looks up
                    // records by LocalPath (which has a UNIQUE index). Changing the
                    // path would cause it to INSERT a new row, triggering a constraint
                    // violation. UpdateFileRecordPathAsync updates by NodeId instead.
                    var localModifiedAt = File.Exists(matchedNewPath)
                        ? File.GetLastWriteTimeUtc(matchedNewPath)
                        : default;
                    await _stateDb.UpdateFileRecordPathAsync(
                        context.StateDatabasePath,
                        missing.NodeId,
                        matchedNewPath,
                        missing.ContentHash,
                        localModifiedAt,
                        cancellationToken);

                    renameDetectedCount++;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // Restore the original path before adding to actualDeletions,
                    // since missing.LocalPath was changed to matchedNewPath above
                    // and the fallback should delete the original path.
                    missing.LocalPath = Path.Combine(context.LocalFolderPath, missingRelPath);
                    _logger.LogWarning(ex,
                        "Failed to propagate local rename {OldPath} → {NewPath} to server. " +
                        "Falling back to delete+create.",
                        missingRelPath, newRelPath);
                    actualDeletions.Add(missing);
                }
            }

            if (renameDetectedCount > 0)
            {
                _logger.LogInformation(
                    "Local rename detection: {Count} rename(s) propagated to server in context {ContextId}.",
                    renameDetectedCount, context.Id);
            }

            // Replace missingFiles with only the actual deletions (not renames)
            missingFiles = actualDeletions;
        }

        // ── Mass-deletion safety net ───────────────────────────────────────
        // An unmounted drive, a reassigned home directory, or a sync root that is momentarily
        // unreadable looks exactly like "the user deleted everything". Never push that to the
        // server: a false deletion is unrecoverable for the user.
        var trackedWithNodes = allRecords.Count(r => r.NodeId != Guid.Empty);
        var missingCount = missingFiles.Count(r => r.NodeId != Guid.Empty);
        if (missingCount > 0 && trackedWithNodes > 0)
        {
            // A small library can legitimately be emptied by the user. Only a root that is empty
            // (or mostly empty) while many files were tracked is treated as unavailable.
            var rootLooksEmpty = missingCount >= 20 && newLocalPaths.Count == 0;
            var largeFractionGone = missingCount > 10 && missingCount * 2 > trackedWithNodes;

            if (rootLooksEmpty || largeFractionGone)
            {
                _logger.LogError(
                    "Refusing to propagate {Missing} of {Tracked} tracked file deletions from {Root} " +
                    "(context {ContextId}): the sync root appears empty or unavailable. " +
                    "Restore the folder and sync again; delete files from the server UI if this was intentional.",
                    missingCount, trackedWithNodes, context.LocalFolderPath, context.Id);
                missingFiles = [];
            }
        }

        // Phase 2: Detect deleted directories — queue a single folder-level delete
        // instead of individual file deletes (server cascade handles children).
        var coveredByFolderDelete = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var folderDeletesQueued = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var record in missingFiles)
        {
            var parentDir = Path.GetDirectoryName(record.LocalPath);
            if (parentDir is null || Directory.Exists(parentDir))
                continue; // Parent exists — will need individual file delete

            // Walk up to the highest-level missing ancestor within the sync folder.
            var highestMissing = parentDir;
            var current = Path.GetDirectoryName(parentDir);
            while (current is not null
                && current.Length > context.LocalFolderPath.Length
                && current.StartsWith(context.LocalFolderPath, StringComparison.OrdinalIgnoreCase)
                && !Directory.Exists(current))
            {
                highestMissing = current;
                current = Path.GetDirectoryName(current);
            }

            var folderRelPath = Path.GetRelativePath(context.LocalFolderPath, highestMissing);

            if (folderDeletesQueued.Contains(folderRelPath))
            {
                // Already queued a folder delete for this path — mark file as covered.
                coveredByFolderDelete.Add(record.LocalPath);
                continue;
            }

            // Look up folder NodeId from the server tree.
            if (serverFoldersByRelPath.TryGetValue(folderRelPath, out var folderNode)
                && !queuedDeleteNodeIds.Contains(folderNode.NodeId))
            {
                _logger.LogInformation(
                    "Deleted directory detected, queuing folder deletion: {RelPath} (NodeId={NodeId}).",
                    folderRelPath, folderNode.NodeId);

                await _stateDb.QueueOperationAsync(context.StateDatabasePath,
                    new PendingDelete { LocalPath = highestMissing, NodeId = folderNode.NodeId }, cancellationToken);
                folderDeletesQueued.Add(folderRelPath);
                coveredByFolderDelete.Add(record.LocalPath);
                queued++;
            }
        }

        // Phase 3: Queue individual file deletes for files not covered by a folder delete.
        foreach (var record in missingFiles)
        {
            if (coveredByFolderDelete.Contains(record.LocalPath))
                continue;

            var relPath = Path.GetRelativePath(context.LocalFolderPath, record.LocalPath);
            _logger.LogInformation(
                "Local file deleted, queuing server deletion: {RelPath} (NodeId={NodeId}).",
                relPath, record.NodeId);

            await _stateDb.QueueOperationAsync(context.StateDatabasePath,
                new PendingDelete { LocalPath = record.LocalPath, NodeId = record.NodeId }, cancellationToken);
            queued++;
        }

        scanStopwatch.Stop();
        _logger.LogInformation(
            "ScanLocalDirectory [{ContextId}]: {QueuedCount} queued, {TotalMs}ms total (dbFetch={DbFetchMs}ms, scanLoop={ScanLoopMs}ms, fileEnum={FileEnumMs}ms, totalFiles={FileCount})",
            context.Id, queued, scanStopwatch.ElapsedMilliseconds, dbFetchMs, scanLoopMs - dbFetchMs, fileEnumerationMs - dbFetchMs,
            allRecords.Count + queued);

        return queued;
    }

    private async Task<(int AppliedChanges, SyncTreeNodeResponse Tree)> ApplyRemoteChangesAsync(SyncContext context, CancellationToken cancellationToken)
    {
        // Load stored cursor (null = never synced → server will return full history)
        var cursor = await _stateDb.GetSyncCursorAsync(context.StateDatabasePath, cancellationToken);
        var appliedChanges = 0;

        // Build nodeId → relative-path map once (shared across all pages).
        // When scoped to a remote folder, the tree root is that folder (a path-less anchor).
        var tree = await _api.GetFolderTreeAsync(_serverFolderId, cancellationToken);
        tree = PruneScopedFolderExclusions(tree);
        var pathMap = new Dictionary<Guid, string>();
        BuildPathMap(tree, "", pathMap, isRoot: true);

        // Apply folder size-limit exclusions (skips over-limit folders; prompts for undecided ones).
        ApplySizeLimitExclusions(context, tree);

        // Nodes with a pending local upload (an edit or a rename through the virtual filesystem).
        // Their server-side change entries still carry the pre-rename name/path.
        var pendingUploadNodeIds = (await _stateDb.GetPendingOperationsAsync(context.StateDatabasePath, cancellationToken))
            .OfType<PendingUpload>()
            .Where(u => u.NodeId.HasValue && u.NodeId.Value != Guid.Empty)
            .Select(u => u.NodeId!.Value)
            .ToHashSet();

        // Paginated cursor loop — keeps fetching until HasMore == false
        var hasMore = true;
        while (hasMore)
        {
            var page = await _api.GetChangesSinceAsync(cursor, limit: 500, folderId: _serverFolderId, cancellationToken);
            _logger.LogDebug("Fetched {Count} remote changes (cursor={Cursor}, hasMore={HasMore}).",
                page.Changes.Count, cursor ?? "(none)", page.HasMore);

            // Ensure directories for folder changes before processing file changes
            foreach (var change in page.Changes.Where(c => IsFolderNodeType(c.NodeType) && !c.IsDeleted))
            {
                if (pathMap.TryGetValue(change.NodeId, out var relPath))
                {
                    // Never materialise folders that are excluded from sync. Without this,
                    // ignoring a folder would immediately recreate it locally as empty
                    // directories, undoing the client-side cleanup of the ignored subtree.
                    if (!_selectiveSync.IsIncluded(context.Id, relPath)
                        || IsUnderExcludedScopedFolder(relPath)
                        || IsUnderSizeLimitExclusion(relPath)
                        || _syncIgnore.IsIgnored(relPath))
                    {
                        continue;
                    }

                    // The state-DB-backed view (FUSE) shows a folder from its record, not from a
                    // physical directory — EnsureVirtualFolderRecordsAsync creates the record.
                    // Calling Directory.CreateDirectory here would re-enter the FUSE MkDir
                    // handler and queue a duplicate folder upload for a folder the server
                    // already has.
                    if (VirtualFileMode && VirtualFileProvider?.ViewIsStateDbBacked == true)
                        continue;

                    var dirPath = Path.Combine(context.LocalFolderPath, relPath);

                    // A renamed/moved folder's change entry carries the new name while the local
                    // copy still has the old name. Creating the destination directory here would
                    // make the rename below fail ("directory already exists") on Windows, leaving
                    // an empty folder at the new name and the original folder unrenamed.
                    // Let TryHandleRemoteRenameAsync move the existing directory instead.
                    if (await IsPendingLocalRenameAsync(context, change.NodeId, dirPath, cancellationToken))
                        continue;

                    try
                    {
                        Directory.CreateDirectory(dirPath);
                        _logger.LogDebug("Ensured directory {Path} for folder node {NodeId}.", dirPath, change.NodeId);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        // A name this OS cannot represent must not abort the whole pass: the
                        // cursor would not advance and every later pass would fail at the same node.
                        _logger.LogError(ex,
                            "Skipping remote folder {RelPath} (node {NodeId}): the path cannot be created on this system.",
                            relPath, change.NodeId);
                    }
                }
            }

            foreach (var change in page.Changes)
            {
                cancellationToken.ThrowIfCancellationRequested();

                // The change feed is account-wide: a change inside a subtree owned by a sibling
                // scoped context cannot be resolved against this context's (pruned) tree. It used
                // to fall back to the sync-root path, putting the file in the wrong place.
                if (_scopedFolderExcludedNodeIds.Contains(change.NodeId)
                    || (change.ParentId.HasValue && _scopedFolderExcludedNodeIds.Contains(change.ParentId.Value)))
                {
                    continue;
                }

                string localPath;
                try
                {
                    if (change.IsDeleted)
                    {
                        // A deleted node is absent from the server tree, so its path cannot be
                        // built from pathMap. Resolve it from the tracked record, or — for a
                        // folder delete whose children are tracked but which has no record of its
                        // own — from its parent's path. The name-only fallback (sync root + name)
                        // is deliberately not used here: it can point at a *different*,
                        // still-existing node that reused the name (e.g. a folder deleted and
                        // re-created on the server), and deleting that subtree would wipe live
                        // records. A deletion with neither a record nor a resolvable parent is a
                        // stale change-feed entry with nothing tracked locally.
                        var trackedRecord = await _stateDb.GetFileRecordByNodeIdAsync(
                            context.StateDatabasePath, change.NodeId, cancellationToken);
                        if (trackedRecord is not null)
                        {
                            localPath = ValidatePathWithinSyncRoot(
                                context.LocalFolderPath, trackedRecord.LocalPath);
                        }
                        else if (change.ParentId.HasValue
                                 && pathMap.TryGetValue(change.ParentId.Value, out var deletedParentRel))
                        {
                            localPath = ValidatePathWithinSyncRoot(
                                context.LocalFolderPath,
                                Path.Combine(context.LocalFolderPath, deletedParentRel, change.Name));
                        }
                        else
                        {
                            _logger.LogDebug(
                                "Skipping deletion of untracked node {NodeId} ('{Name}'): no local record and its parent is not in the server tree.",
                                change.NodeId, change.Name);
                            continue;
                        }
                    }
                    else
                    {
                        localPath = await ResolveLocalPathAsync(
                            context,
                            change.NodeId,
                            change.ParentId,
                            change.Name,
                            pathMap,
                            cancellationToken);
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogError(ex,
                        "Skipping remote change {NodeId} ('{Name}'): the local path cannot be resolved on this system.",
                        change.NodeId, change.Name);
                    continue;
                }

                var relativePathForIgnore = Path.GetRelativePath(context.LocalFolderPath, localPath);
                if (!_selectiveSync.IsIncluded(context.Id, relativePathForIgnore))
                    continue;

                if (IsUnderExcludedScopedFolder(relativePathForIgnore))
                {
                    _logger.LogDebug("Skipping remote change {RelPath} for context {ContextId} (owned by a scoped folder).",
                        relativePathForIgnore, context.Id);
                    continue;
                }

                if (IsUnderSizeLimitExclusion(relativePathForIgnore))
                {
                    _logger.LogDebug("Skipping remote change {RelPath} for context {ContextId} (folder over size limit).",
                        relativePathForIgnore, context.Id);
                    continue;
                }

                if (_syncIgnore.IsIgnored(relativePathForIgnore))
                {
                    _logger.LogDebug("Skipping ignored remote change {RelPath} for context {ContextId}.",
                        relativePathForIgnore, context.Id);
                    continue;
                }

                // A pending local upload for this node means a local edit or rename is waiting
                // to be pushed in this pass. The server change still carries the old name/path —
                // applying it here (as a remote rename) would undo the local rename before it
                // is uploaded.
                if (!change.IsDeleted && change.NodeId != Guid.Empty && pendingUploadNodeIds.Contains(change.NodeId))
                {
                    _logger.LogDebug(
                        "Skipping remote change for {NodeId} ('{Name}'): a local upload for this node is pending.",
                        change.NodeId, change.Name);
                    continue;
                }

                // ── Remote rename/move detection ──────────────────────────────────────
                // If the server tree path for this NodeId differs from the local record's
                // path, the file/folder was renamed or moved on the server. Rename locally
                // instead of re-downloading content.
                if (!change.IsDeleted && change.NodeId != Guid.Empty)
                {
                    // Each change is isolated: one file that cannot be written (open in Excel, disk
                    // full, name collision) must not abort the page before the cursor is saved — that
                    // used to freeze sync permanently on the same change.
                    try
                    {
                        var renameHandled = await TryHandleRemoteRenameAsync(
                            context, change.NodeId, pathMap, cancellationToken);
                        if (renameHandled)
                        {
                            appliedChanges++;
                            continue;
                        }
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        _logger.LogError(ex,
                            "Failed to apply remote rename for NodeId={NodeId}; continuing with the page.",
                            change.NodeId);
                        continue;
                    }
                }

                try
                {
                    if (change.IsDeleted)
                    {
                        await HandleRemoteDeletionAsync(context, localPath, change.NodeId, cancellationToken);
                        appliedChanges++;
                    }
                    else if (IsFileNodeType(change.NodeType))
                    {
                        await HandleRemoteUpdateAsync(context, localPath, change, cancellationToken);
                        appliedChanges++;
                    }
                    else if (IsSymlinkNodeType(change.NodeType) && change.LinkTarget is not null)
                    {
                        await HandleRemoteSymlinkAsync(context, localPath, change, cancellationToken);
                        appliedChanges++;
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogError(ex,
                        "Failed to apply remote change for {RelPath} (NodeId={NodeId}); continuing with the page.",
                        localPath, change.NodeId);

                    // The change feed will not replay this entry. Queue the download so the next
                    // pass retries it instead of the local copy silently keeping the old bytes.
                    // Files-on-demand must not do this: the path lives inside the mount, so the
                    // download would be written through the provider's own create/rename handlers
                    // (EIO + a bogus upload of a .dnctmp file). The reconciliation pass at the end
                    // of this sync pass re-creates the placeholder from the server tree instead.
                    if (!VirtualFileMode && !change.IsDeleted && IsFileNodeType(change.NodeType))
                    {
                        try
                        {
                            await _stateDb.QueueOperationAsync(
                                context.StateDatabasePath,
                                new PendingDownload { LocalPath = localPath, NodeId = change.NodeId },
                                cancellationToken);
                        }
                        catch (Exception queueEx) when (queueEx is not OperationCanceledException)
                        {
                            _logger.LogWarning(queueEx,
                                "Could not queue a retry for failed remote change {NodeId}.", change.NodeId);
                        }
                    }
                }
            }

            // Persist cursor after each page for crash resilience — if interrupted mid-sync
            // the next run resumes from the last successfully processed page.
            if (page.NextCursor is not null)
            {
                cursor = page.NextCursor;
                await _stateDb.UpdateSyncCursorAsync(context.StateDatabasePath, cursor, cancellationToken);
            }

            hasMore = page.HasMore;
        }

        // Tree-based reconciliation: walk the full server tree and queue downloads
        // for any files that exist on the server but are missing locally.
        // This handles files missed by the change feed (e.g. after state.db wipe
        // when the cursor has already advanced past their change entries).
        var reconciled = await ReconcileServerTreeAsync(context, tree, pathMap, cancellationToken);
        appliedChanges += reconciled;

        return (appliedChanges, tree);
    }

    /// <summary>
    /// Computes the folders excluded by the folder size limit for this sync pass and raises
    /// <see cref="SizeLimitDecisionRequested"/> for over-limit folders without a stored decision.
    /// </summary>
    private void ApplySizeLimitExclusions(SyncContext context, SyncTreeNodeResponse tree)
    {
        _sizeLimitExcludedPaths.Clear();
        if (!SizeLimitEnabled)
            return;

        var exclusions = SyncFolderSizePlanner.PlanExclusions(tree, MaxFolderSizeBytes);
        if (exclusions.Count == 0)
            return;

        var existingRules = _selectiveSync.GetRules(context.Id);

        foreach (var relativePath in exclusions)
        {
            var normalized = NormalizeRelativePath(relativePath);
            var rule = existingRules.FirstOrDefault(r => r.Source == "SizeLimit"
                && string.Equals(NormalizeRelativePath(r.FolderPath), normalized, StringComparison.OrdinalIgnoreCase));

            if (rule is not null)
            {
                // Decided: skip only if the user chose to exclude.
                if (!rule.IsInclude)
                    _sizeLimitExcludedPaths.Add(normalized);
                continue;
            }

            // Undecided — skip this pass and prompt the user.
            _sizeLimitExcludedPaths.Add(normalized);
            SizeLimitDecisionRequested?.Invoke(this, new SizeLimitDecisionRequestedEventArgs
            {
                RelativePath = relativePath,
                SizeBytes = ComputeFolderSize(tree, relativePath),
                LimitBytes = MaxFolderSizeBytes,
            });
        }
    }

    /// <summary>Returns true when <paramref name="relativePath"/> is under a size-limit-excluded folder.</summary>
    private bool IsUnderSizeLimitExclusion(string relativePath)
    {
        if (_sizeLimitExcludedPaths.Count == 0)
            return false;

        var normalized = NormalizeRelativePath(relativePath);
        if (_sizeLimitExcludedPaths.Contains(normalized))
            return true;

        var comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        return _sizeLimitExcludedPaths.Any(ex => normalized.StartsWith(ex + "/", comparison));
    }

    private static string NormalizeRelativePath(string path) => path.Replace('\\', '/').Trim('/');

    private static long ComputeFolderSize(SyncTreeNodeResponse tree, string relativePath)
    {
        var node = tree;
        foreach (var segment in relativePath.Split('/'))
        {
            if (node is null)
                return 0;
            node = node.Children.FirstOrDefault(c => string.Equals(c.Name, segment, StringComparison.OrdinalIgnoreCase));
        }

        return node is null ? 0 : SumNode(node);
    }

    private static long SumNode(SyncTreeNodeResponse node)
    {
        long total = node.Size;
        foreach (var child in node.Children)
        {
            total += SumNode(child);
        }

        return total;
    }

    /// <summary>
    /// Walks the server tree and queues downloads for files that exist on the server
    /// but are missing locally. Also detects tracked local files whose NodeIds are
    /// absent from the server tree (remote deletions missed by the change feed) and
    /// removes them locally. This ensures subdirectory files are synced even when
    /// the change feed cursor has advanced past their entries.
    /// </summary>
    private async Task<int> ReconcileServerTreeAsync(
        SyncContext context,
        SyncTreeNodeResponse tree,
        Dictionary<Guid, string> pathMap,
        CancellationToken cancellationToken)
    {
        var serverFiles = new Dictionary<string, SyncTreeNodeResponse>(StringComparer.OrdinalIgnoreCase);
        BuildServerFileMap(tree, "", serverFiles, isRoot: true);

        // All tracked records: used to create missing physical folders and for reverse
        // reconciliation below.
        var allRecords = await _stateDb.GetAllFileRecordsAsync(context.StateDatabasePath, cancellationToken);

        if (VirtualFileMode)
        {
            await EnsureVirtualFolderRecordsAsync(context, tree, cancellationToken);
        }
        else
        {
            await EnsurePhysicalServerFolders(context, tree, allRecords, cancellationToken);
        }

        // Build a set of all server node IDs (files + folders) for reverse-reconciliation.
        var serverNodeIds = new HashSet<Guid>();
        CollectAllServerNodeIds(tree, serverNodeIds);

        // Load pending delete node IDs so we don't re-download files the user just deleted locally.
        var pendingDeleteNodeIds = await _stateDb.GetPendingDeleteNodeIdsAsync(context.StateDatabasePath, cancellationToken);

        // Nodes with a pending local upload (local edit or rename). Looking them up by their old
        // server path would rename the local record back before the upload has run.
        var pendingUploadNodeIds = (await _stateDb.GetPendingOperationsAsync(context.StateDatabasePath, cancellationToken))
            .OfType<PendingUpload>()
            .Where(u => u.NodeId.HasValue && u.NodeId.Value != Guid.Empty)
            .Select(u => u.NodeId!.Value)
            .ToHashSet();

        var reconciled = 0;
        foreach (var (relativePath, serverNode) in serverFiles)
        {
            cancellationToken.ThrowIfCancellationRequested();

            string localPath;
            try
            {
                // The path is built from server-supplied node names. A hostile or compromised server
                // could return a name containing ".." or a rooted path; never let it escape the root.
                localPath = ValidatePathWithinSyncRoot(
                    context.LocalFolderPath, Path.Combine(context.LocalFolderPath, relativePath));
            }
            catch (InvalidOperationException ex)
            {
                _logger.LogWarning(ex,
                    "Skipping server node {NodeId} because its name resolves outside the sync root.",
                    serverNode.NodeId);
                continue;
            }

            if (!_selectiveSync.IsIncluded(context.Id, relativePath))
                continue;

            if (IsUnderSizeLimitExclusion(relativePath))
                continue;

            if (_syncIgnore.IsIgnored(relativePath))
                continue;

            if (VirtualFileMode)
            {
                // A pending local delete or upload is already being pushed in this pass — do not
                // recreate the placeholder, or reset the record's path back to the server's
                // (pre-rename) path.
                if (pendingDeleteNodeIds.Contains(serverNode.NodeId)
                    || pendingUploadNodeIds.Contains(serverNode.NodeId))
                {
                    continue;
                }

                if (await UpsertVirtualPlaceholderAsync(context, localPath, relativePath, serverNode, cancellationToken))
                    reconciled++;
                continue;
            }

            // Skip if the file already exists locally.
            if (File.Exists(localPath))
                continue;

            // Skip if a delete operation is pending for this node — the user deleted it locally
            // and we should not re-download it before the delete is sent to the server.
            if (pendingDeleteNodeIds.Contains(serverNode.NodeId))
                continue;

            // Skip when we already have a valid state DB record for this node.
            // If the record exists but the file is missing on disk, this is a local deletion —
            // don't remove the record or re-download. ScanLocalDirectoryAsync will detect the
            // missing file via the intact record and queue a PendingDelete to propagate to the server.
            var existingRecord = await _stateDb.GetFileRecordByNodeIdAsync(
                context.StateDatabasePath, serverNode.NodeId, cancellationToken);
            if (existingRecord is not null)
            {
                if (File.Exists(existingRecord.LocalPath))
                    continue;

                if (existingRecord.HydrationState != HydrationState.CloudOnly)
                {
                    _logger.LogDebug(
                        "Tracked file missing locally (likely user-deleted), skipping re-download: NodeId={NodeId}, Path={Path}.",
                        serverNode.NodeId,
                        existingRecord.LocalPath);
                    continue;
                }

                // CloudOnly records are leftover virtual-mode metadata — the file was never
                // physically present, so fall through to the normal download path.
            }

            // Avoid immediate requeue churn for files that recently failed with terminal not-found.
            var hasRecentTerminalFailure = await _stateDb.HasRecentTerminalDownloadFailureAsync(
                context.StateDatabasePath,
                serverNode.NodeId,
                localPath,
                cancellationToken);
            if (hasRecentTerminalFailure)
            {
                _logger.LogDebug(
                    "Skipping tree reconciliation requeue for {RelPath} (NodeId={NodeId}) due to recent terminal download failure.",
                    relativePath,
                    serverNode.NodeId);
                continue;
            }

            _logger.LogInformation(
                "Server file missing locally, queuing download: {RelPath} (NodeId={NodeId}).",
                relativePath, serverNode.NodeId);

            await _stateDb.QueueOperationAsync(context.StateDatabasePath,
                new PendingDownload { LocalPath = localPath, NodeId = serverNode.NodeId, PosixMode = serverNode.PosixMode },
                cancellationToken);
            reconciled++;
        }

        if (reconciled > 0)
            _logger.LogInformation(
                "Tree reconciliation queued {Count} missing file(s) for download in context {ContextId}.",
                reconciled, context.Id);

        // ── Reverse reconciliation: detect remote deletions missed by change feed ──
        // Walk all tracked records and find ones whose NodeId is no longer in the server tree.
        // These represent files/folders deleted on the server after the cursor advanced past
        // the deletion event (e.g. long offline period, state.db kept but cursor stale).
        var remoteDeleteCount = 0;

        // A tree with no nodes at all, while records are still tracked, is a failed or partial
        // fetch — not "the user deleted everything". The local scan has a mass-deletion guard;
        // this path had none, and an empty tree would have deleted every synced file.
        if (serverNodeIds.Count == 0 && allRecords.Count > 0)
        {
            _logger.LogError(
                "Skipping reverse reconciliation for context {ContextId}: the server tree has no nodes but {Count} local record(s) are tracked.",
                context.Id, allRecords.Count);
            return reconciled;
        }

        // Collect directories that need deletion (defer deletion until after record cleanup).
        var directoriesToDelete = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var record in allRecords)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (record.NodeId == Guid.Empty)
                continue;

            // If the server still has this NodeId, the file is not remotely deleted.
            if (serverNodeIds.Contains(record.NodeId))
                continue;

            // Skip if a delete is already pending (user already deleted locally).
            if (pendingDeleteNodeIds.Contains(record.NodeId))
                continue;

            // Never act on files outside the selected/size-limited/ignored part of the tree.
            // The scoped-exclusion cleanup removes their records, and a record left behind here
            // would otherwise be deleted from disk on the next pass.
            var recordRelativePath = Path.GetRelativePath(context.LocalFolderPath, record.LocalPath);
            if (!_selectiveSync.IsIncluded(context.Id, recordRelativePath)
                || IsUnderExcludedScopedFolder(recordRelativePath)
                || IsUnderSizeLimitExclusion(recordRelativePath)
                || _syncIgnore.IsIgnored(recordRelativePath))
            {
                continue;
            }

            if (!File.Exists(record.LocalPath))
            {
                // File is gone locally AND on server — just clean up the stale record.
                await _stateDb.RemoveFileRecordAsync(context.StateDatabasePath, record.LocalPath, cancellationToken);
                _logger.LogDebug(
                    "Cleaned up stale record for remotely-deleted file: {Path} (NodeId={NodeId}).",
                    record.LocalPath, record.NodeId);
                continue;
            }

            // The change feed can deliver a brand-new file before the tree snapshot used for this
            // pass includes it. Ask the server directly before acting on the missing NodeId: a node
            // that still resolves is only absent from a stale snapshot — deleting the local file
            // here would propagate that deletion back to the server.
            try
            {
                var liveNode = await _api.GetNodeAsync(record.NodeId, cancellationToken);
                if (liveNode is not null)
                {
                    _logger.LogDebug(
                        "Node {NodeId} ({Path}) is missing from the tree snapshot but still exists on the server; keeping the local file.",
                        record.NodeId, record.LocalPath);
                    continue;
                }
            }
            catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
            {
                // Confirmed deleted on the server — fall through to the local reconciliation.
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // A failed probe must never authorise a delete.
                _logger.LogDebug(ex, "Could not confirm remote deletion of {NodeId}; keeping the local file.", record.NodeId);
                continue;
            }

            // The state-DB-backed view (FUSE) synthesises the entry from its record — there is no
            // local content behind it. The mtime/hash comparison below would read through the
            // mount (hydrating a node the server already deleted) and then mistake the failed
            // read for a local modification. Dropping the record removes the entry, and nothing
            // is re-uploaded.
            if (VirtualFileMode && VirtualFileProvider?.ViewIsStateDbBacked == true)
            {
                await _stateDb.RemoveFileRecordAsync(context.StateDatabasePath, record.LocalPath, cancellationToken);
                _logger.LogDebug(
                    "Removed record for remotely-deleted node {NodeId} ({Path}) from the virtual view.",
                    record.NodeId, record.LocalPath);
                remoteDeleteCount++;
                continue;
            }

            // File exists locally but is gone from server.
            // IsLocallyModified uses mtime which can give false positives (e.g., backup tools,
            // file managers touching mtime). Use content hash comparison for definitive check.
            // A cloud-only placeholder is metadata only: reading it to hash would hydrate it
            // (and the server copy is already gone) — treat it as unmodified and delete it.
            var isCloudOnlyPlaceholder = VirtualFileMode && record.HydrationState == HydrationState.CloudOnly;
            var isContentModified = false;
            if (!isCloudOnlyPlaceholder && IsLocallyModified(record, record.LocalPath) && !string.IsNullOrEmpty(record.ContentHash))
            {
                try
                {
                    var currentHash = await ComputeFileHashAsync(record.LocalPath, cancellationToken);
                    isContentModified = !string.Equals(currentHash, record.ContentHash, StringComparison.OrdinalIgnoreCase);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // A hash we could not compute must never be read as "unchanged": that sends
                    // the file into the delete branch below. Keep it and let the scan re-upload it.
                    _logger.LogWarning(ex,
                        "Could not compute hash for {Path}; keeping the local file.", record.LocalPath);
                    isContentModified = true;
                }
            }

            if (isContentModified)
            {
                // Genuine conflict: file content changed locally after remote deletion.
                // Keep local file but clear the stale NodeId so ScanLocalDirectoryAsync
                // will treat it as a brand-new file and re-upload to the server.
                _logger.LogWarning(
                    "Remote deleted {NodeId} but local file was genuinely modified (content hash differs). Keeping local: {Path}.",
                    record.NodeId, record.LocalPath);
                await _stateDb.RemoveFileRecordAsync(context.StateDatabasePath, record.LocalPath, cancellationToken);
            }
            else
            {
                // No conflict — delete local file and clean up record.
                try
                {
                    File.Delete(record.LocalPath);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // A file held open by another program must not abort the whole reconciliation.
                    // Keep the record so the next pass retries the delete.
                    _logger.LogWarning(
                        ex,
                        "Could not delete locally-deleted file {Path}; will retry on the next pass.",
                        record.LocalPath);
                    continue;
                }

                await _stateDb.RemoveFileRecordAsync(context.StateDatabasePath, record.LocalPath, cancellationToken);
                _logger.LogDebug(
                    "Deleted local file {Path} (remote deletion detected via tree reconciliation).", record.LocalPath);

                // Track parent directory for potential cleanup.
                var parentDir = Path.GetDirectoryName(record.LocalPath);
                if (parentDir is not null && parentDir.StartsWith(context.LocalFolderPath, StringComparison.OrdinalIgnoreCase)
                    && parentDir.Length > context.LocalFolderPath.Length)
                {
                    directoriesToDelete.Add(parentDir);
                }

                remoteDeleteCount++;
            }
        }

        // Clean up empty directories left behind by remote deletions (bottom-up).
        var sortedDirs = directoriesToDelete.OrderByDescending(d => d.Length);
        foreach (var dir in sortedDirs)
        {
            try
            {
                if (Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any())
                {
                    Directory.Delete(dir);
                    _logger.LogDebug("Removed empty directory after remote deletion: {Path}.", dir);
                }
            }
            catch (IOException ex)
            {
                _logger.LogDebug("Could not remove directory {Path}: {Error}", dir, ex.Message);
            }
        }

        if (remoteDeleteCount > 0)
            _logger.LogInformation(
                "Reverse tree reconciliation deleted {Count} local file(s) removed from server in context {ContextId}.",
                remoteDeleteCount, context.Id);

        return reconciled;
    }

    /// <summary>
    /// Creates lightweight directory records so the virtual filesystem can resolve folders with
    /// <c>stat</c> (file listing already works from the child paths).
    /// </summary>
    private async Task EnsureVirtualFolderRecordsAsync(
        SyncContext context,
        SyncTreeNodeResponse tree,
        CancellationToken cancellationToken)
    {
        var allRecords = await _stateDb.GetAllFileRecordsAsync(context.StateDatabasePath, cancellationToken);
        var knownNodeIds = allRecords.Select(r => r.NodeId).ToHashSet();

        var folders = new List<(string RelativePath, SyncTreeNodeResponse Node)>();
        CollectFolderNodes(tree, "", folders, isRoot: true);

        foreach (var (relativePath, node) in folders)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (node.NodeId == Guid.Empty || knownNodeIds.Contains(node.NodeId))
                continue;

            if (!_selectiveSync.IsIncluded(context.Id, relativePath)
                || IsUnderExcludedScopedFolder(relativePath)
                || IsUnderSizeLimitExclusion(relativePath)
                || _syncIgnore.IsIgnored(relativePath))
            {
                continue;
            }

            string localPath;
            try
            {
                localPath = ValidatePathWithinSyncRoot(
                    context.LocalFolderPath, Path.Combine(context.LocalFolderPath, relativePath));
            }
            catch (InvalidOperationException ex)
            {
                _logger.LogWarning(ex,
                    "Skipping virtual folder {NodeId} because its name resolves outside the sync root.",
                    node.NodeId);
                continue;
            }

            await _stateDb.UpsertFileRecordAsync(context.StateDatabasePath, new LocalFileRecord
            {
                LocalPath = localPath,
                NodeId = node.NodeId,
                SyncStateTag = "Directory",
                HydrationState = HydrationState.CloudOnly,
                LastSyncedAt = DateTime.UtcNow,
                LocalModifiedAt = DateTime.UtcNow,
            }, cancellationToken);

            knownNodeIds.Add(node.NodeId);
        }
    }

    /// <summary>
    /// Creates the local directory for every synced folder in the server tree (physical mode).
    /// Folder creations only reach the client through the change feed, and the feed is replayed
    /// from whatever cursor the client has — after a cursor reset the server-side device cursor
    /// recovery jumps straight to "now", so folders (especially empty ones) would never appear
    /// locally. The tree is the complete source of the folder structure, so the reconciliation
    /// pass materialises it.
    /// </summary>
    private async Task EnsurePhysicalServerFolders(
        SyncContext context,
        SyncTreeNodeResponse tree,
        IReadOnlyList<LocalFileRecord> allRecords,
        CancellationToken cancellationToken)
    {
        var folders = new List<(string RelativePath, SyncTreeNodeResponse Node)>();
        CollectFolderNodes(tree, "", folders, isRoot: true);
        if (folders.Count == 0)
            return;

        // Folders that hold (or are) a record that was physically materialised — anything but a
        // cloud-only placeholder. If such a folder is missing on disk now, the user deleted it
        // locally; leave it to the scan so the deletion propagates as a folder-level
        // PendingDelete instead of re-creating it from the tree.
        var foldersWithPhysicalContent = new HashSet<string>(
            OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (var record in allRecords)
        {
            if (record.HydrationState == HydrationState.CloudOnly)
                continue;

            // Start at the record path itself: a directory record names its folder directly, and a
            // file record's path is harmless here (it never equals a folder path).
            for (var dir = record.LocalPath;
                 !string.IsNullOrEmpty(dir) && IsPathWithinSyncRoot(context.LocalFolderPath, dir);
                 dir = Path.GetDirectoryName(dir))
            {
                if (!foldersWithPhysicalContent.Add(dir))
                    break; // this path and its ancestors were added by an earlier record
            }
        }

        foreach (var (relativePath, node) in folders)
        {
            if (!_selectiveSync.IsIncluded(context.Id, relativePath)
                || IsUnderExcludedScopedFolder(relativePath)
                || IsUnderSizeLimitExclusion(relativePath)
                || _syncIgnore.IsIgnored(relativePath))
            {
                continue;
            }

            string localPath;
            try
            {
                localPath = ValidatePathWithinSyncRoot(
                    context.LocalFolderPath, Path.Combine(context.LocalFolderPath, relativePath));
            }
            catch (InvalidOperationException ex)
            {
                _logger.LogWarning(ex,
                    "Skipping server folder '{RelativePath}' because its name resolves outside the sync root.",
                    relativePath);
                continue;
            }

            if (Directory.Exists(localPath) || foldersWithPhysicalContent.Contains(localPath))
                continue;

            try
            {
                Directory.CreateDirectory(localPath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // A folder name this OS cannot represent must not abort the sync pass.
                _logger.LogWarning(ex,
                    "Could not create local folder {Path} for server folder '{RelativePath}'.",
                    localPath, relativePath);
                continue;
            }

            _logger.LogDebug("Ensured server folder {Path}.", localPath);

            // Record the folder as physically present: a later deletion of this (possibly empty)
            // folder must propagate as a folder-level PendingDelete — without the record the next
            // pass would see only a cloud-only placeholder and create the directory again.
            if (node.NodeId != Guid.Empty)
            {
                await _stateDb.UpsertFileRecordAsync(context.StateDatabasePath, new LocalFileRecord
                {
                    LocalPath = localPath,
                    NodeId = node.NodeId,
                    SyncStateTag = "Directory",
                    HydrationState = HydrationState.Hydrated,
                    LastSyncedAt = DateTime.UtcNow,
                    LocalModifiedAt = DateTime.UtcNow,
                }, cancellationToken);
            }
        }
    }

    private static void CollectFolderNodes(
        SyncTreeNodeResponse node,
        string parentPath,
        List<(string RelativePath, SyncTreeNodeResponse Node)> result,
        bool isRoot)
    {
        var currentPath = isRoot
            ? ""
            : string.IsNullOrEmpty(parentPath)
                ? node.Name
                : Path.Combine(parentPath, node.Name).Replace('\\', '/');

        if (!isRoot && node.NodeId != Guid.Empty && IsFolderNodeType(node.NodeType))
            result.Add((currentPath, node));

        foreach (var child in node.Children)
            CollectFolderNodes(child, currentPath, result, isRoot: false);
    }

    /// <summary>
    /// Creates or refreshes a files-on-demand placeholder for a server file. Hydrated content is
    /// never discarded here — only metadata (size, hash, path) is refreshed.
    /// </summary>
    private async Task<bool> UpsertVirtualPlaceholderAsync(
        SyncContext context,
        string localPath,
        string relativePath,
        SyncTreeNodeResponse serverNode,
        CancellationToken cancellationToken)
    {
        var existing = await _stateDb.GetFileRecordByNodeIdAsync(
            context.StateDatabasePath, serverNode.NodeId, cancellationToken);

        if (existing is not null)
        {
            var pathComparison = OperatingSystem.IsWindows()
                ? StringComparison.OrdinalIgnoreCase
                : StringComparison.Ordinal;

            var metadataChanged = !string.Equals(existing.LocalPath, localPath, pathComparison)
                || existing.FileSize != serverNode.Size
                || existing.HydrationState == HydrationState.CloudOnly
                    && !string.Equals(existing.ContentHash, serverNode.ContentHash, StringComparison.OrdinalIgnoreCase);

            if (!metadataChanged)
                return false;

            if (!string.Equals(existing.LocalPath, localPath, pathComparison))
            {
                // Rename the row by NodeId first. UpsertFileRecordAsync looks records up by
                // LocalPath, so a record whose path was already changed would miss the row and
                // INSERT a duplicate primary key ("UNIQUE constraint failed: FileRecords.Id").
                await _stateDb.UpdateFileRecordPathAsync(
                    context.StateDatabasePath,
                    existing.NodeId,
                    localPath,
                    existing.ContentHash,
                    existing.LocalModifiedAt,
                    cancellationToken);
            }

            existing.LocalPath = localPath;
            existing.FileSize = serverNode.Size;
            if (existing.HydrationState == HydrationState.CloudOnly)
                existing.ContentHash = serverNode.ContentHash;

            await _stateDb.UpsertFileRecordAsync(context.StateDatabasePath, existing, cancellationToken);
            return false;
        }

        // Real content behind the mount (e.g. a hydrated copy) — leave it alone.
        if (File.Exists(localPath))
            return false;

        await _stateDb.UpsertFileRecordAsync(context.StateDatabasePath, new LocalFileRecord
        {
            LocalPath = localPath,
            NodeId = serverNode.NodeId,
            ContentHash = serverNode.ContentHash,
            FileSize = serverNode.Size,
            SyncStateTag = "Synced",
            HydrationState = HydrationState.CloudOnly,
            LastSyncedAt = DateTime.UtcNow,
            // The placeholder is created with the server's UpdatedAt as its last-write time, so the
            // record must carry that same instant. Recording "now" made IsLocallyModified report
            // every cloud-only placeholder as a local edit whenever the platform could not answer
            // the in-sync probe.
            LocalModifiedAt = SyncTime.ToUtc(serverNode.UpdatedAt),
            PosixMode = serverNode.PosixMode,
            LinkTarget = serverNode.LinkTarget,
        }, cancellationToken);

        _logger.LogDebug(
            "FilesOnDemand: created placeholder for {RelPath} (NodeId={NodeId}, {Size} bytes).",
            relativePath, serverNode.NodeId, serverNode.Size);
        return true;
    }

    private async Task HandleRemoteDeletionAsync(SyncContext context, string localPath, Guid nodeId, CancellationToken cancellationToken)
    {
        // A deletion is sometimes resolved by name (parent path + name) for a node that was never
        // tracked locally. If the path is owned by a different node now — the server deleted and
        // re-created it — acting on this deletion would destroy that node's live content/records.
        var recordAtPath = await _stateDb.GetFileRecordAsync(context.StateDatabasePath, localPath, cancellationToken);
        if (recordAtPath is not null && recordAtPath.NodeId != nodeId)
        {
            _logger.LogDebug(
                "Ignoring remote deletion of {NodeId} at {Path}: the path now belongs to node {OtherNodeId}.",
                nodeId, localPath, recordAtPath.NodeId);
            return;
        }

        if (File.Exists(localPath))
        {
            var localRecord = await _stateDb.GetFileRecordAsync(context.StateDatabasePath, localPath, cancellationToken);
            if (localRecord is null)
            {
                // The remote-change pass runs before the local scan, so a file created since the last
                // scan has no record yet. Deleting it here would destroy unsynced work; leave it for
                // the scan to upload.
                _logger.LogWarning(
                    "Remote deleted {NodeId} but {Path} is not tracked locally. Keeping the local file.",
                    nodeId, localPath);
            }
            else if (!(VirtualFileMode && localRecord.HydrationState == HydrationState.CloudOnly)
                     && IsLocallyModified(localRecord, localPath))
            {
                // Local file was modified after deletion on server — keep it
                _logger.LogWarning("Remote deleted {NodeId} but local file was modified. Keeping local.", nodeId);
                await _stateDb.QueueOperationAsync(context.StateDatabasePath,
                    new PendingUpload { LocalPath = localPath, NodeId = nodeId }, cancellationToken);
            }
            else if (VirtualFileMode && VirtualFileProvider?.ViewIsStateDbBacked == true)
            {
                // The mount's view is synthesised from the state DB: dropping the record removes
                // the entry. Deleting the path through the filesystem would re-enter the
                // provider's own delete handler and queue a server deletion that bounces back
                // (404) for the node the server already removed.
                await _stateDb.RemoveFileRecordAsync(context.StateDatabasePath, localPath, cancellationToken);
                _logger.LogDebug("Removed record for remotely deleted file {Path}.", localPath);
            }
            else
            {
                File.Delete(localPath);
                await _stateDb.RemoveFileRecordAsync(context.StateDatabasePath, localPath, cancellationToken);
                _logger.LogDebug("Deleted local file {Path} (remote deletion).", localPath);
            }
        }
        else if (Directory.Exists(localPath))
        {
            // Folder deleted on server — check for locally-modified files before removing.
            var hasLocallyModified = false;
            var allRecords = await _stateDb.GetAllFileRecordsAsync(context.StateDatabasePath, cancellationToken);
            var childRecords = allRecords
                .Where(r => r.LocalPath.StartsWith(localPath + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                .ToList();

            foreach (var childRecord in childRecords)
            {
                // A cloud-only placeholder is metadata only — never a local edit.
                if (VirtualFileMode && childRecord.HydrationState == HydrationState.CloudOnly)
                    continue;

                if (File.Exists(childRecord.LocalPath) && IsLocallyModified(childRecord, childRecord.LocalPath))
                {
                    hasLocallyModified = true;
                    _logger.LogWarning(
                        "Remote deleted folder {NodeId} contains locally-modified file {Path}. Keeping folder.",
                        nodeId, childRecord.LocalPath);
                    break;
                }
            }

            // Untracked files (for example photos dragged in while the client was closed) are not
            // in the state database yet. The remote-change pass runs before the local scan, so a
            // recursive delete here would silently destroy them.
            if (!hasLocallyModified)
            {
                var trackedPaths = childRecords
                    .Select(r => Path.GetFullPath(r.LocalPath))
                    .ToHashSet(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

                try
                {
                    foreach (var file in Directory.EnumerateFiles(localPath, "*", SearchOption.AllDirectories))
                    {
                        if (!trackedPaths.Contains(Path.GetFullPath(file)))
                        {
                            hasLocallyModified = true;
                            _logger.LogWarning(
                                "Remote deleted folder {NodeId} contains untracked file {Path}. Keeping folder.",
                                nodeId, file);
                            break;
                        }
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // If the directory cannot be enumerated, keep it rather than risk deleting
                    // files we could not inspect.
                    hasLocallyModified = true;
                    _logger.LogWarning(ex,
                        "Could not enumerate {Path} before remote folder deletion; keeping folder.", localPath);
                }
            }

            if (hasLocallyModified)
            {
                // Re-upload the entire folder — user's local changes win.
                foreach (var childRecord in childRecords)
                {
                    if (File.Exists(childRecord.LocalPath))
                    {
                        await _stateDb.QueueOperationAsync(context.StateDatabasePath,
                            new PendingUpload { LocalPath = childRecord.LocalPath, NodeId = childRecord.NodeId },
                            cancellationToken);
                    }
                }
            }
            else
            {
                // No conflicts — delete local directory and clean up all child records.
                try
                {
                    if (VirtualFileMode && VirtualFileProvider?.ViewIsStateDbBacked == true)
                    {
                        // State-DB-backed view (FUSE): dropping the records removes the directory
                        // entry; Directory.Delete would re-enter the provider's delete handler and
                        // queue server deletions that bounce back (404).
                        await _stateDb.RemoveFileRecordsUnderPathAsync(context.StateDatabasePath, localPath, cancellationToken);
                        await _stateDb.RemoveFileRecordAsync(context.StateDatabasePath, localPath, cancellationToken);
                        _logger.LogDebug("Removed records for remotely deleted directory {Path}.", localPath);
                    }
                    else
                    {
                        Directory.Delete(localPath, recursive: true);
                        await _stateDb.RemoveFileRecordsUnderPathAsync(context.StateDatabasePath, localPath, cancellationToken);
                        _logger.LogDebug("Deleted local directory {Path} (remote deletion).", localPath);
                    }
                }
                catch (IOException ex)
                {
                    _logger.LogWarning(ex, "Could not delete local directory {Path} during remote deletion handling.", localPath);
                }
            }
        }
        else
        {
            // Nothing on disk — a cloud-only placeholder (or a record whose content was never
            // materialised). Drop the tracking record so the node disappears from the virtual view.
            var orphaned = await _stateDb.GetFileRecordByNodeIdAsync(
                context.StateDatabasePath, nodeId, cancellationToken);
            if (orphaned is not null)
            {
                await _stateDb.RemoveFileRecordAsync(
                    context.StateDatabasePath, orphaned.LocalPath, cancellationToken);
                _logger.LogDebug(
                    "Removed record for remotely deleted file {Path} (no local content).", orphaned.LocalPath);
            }
        }
    }

    private async Task HandleRemoteSymlinkAsync(SyncContext context, string localPath, Api.SyncChangeResponse change, CancellationToken cancellationToken)
    {
        var localRecord = await _stateDb.GetFileRecordAsync(context.StateDatabasePath, localPath, cancellationToken);
        if (localRecord?.LinkTarget == change.LinkTarget)
            return; // Already up to date

        if (VirtualFileMode)
        {
            // Files-on-demand: the mount synthesises the entry (including its link target) from
            // the state DB, so the link target is just metadata. Queuing a download here would
            // write into the mount through its own create handler.
            await _stateDb.UpsertFileRecordAsync(context.StateDatabasePath, new LocalFileRecord
            {
                LocalPath = localPath,
                NodeId = change.NodeId,
                ContentHash = change.ContentHash,
                FileSize = change.Size,
                SyncStateTag = "Synced",
                HydrationState = HydrationState.CloudOnly,
                LinkTarget = change.LinkTarget,
                PosixMode = change.PosixMode,
                LastSyncedAt = DateTime.UtcNow,
                LocalModifiedAt = SyncTime.ToUtc(change.UpdatedAt),
            }, cancellationToken);
            return;
        }

        await _stateDb.QueueOperationAsync(context.StateDatabasePath,
            new PendingDownload { LocalPath = localPath, NodeId = change.NodeId, LinkTarget = change.LinkTarget }, cancellationToken);
    }

    /// <summary>
    /// Returns <see langword="true"/> when a tracked record for <paramref name="nodeId"/> still
    /// points at a different existing local directory than <paramref name="targetPath"/> — i.e.
    /// the server renamed or moved this folder and the local directory is about to be moved by
    /// <see cref="TryHandleRemoteRenameAsync"/>.
    /// </summary>
    private async Task<bool> IsPendingLocalRenameAsync(
        SyncContext context,
        Guid nodeId,
        string targetPath,
        CancellationToken cancellationToken)
    {
        var record = await _stateDb.GetFileRecordByNodeIdAsync(
            context.StateDatabasePath, nodeId, cancellationToken);
        if (record is null)
            return false;

        var comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        if (string.Equals(record.LocalPath, targetPath, comparison))
            return false;

        return Directory.Exists(record.LocalPath);
    }

    /// <summary>
    /// Detects and applies remote renames/moves by comparing the server tree path
    /// against the local record's tracked path for the given NodeId.
    /// </summary>
    /// <param name="context">The sync context.</param>
    /// <param name="nodeId">The server-side NodeId to check.</param>
    /// <param name="pathMap">The NodeId → relative-path map built from the server tree.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns><see langword="true"/> if a rename was detected and applied; <see langword="false"/> otherwise.</returns>
    private async Task<bool> TryHandleRemoteRenameAsync(
        SyncContext context,
        Guid nodeId,
        Dictionary<Guid, string> pathMap,
        CancellationToken cancellationToken)
    {
        var localRecord = await _stateDb.GetFileRecordByNodeIdAsync(
            context.StateDatabasePath, nodeId, cancellationToken);
        if (localRecord is null)
            return false; // Not tracked locally — not a local rename

        if (!pathMap.TryGetValue(nodeId, out var serverRelPath))
            return false; // Not in server tree — probably deleted

        var expectedLocalPath = ValidatePathWithinSyncRoot(
            context.LocalFolderPath,
            Path.Combine(context.LocalFolderPath, serverRelPath));

        var comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

        // Paths match — no rename needed
        if (string.Equals(localRecord.LocalPath, expectedLocalPath, comparison))
            return false;

        _logger.LogInformation(
            "Remote rename/move detected: {OldPath} → {NewPath} (NodeId={NodeId}).",
            localRecord.LocalPath, expectedLocalPath, nodeId);

        // Ensure the target parent directory exists
        var newParentDir = Path.GetDirectoryName(expectedLocalPath);
        if (newParentDir is not null)
            Directory.CreateDirectory(newParentDir);

        // Rename/move the local file or directory
        if (File.Exists(localRecord.LocalPath))
        {
            File.Move(localRecord.LocalPath, expectedLocalPath);
        }
        else if (Directory.Exists(localRecord.LocalPath))
        {
            Directory.Move(localRecord.LocalPath, expectedLocalPath);

            // For folder renames, also update all child records whose paths
            // start with the old folder path.
            var allRecords = await _stateDb.GetAllFileRecordsAsync(
                context.StateDatabasePath, cancellationToken);
            var childRecords = allRecords
                .Where(r => r.LocalPath.StartsWith(
                    localRecord.LocalPath + Path.DirectorySeparatorChar,
                    comparison))
                .ToList();

            foreach (var child in childRecords)
            {
                if (child.NodeId == Guid.Empty)
                    continue;

                var newChildPath = Path.Combine(expectedLocalPath,
                    Path.GetRelativePath(localRecord.LocalPath, child.LocalPath));

                // A stale record can already sit at the target path (for example after an earlier
                // delete+create cycle). Remove it so the rename cannot collide with the
                // FileRecords.LocalPath UNIQUE index.
                var existingAtTarget = await _stateDb.GetFileRecordAsync(
                    context.StateDatabasePath, newChildPath, cancellationToken);
                if (existingAtTarget is not null && existingAtTarget.NodeId != child.NodeId)
                {
                    await _stateDb.RemoveFileRecordAsync(
                        context.StateDatabasePath, newChildPath, cancellationToken);
                }

                // Update by NodeId. Passing a record whose LocalPath was already changed to
                // UpsertFileRecordsBatchAsync would miss the existing row (it looks up by the new
                // path) and INSERT a second row carrying the original primary key —
                // "UNIQUE constraint failed: FileRecords.Id".
                await _stateDb.UpdateFileRecordPathAsync(
                    context.StateDatabasePath,
                    child.NodeId,
                    newChildPath,
                    child.ContentHash,
                    child.LocalModifiedAt,
                    cancellationToken);
            }
        }
        else
        {
            // File/folder doesn't exist locally — just update the record
            _logger.LogDebug(
                "Remote rename/move for {NodeId}: local path {OldPath} does not exist. Updating record only.",
                nodeId, localRecord.LocalPath);
        }

        // Update the tracking record with the new path.
        // Use UpdateFileRecordPathAsync (lookup by NodeId) instead of
        // UpsertFileRecordAsync (lookup by LocalPath) to avoid a UNIQUE
        // constraint violation on FileRecords.Id — the old LocalPath still
        // exists in the DB, so an upsert-by-LocalPath would not find the
        // existing row and would attempt an INSERT with the original row Id.
        var localModifiedAt = File.Exists(expectedLocalPath)
            ? File.GetLastWriteTimeUtc(expectedLocalPath)
            : default;
        await _stateDb.UpdateFileRecordPathAsync(
            context.StateDatabasePath,
            nodeId,
            expectedLocalPath,
            localRecord.ContentHash,
            localModifiedAt,
            cancellationToken);

        return true;
    }

    /// <summary>
    /// Applies a remote file update in files-on-demand mode without downloading content: the
    /// record is refreshed to the new size/hash and left as a cloud-only placeholder (content is
    /// fetched on first read). A self-originated upload keeps its hydrated content.
    /// </summary>
    private async Task ApplyVirtualRemoteUpdateAsync(
        SyncContext context,
        string localPath,
        Api.SyncChangeResponse change,
        CancellationToken cancellationToken)
    {
        var existing = await _stateDb.GetFileRecordByNodeIdAsync(
                           context.StateDatabasePath, change.NodeId, cancellationToken)
                       ?? await _stateDb.GetFileRecordAsync(
                           context.StateDatabasePath, localPath, cancellationToken);

        var isSelfOriginated = DeviceId.HasValue
            && change.OriginatingDeviceId == DeviceId.Value;

        if (existing is null)
        {
            if (File.Exists(localPath))
                return; // Untracked real content behind the mount — leave it for the user

            await _stateDb.UpsertFileRecordAsync(context.StateDatabasePath, new LocalFileRecord
            {
                LocalPath = localPath,
                NodeId = change.NodeId,
                ContentHash = change.ContentHash,
                FileSize = change.Size,
                SyncStateTag = "Synced",
                HydrationState = HydrationState.CloudOnly,
                LastSyncedAt = DateTime.UtcNow,
                // Same instant the placeholder is stamped with (see UpsertVirtualPlaceholderAsync).
                LocalModifiedAt = SyncTime.ToUtc(change.UpdatedAt),
                PosixMode = change.PosixMode,
                LinkTarget = change.LinkTarget,
            }, cancellationToken);

            // For a state-DB-backed view (FUSE) the record above *is* the placeholder — asking
            // the provider to materialise it again is a no-op that only walks a synthetic tree.
            if (VirtualFileProvider?.ViewIsStateDbBacked != true)
                await TryCreateVirtualPlaceholderAsync(context, localPath, change, cancellationToken);
            return;
        }

        // Decide before overwriting the hash whether the hydrated copy is now stale.
        var staleHydratedContent = existing.HydrationState == HydrationState.Hydrated
            && !isSelfOriginated
            && !string.Equals(existing.ContentHash, change.ContentHash, StringComparison.OrdinalIgnoreCase);

        var pathComparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        if (!string.Equals(existing.LocalPath, localPath, pathComparison))
        {
            // Update by NodeId before the metadata upsert — see UpsertVirtualPlaceholderAsync.
            await _stateDb.UpdateFileRecordPathAsync(
                context.StateDatabasePath,
                existing.NodeId,
                localPath,
                existing.ContentHash,
                existing.LocalModifiedAt,
                cancellationToken);
        }

        existing.LocalPath = localPath;
        existing.FileSize = change.Size;
        existing.ContentHash = change.ContentHash;
        existing.SyncStateTag = "Synced";
        existing.LastSyncedAt = DateTime.UtcNow;

        if (staleHydratedContent)
        {
            // Keep the bytes on disk as a cache but mark the record cloud-only so the next read
            // fetches the current version instead of serving old content.
            existing.HydrationState = HydrationState.CloudOnly;
        }
        else if (existing.HydrationState == HydrationState.CloudOnly && isSelfOriginated && File.Exists(localPath))
        {
            existing.HydrationState = HydrationState.Hydrated;
        }

        await _stateDb.UpsertFileRecordAsync(context.StateDatabasePath, existing, cancellationToken);
    }

    /// <summary>
    /// Materialises a placeholder for a remote file discovered while the engine is running in
    /// files-on-demand mode. The engine has no direct platform access (the Cloud Filter / FUSE
    /// provider lives in the context manager), so it asks <see cref="VirtualFileProvider"/> to
    /// create the placeholder from a synthetic one-node subtree built from the change.
    /// </summary>
    private async Task TryCreateVirtualPlaceholderAsync(
        SyncContext context, string localPath, Api.SyncChangeResponse change, CancellationToken cancellationToken)
    {
        var provider = VirtualFileProvider;
        if (provider is null || change.NodeId == Guid.Empty)
            return;

        try
        {
            var relativePath = Path.GetRelativePath(context.LocalFolderPath, localPath);
            var segments = relativePath.Split(
                [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
                StringSplitOptions.RemoveEmptyEntries);
            if (segments.Length == 0)
                return;

            var now = DateTime.UtcNow;
            SyncTreeNodeResponse node = new()
            {
                NodeId = change.NodeId,
                Name = segments[^1],
                NodeType = "File",
                ContentHash = change.ContentHash,
                Size = change.Size,
                UpdatedAt = change.UpdatedAt == default ? now : change.UpdatedAt,
            };

            // Wrap the leaf in synthetic folder nodes for each parent segment so the provider
            // places the placeholder at the right relative location (intermediate folders already
            // exist on disk — the provider logs ERROR_ALREADY_EXISTS for them and moves on).
            for (var i = segments.Length - 2; i >= 0; i--)
            {
                node = new SyncTreeNodeResponse
                {
                    NodeId = Guid.Empty,
                    Name = segments[i],
                    NodeType = "Folder",
                    UpdatedAt = now,
                    Children = [node],
                };
            }

            var root = new SyncTreeNodeResponse
            {
                NodeId = Guid.Empty,
                Name = "/",
                NodeType = "Folder",
                UpdatedAt = now,
                Children = [node],
            };

            await provider.CreatePlaceholdersAsync(root, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Failed to create placeholder for new remote file {Path}.", localPath);
        }
    }

    private async Task HandleRemoteUpdateAsync(SyncContext context, string localPath, Api.SyncChangeResponse change, CancellationToken cancellationToken)
    {
        if (VirtualFileMode)
        {
            await ApplyVirtualRemoteUpdateAsync(context, localPath, change, cancellationToken);
            return;
        }

        // Issue #51: case-conflict detection on case-insensitive filesystems.
        var resolvedPath = ResolveCaseConflict(localPath);
        if (!string.Equals(resolvedPath, localPath, StringComparison.Ordinal))
        {
            _logger.LogWarning(
                "Case conflict detected: requested path '{RequestedPath}' conflicts with existing file. Renamed to '{ResolvedPath}'.",
                localPath, resolvedPath);
        }
        localPath = resolvedPath;

        var localRecord = await _stateDb.GetFileRecordAsync(context.StateDatabasePath, localPath, cancellationToken);

        if (localRecord is not null && IsLocallyModified(localRecord, localPath))
        {
            // Echo suppression: if the local file's content hash matches the remote change,
            // this is likely our own upload echoing back. Just update the record and move on.
            string? localContentHash = null;
            try
            {
                localContentHash = await ComputeFileHashAsync(localPath, cancellationToken);
            }
            catch { /* non-critical; resolver falls through to conflict copy if null */ }

            if (!string.IsNullOrEmpty(localContentHash) &&
                !string.IsNullOrEmpty(change.ContentHash) &&
                localContentHash.Equals(change.ContentHash, StringComparison.OrdinalIgnoreCase))
            {
                _logger.LogDebug(
                    "Skipping remote change for {RelPath} — local file matches remote hash (echo suppression).",
                    Path.GetRelativePath(context.LocalFolderPath, localPath));
                localRecord.ContentHash = change.ContentHash;
                localRecord.SyncStateTag = "Synced";
                localRecord.LastSyncedAt = DateTime.UtcNow;
                localRecord.LocalModifiedAt = File.Exists(localPath) ? File.GetLastWriteTimeUtc(localPath) : default;
                await _stateDb.UpsertFileRecordAsync(context.StateDatabasePath, localRecord, cancellationToken);
                return;
            }

            // Both local and remote changed — run auto-resolution pipeline.

            // Read local content and fetch server content for text-based strategies.
            string? localContent = null;
            string? serverContent = null;
            string? baseContent = null;
            try
            {
                if (File.Exists(localPath))
                    localContent = await File.ReadAllTextAsync(localPath, cancellationToken);
            }
            catch { /* non-critical */ }

            try
            {
                using var stream = await _api.DownloadAsync(change.NodeId, cancellationToken);
                using var reader = new StreamReader(stream);
                serverContent = await reader.ReadToEndAsync(cancellationToken);
            }
            catch { /* non-critical; strategies fall through gracefully */ }

            // Fetch the base (common ancestor) content for three-way merge.
            // The server maintains version history; version N-1 is the content
            // before the latest server-side edit.
            try
            {
                var node = await _api.GetNodeAsync(change.NodeId, cancellationToken);
                if (node.CurrentVersion >= 2)
                {
                    using var stream = await _api.DownloadVersionAsync(change.NodeId, node.CurrentVersion - 1, cancellationToken);
                    using var reader = new StreamReader(stream);
                    baseContent = await reader.ReadToEndAsync(cancellationToken);
                }
            }
            catch { /* non-critical; strategies fall through gracefully */ }

            var outcome = await _conflictResolver.ResolveAsync(new ConflictInfo
            {
                LocalPath = localPath,
                NodeId = change.NodeId,
                RemoteUpdatedAt = change.UpdatedAt,
                RemoteContentHash = change.ContentHash,
                StateDatabasePath = context.StateDatabasePath,
                LocalContentHash = localContentHash,
                BaseContentHash = localRecord!.ContentHash,
                LocalModifiedAt = File.Exists(localPath) ? File.GetLastWriteTimeUtc(localPath) : default,
                LocalUserId = context.UserId,
                LocalContent = localContent,
                ServerContent = serverContent,
                BaseContent = baseContent,
            }, cancellationToken);

            switch (outcome)
            {
                case Conflict.ConflictResolutionOutcome.AutoResolvedServerWins:
                    await _stateDb.QueueOperationAsync(context.StateDatabasePath,
                        new PendingDownload { LocalPath = localPath, NodeId = change.NodeId, PosixMode = change.PosixMode }, cancellationToken);
                    break;

                case Conflict.ConflictResolutionOutcome.AutoResolvedIdentical:
                    // Both sides identical — update file record to match synced state.
                    localRecord.ContentHash = change.ContentHash;
                    localRecord.SyncStateTag = "Synced";
                    localRecord.LastSyncedAt = DateTime.UtcNow;
                    await _stateDb.UpsertFileRecordAsync(context.StateDatabasePath, localRecord, cancellationToken);
                    break;

                case Conflict.ConflictResolutionOutcome.ConflictCopyCreated:
                    // A conflict copy was created from the local version. Download the server
                    // version inline NOW — before the follow-up local scan runs — so the file
                    // is present on disk and the scan doesn't see it as "deleted" (it was
                    // renamed to the conflict copy). Queuing a PendingDownload is insufficient
                    // because it runs in Parallel.ForEachAsync alongside the PendingDelete that
                    // the local scan queues for the same NodeId — the delete wins and the
                    // download gets 404.
                    try
                    {
                        var downloadStream = await _transfer.DownloadAsync(change.NodeId, null, cancellationToken);
                        Directory.CreateDirectory(Path.GetDirectoryName(localPath)!);
                        var conflictTempPath = localPath + ".dnctmp";
                        try
                        {
                            await using (var output = File.Create(conflictTempPath))
                                await downloadStream.CopyToAsync(output, cancellationToken);

                            File.Move(conflictTempPath, localPath, overwrite: true);
                        }
                        finally
                        {
                            if (File.Exists(conflictTempPath))
                            {
                                try { File.Delete(conflictTempPath); }
                                catch (IOException) { /* best effort */ }
                                catch (UnauthorizedAccessException) { /* best effort */ }
                            }
                        }
                        var hash = await ComputeFileHashAsync(localPath, cancellationToken);
                        localRecord!.ContentHash = hash;
                        localRecord.SyncStateTag = "Synced";
                        localRecord.LastSyncedAt = DateTime.UtcNow;
                        localRecord.LocalModifiedAt = File.GetLastWriteTimeUtc(localPath);
                        await _stateDb.UpsertFileRecordAsync(context.StateDatabasePath, localRecord, cancellationToken);
                    }
                    catch (Exception ex)
                    {
                        // Keep LocalPath as it is and drop the tracking record: the next scan then
                        // treats the server node as untracked and downloads it, instead of seeing a
                        // missing tracked file and queuing a delete for the server's copy.
                        await _stateDb.RemoveFileRecordAsync(context.StateDatabasePath, localPath, cancellationToken);
                        _logger.LogWarning(ex,
                            "Failed to download server version for conflict-resolved file {Path}. " +
                            "Server version will be picked up on next sync cycle.",
                            localPath);
                    }
                    break;

                    // AutoResolvedLocalWins: local file kept, will be re-queued for upload on next scan.
            }
        }
        else if (localRecord is null || localRecord.ContentHash != change.ContentHash)
        {
            // Device-aware echo suppression: for self-originated changes, trust the local
            // node mapping instead of hash equality because server content hash is manifest-based.
            if (DeviceId.HasValue &&
                change.OriginatingDeviceId == DeviceId.Value &&
                localRecord is not null &&
                localRecord.NodeId == change.NodeId &&
                File.Exists(localPath))
            {
                _logger.LogDebug(
                    "Skipping self-originated change for {RelPath} (device echo suppression).",
                    Path.GetRelativePath(context.LocalFolderPath, localPath));
                localRecord.ContentHash = change.ContentHash;
                localRecord.SyncStateTag = "Synced";
                localRecord.LastSyncedAt = DateTime.UtcNow;
                localRecord.LocalModifiedAt = File.GetLastWriteTimeUtc(localPath);
                await _stateDb.UpsertFileRecordAsync(context.StateDatabasePath, localRecord, cancellationToken);
                return;
            }

            // Download the remote version
            await _stateDb.QueueOperationAsync(context.StateDatabasePath,
                new PendingDownload { LocalPath = localPath, NodeId = change.NodeId, PosixMode = change.PosixMode }, cancellationToken);
        }
    }

    private const int MaxOperationRetries = 10;

    /// <summary>Maximum number of pending operations to process concurrently during ApplyLocalChangesAsync.</summary>
    private const int MaxParallelOperations = 3;

    private async Task<int> ApplyLocalChangesAsync(SyncContext context, SyncTreeNodeResponse serverTree, CancellationToken cancellationToken)
    {
        var pendingOps = await _stateDb.GetPendingOperationsAsync(context.StateDatabasePath, cancellationToken);
        var completedOperations = 0;

        // Build folder relativePath → NodeId map for parent folder resolution during uploads.
        // Pending operations run in parallel and learn about folders they create while doing so,
        // so the map must be thread-safe.
        var folderPathMap = new ConcurrentDictionary<string, Guid>(StringComparer.OrdinalIgnoreCase);
        BuildFolderPathMap(serverTree, "", folderPathMap, isRoot: true);

        var parallelOptions = new ParallelOptions
        {
            MaxDegreeOfParallelism = MaxParallelOperations,
            CancellationToken = cancellationToken,
        };

        await Parallel.ForEachAsync(pendingOps, parallelOptions, async (op, ct) =>
        {
            try
            {
                await ExecutePendingOperationAsync(context, op, folderPathMap, ct);
                await _stateDb.RemoveOperationAsync(context.StateDatabasePath, op.Id, ct);
                Interlocked.Increment(ref completedOperations);
            }
            catch (NameConflictException ncEx)
            {
                _logger.LogWarning(
                    "Case-sensitivity conflict for '{FileName}': {Message}. Operation {OpId} moved to failed queue.",
                    op is PendingUpload u ? Path.GetFileName(u.LocalPath) : string.Empty,
                    ncEx.Message, op.Id);
                await _stateDb.MoveToFailedAsync(context.StateDatabasePath, op, ncEx.Message, ct);
            }
            catch (FileStillGrowingException growEx)
            {
                _logger.LogInformation(
                    "Deferring upload of {Path} — file size changed during stability check ({InitialSize} → {FinalSize} bytes). Will retry in 5 seconds. (Operation {OpId})",
                    growEx.FilePath, growEx.InitialSize, growEx.FinalSize, op.Id);
                await _stateDb.UpdateOperationRetryAsync(
                    context.StateDatabasePath, op.Id, op.RetryCount,
                    DateTime.UtcNow.AddSeconds(5), growEx.Message, ct);
            }
            catch (FileModifiedDuringUploadException modEx)
            {
                _logger.LogWarning(
                    "Deferring upload of {Path} — file modified between upload passes (size: {OriginalSize} → {CurrentSize} bytes). Will retry in 5 seconds. (Operation {OpId})",
                    modEx.FilePath, modEx.OriginalSize, modEx.CurrentSize, op.Id);
                await _stateDb.UpdateOperationRetryAsync(
                    context.StateDatabasePath, op.Id, op.RetryCount,
                    DateTime.UtcNow.AddSeconds(5), modEx.Message, ct);
            }
            catch (LockedFileException lockEx)
            {
                _logger.LogWarning(
                    "Skipping {Path} — file is locked by another process. Will retry automatically in 2 minutes. (Operation {OpId})",
                    lockEx.FilePath, op.Id);
                var deferRecord = await _stateDb.GetFileRecordAsync(
                    context.StateDatabasePath, lockEx.FilePath, ct);
                if (deferRecord is not null)
                {
                    deferRecord.SyncStateTag = "Deferred";
                    await _stateDb.UpsertFileRecordAsync(context.StateDatabasePath, deferRecord, ct);
                }
                await _stateDb.UpdateOperationRetryAsync(
                    context.StateDatabasePath, op.Id, op.RetryCount,
                    DateTime.UtcNow.AddMinutes(2), lockEx.Message, ct);
            }
            catch (PathTooLongException ptlEx)
            {
                var opPath = op switch
                {
                    PendingUpload u => u.LocalPath,
                    PendingDownload d => d.LocalPath,
                    _ => null,
                };
                _logger.LogWarning(ptlEx,
                    "sync.path_too_long {LocalPath} — skipping permanently. Operation {OpId} moved to failed queue.",
                    opPath, op.Id);
                if (opPath is not null)
                {
                    if (OperatingSystem.IsWindows())
                        _logger.LogWarning(
                            "Windows long-path support is not enabled. Set HKLM\\SYSTEM\\CurrentControlSet\\Control\\FileSystem\\LongPathsEnabled=1 (requires admin, then reboot).");
                    var ptlRecord = await _stateDb.GetFileRecordAsync(context.StateDatabasePath, opPath, ct);
                    if (ptlRecord is not null)
                    {
                        ptlRecord.SyncStateTag = "PathTooLong";
                        await _stateDb.UpsertFileRecordAsync(context.StateDatabasePath, ptlRecord, ct);
                    }
                }
                await _stateDb.MoveToFailedAsync(context.StateDatabasePath, op, ptlEx.Message, ct);
            }
            catch (HttpRequestException httpEx) when (
                op is PendingDownload &&
                IsNotFoundHttp(httpEx))
            {
                _logger.LogWarning(httpEx,
                    "Download operation {OpId} failed with 404 Not Found. Moving to failed queue without retry.",
                    op.Id);
                await _stateDb.MoveToFailedAsync(context.StateDatabasePath, op, httpEx.Message, ct);
            }
            catch (HttpRequestException httpEx) when (
                op is PendingDelete &&
                IsNotFoundHttp(httpEx))
            {
                _logger.LogInformation(
                    "Delete operation {OpId} — server node already gone (404). Cleaning up local state.",
                    op.Id);
                var del = (PendingDelete)op;
                await _stateDb.RemoveFileRecordAsync(context.StateDatabasePath, del.LocalPath, ct);
                await _stateDb.RemoveFileRecordsUnderPathAsync(context.StateDatabasePath, del.LocalPath, ct);
                await _stateDb.RemoveOperationAsync(context.StateDatabasePath, op.Id, ct);
                Interlocked.Increment(ref completedOperations);
            }
            catch (Exception ex)
            {
                var newRetryCount = op.RetryCount + 1;
                if (newRetryCount >= MaxOperationRetries)
                {
                    _logger.LogError(ex,
                        "Operation {OpId} ({Type}) permanently failed after {RetryCount} attempts. Moving to failed queue.",
                        op.Id, op.OperationType, newRetryCount);
                    await _stateDb.MoveToFailedAsync(context.StateDatabasePath, op, ex.Message, ct);
                }
                else
                {
                    var nextRetryAt = ComputeNextRetryAt(newRetryCount);
                    _logger.LogWarning(ex,
                        "Operation {OpId} ({Type}) failed (attempt {RetryCount}/{MaxRetries}). Next retry at {NextRetryAt}.",
                        op.Id, op.OperationType, newRetryCount, MaxOperationRetries, nextRetryAt);
                    await _stateDb.UpdateOperationRetryAsync(
                        context.StateDatabasePath, op.Id, newRetryCount, nextRetryAt, ex.Message, ct);
                }
            }
        });

        if (completedOperations > 0)
            _logger.LogInformation(
                "Applied {Count} local change(s) in context {ContextId}.",
                completedOperations, context.Id);

        return completedOperations;
    }

    private static DateTime ComputeNextRetryAt(int retryCount) => retryCount switch
    {
        1 => DateTime.UtcNow.AddMinutes(1),
        2 => DateTime.UtcNow.AddMinutes(5),
        3 => DateTime.UtcNow.AddMinutes(15),
        4 => DateTime.UtcNow.AddHours(1),
        _ => DateTime.UtcNow.AddHours(6),
    };

    private static bool IsNotFoundHttp(HttpRequestException ex)
    {
        if (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return true;
        }

        // Some HTTP pipelines throw 404 exceptions without populating StatusCode.
        return ex.Message.Contains("404", StringComparison.OrdinalIgnoreCase)
            || ex.Message.Contains("Not Found", StringComparison.OrdinalIgnoreCase);
    }

    private async Task ExecutePendingOperationAsync(SyncContext context, PendingOperationRecord op, ConcurrentDictionary<string, Guid> folderPathMap, CancellationToken cancellationToken)
    {
        if (op is PendingUpload upload)
        {
            // A directory created through the virtual filesystem is queued as an upload; create
            // it on the server instead of trying to read it as a file.
            if (Directory.Exists(upload.LocalPath))
            {
                var folderName = Path.GetFileName(upload.LocalPath);
                var parentId = await EnsureParentFolderAsync(context, upload.LocalPath, folderPathMap, cancellationToken);
                var created = await _api.CreateFolderAsync(folderName, parentId, cancellationToken);
                await _stateDb.UpsertFileRecordAsync(context.StateDatabasePath, new LocalFileRecord
                {
                    LocalPath = upload.LocalPath,
                    NodeId = created.Id,
                    SyncStateTag = "Directory",
                    HydrationState = HydrationState.Hydrated,
                    LastSyncedAt = DateTime.UtcNow,
                    LocalModifiedAt = DateTime.UtcNow,
                }, cancellationToken);

                // Sibling uploads in this pass (e.g. a file created inside the new folder) resolve
                // their parent from this map first — without the entry they try to create the
                // folder again and fail on the server's name conflict.
                var relativeFolderPath = Path.GetRelativePath(context.LocalFolderPath, upload.LocalPath);
                folderPathMap[relativeFolderPath] = created.Id;

                _logger.LogInformation(
                    "Created remote folder for {Path} (NodeId={NodeId}).", upload.LocalPath, created.Id);
                return;
            }

            // Issue #43: detect local symlinks — upload as SymbolicLink metadata, no content transfer.
            var fileInfo = new FileInfo(upload.LocalPath);
            if (fileInfo.LinkTarget is not null || (OperatingSystem.IsWindows() && fileInfo.Attributes.HasFlag(FileAttributes.ReparsePoint)))
            {
                var symlinkTarget = fileInfo.LinkTarget;
                _logger.LogInformation("Uploading symbolic link {LocalPath} → {Target}.", upload.LocalPath, symlinkTarget);
                var symlinkFileName = Path.GetFileName(upload.LocalPath);
                var parentDir = Path.GetDirectoryName(upload.LocalPath);
                Guid? parentId = parentDir is not null
                    ? (await _stateDb.GetFileRecordAsync(context.StateDatabasePath, parentDir, cancellationToken))?.NodeId
                    : null;
                // Zero-size upload with nodeType hint in filename workaround — the server accepts
                // InitiateUpload with totalSize=0 and no chunks, then reads LinkTarget from the DTO.
                // We pass linkTarget via a custom header by initiating a zero-chunk session.
                var session = await _api.InitiateUploadAsync(
                    symlinkFileName, parentId, totalSize: 0, mimeType: null,
                    chunkHashes: [], chunkSizes: [], posixMode: null,
                    posixOwnerHint: null, linkTarget: symlinkTarget,
                    cancellationToken: cancellationToken);
                var completed = await _api.CompleteUploadAsync(session.SessionId, cancellationToken);
                await _stateDb.UpsertFileRecordAsync(context.StateDatabasePath, new LocalFileRecord
                {
                    LocalPath = upload.LocalPath,
                    NodeId = completed.Node.Id,
                    ContentHash = null,
                    LastSyncedAt = DateTime.UtcNow,
                    LocalModifiedAt = fileInfo.LastWriteTimeUtc,
                    LinkTarget = symlinkTarget,
                }, cancellationToken);
                return;
            }

            // Issue #40: idempotency check — skip upload if server already has this version.
            // Compare the locally-stored content hash (manifest hash from last upload) against
            // the server's current content hash.  Only valid when the file hasn't changed since
            // the hash was recorded (verified by mtime + size).
            if (upload.NodeId.HasValue)
            {
                FileNodeResponse? serverNode = null;
                try
                { serverNode = await _api.GetNodeAsync(upload.NodeId.Value, cancellationToken); }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogDebug(ex, "Could not fetch node {NodeId} for idempotency check; proceeding with upload.", upload.NodeId.Value);
                }

                // Safety guard: a files-on-demand placeholder must never be uploaded as empty
                // content over a non-empty server file. This is the failure mode that truncated
                // `.syncignore` to 0 bytes and created a bogus empty video node.
                if (VirtualFileMode && serverNode is { Size: > 0 })
                {
                    long localSize = -1;
                    try
                    {
                        if (File.Exists(upload.LocalPath))
                            localSize = new FileInfo(upload.LocalPath).Length;
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        _logger.LogDebug(ex, "Could not stat {Path} for the 0-byte upload guard.", upload.LocalPath);
                    }

                    if (localSize == 0)
                    {
                        _logger.LogError(
                            "Blocked a 0-byte upload of {LocalPath}: the server copy is {ServerSize} bytes. " +
                            "The local file is empty — check the virtual filesystem mount before retrying.",
                            upload.LocalPath, serverNode.Size);
                        await _stateDb.RemovePendingOperationByPathAsync(
                            context.StateDatabasePath, upload.LocalPath, cancellationToken);
                        return;
                    }
                }

                // A local rename/move through the virtual filesystem (the FUSE Rename callback)
                // changes the record's path and queues this upload. Mirror the new name/parent on
                // the server first — otherwise the upload would create a second node next to the
                // original instead of renaming it.
                if (serverNode is not null && File.Exists(upload.LocalPath))
                {
                    var localFileName = Path.GetFileName(upload.LocalPath);
                    if (!string.Equals(serverNode.Name, localFileName, StringComparison.Ordinal))
                    {
                        await _api.RenameAsync(serverNode.Id, localFileName, cancellationToken);
                        serverNode = serverNode with { Name = localFileName };
                        _logger.LogInformation(
                            "Renamed server node {NodeId} to '{NewName}' (local rename).",
                            serverNode.Id, localFileName);
                    }

                    var targetParentId = await EnsureParentFolderAsync(
                        context, upload.LocalPath, folderPathMap, cancellationToken);
                    if (targetParentId.HasValue && serverNode.ParentId != targetParentId)
                    {
                        await _api.MoveAsync(serverNode.Id, targetParentId.Value, cancellationToken);
                        serverNode = serverNode with { ParentId = targetParentId };
                        _logger.LogInformation(
                            "Moved server node {NodeId} to parent {ParentId} (local move).",
                            serverNode.Id, targetParentId.Value);
                    }
                }

                if (serverNode?.ContentHash is not null)
                {
                    var localRecord = await _stateDb.GetFileRecordAsync(context.StateDatabasePath, upload.LocalPath, cancellationToken);                    // Use stored hash only if the file hasn't changed since it was recorded.
                    if (localRecord?.ContentHash is not null
                        && fileInfo.Exists
                        && fileInfo.LastWriteTimeUtc == localRecord.LocalModifiedAt
                        && string.Equals(serverNode.ContentHash, localRecord.ContentHash, StringComparison.OrdinalIgnoreCase))
                    {
                        _logger.LogInformation(
                            "Skipping upload of {LocalPath} — server already has this version (hash match).",
                            upload.LocalPath);
                        await _stateDb.UpsertFileRecordAsync(context.StateDatabasePath, new LocalFileRecord
                        {
                            LocalPath = upload.LocalPath,
                            NodeId = upload.NodeId.Value,
                            ContentHash = localRecord.ContentHash,
                            LastSyncedAt = DateTime.UtcNow,
                            LocalModifiedAt = fileInfo.LastWriteTimeUtc,
                            PosixMode = OperatingSystem.IsLinux()
                                ? TryGetUnixFileMode(upload.LocalPath)
                                : null,
                        }, cancellationToken);
                        return;
                    }
                }
            }
            var fileName = Path.GetFileName(upload.LocalPath);

            // Issue #45: UTF-8 byte-length check on Linux (255-byte per-component limit).
            if (OperatingSystem.IsLinux())
            {
                var byteLen = System.Text.Encoding.UTF8.GetByteCount(fileName);
                if (byteLen > 255)
                {
                    _logger.LogWarning(
                        "upload.filename_too_long_utf8 {FileName} bytes={Bytes} — skipping.",
                        fileName, byteLen);
                    await _stateDb.UpsertFileRecordAsync(context.StateDatabasePath, new LocalFileRecord
                    {
                        LocalPath = upload.LocalPath,
                        NodeId = upload.NodeId ?? Guid.Empty,
                        SyncStateTag = "PathTooLong",
                        LastSyncedAt = DateTime.UtcNow,
                        LocalModifiedAt = File.Exists(upload.LocalPath) ? File.GetLastWriteTimeUtc(upload.LocalPath) : DateTime.UtcNow,
                    }, cancellationToken);
                    return;
                }
            }

            var uploadProgress = new InlineProgress<TransferProgress>(p =>
                FileTransferProgress?.Invoke(this, new FileTransferProgressEventArgs
                {
                    FileName = fileName,
                    Direction = "upload",
                    Progress = p,
                }));

            // Stability check: ensure the file is not still being written to (e.g. by dd, a download manager).
            // If the size changes during the delay window, defer the upload.
            await WaitForFileStabilityAsync(upload.LocalPath, cancellationToken);

            // Read POSIX mode on Linux before opening the file stream.
            int? posixMode = null;
            if (OperatingSystem.IsLinux())
            {
                try
                { posixMode = (int)File.GetUnixFileMode(upload.LocalPath); }
                catch (Exception ex)
                {
                    _logger.LogDebug(ex, "Could not read UnixFileMode for {Path}; uploading without PosixMode.", upload.LocalPath);
                }
            }

            // Hash and timestamp BEFORE the transfer. Hashing after it recorded whatever the file
            // had become during the upload, so an in-place edit left the record claiming "synced"
            // for bytes the server never received — and the bad copy was never corrected.
            // The hash is taken from the very stream that is uploaded (after VSS/lock handling),
            // and the stream is rewound, so it describes the exact bytes being sent.
            var preUploadWriteUtc = File.GetLastWriteTimeUtc(upload.LocalPath);
            var preUploadLength = new FileInfo(upload.LocalPath).Length;

            await using var fileStream = await OpenFileForSyncAsync(upload.LocalPath, cancellationToken);

            if (!fileStream.CanSeek)
            {
                throw new NotSupportedException(
                    "A seekable stream is required to hash a file before uploading it.");
            }

            var hash = await ComputeStreamHashAsync(fileStream, cancellationToken);
            fileStream.Position = 0;

            // Resolve the parent folder's server-side NodeId so the file is placed in the
            // correct directory rather than being flattened to root.
            var parentFolderId = await EnsureParentFolderAsync(
                context, upload.LocalPath, folderPathMap, cancellationToken);

            var uploadResult = await _transfer.UploadAsync(
                upload.NodeId, upload.LocalPath, fileStream, uploadProgress, cancellationToken,
                context.StateDatabasePath, posixMode, parentFolderId: parentFolderId);

            FileTransferComplete?.Invoke(this, new FileTransferCompleteEventArgs
            {
                FileName = fileName,
                Direction = "upload",
                TotalBytes = fileStream.Length,
                TotalChunks = 0,
            });

            // The user deleted the file while it was uploading. Undo the server-side node and stop
            // retrying; otherwise the next retry recreates it and the next scan downloads it back.
            if (!File.Exists(upload.LocalPath))
            {
                try
                {
                    await _api.DeleteAsync(uploadResult.NodeId, cancellationToken);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex,
                        "Could not remove server node for {Path} after it was deleted during upload.",
                        upload.LocalPath);
                }

                await _stateDb.RemoveFileRecordAsync(context.StateDatabasePath, upload.LocalPath, cancellationToken);
                return;
            }

            var unchangedDuringUpload =
                File.GetLastWriteTimeUtc(upload.LocalPath) == preUploadWriteUtc
                && new FileInfo(upload.LocalPath).Length == preUploadLength;

            if (!unchangedDuringUpload)
            {
                // Leave the old record in place so the next scan sees the change and uploads it.
                _logger.LogInformation(
                    "File {Path} changed during upload; it will be re-queued by the next scan instead of being marked synced.",
                    upload.LocalPath);
                return;
            }

            await _stateDb.UpsertFileRecordAsync(context.StateDatabasePath, new LocalFileRecord
            {
                LocalPath = upload.LocalPath,
                NodeId = uploadResult.NodeId,
                ContentHash = hash,
                LastSyncedAt = DateTime.UtcNow,
                LocalModifiedAt = preUploadWriteUtc,
                PosixMode = posixMode,
            }, cancellationToken);
        }
        else if (op is PendingDownload download)
        {
            var dlRelPath = Path.GetRelativePath(context.LocalFolderPath, download.LocalPath);
            if (_syncIgnore.IsIgnored(dlRelPath))
            {
                _logger.LogDebug("Skipping download of ignored file {RelPath}.", dlRelPath);
                return;
            }

            // Issue #43: symlink materialisation — no content to download.
            if (download.LinkTarget is not null)
            {
                var symlinkParentPath = Path.GetDirectoryName(download.LocalPath)!;
                var resolvedTarget = Path.GetFullPath(download.LinkTarget, symlinkParentPath);
                if (!IsPathWithinSyncRoot(context.LocalFolderPath, resolvedTarget))
                {
                    _logger.LogWarning(
                        "Blocked symlink {Path} -> {Target}: escapes sync folder.",
                        download.LocalPath,
                        download.LinkTarget);
                    return;
                }

                Directory.CreateDirectory(Path.GetDirectoryName(download.LocalPath)!);

                // Windows symlink creation requires Developer Mode or admin; skip gracefully if unavailable.
                if (OperatingSystem.IsWindows())
                {
                    try
                    {
                        if (File.Exists(download.LocalPath) || Directory.Exists(download.LocalPath))
                            File.Delete(download.LocalPath);
                        File.CreateSymbolicLink(download.LocalPath, download.LinkTarget);
                    }
                    catch (UnauthorizedAccessException ex)
                    {
                        _logger.LogWarning(ex,
                            "Cannot create symlink {LocalPath} → {Target} on Windows without Developer Mode or admin rights. Skipping.",
                            download.LocalPath, download.LinkTarget);
                        return;
                    }
                }
                else
                {
                    if (File.Exists(download.LocalPath))
                        File.Delete(download.LocalPath);
                    File.CreateSymbolicLink(download.LocalPath, download.LinkTarget);
                }

                await _stateDb.UpsertFileRecordAsync(context.StateDatabasePath, new LocalFileRecord
                {
                    LocalPath = download.LocalPath,
                    NodeId = download.NodeId,
                    ContentHash = null,
                    LastSyncedAt = DateTime.UtcNow,
                    LocalModifiedAt = new FileInfo(download.LocalPath).LastWriteTimeUtc,
                    LinkTarget = download.LinkTarget,
                }, cancellationToken);
                _logger.LogDebug("Created symlink {LocalPath} → {Target}.", download.LocalPath, download.LinkTarget);
                return;
            }

            var fileName = Path.GetFileName(download.LocalPath);
            var downloadProgress = new InlineProgress<TransferProgress>(p =>
                FileTransferProgress?.Invoke(this, new FileTransferProgressEventArgs
                {
                    FileName = fileName,
                    Direction = "download",
                    Progress = p,
                }));

            using var stream = await _transfer.DownloadAsync(download.NodeId, downloadProgress, cancellationToken);
            // Re-check containment immediately before writing: pending operations can be restored from
            // the state database and must never be able to escape the sync root.
            var writePath = ValidatePathWithinSyncRoot(context.LocalFolderPath, download.LocalPath);
            Directory.CreateDirectory(Path.GetDirectoryName(writePath)!);

            // Write to a sibling temp file and rename on success. Opening the destination with
            // File.Create truncates it first, so a cancelled or failed download would leave a
            // half-written file that the next pass uploads over the intact server copy.
            var tempPath = writePath + ".dnctmp";
            try
            {
                try
                {
                    await using (var output = File.Create(tempPath))
                        await stream.CopyToAsync(output, cancellationToken);

                    File.Move(tempPath, writePath, overwrite: true);
                }
                catch (PathTooLongException) when (OperatingSystem.IsWindows())
                {
                    // Issue #45: retry with \\?\ extended-path prefix on Windows.
                    stream.Position = 0;
                    writePath = ToWindowsLongPath(writePath);
                    tempPath = writePath + ".dnctmp";
                    await using (var output = File.Create(tempPath))
                        await stream.CopyToAsync(output, cancellationToken);

                    File.Move(tempPath, writePath, overwrite: true);
                }
            }
            finally
            {
                if (File.Exists(tempPath))
                {
                    try { File.Delete(tempPath); }
                    catch (IOException) { /* best effort */ }
                    catch (UnauthorizedAccessException) { /* best effort */ }
                }
            }

            // Use the written file size — stream.Length throws on non-seekable HTTP response streams.
            var downloadedBytes = new FileInfo(writePath).Length;
            FileTransferComplete?.Invoke(this, new FileTransferCompleteEventArgs
            {
                FileName = fileName,
                Direction = "download",
                TotalBytes = downloadedBytes,
                TotalChunks = 0,
            });

            // Apply POSIX mode on Linux after writing the file.
            if (OperatingSystem.IsLinux())
            {
                if (download.PosixMode.HasValue)
                {
                    // Strip setuid (bit 11) and setgid (bit 10) for security.
                    const int SetuidSetgidMask = 0b_110_000_000_000; // 0o6000
                    var safeMode = (UnixFileMode)(download.PosixMode.Value & ~SetuidSetgidMask);
                    try
                    { File.SetUnixFileMode(writePath, safeMode); }
                    catch (Exception ex) { _logger.LogDebug(ex, "Could not set UnixFileMode {Mode} on {Path}.", safeMode, writePath); }
                }
                else
                {
                    // Windows-originated file: apply sensible Linux default 0o644.
                    var defaultMode = UnixFileMode.UserRead | UnixFileMode.UserWrite
                        | UnixFileMode.GroupRead | UnixFileMode.OtherRead;
                    try
                    { File.SetUnixFileMode(writePath, defaultMode); }
                    catch (Exception ex) { _logger.LogDebug(ex, "Could not apply default UnixFileMode on {Path}.", writePath); }
                }
            }

            var hash = await ComputeFileHashAsync(writePath, cancellationToken);
            await _stateDb.UpsertFileRecordAsync(context.StateDatabasePath, new LocalFileRecord
            {
                LocalPath = download.LocalPath,
                NodeId = download.NodeId,
                ContentHash = hash,
                LastSyncedAt = DateTime.UtcNow,
                LocalModifiedAt = File.GetLastWriteTimeUtc(download.LocalPath),
                PosixMode = download.PosixMode,
            }, cancellationToken);
        }
        else if (op is PendingDelete delete)
        {
            var delRelPath = Path.GetRelativePath(context.LocalFolderPath, delete.LocalPath);

            // Safety net: a deletion that was queued before the folder was excluded from sync
            // (selective sync uncheck / size-limit exclusion / .syncignore rule) must never be
            // sent to the server — the local removal was intentional client-side cleanup.
            if (!_selectiveSync.IsIncluded(context.Id, delRelPath)
                || IsUnderSizeLimitExclusion(delRelPath)
                || _syncIgnore.IsIgnored(delRelPath))
            {
                _logger.LogInformation(
                    "Discarding queued server deletion for {RelPath} (NodeId={NodeId}) — the path is excluded " +
                    "from sync, so the local removal must not be propagated (context {ContextId}).",
                    delRelPath, delete.NodeId, context.Id);

                // Forget the records so the path is re-downloaded if it is re-included later.
                await _stateDb.RemoveFileRecordAsync(context.StateDatabasePath, delete.LocalPath, cancellationToken);
                await _stateDb.RemoveFileRecordsUnderPathAsync(context.StateDatabasePath, delete.LocalPath, cancellationToken);
                return;
            }

            _logger.LogInformation(
                "Deleting server node {NodeId} for locally deleted file/folder: {RelPath}.",
                delete.NodeId, delRelPath);

            await _api.DeleteAsync(delete.NodeId, cancellationToken);

            // Clean up file record (individual file) and any child records (folder cascade).
            await _stateDb.RemoveFileRecordAsync(context.StateDatabasePath, delete.LocalPath, cancellationToken);
            await _stateDb.RemoveFileRecordsUnderPathAsync(context.StateDatabasePath, delete.LocalPath, cancellationToken);

            _logger.LogDebug("Server deletion complete for {RelPath} (NodeId={NodeId}).", delRelPath, delete.NodeId);
        }
    }

    private async Task<string?> RefreshAccessTokenAsync(SyncContext context, CancellationToken cancellationToken, bool forceRefresh = false)
    {
        var tokens = await _tokenStore.LoadAsync(context.AccountKey, cancellationToken);
        if (tokens is null)
        {
            _logger.LogWarning("No tokens found for context {ContextId}.", context.Id);
            return null;
        }

        _logger.LogInformation(
            "Token state for context {ContextId}: IsExpired={IsExpired}, CanRefresh={CanRefresh}, ExpiresAt={ExpiresAt}.",
            context.Id, tokens.IsExpired, tokens.CanRefresh, tokens.ExpiresAt);

        if ((forceRefresh || tokens.IsExpired) && tokens.CanRefresh)
        {
            _logger.LogInformation(
                forceRefresh
                    ? "Refreshing access token after SSE unauthorized response for context {ContextId}."
                    : "Refreshing expired access token for context {ContextId}.",
                context.Id);
            var refreshed = await _api.RefreshTokenAsync(tokens.RefreshToken!, OAuthConstants.ClientId, cancellationToken);
            tokens = new TokenInfo
            {
                AccessToken = refreshed.AccessToken,
                RefreshToken = refreshed.RefreshToken ?? tokens.RefreshToken,
                ExpiresAt = DateTimeOffset.UtcNow.AddSeconds(refreshed.ExpiresIn),
            };
            await _tokenStore.SaveAsync(context.AccountKey, tokens, cancellationToken);
            _logger.LogInformation("Access token refreshed successfully for context {ContextId}. New expiry: {ExpiresAt}.",
                context.Id, tokens.ExpiresAt);
        }

        _api.AccessToken = tokens.AccessToken;
        if (_streamListener is not null)
        {
            _streamListener.AccessToken = tokens.AccessToken;
        }

        return tokens.AccessToken;
    }

    private async Task<string> ResolveLocalPathAsync(
        SyncContext context,
        Guid nodeId,
        Guid? parentId,
        string name,
        Dictionary<Guid, string> pathMap,
        CancellationToken cancellationToken)
    {
        var existing = await _stateDb.GetFileRecordByNodeIdAsync(context.StateDatabasePath, nodeId, cancellationToken);
        if (existing is not null)
            return ValidatePathWithinSyncRoot(context.LocalFolderPath, existing.LocalPath);

        // Use the tree-derived path map when available
        if (pathMap.TryGetValue(nodeId, out var relativePath))
            return ValidatePathWithinSyncRoot(context.LocalFolderPath, Path.Combine(context.LocalFolderPath, relativePath));

        // When this node is missing from the map (stale tree/page race), build from parent path
        // to avoid incorrectly materializing the file in sync-root.
        if (parentId.HasValue && pathMap.TryGetValue(parentId.Value, out var parentRelativePath))
            return ValidatePathWithinSyncRoot(context.LocalFolderPath, Path.Combine(context.LocalFolderPath, parentRelativePath, name));

        _logger.LogWarning(
            "Could not resolve tree path for node {NodeId} ('{Name}'); falling back to sync-root path.",
            nodeId,
            name);

        return ValidatePathWithinSyncRoot(context.LocalFolderPath, Path.Combine(context.LocalFolderPath, name));
    }

    private static string ValidatePathWithinSyncRoot(string syncRootPath, string path)
    {
        var fullPath = Path.GetFullPath(path);
        if (!IsPathWithinSyncRoot(syncRootPath, fullPath))
            throw new InvalidOperationException($"Resolved path escapes sync folder: {fullPath}");

        return fullPath;
    }

    private static bool IsPathWithinSyncRoot(string syncRootPath, string candidatePath)
    {
        var root = Path.GetFullPath(syncRootPath);
        var candidate = Path.GetFullPath(candidatePath);

        var comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

        var normalizedRoot = root.EndsWith(Path.DirectorySeparatorChar)
            ? root
            : root + Path.DirectorySeparatorChar;

        return string.Equals(candidate, root, comparison)
            || candidate.StartsWith(normalizedRoot, comparison);
    }

    private static bool IsFolderNodeType(string? nodeType) =>
        string.Equals(nodeType, "Folder", StringComparison.OrdinalIgnoreCase)
        || string.Equals(nodeType, "Directory", StringComparison.OrdinalIgnoreCase);

    private static bool IsFileNodeType(string? nodeType) =>
        string.Equals(nodeType, "File", StringComparison.OrdinalIgnoreCase);

    private static bool IsSymlinkNodeType(string? nodeType) =>
        string.Equals(nodeType, "SymbolicLink", StringComparison.OrdinalIgnoreCase);

    internal static void BuildPathMap(SyncTreeNodeResponse node, string parentPath, Dictionary<Guid, string> map, bool isRoot = false)
    {
        // Root anchor: the virtual root (NodeId == Guid.Empty) and a folder-scoped root both add NO path segment.
        var currentPath = isRoot || node.NodeId == Guid.Empty
            ? parentPath
            : string.IsNullOrEmpty(parentPath) ? node.Name : Path.Combine(parentPath, node.Name);

        if (node.NodeId != Guid.Empty)
            map[node.NodeId] = currentPath;

        foreach (var child in node.Children)
            BuildPathMap(child, currentPath, map);
    }

    /// <summary>
    /// Recursively flattens a server tree into a relative-path → node lookup for files only.
    /// Used by <see cref="ScanLocalDirectoryAsync"/> to detect files already on the server.
    /// </summary>
    private static void BuildServerFileMap(SyncTreeNodeResponse node, string parentPath, Dictionary<string, SyncTreeNodeResponse> map, bool isRoot = false)
    {
        var currentPath = isRoot || node.NodeId == Guid.Empty
            ? parentPath
            : string.IsNullOrEmpty(parentPath) ? node.Name : Path.Combine(parentPath, node.Name);

        if (node.NodeId != Guid.Empty && IsFileNodeType(node.NodeType))
            map.TryAdd(currentPath, node);

        foreach (var child in node.Children)
            BuildServerFileMap(child, currentPath, map);
    }

    /// <summary>
    /// Recursively builds a relative-path → NodeId map for folders only.
    /// Used by <see cref="ApplyLocalChangesAsync"/> to resolve parent folder IDs during uploads.
    /// </summary>
    private static void BuildFolderPathMap(SyncTreeNodeResponse node, string parentPath, IDictionary<string, Guid> map, bool isRoot = false)
    {
        var currentPath = isRoot || node.NodeId == Guid.Empty
            ? parentPath
            : string.IsNullOrEmpty(parentPath) ? node.Name : Path.Combine(parentPath, node.Name);

        if (node.NodeId != Guid.Empty && IsFolderNodeType(node.NodeType))
            map[currentPath] = node.NodeId;

        foreach (var child in node.Children)
            BuildFolderPathMap(child, currentPath, map);
    }

    /// <summary>
    /// Removes remote subtrees owned by sibling scoped contexts from the server tree and
    /// records their relative paths so the local scan can skip the matching local folders.
    /// </summary>
    private SyncTreeNodeResponse PruneScopedFolderExclusions(SyncTreeNodeResponse tree)
    {
        _scopedFolderExcludedPaths.Clear();
        _scopedFolderExcludedNodeIds.Clear();
        if (ExcludedServerFolderIds.Count == 0)
            return tree;

        var excluded = new HashSet<Guid>(ExcludedServerFolderIds);
        var pruned = PruneNode(tree, "", excluded, isRoot: true);
        return pruned ?? tree;
    }

    /// <summary>
    /// Recursively walks the server tree, removing any node whose NodeId is in
    /// <paramref name="excluded"/> (and its entire subtree). Returns <see langword="null"/>
    /// for a pruned node, otherwise the (possibly rebuilt) node.
    /// </summary>
    private SyncTreeNodeResponse? PruneNode(
        SyncTreeNodeResponse node, string parentPath, HashSet<Guid> excluded, bool isRoot)
    {
        var nodePath = isRoot || node.NodeId == Guid.Empty
            ? parentPath
            : string.IsNullOrEmpty(parentPath) ? node.Name : Path.Combine(parentPath, node.Name);

        if (node.NodeId != Guid.Empty && excluded.Contains(node.NodeId))
        {
            _scopedFolderExcludedPaths.Add(nodePath.Replace('\\', '/'));
            CollectAllServerNodeIds(node, _scopedFolderExcludedNodeIds);
            return null; // prune this node and its entire subtree
        }

        if (node.Children.Count == 0)
            return node;

        var keptChildren = new List<SyncTreeNodeResponse>(node.Children.Count);
        foreach (var child in node.Children)
        {
            var kept = PruneNode(child, nodePath, excluded, isRoot: false);
            if (kept is not null)
                keptChildren.Add(kept);
        }

        return keptChildren.Count == node.Children.Count
            ? node
            : node with { Children = keptChildren };
    }

    /// <summary>
    /// Returns <see langword="true"/> when <paramref name="relativePath"/> (relative to the
    /// context's local sync root) lies inside a remote subtree owned by a sibling scoped
    /// context, and therefore must not be synced by this engine.
    /// </summary>
    private bool IsUnderExcludedScopedFolder(string relativePath)
    {
        if (_scopedFolderExcludedPaths.Count == 0)
            return false;

        var comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        var normalized = relativePath.Replace('\\', '/').TrimStart('/');

        foreach (var excluded in _scopedFolderExcludedPaths)
        {
            if (string.Equals(normalized, excluded, comparison)
                || normalized.StartsWith(excluded + "/", comparison))
            {
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// Recursively collects all node IDs (both files and folders) from the server tree
    /// into a set. Used by reverse reconciliation to detect remotely deleted files.
    /// </summary>
    private static void CollectAllServerNodeIds(SyncTreeNodeResponse node, HashSet<Guid> ids)
    {
        if (node.NodeId != Guid.Empty)
            ids.Add(node.NodeId);

        foreach (var child in node.Children)
            CollectAllServerNodeIds(child, ids);
    }

    /// <summary>
    /// Ensures the remote directory chain for a file exists, creating any missing folders.
    /// Returns the server-side NodeId of the immediate parent folder, or null for root-level files.
    /// </summary>
    private async Task<Guid?> EnsureParentFolderAsync(
        SyncContext context,
        string localPath,
        ConcurrentDictionary<string, Guid> folderPathMap,
        CancellationToken cancellationToken)
    {
        var parentDir = Path.GetDirectoryName(localPath);
        if (parentDir is null)
            return null;

        var pathComparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

        if (string.Equals(parentDir, context.LocalFolderPath, pathComparison))
            return _serverFolderId; // File is at sync root → lands directly in the scoped folder (or null for whole-account)

        var relativeDir = Path.GetRelativePath(context.LocalFolderPath, parentDir);

        // Fast path: folder already known from the server tree
        if (folderPathMap.TryGetValue(relativeDir, out var existingId))
            return existingId;

        // Walk the directory segments and create any missing folders on the server.
        // For a folder-scoped sync, folder creation starts inside the scoped root.
        var segments = relativeDir.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        Guid? currentParentId = _serverFolderId;
        var currentPath = "";

        foreach (var segment in segments)
        {
            currentPath = string.IsNullOrEmpty(currentPath) ? segment : Path.Combine(currentPath, segment);

            if (folderPathMap.TryGetValue(currentPath, out var segmentId))
            {
                currentParentId = segmentId;
                continue;
            }

            try
            {
                var folder = await _api.CreateFolderAsync(segment, currentParentId, cancellationToken);
                folderPathMap[currentPath] = folder.Id;
                currentParentId = folder.Id;
                _logger.LogInformation("Created remote folder '{FolderPath}' (NodeId={NodeId}).", currentPath, folder.Id);
            }
            catch (Exception ex) when (ex is NameConflictException
                || (ex is HttpRequestException http && http.StatusCode is System.Net.HttpStatusCode.BadRequest or System.Net.HttpStatusCode.Conflict))
            {
                // Folder already exists — race with another client, or a sibling upload in this
                // pass just created it. The API client reports a duplicate folder name as a
                // NameConflictException (the server answers 409 VALIDATION_ERROR "already exists"),
                // so both exception shapes are handled here. Re-fetch the subtree to find the
                // existing folder.
                _logger.LogDebug(ex, "Folder '{FolderPath}' creation reported a name conflict; looking up existing folder.", currentPath);
                var subtree = await _api.GetFolderTreeAsync(currentParentId, cancellationToken);
                var existing = subtree.Children.FirstOrDefault(c =>
                    string.Equals(c.Name, segment, StringComparison.OrdinalIgnoreCase)
                    && IsFolderNodeType(c.NodeType));

                if (existing is not null)
                {
                    folderPathMap[currentPath] = existing.NodeId;
                    currentParentId = existing.NodeId;
                }
                else
                {
                    throw; // Not a name-conflict — something else went wrong
                }
            }
        }

        return currentParentId;
    }

    /// <summary>
    /// Recursively flattens a server tree into a relative-path → node lookup for folders only.
    /// Used by <see cref="ScanLocalDirectoryAsync"/> to detect deleted directories.
    /// </summary>
    private static void BuildServerFolderMap(SyncTreeNodeResponse node, string parentPath, Dictionary<string, SyncTreeNodeResponse> map, bool isRoot = false)
    {
        var currentPath = isRoot || node.NodeId == Guid.Empty
            ? parentPath
            : string.IsNullOrEmpty(parentPath) ? node.Name : Path.Combine(parentPath, node.Name);

        if (node.NodeId != Guid.Empty && IsFolderNodeType(node.NodeType))
            map.TryAdd(currentPath, node);

        foreach (var child in node.Children)
            BuildServerFolderMap(child, currentPath, map);
    }

    private static bool IsLocallyModified(LocalFileRecord record, string localPath)
    {
        if (!File.Exists(localPath))
            return false;
        var localModified = File.GetLastWriteTimeUtc(localPath);
        // Primary check: mtime is strictly after the last sync timestamp.
        if (localModified > record.LastSyncedAt)
            return true;
        // Secondary check: mtime differs from the recorded mtime at last sync.
        // Catches the case where a file write completed with an mtime that falls
        // within the LastSyncedAt window (e.g. mtime == LastSyncedAt or the sync
        // pass ran concurrently with the write), so the strict > check missed it.
        if (localModified != record.LocalModifiedAt)
            return true;
        return false;
    }

    private static async Task<string> ComputeFileHashAsync(string path, CancellationToken cancellationToken)
    {
        // Use shared-read mode so files open in other apps (e.g. Office) don't block hash computation.
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete);
        return await ComputeStreamHashAsync(stream, cancellationToken);
    }

    private static async Task<string> ComputeStreamHashAsync(Stream stream, CancellationToken cancellationToken)
    {
        var hash = await System.Security.Cryptography.SHA256.HashDataAsync(stream, cancellationToken);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    [SupportedOSPlatform("linux")]
    private static int? TryGetUnixFileMode(string path)
    {
        try
        { return (int)File.GetUnixFileMode(path); }
        catch { return null; }
    }

    /// <summary>
    /// Checks that a file's size is stable (not actively being written to) by sampling
    /// the size before and after <see cref="FileStabilityDelay"/>. Throws
    /// <see cref="FileStillGrowingException"/> if the size changed.
    /// </summary>
    private async Task WaitForFileStabilityAsync(string path, CancellationToken cancellationToken)
    {
        long sizeBefore;
        try
        {
            sizeBefore = new FileInfo(path).Length;
        }
        catch (FileNotFoundException)
        {
            return; // File vanished — let the caller handle the missing file.
        }

        await Task.Delay(FileStabilityDelay, cancellationToken);

        long sizeAfter;
        try
        {
            sizeAfter = new FileInfo(path).Length;
        }
        catch (FileNotFoundException)
        {
            return;
        }

        if (sizeBefore != sizeAfter)
        {
            throw new FileStillGrowingException(path, sizeBefore, sizeAfter);
        }
    }

    /// <summary>
    /// Opens a file for reading using a 4-tier strategy for handling files locked by other processes.
    /// </summary>
    /// <param name="path">Full path to the file.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A readable stream for the file.</returns>
    /// <exception cref="LockedFileException">Thrown when the file is still inaccessible after all tiers.</exception>
    private async Task<Stream> OpenFileForSyncAsync(string path, CancellationToken cancellationToken)
    {
        // Tier 1: shared-read open (FileShare.ReadWrite | FileShare.Delete).
        // Fixes the common case where apps such as modern Office hold ReadWrite+Delete share
        // but still allow concurrent readers.
        try
        {
            return new FileStream(path, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
        }
        catch (IOException ex) when (IsFileLockedIOException(ex))
        {
            _logger.LogDebug("Tier 1 sharing violation on {Path}; attempting Tier 2 retry.", path);
        }

        // Tier 2: retry with backoff for transient locks (antivirus scanners, indexers).
        for (var attempt = 1; attempt <= 3; attempt++)
        {
            await Task.Delay(Tier2RetryDelay, cancellationToken);
            try
            {
                return new FileStream(path, FileMode.Open, FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete);
            }
            catch (IOException ex) when (IsFileLockedIOException(ex))
            {
                _logger.LogDebug("Tier 2 attempt {Attempt}/3 still locked on {Path}.", attempt, path);
            }
        }

        // Tier 3: VSS shadow copy (Windows-only; returns null on Linux/macOS or if VSS fails).
        var vssStream = await _lockedFileReader.TryReadLockedFileAsync(path, cancellationToken);
        if (vssStream is not null)
        {
            _logger.LogInformation("Opened {Path} via VSS shadow copy (Tier 3).", path);
            return vssStream;
        }

        // Tier 4: defer — all strategies exhausted.
        throw new LockedFileException(path);
    }

    // ── Issue #51: Case-sensitivity helpers ─────────────────────────────────

    /// <summary>
    /// On case-insensitive filesystems (Windows, macOS), checks whether a file
    /// with different casing already exists at <paramref name="localPath"/>.
    /// If so, renames the incoming path to <c>filename (case conflict).ext</c>.
    /// </summary>
    internal static string ResolveCaseConflict(string localPath)
    {
        // Only applies on case-insensitive filesystems.
        if (!IsCaseInsensitiveFileSystem())
            return localPath;

        var directory = Path.GetDirectoryName(localPath);
        if (directory is null || !Directory.Exists(directory))
            return localPath;

        var fileName = Path.GetFileName(localPath);
        string[] siblings;
        try
        { siblings = Directory.GetFileSystemEntries(directory); }
        catch { return localPath; }

        foreach (var existing in siblings)
        {
            var existingName = Path.GetFileName(existing);
            // Same name ignoring case, but different actual casing → conflict.
            if (string.Equals(existingName, fileName, StringComparison.OrdinalIgnoreCase)
                && !string.Equals(existingName, fileName, StringComparison.Ordinal))
            {
                return BuildCaseConflictPath(localPath);
            }
        }

        return localPath;
    }

    /// <summary>
    /// Builds a case-conflict path: <c>{baseName} (case conflict).ext</c>.
    /// </summary>
    internal static string BuildCaseConflictPath(string originalPath)
    {
        var directory = Path.GetDirectoryName(originalPath) ?? string.Empty;
        var ext = Path.GetExtension(originalPath);
        var baseName = Path.GetFileNameWithoutExtension(originalPath);

        var candidate = Path.Combine(directory, $"{baseName} (case conflict){ext}");
        var n = 1;
        while (File.Exists(candidate))
        {
            candidate = Path.Combine(directory, $"{baseName} (case conflict {n}){ext}");
            n++;
        }
        return candidate;
    }

    private sealed class InlineProgress<T> : IProgress<T>
    {
        private readonly Action<T> _onReport;

        public InlineProgress(Action<T> onReport)
        {
            _onReport = onReport;
        }

        public void Report(T value) => _onReport(value);
    }

    /// <summary>
    /// Returns <c>true</c> on Windows and macOS (case-insensitive filesystems).
    /// </summary>
    private static bool IsCaseInsensitiveFileSystem() =>
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS();

    // ── FileSystemWatcher handlers ──────────────────────────────────────────

    // Issue #44: inotify limit check (Linux only).
    private void CheckInotifyLimit()
    {
        const int MinWatches = 65536;
        try
        {
            var raw = File.ReadAllText("/proc/sys/fs/inotify/max_user_watches").Trim();
            if (int.TryParse(raw, out int limit) && limit < MinWatches)
            {
                _logger.LogWarning(
                    "inotify.watch_limit_low Limit={Limit} Recommended={Recommended}",
                    limit, MinWatches);
                _logger.LogWarning(
                    "Fix: echo 'fs.inotify.max_user_watches={Recommended}' | sudo tee /etc/sysctl.d/50-dotnetcloud.conf && sudo sysctl --system",
                    MinWatches);
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Could not read inotify watch limit.");
        }
    }

    // Issue #45: long-path support on Windows.
    private static string ToWindowsLongPath(string path)
    {
        if (!OperatingSystem.IsWindows() || path.StartsWith(@"\\?\", StringComparison.Ordinal))
            return path;
        return @"\\?\" + Path.GetFullPath(path);
    }

    private void OnFileSystemChanged(object sender, FileSystemEventArgs e)
    {
        if (_activeContext is null || _paused)
            return;

        // Hot-reload .syncignore when the user edits it so new rules take
        // effect immediately without restarting the engine.
        if (Path.GetFileName(e.FullPath).Equals(".syncignore", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                _logger.LogInformation("Reloading .syncignore rules (file changed on disk).");
                _syncIgnore.Initialize(_activeContext.LocalFolderPath);
            }
            catch (IOException ex)
            {
                // File may still be locked by the download process; skip this
                // reload — the next FSW event or sync pass will pick it up.
                _logger.LogWarning(ex, "Could not reload .syncignore (file locked); will retry on next change.");
            }
        }

        // Pre-filter: skip events for known-ignored files to reduce unnecessary sync passes.
        var relativePath = Path.GetRelativePath(_activeContext.LocalFolderPath, e.FullPath);
        if (_syncIgnore.IsIgnored(relativePath))
            return;

        _logger.LogInformation(
            "FileSystemWatcher trigger: ChangeType={ChangeType}, Path={Path}.",
            e.ChangeType,
            e.FullPath);
        ScheduleDebouncedSync();
    }

    private void OnFileSystemRenamed(object sender, RenamedEventArgs e)
    {
        if (_activeContext is null || _paused)
            return;

        // Pre-filter: skip events for known-ignored files.
        var newRelPath = Path.GetRelativePath(_activeContext.LocalFolderPath, e.FullPath);
        if (_syncIgnore.IsIgnored(newRelPath))
            return;

        _logger.LogInformation(
            "FileSystemWatcher trigger: ChangeType=Renamed, OldPath={OldPath}, NewPath={NewPath}.",
            e.OldFullPath,
            e.FullPath);
        ScheduleDebouncedSync();
    }

    /// <summary>
    /// Resets the FSW debounce timer. A sync pass fires only after
    /// <see cref="FswDebounceDelay"/> elapses with no further events.
    /// </summary>
    private void ScheduleDebouncedSync()
    {
        lock (_fswDebounceLock)
        {
            _fswDebounceCts?.Cancel();
            _fswDebounceCts?.Dispose();
            _fswDebounceCts = new CancellationTokenSource();
            var token = _fswDebounceCts.Token;
            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(FswDebounceDelay, token);
                    if (_activeContext is not null)
                        await SyncAsync(_activeContext, _cts?.Token ?? default);
                }
                catch (OperationCanceledException)
                {
                    // Debounce reset — new event arrived, this timer is superseded.
                }
            }, CancellationToken.None);
        }
    }

    // Issue #57: handle FSW.Error to detect internal buffer overflows or watch failures.
    private void OnFileSystemWatcherError(object sender, ErrorEventArgs e)
    {
        var ex = e.GetException();
        _logger.LogError(ex,
            "FileSystemWatcher error for context {ContextId}. Falling back to polling.",
            _activeContext?.Id);

        _pollingFallback = true;

        // Disable the broken watcher to avoid repeated errors.
        if (_watcher is not null)
            _watcher.EnableRaisingEvents = false;

        // Raise a status change so the tray UI can notify the user.
        if (_activeContext is not null)
        {
            StatusChanged?.Invoke(this, new SyncStatusChangedEventArgs
            {
                Context = _activeContext,
                Status = new SyncStatus
                {
                    State = _state,
                    LastError = $"File watcher error: {ex.Message}. Switched to polling.",
                },
            });
        }
    }

    // ── Periodic full scan ──────────────────────────────────────────────────

    private async Task RunPeriodicScanAsync(SyncContext context, CancellationToken cancellationToken)
    {
        // When inotify is unavailable, fall back to a 30-second polling interval.
        // When SSE is connected, extend poll interval to 5 minutes (safety net only).
        var interval = _pollingFallback ? TimeSpan.FromSeconds(30) : context.FullScanInterval;
        var offlineBackoff = TimeSpan.FromSeconds(15);
        var maxOfflineBackoff = TimeSpan.FromMinutes(5);

        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(interval, cancellationToken);
                // Adjust interval: longer when SSE is active (push-based), shorter when polling.
                if (_streamListener?.IsConnected == true)
                    interval = TimeSpan.FromMinutes(5);
                else
                    interval = _pollingFallback ? TimeSpan.FromSeconds(30) : context.FullScanInterval;
                _logger.LogDebug("Periodic full scan triggered for context {ContextId}.", context.Id);
                await SyncAsync(context, cancellationToken);

                // On success, reset the offline backoff window.
                offlineBackoff = TimeSpan.FromSeconds(15);

                // If the pass ended offline, retry sooner, doubling the delay up to a cap.
                // This backs off exponentially instead of hammering a dead server.
                if (_state == SyncState.Offline)
                {
                    interval = offlineBackoff;
                    offlineBackoff = TimeSpan.FromTicks(
                        Math.Min(offlineBackoff.Ticks * 2, maxOfflineBackoff.Ticks));
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Periodic scan failed for context {ContextId}.", context.Id);
            }
        }
    }

    // ── SSE event handler ───────────────────────────────────────────────────

    private void OnSseNotification(object? sender, SyncChangedEventArgs e)
    {
        if (_paused || _activeContext is null || _cts?.IsCancellationRequested == true)
            return;

        _logger.LogDebug("SSE push notification received (sequence={Sequence}). Triggering sync pass.",
            e.LatestSequence);

        _ = Task.Run(() => SyncAsync(_activeContext, _cts?.Token ?? default), _cts?.Token ?? default);
    }

    // ── Cursor acknowledgement ──────────────────────────────────────────────

    /// <summary>
    /// Sends the current local cursor to the server as an ack, enabling server-side
    /// per-device cursor tracking and recovery after reinstallation.
    /// Best-effort: failures are logged but do not break the sync pass.
    /// </summary>
    private async Task AcknowledgeCursorToServerAsync(SyncContext context, CancellationToken cancellationToken)
    {
        if (DeviceId is null)
            return;

        try
        {
            var cursor = await _stateDb.GetSyncCursorAsync(context.StateDatabasePath, cancellationToken);
            if (cursor is null)
                return;

            // Decode cursor to get the sequence number
            var decoded = DecodeCursorSequence(cursor);
            if (decoded is null)
                return;

            await _api.AcknowledgeCursorAsync(DeviceId.Value, decoded.Value, cancellationToken);
            _logger.LogDebug("Acknowledged cursor (sequence={Sequence}) to server for device {DeviceId}.",
                decoded.Value, DeviceId.Value);
        }
        catch (Exception ex)
        {
            // Best-effort — don't break the sync pass
            _logger.LogDebug(ex, "Failed to acknowledge cursor to server.");
        }
    }

    /// <summary>
    /// Decodes a base64 cursor string to extract the sequence number.
    /// Cursor format: base64("{userId}:{sequence}")
    /// </summary>
    private static long? DecodeCursorSequence(string cursor)
    {
        try
        {
            var raw = System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(cursor));
            var colon = raw.LastIndexOf(':');
            if (colon < 1)
                return null;
            return long.TryParse(raw[(colon + 1)..], out var seq) ? seq : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// If this device has no local cursor but the server has a stored cursor,
    /// restore it to avoid a full re-sync. Best-effort: failures fall back to full sync.
    /// </summary>
    private async Task RecoverCursorFromServerAsync(SyncContext context, CancellationToken cancellationToken)
    {
        _isFullSync = false;
        _fullSyncTotalItems = 0;
        _fullSyncCompletedItems = 0;

        if (DeviceId is null)
            return;

        try
        {
            var localCursor = await _stateDb.GetSyncCursorAsync(context.StateDatabasePath, cancellationToken);
            if (localCursor is not null)
                return; // Already have a local cursor — nothing to recover

            var serverCursor = await _api.GetDeviceCursorAsync(DeviceId.Value, cancellationToken);
            if (serverCursor?.Cursor is null)
            {
                _isFullSync = true;
                _logger.LogInformation("No server-side cursor for device {DeviceId}. Full sync required.", DeviceId.Value);
                return;
            }

            await _stateDb.UpdateSyncCursorAsync(context.StateDatabasePath, serverCursor.Cursor, cancellationToken);
            _logger.LogInformation(
                "Recovered server-side cursor for device {DeviceId}: sequence={Sequence}. Skipping full re-sync.",
                DeviceId.Value, serverCursor.LastAcknowledgedSequence);
        }
        catch (Exception ex)
        {
            _isFullSync = true;
            _logger.LogDebug(ex, "Server-side cursor recovery failed — will do full sync.");
        }
    }

    // ── State helpers ───────────────────────────────────────────────────────

    private void SetState(SyncState state, SyncContext context)
    {
        _state = state;
        if (state != SyncState.Error)
            _lastError = null;

        StatusChanged?.Invoke(this, new SyncStatusChangedEventArgs
        {
            Context = context,
            Status = new SyncStatus { State = state, LastError = _lastError },
        });
    }

    /// <summary>
    /// Fires a <see cref="StatusChanged"/> event with full-sync progress information.
    /// Used during full re-sync to show meaningful progress to the user.
    /// </summary>
    private void ReportFullSyncProgress(
        SyncContext context,
        string phaseLabel,
        int completedItems,
        int totalItems,
        int pendingUploads = 0,
        int pendingDownloads = 0)
    {
        _fullSyncCompletedItems = completedItems;
        _fullSyncTotalItems = totalItems;

        StatusChanged?.Invoke(this, new SyncStatusChangedEventArgs
        {
            Context = context,
            Status = new SyncStatus
            {
                State = SyncState.Syncing,
                IsFullSync = _isFullSync,
                FullSyncPhaseLabel = phaseLabel,
                FullSyncCompletedItems = completedItems,
                FullSyncTotalItems = totalItems,
                PendingUploads = pendingUploads,
                PendingDownloads = pendingDownloads,
            },
        });
    }

    /// <summary>
    /// Fires a <see cref="StatusChanged"/> event with a phase label for the current sync pass.
    /// Unlike <see cref="ReportFullSyncProgress"/>, this does not require <see cref="_isFullSync"/>
    /// to be <see langword="true"/> and sets <see cref="SyncStatus.IsFullSync"/> to <see langword="false"/>,
    /// making it suitable for reporting progress during regular (non-full) sync cycles.
    /// </summary>
    private void ReportPhaseProgress(
        SyncContext context,
        string phaseLabel,
        int completedItems,
        int totalItems,
        int pendingUploads = 0,
        int pendingDownloads = 0)
    {
        StatusChanged?.Invoke(this, new SyncStatusChangedEventArgs
        {
            Context = context,
            Status = new SyncStatus
            {
                State = SyncState.Syncing,
                IsFullSync = false,
                FullSyncPhaseLabel = phaseLabel,
                FullSyncCompletedItems = completedItems,
                FullSyncTotalItems = totalItems,
                PendingUploads = pendingUploads,
                PendingDownloads = pendingDownloads,
            },
        });
    }
}
