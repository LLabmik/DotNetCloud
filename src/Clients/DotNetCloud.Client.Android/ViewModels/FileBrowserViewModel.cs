using System.Collections.ObjectModel;
using Android.Util;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DotNetCloud.Client.Android.Auth;
using DotNetCloud.Client.Android.Files;
using DotNetCloud.Client.Android.Services;
using Microsoft.Extensions.Logging;
using Microsoft.Maui.ApplicationModel;

namespace DotNetCloud.Client.Android.ViewModels;

/// <summary>ViewModel for the file browser screen.</summary>
public sealed partial class FileBrowserViewModel : ObservableObject
{
    private readonly IFileRestClient _fileApi;
    private readonly IWopiRestClient _wopiApi;
    private readonly IServerConnectionStore _serverStore;
    private readonly ISecureTokenStore _tokenStore;
    private readonly IThumbnailCache _thumbnailCache;
    private readonly IMediaAutoUploadService _autoUploadService;
    private readonly ILogger<FileBrowserViewModel> _logger;

    private readonly Stack<NavEntry> _navigationStack = new();
    private CancellationTokenSource? _thumbnailLoadCts;

    /// <summary>
    /// Synthetic node id for the "Shared With Me" row pinned at the top of the user's own root. It is
    /// never sent to the server — the row switches the browser into the share listing.
    /// </summary>
    private static readonly Guid SharedWithMeEntryId = new("f1e3a9c4-6d2b-4c8e-9a71-0b5d8c3f2e60");

    /// <summary>Ids of shared nodes the server granted read-only access to (display only).</summary>
    private HashSet<Guid> _readOnlySharedNodes = [];

    /// <summary>Extensions Collabora reports as supported; empty until discovery succeeds.</summary>
    private IReadOnlyList<string> _supportedExtensions = [];

    /// <summary>Extensions offered by the "New Document" action; empty disables the button.</summary>
    private IReadOnlyList<string> _creatableExtensions = [];

    /// <summary>True once discovery has been attempted, so it runs at most once per view model.</summary>
    private bool _collaboraCapabilitiesLoaded;

    /// <summary>Initializes a new <see cref="FileBrowserViewModel"/>.</summary>
    public FileBrowserViewModel(
        IFileRestClient fileApi,
        IWopiRestClient wopiApi,
        IServerConnectionStore serverStore,
        ISecureTokenStore tokenStore,
        IThumbnailCache thumbnailCache,
        IMediaAutoUploadService autoUploadService,
        ILogger<FileBrowserViewModel> logger)
    {
        _fileApi = fileApi;
        _wopiApi = wopiApi;
        _serverStore = serverStore;
        _tokenStore = tokenStore;
        _thumbnailCache = thumbnailCache;
        _autoUploadService = autoUploadService;
        _logger = logger;

        _navigationStack.Push(new NavEntry(null, "My Files", SharedWithMe: false));
    }

