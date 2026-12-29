using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using System.Windows.Input;
using DotNetCloud.Client.Core.Auth;
using DotNetCloud.Client.Core.Conflict;
using DotNetCloud.Client.Core.LocalState;
using DotNetCloud.Client.Core.SelectiveSync;
using DotNetCloud.Client.Core.Sync;
using DotNetCloud.Client.Core.SyncIgnore;
using DotNetCloud.Client.Core.VirtualFiles;
using DotNetCloud.Client.SyncTray.Startup;
using DotNetCloud.Client.SyncTray.Views;
using Microsoft.Extensions.Logging;

namespace DotNetCloud.Client.SyncTray.ViewModels;

/// <summary>
/// View-model for the Settings window.  Manages account list, add-account
/// OAuth2 flow, and general preferences.
/// </summary>
public sealed class SettingsViewModel : ViewModelBase
{
    private readonly TrayViewModel _trayVm;
    private readonly ISyncContextManager _syncManager;
    private readonly IOAuth2Service _oauth2;
    private readonly ISyncIgnoreParser _syncIgnore;
    private readonly ISelectiveSyncConfig _selectiveSync;
    private readonly IDesktopStartupManager _startupManager;
    private readonly ILogger<SettingsViewModel> _logger;
    private readonly string _localSettingsPath;
    private readonly IVirtualFileProviderFactory? _virtualFileProviderFactory;
    private bool _hasChosenStorageMode;

    private string _addAccountServerUrl = string.Empty;
    private string _addAccountClientId = "dotnetcloud-desktop";
    private string _addAccountError = string.Empty;
    private bool _isAddingAccount;
    private bool _isAddingFolder;
    private bool _isReconnectingAccount;
    private string _reconnectError = string.Empty;
    private bool _startOnLogin;
    private bool _isMuteChatNotifications;
    private decimal _uploadLimitKbps;
    private decimal _downloadLimitKbps;
    private string? _syncIgnoreRoot;

    // Ignored Files tab state
    private readonly ObservableCollection<string> _userIgnorePatterns = [];
    private string _newIgnorePattern = string.Empty;
    private string _ignoreTestPath = string.Empty;
    private string _ignoreTestResult = string.Empty;

    // Conflicts tab state
    private readonly ObservableCollection<ConflictViewModel> _conflicts = [];
    private readonly ObservableCollection<ConflictViewModel> _conflictHistory = [];
    private bool _isLoadingConflicts;
    private int _selectedConflictsTab; // 0 = active, 1 = history
    private int _selectedSettingsTab;  // outer tab index (0=Accounts, 1=General, 2=Ignored, 3=Transfers, 4=Conflicts)

    // Issue #55: Conflict resolution settings
    private bool _autoResolveEnabled = true;
    private int _newerWinsThresholdMinutes = 5;
    private bool _strategyIdentical = true;
    private bool _strategyFastForward = true;
    private bool _strategyCleanMerge = true;
    private bool _strategyNewerWins = true;
    private bool _strategyAppendOnly = true;

    // Issue #57: Symlink mode setting
    private string _symlinkMode = "ignore";

    // Update settings
    private bool _autoCheckForUpdates = true;
    private bool _autoDownloadUpdates;

    // Sync folder size limit settings
    private bool _limitFolderSizeEnabled = true;
    private int _maxFolderSizeMb = 250;

    // VFS (virtual file system / files on-demand) settings
    private readonly VirtualFileSettings _vfsSettings;

    // ── Properties ────────────────────────────────────────────────────────

    /// <summary>Server URL entered by the user when adding a new account.</summary>
    public string AddAccountServerUrl
    {
        get => _addAccountServerUrl;
        set => SetProperty(ref _addAccountServerUrl, value);
    }

    /// <summary>OAuth2 client ID for the desktop app.</summary>
    public string AddAccountClientId
    {
        get => _addAccountClientId;
        set => SetProperty(ref _addAccountClientId, value);
    }

    /// <summary>Error message displayed when adding an account fails.</summary>
    public string AddAccountError
    {
        get => _addAccountError;
        set => SetProperty(ref _addAccountError, value);
    }

    /// <summary>Whether the OAuth2 add-account flow is in progress.</summary>
    public bool IsAddingAccount
    {
        get => _isAddingAccount;
        set
        {
            if (SetProperty(ref _isAddingAccount, value))
                OnPropertyChanged(nameof(CanAddAccount));
        }
    }

    /// <summary>Whether SyncTray should start automatically on OS login.</summary>
    public bool StartOnLogin
    {
        get => _startOnLogin;
        set
        {
            if (SetProperty(ref _startOnLogin, value))
                _ = UpdateStartOnLoginAsync(value);
        }
    }

    /// <summary>Whether chat popup notifications are muted in SyncTray.</summary>
    public bool IsMuteChatNotifications
    {
        get => _isMuteChatNotifications;
        set
        {
            if (SetProperty(ref _isMuteChatNotifications, value))
            {
                _trayVm.IsMuteChatNotifications = value;
                _ = PersistLocalSettingsAsync();
            }
        }
    }

    /// <summary>Upload bandwidth limit in KB/s (0 = unlimited).</summary>
    public decimal UploadLimitKbps
    {
        get => _uploadLimitKbps;
        set
        {
            if (SetProperty(ref _uploadLimitKbps, value))
                _ = PersistBandwidthAsync();
        }
    }

    /// <summary>Download bandwidth limit in KB/s (0 = unlimited).</summary>
    public decimal DownloadLimitKbps
    {
        get => _downloadLimitKbps;
        set
        {
            if (SetProperty(ref _downloadLimitKbps, value))
                _ = PersistBandwidthAsync();
        }
    }

    /// <summary>Accounts list exposed from the tray view-model.</summary>
    public IReadOnlyList<AccountViewModel> Accounts => _trayVm.Accounts;

    /// <summary>Whether at least one account is configured.</summary>
    public bool HasAccount => Accounts.Count > 0;

    /// <summary>Primary account shown in settings when single-account mode is active.</summary>
    public AccountViewModel? PrimaryAccount => Accounts.FirstOrDefault();

    /// <summary>Whether adding a new account is currently allowed.</summary>
    public bool CanAddAccount => !IsAddingAccount && !HasAccount;

    /// <summary>Whether an additional local sync folder can be added (an account exists).</summary>
    public bool CanAddFolder => HasAccount && !IsAddingFolder;

    /// <summary>Whether the add-folder flow is currently in progress.</summary>
    public bool IsAddingFolder
    {
        get => _isAddingFolder;
        private set => SetProperty(ref _isAddingFolder, value);
    }

    /// <summary>Whether the OAuth2 reconnect (re-authentication) flow is in progress.</summary>
    public bool IsReconnectingAccount
    {
        get => _isReconnectingAccount;
        private set
        {
            if (SetProperty(ref _isReconnectingAccount, value))
                OnPropertyChanged(nameof(CanReconnectAccount));
        }
    }

    /// <summary>Whether the existing account can be re-authenticated (an account exists, no flow running).</summary>
    public bool CanReconnectAccount => HasAccount && !IsReconnectingAccount && !IsAddingAccount;

