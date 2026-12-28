using System.Collections.ObjectModel;
using DotNetCloud.Client.Core;
using DotNetCloud.Client.Core.LocalState;
using DotNetCloud.Client.Core.Sync;
using DotNetCloud.Client.Core.VirtualFiles;
using DotNetCloud.Client.SyncTray.Notifications;
using Microsoft.Extensions.Logging;

namespace DotNetCloud.Client.SyncTray.ViewModels;

/// <summary>
/// View-model for the tray icon.  Aggregates sync status across all connected
/// accounts and exposes the properties that drive the tray icon, tooltip, and
/// context menu.
/// </summary>
public sealed class TrayViewModel : ViewModelBase
{
    private readonly ISyncContextManager _syncManager;
    private readonly IChatSignalRClient _chatSignalRClient;
    private readonly INotificationService _notifications;
    private readonly ILogger<TrayViewModel> _logger;

    private TrayState _overallState = TrayState.Offline;
    private string _tooltip = "DotNetCloud Sync \u2014 service not running";
    private bool _isSyncing;
    private bool _isPaused;
    private int _conflictCount;
    private int _chatUnreadCount;
    private bool _chatHasMentions;
    private bool _isMuteChatNotifications;
    private bool _isUpdateAvailable;
    private string? _updateVersion;
    private bool _isUpdateDownloaded;
    private bool _isUpdateDownloading;
    private string? _downloadedUpdateVersion;
    private string? _downloadedUpdatePath;

    // Keyed by context ID for O(1) lookup on push events.
    private readonly Dictionary<Guid, AccountViewModel> _accounts = [];
    private readonly List<AccountViewModel> _accountList = [];
    // Folder row view-models keyed by context ID (mirrors _accounts for the Settings folder list).
    private readonly Dictionary<Guid, SyncFolderViewModel> _folderVmByContext = [];

    // Active transfers: keyed by TransferKey (contextId:fileName:direction) for O(1) update.
    private readonly Dictionary<string, ActiveTransferViewModel> _transfersById = [];
    private readonly ObservableCollection<ActiveTransferViewModel> _activeTransfers = [];

    // Synchronization lock for thread-safe access to transfer tracking collections.
    private readonly object _transferLock = new();

    // Chat unread aggregation keyed by channel ID.
    private readonly Dictionary<string, ChatUnreadCountUpdatedEventArgs> _chatUnreadByChannel =
        new(StringComparer.OrdinalIgnoreCase);

    // Channel display names keyed by channel ID, populated from incoming messages.
    private readonly Dictionary<string, string> _chatChannelNames =
        new(StringComparer.OrdinalIgnoreCase);

    // 24-hour recurring conflict reminder (Task 3.5c).
    private DateTime _lastConflictNotificationUtc = DateTime.MinValue;
    private Timer? _conflictReminderTimer;

    // Per-sync-cycle error aggregation keyed by context ID.
    private readonly Dictionary<Guid, List<string>> _cycleErrors = [];

    // VFS (files on-demand) status
    private readonly VirtualFileSettings _vfsSettings;
    private readonly ILocalStateDb _localStateDb;
    private Timer? _vfsStatusTimer;
    private int _cloudOnlyFileCount;
    private int _hydratedFileCount;
    private long _cacheSizeBytes;
    private bool _isHydrating;
    private string? _hydrationFileName;

    // ── Properties ────────────────────────────────────────────────────────

    /// <summary>Aggregate tray state computed from all sync contexts.</summary>
    public TrayState OverallState
    {
        get => _overallState;
        private set => SetProperty(ref _overallState, value);
    }

    /// <summary>Tooltip text shown on tray icon hover.</summary>
    public string Tooltip
    {
        get => _tooltip;
        private set => SetProperty(ref _tooltip, value);
    }

    /// <summary>Whether any context is currently syncing.</summary>
    public bool IsSyncing
    {
        get => _isSyncing;
        private set => SetProperty(ref _isSyncing, value);
    }

    /// <summary>Whether all contexts are paused.</summary>
    public bool IsPaused
    {
        get => _isPaused;
        private set => SetProperty(ref _isPaused, value);
    }

    /// <summary>Total number of unresolved conflict copies requiring user attention.</summary>
    public int ConflictCount
    {
        get => _conflictCount;
        private set
        {
            if (SetProperty(ref _conflictCount, value))
                OnPropertyChanged(nameof(HasConflicts));
        }
    }

    /// <summary>Whether any unresolved conflict copies exist.</summary>
    public bool HasConflicts => _conflictCount > 0;

    /// <summary>Total unread chat messages across channels.</summary>
    public int ChatUnreadCount
    {
        get => _chatUnreadCount;
        private set => SetProperty(ref _chatUnreadCount, value);
    }

