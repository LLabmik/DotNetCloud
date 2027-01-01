using System.Security.Cryptography;
using DotNetCloud.Core.Capabilities;
using DotNetCloud.Modules.Sdk.Api;

namespace DotNetCloud.Modules.Sdk.Testing;

/// <summary>
/// In-memory <see cref="Api.IDncModuleApi"/> for module unit tests.
/// </summary>
/// <remarks>
/// Module code that depends on <see cref="Api.IDncModuleApi"/> can be exercised without a core
/// process, a database or a credential. Every call is recorded so a test can assert what the module
/// asked the platform to do, and the user directory is configurable so identity-dependent branches
/// are easy to cover.
/// </remarks>
public sealed class InMemoryDncModuleApi : Api.IDncModuleApi
{
    private readonly Dictionary<string, string> _settings = new(StringComparer.Ordinal);

    /// <summary>Gets or sets the user every call is acting for.</summary>
    public DncCurrentUserUser CurrentUser { get; set; } =
        new DncCurrentUserUser(Guid.CreateVersion7().ToString(), "Test User", "test@example.com", "en-US", "UTC", ["User"]);

    /// <summary>Gets the users the module can look up, keyed by id.</summary>
    public Dictionary<string, Api.DncModuleUser> Users { get; } = new(StringComparer.Ordinal);

    /// <summary>Gets the notifications the module sent.</summary>
    public List<Api.DncNotification> Notifications { get; } = [];

    /// <summary>Gets the events the module published, as (type, payload) pairs.</summary>
    public List<(string EventType, string PayloadJson)> PublishedEvents { get; } = [];

    /// <summary>Gets the search-index submissions, as (entity id, removed) pairs.</summary>
    public List<(string EntityId, bool Removed)> SearchSubmissions { get; } = [];

    /// <summary>Gets the audit entries the module wrote.</summary>
    public List<(AuditAction Action, string EntityType, Guid EntityId, string? Description)> AuditEntries { get; } = [];

    /// <summary>Gets or sets a value indicating whether published events are accepted.</summary>
    public bool AcceptEvents { get; set; } = true;

    /// <summary>Gets the simulated file tree, keyed by node id.</summary>
    public Dictionary<string, Api.DncFileNode> Files { get; } = new(StringComparer.Ordinal);

    /// <summary>Gets the content of the simulated files, keyed by node id.</summary>
    public Dictionary<string, byte[]> FileContents { get; } = new(StringComparer.Ordinal);

    /// <summary>Gets the uploads the module performed, as (parent, name, content) tuples.</summary>
    public List<(string? ParentId, string FileName, byte[] Content)> UploadedFiles { get; } = [];

    /// <summary>Gets the node ids the module deleted.</summary>
    public List<string> DeletedFiles { get; } = [];

    /// <summary>Gets the folders the module created, as (parent id, name) pairs.</summary>
    public List<(string? ParentId, string Name)> CreatedFolders { get; } = [];

    /// <summary>Gets the module-owned file nodes the module created, as (parent, name, mime, external id) tuples.</summary>
    public List<(string? ParentId, string FileName, string MimeType, string ExternalId)> CreatedModuleFiles { get; } = [];

    /// <summary>Gets the module file updates applied by the module.</summary>
    public List<(string NodeId, string? FileName, string? MimeType, string? ExternalId)> UpdatedModuleFiles { get; } = [];

    /// <summary>Gets the module file shares the module created.</summary>
    public List<Api.DncModuleFileShare> ModuleFileShares { get; } = [];

    /// <summary>Gets the simulated anonymous share links, keyed by share id.</summary>
    public Dictionary<string, Api.DncAnonymousShareLink> AnonymousShares { get; } = new(StringComparer.Ordinal);

    /// <summary>Gets or sets the simulated owning module id for anonymous shares.</summary>
    public string ModuleIdForShares { get; set; } = "org.example.test";

    /// <summary>Gets or sets the simulated owning module id.</summary>
    public string ModuleIdForFiles { get; set; } = "org.example.test";

    /// <summary>Gets the teams the acting user can see, keyed by team id.</summary>
    public Dictionary<string, Api.DncTeam> Teams { get; } = new(StringComparer.Ordinal);