    /// <summary>Error message displayed when re-authenticating an account fails.</summary>
    public string ReconnectError
    {
        get => _reconnectError;
        set => SetProperty(ref _reconnectError, value);
    }

    /// <summary>Exposes the tray view-model for bindings that need it (e.g. conflict badge).</summary>
    public TrayViewModel TrayVm => _trayVm;

    /// <summary>Whether the user has completed the initial storage-mode choice (setup picker).</summary>
    internal bool HasChosenStorageMode => _hasChosenStorageMode;

    // ── Ignored Files tab ─────────────────────────────────────────────────

    /// <summary>Built-in default ignore patterns (system-level, not editable).</summary>
    public IReadOnlyList<string> BuiltInIgnorePatterns => _syncIgnore.BuiltInPatterns;

    /// <summary>User-defined ignore patterns (editable).</summary>
    public ObservableCollection<string> UserIgnorePatterns => _userIgnorePatterns;

    /// <summary>Pattern typed by the user in the "Add pattern" input.</summary>
    public string NewIgnorePattern
    {
        get => _newIgnorePattern;
        set => SetProperty(ref _newIgnorePattern, value);
    }

    /// <summary>Path entered to preview whether it would be ignored.</summary>
    public string IgnoreTestPath
    {
        get => _ignoreTestPath;
        set
        {
            if (SetProperty(ref _ignoreTestPath, value))
                UpdateIgnoreTestResult();
        }
    }

    /// <summary>Result of the ignore-path test (feedback string for the user).</summary>
    public string IgnoreTestResult
    {
        get => _ignoreTestResult;
        private set => SetProperty(ref _ignoreTestResult, value);
    }

    // ── Conflicts tab ─────────────────────────────────────────────────────

    /// <summary>Active (unresolved) conflict view-models.</summary>
    public ObservableCollection<ConflictViewModel> Conflicts => _conflicts;

    /// <summary>Resolved conflict history view-models (last 30 days).</summary>
    public ObservableCollection<ConflictViewModel> ConflictHistory => _conflictHistory;

    /// <summary>Whether the conflict list is currently loading.</summary>
    public bool IsLoadingConflicts
    {
        get => _isLoadingConflicts;
        private set => SetProperty(ref _isLoadingConflicts, value);
    }

    /// <summary>Whether there are any unresolved conflicts to batch-resolve.</summary>
    public bool HasUnresolvedConflicts => _conflicts.Count > 0;

    /// <summary>Currently selected sub-tab index (0 = active, 1 = history).</summary>
    public int SelectedConflictsTab
    {
        get => _selectedConflictsTab;
        set => SetProperty(ref _selectedConflictsTab, value);
    }

    /// <summary>Currently selected outer Settings tab index.</summary>
    public int SelectedSettingsTab
    {
        get => _selectedSettingsTab;
        set => SetProperty(ref _selectedSettingsTab, value);
    }

    // ── Conflict Resolution Settings (Issue #55) ──────────────────────────

    /// <summary>Whether auto-resolution is enabled.</summary>
    public bool AutoResolveEnabled
    {
        get => _autoResolveEnabled;
        set { if (SetProperty(ref _autoResolveEnabled, value)) _ = PersistConflictSettingsAsync(); }
    }

    /// <summary>Newer-wins threshold in minutes.</summary>
    public int NewerWinsThresholdMinutes
    {
        get => _newerWinsThresholdMinutes;
        set { if (SetProperty(ref _newerWinsThresholdMinutes, value)) _ = PersistConflictSettingsAsync(); }
    }

    /// <summary>Whether the "identical" conflict strategy is enabled.</summary>
    public bool StrategyIdentical
    {
        get => _strategyIdentical;
        set { if (SetProperty(ref _strategyIdentical, value)) _ = PersistConflictSettingsAsync(); }
    }

    /// <summary>Whether the "fast-forward" conflict strategy is enabled.</summary>
    public bool StrategyFastForward
    {
        get => _strategyFastForward;
        set { if (SetProperty(ref _strategyFastForward, value)) _ = PersistConflictSettingsAsync(); }
    }

    /// <summary>Whether the "clean-merge" conflict strategy is enabled.</summary>
    public bool StrategyCleanMerge
    {
        get => _strategyCleanMerge;
        set { if (SetProperty(ref _strategyCleanMerge, value)) _ = PersistConflictSettingsAsync(); }
    }

    /// <summary>Whether the "newer-wins" conflict strategy is enabled.</summary>
    public bool StrategyNewerWins
    {
        get => _strategyNewerWins;
        set { if (SetProperty(ref _strategyNewerWins, value)) _ = PersistConflictSettingsAsync(); }
    }

    /// <summary>Whether the "append-only" conflict strategy is enabled.</summary>
    public bool StrategyAppendOnly
    {
        get => _strategyAppendOnly;
        set { if (SetProperty(ref _strategyAppendOnly, value)) _ = PersistConflictSettingsAsync(); }
    }

    // ── Symlink Mode (Issue #57) ──────────────────────────────────────────

    /// <summary>Symlink handling mode: "ignore" or "sync-as-link".</summary>
    public string SymlinkMode
    {
        get => _symlinkMode;
        set { if (SetProperty(ref _symlinkMode, value)) _ = PersistConflictSettingsAsync(); }
    }

    /// <summary>Available symlink mode options for the UI dropdown.</summary>
    public IReadOnlyList<string> SymlinkModeOptions { get; } = ["ignore", "sync-as-link"];

    // ── Update settings ───────────────────────────────────────────────────

    private string _currentClientVersion = string.Empty;

    /// <summary>The currently running client version for display.</summary>
    public string CurrentClientVersion
    {
        get => _currentClientVersion;
        set => SetProperty(ref _currentClientVersion, value);
    }

    /// <summary>
    /// Re-reads the client version from the executing assembly and refreshes the displayed value.
    /// </summary>
    /// <remarks>
    /// This view-model is a startup singleton, so the version is only captured once at construction.
    /// After an online update that restarts the app, the loaded binaries may change while this
    /// instance is reused; calling this when the Settings window opens ensures the window title and
    /// version labels always reflect the currently running build.
    /// </remarks>
    public void RefreshClientVersion()
    {
        var version = GetClientVersion();
        if (SetProperty(ref _currentClientVersion, version))
        {
            _logger.LogDebug("Client version refreshed for display: {Version}", version);
        }
    }

    /// <summary>Whether to automatically check for updates in the background.</summary>
    public bool AutoCheckForUpdates
    {
        get => _autoCheckForUpdates;
        set
        {
            if (SetProperty(ref _autoCheckForUpdates, value))
                _ = PersistLocalSettingsAsync();
        }
    }

    /// <summary>Whether to automatically download updates in the background once found.</summary>
    public bool AutoDownloadUpdates
    {
        get => _autoDownloadUpdates;
        set
        {
            if (SetProperty(ref _autoDownloadUpdates, value))
                _ = PersistLocalSettingsAsync();
        }
    }