    /// <summary>Whether any channel currently has unread mentions.</summary>
    public bool ChatHasMentions
    {
        get => _chatHasMentions;
        private set => SetProperty(ref _chatHasMentions, value);
    }

    /// <summary>Whether chat popup notifications are muted.</summary>
    public bool IsMuteChatNotifications
    {
        get => _isMuteChatNotifications;
        set => SetProperty(ref _isMuteChatNotifications, value);
    }

    /// <summary>Whether a software update is available for this client.</summary>
    public bool IsUpdateAvailable
    {
        get => _isUpdateAvailable;
        private set => SetProperty(ref _isUpdateAvailable, value);
    }

    /// <summary>The version number of the available update, if any.</summary>
    public string? UpdateVersion
    {
        get => _updateVersion;
        private set => SetProperty(ref _updateVersion, value);
    }

    /// <summary>Whether an update has been downloaded and is ready to apply.</summary>
    public bool IsUpdateDownloaded
    {
        get => _isUpdateDownloaded;
        private set => SetProperty(ref _isUpdateDownloaded, value);
    }

    /// <summary>Whether a background update download is in progress.</summary>
    public bool IsUpdateDownloading
    {
        get => _isUpdateDownloading;
        internal set => SetProperty(ref _isUpdateDownloading, value);
    }

    /// <summary>Version of the downloaded update, if any.</summary>
    public string? DownloadedUpdateVersion
    {
        get => _downloadedUpdateVersion;
        private set => SetProperty(ref _downloadedUpdateVersion, value);
    }

    /// <summary>Path of the downloaded update file, if any.</summary>
    public string? DownloadedUpdatePath
    {
        get => _downloadedUpdatePath;
        private set => SetProperty(ref _downloadedUpdatePath, value);
    }

    // ── VFS (files on-demand) properties ──────────────────────────────────

    /// <summary>Number of cloud-only (placeholder) files.</summary>
    public int CloudOnlyFileCount
    {
        get => _cloudOnlyFileCount;
        private set => SetProperty(ref _cloudOnlyFileCount, value);
    }

    /// <summary>Number of hydrated (locally cached) files.</summary>
    public int HydratedFileCount
    {
        get => _hydratedFileCount;
        private set => SetProperty(ref _hydratedFileCount, value);
    }

    /// <summary>Current size of the local content cache in bytes.</summary>
    public long CacheSizeBytes
    {
        get => _cacheSizeBytes;
        private set => SetProperty(ref _cacheSizeBytes, value);
    }

    /// <summary>Whether a file is currently being hydrated (downloaded on demand).</summary>
    public bool IsHydrating
    {
        get => _isHydrating;
        private set => SetProperty(ref _isHydrating, value);
    }

    /// <summary>Name of the file currently being hydrated, if any.</summary>
    public string? HydrationFileName
    {
        get => _hydrationFileName;
        private set => SetProperty(ref _hydrationFileName, value);
    }

    /// <summary>Snapshot list of connected account view-models.</summary>
    public IReadOnlyList<AccountViewModel> Accounts => _accountList;

    /// <summary>Observable list of active and recently completed file transfers.</summary>
    public ObservableCollection<ActiveTransferViewModel> ActiveTransfers => _activeTransfers;

    // ── Events ────────────────────────────────────────────────────────────

    /// <summary>
    /// Raised when the user requests opening the quick-reply window for a channel.
    /// Arguments: (channelId, channelDisplayName, serverBaseUrl).
    /// </summary>
    internal event Action<string, string, string>? OpenQuickReplyRequested;

    // ── Constructor ───────────────────────────────────────────────────────

    /// <summary>Initializes a new <see cref="TrayViewModel"/>.</summary>
    public TrayViewModel(
        ISyncContextManager syncManager,
        IChatSignalRClient chatSignalRClient,
        INotificationService notifications,
        VirtualFileSettings vfsSettings,
        ILocalStateDb localStateDb,
        ILogger<TrayViewModel> logger)
    {
        _syncManager = syncManager;
        _chatSignalRClient = chatSignalRClient;
        _notifications = notifications;
        _vfsSettings = vfsSettings;
        _localStateDb = localStateDb;
        _logger = logger;
        _notifications.OnNotificationActivated = OnNotificationActivated;

        _syncManager.SyncProgress += OnSyncProgress;
        _syncManager.SyncComplete += OnSyncComplete;
        _syncManager.SyncError += OnSyncError;
        _syncManager.ConflictDetected += OnConflictDetected;
        _syncManager.ConflictAutoResolved += OnConflictAutoResolved;
        _syncManager.TransferProgress += OnTransferProgress;
        _syncManager.TransferComplete += OnTransferComplete;
        _chatSignalRClient.OnUnreadCountUpdated += OnUnreadCountUpdated;
        _chatSignalRClient.OnNewChatMessage += OnNewChatMessage;

        // Start a 1-hour periodic timer to check for stale unresolved conflicts.
        _conflictReminderTimer = new Timer(
            _ => CheckConflictReminder(),
            state: null,
            dueTime: TimeSpan.FromHours(1),
            period: TimeSpan.FromHours(1));

        // Start 30-second VFS status refresh when FilesOnDemand is active.
        RefreshVfsMode();

        _ = Task.Run(async () =>
        {
            try
            {
                await _chatSignalRClient.ConnectAsync();
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Chat SignalR client connection failed or is unavailable.");
            }
        });
    }