    /// <summary>Gets the media-library sources the module persisted.</summary>
    public List<Api.DncMediaLibrarySource> MediaSources { get; } = [];

    /// <summary>Gets the folders the source picker can list, keyed by node id.</summary>
    public Dictionary<string, Api.DncMediaLibraryFolder> MediaFolders { get; } = new(StringComparer.Ordinal);

    /// <summary>Gets or sets the status returned for the last started scan.</summary>
    public Api.DncMediaScanStatus? MediaScanStatus { get; set; }

    /// <summary>Gets or sets the count returned by the not-in-sources query.</summary>
    public int MediaItemsNotInSources { get; set; }

    /// <summary>Gets or sets the number of items the prune call reports as removed.</summary>
    public int MediaItemsPruned { get; set; }

    /// <summary>Gets the scan ids the module started.</summary>
    public List<string> StartedScans { get; } = [];

    /// <summary>Gets the scan ids the module cancelled.</summary>
    public List<string> CancelledScans { get; } = [];

    /// <summary>Gets the administration operation requests the module sent.</summary>
    public List<Api.DncAdminOperationRequest> AdminOperationRequests { get; } = [];

    /// <summary>Gets or sets the handler that answers administration operation requests.</summary>
    public Func<Api.DncAdminOperationRequest, Api.DncAdminOperationResult>? AdminOperationHandler { get; set; }

    /// <inheritdoc />
    public Task<Api.DncCurrentUser> GetCurrentUserAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(new Api.DncCurrentUser(
            CurrentUser.UserId,
            CurrentUser.DisplayName,
            CurrentUser.Email,
            CurrentUser.Locale,
            CurrentUser.Timezone,
            CurrentUser.Roles));

    /// <inheritdoc />
    public Task<Api.DncModuleUser?> GetUserAsync(string userId, CancellationToken cancellationToken = default) =>
        Task.FromResult(Users.TryGetValue(userId, out var user) ? user : null);

    /// <inheritdoc />
    public Task<IReadOnlyList<Api.DncModuleUser>> SearchUsersAsync(
        string query,
        int maxResults = 20,
        CancellationToken cancellationToken = default)
    {
        var matches = Users.Values
            .Where(user => user.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase)
                || user.Email.Contains(query, StringComparison.OrdinalIgnoreCase))
            .Take(maxResults)
            .ToArray();

        return Task.FromResult<IReadOnlyList<Api.DncModuleUser>>(matches);
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<Api.DncTeam>> GetTeamsForUserAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<Api.DncTeam>>(
            Teams.Values.OrderBy(team => team.Name, StringComparer.OrdinalIgnoreCase).ToArray());

    /// <inheritdoc />
    public Task<Api.DncTeam?> GetTeamAsync(string teamId, CancellationToken cancellationToken = default) =>
        Task.FromResult(Teams.TryGetValue(teamId, out var team) ? team : null);

    /// <inheritdoc />
    public Task<int> SendNotificationAsync(
        Api.DncNotification notification,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(notification);

        Notifications.Add(notification);
        return Task.FromResult(notification.RecipientUserIds.Count);
    }

    /// <inheritdoc />
    public Task<bool> PublishEventAsync(
        string eventType,
        string payloadJson,
        CancellationToken cancellationToken = default)
    {
        if (!AcceptEvents)
        {
            return Task.FromResult(false);
        }

        PublishedEvents.Add((eventType, payloadJson));
        return Task.FromResult(true);
    }

    /// <inheritdoc />
    public Task<bool> SubmitSearchIndexAsync(
        string entityId,
        bool remove = false,
        CancellationToken cancellationToken = default)
    {
        SearchSubmissions.Add((entityId, remove));
        return Task.FromResult(true);
    }

    /// <inheritdoc />
    public Task<string?> GetSettingAsync(string key, CancellationToken cancellationToken = default) =>
        Task.FromResult(_settings.TryGetValue(key, out var value) ? value : null);

    /// <inheritdoc />
    public Task<bool> SetSettingAsync(
        string key,
        string value,
        CancellationToken cancellationToken = default)
    {
        _settings[key] = value;
        return Task.FromResult(true);
    }