    // ── Sync folder size limit settings ──────────────────────────────────

    /// <summary>
    /// Whether the folder size limit is enabled. When enabled, folders whose recursive total
    /// size exceeds <see cref="MaxFolderSizeMb"/> are skipped (after a one-time per-folder prompt).
    /// </summary>
    public bool LimitFolderSizeEnabled
    {
        get => _limitFolderSizeEnabled;
        set
        {
            if (SetProperty(ref _limitFolderSizeEnabled, value))
            {
                _ = PersistLocalSettingsAsync();
                PushSizeLimitSettings();
            }
        }
    }

    /// <summary>Maximum folder size (in MB) before a folder is considered over-limit. Default 250.</summary>
    public int MaxFolderSizeMb
    {
        get => _maxFolderSizeMb;
        set
        {
            var clamped = Math.Clamp(value, 1, 1_000_000);
            if (SetProperty(ref _maxFolderSizeMb, clamped))
            {
                _ = PersistLocalSettingsAsync();
                PushSizeLimitSettings();
            }
        }
    }

    /// <summary>Pushes the current folder size limit settings to all running sync engines.</summary>
    private void PushSizeLimitSettings()
    {
        try
        {
            _ = _syncManager.SetSizeLimitSettingsAsync(_limitFolderSizeEnabled, (long)_maxFolderSizeMb * 1024 * 1024);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to push folder size limit settings.");
        }
    }

    // ── VFS (files on-demand) properties ──────────────────────────────────

    /// <summary>Storage mode: download all files eagerly or use placeholders with on-demand hydration.</summary>
    public VirtualFileStorageMode StorageMode
    {
        get => _vfsSettings.StorageMode;
        set
        {
            if (_vfsSettings.StorageMode == value)
                return;

            if (value == VirtualFileStorageMode.FilesOnDemand)
            {
                _ = ShowModeSwitchConfirmationAsync(
                    "Switch to Files On-Demand",
                    "Unpinned files will become online-only placeholders. " +
                    "Local content will be freed as space is needed. " +
                    "Restart DotNetCloud Sync to apply the change.",
                    async () =>
                    {
                        _vfsSettings.StorageMode = value;
                        OnPropertyChanged();
                        await PersistVirtualFileSettingsAsync();
                    });
            }
            else
            {
                _ = ShowModeSwitchConfirmationAsync(
                    "Switch to Download All",
                    "This will download all files from the server. " +
                    "This may take a while for large accounts. " +
                    "Restart DotNetCloud Sync to apply the change.",
                    async () =>
                    {
                        _vfsSettings.StorageMode = value;
                        OnPropertyChanged();
                        await PersistVirtualFileSettingsAsync();
                        await MarkContextsForPhysicalResyncAsync();
                    });
            }
        }
    }

    /// <summary>Maximum cache size in MB (0 = no limit). Used on Linux; Windows manages cache via Cloud Filter API.</summary>
    public long MaxCacheSizeMb
    {
        get => _vfsSettings.MaxCacheSizeBytes > 0 ? _vfsSettings.MaxCacheSizeBytes / (1024 * 1024) : 0;
        set
        {
            var bytes = value * (1024 * 1024);
            if (_vfsSettings.MaxCacheSizeBytes == bytes)
                return;
            _vfsSettings.MaxCacheSizeBytes = bytes;
            OnPropertyChanged();
            _ = PersistVirtualFileSettingsAsync();
        }
    }

    // ── Commands ──────────────────────────────────────────────────────────

    /// <summary>Opens the Add Account dialog and completes the OAuth2 flow on confirmation.</summary>
    public ICommand ConnectCommand { get; }

    /// <summary>Opens the Add Folder dialog to add another local sync folder to the account.</summary>
    public ICommand AddFolderCommand { get; }

    /// <summary>Removes the account (all of its folders).</summary>
    public ICommand RemoveAccountCommand { get; }

    /// <summary>Removes the subscribed folder whose context ID is passed as the command parameter.</summary>
    public ICommand RemoveFolderCommand { get; }

    /// <summary>Re-runs the OAuth2 flow for the existing account to obtain fresh tokens without removing it.</summary>
    public ICommand ReconnectAccountCommand { get; }

    /// <summary>Closes the Settings window.</summary>
    public ICommand CloseCommand { get; }

    /// <summary>Adds <see cref="NewIgnorePattern"/> to the user ignore rules and saves.</summary>
    public ICommand AddIgnorePatternCommand { get; }

    /// <summary>Removes the pattern passed as parameter from the user ignore rules and saves.</summary>
    public ICommand RemoveIgnorePatternCommand { get; }

    /// <summary>Opens the <c>.syncignore</c> file in the system's default text editor.</summary>
    public ICommand EditSyncIgnoreFileCommand { get; }

    /// <summary>Refreshes the active conflicts list from SyncService.</summary>
    public ICommand RefreshConflictsCommand { get; }

    /// <summary>Batch-resolves all unresolved conflicts with the default resolution strategy.</summary>
    public ICommand BatchResolveCommand { get; }

    /// <summary>Opens the folder browser for a specific account to configure selective sync.</summary>
    public ICommand ChooseFoldersCommand { get; }

    /// <summary>Opens the local sync folder in the system file explorer.</summary>
    public ICommand OpenSyncFolderCommand { get; }

    // ── Constructor ───────────────────────────────────────────────────────