    /// <summary>All visible file/folder items, bound to the UI.</summary>
    public ObservableCollection<FileItemViewModel> Items { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowInitialLoadError))]
    private bool _isLoading = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowInitialLoadError))]
    private string? _errorMessage;

    /// <summary>True when a load attempt has finished and failed (not while still loading).</summary>
    public bool ShowInitialLoadError => !IsLoading && !string.IsNullOrEmpty(ErrorMessage);

    [ObservableProperty]
    private bool _hasCompletedInitialLoad;

    /// <summary>Whether the page is currently visible. Prevents background loads from setting ErrorMessage after the page disappears.</summary>
    internal bool IsActive { get; set; }

    [ObservableProperty]
    private string _currentFolderName = "My Files";

    [ObservableProperty]
    private bool _canGoBack;

    /// <summary>
    /// True when the Android back button has somewhere to go inside the Files tab — the user has
    /// opened at least one folder, i.e. the same state that shows the in-page back button.
    /// </summary>
    public bool CanHandleSystemBack => CanGoBack;

    /// <summary>
    /// Consumes a system back press (Android back button or predictive-back gesture) the same way
    /// the in-page back button does: up one folder. Returns <c>true</c> when the press was
    /// consumed; <c>false</c> at the root of the tab, so the platform runs its default back action
    /// (leaving the app).
    /// </summary>
    public async Task<bool> HandleSystemBackAsync()
    {
        if (!CanGoBack)
            return false;

        // Exactly what the in-page back button invokes.
        await GoBackCommand.ExecuteAsync(null);
        return true;
    }

    [ObservableProperty]
    private bool _isUploading;

    [ObservableProperty]
    private double _uploadProgress;

    [ObservableProperty]
    private string? _uploadFileName;

    // ── Document editing (Collabora) ────────────────────────────────

    /// <summary>
    /// Whether the "New Document" action is offered. True only when server discovery reports Collabora
    /// as available with at least one editable document format.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowNewDocument))]
    private bool _canCreateDocument;

    /// <summary>
    /// True while browsing the shares tree, where the caller cannot create, upload or delete — the
    /// nodes belong to the sharer.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsWritableLocation))]
    [NotifyPropertyChangedFor(nameof(ShowNewDocument))]
    private bool _isReadOnlyLocation;

    /// <summary>True when the current location accepts new folders, uploads and documents.</summary>
    public bool IsWritableLocation => !IsReadOnlyLocation;

    /// <summary>Whether the "New Document" toolbar button should be shown.</summary>
    public bool ShowNewDocument => CanCreateDocument && IsWritableLocation;

    // ── Auto-upload status ──────────────────────────────────────────

    /// <summary>Status text for the auto-upload banner (e.g. "Watching for new photos", "Uploading 3 of 12").</summary>
    [ObservableProperty]
    private string _autoUploadStatusText = string.Empty;

    /// <summary>Whether auto-upload is enabled in settings.</summary>
    [ObservableProperty]
    private bool _isAutoUploadEnabled;

    /// <summary>Last auto-upload timestamp, formatted for display.</summary>
    [ObservableProperty]
    private string _lastUploadTimestampText = string.Empty;

    // ── Quota ────────────────────────────────────────────────────────

    [ObservableProperty]
    private long _quotaUsedBytes;

    [ObservableProperty]
    private long _quotaTotalBytes;

    [ObservableProperty]
    private string _quotaDisplayText = string.Empty;

    [ObservableProperty]
    private double _quotaPercentage;

    // ── Navigation ───────────────────────────────────────────────────

    /// <summary>
    /// One level of browser navigation. <paramref name="SharedWithMe"/> distinguishes the shares tree
    /// from the caller's own tree, which matters because both roots have a null folder id.
    /// </summary>
    private sealed record NavEntry(Guid? FolderId, string Name, bool SharedWithMe);

    /// <summary>Current navigation level.</summary>
    private NavEntry CurrentEntry => _navigationStack.Peek();

    /// <summary>Current folder ID (null = root of the current tree).</summary>
    private Guid? CurrentFolderId => CurrentEntry.FolderId;

    /// <summary>Breadcrumb trail from root to current folder.</summary>
    public ObservableCollection<BreadcrumbItem> Breadcrumbs { get; } = [new(null, "My Files")];

    /// <summary>Loads file items for the current folder.</summary>
    [RelayCommand]
    private async Task LoadFilesAsync(CancellationToken ct)
    {
        RefreshAutoUploadStatus();
        IsLoading = true;
        ErrorMessage = null;

        try
        {
            // On cold start the first HTTP request may timeout while the connection pool
            // warms up. Retry silently so the error label never flashes before data arrives.
            var maxAttempts = HasCompletedInitialLoad ? 1 : 3;
            Exception? lastException = null;

            for (var attempt = 1; attempt <= maxAttempts; attempt++)
            {
                try
                {
                    if (attempt > 1)
                        await Task.Delay(800, ct);

                    var (serverUrl, token) = await GetCredentialsAsync(ct);
                    var entry = CurrentEntry;

                    List<FileItem> sorted;
                    if (entry.SharedWithMe)
                    {
                        // Shares are a flat list (the server's shared-with-me folder only carries
                        // team/group mounted access), so there is no child count or parent here.
                        var shares = await FetchWithRetryAsync(
                            () => _fileApi.GetSharedWithMeAsync(serverUrl, token, ct), ct);

                        _readOnlySharedNodes = shares
                            .Where(s => s.IsReadOnly)
                            .Select(s => s.NodeId)
                            .ToHashSet();

                        sorted = shares
                            .Select(s => new FileItem(
                                s.NodeId,
                                s.Name,
                                s.NodeType,
                                s.Size,
                                s.MimeType,
                                ParentId: null,
                                UpdatedAt: s.SharedAt,
                                ChildCount: IsFolder(s.NodeType) ? -1 : 0))
                            .OrderByDescending(i => IsFolder(i.NodeType))
                            .ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase)
                            .ToList();
                    }
                    else
                    {
                        var items = await FetchWithRetryAsync(
                            () => _fileApi.ListChildrenAsync(serverUrl, token, entry.FolderId, ct), ct);

                        // Sort: folders first, then by name
                        sorted = items
                            .OrderByDescending(i => IsFolder(i.NodeType))
                            .ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase)
                            .ToList();
                    }

                    Items.Clear();

                    // Pin the AutoUpload folder and the Shared With Me entry at the top of the user's root.
                    if (!entry.SharedWithMe && entry.FolderId is null)
                    {
                        var uploadFolderName = Preferences.Default.Get(
                            SettingsViewModel.PrefUploadFolderName,
                            SettingsViewModel.DefaultUploadFolderName);
                        var pinned = sorted.FirstOrDefault(f =>
                            string.Equals(f.Name, uploadFolderName, StringComparison.OrdinalIgnoreCase) &&
                            IsFolder(f.NodeType));
                        if (pinned is not null)
                        {
                            Items.Add(new FileItemViewModel(pinned) { IsPinned = true });
                            sorted.Remove(pinned);
                        }

                        Items.Add(CreateSharedWithMeEntry());
                    }

                    foreach (var item in sorted)
                        Items.Add(new FileItemViewModel(item)
                        {
                            IsShared = entry.SharedWithMe,
                            IsReadOnly = _readOnlySharedNodes.Contains(item.Id)
                        });

                    HasCompletedInitialLoad = true;

                    // Load thumbnails in background
                    LoadThumbnailsAsync(serverUrl, token);

                    // Load quota in background
                    _ = LoadQuotaAsync(serverUrl, token, ct);

                    // Load Collabora capabilities in background (cached; drives tap-to-edit + New Document)
                    _ = EnsureCollaboraCapabilitiesAsync(serverUrl, token, ct);
                    return;
                }
                catch (Exception ex) when ((ex is TaskCanceledException or OperationCanceledException) && Items.Count > 0)
                {
                    _logger.LogDebug(ex, "Transient timeout during file reload; keeping existing data.");
                    return;
                }
                catch (Exception ex)
                {
                    lastException = ex;
                    if (attempt < maxAttempts)
                        _logger.LogDebug(ex, "Initial load attempt {Attempt} of {MaxAttempts} failed; retrying.", attempt, maxAttempts);
                }
            }

            if (lastException is not null)
            {
                if (IsActive)
                {
                    _logger.LogError(lastException, "Failed to load files.");
                    ErrorMessage = ApiExceptionHelper.GetUserFriendlyMessage(lastException);
                }
                else
                {
                    _logger.LogDebug(lastException, "Load failed while page inactive; suppressing error display.");
                }
            }
        }
        finally
        {
            IsLoading = false;
        }
    }

    /// <summary>
    /// Navigates into a folder, opens an image in the viewer, opens a Collabora-supported document in
    /// the embedded editor, or downloads anything else.
    /// </summary>
    [RelayCommand]
    private async Task SelectItemAsync(FileItemViewModel item, CancellationToken ct)
    {
        if (item.IsSharedWithMeEntry)
        {
            _navigationStack.Push(new NavEntry(null, "Shared With Me", SharedWithMe: true));
            ApplyCurrentEntry();
            await LoadFilesAsync(ct);
        }
        else if (IsFolder(item.NodeType))
        {
            _navigationStack.Push(new NavEntry(item.Id, item.Name, CurrentEntry.SharedWithMe));
            ApplyCurrentEntry();
            await LoadFilesAsync(ct);
        }
        else if (item.IsImage)
        {
            // Pass IDs as strings — Shell's query attribute system uses Convert.ChangeType
            // which cannot handle Guid directly.
            await Shell.Current.GoToAsync("ImageViewer", new Dictionary<string, object>
            {
                ["NodeId"] = item.Id.ToString(),
                ["FolderId"] = CurrentFolderId?.ToString() ?? ""
            });
        }
        else if (!item.IsReadOnly && TextFileEditability.IsDefaultTextEditorFile(item.Name, item.NodeType))
        {
            // .txt files open in the built-in plain-text editor by default — the same default as
            // the web UI. Markdown stays on its own path.
            await OpenTextEditorAsync(item);
        }
        else if (await CanEditInCollaboraAsync(item, ct))
        {
            await OpenDocumentEditorAsync(item);
        }
        else if (!item.IsReadOnly
            && TextFileEditability.IsTextFile(item.Name, item.MimeType)
            && !TextFileEditability.IsMarkdown(item.Name, item.MimeType))
        {
            // Other text files (json, csv, source code…) are handled by neither Collabora nor a
            // native viewer, so offer the built-in text editor alongside the download. Non-text
            // files are never offered to the text editor — decoding them as text would corrupt them.
            await PromptOpenInTextEditorAsync(item, ct);
        }
        else
        {
            await DownloadAndOpenFileAsync(item, ct);
        }
    }

    /// <summary>
    /// Offers the built-in plain-text editor for a writable text file that Collabora does not
    /// handle, so the user can choose between the text editor and the previous download-and-open
    /// behaviour.
    /// </summary>
    private async Task PromptOpenInTextEditorAsync(FileItemViewModel item, CancellationToken ct)
    {
        const string textEditorChoice = "Open in text editor";
        const string downloadChoice = "Download & open";

        var choice = await Shell.Current.DisplayActionSheetAsync(
            item.Name, "Cancel", null, textEditorChoice, downloadChoice);

        if (choice == textEditorChoice)
            await OpenTextEditorAsync(item);
        else if (choice == downloadChoice)
            await DownloadAndOpenFileAsync(item, ct);
    }

    private static bool IsFolder(string nodeType) =>
        string.Equals(nodeType, "Folder", StringComparison.OrdinalIgnoreCase);

    /// <summary>Builds the pinned row that switches the browser into the share listing.</summary>
    private FileItemViewModel CreateSharedWithMeEntry() => new(new FileItem(
        SharedWithMeEntryId, "Shared With Me", "Folder", 0, null, null, DateTime.UtcNow, 0))
    {
        IsSharedWithMeEntry = true
    };

    /// <summary>
    /// Whether the item should open in the embedded Collabora editor rather than being downloaded and
    /// handed to another app. Discovery is fetched at most once; a failed or empty result leaves the
    /// files tab behaving exactly as it did before.
    /// </summary>
    private async Task<bool> CanEditInCollaboraAsync(FileItemViewModel item, CancellationToken ct)
    {
        try
        {
            var (serverUrl, token) = await GetCredentialsAsync(ct);
            await EnsureCollaboraCapabilitiesAsync(serverUrl, token, ct);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Collabora capability check failed; using download-and-open.");
            return false;
        }

        return CollaboraEditability.IsEditable(item.Name, _supportedExtensions);
    }

    /// <summary>Pushes the document editor page for a file.</summary>
    private static Task OpenDocumentEditorAsync(FileItemViewModel item) =>
        Shell.Current.GoToAsync("DocumentEditor", new Dictionary<string, object>
        {
            ["NodeId"] = item.Id.ToString(),
            ["Name"] = item.Name
        });

    /// <summary>Pushes the plain-text editor page for a text file.</summary>
    private static Task OpenTextEditorAsync(FileItemViewModel item) =>
        Shell.Current.GoToAsync("TextEditor", new Dictionary<string, object>
        {
            ["NodeId"] = item.Id.ToString(),
            ["Name"] = item.Name
        });

    /// <summary>
    /// Loads Collabora capability information once per view model and caches it. A cancelled load
    /// leaves the cache unset so the next attempt can retry.
    /// </summary>
    private async Task EnsureCollaboraCapabilitiesAsync(string serverUrl, string token, CancellationToken ct)
    {
        if (_collaboraCapabilitiesLoaded)
            return;

        try
        {
            var discovery = await _wopiApi.GetDiscoveryAsync(serverUrl, token, ct);
            _supportedExtensions = discovery.SupportedExtensions;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Collabora discovery failed; document editing stays disabled.");
            _supportedExtensions = [];
        }

        _collaboraCapabilitiesLoaded = true;
        _creatableExtensions = CollaboraEditability.CreatableExtensions(_supportedExtensions);

        await MainThread.InvokeOnMainThreadAsync(() => CanCreateDocument = _creatableExtensions.Count > 0);
    }

    /// <summary>
    /// Creates a blank document in the current folder and opens it in Collabora. The name is made
    /// unique against the current listing first, mirroring the Blazor web UI's "New Document" flow.
    /// </summary>
    [RelayCommand]
    private async Task NewDocumentAsync(CancellationToken ct)
    {
        if (_creatableExtensions.Count == 0)
            return;

        var extension = await PickDocumentExtensionAsync();
        if (extension is null)
            return;

        var name = await Shell.Current.DisplayPromptAsync(
            "New Document", "Enter a name:", accept: "Create", cancel: "Cancel", initialValue: "Untitled");

        if (name is null)
            return;

        var trimmed = name.Trim();
        var fileName = EnsureUniqueName(
            BuildDocumentFileName(trimmed.Length == 0 ? "Untitled" : trimmed, extension));

        try
        {
            var (serverUrl, token) = await GetCredentialsAsync(ct);
            var created = await _fileApi.CreateDocumentAsync(
                serverUrl, token, fileName, CurrentFolderId,
                CollaboraEditability.MimeTypeFor(extension), ct);

            await OpenDocumentEditorAsync(new FileItemViewModel(created));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to create document {FileName}.", fileName);
            await Shell.Current.DisplayAlertAsync("Error", ApiExceptionHelper.GetUserFriendlyMessage(ex), "OK");
        }
    }

    /// <summary>Asks which of the Collabora-creatable formats to create, or returns the only one.</summary>
    private async Task<string?> PickDocumentExtensionAsync()
    {
        if (_creatableExtensions.Count == 1)
            return _creatableExtensions[0];

        var labels = _creatableExtensions.Select(ext => $".{ext}").ToArray();
        var choice = await Shell.Current.DisplayActionSheetAsync("New Document", "Cancel", null, labels);

        return string.IsNullOrEmpty(choice) || choice == "Cancel" ? null : choice.TrimStart('.');
    }

    private static string BuildDocumentFileName(string name, string extension)
    {
        var suffix = $".{extension}";
        return name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) ? name : name + suffix;
    }

    /// <summary>Appends " (n)" before the extension until the name is unused in the current folder.</summary>
    private string EnsureUniqueName(string fileName)
    {
        var existing = Items.Select(i => i.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (!existing.Contains(fileName))
            return fileName;

        var extension = System.IO.Path.GetExtension(fileName);
        var baseName = System.IO.Path.GetFileNameWithoutExtension(fileName);

        for (var suffix = 1; ; suffix++)
        {
            var candidate = $"{baseName} ({suffix}){extension}";
            if (!existing.Contains(candidate))
                return candidate;
        }
    }

    /// <summary>Navigates back to the parent folder.</summary>
    [RelayCommand]
    private async Task GoBackAsync(CancellationToken ct)
    {
        if (_navigationStack.Count <= 1)
            return;

        _navigationStack.Pop();
        ApplyCurrentEntry();
        await LoadFilesAsync(ct);
    }

    /// <summary>Navigates to a specific breadcrumb in the path.</summary>
    [RelayCommand]
    private async Task NavigateToBreadcrumbAsync(BreadcrumbItem crumb, CancellationToken ct)
    {
        // Match by position, not by folder id: the user's root and the shares root both have a null
        // folder id, so an id match would stop at the wrong level.
        var targetIndex = Breadcrumbs.IndexOf(crumb);
        if (targetIndex < 0)
            return;

        while (_navigationStack.Count > targetIndex + 1)
            _navigationStack.Pop();

        ApplyCurrentEntry();
        await LoadFilesAsync(ct);
    }

    /// <summary>Mirrors the top of the navigation stack into the bound header/breadcrumb state.</summary>
    private void ApplyCurrentEntry()
    {
        CurrentFolderName = CurrentEntry.Name;
        CanGoBack = _navigationStack.Count > 1;
        IsReadOnlyLocation = CurrentEntry.SharedWithMe;
        UpdateBreadcrumbs();
    }

    /// <summary>Rebuilds the breadcrumb collection from the current navigation stack.</summary>
    private void UpdateBreadcrumbs()
    {
        Breadcrumbs.Clear();
        foreach (var entry in _navigationStack.Reverse())
            Breadcrumbs.Add(new BreadcrumbItem(entry.FolderId, entry.Name));
    }

    /// <summary>Prompts the user to create a new folder in the current directory.</summary>
    [RelayCommand]
    private async Task CreateFolderAsync(CancellationToken ct)
    {
        var name = await Shell.Current.DisplayPromptAsync(
            "New Folder", "Enter folder name:", accept: "Create", cancel: "Cancel");

        if (string.IsNullOrWhiteSpace(name))
            return;

        try
        {
            var (serverUrl, token) = await GetCredentialsAsync(ct);
            await _fileApi.CreateFolderAsync(serverUrl, token, name.Trim(), CurrentFolderId, ct);
            await LoadFilesAsync(ct);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to create folder.");
            await Shell.Current.DisplayAlertAsync("Error", ApiExceptionHelper.GetUserFriendlyMessage(ex), "OK");
        }
    }

    /// <summary>Picks a file from the device and uploads it to the current folder.</summary>
    [RelayCommand]
    private async Task UploadFileAsync(CancellationToken ct)
    {
        try
        {
            var result = await FilePicker.Default.PickAsync(new PickOptions
            {
                PickerTitle = "Select a file to upload"
            });

            if (result is null)
                return;

            await UploadPickedFileAsync(result, ct);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "File upload failed.");
            await Shell.Current.DisplayAlertAsync("Error", ApiExceptionHelper.GetUserFriendlyMessage(ex), "OK");
        }
        finally
        {
            IsUploading = false;
            UploadFileName = null;
            UploadProgress = 0;
        }
    }

    // NOTE: the Files tab deliberately does NOT capture photos or videos.
    //
    // Capture used to live here: MediaPicker launched the camera with EXTRA_OUTPUT pointed at an
    // app-private cache file, the file was spooled to PendingUploads/ and uploaded down a second,
    // parallel path (which also re-implemented the upload rules slightly differently — it honoured
    // only the "auto-upload enabled" preference and ignored the Wi-Fi-only, charging-only and
    // battery-threshold gates, the per-item size cap and the storage-quota gate).
    //
    // Backing up the camera roll is now the ONLY media path, and it is driven by MediaStore: the
    // platform camera app owns capture, MediaStore owns storage and the gallery, and
    // MediaAutoUploadService observes MediaStore and uploads whatever appears. That removes a whole
    // second ownership model (plus the CAMERA and ACCESS_FINE_LOCATION permissions) instead of
    // maintaining a parallel one.

    /// <summary>Deletes a file or folder after confirmation.</summary>
    [RelayCommand]
    private async Task DeleteItemAsync(FileItemViewModel item, CancellationToken ct)
    {
        if (!item.CanDelete)
            return;

        var confirm = await Shell.Current.DisplayAlertAsync(
            "Delete", $"Move \"{item.Name}\" to trash?", "Delete", "Cancel");

        if (!confirm)
            return;

        try
        {
            var (serverUrl, token) = await GetCredentialsAsync(ct);
            await _fileApi.DeleteAsync(serverUrl, token, item.Id, ct);
            Items.Remove(item);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to delete {NodeName}.", item.Name);
            await Shell.Current.DisplayAlertAsync("Error", ApiExceptionHelper.GetUserFriendlyMessage(ex), "OK");
        }
    }

    // ── Private helpers ──────────────────────────────────────────────

    private async Task UploadPickedFileAsync(FileResult picked, CancellationToken ct)
    {
        IsUploading = true;
        UploadFileName = picked.FileName;
        UploadProgress = 0;

        var (serverUrl, token) = await GetCredentialsAsync(ct);

        using var stream = await picked.OpenReadAsync();

        // Get file size — stream.Length may not work for all content URIs
        long fileSize;
        if (stream.CanSeek)
        {
            fileSize = stream.Length;
        }
        else
        {
            using var tempMs = new MemoryStream();
            await stream.CopyToAsync(tempMs, ct);
            fileSize = tempMs.Length;
            tempMs.Position = 0;
            await UploadStreamAsync(serverUrl, token, picked.FileName, tempMs, fileSize, picked.ContentType, CurrentFolderId, ct);
            return;
        }

        await UploadStreamAsync(serverUrl, token, picked.FileName, stream, fileSize, picked.ContentType, CurrentFolderId, ct);
    }

    private static string GuessMimeType(string fileName)
    {
        var ext = System.IO.Path.GetExtension(fileName)?.ToLowerInvariant();
        return ext switch
        {
            ".jpg" or ".jpeg" => "image/jpeg",
            ".png" => "image/png",
            ".gif" => "image/gif",
            ".webp" => "image/webp",
            ".heic" or ".heif" => "image/heif",
            ".mp4" => "video/mp4",
            _ => "image/jpeg"
        };
    }

    /// <summary>
    /// Refreshes the auto-upload status properties from preferences.
    /// Called on every page load so the banner always reflects the current state.
    /// </summary>
    private void RefreshAutoUploadStatus()
    {
        var prefs = Preferences.Default;
        var enabled = prefs.Get("media_upload_enabled", false);
        IsAutoUploadEnabled = enabled;

        if (!enabled)
        {
            AutoUploadStatusText = "Auto-upload paused";
            LastUploadTimestampText = string.Empty;
            return;
        }

        // Show the last upload timestamp if available. Prefer the watcher's consolidated
        // "last successful pass" marker; fall back to the legacy per-kind watermarks.
        var latestTs = prefs.Get("media_upload_last_success", 0L);
        if (latestTs <= 0)
        {
            latestTs = Math.Max(
                prefs.Get("media_upload_last_photo_ts", 0L),
                prefs.Get("media_upload_last_video_ts", 0L));
        }

        if (latestTs > 0)
        {
            var dt = DateTimeOffset.FromUnixTimeSeconds(latestTs).LocalDateTime;
            LastUploadTimestampText = $"Last upload: {dt:MMM dd, yyyy h:mm tt}";
        }
        else
        {
            LastUploadTimestampText = string.Empty;
        }

        // Only surface meaningful state. There is no longer a local pending queue (capture is owned
        // by the platform camera app and the camera roll is backed up straight from MediaStore), so
        // the only interesting state here is whether the watcher is running.
        AutoUploadStatusText = _autoUploadService.IsRunning ? "Auto-upload on" : string.Empty;
    }

    private async Task UploadStreamAsync(
        string serverUrl, string token,
        string fileName, Stream stream, long fileSize, string? mimeType,
        Guid? parentId,
        CancellationToken ct)
    {
        var progress = new Progress<FileTransferProgress>(p =>
        {
            MainThread.BeginInvokeOnMainThread(() =>
            {
                UploadProgress = p.TotalBytes > 0 ? (double)p.BytesTransferred / p.TotalBytes : 0;
            });
        });

        await _fileApi.UploadFileAsync(
            serverUrl, token, fileName, parentId,
            stream, fileSize, mimeType, progress, ct);

        await LoadFilesAsync(ct);
    }

    private async Task DownloadAndOpenFileAsync(FileItemViewModel item, CancellationToken ct)
    {
        try
        {
            var (serverUrl, token) = await GetCredentialsAsync(ct);

            using var stream = await _fileApi.DownloadAsync(serverUrl, token, item.Id, ct);

            var downloadsPath = System.IO.Path.Combine(
                FileSystem.CacheDirectory, "downloads");
            Directory.CreateDirectory(downloadsPath);
            var localPath = System.IO.Path.Combine(downloadsPath, item.Name);

            using (var fileStream = File.Create(localPath))
            {
                await stream.CopyToAsync(fileStream, ct);
            }

            _logger.LogInformation("Downloaded {FileName} to {Path}.", item.Name, localPath);

            await Launcher.Default.OpenAsync(new OpenFileRequest
            {
                File = new ReadOnlyFile(localPath)
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to download {FileName}.", item.Name);
            await Shell.Current.DisplayAlertAsync("Error", ApiExceptionHelper.GetUserFriendlyMessage(ex), "OK");
        }
    }

    private async Task LoadQuotaAsync(string serverUrl, string token, CancellationToken ct)
    {
        try
        {
            var quota = await _fileApi.GetQuotaAsync(serverUrl, token, ct);
            await MainThread.InvokeOnMainThreadAsync(() =>
            {
                QuotaUsedBytes = quota.UsedBytes;
                QuotaTotalBytes = quota.TotalBytes;
                QuotaPercentage = quota.TotalBytes > 0 ? (double)quota.UsedBytes / quota.TotalBytes : 0;
                QuotaDisplayText = quota.TotalBytes > 0
                    ? $"{FormatSize(quota.UsedBytes)} of {FormatSize(quota.TotalBytes)} used"
                    : $"{FormatSize(quota.UsedBytes)} used";
            });
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Failed to load quota.");
        }
    }

    private async Task<(string ServerUrl, string Token)> GetCredentialsAsync(CancellationToken ct)
    {
        var connection = _serverStore.GetActive()
            ?? throw new InvalidOperationException("No active server connection.");
        var token = await _tokenStore.GetAccessTokenAsync(connection.ServerBaseUrl, ct)
            ?? throw new InvalidOperationException("No access token available.");
        return (connection.ServerBaseUrl, token);
    }

    private static async Task<T> FetchWithRetryAsync<T>(Func<Task<T>> fetchFunc, CancellationToken ct)
    {
        try
        {
            return await fetchFunc();
        }
        catch (Exception ex) when ((ex is TaskCanceledException or OperationCanceledException) && !ct.IsCancellationRequested)
        {
            // Single silent retry for transient timeout (not explicit cancellation)
            await Task.Delay(500, ct);
            return await fetchFunc();
        }
    }

    private static string FormatSize(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{bytes / 1024.0:F1} KB",
        < 1024 * 1024 * 1024 => $"{bytes / (1024.0 * 1024):F1} MB",
        _ => $"{bytes / (1024.0 * 1024 * 1024):F2} GB"
    };

    /// <summary>
    /// Loads thumbnails for image items in the current folder listing.
    /// Uses a semaphore to limit concurrent downloads and cancels if the user navigates away.
    /// </summary>
    private async void LoadThumbnailsAsync(string serverUrl, string token)
    {
        // Cancel any previous thumbnail load operation
        _thumbnailLoadCts?.Cancel();
        _thumbnailLoadCts = new CancellationTokenSource();
        var ct = _thumbnailLoadCts.Token;

        var imageItems = Items.Where(i => i.IsImage).ToList();
        Log.Warn("DotNetCloud", $"LoadThumbnailsAsync: found {imageItems.Count} image items out of {Items.Count} total");
        if (imageItems.Count == 0)
            return;

        // Load thumbnails one at a time
        foreach (var item in imageItems)
        {
            if (ct.IsCancellationRequested)
                break;

            try
            {
                Log.Info("DotNetCloud", $"LoadThumbnailsAsync: fetching thumbnail for {item.Id} ({item.Name})");
                var source = await _thumbnailCache.GetThumbnailAsync(item.Id, serverUrl, token, ct);
                if (source is not null)
                {
                    Log.Info("DotNetCloud", $"LoadThumbnailsAsync: got thumbnail for {item.Id}");
                    await MainThread.InvokeOnMainThreadAsync(() =>
                    {
                        item.Thumbnail = source;
                    });
                }
                else
                {
                    Log.Warn("DotNetCloud", $"LoadThumbnailsAsync: GetThumbnailAsync returned null for {item.Id}");
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                Log.Warn("DotNetCloud", $"LoadThumbnailsAsync: exception for {item.Id}: {ex.Message}");
                _logger.LogDebug(ex, "Failed to load thumbnail for {FileId}", item.Id);
            }
        }
    }
}

/// <summary>ViewModel for a single file or folder item in the browser.</summary>
public sealed partial class FileItemViewModel : ObservableObject
{
    /// <summary>Initializes a new <see cref="FileItemViewModel"/> from a <see cref="FileItem"/>.</summary>
    public FileItemViewModel(FileItem item)
    {
        Id = item.Id;
        Name = item.Name;
        NodeType = item.NodeType;
        Size = item.Size;
        MimeType = item.MimeType;
        UpdatedAt = item.UpdatedAt;
        ChildCount = item.ChildCount;
        IsFolder = string.Equals(item.NodeType, "Folder", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Thumbnail image source for image files.</summary>
    [ObservableProperty]
    private ImageSource? _thumbnail;

    /// <summary>Whether this item is an image file with a supported MIME type.</summary>
    public bool IsImage => MimeType?.StartsWith("image/", StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>Whether this item is pinned at the top (e.g. the AutoUpload folder).</summary>
    public bool IsPinned { get; set; }

    /// <summary>Whether this row is the synthetic "Shared With Me" entry.</summary>
    public bool IsSharedWithMeEntry { get; init; }

    /// <summary>Whether this row belongs to the shares tree (not the caller's own files).</summary>
    public bool IsShared { get; init; }

    /// <summary>Whether the server granted read-only access to this shared item (display only).</summary>
    public bool IsReadOnly { get; init; }

    /// <summary>
    /// Whether the row offers the swipe-to-delete action. Shared rows do not: the node belongs to the
    /// sharer, so deleting it is not the recipient's action to take.
    /// </summary>
    public bool CanDelete => !IsSharedWithMeEntry && !IsShared;

    /// <summary>Node ID.</summary>
    public Guid Id { get; }

    /// <summary>Display name.</summary>
    public string Name { get; }

    /// <summary>"File" or "Folder".</summary>
    public string NodeType { get; }

    /// <summary>Size in bytes.</summary>
    public long Size { get; }

    /// <summary>MIME type.</summary>
    public string? MimeType { get; }

    /// <summary>Last modified timestamp.</summary>
    public DateTime UpdatedAt { get; }

    /// <summary>Child count for folders.</summary>
    public int ChildCount { get; }

    /// <summary>Whether this item is a folder.</summary>
    public bool IsFolder { get; }

    /// <summary>
    /// Icon glyph for display. The "Shared With Me" entry is a virtual folder, so it gets its own
    /// glyph rather than the ordinary folder icon.
    /// </summary>
    public string Icon => IsSharedWithMeEntry
        ? "👥"
        : IsFolder ? "📁" : GetFileIcon(Name, MimeType);

    /// <summary>Formatted file size string.</summary>
    public string SizeDisplay => IsSharedWithMeEntry
        ? "Shared with you"
        : IsFolder
            ? (ChildCount < 0 ? "Folder" : ChildCount == 1 ? "1 item" : $"{ChildCount} items")
            : FormatSize(Size);

    /// <summary>Formatted date string.</summary>
    public string DateDisplay => IsSharedWithMeEntry
        ? string.Empty
        : UpdatedAt.ToLocalTime().ToString("MMM d, yyyy");

    private static string GetFileIcon(string name, string? mimeType)
    {
        if (mimeType is not null)
        {
            if (mimeType.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
                return "🖼️";
            if (mimeType.StartsWith("video/", StringComparison.OrdinalIgnoreCase))
                return "🎬";
            if (mimeType.StartsWith("audio/", StringComparison.OrdinalIgnoreCase))
                return "🎵";
            if (mimeType.StartsWith("text/", StringComparison.OrdinalIgnoreCase))
                return "📝";
            if (mimeType.Contains("pdf", StringComparison.OrdinalIgnoreCase))
                return "📕";
            if (mimeType.Contains("zip", StringComparison.OrdinalIgnoreCase) ||
                mimeType.Contains("compressed", StringComparison.OrdinalIgnoreCase))
                return "📦";
        }

        var ext = System.IO.Path.GetExtension(name).ToLowerInvariant();
        return ext switch
        {
            ".pdf" => "📕",
            ".doc" or ".docx" => "📘",
            ".xls" or ".xlsx" => "📊",
            ".ppt" or ".pptx" => "📙",
            ".zip" or ".tar" or ".gz" or ".7z" or ".rar" => "📦",
            ".jpg" or ".jpeg" or ".png" or ".gif" or ".webp" or ".svg" => "🖼️",
            ".mp4" or ".mkv" or ".avi" or ".webm" or ".mov" => "🎬",
            ".mp3" or ".flac" or ".ogg" or ".wav" => "🎵",
            ".cs" or ".js" or ".ts" or ".py" or ".java" => "💻",
            ".md" or ".txt" or ".log" => "📝",
            _ => "📄"
        };
    }

    private static string FormatSize(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{bytes / 1024.0:F1} KB",
        < 1024 * 1024 * 1024 => $"{bytes / (1024.0 * 1024):F1} MB",
        _ => $"{bytes / (1024.0 * 1024 * 1024):F2} GB"
    };
}

/// <summary>Represents a single segment in the breadcrumb navigation trail.</summary>
/// <param name="FolderId">Folder ID (null for root).</param>
/// <param name="Name">Display name.</param>
public sealed record BreadcrumbItem(Guid? FolderId, string Name);
