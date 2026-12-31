using System.Security.Claims;
using System.Net.Http.Json;
using System.Diagnostics;
using DotNetCloud.Core;
using DotNetCloud.Core.Authorization;
using DotNetCloud.Core.Capabilities;
using DotNetCloud.Core.DTOs;
using DotNetCloud.Core.Services;
using DotNetCloud.Modules.Files.DTOs;
using DotNetCloud.Modules.Files.Options;
using DotNetCloud.Modules.Files.Services;
using DotNetCloud.UI.Shared.Components.Dialogs;
using DotNetCloud.UI.Shared.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.JSInterop;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

using SharedBreadcrumbItem = DotNetCloud.UI.Shared.Components.DataDisplay.BreadcrumbItem;

namespace DotNetCloud.Modules.Files.UI;

/// <summary>
/// Code-behind for the file browser component.
/// Handles file/folder listing, shared-with-me/shared-by-me views,
/// upload, preview, sharing, and document editing.
/// </summary>
public partial class FileBrowser : ComponentBase, IAsyncDisposable
{
    [Inject] private IFileService FileService { get; set; } = default!;
    [Inject] private IChunkedUploadService UploadService { get; set; } = default!;
    [Inject] private ICollaboraDiscoveryService CollaboraDiscoveryService { get; set; } = default!;
    [Inject] private ICollaboraSettingsProvider CollaboraSettings { get; set; } = default!;
    [Inject] private ITrashService TrashService { get; set; } = default!;
    [Inject] private IQuotaService QuotaService { get; set; } = default!;
    [Inject] private IVersionService VersionService { get; set; } = default!;
    [Inject] private IShareService ShareService { get; set; } = default!;
    [Inject] private ITagService TagService { get; set; } = default!;
    [Inject] private ICommentService CommentService { get; set; } = default!;
    [Inject] private IUserManagementService UserManagementService { get; set; } = default!;
    [Inject] private IUserDirectory UserDirectory { get; set; } = default!;
    [Inject] private ITeamDirectory TeamDirectory { get; set; } = default!;
    [Inject] private IGroupDirectory GroupDirectory { get; set; } = default!;
    [Inject] private AuthenticationStateProvider AuthenticationStateProvider { get; set; } = default!;
    [Inject] private NavigationManager Navigation { get; set; } = default!;
    [Inject] private IJSRuntime Js { get; set; } = default!;
    [Inject] private HttpClient Http { get; set; } = default!;
    [Inject] private BrowserTimeProvider TimeProvider { get; set; } = default!;
    [Inject] private ILogger<FileBrowser> Logger { get; set; } = default!;

    /// <summary>The current user ID, used for opening the document editor.</summary>
    [Parameter] public Guid UserId { get; set; }

    /// <summary>Base URL for the Files API (e.g., "https://cloud.example.com"), used for the document editor.</summary>
    [Parameter] public string ApiBaseUrl { get; set; } = string.Empty;

    /// <summary>Optional file ID to navigate to on load (deep-link from search results).</summary>
    [Parameter] public string? FileId { get; set; }

    /// <summary>Navigation nonce — changes each time a search result is clicked, even for the same file.</summary>
    [Parameter] public string? FileIdNav { get; set; }

    /// <summary>Optional shared-folder source identifier for mounted deep links.</summary>
    [Parameter] public string? SharedFolderId { get; set; }

    /// <summary>Optional mounted relative path used to resolve deep links after a cold start.</summary>
    [Parameter] public string? RelativePath { get; set; }

    /// <summary>
    /// When set, a <see cref="FileId"/> deep link also opens the file itself (preview, document
    /// editor, or the owning module). Used by the home widget; search results keep landing in the
    /// containing folder only.
    /// </summary>
    [Parameter] public bool OpenFile { get; set; }

    private FileSidebarSection _activeSection = FileSidebarSection.AllFiles;
    private int _trashItemCount;
    private long _trashBytes;

    private List<SharedItemViewModel> _sharedWithMeItems = [];
    private List<SharedItemViewModel> _sharedByMeItems = [];
    private bool _isLoadingSharedItems;

    /// <summary>Items shared with the current user (for the SharedWithMe view).</summary>
    public IReadOnlyList<SharedItemViewModel> SharedWithMeItems => _sharedWithMeItems;

    /// <summary>Items shared by the current user (for the SharedByMe view).</summary>
    public IReadOnlyList<SharedItemViewModel> SharedByMeItems => _sharedByMeItems;

    /// <summary>Whether shared items are being loaded.</summary>
    public bool IsLoadingSharedItems => _isLoadingSharedItems;

    /// <summary>Raised when the user opens a shared item.</summary>
    [Parameter] public EventCallback<SharedItemViewModel> OnOpenSharedItem { get; set; }

    /// <summary>Raised when the user declines a share from "Shared with me".</summary>
    [Parameter] public EventCallback<SharedItemViewModel> OnDeclineShare { get; set; }

    /// <summary>Raised when the user wants to manage a share from "Shared by me".</summary>
    [Parameter] public EventCallback<SharedItemViewModel> OnManageShare { get; set; }

    /// <summary>Raised when the user revokes a share from "Shared by me".</summary>
    [Parameter] public EventCallback<SharedItemViewModel> OnRevokeShare { get; set; }

    /// <summary>Raised when a share permission is changed inline from "Shared by me".</summary>
    [Parameter] public EventCallback<SharePermissionChangedEventArgs> OnSharePermissionChanged { get; set; }

    /// <summary>Raised when the user copies a public link from "Shared by me".</summary>
    [Parameter] public EventCallback<SharedItemViewModel> OnCopyShareLink { get; set; }

    /// <summary>
    /// Raised when the user adds a tag to all selected nodes.
    /// Arguments: (nodeIds, tagName, color).
    /// </summary>
    [Parameter] public EventCallback<(IReadOnlyList<Guid> NodeIds, string TagName, string? Color)> OnBulkTagAdd { get; set; }

    private List<FileNodeViewModel> _nodes = [];
    private readonly List<BreadcrumbItem> _breadcrumbs = [];
    private readonly HashSet<Guid> _selectedNodes = [];
    private Guid? _currentFolderId;
    private ViewMode _viewMode = ViewMode.List;
    private string _sortColumn = "Name";
    private bool _sortAscending = true;
    private bool _isLoading;
    private bool _showCreateFolder;
    private bool _showUploadDialog;
    private bool _showShareDialog;
    private bool _showPreview;
    private bool _showDocumentEditor;
    private bool _showTextFileEditor;
    private FileNodeViewModel? _textFileEditorNode;
    private bool _contextMenuNodeCanEdit;
    private bool _showCreateDocument;
    private bool _showBulkTagAdd;
    private bool _showSingleTagDialog;
    private Guid? _singleTagNodeId;
    private List<Guid> _tagTargetNodeIds = [];

    // Bulk share dialog
    private bool _showBulkShareDialog;
    private List<Guid> _bulkShareTargetIds = [];

    // ZIP download preparation modal
    private bool _isPreparingDownload;
    private string _downloadPrepareStatus = string.Empty;

    // ZIP download error modal
    private bool _showZipErrorModal;
    private string _zipErrorMessage = string.Empty;

    // Delete confirmation dialog
    private bool _showDeleteConfirm;
    private List<Guid> _deleteTargetNodeIds = [];
    private bool _isDeleting;
    private string _deleteStatus = string.Empty;
    private string _newFolderName = string.Empty;
    private string _newDocumentName = "Untitled";
    private string _selectedDocumentExtension = "docx";
    private string _customExtension = string.Empty;
    private bool _useCustomExtension;
    private string _freeformFileName = string.Empty;
    private bool _isCollaboraAvailable;
    private bool _isCollaboraConfigured;
    private bool? _isVideoModuleAvailable;
    private bool? _isMusicModuleAvailable;
    private HashSet<string> _collaboraEditableExtensions = new(StringComparer.OrdinalIgnoreCase);
    private List<string> _supportedNewFileExtensions = [];
    private List<string> _collaboraNewFileExtensions = [];
    private ElementReference _freeformInput;

    /// <summary>Extensions that should always open in native editors, never in Collabora.</summary>
    private static readonly HashSet<string> NativeEditorExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        "txt", "md", "markdown", "json", "xml", "yaml", "yml", "csv", "log",
        "html", "htm", "css", "js", "ts", "cs", "py", "sh", "bash",
        "sql", "ini", "toml", "cfg", "conf", "env"
    };

    /// <summary>Base file extensions always available in the New File dialog, regardless of Collabora.</summary>
    private static readonly string[] BaseFileExtensions =
    [
        "txt", "md", "json", "html", "xml", "csv", "yaml", "css", "js", "py", "sh"
    ];
    private FileNodeViewModel? _shareTargetNode;
    private FileNodeViewModel? _previewNode;
    private bool _previewStartEditing;
    private FileNodeViewModel? _editorNode;
    private bool _previewFromGallery;
    private bool _gallerySlideshow;
    private int _currentPage = 1;
    // Selection mode
    private bool _selectionMode;

    // Folder picker dialog
    private bool _showFolderPicker;
    private FolderPickerMode _folderPickerMode;
    private Guid? _pickerCurrentFolderId;
    private readonly List<BreadcrumbItem> _pickerBreadcrumbs = [];
    private List<FileNodeViewModel> _pickerFolders = []; private int _pageSize = 50;
#pragma warning disable CS0649
    private int _totalCount;