    /// <inheritdoc />
    public Task<bool> LogAuditAsync(
        AuditAction action,
        string entityType,
        Guid entityId,
        string? description = null,
        CancellationToken cancellationToken = default)
    {
        AuditEntries.Add((action, entityType, entityId, description));
        return Task.FromResult(true);
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<Api.DncFileNode>> ListFilesAsync(
        string? parentId = null,
        int page = 1,
        int pageSize = 200,
        string? scope = null,
        CancellationToken cancellationToken = default)
    {
        var matches = Files.Values
            .Where(node => string.Equals(node.ParentId, parentId ?? string.Empty, StringComparison.Ordinal))
            .OrderBy(node => node.NodeType == "Folder" ? 0 : 1)
            .ThenBy(node => node.Name, StringComparer.OrdinalIgnoreCase)
            .Skip((Math.Max(page, 1) - 1) * Math.Max(pageSize, 1))
            .Take(Math.Max(pageSize, 1))
            .ToArray();

        return Task.FromResult<IReadOnlyList<Api.DncFileNode>>(matches);
    }

    /// <inheritdoc />
    public Task<Api.DncFileNode?> GetNodeInfoAsync(string nodeId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(nodeId);
        return Task.FromResult(Files.TryGetValue(nodeId, out var node) ? node : null);
    }

    /// <inheritdoc />
    public Task<Stream> DownloadFileAsync(string nodeId, CancellationToken cancellationToken = default)
    {
        if (!FileContents.TryGetValue(nodeId, out var content))
        {
            return Task.FromException<Stream>(new DncModuleApiException(
                "FILE_NOT_FOUND",
                "The simulated file has no content.",
                404));
        }

        return Task.FromResult<Stream>(new MemoryStream(content, writable: false));
    }

    /// <inheritdoc />
    public Task<Api.DncFileExtraction> ExtractFileTextAsync(
        string nodeId,
        int offset = 0,
        int maxChars = 0,
        CancellationToken cancellationToken = default)
    {
        if (!Files.ContainsKey(nodeId))
        {
            return Task.FromResult(new Api.DncFileExtraction(
                false,
                false,
                "The file does not exist.",
                string.Empty,
                0,
                false,
                string.Empty,
                new Dictionary<string, string>()));
        }

        if (FileContents.TryGetValue(nodeId, out var content))
        {
            var text = System.Text.Encoding.UTF8.GetString(content);
            var safeOffset = Math.Max(0, offset);
            var length = maxChars <= 0 ? 8_000 : Math.Min(maxChars, 32_000);
            var slice = safeOffset >= text.Length
                ? string.Empty
                : text.Substring(safeOffset, Math.Min(length, text.Length - safeOffset));
            return Task.FromResult(new Api.DncFileExtraction(
                true,
                true,
                null,
                slice,
                text.Length,
                safeOffset + slice.Length < text.Length,
                "text/plain",
                new Dictionary<string, string>()));
        }

        return Task.FromResult(new Api.DncFileExtraction(
            true,
            false,
            "No extractor supports this file type or extraction failed.",
            string.Empty,
            0,
            false,
            string.Empty,
            new Dictionary<string, string>()));
    }

    /// <inheritdoc />
    public Task<Api.DncFileSheet> ExtractSheetAsync(
        string nodeId,
        string? sheetName = null,
        int fromRow = 1,
        int maxRows = 50,
        int maxColumns = 30,
        CancellationToken cancellationToken = default)
    {
        if (!Files.ContainsKey(nodeId))
        {
            return Task.FromResult(new Api.DncFileSheet(
                false,
                false,
                "The file does not exist.",
                [],
                null,
                [],
                0,
                string.Empty));
        }

        return Task.FromResult(new Api.DncFileSheet(
            true,
            false,
            "The simulated file is not a supported spreadsheet.",
            [],
            null,
            [],
            0,
            Files[nodeId].MimeType ?? string.Empty));
    }

    /// <inheritdoc />
    public Task<Api.DncContentSearchResult> SearchContentAsync(
        string query,
        string? scope = null,
        int page = 1,
        int pageSize = 10,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return Task.FromResult(new Api.DncContentSearchResult(
                false,
                "A non-empty search query is required.",
                0,
                []));
        }

        var matches = Files.Values
            .Where(node => string.Equals(node.NodeType, "File", StringComparison.OrdinalIgnoreCase)
                && node.Name.Contains(query, StringComparison.OrdinalIgnoreCase))
            .Select(node => new Api.DncContentSearchHit(
                node.Id,
                node.Name,
                string.Empty,
                string.Empty,
                1.0,
                node.MimeType ?? string.Empty))
            .ToArray();

        return Task.FromResult(new Api.DncContentSearchResult(true, null, matches.Length, matches));
    }