    // ── Commands (called from TrayIconManager / menu) ─────────────────────

    /// <summary>Refreshes account list from the sync context manager.</summary>
    public async Task RefreshAccountsAsync()
    {
        try
        {
            var contexts = await _syncManager.GetContextsAsync();
            _logger.LogInformation("RefreshAccounts: received {Count} context(s).", contexts.Count);
            UpdateAccounts(contexts);

            // Populate live status for each context.
            foreach (var ctx in contexts)
            {
                var status = await _syncManager.GetStatusAsync(ctx.Id);
                if (status is not null && _accounts.TryGetValue(ctx.Id, out var vm))
                {
                    vm.State = status.State.ToString();
                    vm.PendingUploads = status.PendingUploads;
                    vm.PendingDownloads = status.PendingDownloads;
                    vm.LastSyncedAt = status.LastSyncedAt;
                    vm.LastError = status.LastError;

                    if (_folderVmByContext.TryGetValue(ctx.Id, out var folderVm))
                        folderVm.State = status.State.ToString();
                }
            }

            UpdateAggregateState();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to refresh accounts.");
        }
    }

    /// <summary>Triggers an immediate sync for all accounts.</summary>
    public async Task SyncNowAllAsync()
    {
        foreach (var account in _accountList)
        {
            try
            {
                await _syncManager.SyncNowAsync(account.ContextId);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "SyncNow failed for context {Id}.", account.ContextId);
            }
        }
    }

    /// <summary>Triggers an immediate sync for a specific context.</summary>
    public Task SyncNowAsync(Guid contextId) => _syncManager.SyncNowAsync(contextId);

    /// <summary>Pauses sync for all accounts.</summary>
    public async Task PauseAllAsync()
    {
        foreach (var account in _accountList)
        {
            try
            {
                await _syncManager.PauseAsync(account.ContextId);
                account.State = "Paused";
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Pause failed for context {Id}.", account.ContextId);
            }
        }

        UpdateAggregateState();
    }

    /// <summary>Resumes sync for all paused accounts.</summary>
    public async Task ResumeAllAsync()
    {
        foreach (var account in _accountList)
        {
            try
            {
                await _syncManager.ResumeAsync(account.ContextId);
                account.State = "Idle";
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Resume failed for context {Id}.", account.ContextId);
            }
        }

        UpdateAggregateState();
    }

    /// <summary>
    /// Removes a single (non-default) folder and its sync context. The default
    /// whole-account folder is never removable and this method refuses it.
    /// </summary>
    public async Task RemoveFolderAsync(Guid contextId)
    {
        if (_folderVmByContext.TryGetValue(contextId, out var folderVm) && folderVm.IsDefault)
        {
            _logger.LogWarning("Refusing to remove the default (whole-account) folder {ContextId}.", contextId);
            return;
        }

        try
        {
            await _syncManager.RemoveContextAsync(contextId);
            // Rebuild account/folder lists from the remaining contexts (also refreshes state).
            await RefreshAccountsAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to remove folder {Id}.", contextId);
        }
    }

    /// <summary>Removes the entire account (all folder contexts).</summary>
    public async Task RemoveAccountAsync()
    {
        var ids = _accountList.Select(a => a.ContextId).ToList();
        foreach (var contextId in ids)
        {
            try
            {
                await _syncManager.RemoveContextAsync(contextId);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to remove context {Id} while removing account.", contextId);
            }
        }

        _accounts.Clear();
        _accountList.Clear();
        _folderVmByContext.Clear();
        UpdateAggregateState();
        OnPropertyChanged(nameof(Accounts));
    }

    /// <summary>Opens the Conflicts panel in the Settings window.</summary>
    public async Task OpenConflictsAsync()
    {
        // Implementation wires to SettingsViewModel when available;
        // the event-based navigation is handled by the UI layer.
        await Task.CompletedTask;
    }

    /// <summary>Marks a conflict as resolved; decrements the conflict count.</summary>
    public void OnConflictResolved()
    {
        if (ConflictCount > 0)
        {
            ConflictCount--;
            UpdateAggregateState();
        }
    }

    /// <summary>
    /// Called by the background update checker or update dialog when a newer version
    /// is discovered. Sets the <see cref="IsUpdateAvailable"/> flag and shows a
    /// system notification.
    /// </summary>
    public void OnUpdateAvailable(object? sender, DotNetCloud.Core.DTOs.UpdateCheckResult result)
    {
        IsUpdateAvailable = result.IsUpdateAvailable;
        UpdateVersion = result.IsUpdateAvailable ? result.LatestVersion : null;

        if (result.IsUpdateAvailable)
        {
            _notifications.ShowNotification(
                "DotNetCloud Update Available",
                $"Version {result.LatestVersion} is ready to download.",
                NotificationType.Info,
                result.ReleaseUrl,
                groupKey: "updates",
                replaceKey: "update-available");
        }
    }

    /// <summary>
    /// Records that an update has finished downloading in the background.
    /// </summary>
    /// <param name="version">Version of the downloaded update.</param>
    /// <param name="path">Path to the downloaded update file.</param>
    public void SetDownloadedUpdate(string? version, string? path)
    {
        DownloadedUpdateVersion = version;
        DownloadedUpdatePath = path;
        IsUpdateDownloaded = !string.IsNullOrWhiteSpace(path);
    }

    /// <summary>
    /// Shows a notification that an update has been downloaded and is ready to apply.
    /// </summary>
    /// <param name="version">Version of the downloaded update.</param>
    public void NotifyUpdateDownloaded(string version)
    {
        _notifications.ShowNotification(
            "DotNetCloud Update Downloaded",
            $"Version {version} is ready — restart to apply.",
            NotificationType.Info,
            groupKey: "updates",
            replaceKey: "update-downloaded");
    }

    /// <summary>
    /// Shows a desktop notification when a newly added account registered but failed to
    /// start (for example, the virtual-sync provider could not initialise on this device).
    /// The Settings window's add-account error text is hidden once the account exists, and
    /// first-run onboarding never opens that window, so the notification is what reaches
    /// the user.
    /// </summary>
    /// <param name="errorMessage">Error reported by the sync context.</param>
    internal void NotifyAccountStartFailed(string errorMessage)
    {
        _notifications.ShowNotification(
            "DotNetCloud Sync — account could not start",
            $"{errorMessage} Open Settings → General → Storage Mode to switch to Physical sync.",
            NotificationType.Warning,
            groupKey: "account-setup",
            replaceKey: "account-setup-error");
    }

    // ── VFS status helpers ──────────────────────────────────────────────

    /// <summary>Test seam: whether the 30-second VFS status timer is currently running.</summary>
    internal bool HasVfsStatusTimer => _vfsStatusTimer is not null;

    /// <summary>
    /// Starts the 30-second VFS status timer when <see cref="VirtualFileStorageMode.FilesOnDemand"/>
    /// is active (and no timer exists) and disposes it otherwise. Called from the constructor and
    /// after a storage mode is chosen during first-run setup (the tray view-model is constructed
    /// before that choice).
    /// </summary>
    internal void RefreshVfsMode()
    {
        if (_vfsSettings.StorageMode == VirtualFileStorageMode.FilesOnDemand)
        {
            if (_vfsStatusTimer is null)
            {
                _vfsStatusTimer = new Timer(
                    _ => _ = RefreshVfsStatsAsync(),
                    state: null,
                    dueTime: TimeSpan.FromSeconds(5),
                    period: TimeSpan.FromSeconds(30));
            }
        }
        else
        {
            _vfsStatusTimer?.Dispose();
            _vfsStatusTimer = null;
        }
    }

    /// <summary>
    /// Periodically refreshes VFS file counts from the local state database.
    /// Updates cloud-only vs hydrated file counts and cache size for the tray tooltip.
    /// </summary>
    private async Task RefreshVfsStatsAsync()
    {
        try
        {
            var registrations = await _syncManager.GetContextsAsync();
            int totalCloudOnly = 0;
            int totalHydrated = 0;

            foreach (var reg in registrations)
            {
                var dbPath = Path.Combine(reg.DataDirectory, "state.db");
                var records = await _localStateDb.GetAllFileRecordsAsync(dbPath);
                foreach (var record in records)
                {
                    if (record.HydrationState == HydrationState.CloudOnly)
                        totalCloudOnly++;
                    else
                        totalHydrated++;
                }
            }

            CloudOnlyFileCount = totalCloudOnly;
            HydratedFileCount = totalHydrated;
            CacheSizeBytes = _vfsSettings.MaxCacheSizeBytes;

            UpdateAggregateState();
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Failed to refresh VFS stats.");
        }
    }

    // ── Sync event handlers ─────────────────────────────────────────────
    // NOTE: These handlers run on the thread that raises the event (sync engine
    // thread or test thread).  Avalonia's property-binding infrastructure handles
    // cross-thread marshal automatically, so no manual Dispatcher.UIThread.Post
    // is required.

    /// <summary>
    /// Raised when a <see cref="SyncProgress"/> event arrives from the sync engine,
    /// carrying the full <see cref="SyncStatus"/> snapshot.
    /// Subscribers (e.g. <see cref="SyncProgressViewModel"/>) use this to update
    /// phase labels, session byte counts, and other progress-derived properties.
    /// </summary>
    public event Action<SyncStatus>? SyncStatusUpdated;

    /// <summary>
    /// Raised when pending upload/download counts change (e.g. after a file
    /// finishes transferring). Lets the Sync Progress window refresh its counts.
    /// </summary>
    public event Action? PendingCountsUpdated;

    private void OnSyncProgress(object? sender, SyncProgressEventArgs e)
    {
        if (_accounts.TryGetValue(e.ContextId, out var vm))
        {
            var stateStr = e.Status.State.ToString();
            if (stateStr == "Syncing" && vm.State != "Syncing")
            {
                // New sync cycle starting — reset per-cycle error aggregation.
                lock (_transferLock)
                {
                    _cycleErrors.Remove(e.ContextId);
                }
            }

            vm.State = stateStr;
            SetFolderState(e.ContextId, stateStr);

            // Only apply pending counts when the engine reports a non-zero value.
            // State/phase-transition events (e.g. the initial "Syncing" state) carry
            // 0 counts and must not wipe the live counts that OnTransferComplete
            // decrements as each file completes.
            if (e.Status.PendingUploads > 0 || e.Status.PendingDownloads > 0)
            {
                vm.PendingUploads = e.Status.PendingUploads;
                vm.PendingDownloads = e.Status.PendingDownloads;
            }
        }

        // Forward the full status snapshot to any subscribers (e.g. SyncProgressViewModel).
        SyncStatusUpdated?.Invoke(e.Status);

        UpdateAggregateState();
    }

    private void OnSyncComplete(object? sender, SyncCompleteEventArgs e)
    {
        string? displayName = null;
        if (_accounts.TryGetValue(e.ContextId, out var vm))
        {
            displayName = vm.DisplayName;
            vm.State = "Idle";
            SetFolderState(e.ContextId, "Idle");
            vm.LastSyncedAt = e.Status.LastSyncedAt;
            vm.PendingUploads = 0;
            vm.PendingDownloads = 0;

            if (e.Status.Conflicts > 0)
            {
                _notifications.ShowNotification(
                    "Sync conflict detected",
                    $"{e.Status.Conflicts} conflict(s) in {displayName}. Conflict copies have been created.",
                    NotificationType.Warning);
            }
        }

        // Emit one aggregated end-of-cycle toast for failures only — a successful
        // sync cycle does not pop a completion notification.
        List<string>? cycleErrors;
        lock (_transferLock)
        {
            _cycleErrors.Remove(e.ContextId, out cycleErrors);
        }
        displayName ??= e.ContextId.ToString();

        if (cycleErrors is { Count: > 0 })
        {
            var summary = cycleErrors.Count == 1
                ? cycleErrors[0]
                : $"{cycleErrors.Count} error(s):\n" + string.Join("\n", cycleErrors.Select((err, i) => $"  {i + 1}. {err}"));
            _notifications.ShowNotification(
                "Sync failed",
                $"{displayName}: {summary}",
                NotificationType.Error,
                replaceKey: $"sync-cycle-{e.ContextId}");
        }

        UpdateAggregateState();
    }

    /// <summary>
    /// Raised when a sync error occurs, carrying the error message.
    /// </summary>
    public event Action<string>? SyncErrorRaised;

    private void OnSyncError(object? sender, SyncErrorEventArgs e)
    {
        if (_accounts.TryGetValue(e.ContextId, out var vm))
        {
            vm.State = "Error";
            SetFolderState(e.ContextId, "Error");
            vm.LastError = e.ErrorMessage;

            // Accumulate errors — the consolidated toast is emitted at cycle completion.
            if (!_cycleErrors.TryGetValue(e.ContextId, out var errors))
                _cycleErrors[e.ContextId] = errors = [];
            errors.Add(e.ErrorMessage);
        }

        SyncErrorRaised?.Invoke(e.ErrorMessage);
        UpdateAggregateState();
    }

    private void OnConflictDetected(object? sender, SyncConflictDetectedEventArgs e)
    {
        var fileName = Path.GetFileName(e.OriginalPath);
        ConflictCount++;
        UpdateAggregateState();
        _lastConflictNotificationUtc = DateTime.UtcNow;
        _notifications.ShowNotification(
            "File conflict",
            $"Conflict in \"{fileName}\". A conflict copy was saved.",
            NotificationType.Warning);
    }

    private void OnConflictAutoResolved(object? sender, SyncConflictAutoResolvedEventArgs e)
    {
        var fileName = Path.GetFileName(e.LocalPath);
        _notifications.ShowNotification(
            "Conflict auto-resolved",
            $"\"{fileName}\" was automatically resolved ({e.Resolution ?? e.Strategy ?? "no details"}).",
            NotificationType.Info);
    }

    private void OnUnreadCountUpdated(object? sender, ChatUnreadCountUpdatedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(e.ChannelId))
            return;

        if (e.UnreadCount <= 0)
        {
            _chatUnreadByChannel.Remove(e.ChannelId);
        }
        else
        {
            _chatUnreadByChannel[e.ChannelId] = e;
        }

        ChatUnreadCount = _chatUnreadByChannel.Values.Sum(v => Math.Max(0, v.UnreadCount));
        ChatHasMentions = _chatUnreadByChannel.Values.Any(v => v.HasMention);
        UpdateAggregateState();
    }

    private void OnNewChatMessage(object? sender, ChatMessageReceivedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(e.ChannelId))
            return;

        // Track channel display name for use by quick-reply and notification activation.
        if (!string.IsNullOrWhiteSpace(e.ChannelDisplayName))
            _chatChannelNames[e.ChannelId] = e.ChannelDisplayName;

        if (IsMuteChatNotifications)
            return;

        var channelName = string.IsNullOrWhiteSpace(e.ChannelDisplayName) ? "Chat" : e.ChannelDisplayName;
        var senderName = string.IsNullOrWhiteSpace(e.SenderDisplayName) ? "Unknown sender" : e.SenderDisplayName;
        var preview = string.IsNullOrWhiteSpace(e.MessagePreview) ? "(no preview)" : e.MessagePreview;
        var notificationType = e.IsMention ? NotificationType.Mention : NotificationType.Chat;
        var actionUrl = GetChatChannelUrl(e.ChannelId);
        var channelKey = $"chat-channel-{e.ChannelId}";

        _notifications.ShowNotification(
            $"{channelName} — {senderName}",
            preview,
            notificationType,
            actionUrl,
            channelKey,
            channelKey);
    }

    private void OnNotificationActivated(string actionUrl)
    {
        _logger.LogDebug("Notification activated: {Url}", actionUrl);

        // Parse the channelId query parameter from the action URL and open quick reply.
        if (!Uri.TryCreate(actionUrl, UriKind.Absolute, out var uri))
            return;

        var channelId = ParseChannelIdFromQuery(uri.Query);
        if (string.IsNullOrWhiteSpace(channelId))
            return;

        var serverBaseUrl = _accountList.FirstOrDefault()?.ServerBaseUrl;
        if (string.IsNullOrWhiteSpace(serverBaseUrl))
            return;

        _chatChannelNames.TryGetValue(channelId, out var channelName);
        OpenQuickReplyRequested?.Invoke(channelId, channelName ?? "Chat", serverBaseUrl);
    }

    private static string? ParseChannelIdFromQuery(string query)
    {
        // uri.Query includes the leading '?'; strip it.
        var parts = query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries);
        foreach (var part in parts)
        {
            var eqIdx = part.IndexOf('=');
            if (eqIdx < 0)
                continue;
            var key = part[..eqIdx];
            if (key.Equals("channelId", StringComparison.OrdinalIgnoreCase))
                return Uri.UnescapeDataString(part[(eqIdx + 1)..]);
        }
        return null;
    }

    private string? GetChatChannelUrl(string channelId)
    {
        var serverBaseUrl = _accountList.FirstOrDefault()?.ServerBaseUrl;
        if (string.IsNullOrWhiteSpace(serverBaseUrl))
            return null;

        if (!Uri.TryCreate(serverBaseUrl, UriKind.Absolute, out var baseUri))
            return null;

        return new Uri(baseUri, $"/apps/chat?channelId={Uri.EscapeDataString(channelId)}").ToString();
    }

    /// <summary>
    /// Returns a human-readable summary of current sync errors across all accounts,
    /// or <c>null</c> when no accounts are in an error state.
    /// </summary>
    internal string? GetErrorSummary()
    {
        var errors = _accountList
            .Where(a => a.State == "Error" && !string.IsNullOrWhiteSpace(a.LastError))
            .Select(a => $"{a.DisplayName}: {a.LastError}")
            .ToList();

        if (errors.Count == 0)
        {
            // Accounts are in error state but no message captured — generic fallback.
            var errorAccounts = _accountList.Where(a => a.State == "Error").ToList();
            if (errorAccounts.Count == 0)
                return null;

            return string.Join("\n", errorAccounts.Select(a => $"{a.DisplayName}: unknown error"));
        }

        return string.Join("\n", errors);
    }

    /// <summary>
    /// Returns the channel ID with the highest unread count, or <c>null</c> when
    /// there are no unread channels.  Used by the tray menu quick-reply item.
    /// </summary>
    internal string? GetMostRecentChannelId()
    {
        if (_chatUnreadByChannel.Count == 0)
            return null;

        // Prefer channels with mentions; fall back to highest unread count.
        var best = _chatUnreadByChannel.Values
            .OrderByDescending(v => v.HasMention ? 1 : 0)
            .ThenByDescending(v => v.UnreadCount)
            .FirstOrDefault();

        return best?.ChannelId;
    }

    /// <summary>
    /// Returns the display name for the given channel, or <c>"Chat"</c> when
    /// no name has been received yet.
    /// </summary>
    internal string GetChannelDisplayName(string channelId)
        => _chatChannelNames.TryGetValue(channelId, out var name) ? name : "Chat";

    /// <summary>
    /// Periodic check: if unresolved conflicts exist and the last notification
    /// was more than 24 hours ago, re-notify the user.
    /// </summary>
    private void CheckConflictReminder()
    {
        if (ConflictCount <= 0)
            return;

        var elapsed = DateTime.UtcNow - _lastConflictNotificationUtc;
        if (elapsed < TimeSpan.FromHours(24))
            return;

        _lastConflictNotificationUtc = DateTime.UtcNow;
        _notifications.ShowNotification(
            "Unresolved conflicts",
            $"You have {ConflictCount} unresolved conflict(s) that need attention.",
            NotificationType.Warning);
    }

    private void OnTransferProgress(object? sender, ContextTransferProgressEventArgs e)
    {
        var key = $"{e.ContextId}:{e.FileName}:{e.Direction}";

        lock (_transferLock)
        {
            if (!_transfersById.TryGetValue(key, out var vm))
            {
                vm = new ActiveTransferViewModel(e.ContextId, e.FileName, e.Direction);
                _transfersById[key] = vm;
                _activeTransfers.Add(vm);
            }

            vm.Update(e.BytesTransferred, e.TotalBytes, e.ChunksTransferred, e.TotalChunks, e.PercentComplete);
        }
    }

    private void OnTransferComplete(object? sender, ContextTransferCompleteEventArgs e)
    {
        var key = $"{e.ContextId}:{e.FileName}:{e.Direction}";

        ActiveTransferViewModel? vm;
        lock (_transferLock)
        {
            if (!_transfersById.TryGetValue(key, out vm))
            {
                // May arrive without prior progress event (small file, single chunk).
                vm = new ActiveTransferViewModel(e.ContextId, e.FileName, e.Direction);
                _transfersById[key] = vm;
                _activeTransfers.Add(vm);
            }

            vm.MarkComplete(e.TotalBytes);
        }

        // Decrement the remaining pending count as each file finishes transferring.
        if (_accounts.TryGetValue(e.ContextId, out var account))
        {
            if (e.Direction == "upload")
                account.PendingUploads = Math.Max(0, account.PendingUploads - 1);
            else
                account.PendingDownloads = Math.Max(0, account.PendingDownloads - 1);

            PendingCountsUpdated?.Invoke();
            UpdateAggregateState();
        }

        // Auto-dismiss after 5 seconds.
        _ = Task.Run(async () =>
        {
            await Task.Delay(TimeSpan.FromSeconds(5));
            lock (_transferLock)
            {
                if (_transfersById.Remove(key))
                    _activeTransfers.Remove(vm);
            }
        });
    }

    // ── Aggregate state computation ───────────────────────────────────────

    private void SetFolderState(Guid contextId, string state)
    {
        if (_folderVmByContext.TryGetValue(contextId, out var folderVm))
            folderVm.State = state;
    }

    private void UpdateAccounts(IReadOnlyList<SyncContextRegistration> contexts)
    {
        var seen = new HashSet<Guid>();

        // One account may own several folder contexts; expose the full folder list on each.
        _folderVmByContext.Clear();

        var groups = contexts
            .GroupBy(c => c.AccountKey, StringComparer.OrdinalIgnoreCase);

        foreach (var group in groups)
        {
            var ordered = group
                .OrderBy(c => c.RegisteredAt)
                .ThenBy(c => c.Id)
                .ToList();

            // Default folder = the whole-account folder (ServerFolderId == null).
            // Tie-break (defensive): earliest RegisteredAt if multiple null contexts exist.
            var defaultRegistration = ordered.FirstOrDefault(c => c.ServerFolderId is null)
                ?? ordered.FirstOrDefault();
            var defaultId = defaultRegistration?.Id;

            var folderVms = ordered
                .Select(c => new SyncFolderViewModel(c, c.Id == defaultId))
                .ToList();

            foreach (var ctx in ordered)
            {
                seen.Add(ctx.Id);
                if (!_accounts.TryGetValue(ctx.Id, out var accountVm))
                {
                    accountVm = new AccountViewModel(ctx);
                    _accounts[ctx.Id] = accountVm;
                    _accountList.Add(accountVm);
                }

                // Propagate a refreshed display name (e.g. after re-authentication resolves the real user name).
                if (!string.Equals(accountVm.DisplayName, ctx.DisplayName, StringComparison.Ordinal))
                    accountVm.DisplayName = ctx.DisplayName;

                accountVm.Folders = folderVms;
                _folderVmByContext[ctx.Id] = folderVms.First(f => f.ContextId == ctx.Id);
            }
        }

        // Remove accounts no longer present.
        var removed = _accounts.Keys.Except(seen).ToList();
        foreach (var id in removed)
        {
            if (_accounts.Remove(id, out var vm))
                _accountList.Remove(vm);
        }

        OnPropertyChanged(nameof(Accounts));
        UpdateAggregateState();
    }

    private void UpdateAggregateState()
    {
        if (_accountList.Count == 0)
        {
            OverallState = TrayState.Offline;
            Tooltip = AppendChatSummary("DotNetCloud Sync \u2014 no accounts configured");
            IsSyncing = false;
            IsPaused = false;
            return;
        }

        bool hasError = _accountList.Any(a => a.State == "Error");
        bool hasOffline = _accountList.Any(a => a.State == "Offline");
        bool isSyncing = _accountList.Any(a => a.State == "Syncing");
        bool allPaused = _accountList.All(a => a.State == "Paused");
        bool hasConflicts = _conflictCount > 0;

        OverallState = hasError ? TrayState.Error
            : hasOffline ? TrayState.Offline
            : hasConflicts ? TrayState.Conflict
            : isSyncing ? TrayState.Syncing
            : allPaused ? TrayState.Paused
            : TrayState.Idle;

        IsSyncing = isSyncing;
        IsPaused = allPaused;

        int totalUp = _accountList.Sum(a => a.PendingUploads);
        int totalDown = _accountList.Sum(a => a.PendingDownloads);

        var baseTooltip = OverallState switch
        {
            TrayState.Error => "DotNetCloud Sync \u2014 sync error (click for details)",
            TrayState.Offline => "DotNetCloud Sync \u2014 server unreachable, retrying automatically",
            TrayState.Conflict => $"DotNetCloud Sync \u2014 {_conflictCount} conflict(s) need attention",
            TrayState.Syncing => $"DotNetCloud Sync \u2014 syncing ({totalUp} \u2191  {totalDown} \u2193)",
            TrayState.Paused => "DotNetCloud Sync \u2014 paused",
            _ => $"DotNetCloud Sync \u2014 up to date ({_accountList.Count} account(s))",
        };

        // Append VFS status if FilesOnDemand mode is active.
        if (_vfsSettings.StorageMode == VirtualFileStorageMode.FilesOnDemand)
        {
            var vfsSuffix = _isHydrating && !string.IsNullOrEmpty(_hydrationFileName)
                ? $" | \u2B07 Hydrating {_hydrationFileName}..."
                : $" | \u2601 {_cloudOnlyFileCount} online  \u2713 {_hydratedFileCount} local";
            baseTooltip += vfsSuffix;
        }

        Tooltip = AppendChatSummary(baseTooltip);
    }

    private string AppendChatSummary(string baseTooltip)
    {
        if (ChatUnreadCount <= 0)
            return baseTooltip;

        var mentionSuffix = ChatHasMentions ? " (mentions)" : string.Empty;
        return $"{baseTooltip} | chat: {ChatUnreadCount} unread{mentionSuffix}";
    }
}

/// <summary>Overall tray icon state, derived from all sync contexts.</summary>
public enum TrayState
{
    /// <summary>All contexts synced; no issues.</summary>
    Idle,

    /// <summary>One or more contexts are actively syncing.</summary>
    Syncing,

    /// <summary>All contexts are paused.</summary>
    Paused,

    /// <summary>One or more contexts have encountered an error.</summary>
    Error,

    /// <summary>One or more unresolved file conflicts require user attention.</summary>
    Conflict,

    /// <summary>SyncService is unreachable or no accounts are configured.</summary>
    Offline,
}