#pragma warning restore CS0649
    private QuotaViewModel? _quota;
    private FileTagViewModel? _activeTag;
    private List<FileNodeViewModel> _taggedNodes = [];
    private List<FileTagViewModel> _userTags = [];

    // Drag-and-drop: use a counter to handle bubbling (child elements fire enter/leave too).
    private int _dragEnterCount;
    private readonly string _browserDropInputId = $"files-drop-input-{Guid.CreateVersion7():N}";
    private bool _hasDroppedFiles;
    private DotNetObjectReference<FileBrowser>? _dropBridgeRef;
    private DotNetObjectReference<FileBrowser>? _pasteRef;
    private DotNetObjectReference<FileBrowser>? _contextMenuRef;
    private DotNetObjectReference<FileBrowser>? _dragMoveRef;

    // Context menu state
    private bool _showContextMenu;
    private double _contextMenuX;
    private double _contextMenuY;
    private Guid _contextMenuNodeId;
    private string _contextMenuNodeType = "File";
    private bool _contextMenuNodeIsReadOnly;
    private bool _contextMenuNodeIsDefaultContent;

    // Rename dialog
    private bool _showRenameDialog;
    private FileNodeViewModel? _renameNode;
    private string _renameNewName = string.Empty;

    // Version history panel
    private bool _showVersionHistory;
    private Guid _versionHistoryNodeId;
    private string? _versionHistoryFileName;
    private bool _versionHistoryIsDefaultContent;
    private List<FileVersionViewModel> _versionHistoryItems = [];

    // Comments panel
    private bool _showComments;
    private Guid _commentsNodeId;
    private string? _commentsFileName;
    private List<FileCommentViewModel> _commentItems = [];
    private Guid _currentUserId;
    private string? _lastHandledNav;
    private bool _currentFolderIsReadOnly;

    protected override async Task OnInitializedAsync()
    {
        var caller = await GetCallerContextAsync();
        _currentUserId = caller.UserId;

        // Load folder contents first — the most visible operation.
        // Defer Collabora discovery (has a 10-second HTTP timeout) to
        // avoid blocking the initial file browser rendering.
        await LoadCurrentFolderAsync();
        await LoadTrashCountAsync();
        await LoadQuotaAsync();
        await LoadUserTagsAsync();

        // Deep-link: navigate to a specific file (e.g., from search results or the home widget)
        FileNodeDto? deepLinkNode = null;
        if (Guid.TryParse(FileId, out var fileId))
        {
            _lastHandledNav = FileIdNav;
            deepLinkNode = await NavigateToFileAsync(fileId);
        }

        // Collabora discovery runs last — it contacts the Collabora server
        // and can take up to 10 seconds on timeout.
        await LoadCollaboraCapabilitiesAsync();

        // The home widget opens the file itself. This runs after Collabora discovery so a
        // document opens in the document editor instead of falling back to the preview.
        if (deepLinkNode is not null && OpenFile)
        {
            await OpenDeepLinkFileAsync(deepLinkNode);
        }
    }

    /// <inheritdoc />
    protected override async Task OnParametersSetAsync()
    {
        // Handle FileId changes when already on the page (same-page navigation).
        // FileIdNav is a timestamp nonce that changes on every click, even for the same file.
        if (!string.IsNullOrEmpty(FileId) && FileIdNav != _lastHandledNav && Guid.TryParse(FileId, out var fileId))
        {
            _lastHandledNav = FileIdNav;
            await NavigateToFileAsync(fileId, openFile: OpenFile);
        }
    }

    /// <summary>Handles sidebar section navigation.</summary>
    protected async Task HandleSectionChanged(FileSidebarSection section)
    {
        _activeSection = section;

        if (section == FileSidebarSection.AllFiles)
        {
            _currentFolderId = null;
            _breadcrumbs.Clear();
            _viewMode = ViewMode.List;
            await LoadCurrentFolderAsync();
        }
        else if (section == FileSidebarSection.Favorites)
        {
            _currentFolderId = null;
            _breadcrumbs.Clear();
            await LoadFavoritesAsync();
        }
        else if (section == FileSidebarSection.Recent)
        {
            _currentFolderId = null;
            _breadcrumbs.Clear();
            await LoadRecentAsync();
        }
        else if (section == FileSidebarSection.SharedWithMe)
        {
            await LoadSharedWithMeAsync();
        }
        else if (section == FileSidebarSection.SharedByMe)
        {
            await LoadSharedByMeAsync();
        }

        StateHasChanged();
    }

    /// <summary>Handles tag selection from the sidebar.</summary>
    protected async Task HandleTagSelected(FileTagViewModel tag)
    {
        _activeSection = FileSidebarSection.Tags;
        _activeTag = tag;
        await LoadTaggedNodesAsync(tag);
        StateHasChanged();
    }

    /// <summary>Loads the files tagged with the given tag.</summary>
    private async Task LoadTaggedNodesAsync(FileTagViewModel tag)
    {
        _taggedNodes = [];
        _isLoading = true;
        StateHasChanged();

        try
        {
            var caller = await GetCallerContextAsync();
            var nodes = await TagService.GetNodesByTagAsync(tag.Name, caller);
            _taggedNodes = nodes.Select(n => new FileNodeViewModel
            {
                Id = n.Id,
                Name = n.Name,
                NodeType = n.NodeType,
                MimeType = n.MimeType,
                Size = n.Size,
                ParentId = n.ParentId,
                UpdatedAt = n.UpdatedAt,
                CreatedAt = n.CreatedAt,
                CapturedAt = n.CapturedAt,
                Tags = n.Tags.Select(t => new FileTagViewModel { Id = t.Id, Name = t.Name, Color = t.Color }).ToList()
            }).ToList();
        }
        catch
        {
            _taggedNodes = [];
        }
        finally
        {
            _isLoading = false;
        }
    }

    /// <summary>Called when the trash bin contents change (item restored, purged, or emptied).</summary>
    protected async Task HandleTrashChanged()
    {
        await LoadTrashCountAsync();

        // Permanently removed items (purge / empty trash) free storage server-side, so the
        // sidebar quota bar has to be re-read as well — otherwise it keeps showing the old usage.
        await RefreshQuotaAsync();

        StateHasChanged();
    }

    /// <summary>
    /// Refreshes the content currently displayed in the browser — the current directory
    /// contents, or the active sidebar view (favorites, recent, tags, shared, trash).
    /// </summary>
    protected async Task RefreshAsync()
    {
        switch (_activeSection)
        {
            case FileSidebarSection.AllFiles:
                await LoadCurrentFolderAsync();
                break;
            case FileSidebarSection.Favorites:
                await LoadFavoritesAsync();
                break;
            case FileSidebarSection.Recent:
                await LoadRecentAsync();
                break;
            case FileSidebarSection.SharedWithMe:
                await LoadSharedWithMeAsync();
                break;
            case FileSidebarSection.SharedByMe:
                await LoadSharedByMeAsync();
                break;
            case FileSidebarSection.Tags when ActiveTag is not null:
                await LoadTaggedNodesAsync(ActiveTag);
                break;
            case FileSidebarSection.Trash:
                await HandleTrashChanged();
                break;
        }

        StateHasChanged();
    }

    private async Task LoadTrashCountAsync()
    {
        try
        {
            var caller = await GetCallerContextAsync();
            var items = await TrashService.ListTrashAsync(caller);
            _trashItemCount = items.Count;
            _trashBytes = items.Sum(i => i.Size);
        }
        catch
        {
            _trashItemCount = 0;
            _trashBytes = 0;
        }
    }

    private Task LoadQuotaAsync() => LoadQuotaCoreAsync(clearOnFailure: true);

    /// <summary>
    /// Re-reads the quota after an operation that changed storage usage (upload, copy, purge).
    /// Unlike the initial load, a transient failure keeps the last known values instead of
    /// blanking the sidebar bar to "Unlimited".
    /// </summary>
    private Task RefreshQuotaAsync() => LoadQuotaCoreAsync(clearOnFailure: false);

    private async Task LoadQuotaCoreAsync(bool clearOnFailure)
    {
        try
        {
            var caller = await GetCallerContextAsync();
            var dto = await QuotaService.GetOrCreateQuotaAsync(caller.UserId, caller);
            _quota = new QuotaViewModel
            {
                UsedBytes = dto.UsedBytes,
                MaxBytes = dto.MaxBytes,
                UsagePercent = dto.UsagePercent,
                ExemptBytes = dto.ExemptBytes
            };
        }
        catch
        {
            if (clearOnFailure)
                _quota = null;
        }
    }

    private async Task LoadUserTagsAsync()
    {
        try
        {
            var caller = await GetCallerContextAsync();
            var summaries = await TagService.GetUserTagSummariesAsync(caller);
            _userTags = summaries.Select(s => new FileTagViewModel
            {
                Name = s.Name,
                Color = s.Color,
                FileCount = s.FileCount
            }).ToList();
        }
        catch
        {
            _userTags = [];
        }
    }

    protected IReadOnlyList<FileNodeViewModel> Nodes => _nodes;

    /// <summary>Nodes sorted by the current sort column and direction (folders always first).</summary>
    protected IReadOnlyList<FileNodeViewModel> SortedNodes
    {
        get
        {
            IEnumerable<FileNodeViewModel> ordered = (_sortColumn, _sortAscending) switch
            {
                ("Name", true) => _nodes.OrderBy(n => n.NodeType != "Folder").ThenBy(n => n.Name, StringComparer.OrdinalIgnoreCase),
                ("Name", false) => _nodes.OrderBy(n => n.NodeType != "Folder").ThenByDescending(n => n.Name, StringComparer.OrdinalIgnoreCase),
                ("Size", true) => _nodes.OrderBy(n => n.NodeType != "Folder").ThenBy(n => n.NodeType == "Folder" ? n.TotalSize : n.Size),
                ("Size", false) => _nodes.OrderBy(n => n.NodeType != "Folder").ThenByDescending(n => n.NodeType == "Folder" ? n.TotalSize : n.Size),
                ("Date", true) => _nodes.OrderBy(n => n.NodeType != "Folder").ThenBy(n => n.UpdatedAt),
                ("Date", false) => _nodes.OrderBy(n => n.NodeType != "Folder").ThenByDescending(n => n.UpdatedAt),
                ("Type", true) => _nodes.OrderBy(n => n.NodeType != "Folder").ThenBy(n => n.MimeType),
                _ => _nodes.OrderBy(n => n.NodeType != "Folder").ThenByDescending(n => n.MimeType),
            };

            // The virtual "_DotNetCloud" root is always pinned above every other entry, regardless
            // of the active sort column.
            return [.. ordered.PinDotNetCloudRootFirst(n => n.Name, n => n.VirtualSourceKind)];
        }
    }

    /// <summary>Image files in the current directory, in the current sort order.</summary>
    protected IReadOnlyList<FileNodeViewModel> GalleryImages => FilesImageHelper.Filter(SortedNodes);

    protected IReadOnlyList<BreadcrumbItem> Breadcrumbs => _breadcrumbs;

    /// <summary>
    /// Breadcrumb trail rendered by the shared <c>DncBreadcrumb</c> component
    /// (Home + the current folder path). Each item navigates to its folder.
    /// </summary>
    protected IReadOnlyList<SharedBreadcrumbItem> BreadcrumbDisplayItems
    {
        get
        {
            var items = new List<SharedBreadcrumbItem> { new("Home", () => NavigateToFolder(null)) };
            foreach (var crumb in _breadcrumbs)
            {
                items.Add(new SharedBreadcrumbItem(crumb.Name, () => NavigateToFolder(crumb.Id)));
            }

            return items;
        }
    }
    protected int SelectedCount => _selectedNodes.Count;
    protected Guid? CurrentFolderId => _currentFolderId;
    protected bool IsLoading => _isLoading;
    protected QuotaViewModel? Quota => _quota;
    protected bool IsShowCreateFolder => _showCreateFolder;
    protected bool IsShowUploadDialog => _showUploadDialog;
    protected bool IsShowShareDialog => _showShareDialog;
    protected bool IsShowPreview => _showPreview;
    protected bool IsShowDocumentEditor => _showDocumentEditor;
    protected bool IsShowTextFileEditor => _showTextFileEditor;
    protected bool IsShowCreateDocument => _showCreateDocument;
    protected bool IsCollaboraAvailable => _isCollaboraAvailable;
    protected bool IsCurrentFolderReadOnly => _currentFolderIsReadOnly;
    protected bool CanCreateNewFile => _supportedNewFileExtensions.Count > 0;
    protected IReadOnlyList<string> SupportedNewFileExtensions => _supportedNewFileExtensions;
    protected string CustomExtension { get => _customExtension; set => _customExtension = value; }
    protected bool UseCustomExtension { get => _useCustomExtension; set => _useCustomExtension = value; }
    protected string FreeformFileName { get => _freeformFileName; set => _freeformFileName = value; }
    protected IReadOnlyList<string> CollaboraNewFileExtensions => _collaboraNewFileExtensions;
    protected bool IsShowBulkTagAdd => _showBulkTagAdd;
    protected FileTagViewModel? ActiveTag => _activeTag;
    protected IReadOnlyList<FileNodeViewModel> TaggedNodes => _taggedNodes;
    protected IReadOnlyList<FileTagViewModel> UserTags => _userTags;
    protected bool IsAllSelected => _nodes.Count > 0 && _selectedNodes.Count == _nodes.Count;
    protected string NewFolderName { get => _newFolderName; set => _newFolderName = value; }
    protected string NewDocumentName { get => _newDocumentName; set => _newDocumentName = value; }
    protected string SelectedDocumentExtension { get => _selectedDocumentExtension; set => _selectedDocumentExtension = value; }
    protected FileNodeViewModel? ShareTargetNode => _shareTargetNode;
    protected FileNodeViewModel? PreviewNode => _previewNode;

    /// <summary>
    /// Nodes offered for prev/next navigation in the preview — the gallery's images when the
    /// preview was opened from the gallery, otherwise all nodes in the current listing.
    /// </summary>
    protected IReadOnlyList<FileNodeViewModel> PreviewAllNodes => _previewFromGallery ? GalleryImages : SortedNodes;

    /// <summary>True when slideshow auto-advance is enabled for gallery previews.</summary>
    protected bool IsGallerySlideshow => _gallerySlideshow;

    protected FileNodeViewModel? EditorNode => _editorNode;
    protected FileNodeViewModel? TextFileEditorNode => _textFileEditorNode;
    protected int CurrentPage => _currentPage;
    protected int PageSize => _pageSize;
    protected int TotalCount => _totalCount;
    protected int TotalPages => _totalCount > 0 ? (int)Math.Ceiling((double)_totalCount / _pageSize) : 1;

    /// <summary>True while the user is dragging files over the browser area.</summary>
    protected bool IsBrowserDragging => _dragEnterCount > 0;
    protected string BrowserDropInputId => _browserDropInputId;

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        // The bridge is idempotent and can be called multiple times safely.
        _dropBridgeRef ??= DotNetObjectReference.Create(this);
        await Js.InvokeVoidAsync("dotnetcloudFilesDrop.init", ".files-browser", _dropBridgeRef);

        // Initialize paste image handler for the file browser
        if (firstRender)
        {
            _pasteRef ??= DotNetObjectReference.Create(this);
            await Js.InvokeVoidAsync("dotnetcloudFilePaste.init", ".files-browser", _pasteRef);

            _contextMenuRef ??= DotNetObjectReference.Create(this);
            await Js.InvokeVoidAsync("dotnetcloudContextMenu.init", ".files-browser", _contextMenuRef);

            _dragMoveRef ??= DotNetObjectReference.Create(this);
            await Js.InvokeVoidAsync("dotnetcloudDragMove.init", ".files-browser", _dragMoveRef);
        }
        else
        {
            // Refresh draggable attributes after content changes (navigation, etc.)
            await Js.InvokeVoidAsync("dotnetcloudDragMove.refresh");
        }
    }

    /// <summary>Updates the quota display with fresh data from the API.</summary>
    protected void UpdateQuota(long usedBytes, long maxBytes, double usagePercent, long exemptBytes = 0)
    {
        _quota = new QuotaViewModel
        {
            UsedBytes = usedBytes,
            MaxBytes = maxBytes,
            UsagePercent = usagePercent,
            ExemptBytes = exemptBytes
        };
    }

    protected void NavigateToFolder(Guid? folderId)
    {
        _currentFolderId = folderId;
        _currentPage = 1;
        _selectedNodes.Clear();

        // A new directory always opens in List view so a previously chosen Grid/Gallery mode
        // does not carry over to the next folder.
        _viewMode = ViewMode.List;

        if (folderId is null)
        {
            _breadcrumbs.Clear();
        }
        else
        {
            // Trim breadcrumbs to the clicked folder (handles breadcrumb-back navigation)
            var idx = _breadcrumbs.FindIndex(b => b.Id == folderId);
            if (idx >= 0)
            {
                _breadcrumbs.RemoveRange(idx + 1, _breadcrumbs.Count - idx - 1);
            }
        }

        _ = LoadCurrentFolderAsync();
    }

    /// <summary>
    /// Navigates to a specific file by ID: loads its parent folder, builds breadcrumbs, then
    /// opens the file when <paramref name="openFile"/> is set. Used for deep-linking from search
    /// results (folder only) and the home widget (folder + file).
    /// </summary>
    private async Task<FileNodeDto?> NavigateToFileAsync(Guid fileId, bool openFile = false)
    {
        try
        {
            var caller = await GetCallerContextAsync();
            var node = await FileService.GetNodeAsync(fileId, caller);
            if (node is null)
            {
                if (Guid.TryParse(SharedFolderId, out var sharedFolderId))
                {
                    node = await FileService.ResolveMountedNodeAsync(sharedFolderId, RelativePath, caller);
                }

                if (node is null)
                {
                    Logger.LogWarning("Deep-link file {FileId} not found", fileId);
                    return null;
                }
            }

            await NavigateToResolvedNodeAsync(node, caller);

            if (openFile)
            {
                await OpenDeepLinkFileAsync(node);
            }

            return node;
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "Failed to navigate to file {FileId}", fileId);
            return null;
        }
    }

    /// <summary>
    /// Opens a deep-linked file the same way a double-click does: preview, document editor, or the
    /// owning module. Search result clicks never get here; the home widget does.
    /// </summary>
    private async Task OpenDeepLinkFileAsync(FileNodeDto node)
    {
        try
        {
            await HandleNodeDoubleClick(ToViewModel(node));
        }
        catch (InvalidOperationException ex)
        {
            // JS interop is unavailable during static prerendering. The interactive pass repeats
            // the deep-link handling and opens the file then.
            Logger.LogDebug(ex, "Deep link for file {FileId} deferred until the circuit is interactive.", node.Id);
        }
    }

    private async Task NavigateToResolvedNodeAsync(FileNodeDto node, CallerContext caller)
    {
        if (node.ParentId.HasValue)
        {
            var ancestors = new List<(Guid Id, string Name)>();
            var currentId = node.ParentId;
            while (currentId.HasValue)
            {
                var folder = await FileService.GetNodeAsync(currentId.Value, caller);
                if (folder is null)
                {
                    break;
                }

                ancestors.Add((folder.Id, folder.Name));
                currentId = folder.ParentId;
            }

            _breadcrumbs.Clear();
            ancestors.Reverse();
            foreach (var ancestor in ancestors)
            {
                _breadcrumbs.Add(new BreadcrumbItem(ancestor.Id, ancestor.Name));
            }

            _currentFolderId = node.ParentId;
            _currentPage = 1;
            _selectedNodes.Clear();
            _viewMode = ViewMode.List;
            await LoadCurrentFolderAsync();
        }

        // Land in the directory containing the file. Callers that want the file itself open it
        // through HandleNodeDoubleClick (see OpenDeepLinkFileAsync) — search result clicks stop here.
        StateHasChanged();
    }

    protected void HandleNodeClick(FileNodeViewModel node)
    {
        if (_selectionMode)
        {
            ToggleSelect(node.Id);
            return;
        }

        // Cross-module shortcuts are opened (navigated to their owning module) on click; they are
        // never part of multi-select operations because they have no in-Files storage node.
        if (IsCrossModuleShortcut(node))
        {
            _ = OpenNodeAsync(node);
            return;
        }

        if (_selectedNodes.Contains(node.Id))
            _selectedNodes.Remove(node.Id);
        else
            _selectedNodes.Add(node.Id);
    }

    /// <summary>Toggles selection of a single item.</summary>
    protected void ToggleSelect(Guid id)
    {
        var node = _nodes.FirstOrDefault(candidate => candidate.Id == id);
        if (node is not null && IsCrossModuleShortcut(node))
        {
            return;
        }

        if (!_selectedNodes.Add(id))
            _selectedNodes.Remove(id);
    }

    /// <summary>Selects or deselects all items.</summary>
    protected void ToggleSelectAll()
    {
        if (IsAllSelected)
            _selectedNodes.Clear();
        else
            foreach (var node in _nodes)
                _selectedNodes.Add(node.Id);
    }

    /// <summary>Toggles selection mode on/off. Clears selection when exiting.</summary>
    protected void ToggleSelectionMode()
    {
        _selectionMode = !_selectionMode;
        if (!_selectionMode)
            _selectedNodes.Clear();
    }

    protected async Task HandleNodeDoubleClick(FileNodeViewModel node)
    {
        Logger.LogInformation("HandleNodeDoubleClick: Name={Name} Type={Type} Mime={Mime} CanNative={CanNative} CanDocEditor={CanDocEditor}",
            LogSanitizer.Sanitize(node.Name), node.NodeType, LogSanitizer.Sanitize(node.MimeType ?? string.Empty),
            CanOpenInNativePreview(node), CanOpenInDocumentEditor(node));

        // Cross-module shared-with-me shortcut: open the item in its owning module instead of
        // previewing/downloading it inside Files (the virtual entry has no real storage node).
        if (IsCrossModuleShortcut(node))
        {
            Logger.LogInformation("Opening cross-module shared item {Name} via {DeepLinkUrl}", node.Name, node.DeepLinkUrl);
            Navigation.NavigateTo(node.DeepLinkUrl!);
            return;
        }

        // Module-owned file node: open the owning module only while it is available and its
        // manifest handler resolves to an open route. Missing/disabled/stopped modules show a
        // user-safe state instead of a dead frame or 404 page.
        if (!string.IsNullOrWhiteSpace(node.ModuleId))
        {
            if (!string.IsNullOrWhiteSpace(node.ModuleOpenUrl))
            {
                Navigation.NavigateTo(node.ModuleOpenUrl);
                return;
            }

            var message = string.IsNullOrWhiteSpace(node.ModuleAvailabilityMessage)
                ? $"{node.ModuleDisplayName ?? node.ModuleId} is not available to open this file."
                : node.ModuleAvailabilityMessage;
            Logger.LogInformation("Module-owned file {FileId} is unavailable: {Message}", node.Id, message);
            await Js.InvokeVoidAsync("alert", message);
            return;
        }

        // Ordinary file matching an active module handler: offer Open with <module> only when the
        // handler is available; otherwise it stays a normal preview/download file.
        if (!string.IsNullOrWhiteSpace(node.OpenWithUrl))
        {
            if (await Js.InvokeAsync<bool>("confirm",
                $"Open this file with {node.OpenWithModuleName ?? node.OpenWithModuleId}?\n\nOK = Open with module, Cancel = Files"))
            {
                Navigation.NavigateTo(node.OpenWithUrl);
                return;
            }
        }

        if (node.NodeType == "Folder")
        {
            _breadcrumbs.Add(new BreadcrumbItem(node.Id, node.Name));
            NavigateToFolder(node.Id);
        }
        else if (IsVideoFile(node))
        {
            if (await IsVideoModuleAvailableAsync())
            {
                var openInVideo = await Js.InvokeAsync<bool>("confirm",
                    "This looks like a video file. Open in Video module?\n\nOK = Video, Cancel = Files");
                if (openInVideo)
                {
                    Logger.LogInformation("Routing file {FileId} to Video module", node.Id);
                    var nav = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                    Navigation.NavigateTo($"/apps/video?fileId={node.Id}&_nav={nav}");
                    return;
                }
            }
            Logger.LogInformation("Showing video native preview for {FileId}", node.Id);
            ShowPreview(node);
        }
        else if (IsMusicFile(node))
        {
            if (await IsMusicModuleAvailableAsync())
            {
                var openInMusic = await Js.InvokeAsync<bool>("confirm",
                    "This looks like a music file. Open in Music module?\n\nOK = Music, Cancel = Files");
                if (openInMusic)
                {
                    Logger.LogInformation("Routing file {FileId} to Music module", node.Id);
                    var nav = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                    Navigation.NavigateTo($"/apps/music?fileId={node.Id}&_nav={nav}");
                    return;
                }
            }
            Logger.LogInformation("Showing audio native preview for {FileId}", node.Id);
            ShowPreview(node);
        }
        else if (TextFileTypes.IsDefaultTextEditorFile(node))
        {
            // Text files open in the built-in plain-text editor by default — including .txt files
            // when Collabora is installed. Markdown keeps its rendered preview on double-click and
            // is reachable in the text editor from the context menu's Edit action.
            Logger.LogInformation("Showing text editor for {FileId}", node.Id);
            ShowTextFileEditor(node);
        }
        else if (CanOpenInNativePreview(node))
        {
            Logger.LogInformation("Showing native preview for {FileId}", node.Id);
            ShowPreview(node);
        }
        else if (CanOpenInDocumentEditor(node))
        {
            Logger.LogInformation("Showing document editor for {FileId}", node.Id);
            ShowDocumentEditor(node);
        }
        else
        {
            Logger.LogInformation("Showing fallback preview for {FileId}", node.Id);
            ShowPreview(node);
        }
    }

    protected void OpenFolder(FileNodeViewModel node)
    {
        if (node.NodeType != "Folder")
        {
            return;
        }

        _breadcrumbs.Add(new BreadcrumbItem(node.Id, node.Name));
        NavigateToFolder(node.Id);
    }

    protected async Task OpenNodeAsync(FileNodeViewModel node)
    {
        await HandleNodeDoubleClick(node);
    }

    protected bool IsSelected(Guid nodeId) => _selectedNodes.Contains(nodeId);
    protected void ClearSelection() => _selectedNodes.Clear();

    protected void ShowCreateFolderDialog()
    {
        _showCreateFolder = true;
        _newFolderName = string.Empty;
    }

    protected void HideCreateFolder() => _showCreateFolder = false;

    protected async Task CreateFolder()
    {
        if (string.IsNullOrWhiteSpace(_newFolderName))
            return;

        var caller = await GetCallerContextAsync();
        var createDto = new CreateFolderDto
        {
            Name = _newFolderName.Trim(),
            ParentId = _currentFolderId
        };

        await FileService.CreateFolderAsync(createDto, caller);
        _showCreateFolder = false;
        _newFolderName = string.Empty;
        await LoadCurrentFolderAsync();
    }

    protected void HandleFolderKeyDown(KeyboardEventArgs e)
    {
        if (e.Key == "Escape")
            _showCreateFolder = false;
    }

    protected void ShowUploadDialog() => _showUploadDialog = true;

    /// <summary>Closes the upload dialog and clears any pending (not-yet-uploaded) files.</summary>
    protected async Task HideUploadDialog()
    {
        _showUploadDialog = false;
        _hasDroppedFiles = false;
        await ClearPendingUploadsAsync();
    }

    /// <summary>
    /// Clears the JS-side pending upload queue so the next batch starts fresh
    /// (previously-uploaded files would otherwise be re-uploaded on the next drop).
    /// </summary>
    private async Task ClearPendingUploadsAsync()
    {
        try
        {
            await Js.InvokeVoidAsync("dotnetcloudUpload.clearFiles");
        }
        catch (JSDisconnectedException)
        {
            // Circuit may be disconnected while the dialog is closing
        }
        catch (InvalidOperationException)
        {
            // JSInterop not available during prerender
        }
    }

    protected void ShowCreateDocumentDialog()
    {
        _showCreateDocument = true;
        _newDocumentName = "Untitled";
        _freeformFileName = string.Empty;
        _customExtension = string.Empty;
        _useCustomExtension = false;

        if (_collaboraNewFileExtensions.Count > 0 &&
            !_collaboraNewFileExtensions.Contains(_selectedDocumentExtension, StringComparer.OrdinalIgnoreCase))
            _selectedDocumentExtension = _collaboraNewFileExtensions[0];
    }

    protected void HideCreateDocumentDialog() => _showCreateDocument = false;

    protected void HandleCreateDocumentKeyDown(KeyboardEventArgs e)
    {
        if (e.Key == "Escape")
            _showCreateDocument = false;
    }

    protected void HandleFreeformFileKeyDown(KeyboardEventArgs e)
    {
        if (e.Key == "Escape")
            _showCreateDocument = false;
    }

    protected async Task CreateDocumentAsync()
    {
        try
        {
            var caller = await GetCallerContextAsync();
            var extension = NormalizeExtension(_selectedDocumentExtension);
            var requestedName = string.IsNullOrWhiteSpace(_newDocumentName) ? "Untitled" : _newDocumentName.Trim();
            var fileName = EnsureUniqueFileName(BuildFileName(requestedName, extension));

            var session = await UploadService.InitiateUploadAsync(new InitiateUploadDto
            {
                FileName = fileName,
                ParentId = _currentFolderId,
                TotalSize = 0,
                MimeType = GetMimeType(extension),
                ChunkHashes = []
            }, caller);

            var created = await UploadService.CompleteUploadAsync(session.SessionId, caller);

            _showCreateDocument = false;
            await LoadCurrentFolderAsync();

            var viewModel = ToViewModel(created);
            if (CanOpenInDocumentEditor(created.Name))
            {
                ShowDocumentEditor(viewModel);
            }
            else if (CanOpenInTextEditor(viewModel))
            {
                ShowTextFileEditor(viewModel);
            }
            else if (CanOpenInNativePreview(viewModel))
            {
                ShowPreview(viewModel);
            }
        }
        catch (Exception ex)
        {
            // Keep the dialog open and the circuit alive; surfaced in the server log.
            Logger.LogError(ex, "Failed to create document '{DocumentName}'", _newDocumentName);
        }
    }

    protected async Task CreateFreeformFileAsync()
    {
        try
        {
            var raw = string.IsNullOrWhiteSpace(_freeformFileName) ? "Untitled.txt" : _freeformFileName.Trim();
            var extension = NormalizeExtension(Path.GetExtension(raw));
            var fileName = EnsureUniqueFileName(raw);

            var caller = await GetCallerContextAsync();
            var session = await UploadService.InitiateUploadAsync(new InitiateUploadDto
            {
                FileName = fileName,
                ParentId = _currentFolderId,
                TotalSize = 0,
                MimeType = GetMimeType(extension),
                ChunkHashes = []
            }, caller);

            var created = await UploadService.CompleteUploadAsync(session.SessionId, caller);

            _showCreateDocument = false;
            await LoadCurrentFolderAsync();

            var viewModel = ToViewModel(created);
            if (CanOpenInDocumentEditor(created.Name))
            {
                ShowDocumentEditor(viewModel);
            }
            else if (CanOpenInTextEditor(viewModel))
            {
                ShowTextFileEditor(viewModel);
            }
            else if (CanOpenInNativePreview(viewModel))
            {
                ShowPreview(viewModel);
            }
        }
        catch (Exception ex)
        {
            // Keep the dialog open and the circuit alive; surfaced in the server log.
            Logger.LogError(ex, "Failed to create file '{FileName}'", _freeformFileName);
        }
    }

    protected async Task HandleUploadComplete()
    {
        _showUploadDialog = false;
        _hasDroppedFiles = false;
        await ClearPendingUploadsAsync();
        await LoadCurrentFolderAsync();

        // Uploaded bytes are added to the user's quota as the upload completes, so re-read it
        // here to keep the sidebar quota bar in sync with what was just uploaded.
        await RefreshQuotaAsync();
        StateHasChanged();
    }

    // ── Drag-and-drop zone (browser-level) ─────────────────────────────────────

    /// <summary>
    /// Increments the drag counter when a drag enters the browser area.
    /// Using a counter instead of a bool prevents flicker caused by enter/leave
    /// events from child elements.
    /// </summary>
    protected void HandleBrowserDragEnter() => _dragEnterCount++;

    /// <summary>Decrements the drag counter when a drag leaves the browser area.</summary>
    protected void HandleBrowserDragLeave()
    {
        if (_dragEnterCount > 0)
            _dragEnterCount--;
    }

    /// <summary>Resets drag state when files are dropped; JS bridge handles file transfer to hidden input.</summary>
    protected void HandleBrowserDrop() => _dragEnterCount = 0;

    /// <summary>Receives dropped files via JS drop bridge and opens the upload dialog pre-populated.</summary>
    [JSInvokable]
    public void OnFilesDropped(object[] _)
    {
        _dragEnterCount = 0;
        _hasDroppedFiles = true;
        _showUploadDialog = true;
        InvokeAsync(StateHasChanged);
    }

    /// <summary>Called from JS when an image is pasted from the clipboard. Opens the upload dialog.</summary>
    [JSInvokable]
    public void OnImagePasted(string fileName, long fileSize)
    {
        _hasDroppedFiles = true;
        _showUploadDialog = true;
        InvokeAsync(StateHasChanged);
    }

    /// <summary>Called from JS when a pasted image exceeds the max upload size.</summary>
    [JSInvokable]
    public void OnPasteError(string errorMessage)
    {
        // Error is surfaced when the upload dialog opens; for now log it
        InvokeAsync(StateHasChanged);
    }

    // ── Context menu ─────────────────────────────────────────────────────────

    /// <summary>Called from JS when the user right-clicks a file item.</summary>
    [JSInvokable]
    public void OnContextMenu(string nodeId, string nodeType, double x, double y)
    {
        if (Guid.TryParse(nodeId, out var id))
        {
            // Right-clicking a card inside the current multi-selection keeps the
            // selection; right-clicking any other card selects just that card.
            if (_selectedNodes.Count <= 1 || !_selectedNodes.Contains(id))
            {
                _selectedNodes.Clear();
                _selectedNodes.Add(id);
            }

            var node = _nodes.FirstOrDefault(candidate => candidate.Id == id);
            // Cross-module shortcuts have no in-Files actions (rename/move/share/download would
            // target a non-existent storage node); they open by navigating to their owning module.
            if (node is not null && IsCrossModuleShortcut(node))
            {
                return;
            }

            _contextMenuNodeId = id;
            _contextMenuNodeType = node?.NodeType ?? nodeType;
            _contextMenuNodeIsReadOnly = node?.IsReadOnly == true;
            _contextMenuNodeIsDefaultContent = node?.IsDefaultContent == true;
            _contextMenuNodeCanEdit = node is not null && (CanOpenInTextEditor(node) || CanOpenInMarkdownEditor(node));
            _contextMenuX = x;
            _contextMenuY = y;
            _showContextMenu = true;
            InvokeAsync(StateHasChanged);
        }
    }

    /// <summary>Called from JS to dismiss the context menu.</summary>
    [JSInvokable]
    public void OnContextMenuDismiss()
    {
        _showContextMenu = false;
        InvokeAsync(StateHasChanged);
    }

    /// <summary>Dismisses the context menu (Blazor-side).</summary>
    protected void DismissContextMenu()
    {
        _showContextMenu = false;
        _contextMenuNodeIsReadOnly = false;
        _contextMenuNodeIsDefaultContent = false;
        _contextMenuNodeCanEdit = false;
    }

    /// <summary>Returns the node IDs a context-menu action should target.</summary>
    private IReadOnlyList<Guid> GetContextMenuTargetIds(Guid nodeId)
        => _selectedNodes.Count > 0 && _selectedNodes.Contains(nodeId)
            ? [.. _selectedNodes]
            : [nodeId];

    /// <summary>Context menu: Open file or folder.</summary>
    protected async Task HandleContextOpen(Guid nodeId)
    {
        _showContextMenu = false;
        var node = _nodes.FirstOrDefault(n => n.Id == nodeId);
        if (node is null)
            return;

        if (node.NodeType == "Folder")
            OpenFolder(node);
        else
            await OpenNodeAsync(node);
    }

    /// <summary>
    /// Context menu: edit the file. Markdown opens in the markdown editor (the preview modal in
    /// edit mode); other text files open in the built-in plain-text editor.
    /// </summary>
    protected void HandleContextEdit(Guid nodeId)
    {
        _showContextMenu = false;
        var node = _nodes.FirstOrDefault(n => n.Id == nodeId);
        if (node is null)
            return;

        if (CanOpenInMarkdownEditor(node))
            ShowPreview(node, startEditing: true);
        else if (CanOpenInTextEditor(node))
            ShowTextFileEditor(node);
    }

    /// <summary>Context menu: Show the rename modal for the target item.</summary>
    protected void HandleContextRename(Guid nodeId)
    {
        _showContextMenu = false;
        var node = _nodes.FirstOrDefault(n => n.Id == nodeId);
        if (node is null)
            return;

        _renameNode = node;
        _renameNewName = node.Name;
        _showRenameDialog = true;
    }

    /// <summary>Context menu: Show move folder picker for the target item(s).</summary>
    protected async Task HandleContextMove(Guid nodeId)
    {
        _showContextMenu = false;

        var targetIds = GetContextMenuTargetIds(nodeId);
        _selectedNodes.Clear();
        foreach (var id in targetIds)
            _selectedNodes.Add(id);

        _folderPickerMode = FolderPickerMode.Move;
        await OpenFolderPicker();
    }

    /// <summary>Context menu: Show copy folder picker for the target item(s).</summary>
    protected async Task HandleContextCopy(Guid nodeId)
    {
        _showContextMenu = false;

        var targetIds = GetContextMenuTargetIds(nodeId);
        _selectedNodes.Clear();
        foreach (var id in targetIds)
            _selectedNodes.Add(id);

        _folderPickerMode = FolderPickerMode.Copy;
        await OpenFolderPicker();
    }

    /// <summary>Context menu: Open share dialog for the target item(s).</summary>
    protected async Task HandleContextShare(Guid nodeId)
    {
        _showContextMenu = false;

        var targetIds = GetContextMenuTargetIds(nodeId);
        if (targetIds.Count > 1)
        {
            _bulkShareTargetIds = [.. targetIds];
            _showBulkShareDialog = true;
            StateHasChanged();
            return;
        }

        var node = _nodes.FirstOrDefault(n => n.Id == targetIds[0]);
        if (node is not null)
            await ShowShareDialogAsync(node);
    }

    /// <summary>Context menu: Download the target item(s).</summary>
    protected async Task HandleContextDownload(Guid nodeId)
    {
        _showContextMenu = false;

        var targetIds = GetContextMenuTargetIds(nodeId);

        if (targetIds.Count == 1)
        {
            var node = _nodes.FirstOrDefault(n => n.Id == targetIds[0]);
            if (node is not null
                && string.Equals(node.NodeType, "File", StringComparison.OrdinalIgnoreCase))
            {
                await DownloadNodeAsync(node);
                return;
            }
        }

        await DownloadSelectedAsZipAsync(targetIds);
    }

    /// <summary>Context menu: Delete (trash) the target item(s).</summary>
    protected void HandleContextDelete(Guid nodeId)
    {
        _showContextMenu = false;
        OpenDeleteConfirmation(GetContextMenuTargetIds(nodeId));
    }

    /// <summary>Context menu: Open version history panel for a file.</summary>
    protected async Task HandleContextVersionHistory(Guid nodeId)
    {
        _showContextMenu = false;
        var node = _nodes.FirstOrDefault(n => n.Id == nodeId);
        if (node is null || node.NodeType == "Folder")
            return;

        _versionHistoryNodeId = nodeId;
        _versionHistoryFileName = node.Name;
        _versionHistoryIsDefaultContent = node.IsDefaultContent;
        _versionHistoryItems = [];
        _showVersionHistory = true;
        StateHasChanged();

        var caller = await GetCallerContextAsync();
        var versions = await VersionService.ListVersionsAsync(nodeId, caller);
        var maxVersion = versions.Count > 0 ? versions.Max(v => v.VersionNumber) : 0;

        // Resolve display names for all unique version authors
        var versionUserIds = versions.Select(v => v.CreatedByUserId).Distinct().ToList();
        var versionNameMap = new Dictionary<Guid, string>();
        foreach (var uid in versionUserIds)
        {
            var user = await UserManagementService.GetUserAsync(uid);
            versionNameMap[uid] = user?.DisplayName ?? uid.ToString()[..8];
        }

        _versionHistoryItems = versions.Select(v => new FileVersionViewModel
        {
            Id = v.Id,
            VersionNumber = v.VersionNumber,
            Label = v.Label,
            CreatedAt = v.CreatedAt,
            AuthorName = versionNameMap[v.CreatedByUserId],
            SizeBytes = v.Size,
            IsCurrent = v.VersionNumber == maxVersion
        }).ToList();
        StateHasChanged();
    }

    /// <summary>Hides the version history panel.</summary>
    protected void HideVersionHistory()
    {
        _showVersionHistory = false;
        _versionHistoryFileName = null;
        _versionHistoryItems = [];
    }

    /// <summary>Handles downloading a specific version from the version history panel.</summary>
    protected async Task HandleDownloadVersion(FileVersionViewModel version)
    {
        var node = _nodes.FirstOrDefault(n => n.Id == _versionHistoryNodeId);
        if (node is null)
            return;
        var url = $"/api/v1/files/{_versionHistoryNodeId}/download?version={version.VersionNumber}";
        await Js.InvokeVoidAsync("open", url, "_blank");
    }

    /// <summary>Handles restoring a file to a specific version.</summary>
    protected async Task HandleRestoreVersion(FileVersionViewModel version)
    {
        var caller = await GetCallerContextAsync();
        await VersionService.RestoreVersionAsync(_versionHistoryNodeId, version.Id, caller);
        await HandleContextVersionHistory(_versionHistoryNodeId);
        await LoadCurrentFolderAsync();
    }

    /// <summary>Handles deleting a specific version.</summary>
    protected async Task HandleDeleteVersion(FileVersionViewModel version)
    {
        var caller = await GetCallerContextAsync();
        await VersionService.DeleteVersionAsync(version.Id, caller);
        _versionHistoryItems.RemoveAll(v => v.Id == version.Id);
        StateHasChanged();
    }

    /// <summary>Handles deleting all past versions of the file, keeping only the current version.</summary>
    protected async Task HandleDeleteAllVersions()
    {
        var caller = await GetCallerContextAsync();
        await VersionService.DeleteAllVersionsAsync(_versionHistoryNodeId, caller);
        await HandleContextVersionHistory(_versionHistoryNodeId);
    }

    /// <summary>Handles saving a version label.</summary>
    protected async Task HandleVersionLabelSaved((Guid VersionId, string Label) args)
    {
        var caller = await GetCallerContextAsync();
        await VersionService.LabelVersionAsync(args.VersionId, args.Label, caller);
    }

    // ── Comments panel ───────────────────────────────────────────────────────

    /// <summary>Context menu: Open comments panel for a file.</summary>
    protected async Task HandleContextComments(Guid nodeId)
    {
        _showContextMenu = false;
        var node = _nodes.FirstOrDefault(n => n.Id == nodeId);
        if (node is null)
            return;

        _commentsNodeId = nodeId;
        _commentsFileName = node.Name;
        _commentItems = [];
        _showComments = true;
        StateHasChanged();

        await LoadCommentsAsync();
    }

    /// <summary>Hides the comments panel.</summary>
    protected void HideComments()
    {
        _showComments = false;
        _commentsFileName = null;
        _commentItems = [];
    }

    /// <summary>Loads comments for the current node.</summary>
    private async Task LoadCommentsAsync()
    {
        var caller = await GetCallerContextAsync();
        var comments = await CommentService.GetCommentsAsync(_commentsNodeId, caller);

        // Resolve display names for all unique comment authors
        var userIds = comments.Select(c => c.CreatedByUserId).Distinct().ToList();
        var nameMap = new Dictionary<Guid, string>();
        foreach (var uid in userIds)
        {
            var user = await UserManagementService.GetUserAsync(uid);
            nameMap[uid] = user?.DisplayName ?? uid.ToString()[..8];
        }

        _commentItems = comments.Select(c => new FileCommentViewModel
        {
            Id = c.Id,
            FileNodeId = c.FileNodeId,
            ParentCommentId = c.ParentCommentId,
            Content = c.Content,
            CreatedByUserId = c.CreatedByUserId,
            AuthorName = nameMap[c.CreatedByUserId],
            CreatedAt = c.CreatedAt,
            UpdatedAt = c.UpdatedAt,
            ReplyCount = c.ReplyCount
        }).ToList();
        StateHasChanged();
    }

    /// <summary>Handles adding a new top-level comment.</summary>
    protected async Task HandleAddComment(string content)
    {
        var caller = await GetCallerContextAsync();
        await CommentService.AddCommentAsync(_commentsNodeId, content, null, caller);
        await LoadCommentsAsync();
        UpdateNodeCommentCount(_commentsNodeId, _commentItems.Count);
    }

    /// <summary>Handles adding a reply to an existing comment.</summary>
    protected async Task HandleReplyComment((Guid ParentCommentId, string Content) args)
    {
        var caller = await GetCallerContextAsync();
        await CommentService.AddCommentAsync(_commentsNodeId, args.Content, args.ParentCommentId, caller);
        await LoadCommentsAsync();
        UpdateNodeCommentCount(_commentsNodeId, _commentItems.Count);
    }

    /// <summary>Handles editing an existing comment.</summary>
    protected async Task HandleEditComment((Guid CommentId, string Content) args)
    {
        var caller = await GetCallerContextAsync();
        await CommentService.EditCommentAsync(args.CommentId, args.Content, caller);
        await LoadCommentsAsync();
    }

    /// <summary>Handles deleting a comment.</summary>
    protected async Task HandleDeleteComment(Guid commentId)
    {
        var caller = await GetCallerContextAsync();
        await CommentService.DeleteCommentAsync(commentId, caller);
        _commentItems.RemoveAll(c => c.Id == commentId);
        UpdateNodeCommentCount(_commentsNodeId, _commentItems.Count);
        StateHasChanged();
    }

    // ── Rename dialog ────────────────────────────────────────────────────────

    /// <summary>Confirms the rename operation and closes the rename modal.</summary>
    protected async Task ConfirmRename()
    {
        if (_renameNode is null || string.IsNullOrWhiteSpace(_renameNewName))
            return;

        var caller = await GetCallerContextAsync();
        await FileService.RenameAsync(_renameNode.Id, new RenameNodeDto { Name = _renameNewName.Trim() }, caller);

        _showRenameDialog = false;
        _renameNode = null;
        _renameNewName = string.Empty;
        await LoadCurrentFolderAsync();
    }

    /// <summary>Cancels the rename operation.</summary>
    protected void CancelRename()
    {
        _showRenameDialog = false;
        _renameNode = null;
        _renameNewName = string.Empty;
    }

    /// <summary>Handles keyboard events in the rename dialog.</summary>
    protected void HandleRenameKeyDown(KeyboardEventArgs e)
    {
        if (e.Key == "Escape")
            CancelRename();
    }

    // ── Drag-and-drop move ──────────────────────────────────────────────────

    /// <summary>
    /// JS callback: user dragged a node onto a folder to move it.
    /// </summary>
    [JSInvokable]
    public async Task OnDragMoveNode(string sourceNodeId, string targetFolderId)
    {
        if (!Guid.TryParse(sourceNodeId, out var sourceId) ||
            !Guid.TryParse(targetFolderId, out var targetId))
            return;

        // Don't move a folder into itself
        if (sourceId == targetId)
            return;

        try
        {
            var caller = await GetCallerContextAsync();
            await FileService.MoveAsync(sourceId, new MoveNodeDto { TargetParentId = targetId }, caller);
            await LoadCurrentFolderAsync();
            await InvokeAsync(StateHasChanged);
        }
        catch (Exception)
        {
            // Move failed — reload to show current state
            await LoadCurrentFolderAsync();
            await InvokeAsync(StateHasChanged);
        }
    }

    /// <summary>Legacy handler kept for the hidden InputFile (fallback). Opens upload dialog.</summary>
    protected void HandleBrowserFileDrop(InputFileChangeEventArgs e)
    {
        _dragEnterCount = 0;
        _hasDroppedFiles = true;
        _showUploadDialog = true;
    }

    public async ValueTask DisposeAsync()
    {
        _dropBridgeRef?.Dispose();
        _pasteRef?.Dispose();
        _contextMenuRef?.Dispose();
        _dragMoveRef?.Dispose();

        try
        {
            await Js.InvokeVoidAsync("dotnetcloudFilePaste.dispose");
            await Js.InvokeVoidAsync("dotnetcloudContextMenu.dispose");
            await Js.InvokeVoidAsync("dotnetcloudDragMove.dispose");
        }
        catch (JSDisconnectedException)
        {
            // Circuit may already be disconnected during disposal
        }
        catch (InvalidOperationException)
        {
            // JSInterop not available during prerender
        }
    }

    /// <summary>Opens the delete confirmation dialog for the given nodes.</summary>
    private void OpenDeleteConfirmation(IReadOnlyList<Guid> nodeIds)
    {
        _deleteTargetNodeIds = [.. nodeIds];
        _showDeleteConfirm = true;
        StateHasChanged();
    }

    /// <summary>Cancels the delete confirmation dialog. Ignored while a delete is in progress.</summary>
    protected void CancelDelete()
    {
        if (_isDeleting)
            return;

        _showDeleteConfirm = false;
    }

    /// <summary>
    /// Moves the confirmed target nodes to trash, showing progress while it runs.
    /// The dialog stays open with a spinner until every node has been processed, so deleting
    /// several files sequentially never leaves the user without feedback.
    /// </summary>
    protected async Task ConfirmDeleteAsync()
    {
        if (_isDeleting || _deleteTargetNodeIds.Count == 0)
            return;

        _isDeleting = true;
        _deleteStatus = "Deleting…";
        StateHasChanged();

        var deleteProgress = Stopwatch.StartNew();

        // Hand the renderer a real async gap before the work starts. Deletes can complete without
        // ever yielding, in which case the only render that gets dispatched is the final one
        // (dialog closed) — the spinner would then never reach the browser at all.
        await Task.Delay(1);

        var deletedIds = _deleteTargetNodeIds.ToList();

        // When the image viewer is open on an item being deleted, remember where it was so the
        // viewer can stay open and advance to the next image instead of closing.
        Guid? previewedDeletedId = null;
        var previewedDeletedIndex = -1;
        if (_showPreview && _previewNode is not null && deletedIds.Contains(_previewNode.Id))
        {
            previewedDeletedId = _previewNode.Id;
            var currentList = (_previewFromGallery ? GalleryImages : SortedNodes).ToList();
            previewedDeletedIndex = currentList.FindIndex(n => n.Id == previewedDeletedId.Value);
        }

        try
        {
            var caller = await GetCallerContextAsync();

            for (var index = 0; index < deletedIds.Count; index++)
            {
                _deleteStatus = FilesDeleteProgress.BuildStatus(index, deletedIds.Count, FindNodeName(deletedIds[index]));
                StateHasChanged();

                await FileService.DeleteAsync(deletedIds[index], caller);
            }
        }
        catch (Exception ex)
        {
            // Abort the remaining deletes and fall through to the refresh below so the listing
            // always reflects the state the server actually ended up in.
            Logger.LogWarning(ex, "Failed to delete {Count} node(s), starting at {NodeId}",
                deletedIds.Count, deletedIds[0]);
        }
        finally
        {
            // Blazor coalesces renders, so a delete that finishes in a few milliseconds would never
            // reach the browser — the dialog would appear to close with no spinner at all. Keep the
            // progress state on screen for a minimum time so it is always actually seen.
            var holdMs = FilesDeleteProgress.GetHoldTimeMs((int)deleteProgress.ElapsedMilliseconds);
            if (holdMs > 0)
                await Task.Delay(holdMs);

            _isDeleting = false;
            _deleteStatus = string.Empty;
            _showDeleteConfirm = false;
            _deleteTargetNodeIds = [];
            StateHasChanged();
        }

        _selectedNodes.Clear();
        _selectionMode = false;

        // Refresh via the active section so deletes from Favorites/Recent/Tags keep the correct listing.
        await RefreshAsync();
        await LoadTrashCountAsync();

        if (previewedDeletedId is not null)
            AdvancePreviewAfterDelete(previewedDeletedIndex);

        StateHasChanged();
    }

    /// <summary>Resolves a node's display name from the loaded listings (best effort).</summary>
    private string? FindNodeName(Guid nodeId) =>
        _nodes.FirstOrDefault(n => n.Id == nodeId)?.Name
        ?? _taggedNodes.FirstOrDefault(n => n.Id == nodeId)?.Name;

    /// <summary>
    /// Keeps the image viewer open after deleting the displayed image by moving to the next
    /// remaining file (falling back to the last remaining item when the deleted item was last).
    /// Closes the viewer only when no files remain.
    /// </summary>
    private void AdvancePreviewAfterDelete(int previousIndex)
    {
        var remaining = (_previewFromGallery ? GalleryImages : SortedNodes)
            .Where(n => string.Equals(n.NodeType, "File", StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (remaining.Count == 0)
        {
            HidePreview();
            return;
        }

        var index = previousIndex >= 0 && previousIndex < remaining.Count
            ? previousIndex
            : Math.Max(0, remaining.Count - 1);

        _previewNode = remaining[index];
    }

    // ── Bulk actions ─────────────────────────────────────────────────────────

    /// <summary>Opens the delete confirmation for all selected items.</summary>
    protected void BulkTrashSelected()
    {
        if (_selectedNodes.Count == 0)
            return;

        OpenDeleteConfirmation([.. _selectedNodes]);
    }

    /// <summary>Downloads all selected items as a ZIP archive.</summary>
    protected Task BulkDownloadZip() => DownloadSelectedAsZipAsync([.. _selectedNodes]);

    /// <summary>Downloads the given node IDs as a single ZIP archive.</summary>
    private async Task DownloadSelectedAsZipAsync(IReadOnlyList<Guid> nodeIds)
    {
        if (nodeIds.Count == 0 || _isPreparingDownload)
            return;

        var effectiveUserId = UserId;
        if (effectiveUserId == Guid.Empty)
            effectiveUserId = (await GetCallerContextAsync()).UserId;

        var baseUrl = string.IsNullOrWhiteSpace(ApiBaseUrl) ? string.Empty : ApiBaseUrl.TrimEnd('/');
        var url = $"{baseUrl}/api/v1/files/download-zip?userId={Uri.EscapeDataString(effectiveUserId.ToString())}";

        // Show the preparation modal while the server builds the archive. Building a ZIP can take
        // seconds for large selections and the fetch gives no other feedback, so without this the
        // browser looks frozen and users tend to click Download again.
        _isPreparingDownload = true;
        _downloadPrepareStatus = FilesDownloadProgress.BuildStatus(nodeIds.Count);
        StateHasChanged();

        var prepareProgress = Stopwatch.StartNew();
        string? errorMessage = null;

        // Hand the renderer a real async gap before the work starts — a fast ZIP would otherwise
        // only ever dispatch the final render (modal closed) and the modal would never be seen.
        await Task.Delay(1);

        try
        {
            var result = await Js.InvokeAsync<ZipDownloadResult>(
                "dotnetcloudFiles.downloadZip", url, nodeIds.ToList());

            if (result is not null && !result.Ok)
            {
                errorMessage = string.IsNullOrWhiteSpace(result.Message)
                    ? "The selected items could not be downloaded as a ZIP file."
                    : result.Message;
            }
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "ZIP download of {Count} item(s) failed", nodeIds.Count);
            errorMessage = "The selected items could not be downloaded as a ZIP file.";
        }
        finally
        {
            // Keep the modal on screen for a minimum time so it is actually seen, matching the
            // delete-progress dialog behaviour.
            var holdMs = FilesDownloadProgress.GetHoldTimeMs((int)prepareProgress.ElapsedMilliseconds);
            if (holdMs > 0)
                await Task.Delay(holdMs);

            _isPreparingDownload = false;
            _downloadPrepareStatus = string.Empty;

            if (errorMessage is not null)
            {
                _zipErrorMessage = errorMessage;
                _showZipErrorModal = true;
            }

            StateHasChanged();
        }
    }

    /// <summary>Closes the ZIP download error modal.</summary>
    protected void HideZipErrorModal() => _showZipErrorModal = false;

    /// <summary>Shows the folder picker for moving selected items.</summary>
    protected async Task ShowMoveDialog()
    {
        _folderPickerMode = FolderPickerMode.Move;
        await OpenFolderPicker();
    }

    /// <summary>Shows the folder picker for copying selected items.</summary>
    protected async Task ShowCopyDialog()
    {
        _folderPickerMode = FolderPickerMode.Copy;
        await OpenFolderPicker();
    }

    /// <summary>Hides the folder picker dialog.</summary>
    protected void HideFolderPicker() => _showFolderPicker = false;

    /// <summary>Navigates the folder picker to a given folder.</summary>
    protected async Task PickerNavigate(Guid? folderId)
    {
        _pickerCurrentFolderId = folderId;

        if (folderId is null)
        {
            _pickerBreadcrumbs.Clear();
        }
        else
        {
            // If navigating to a folder already in breadcrumbs, truncate
            var existingIdx = _pickerBreadcrumbs.FindIndex(b => b.Id == folderId.Value);
            if (existingIdx >= 0)
            {
                _pickerBreadcrumbs.RemoveRange(existingIdx + 1, _pickerBreadcrumbs.Count - existingIdx - 1);
            }
            else
            {
                var folder = _pickerFolders.FirstOrDefault(f => f.Id == folderId.Value);
                if (folder is not null)
                    _pickerBreadcrumbs.Add(new BreadcrumbItem(folder.Id, folder.Name));
            }
        }

        await LoadPickerFoldersAsync();
    }

    /// <summary>Confirms the folder picker selection and executes the bulk operation.</summary>
    protected async Task ConfirmFolderPicker()
    {
        if (_selectedNodes.Count == 0)
        {
            HideFolderPicker();
            return;
        }

        var caller = await GetCallerContextAsync();
        var targetId = _pickerCurrentFolderId;
        var isCopy = _folderPickerMode == FolderPickerMode.Copy;

        if (!isCopy)
        {
            foreach (var nodeId in _selectedNodes.ToList())
            {
                await FileService.MoveAsync(nodeId, new MoveNodeDto { TargetParentId = targetId }, caller);
            }
        }
        else
        {
            foreach (var nodeId in _selectedNodes.ToList())
            {
                await FileService.CopyAsync(nodeId, targetId, caller);
            }
        }

        _selectedNodes.Clear();
        _selectionMode = false;
        HideFolderPicker();

        // Navigate to the target folder so the user sees the result
        _currentFolderId = targetId;
        _breadcrumbs.Clear();

        await LoadCurrentFolderAsync();

        // A copy duplicates bytes into the user's storage (a move does not), so re-read the quota
        // to keep the sidebar bar accurate.
        if (isCopy)
            await RefreshQuotaAsync();
    }

    private async Task OpenFolderPicker()
    {
        _pickerCurrentFolderId = null;
        _pickerBreadcrumbs.Clear();
        await LoadPickerFoldersAsync();
        _showFolderPicker = true;
    }

    private async Task LoadPickerFoldersAsync()
    {
        var caller = await GetCallerContextAsync();
        var nodes = _pickerCurrentFolderId.HasValue
            ? await FileService.ListChildrenAsync(_pickerCurrentFolderId.Value, caller)
            : await FileService.ListRootAsync(caller);

        _pickerFolders = nodes
            .Where(n => n.NodeType == "Folder")
            .Select(ToViewModel)
            .ToList();
    }

    /// <summary>Activates the tag filter view for the given tag.</summary>
    protected void FilterByTag(FileTagViewModel tag)
    {
        _activeTag = tag;
        _taggedNodes = [];
    }

    /// <summary>Clears the active tag filter.</summary>
    protected void ClearTagFilter()
    {
        _activeTag = null;
        _taggedNodes = [];
    }

    /// <summary>Updates the user tag list (for sidebar and autocomplete).</summary>
    protected void SetUserTags(IReadOnlyList<FileTagViewModel> tags)
    {
        _userTags = [.. tags];
    }

    /// <summary>Updates the tagged-nodes list for the current tag filter.</summary>
    protected void SetTaggedNodes(IReadOnlyList<FileNodeViewModel> nodes)
    {
        _taggedNodes = [.. nodes];
    }

    /// <summary>Shows the bulk-tag-add panel.</summary>
    protected void ShowBulkTagAdd() => _showBulkTagAdd = true;

    /// <summary>Hides the bulk-tag-add panel.</summary>
    protected void HideBulkTagAdd() => _showBulkTagAdd = false;

    /// <summary>
    /// Called when the user confirms adding a tag via the bulk-tag panel.
    /// Raises <see cref="OnBulkTagAdd"/> so the host page can call the API.
    /// </summary>
    protected async Task HandleBulkTagAdd((string Name, string? Color) tag)
    {
        _showBulkTagAdd = false;
        var caller = await GetCallerContextAsync();
        await TagService.BulkAddTagAsync(SelectedNodeIds, tag.Name, tag.Color, caller);
        await OnBulkTagAdd.InvokeAsync((SelectedNodeIds, tag.Name, tag.Color));
        await LoadCurrentFolderAsync();
        await LoadUserTagsAsync();
    }

    /// <summary>Returns the IDs of all currently selected nodes.</summary>
    protected IReadOnlyList<Guid> SelectedNodeIds => [.. _selectedNodes];

    // ── Single-file tag dialog ───────────────────────────────────────────────

    /// <summary>Context menu: Open tag dialog. Tags all target item(s).</summary>
    protected void HandleContextTag(Guid nodeId)
    {
        _showContextMenu = false;

        _tagTargetNodeIds = [.. GetContextMenuTargetIds(nodeId)];
        _singleTagNodeId = nodeId;
        _showSingleTagDialog = true;
    }

    /// <summary>Hides the single-file tag dialog.</summary>
    protected void HideSingleTagDialog()
    {
        _showSingleTagDialog = false;
        _singleTagNodeId = null;
        _tagTargetNodeIds = [];
    }

    /// <summary>Adds a tag to the target node(s).</summary>
    protected async Task HandleSingleTagAdd((string Name, string? Color) tag)
    {
        if (_tagTargetNodeIds.Count == 0)
            return;

        var caller = await GetCallerContextAsync();

        if (_tagTargetNodeIds.Count == 1)
        {
            var dto = await TagService.AddTagAsync(_tagTargetNodeIds[0], tag.Name, tag.Color, caller);
            var node = _nodes.FirstOrDefault(n => n.Id == _tagTargetNodeIds[0]);
            if (node is not null)
            {
                node.Tags = [.. node.Tags, new FileTagViewModel { Id = dto.Id, Name = dto.Name, Color = dto.Color }];
            }
        }
        else
        {
            await TagService.BulkAddTagAsync(_tagTargetNodeIds, tag.Name, tag.Color, caller);
            await LoadCurrentFolderAsync();
        }

        await LoadUserTagsAsync();
        StateHasChanged();
    }

    /// <summary>Removes a tag from the primary target node.</summary>
    protected async Task HandleSingleTagRemove(FileTagViewModel tag)
    {
        if (_singleTagNodeId is null)
            return;

        var caller = await GetCallerContextAsync();
        await TagService.RemoveTagAsync(_singleTagNodeId.Value, tag.Id, caller);

        // Update the local node's tag list
        var node = _nodes.FirstOrDefault(n => n.Id == _singleTagNodeId);
        if (node is not null)
        {
            node.Tags = [.. node.Tags.Where(t => t.Id != tag.Id)];
        }

        await LoadUserTagsAsync();
        StateHasChanged();
    }

    protected async Task ToggleFavorite(Guid nodeId)
    {
        var node = _nodes.FirstOrDefault(n => n.Id == nodeId);
        if (node is not null)
        {
            node.IsFavorite = !node.IsFavorite;
            StateHasChanged();

            try
            {
                var caller = await GetCallerContextAsync();
                await FileService.ToggleFavoriteAsync(nodeId, caller);
            }
            catch
            {
                // Revert on failure
                node.IsFavorite = !node.IsFavorite;
                StateHasChanged();
            }
        }
    }

    /// <summary>Removes a tag directly from the inline badge in the file list.</summary>
    protected async Task HandleInlineTagRemove(Guid nodeId, FileTagViewModel tag)
    {
        var caller = await GetCallerContextAsync();
        await TagService.RemoveTagAsync(nodeId, tag.Id, caller);

        var node = _nodes.FirstOrDefault(n => n.Id == nodeId);
        if (node is not null)
        {
            node.Tags = [.. node.Tags.Where(t => t.Id != tag.Id)];
        }

        await LoadUserTagsAsync();
        StateHasChanged();
    }

    protected async Task ShowShareDialogAsync(FileNodeViewModel node)
    {
        _shareTargetNode = node;
        _shareDialogShares = [];
        _isLoadingShareDialogShares = true;
        _showShareDialog = true;
        StateHasChanged();

        try
        {
            var caller = await GetCallerContextAsync();
            var shares = await ShareService.GetSharesAsync(node.Id, caller);
            _shareDialogShares = await MapSharesToEntriesAsync(shares);
        }
        catch
        {
            _shareDialogShares = [];
        }
        finally
        {
            _isLoadingShareDialogShares = false;
        }
    }

    protected void HideShareDialog() => _showShareDialog = false;

    /// <summary>Nodes targeted by the bulk-share dialog.</summary>
    protected IReadOnlyList<FileNodeViewModel> BulkShareTargetNodes
        => _nodes.Where(n => _bulkShareTargetIds.Contains(n.Id)).ToList();

    /// <summary>Closes the bulk-share dialog.</summary>
    protected void HideBulkShareDialog()
    {
        _showBulkShareDialog = false;
        _bulkShareTargetIds = [];
    }

    /// <summary>Creates the chosen share on every targeted node (bulk mode).</summary>
    protected async Task HandleBulkShareCreatedAsync(DncShareCreatedEventArgs args)
    {
        if (_bulkShareTargetIds.Count == 0)
            return;

        var caller = await GetCallerContextAsync();
        var dto = new CreateShareDto
        {
            ShareType = args.ShareType,
            SharedWithUserId = args.ShareType == "User" ? args.TargetId : null,
            SharedWithTeamId = args.ShareType == "Team" ? args.TargetId : null,
            SharedWithGroupId = args.ShareType == "Group" ? args.TargetId : null,
            Permission = args.Permission,
            ExpiresAt = args.ExpirationDays > 0 ? DateTime.UtcNow.AddDays(args.ExpirationDays) : null,
            Note = args.Note
        };

        foreach (var nodeId in _bulkShareTargetIds)
        {
            await ShareService.CreateShareAsync(nodeId, dto, caller);
        }

        HideBulkShareDialog();
    }

    private List<DncShareEntry> _shareDialogShares = [];
    private bool _isLoadingShareDialogShares;

    protected async Task HandleShareCreatedAsync(DncShareCreatedEventArgs args)
    {
        if (_shareTargetNode is null)
            return;

        var caller = await GetCallerContextAsync();
        var dto = new CreateShareDto
        {
            ShareType = args.ShareType,
            SharedWithUserId = args.ShareType == "User" ? args.TargetId : null,
            SharedWithTeamId = args.ShareType == "Team" ? args.TargetId : null,
            SharedWithGroupId = args.ShareType == "Group" ? args.TargetId : null,
            Permission = args.Permission,
            ExpiresAt = args.ExpirationDays > 0 ? DateTime.UtcNow.AddDays(args.ExpirationDays) : null,
            Note = args.Note
        };

        var result = await ShareService.CreateShareAsync(_shareTargetNode.Id, dto, caller);

        // Re-supply the dialog with the persisted share so it can reconcile its list.
        var newEntry = ToEntry(result, args.TargetName);
        _shareDialogShares =
        [
            .. _shareDialogShares.Where(e => !(e.RecipientType == newEntry.RecipientType && e.RecipientName == newEntry.RecipientName)),
            newEntry,
        ];
    }

    protected async Task HandleShareUpdatedAsync(DncShareUpdatedEventArgs args)
    {
        var caller = await GetCallerContextAsync();
        var dto = new UpdateShareDto
        {
            Permission = args.NewPermission,
            MaxDownloads = args.NewMaxDownloads,
            ExpiresAt = args.NewExpirationDays > 0 ? DateTime.UtcNow.AddDays((double)args.NewExpirationDays) : null,
            LinkPassword = args.RemovePassword ? "" : args.NewPassword
        };

        var result = await ShareService.UpdateShareAsync(args.ShareId, dto, caller);

        // Replace the affected entry so the dialog reflects the persisted state (e.g. HasPassword).
        var idx = _shareDialogShares.FindIndex(s => s.ShareId == args.ShareId);
        if (idx >= 0)
        {
            var recipientName = _shareDialogShares[idx].RecipientName;
            _shareDialogShares = [.. _shareDialogShares.Take(idx), ToEntry(result, recipientName), .. _shareDialogShares.Skip(idx + 1)];
            StateHasChanged();
        }
    }

    protected async Task HandleShareRemovedAsync(Guid shareId)
    {
        var caller = await GetCallerContextAsync();
        await ShareService.DeleteShareAsync(shareId, caller);
        _shareDialogShares = [.. _shareDialogShares.Where(s => s.ShareId != shareId)];
    }

    protected async Task HandlePublicLinkToggledAsync(bool enabled)
    {
        if (_shareTargetNode is null)
            return;

        var caller = await GetCallerContextAsync();

        if (!enabled)
        {
            // Deleting the public link is the dialog's own responsibility now (toggled off).
            var existing = _shareDialogShares.FirstOrDefault(s => s.RecipientType == "PublicLink");
            if (existing is not null)
            {
                await ShareService.DeleteShareAsync(existing.ShareId, caller);
                _shareDialogShares = [.. _shareDialogShares.Where(s => s.ShareId != existing.ShareId)];
            }

            return;
        }

        var dto = new CreateShareDto
        {
            ShareType = "PublicLink",
            Permission = "Read"
        };

        var result = await ShareService.CreateShareAsync(_shareTargetNode.Id, dto, caller);

        // Re-supply the dialog with the real server-created public link share.
        _shareDialogShares =
        [
            .. _shareDialogShares.Where(s => s.RecipientType != "PublicLink"),
            ToEntry(result, "Public Link"),
        ];
    }

    // ── Share-dialog helpers ────────────────────────────────────────────────

    /// <summary>Maps server shares to dialog entries, resolving recipient display names.</summary>
    private async Task<List<DncShareEntry>> MapSharesToEntriesAsync(IReadOnlyList<FileShareDto> shares)
    {
        var userNames = await ResolveUserNamesAsync(shares);
        var entries = new List<DncShareEntry>(shares.Count);

        foreach (var share in shares)
        {
            entries.Add(ToEntry(share, await ResolveRecipientNameAsync(share, userNames)));
        }

        return entries;
    }

    /// <summary>Batch-resolves display names for user shares.</summary>
    private async Task<IReadOnlyDictionary<Guid, string>> ResolveUserNamesAsync(IEnumerable<FileShareDto> shares)
    {
        var ids = shares
            .Where(s => s.ShareType == "User" && s.SharedWithUserId is not null)
            .Select(s => s.SharedWithUserId!.Value)
            .Distinct()
            .ToArray();

        if (ids.Length == 0)
        {
            return new Dictionary<Guid, string>();
        }

        try
        {
            return await UserDirectory.GetDisplayNamesAsync(ids);
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "Failed to resolve display names for {Count} users", ids.Length);
            return new Dictionary<Guid, string>();
        }
    }

    /// <summary>Resolves a share's recipient to a display name (user/team/group).</summary>
    private async Task<string> ResolveRecipientNameAsync(FileShareDto share, IReadOnlyDictionary<Guid, string> userNames)
    {
        if (share.ShareType == "PublicLink")
        {
            return "Public Link";
        }

        if (share.ShareType == "User" && share.SharedWithUserId is { } userId)
        {
            return userNames.TryGetValue(userId, out var name) ? name : $"{userId:N}"[..8];
        }

        if (share.ShareType == "Team" && share.SharedWithTeamId is { } teamId)
        {
            try
            {
                var team = await TeamDirectory.GetTeamAsync(teamId);
                if (team is not null)
                {
                    return team.Name;
                }
            }
            catch (Exception ex)
            {
                Logger.LogWarning(ex, "Failed to resolve team name for {TeamId}", teamId);
            }

            return $"{teamId:N}"[..8];
        }

        if (share.ShareType == "Group" && share.SharedWithGroupId is { } groupId)
        {
            try
            {
                var group = await GroupDirectory.GetGroupAsync(groupId);
                if (group is not null)
                {
                    return group.Name;
                }
            }
            catch (Exception ex)
            {
                Logger.LogWarning(ex, "Failed to resolve group name for {GroupId}", groupId);
            }

            return $"{groupId:N}"[..8];
        }

        return share.SharedWithUserId is { } fallbackUserId ? $"{fallbackUserId:N}"[..8] : "Unknown";
    }

    /// <summary>Converts a server share DTO into a dialog entry.</summary>
    private DncShareEntry ToEntry(FileShareDto share, string recipientName)
    {
        return new DncShareEntry
        {
            ShareId = share.Id,
            RecipientName = recipientName,
            RecipientType = share.ShareType,
            Permission = share.Permission,
            LinkUrl = share.LinkToken is null
                ? null
                : $"{Navigation.BaseUri.TrimEnd('/')}/s/{share.LinkToken}",
            HasPassword = share.HasPassword,
            DownloadCount = share.DownloadCount,
            MaxDownloads = share.MaxDownloads,
            ExpiresAt = share.ExpiresAt,
            CreatedAt = share.CreatedAt,
            Note = share.Note,
        };
    }

    protected void ShowPreview(FileNodeViewModel node, bool startEditing = false)
    {
        _previewFromGallery = false;
        _previewNode = node;
        _previewStartEditing = startEditing;
        _showPreview = true;
    }

    /// <summary>Opens the full-screen preview for an image selected in the gallery view.</summary>
    protected void OpenGalleryImage(FileNodeViewModel node)
    {
        _previewFromGallery = true;
        _previewStartEditing = false;
        _previewNode = node;
        _showPreview = true;
    }

    protected void HidePreview()
    {
        _showPreview = false;
        _previewFromGallery = false;
        _previewStartEditing = false;
    }

    /// <summary>Toggles slideshow auto-advance for images opened from the gallery view.</summary>
    protected void ToggleGallerySlideshow()
    {
        if (GalleryImages.Count < 2)
            return;

        _gallerySlideshow = !_gallerySlideshow;
    }

    /// <summary>Opens the delete confirmation dialog for an image in the gallery view.</summary>
    protected void HandleGalleryDelete(FileNodeViewModel node)
    {
        OpenDeleteConfirmation([node.Id]);
    }

    /// <summary>Opens the delete confirmation for the previewed image, keeping the image viewer open.</summary>
    protected void HandlePreviewDelete(FileNodeViewModel node)
    {
        OpenDeleteConfirmation([node.Id]);
    }

    /// <summary>Marks a gallery thumbnail as failed so the tile falls back to the full-size content URL.</summary>
    protected void HandleGalleryThumbError(FileNodeViewModel node)
    {
        if (node.ThumbnailFailed)
            return;

        node.ThumbnailFailed = true;
        StateHasChanged();
    }

    /// <summary>
    /// Returns the image URL for a gallery tile — the cached thumbnail when available,
    /// falling back to the full-size content URL after a thumbnail load failure.
    /// </summary>
    protected string GetGalleryImageUrl(FileNodeViewModel node)
    {
        var baseUrl = string.IsNullOrWhiteSpace(ApiBaseUrl) ? string.Empty : ApiBaseUrl.TrimEnd('/');

        if (node.ThumbnailFailed)
        {
            var version = node.CurrentVersion > 0 ? node.CurrentVersion : 1;
            return $"{baseUrl}/api/v1/files/{node.Id}/content?v={version}";
        }

        return $"{baseUrl}/api/v1/files/{node.Id}/thumbnail?size=medium";
    }

    /// <summary>Closes the preview and opens the share dialog for the given node.</summary>
    protected async Task HandlePreviewShare(FileNodeViewModel node)
    {
        HidePreview();
        await ShowShareDialogAsync(node);
    }

    /// <summary>Closes the preview and triggers a download for the given node.</summary>
    protected async Task HandlePreviewDownload(FileNodeViewModel node)
    {
        HidePreview();
        await DownloadNodeAsync(node);
    }

    /// <summary>Opens the comments panel from file preview.</summary>
    protected async Task HandlePreviewComments(FileNodeViewModel node)
    {
        await HandleContextComments(node.Id);
    }

    /// <summary>Closes the editor and triggers file download for the current editor node.</summary>
    protected async Task HandleEditorDownload()
    {
        var node = _editorNode;
        HideDocumentEditor();

        if (node is not null)
        {
            await DownloadNodeAsync(node);
        }
    }

    protected void ShowDocumentEditor(FileNodeViewModel node)
    {
        _editorNode = node;
        _showDocumentEditor = true;
    }

    protected bool CanOpenInDocumentEditor(FileNodeViewModel node) =>
        node.NodeType == "File" && !node.IsReadOnly && CanOpenInDocumentEditor(node.Name);

    /// <summary>
    /// True when the node can be opened in the built-in plain-text editor: a writable, non-Markdown
    /// text file. Binary files are never offered to the text editor, even when Collabora is not
    /// installed.
    /// </summary>
    protected bool CanOpenInTextEditor(FileNodeViewModel node) => TextFileTypes.IsEditableTextFile(node);

    /// <summary>True when the node is a writable Markdown file (the markdown editor's domain).</summary>
    protected bool CanOpenInMarkdownEditor(FileNodeViewModel node) =>
        node.NodeType == "File"
        && !node.IsReadOnly
        && TextFileTypes.IsMarkdown(node.Name, node.MimeType);

    /// <summary>Opens the full-screen plain-text editor modal for the node.</summary>
    protected void ShowTextFileEditor(FileNodeViewModel node)
    {
        _textFileEditorNode = node;
        _showTextFileEditor = true;
    }

    /// <summary>Hands a text file from the preview modal to the dedicated text editor.</summary>
    protected void HandlePreviewEditInTextFile(FileNodeViewModel node)
    {
        HidePreview();
        ShowTextFileEditor(node);
    }

    /// <summary>Closes the plain-text editor modal.</summary>
    protected void HideTextFileEditor()
    {
        _showTextFileEditor = false;
        _textFileEditorNode = null;
    }

    /// <summary>Refreshes the listing after the plain-text editor saved a new file version.</summary>
    protected async Task HandleTextFileSaved(Guid nodeId)
    {
        await LoadCurrentFolderAsync();
    }

    private bool CanOpenInDocumentEditor(string fileName)
    {
        if (!_isCollaboraConfigured || !_isCollaboraAvailable)
            return false;

        var extension = NormalizeExtension(Path.GetExtension(fileName));
        return !string.IsNullOrWhiteSpace(extension) && _collaboraEditableExtensions.Contains(extension);
    }

    /// <summary>Returns true when the file can be rendered natively (image, text, video, audio, PDF) without Collabora.</summary>
    private static bool CanOpenInNativePreview(FileNodeViewModel node)
    {
        if (node.NodeType != "File")
            return false;

        var mime = node.MimeType;
        if (!string.IsNullOrEmpty(mime))
        {
            if (mime.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
                return true;
            if (mime.StartsWith("video/", StringComparison.OrdinalIgnoreCase))
                return true;
            if (mime.StartsWith("audio/", StringComparison.OrdinalIgnoreCase))
                return true;
            if (mime.StartsWith("text/", StringComparison.OrdinalIgnoreCase))
                return true;
            if (mime.Equals("application/pdf", StringComparison.OrdinalIgnoreCase))
                return true;
            if (mime.Equals("application/json", StringComparison.OrdinalIgnoreCase))
                return true;
            if (mime.Equals("application/xml", StringComparison.OrdinalIgnoreCase))
                return true;
        }

        // Fallback: check extension for common natively previewable types
        var ext = NormalizeExtension(Path.GetExtension(node.Name));
        return ext is "png" or "jpg" or "jpeg" or "gif" or "webp" or "svg" or "bmp" or "ico"
            or "mp4" or "webm" or "ogg" or "ogv"
            or "mp3" or "wav" or "flac" or "aac" or "oga"
            or "pdf"
            or "txt" or "md" or "csv" or "log" or "json" or "xml" or "yaml" or "yml"
            or "html" or "htm" or "css" or "js" or "ts" or "cs" or "py" or "sh" or "bash"
            or "sql" or "ini" or "toml" or "cfg" or "conf" or "env" or "rtf";
    }

    private static bool IsVideoFile(FileNodeViewModel node)
    {
        if (node.NodeType != "File")
            return false;
        var mime = node.MimeType;
        if (!string.IsNullOrEmpty(mime) && mime.StartsWith("video/", StringComparison.OrdinalIgnoreCase))
            return true;
        var ext = NormalizeExtension(Path.GetExtension(node.Name));
        return ext is "mp4" or "webm" or "mkv" or "avi" or "mov" or "wmv" or "flv" or "m4v" or "ogv";
    }

    private static bool IsMusicFile(FileNodeViewModel node)
    {
        if (node.NodeType != "File")
            return false;
        var mime = node.MimeType;
        if (!string.IsNullOrEmpty(mime) && mime.StartsWith("audio/", StringComparison.OrdinalIgnoreCase))
            return true;
        var ext = NormalizeExtension(Path.GetExtension(node.Name));
        return ext is "mp3" or "wav" or "flac" or "aac" or "oga" or "ogg" or "opus" or "m4a" or "wma" or "alac";
    }

    private async Task<bool> IsVideoModuleAvailableAsync()
    {
        if (_isVideoModuleAvailable.HasValue)
            return _isVideoModuleAvailable.Value;
        try
        {
            var result = await Http.GetFromJsonAsync<ModuleAvailabilityResponse>(
                "api/v1/core/modules/dotnetcloud.video/available");
            _isVideoModuleAvailable = result?.Data?.Installed ?? false;
        }
        catch
        {
            _isVideoModuleAvailable = false;
        }
        return _isVideoModuleAvailable.Value;
    }

    private async Task<bool> IsMusicModuleAvailableAsync()
    {
        if (_isMusicModuleAvailable.HasValue)
            return _isMusicModuleAvailable.Value;
        try
        {
            var result = await Http.GetFromJsonAsync<ModuleAvailabilityResponse>(
                "api/v1/core/modules/dotnetcloud.music/available");
            _isMusicModuleAvailable = result?.Data?.Installed ?? false;
        }
        catch
        {
            _isMusicModuleAvailable = false;
        }
        return _isMusicModuleAvailable.Value;
    }

    protected void HideDocumentEditor()
    {
        _showDocumentEditor = false;
        _editorNode = null;
    }

    /// <summary>Sets the active sort column; toggles direction when already active.</summary>
    protected void SetSort(string column)
    {
        if (_sortColumn == column)
            _sortAscending = !_sortAscending;
        else
        {
            _sortColumn = column;
            _sortAscending = column != "Date";
        }
    }

    /// <summary>Returns the CSS class for a list-view sort header (active/inactive).</summary>
    protected string SortHeaderClass(string column) =>
        _sortColumn == column ? "sort-header--active" : string.Empty;

    /// <summary>Returns the sort direction indicator (▲/▼) for a column header.</summary>
    protected string SortIndicator(string column) =>
        _sortColumn != column ? string.Empty : _sortAscending ? "▲" : "▼";

    protected void ToggleViewMode()
    {
        _viewMode = _viewMode switch
        {
            ViewMode.Grid => ViewMode.List,
            ViewMode.List => ViewMode.Gallery,
            _ => ViewMode.Grid
        };
    }

    protected void PreviousPage() { if (_currentPage > 1) _currentPage--; }
    protected void NextPage() { if (_currentPage < TotalPages) _currentPage++; }

    protected string GetViewToggleLabel() => _viewMode switch
    {
        ViewMode.Grid => "List",
        ViewMode.List => "Gallery",
        _ => "Grid"
    };

    /// <summary>Material icon for the view-mode toggle button (the mode it switches to).</summary>
    protected string GetViewToggleIcon() => _viewMode switch
    {
        ViewMode.Grid => "view_list",
        ViewMode.List => "photo_library",
        _ => "grid_view"
    };

    protected string GetFilesContainerClass() =>
        _viewMode == ViewMode.List ? "files-list" : "files-grid";

    protected static string GetNodeIcon(FileNodeViewModel node)
    {
        if (!string.IsNullOrEmpty(node.IconName))
            return node.IconName!;
        if (node.NodeType == "Folder")
            return "folder";
        return GetFileIcon(node.MimeType);
    }

    /// <summary>
    /// True when the node is a synthetic cross-module shortcut (a shared item surfaced under
    /// a module folder in the virtual "Shared With Me" tree) that opens in its owning module.
    /// </summary>
    private static bool IsCrossModuleShortcut(FileNodeViewModel node)
        => node.IsVirtual && !string.IsNullOrEmpty(node.DeepLinkUrl);

    protected static string GetFileIcon(string? mimeType)
    {
        if (mimeType is null)
            return "description";
        if (mimeType.StartsWith("image/"))
            return "image";
        if (mimeType.StartsWith("video/"))
            return "movie";
        if (mimeType.StartsWith("audio/"))
            return "music_note";
        if (mimeType.StartsWith("text/"))
            return "text_snippet";
        if (mimeType == "application/pdf")
            return "picture_as_pdf";
        if (mimeType.Contains("spreadsheet") || mimeType.Contains("excel"))
            return "table_chart";
        if (mimeType.Contains("presentation") || mimeType.Contains("powerpoint"))
            return "slideshow";
        if (mimeType.Contains("document") || mimeType.Contains("word"))
            return "article";
        if (mimeType.Contains("zip") || mimeType.Contains("compressed"))
            return "folder_zip";
        return "description";
    }

    protected static string FormatSize(long bytes) => FileSizeFormatter.Format(bytes);

    /// <summary>
    /// Formats the "image creation time" shown on gallery tiles: the EXIF capture timestamp when
    /// known, otherwise the node's created timestamp, as <c>"MMM d, yyyy · h:mm tt"</c>.
    /// </summary>
    protected string FormatPhotoTimestamp(FileNodeViewModel node)
        => TimeProvider.FormatDateTime(node.CapturedAt ?? node.CreatedAt, "MMM d, yyyy ·");

    /// <summary>
    /// Formats the date shown in a list/grid row's meta line. Images show when the picture was taken
    /// (EXIF capture time when known, otherwise the file's created time, as date and time); all other
    /// files keep showing the last-modified date.
    /// </summary>
    protected string FormatRowDate(FileNodeViewModel node)
        => FilesImageHelper.IsImage(node)
            ? FormatPhotoTimestamp(node)
            : node.UpdatedAt.ToString("MMM d, yyyy");

    // ── Shared item event handlers ─────────────────────────────────────────────

    /// <summary>Handles opening a shared item — fetches the node and shows preview or editor.</summary>
    protected async Task HandleOpenSharedItem(SharedItemViewModel item)
    {
        Logger.LogInformation("[SharedOpen] Opening shared item NodeId={NodeId} Name={Name} Type={Type}",
            item.NodeId, item.NodeName, item.NodeType);
        try
        {
            var caller = await GetCallerContextAsync();
            Logger.LogInformation("[SharedOpen] Caller UserId={UserId}", caller.UserId);

            var nodeDto = await FileService.GetNodeAsync(item.NodeId, caller);
            if (nodeDto is null)
            {
                Logger.LogWarning("[SharedOpen] GetNodeAsync returned null for NodeId={NodeId}", item.NodeId);
                return;
            }

            Logger.LogInformation("[SharedOpen] Got node: {Name} Type={Type}", nodeDto.Name, nodeDto.NodeType);
            var node = ToViewModel(nodeDto);

            if (node.NodeType == "Folder")
            {
                _activeSection = FileSidebarSection.AllFiles;
                _breadcrumbs.Clear();
                _breadcrumbs.Add(new BreadcrumbItem(node.Id, node.Name));
                NavigateToFolder(node.Id);
            }
            else if (TextFileTypes.IsDefaultTextEditorFile(node))
            {
                Logger.LogInformation("[SharedOpen] Opening in text editor");
                ShowTextFileEditor(node);
            }
            else if (CanOpenInNativePreview(node))
            {
                Logger.LogInformation("[SharedOpen] Showing native preview");
                ShowPreview(node);
            }
            else if (CanOpenInDocumentEditor(node))
            {
                Logger.LogInformation("[SharedOpen] Opening in document editor");
                ShowDocumentEditor(node);
            }
            else
            {
                Logger.LogInformation("[SharedOpen] Showing preview");
                ShowPreview(node);
            }
        }
        catch (Exception ex)
        {
            Logger.LogError(ex, "[SharedOpen] Exception opening shared item NodeId={NodeId}", item.NodeId);
        }
    }

    /// <summary>Handles declining (deleting) a share from the SharedWithMe view.</summary>
    protected async Task HandleDeclineShare(SharedItemViewModel item)
    {
        var caller = await GetCallerContextAsync();
        await ShareService.DeleteShareAsync(item.ShareId, caller);
        _sharedWithMeItems.RemoveAll(s => s.ShareId == item.ShareId);
        StateHasChanged();
    }

    /// <summary>Handles managing a share from the SharedByMe view — opens share dialog.</summary>
    protected Task HandleManageShare(SharedItemViewModel item)
    {
        // Could open share dialog for the node
        return Task.CompletedTask;
    }

    /// <summary>Handles revoking a share from the SharedByMe view.</summary>
    protected async Task HandleRevokeShare(SharedItemViewModel item)
    {
        var caller = await GetCallerContextAsync();
        await ShareService.DeleteShareAsync(item.ShareId, caller);
        _sharedByMeItems.RemoveAll(s => s.ShareId == item.ShareId);
        StateHasChanged();
    }

    /// <summary>Handles inline permission change from the SharedByMe view.</summary>
    protected async Task HandleSharePermissionChanged(SharePermissionChangedEventArgs args)
    {
        var caller = await GetCallerContextAsync();
        await ShareService.UpdateShareAsync(args.ShareId, new UpdateShareDto { Permission = args.NewPermission }, caller);
    }

    /// <summary>Handles copying a public link from the SharedByMe view.</summary>
    protected async Task HandleCopyShareLink(SharedItemViewModel item)
    {
        if (!string.IsNullOrEmpty(item.LinkUrl))
        {
            await Js.InvokeVoidAsync("navigator.clipboard.writeText", item.LinkUrl);
        }
    }

    private async Task LoadCurrentFolderAsync()
    {
        _isLoading = true;
        StateHasChanged();

        try
        {
            var caller = await GetCallerContextAsync();

            _currentFolderIsReadOnly = _currentFolderId.HasValue
                && (await FileService.GetNodeAsync(_currentFolderId.Value, caller))?.IsReadOnly == true;

            var nodes = _currentFolderId.HasValue
                ? await FileService.ListChildrenAsync(_currentFolderId.Value, caller)
                : await FileService.ListRootAsync(caller);

            _nodes = nodes.Select(ToViewModel).ToList();

            // Fetch comment counts for all visible nodes in a single query
            var nodeIds = _nodes.Select(n => n.Id).ToList();
            if (nodeIds.Count > 0)
            {
                var counts = await CommentService.GetCommentCountsAsync(nodeIds, caller);
                foreach (var node in _nodes)
                {
                    if (counts.TryGetValue(node.Id, out var count))
                        node.CommentCount = count;
                }
            }
        }
        catch
        {
            _nodes = [];
        }
        finally
        {
            _isLoading = false;
            StateHasChanged();
        }
    }

    private async Task LoadFavoritesAsync()
    {
        _isLoading = true;
        StateHasChanged();

        try
        {
            var caller = await GetCallerContextAsync();
            var nodes = await FileService.ListFavoritesAsync(caller);
            _nodes = nodes.Select(ToViewModel).ToList();
        }
        catch
        {
            _nodes = [];
        }
        finally
        {
            _isLoading = false;
            StateHasChanged();
        }
    }

    private async Task LoadRecentAsync()
    {
        _isLoading = true;
        StateHasChanged();

        try
        {
            var caller = await GetCallerContextAsync();
            var nodes = await FileService.ListRecentAsync(50, caller);
            _nodes = nodes.Select(ToViewModel).ToList();
        }
        catch
        {
            _nodes = [];
        }
        finally
        {
            _isLoading = false;
            StateHasChanged();
        }
    }

    private async Task LoadSharedWithMeAsync()
    {
        _isLoadingSharedItems = true;
        StateHasChanged();

        try
        {
            var caller = await GetCallerContextAsync();
            var shares = await ShareService.GetSharedWithMeAsync(caller);

            var userIds = shares.Select(s => s.CreatedByUserId).Distinct().ToList();
            var nameMap = await ResolveUserNamesAsync(userIds);

            _sharedWithMeItems = shares.Select(s => new SharedItemViewModel
            {
                ShareId = s.Id,
                NodeId = s.FileNodeId,
                NodeName = s.NodeName ?? "Unknown",
                NodeType = s.NodeType,
                Size = s.Size,
                MimeType = s.MimeType,
                ShareType = s.ShareType,
                Permission = s.Permission,
                SharedByName = nameMap.GetValueOrDefault(s.CreatedByUserId, s.CreatedByUserId.ToString()),
                SharedAt = s.CreatedAt,
                ExpiresAt = s.ExpiresAt,
                DownloadCount = s.DownloadCount,
                MaxDownloads = s.MaxDownloads
            }).ToList();
        }
        catch
        {
            _sharedWithMeItems = [];
        }
        finally
        {
            _isLoadingSharedItems = false;
        }
    }

    private async Task LoadSharedByMeAsync()
    {
        _isLoadingSharedItems = true;
        StateHasChanged();

        try
        {
            var caller = await GetCallerContextAsync();
            var shares = await ShareService.GetSharedByMeAsync(caller);

            var userIds = shares
                .Where(s => s.SharedWithUserId.HasValue)
                .Select(s => s.SharedWithUserId!.Value)
                .Distinct()
                .ToList();
            var nameMap = await ResolveUserNamesAsync(userIds);

            _sharedByMeItems = shares.Select(s => new SharedItemViewModel
            {
                ShareId = s.Id,
                NodeId = s.FileNodeId,
                NodeName = s.NodeName ?? "Unknown",
                NodeType = s.NodeType,
                Size = s.Size,
                MimeType = s.MimeType,
                ShareType = s.ShareType,
                Permission = s.Permission,
                SharedWithName = s.SharedWithUserId.HasValue
                    ? nameMap.GetValueOrDefault(s.SharedWithUserId.Value, s.SharedWithUserId.Value.ToString())
                    : "Public Link",
                SharedAt = s.CreatedAt,
                ExpiresAt = s.ExpiresAt,
                LinkUrl = s.LinkToken is not null ? $"{Navigation.BaseUri.TrimEnd('/')}/s/{s.LinkToken}" : null,
                DownloadCount = s.DownloadCount,
                MaxDownloads = s.MaxDownloads
            }).ToList();
        }
        catch
        {
            _sharedByMeItems = [];
        }
        finally
        {
            _isLoadingSharedItems = false;
        }
    }

    private async Task<Dictionary<Guid, string>> ResolveUserNamesAsync(IReadOnlyList<Guid> userIds)
    {
        var map = new Dictionary<Guid, string>();
        foreach (var id in userIds)
        {
            var user = await UserManagementService.GetUserAsync(id);
            if (user is not null)
            {
                map[id] = user.DisplayName;
            }
        }
        return map;
    }

    private async Task LoadCollaboraCapabilitiesAsync()
    {
        // Await the async read. Reading ICollaboraSettingsProvider.Current here is a blocking
        // sync-over-async call on the provider's semaphore that runs on the Blazor circuit dispatcher;
        // a few concurrent page loads then starve the ThreadPool so the semaphore holder's continuation
        // never runs, which wedges every Files page load until the process is restarted.
        var options = await CollaboraSettings.GetAsync();
        _isCollaboraConfigured = options.Enabled &&
                                (!string.IsNullOrWhiteSpace(options.ServerUrl) || options.UseBuiltInCollabora);

        var preferredOrder = new[] { "docx", "xlsx", "pptx", "odt", "ods", "odp" };

        if (_isCollaboraConfigured)
        {
            try
            {
                var discovery = await CollaboraDiscoveryService.DiscoverAsync();
                _isCollaboraAvailable = discovery.IsAvailable;

                if (_isCollaboraAvailable)
                {
                    _collaboraEditableExtensions = discovery.Actions
                        .Where(a => string.Equals(a.Action, "edit", StringComparison.OrdinalIgnoreCase)
                                    || string.Equals(a.Action, "view", StringComparison.OrdinalIgnoreCase))
                        .Select(a => NormalizeExtension(a.Extension))
                        .Where(ext => !string.IsNullOrWhiteSpace(ext))
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .ToHashSet(StringComparer.OrdinalIgnoreCase);

                    // Remove extensions that have native editors — native always wins
                    _collaboraEditableExtensions.ExceptWith(NativeEditorExtensions);
                }
                else
                {
                    _collaboraEditableExtensions = preferredOrder.ToHashSet(StringComparer.OrdinalIgnoreCase);
                }
            }
            catch
            {
                _isCollaboraAvailable = false;
                _collaboraEditableExtensions = preferredOrder.ToHashSet(StringComparer.OrdinalIgnoreCase);
            }
        }
        else
        {
            _isCollaboraAvailable = false;
            _collaboraEditableExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }

        // Build the New File extension list: Collabora-supported (preferred order) + base text extensions
        var ordered = preferredOrder
            .Where(ext => _collaboraEditableExtensions.Contains(ext))
            .Concat(_collaboraEditableExtensions
                .Where(ext => !preferredOrder.Contains(ext, StringComparer.OrdinalIgnoreCase))
                .OrderBy(ext => ext, StringComparer.OrdinalIgnoreCase))
            .Concat(BaseFileExtensions
                .Where(ext => !_collaboraEditableExtensions.Contains(ext)));

        _supportedNewFileExtensions = [.. ordered.Distinct(StringComparer.OrdinalIgnoreCase)];

        // Collabora-only extensions for the document row (excludes base text types)
        _collaboraNewFileExtensions = [.. _supportedNewFileExtensions
            .Where(ext => _collaboraEditableExtensions.Contains(ext))];

        if (_collaboraNewFileExtensions.Count > 0 && !_collaboraNewFileExtensions.Contains(_selectedDocumentExtension, StringComparer.OrdinalIgnoreCase))
            _selectedDocumentExtension = _collaboraNewFileExtensions[0];
    }

    private string EnsureUniqueFileName(string fileName)
    {
        var existingNames = _nodes.Select(n => n.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (!existingNames.Contains(fileName))
            return fileName;

        var extension = Path.GetExtension(fileName);
        var baseName = Path.GetFileNameWithoutExtension(fileName);
        var suffix = 1;
        var candidate = $"{baseName} ({suffix}){extension}";

        while (existingNames.Contains(candidate))
        {
            suffix++;
            candidate = $"{baseName} ({suffix}){extension}";
        }

        return candidate;
    }

    private static string BuildFileName(string name, string extension)
    {
        var normalizedName = name.Trim();
        var normalizedExtension = NormalizeExtension(extension);

        if (string.IsNullOrWhiteSpace(normalizedExtension))
            return normalizedName;

        return normalizedName.EndsWith($".{normalizedExtension}", StringComparison.OrdinalIgnoreCase)
            ? normalizedName
            : $"{normalizedName}.{normalizedExtension}";
    }

    private static string NormalizeExtension(string? extension) =>
        extension?.Trim().TrimStart('.').ToLowerInvariant() ?? string.Empty;

    // Uses the shared guesser so every format the New Document list can offer (the whole
    // Collabora discovery set) gets its real MIME type instead of falling back to text/plain.
    private static string GetMimeType(string extension) =>
        MimeTypeGuesser.FromExtension(extension) ?? "text/plain";

    private async Task<CallerContext> GetCallerContextAsync()
    {
        var state = await AuthenticationStateProvider.GetAuthenticationStateAsync();
        var user = state.User;

        var userIdClaim = user.FindFirst(ClaimTypes.NameIdentifier)?.Value
            ?? user.FindFirst("sub")?.Value;

        if (!Guid.TryParse(userIdClaim, out var userId))
        {
            throw new InvalidOperationException("Authenticated user id claim is missing or invalid.");
        }

        var roles = user.FindAll(ClaimTypes.Role).Select(c => c.Value).ToList();
        return new CallerContext(userId, roles, CallerType.User);
    }

    private async Task DownloadNodeAsync(FileNodeViewModel node)
    {
        if (!string.Equals(node.NodeType, "File", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var effectiveUserId = UserId;
        if (effectiveUserId == Guid.Empty)
        {
            effectiveUserId = (await GetCallerContextAsync()).UserId;
        }

        var baseUrl = string.IsNullOrWhiteSpace(ApiBaseUrl)
            ? string.Empty
            : ApiBaseUrl.TrimEnd('/');

        var downloadUrl =
            $"{baseUrl}/api/v1/files/{node.Id}/download?userId={Uri.EscapeDataString(effectiveUserId.ToString())}";

        // forceLoad ensures a real browser navigation, which allows large file downloads.
        Navigation.NavigateTo(downloadUrl, forceLoad: true);
    }

    private static FileNodeViewModel ToViewModel(FileNodeDto dto)
    {
        return new FileNodeViewModel
        {
            Id = dto.Id,
            Name = dto.Name,
            NodeType = dto.NodeType,
            MimeType = dto.MimeType,
            Size = dto.Size,
            TotalSize = dto.TotalSize,
            ParentId = dto.ParentId,
            IsFavorite = dto.IsFavorite,
            UpdatedAt = dto.UpdatedAt,
            CreatedAt = dto.CreatedAt,
            CapturedAt = dto.CapturedAt,
            CurrentVersion = dto.CurrentVersion,
            Tags = dto.Tags.Select(t => new FileTagViewModel
            {
                Id = t.Id,
                Name = t.Name,
                Color = t.Color,
                FileCount = 0
            }).ToList(),
            IsVirtual = dto.IsVirtual,
            IsReadOnly = dto.IsReadOnly,
            IsDefaultContent = dto.IsDefaultContent,
            VirtualSourceKind = dto.VirtualSourceKind,
            VirtualSourceId = dto.VirtualSourceId,
            VirtualRelativePath = dto.VirtualRelativePath,
            ModuleId = dto.ModuleId,
            ExternalId = dto.ExternalId,
            ModuleAvailability = dto.ModuleAvailability,
            ModuleDisplayName = dto.ModuleDisplayName,
            ModuleAvailabilityMessage = dto.ModuleAvailabilityMessage,
            ModuleOpenUrl = dto.ModuleOpenUrl,
            OpenWithModuleId = dto.OpenWithModuleId,
            OpenWithModuleName = dto.OpenWithModuleName,
            OpenWithUrl = dto.OpenWithUrl,
            EntityType = dto.EntityType,
            SourceEntityId = dto.SourceEntityId,
            DeepLinkUrl = dto.DeepLinkUrl,
            IconName = dto.IconName,
        };
    }

    private void UpdateNodeCommentCount(Guid nodeId, int count)
    {
        var node = _nodes.FirstOrDefault(n => n.Id == nodeId);
        if (node is not null)
            node.CommentCount = count;
    }

    private sealed record ModuleAvailabilityData(bool Installed);
    private sealed record ModuleAvailabilityResponse(bool Success, ModuleAvailabilityData? Data);

    /// <summary>Result returned by the JS ZIP download helper.</summary>
    private sealed class ZipDownloadResult
    {
        [System.Text.Json.Serialization.JsonPropertyName("ok")]
        public bool Ok { get; set; }

        [System.Text.Json.Serialization.JsonPropertyName("code")]
        public string? Code { get; set; }

        [System.Text.Json.Serialization.JsonPropertyName("message")]
        public string? Message { get; set; }
    }
}