    /// <inheritdoc />
    public async Task<Api.DncFileNode> UploadFileAsync(
        string? parentId,
        string fileName,
        string contentType,
        Stream content,
        long totalSize = 0,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);

        using var buffer = new MemoryStream();
        await content.CopyToAsync(buffer, cancellationToken);

        var bytes = buffer.ToArray();
        var node = new Api.DncFileNode(
            Guid.CreateVersion7().ToString(),
            fileName,
            "File",
            contentType ?? string.Empty,
            bytes.Length,
            parentId ?? string.Empty,
            DateTimeOffset.UtcNow.ToString("O"));

        Files[node.Id] = node;
        FileContents[node.Id] = bytes;
        UploadedFiles.Add((parentId, fileName, bytes));
        return node;
    }

    /// <inheritdoc />
    public Task DeleteFileAsync(string nodeId, CancellationToken cancellationToken = default)
    {
        Files.Remove(nodeId);
        FileContents.Remove(nodeId);
        DeletedFiles.Add(nodeId);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task<Api.DncFileNode> CreateFolderAsync(
        string? parentId,
        string name,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        var node = new Api.DncFileNode(
            Guid.CreateVersion7().ToString(),
            name,
            "Folder",
            string.Empty,
            0,
            parentId ?? string.Empty,
            DateTimeOffset.UtcNow.ToString("O"));

        Files[node.Id] = node;
        CreatedFolders.Add((parentId, name));
        return Task.FromResult(node);
    }

    /// <inheritdoc />
    public Task<Api.DncFileNode> CreateModuleFileAsync(
        string? parentId,
        string fileName,
        string contentType,
        string externalId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
        ArgumentException.ThrowIfNullOrWhiteSpace(externalId);

        var existing = Files.Values.FirstOrDefault(node =>
            string.Equals(node.ModuleId, ModuleIdForFiles, StringComparison.Ordinal)
            && string.Equals(node.ExternalId, externalId, StringComparison.Ordinal));
        if (existing is not null)
        {
            return Task.FromResult(existing);
        }

        var node = new Api.DncFileNode(
            Guid.CreateVersion7().ToString(),
            fileName,
            "File",
            contentType ?? string.Empty,
            0,
            parentId ?? string.Empty,
            DateTimeOffset.UtcNow.ToString("O"))
        {
            ModuleId = ModuleIdForFiles,
            ExternalId = externalId,
        };

        Files[node.Id] = node;
        CreatedModuleFiles.Add((parentId, fileName, contentType ?? string.Empty, externalId));
        return Task.FromResult(node);
    }

    /// <inheritdoc />
    public Task<Api.DncFileNode?> UpdateModuleFileAsync(
        string nodeId,
        string? fileName = null,
        string? contentType = null,
        string? externalId = null,
        CancellationToken cancellationToken = default)
    {
        UpdatedModuleFiles.Add((nodeId, fileName, contentType, externalId));

        if (!Files.TryGetValue(nodeId, out var existing)
            || !string.Equals(existing.ModuleId, ModuleIdForFiles, StringComparison.Ordinal))
        {
            return Task.FromResult<Api.DncFileNode?>(null);
        }

        var updated = existing with
        {
            Name = fileName ?? existing.Name,
            MimeType = contentType ?? existing.MimeType,
            ExternalId = externalId ?? existing.ExternalId,
        };
        Files[nodeId] = updated;
        return Task.FromResult<Api.DncFileNode?>(updated);
    }

    /// <inheritdoc />
    public Task<Api.DncModuleFileShare> CreateModuleFileShareAsync(
        string nodeId,
        string shareType,
        string sharedWithId,
        string permission = "Read",
        DateTimeOffset? expiresAt = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(nodeId);
        ArgumentException.ThrowIfNullOrWhiteSpace(shareType);
        ArgumentException.ThrowIfNullOrWhiteSpace(sharedWithId);

        if (!Files.TryGetValue(nodeId, out var node)
            || !string.Equals(node.ModuleId, ModuleIdForFiles, StringComparison.Ordinal))
        {
            throw new DncModuleApiException("NOT_FOUND", "The file node was not found.", 404);
        }

        var existingIndex = ModuleFileShares.FindIndex(share =>
            string.Equals(share.NodeId, nodeId, StringComparison.Ordinal)
            && string.Equals(share.ShareType, shareType, StringComparison.OrdinalIgnoreCase)
            && string.Equals(share.SharedWithId, sharedWithId, StringComparison.Ordinal));

        var share = new Api.DncModuleFileShare(
            existingIndex >= 0 ? ModuleFileShares[existingIndex].ShareId : Guid.CreateVersion7().ToString(),
            nodeId,
            shareType,
            sharedWithId,
            permission ?? "Read",
            expiresAt,
            existingIndex >= 0 ? ModuleFileShares[existingIndex].CreatedAt : DateTimeOffset.UtcNow);

        if (existingIndex >= 0)
        {
            ModuleFileShares[existingIndex] = share;
        }
        else
        {
            ModuleFileShares.Add(share);
        }

        return Task.FromResult(share);
    }

    /// <inheritdoc />
    public Task<int> DeleteModuleFileSharesAsync(
        string nodeId,
        string shareType,
        string sharedWithId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(nodeId);
        ArgumentException.ThrowIfNullOrWhiteSpace(shareType);
        ArgumentException.ThrowIfNullOrWhiteSpace(sharedWithId);

        var removed = ModuleFileShares.RemoveAll(share =>
            string.Equals(share.NodeId, nodeId, StringComparison.Ordinal)
            && string.Equals(share.ShareType, shareType, StringComparison.OrdinalIgnoreCase)
            && string.Equals(share.SharedWithId, sharedWithId, StringComparison.Ordinal));

        return Task.FromResult(removed);
    }

    /// <inheritdoc />
    public Task<Api.DncAnonymousShareLink> CreateAnonymousShareAsync(
        string resourceId,
        DateTimeOffset? expiresAt = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(resourceId);

        var shareId = Guid.CreateVersion7().ToString();
        var token = NewShareToken();
        var link = new Api.DncAnonymousShareLink(
            shareId,
            ModuleIdForShares,
            resourceId,
            "viewer",
            token,
            $"/s/{token}",
            DateTimeOffset.UtcNow,
            expiresAt);

        AnonymousShares[shareId] = link;
        return Task.FromResult(link);
    }

    /// <inheritdoc />
    public Task<bool> RevokeAnonymousShareAsync(
        string shareId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(shareId);
        return Task.FromResult(AnonymousShares.Remove(shareId));
    }

    /// <inheritdoc />
    public Task<Api.DncAnonymousShareLink?> RotateAnonymousShareAsync(
        string shareId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(shareId);

        if (!AnonymousShares.TryGetValue(shareId, out var existing))
        {
            return Task.FromResult<Api.DncAnonymousShareLink?>(null);
        }

        var token = NewShareToken();
        var rotated = existing with
        {
            Token = token,
            RelativeUrl = $"/s/{token}",
            IssuedAt = DateTimeOffset.UtcNow,
        };
        AnonymousShares[shareId] = rotated;
        return Task.FromResult<Api.DncAnonymousShareLink?>(rotated);
    }

    private static string NewShareToken() =>
        Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();

    /// <inheritdoc />
    public Task<IReadOnlyList<Api.DncMediaLibrarySource>> GetMediaLibrarySourcesAsync(
        CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<Api.DncMediaLibrarySource>>(MediaSources.ToArray());

    /// <inheritdoc />
    public Task<bool> SetMediaLibrarySourcesAsync(
        IReadOnlyList<Api.DncMediaLibrarySource> sources,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(sources);

        MediaSources.Clear();
        MediaSources.AddRange(sources);
        return Task.FromResult(true);
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<Api.DncMediaLibraryFolder>> ListMediaLibraryFoldersAsync(
        string? parentId = null,
        CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<Api.DncMediaLibraryFolder>>(
            MediaFolders.Values.OrderBy(folder => folder.Name, StringComparer.OrdinalIgnoreCase).ToArray());

    /// <inheritdoc />
    public Task<Api.DncMediaLibraryFolder?> GetMediaLibraryFolderAsync(
        string folderId,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(MediaFolders.TryGetValue(folderId, out var folder) ? folder : null);

    /// <inheritdoc />
    public Task<Api.DncMediaScanStartResult> StartMediaLibraryScanAsync(
        CancellationToken cancellationToken = default)
    {
        if (MediaSources.Count == 0)
        {
            return Task.FromResult(new Api.DncMediaScanStartResult(
                false, null, "No library sources are configured."));
        }

        var scanId = Guid.CreateVersion7().ToString();
        StartedScans.Add(scanId);

        MediaScanStatus ??= new Api.DncMediaScanStatus(
            scanId, Running: false, Canceled: false, Failed: false, ErrorMessage: null,
            Phase: "Complete", CurrentFile: null, FilesDiscovered: 0, FilesProcessed: 0,
            TotalFiles: 0, Imported: 0, FailedCount: 0, Removed: 0, TotalFound: 0,
            Skipped: 0, PercentComplete: 100);

        return Task.FromResult(new Api.DncMediaScanStartResult(true, scanId, null));
    }

    /// <inheritdoc />
    public Task<Api.DncMediaScanStatus?> GetMediaLibraryScanStatusAsync(
        string scanId,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(MediaScanStatus is { } status && string.Equals(status.ScanId, scanId, StringComparison.Ordinal)
            ? status
            : null);

    /// <inheritdoc />
    public Task<bool> CancelMediaLibraryScanAsync(
        string scanId,
        CancellationToken cancellationToken = default)
    {
        CancelledScans.Add(scanId);

        if (MediaScanStatus is { } status && string.Equals(status.ScanId, scanId, StringComparison.Ordinal))
        {
            MediaScanStatus = status with { Running = false, Canceled = true, Phase = "Cancelled" };
        }

        return Task.FromResult(true);
    }

    /// <inheritdoc />
    public Task<Api.DncMediaLibraryOperationResult> CountMediaLibraryItemsNotInSourcesAsync(
        IReadOnlyList<Api.DncMediaLibrarySource> sources,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(new Api.DncMediaLibraryOperationResult(true, MediaItemsNotInSources, null));

    /// <inheritdoc />
    public Task<Api.DncMediaLibraryOperationResult> PruneMediaLibraryItemsNotInSourcesAsync(
        IReadOnlyList<Api.DncMediaLibrarySource> sources,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(new Api.DncMediaLibraryOperationResult(true, MediaItemsPruned, null));

    /// <inheritdoc />
    public Task<Api.DncAdminOperationResult> ExecuteAdminOperationAsync(
        Api.DncAdminOperationRequest request,
        CancellationToken cancellationToken = default)
    {
        AdminOperationRequests.Add(request);

        return Task.FromResult(AdminOperationHandler?.Invoke(request)
            ?? new Api.DncAdminOperationResult(
                false,
                "Forbidden",
                null,
                "Administration operations are not configured."));
    }
}

/// <summary>
/// Mutable shape of the end user a test harness acts for.
/// </summary>
/// <param name="UserId">The user id.</param>
/// <param name="DisplayName">The display name.</param>
/// <param name="Email">The email address.</param>
/// <param name="Locale">The locale.</param>
/// <param name="Timezone">The timezone.</param>
/// <param name="Roles">The roles.</param>
public sealed record DncCurrentUserUser(
    string UserId,
    string DisplayName,
    string Email,
    string Locale,
    string Timezone,
    IReadOnlyList<string> Roles);