    /// <summary>Initializes a new <see cref="SettingsViewModel"/>.</summary>
    public SettingsViewModel(
        TrayViewModel trayVm,
        ISyncContextManager syncManager,
        IOAuth2Service oauth2,
        ISyncIgnoreParser syncIgnore,
        ISelectiveSyncConfig selectiveSync,
        IDesktopStartupManager startupManager,
        VirtualFileSettings vfsSettings,
        ILogger<SettingsViewModel> logger,
        string? localSettingsPath = null,
        IVirtualFileProviderFactory? virtualFileProviderFactory = null)
    {
        _trayVm = trayVm;
        _syncManager = syncManager;
        _oauth2 = oauth2;
        _syncIgnore = syncIgnore;
        _selectiveSync = selectiveSync;
        _startupManager = startupManager;
        _vfsSettings = vfsSettings;
        _logger = logger;
        _localSettingsPath = localSettingsPath ?? GetDefaultLocalSettingsPath();
        _virtualFileProviderFactory = virtualFileProviderFactory;

        RefreshClientVersion();
        _logger.LogInformation("SettingsViewModel initialized. Client version: {Version}", _currentClientVersion);

        ConnectCommand = new AsyncRelayCommand(BeginAddAccountFlowAsync);
        AddFolderCommand = new AsyncRelayCommand(BeginAddFolderFlowAsync);
        RemoveAccountCommand = new AsyncRelayCommand(() => _trayVm.RemoveAccountAsync());
        RemoveFolderCommand = new AsyncRelayCommand<Guid>(_trayVm.RemoveFolderAsync);
        ReconnectAccountCommand = new AsyncRelayCommand(BeginReconnectAccountFlowAsync);
        CloseCommand = new RelayCommand(static () => { /* handled by the view via CloseCommand binding */ });
        AddIgnorePatternCommand = new AsyncRelayCommand(AddIgnorePatternAsync);
        RemoveIgnorePatternCommand = new AsyncRelayCommand<string>(RemoveIgnorePatternAsync);
        EditSyncIgnoreFileCommand = new RelayCommand(OpenSyncIgnoreInEditor);
        RefreshConflictsCommand = new AsyncRelayCommand(RefreshConflictsAsync);
        BatchResolveCommand = new AsyncRelayCommand(BatchResolveAsync);
        ChooseFoldersCommand = new AsyncRelayCommand<Guid>(ShowFolderBrowserForAccountAsync);
        OpenSyncFolderCommand = new RelayCommand<string>(OpenSyncFolder);

        // Forward account list changes from the tray view-model.
        _trayVm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(TrayViewModel.Accounts))
            {
                OnPropertyChanged(nameof(Accounts));
                OnPropertyChanged(nameof(HasAccount));
                OnPropertyChanged(nameof(PrimaryAccount));
                OnPropertyChanged(nameof(CanAddAccount));
                OnPropertyChanged(nameof(CanAddFolder));
                OnPropertyChanged(nameof(CanReconnectAccount));
            }
        };

        LoadLocalSettings();
        PushSizeLimitSettings();
        _trayVm.IsMuteChatNotifications = _isMuteChatNotifications;
    }

    // ── Add folder flow ────────────────────────────────────────────────────

    /// <summary>
    /// Starts the interactive add-folder flow: opens the Add Folder dialog and, on confirm,
    /// adds a new local sync folder to the existing account (reusing its stored tokens).
    /// </summary>
    public async Task BeginAddFolderFlowAsync()
    {
        var account = _trayVm.Accounts.FirstOrDefault(a => a.ContextId != Guid.Empty);
        if (account is null)
        {
            AddAccountError = "No account is configured yet.";
            return;
        }

        var registrations = await _syncManager.GetContextsAsync();
        var existingRoots = registrations.Select(r => r.LocalFolderPath).ToList();

        var dialog = new AddFolderDialog(_syncManager, account.ContextId, existingRoots);
        dialog.Show();

        var tcs = new TaskCompletionSource<AddFolderResult?>();
        dialog.Closed += (_, _) => tcs.TrySetResult(
            dialog.DataContext is AddFolderDialogViewModel vm ? vm.DialogResult : null);
        var result = await tcs.Task;
        if (result is null)
            return;

        IsAddingFolder = true;
        try
        {
            await _syncManager.AddFolderAsync(
                account.ContextId,
                result.LocalFolderPath,
                result.RemoteFolderNodeId,
                result.RemoteFolderPath);

            await _trayVm.RefreshAccountsAsync();
        }
        catch (Exception ex)
        {
            AddAccountError = $"Failed to add folder: {ex.Message}";
        }
        finally
        {
            IsAddingFolder = false;
        }
    }

    // ── Add account flow ──────────────────────────────────────────────────

    /// <summary>
    /// Starts the interactive add-account flow by opening the add-account dialog.
    /// Intended for both Settings UI command and first-run onboarding.
    /// </summary>
    public async Task BeginAddAccountFlowAsync()
    {
        if (HasAccount)
        {
            AddAccountError = "Only one account is supported in this client.";
            return;
        }

        var showPicker = !_hasChosenStorageMode;
        var supportsVirtual = _virtualFileProviderFactory?.SupportsVirtualFiles ?? false;
        // Preselect the stored mode so re-adding an account keeps the user's previous choice
        // instead of silently flipping back to Physical sync.
        var dialog = new AddAccountDialog(AddAccountServerUrl, showPicker, supportsVirtual, _vfsSettings.StorageMode);
        // Show as a standalone window; owner resolution is handled at the call site.
        dialog.Show();
        var tcs = new TaskCompletionSource<AddAccountResult?>();
        dialog.Closed += (_, _) => tcs.TrySetResult(dialog.DataContext is AddAccountDialogViewModel vm ? vm.DialogResult : null);
        var result = await tcs.Task;

        if (result is null)
            return;

        await AddAccountAsync(result.ServerUrl, result.LocalFolderPath, result.StorageMode);
    }

    /// <summary>
    /// Starts the OAuth2 PKCE browser-based authorisation flow for the configured
    /// server URL, then sends the resulting tokens to SyncService.
    /// </summary>
    /// <param name="serverUrl">Validated server base URL.</param>
    /// <param name="localFolderPath">Absolute local folder to synchronise.</param>
    /// <param name="storageMode">
    /// Storage mode chosen in the initial setup picker, or <see langword="null"/> when the picker
    /// was hidden (the stored mode is reused unchanged).
    /// </param>
    /// <param name="cancellationToken">Cancellation token.</param>
    public async Task AddAccountAsync(
        string serverUrl, string localFolderPath,
        VirtualFileStorageMode? storageMode = null,
        CancellationToken cancellationToken = default)
    {
        AddAccountError = string.Empty;

        if (HasAccount)
        {
            AddAccountError = "Only one account is supported in this client.";
            return;
        }

        if (string.IsNullOrWhiteSpace(serverUrl))
        {
            AddAccountError = "Server URL cannot be empty.";
            return;
        }

        if (!Uri.TryCreate(serverUrl, UriKind.Absolute, out _))
        {
            AddAccountError = "Invalid server URL.";
            return;
        }

        if (string.IsNullOrWhiteSpace(localFolderPath))
        {
            AddAccountError = "Sync folder cannot be empty.";
            return;
        }

        // Snapshot so a failed add restores the in-memory storage mode (the settings file is only
        // written after the account has been added successfully).
        var previousStorageMode = _vfsSettings.StorageMode;
        var storageModeCommitted = false;
        void RestoreStorageMode()
        {
            if (storageMode is not null && !storageModeCommitted)
                _vfsSettings.StorageMode = previousStorageMode;
        }

        IsAddingAccount = true;

        try
        {
            _logger.LogInformation("Starting OAuth2 flow for server {Url}.", serverUrl);

            var tokens = await _oauth2.AuthorizeAsync(
                serverUrl, AddAccountClientId,
                scopes: ["openid", "profile", "offline_access", "files:read", "files:write"],
                cancellationToken);

            _logger.LogInformation("OAuth2 tokens received. Building account data.");

            // Resolve the real user name from the server's OIDC userinfo endpoint.
            // The access token is an encrypted JWE, so its claims cannot be read locally —
            // the userinfo endpoint is the authoritative source for the display name.
            var profile = await _oauth2.GetUserProfileAsync(serverUrl, tokens.AccessToken, cancellationToken);

            var data = new AddAccountRequest
            {
                ServerBaseUrl = serverUrl,
                // The access token is an encrypted JWE, so its `sub` claim can't be read
                // locally — use the authoritative `sub` from userinfo when available.
                UserId = Guid.TryParse(profile?.Subject, out var subId)
                    ? subId
                    : ExtractUserId(tokens.AccessToken),
                LocalFolderPath = localFolderPath,
                DisplayName = BuildDisplayName(profile, tokens.AccessToken, serverUrl),
                AccessToken = tokens.AccessToken,
                RefreshToken = tokens.RefreshToken,
                ExpiresAt = tokens.ExpiresAt,
            };

            // Ensure the sync folder exists before registering.
            try
            { Directory.CreateDirectory(localFolderPath); }
            catch (Exception dirEx)
            {
                _logger.LogWarning(dirEx, "Could not pre-create sync folder {Path}.", localFolderPath);
            }

            _logger.LogInformation(
                "Adding account: UserId={UserId}, Folder={Folder}.",
                data.UserId, data.LocalFolderPath);

            // Apply the chosen storage mode in memory BEFORE the context starts so the new engine
            // is created with the right VirtualFileMode (first pass metadata-only or download-all).
            // Do not persist yet — if the add fails the settings file keeps the old mode and
            // HasChosenStorageMode stays false so the user is prompted again next time.
            if (storageMode is not null)
                _vfsSettings.StorageMode = storageMode.Value;

            using var addCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            addCts.CancelAfter(TimeSpan.FromSeconds(30));

            SyncContextRegistration? registration = null;
            try
            {
                registration = await _syncManager.AddContextAsync(data, addCts.Token);
                _logger.LogInformation("Add-account completed successfully.");
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                RestoreStorageMode();
                _logger.LogError("Add-account timed out after 30 seconds.");
                AddAccountError = "Timed out adding account. Try restarting the app.";
                return;
            }

            if (storageMode is not null)
            {
                await CompleteInitialStorageModeChoiceAsync();
                storageModeCommitted = true;
                _trayVm.RefreshVfsMode();
            }

            // Provider-init failures are caught by AddContextAsync (context registered offline);
            // surface the error both inline (Settings) and as a notification (first-run onboarding
            // never opens the Settings window, and the inline error is hidden once the account exists).
            if (registration is not null)
            {
                var addStatus = await _syncManager.GetStatusAsync(registration.Id);
                if (addStatus?.State == SyncState.Error && !string.IsNullOrEmpty(addStatus.LastError))
                {
                    AddAccountError = addStatus.LastError;
                    _trayVm.NotifyAccountStartFailed(addStatus.LastError);
                }
            }

            AddAccountServerUrl = string.Empty;

            _logger.LogInformation("Refreshing account list after add.");
            await _trayVm.RefreshAccountsAsync();

            // Offer selective sync folder browser for the newly added context.
            var addedAccount = _trayVm.Accounts.FirstOrDefault(a =>
                string.Equals(a.LocalFolderPath, localFolderPath, StringComparison.OrdinalIgnoreCase)
                && string.Equals(a.ServerBaseUrl.TrimEnd('/'), serverUrl.TrimEnd('/'), StringComparison.OrdinalIgnoreCase));

            if (addedAccount is not null)
                await ShowFolderBrowserForAccountAsync(addedAccount.ContextId);
            else
                await ShowFolderBrowserForLatestAccountAsync();
        }
        catch (OperationCanceledException)
        {
            RestoreStorageMode();
            AddAccountError = "Authentication cancelled.";
        }
        catch (Exception ex)
        {
            RestoreStorageMode();
            _logger.LogError(ex, "Failed to add account for server {Url}.", serverUrl);
            AddAccountError = $"Failed to add account: {ex.Message}";
        }
        finally
        {
            IsAddingAccount = false;
        }
    }

    /// <summary>Removes the account (all of its folders).</summary>
    public Task RemoveAccountAsync() => _trayVm.RemoveAccountAsync();

    // ── Reconnect account flow ────────────────────────────────────────────

    /// <summary>
    /// Re-runs the OAuth2 PKCE browser flow against the existing account's server URL and
    /// swaps in the fresh tokens without removing/re-adding the account, so all of the
    /// account's sync folders (and their selective-sync / size-limit rules) are kept.
    /// </summary>
    public async Task BeginReconnectAccountFlowAsync()
    {
        var account = _trayVm.Accounts.FirstOrDefault(a => a.ContextId != Guid.Empty);
        if (account is null)
        {
            ReconnectError = "No account is configured yet.";
            return;
        }

        ReconnectError = string.Empty;
        IsReconnectingAccount = true;
        try
        {
            _logger.LogInformation("Starting OAuth2 re-authentication flow for server {Url}.",
                account.ServerBaseUrl);

            var tokens = await _oauth2.AuthorizeAsync(
                account.ServerBaseUrl, AddAccountClientId,
                scopes: ["openid", "profile", "offline_access", "files:read", "files:write"],
                CancellationToken.None);

            // Refresh the account label from the server's userinfo endpoint so a previously
            // generic name (e.g. "user @ host") is replaced with the real user name.
            var profile = await _oauth2.GetUserProfileAsync(
                account.ServerBaseUrl, tokens.AccessToken, CancellationToken.None);
            if (profile is not null)
            {
                var newDisplayName = BuildDisplayName(profile, tokens.AccessToken, account.ServerBaseUrl);
                await _syncManager.UpdateAccountDisplayNameAsync(
                    account.ContextId, newDisplayName, CancellationToken.None);
            }

            var updated = await _syncManager.ReauthenticateAccountAsync(
                account.ContextId,
                tokens.AccessToken,
                tokens.RefreshToken ?? string.Empty,
                tokens.ExpiresAt);

            _logger.LogInformation("Re-authentication succeeded. Updated {Count} context(s).", updated);

            await _trayVm.RefreshAccountsAsync();
        }
        catch (OperationCanceledException)
        {
            ReconnectError = "Authentication cancelled.";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to reconnect account.");
            ReconnectError = $"Failed to reconnect: {ex.Message}";
        }
        finally
        {
            IsReconnectingAccount = false;
        }
    }

    // ── Ignored Files tab ─────────────────────────────────────────────────

    /// <summary>
    /// Ensures the sync-ignore parser is initialised from the first configured
    /// account's sync root.  A no-op if already initialised or no accounts exist.
    /// </summary>
    public void EnsureSyncIgnoreInitialized()
    {
        var account = _trayVm.Accounts.FirstOrDefault();
        if (account is null || _syncIgnoreRoot == account.LocalFolderPath)
            return;

        _syncIgnoreRoot = account.LocalFolderPath;
        _syncIgnore.Initialize(_syncIgnoreRoot);
        _userIgnorePatterns.Clear();
        foreach (var p in _syncIgnore.UserPatterns)
            _userIgnorePatterns.Add(p);
        OnPropertyChanged(nameof(BuiltInIgnorePatterns));
        UpdateIgnoreTestResult();
    }

    private async Task AddIgnorePatternAsync()
    {
        var pattern = NewIgnorePattern.Trim();
        if (string.IsNullOrEmpty(pattern) || _userIgnorePatterns.Contains(pattern))
            return;

        _userIgnorePatterns.Add(pattern);
        _syncIgnore.SetUserPatterns(_userIgnorePatterns.ToList());
        NewIgnorePattern = string.Empty;
        UpdateIgnoreTestResult();
        await PersistIgnoreRulesAsync();
    }

    private async Task RemoveIgnorePatternAsync(string pattern)
    {
        if (_userIgnorePatterns.Remove(pattern))
        {
            _syncIgnore.SetUserPatterns(_userIgnorePatterns.ToList());
            UpdateIgnoreTestResult();
            await PersistIgnoreRulesAsync();
        }
    }

    private static void OpenSyncFolder(string folderPath)
    {
        if (string.IsNullOrWhiteSpace(folderPath) || !Directory.Exists(folderPath))
            return;

        try
        {
            Process.Start(new ProcessStartInfo { FileName = folderPath, UseShellExecute = true });
        }
        catch
        {
            // Best-effort — ignore if the system file explorer fails to open.
        }
    }

    private void OpenSyncIgnoreInEditor()
    {
        if (_syncIgnoreRoot is null)
            return;
        var path = Path.Combine(_syncIgnoreRoot, ".syncignore");
        // Ensure the file exists so the editor can open it.
        if (!File.Exists(path))
            File.WriteAllText(path, string.Empty);
        try
        {
            Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to open .syncignore in system editor.");
        }
    }

    private void UpdateIgnoreTestResult()
    {
        var path = IgnoreTestPath.Trim();
        if (string.IsNullOrEmpty(path))
        {
            IgnoreTestResult = string.Empty;
            return;
        }

        IgnoreTestResult = _syncIgnore.IsIgnored(path)
            ? $"\u2714 \"{path}\" would be ignored."
            : $"\u2718 \"{path}\" would NOT be ignored.";
    }

    private async Task PersistIgnoreRulesAsync()
    {
        if (_syncIgnoreRoot is null)
            return;
        try
        {
            await _syncIgnore.SaveAsync(_syncIgnoreRoot);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to save .syncignore.");
        }
    }

    // ── Helpers ───────────────────────────────────────────────────────────

    private async Task PersistBandwidthAsync()
    {
        try
        {
            await _syncManager.UpdateBandwidthAsync(_uploadLimitKbps, _downloadLimitKbps);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to persist bandwidth settings.");
        }
    }

    private async Task UpdateStartOnLoginAsync(bool enable)
    {
        if (!_startupManager.TryApplyStartOnLogin(enable))
        {
            RevertStartOnLogin(enable);
            return;
        }

        await PersistLocalSettingsAsync();
    }

    /// <summary>
    /// Persists the conflict resolution settings.
    /// Issue #55: settings are saved to sync-settings.json.
    /// </summary>
    private async Task PersistConflictSettingsAsync()
    {
        try
        {
            var strategies = new List<string>();
            if (_strategyIdentical)
                strategies.Add("identical");
            if (_strategyFastForward)
                strategies.Add("fast-forward");
            if (_strategyCleanMerge)
                strategies.Add("clean-merge");
            if (_strategyNewerWins)
                strategies.Add("newer-wins");
            if (_strategyAppendOnly)
                strategies.Add("append-only");

            await _syncManager.PersistConflictResolutionSettingsAsync(
                new ConflictResolutionSettings
                {
                    AutoResolveEnabled = _autoResolveEnabled,
                    NewerWinsThresholdMinutes = _newerWinsThresholdMinutes,
                    EnabledStrategies = strategies,
                });
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to persist conflict resolution settings.");
        }
    }

    /// <summary>
    /// Shows the folder browser dialog for the latest account as a fallback when
    /// exact account matching after add-account cannot be resolved.
    /// </summary>
    private async Task ShowFolderBrowserForLatestAccountAsync()
    {
        var account = _trayVm.Accounts.LastOrDefault(a => a.ContextId != Guid.Empty);
        if (account is null)
            return;

        await ShowFolderBrowserForAccountAsync(account.ContextId);
    }

    /// <summary>
    /// Shows the folder browser dialog for a specific account context.
    /// </summary>
    private async Task ShowFolderBrowserForAccountAsync(Guid contextId)
    {
        try
        {
            // Load the current rules from the per-context state DB into the in-memory
            // selective-sync config used by the folder browser UI (no config file).
            var rules = await _syncManager.GetSelectiveSyncRulesAsync(contextId);
            _selectiveSync.ClearRules(contextId);
            foreach (var rule in rules)
            {
                if (rule.IsInclude)
                    _selectiveSync.Include(contextId, rule.FolderPath);
                else
                    _selectiveSync.Exclude(contextId, rule.FolderPath);
            }

            var vm = new FolderBrowserViewModel(_syncManager, contextId, _selectiveSync);

            // Ignoring a folder removes the local copies of that folder only — the server copy
            // is left untouched. Wire the sync root so the view-model can clean up the local
            // subtree, plus a confirmation prompt so nothing is deleted without the user's OK.
            var registration = (await _syncManager.GetContextsAsync())
                .FirstOrDefault(r => r.Id == contextId);
            if (registration is not null)
            {
                vm.LocalSyncRoot = registration.LocalFolderPath;
                vm.ConfirmDeletionAsync = relativePath => ConfirmAsync(
                    "Ignore folder",
                    $"\"{relativePath}\" will be removed from this computer's sync folder. " +
                    "The copy on the server is kept and can be synced again later. Continue?");
            }

            var dialog = new FolderBrowserDialog(vm);
            dialog.Show();

            var tcs = new TaskCompletionSource();
            dialog.Closed += (_, _) => tcs.TrySetResult();
            await tcs.Task;

            if (dialog.Saved)
            {
                // Trigger re-sync so the engine picks up the new selective sync rules.
                try
                {
                    await _syncManager.SyncNowAsync(contextId);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Failed to trigger sync-now after folder selection.");
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to open folder browser for context {ContextId}.", contextId);
        }
    }

    private void RevertStartOnLogin(bool attemptedValue)
    {
        if (_startOnLogin != attemptedValue)
        {
            return;
        }

        _startOnLogin = !attemptedValue;
        OnPropertyChanged(nameof(StartOnLogin));
    }

    private static string GetDefaultLocalSettingsPath()
    {
        var root = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "DotNetCloud");
        return Path.Combine(root, "sync-tray-settings.json");
    }

    private void LoadLocalSettings()
    {
        try
        {
            if (!File.Exists(_localSettingsPath))
                return;

            using var stream = File.OpenRead(_localSettingsPath);
            var settings = JsonSerializer.Deserialize<SyncTrayLocalSettings>(stream);
            if (settings is null)
                return;

            _startOnLogin = settings.StartOnLogin;
            _isMuteChatNotifications = settings.IsMuteChatNotifications;
            _autoCheckForUpdates = settings.AutoCheckForUpdates;
            _autoDownloadUpdates = settings.AutoDownloadUpdates;
            _limitFolderSizeEnabled = settings.LimitFolderSizeEnabled;
            if (settings.MaxFolderSizeBytes > 0)
                _maxFolderSizeMb = (int)Math.Round(settings.MaxFolderSizeBytes / (double)(1024 * 1024));

            _hasChosenStorageMode = settings.HasChosenStorageMode;

            // Restore VFS settings
            if (settings.StorageMode != _vfsSettings.StorageMode)
            {
                _vfsSettings.StorageMode = settings.StorageMode;
                OnPropertyChanged(nameof(StorageMode));
            }

            if (settings.MaxCacheSizeBytes > 0 && _vfsSettings.MaxCacheSizeBytes != settings.MaxCacheSizeBytes)
            {
                _vfsSettings.MaxCacheSizeBytes = settings.MaxCacheSizeBytes;
                OnPropertyChanged(nameof(MaxCacheSizeMb));
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Failed to load local SyncTray settings from {Path}.", _localSettingsPath);
        }
    }

    private async Task PersistLocalSettingsAsync()
    {
        try
        {
            var settingsDir = Path.GetDirectoryName(_localSettingsPath);
            if (!string.IsNullOrWhiteSpace(settingsDir))
                Directory.CreateDirectory(settingsDir);

            await using var stream = File.Create(_localSettingsPath);
            await JsonSerializer.SerializeAsync(
                stream,
                new SyncTrayLocalSettings
                {
                    StartOnLogin = _startOnLogin,
                    IsMuteChatNotifications = _isMuteChatNotifications,
                    AutoCheckForUpdates = _autoCheckForUpdates,
                    AutoDownloadUpdates = _autoDownloadUpdates,
                    LimitFolderSizeEnabled = _limitFolderSizeEnabled,
                    MaxFolderSizeBytes = (long)_maxFolderSizeMb * 1024 * 1024,
                    StorageMode = _vfsSettings.StorageMode,
                    MaxCacheSizeBytes = _vfsSettings.MaxCacheSizeBytes,
                    HasChosenStorageMode = _hasChosenStorageMode,
                },
                new JsonSerializerOptions { WriteIndented = true });
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to persist local SyncTray settings to {Path}.", _localSettingsPath);
        }
    }

    /// <summary>
    /// Extracts the <c>sub</c> claim (user ID) from a JWT access token.
    /// Returns <see cref="Guid.Empty"/> if the token cannot be parsed.
    /// </summary>
    private static Guid ExtractUserId(string? accessToken)
    {
        if (string.IsNullOrEmpty(accessToken))
            return Guid.Empty;

        try
        {
            var parts = accessToken.Split('.');
            if (parts.Length < 2)
                return Guid.Empty;

            var payload = parts[1];
            var padded = payload.PadRight(payload.Length + (4 - payload.Length % 4) % 4, '=');
            var json = System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(padded));
            using var doc = System.Text.Json.JsonDocument.Parse(json);

            if (doc.RootElement.TryGetProperty("sub", out var sub) &&
                Guid.TryParse(sub.GetString(), out var userId))
            {
                return userId;
            }
        }
        catch
        {
            // Ignore — return empty guid
        }

        return Guid.Empty;
    }

    private static string BuildDisplayName(UserProfileInfo? profile, string? accessToken, string serverUrl)
    {
        // Prefer the authoritative userinfo claims; fall back to whatever is readable
        // from the token (usually nothing, since the access token is an encrypted JWE).
        string username =
            profile?.Name is { Length: > 0 } name ? name :
            profile?.PreferredUsername is { Length: > 0 } preferred ? preferred :
            profile?.Email is { Length: > 0 } email ? email :
            ExtractUsernameFromToken(accessToken) ?? "user";

        if (Uri.TryCreate(serverUrl, UriKind.Absolute, out var uri))
            return $"{username} @ {uri.Host}";

        return $"{username} @ {serverUrl}";
    }

    /// <summary>
    /// Best-effort username extraction from JWT claims (<c>preferred_username</c> or <c>email</c>).
    /// Returns <see langword="null"/> when the token is unreadable (e.g. an encrypted JWE).
    /// </summary>
    private static string? ExtractUsernameFromToken(string? accessToken)
    {
        if (string.IsNullOrEmpty(accessToken))
            return null;

        try
        {
            var parts = accessToken.Split('.');
            if (parts.Length >= 2)
            {
                var padded = parts[1].PadRight(parts[1].Length + (4 - parts[1].Length % 4) % 4, '=');
                var json = System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(padded));
                using var doc = System.Text.Json.JsonDocument.Parse(json);

                if (doc.RootElement.TryGetProperty("preferred_username", out var u))
                    return u.GetString();
                if (doc.RootElement.TryGetProperty("email", out var e))
                    return e.GetString();
            }
        }
        catch
        {
            // Ignore
        }

        return null;
    }

    private static string GetClientVersion()
    {
        var attr = System.Reflection.Assembly.GetEntryAssembly()
            ?.GetCustomAttribute<System.Reflection.AssemblyInformationalVersionAttribute>();
        var version = attr?.InformationalVersion ?? "0.0.0";
        var plusIdx = version.IndexOf('+');
        return plusIdx >= 0 ? version[..plusIdx] : version;
    }

    // ── Conflicts tab ─────────────────────────────────────────────────────

    /// <summary>
    /// Refreshes the active conflicts list from SyncService.
    /// Called when the Conflicts tab becomes visible.
    /// </summary>
    public async Task RefreshConflictsAsync()
    {
        IsLoadingConflicts = true;
        try
        {
            _conflicts.Clear();
            _conflictHistory.Clear();

            foreach (var account in _trayVm.Accounts)
            {
                var active = await _syncManager.ListConflictsAsync(account.ContextId, includeHistory: false);
                foreach (var r in active)
                    _conflicts.Add(new ConflictViewModel(account.ContextId, r, _syncManager, _trayVm, _logger));

                var history = await _syncManager.ListConflictsAsync(account.ContextId, includeHistory: true);
                foreach (var r in history.Where(h => h.ResolvedAt.HasValue))
                    _conflictHistory.Add(new ConflictViewModel(account.ContextId, r, _syncManager, _trayVm, _logger));
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to load conflicts.");
        }
        finally
        {
            IsLoadingConflicts = false;
            OnPropertyChanged(nameof(HasUnresolvedConflicts));
        }
    }

    /// <summary>
    /// Batch-resolves all unresolved conflicts using the default "keep-server" strategy.
    /// </summary>
    private async Task BatchResolveAsync()
    {
        if (!HasUnresolvedConflicts)
            return;

        IsLoadingConflicts = true;
        try
        {
            var count = await _syncManager.BatchResolveConflictsAsync("keep-server", CancellationToken.None);
            _logger.LogInformation("Batch-resolved {Count} conflict(s).", count);

            // Notify the tray VM to update the conflict count
            for (var i = 0; i < count; i++)
                _trayVm.OnConflictResolved();

            // Refresh the conflict list to show the resolved state
            await RefreshConflictsAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to batch-resolve conflicts.");
        }
        finally
        {
            IsLoadingConflicts = false;
        }
    }

    // ── VFS helpers ───────────────────────────────────────────────────────

    /// <summary>
    /// Persists the current <see cref="VirtualFileSettings"/> to the local settings file.
    /// </summary>
    private async Task PersistVirtualFileSettingsAsync()
    {
        try
        {
            await PersistLocalSettingsAsync();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to persist virtual file settings.");
        }
    }

    /// <summary>
    /// Flags every sync context for a full physical resync on the next start after switching from
    /// Files On Demand to Download All. Virtual-mode records (files hydrated on demand, folders
    /// created in the mount) have no file on disk in physical mode; without the reset the
    /// physical scan treats them as local deletions and deletes the folders on the server.
    /// <see cref="SyncContextManager"/> consumes the marker when it starts a physical context.
    /// </summary>
    private async Task MarkContextsForPhysicalResyncAsync()
    {
        try
        {
            var registrations = await _syncManager.GetContextsAsync();
            foreach (var registration in registrations)
            {
                if (string.IsNullOrEmpty(registration.DataDirectory))
                    continue;

                File.WriteAllText(
                    Path.Combine(registration.DataDirectory, SyncContextManager.PhysicalResyncMarkerFileName),
                    DateTime.UtcNow.ToString("O"));
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not mark sync contexts for a physical resync.");
        }
    }

    /// <summary>
    /// Records that the user has completed the initial storage-mode choice and persists
    /// local settings (including the chosen mode). Called only after the account add succeeds.
    /// Does not use the <see cref="StorageMode"/> setter (that shows a restart confirmation).
    /// </summary>
    private async Task CompleteInitialStorageModeChoiceAsync()
    {
        _hasChosenStorageMode = true;
        OnPropertyChanged(nameof(StorageMode));
        await PersistLocalSettingsAsync();
    }

    /// <summary>
    /// Shows a Yes/No confirmation dialog and returns whether the user confirmed.
    /// Returns <c>false</c> when the dialog cannot be shown, so destructive actions
    /// (e.g. deleting the local copies of an ignored folder) are never applied unconfirmed.
    /// </summary>
    private async Task<bool> ConfirmAsync(string title, string message)
    {
        try
        {
            return await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(async () =>
            {
                var dialog = new MessageBoxDialog(title, message, MessageBoxButtons.YesNo);
                var tcs = new TaskCompletionSource<bool>();
                dialog.Closed += (_, _) => tcs.TrySetResult(dialog.DialogResult == MessageBoxResult.Yes);
                dialog.Show();
                return await tcs.Task;
            });
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Confirmation dialog '{Title}' failed — treating as declined.", title);
            return false;
        }
    }

    /// <summary>
    /// Shows a confirmation dialog before switching storage modes.
    /// Only shows on Windows (Avalonia desktop); on headless/Linux tray it fires directly.
    /// </summary>
    private async Task ShowModeSwitchConfirmationAsync(
        string title, string message, Func<Task> onConfirmed)
    {
        try
        {
            var confirmed = await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(async () =>
            {
                var dialog = new MessageBoxDialog(title, message, MessageBoxButtons.YesNo);
                var tcs = new TaskCompletionSource<bool>();
                dialog.Closed += (_, _) => tcs.TrySetResult(dialog.DialogResult == MessageBoxResult.Yes);
                dialog.Show();
                return await tcs.Task;
            });

            if (confirmed)
                await onConfirmed();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Confirmation dialog failed — applying mode switch directly.");
            await onConfirmed();
        }
    }
}

internal sealed class SyncTrayLocalSettings
{
    public bool StartOnLogin { get; init; }

    public bool IsMuteChatNotifications { get; init; }

    public bool AutoCheckForUpdates { get; init; } = true;

    public bool AutoDownloadUpdates { get; init; }

    public VirtualFileStorageMode StorageMode { get; init; } = VirtualFileStorageMode.DownloadAll;

    /// <summary>Whether the user has completed the storage-mode choice (initial setup picker).</summary>
    public bool HasChosenStorageMode { get; init; }

    public long MaxCacheSizeBytes { get; init; }

    /// <summary>Whether the folder size limit is enabled. Defaults to true.</summary>
    public bool LimitFolderSizeEnabled { get; init; } = true;

    /// <summary>Folder size limit in bytes (default 250 MiB when enabled).</summary>
    public long MaxFolderSizeBytes { get; init; } = 250L * 1024 * 1024;
}

// ── Command helpers ────────────────────────────────────────────────────────────

/// <summary>Simple synchronous relay command.</summary>
internal sealed class RelayCommand : ICommand
{
    private readonly Action _execute;
    private readonly Func<bool>? _canExecute;

    internal RelayCommand(Action execute, Func<bool>? canExecute = null)
    {
        _execute = execute;
        _canExecute = canExecute;
    }

    /// <inheritdoc/>
    public event EventHandler? CanExecuteChanged;

    /// <inheritdoc/>
    public bool CanExecute(object? parameter) => _canExecute?.Invoke() ?? true;

    /// <inheritdoc/>
    public void Execute(object? parameter) => _execute();

    /// <summary>Raises <see cref="CanExecuteChanged"/>.</summary>
    public void RaiseCanExecuteChanged() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
}

/// <summary>Simple synchronous relay command with a typed parameter.</summary>
internal sealed class RelayCommand<T> : ICommand
{
    private readonly Action<T> _execute;

    internal RelayCommand(Action<T> execute) => _execute = execute;

#pragma warning disable CS0067
    /// <inheritdoc/>
    public event EventHandler? CanExecuteChanged;
#pragma warning restore CS0067

    /// <inheritdoc/>
    public bool CanExecute(object? parameter) => true;

    /// <inheritdoc/>
    public void Execute(object? parameter)
    {
        if (parameter is T typedParam)
            _execute(typedParam);
    }
}

/// <summary>Async relay command (parameterless).</summary>
internal sealed class AsyncRelayCommand : ICommand
{
    private readonly Func<Task> _execute;
    private bool _isRunning;

    internal AsyncRelayCommand(Func<Task> execute) => _execute = execute;

    /// <inheritdoc/>
    public event EventHandler? CanExecuteChanged;

    /// <inheritdoc/>
    public bool CanExecute(object? parameter) => !_isRunning;

    /// <inheritdoc/>
    public void Execute(object? parameter)
    {
        _ = ExecuteAsync();
    }

    private async Task ExecuteAsync()
    {
        _isRunning = true;
        CanExecuteChanged?.Invoke(this, EventArgs.Empty);
        try
        { await _execute(); }
        finally
        {
            _isRunning = false;
            CanExecuteChanged?.Invoke(this, EventArgs.Empty);
        }
    }
}

/// <summary>Async relay command with typed parameter.</summary>
internal sealed class AsyncRelayCommand<T> : ICommand
{
    private readonly Func<T, Task> _execute;

    internal AsyncRelayCommand(Func<T, Task> execute) => _execute = execute;

#pragma warning disable CS0067 // Event is never used — required by ICommand contract
    /// <inheritdoc/>
    public event EventHandler? CanExecuteChanged;
#pragma warning restore CS0067

    /// <inheritdoc/>
    public bool CanExecute(object? parameter) => true;

    /// <inheritdoc/>
    public void Execute(object? parameter)
    {
        if (parameter is T typedParam)
            _ = _execute(typedParam);
    }
}
