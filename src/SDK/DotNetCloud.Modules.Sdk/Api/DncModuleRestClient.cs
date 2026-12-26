using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using DotNetCloud.Core.Capabilities;
using DotNetCloud.Core.Grpc;

namespace DotNetCloud.Modules.Sdk.Api;

/// <summary>
/// JSON implementation of <see cref="IDncModuleApi"/> over the core's internal module REST facade.
/// </summary>
/// <remarks>
/// The facade accepts exactly the same credential and user assertion as the gRPC surface, and
/// answers with the same stable error codes, so a module backend written in another language is not
/// a second-class citizen. Errors raise <see cref="DncModuleApiException"/> carrying the HTTP status
/// and the core's error code.
/// </remarks>
public sealed class DncModuleRestClient : IDncModuleApi, IDisposable
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly HttpClient _http;
    private readonly string? _userAssertion;

    /// <summary>Initializes a new instance of the <see cref="DncModuleRestClient"/> class.</summary>
    /// <param name="baseAddress">The facade base address (for example <c>https://core:5443/internal/moduleapi/v1/</c>).</param>
    /// <param name="moduleId">The module id.</param>
    /// <param name="moduleToken">The supervisor-issued credential.</param>
    /// <param name="httpClient">Optional pre-configured client (tests, custom handlers).</param>
    /// <param name="userAssertion">Optional end-user assertion to send with every call.</param>
    public DncModuleRestClient(
        Uri baseAddress,
        string moduleId,
        string? moduleToken,
        HttpClient? httpClient = null,
        string? userAssertion = null)
    {
        ArgumentNullException.ThrowIfNull(baseAddress);
        ArgumentException.ThrowIfNullOrWhiteSpace(moduleId);

        _http = httpClient ?? new HttpClient();
        _http.BaseAddress = EnsureTrailingSlash(baseAddress);
        _http.DefaultRequestHeaders.Add(ModuleIdentityMetadata.ModuleIdHeader, moduleId);

        if (!string.IsNullOrEmpty(moduleToken))
        {
            _http.DefaultRequestHeaders.Add(ModuleIdentityMetadata.ModuleTokenHeader, moduleToken);
        }

        _userAssertion = userAssertion;
    }

    /// <summary>
    /// Creates a client from the environment the supervisor provides.
    /// </summary>
    /// <returns>The client.</returns>
    /// <exception cref="InvalidOperationException">
    /// Thrown when the environment does not carry a REST endpoint or a credential.
    /// </exception>
    public static DncModuleRestClient CreateFromEnvironment()
    {
        var environment = ModuleEnvironment.FromEnvironment();

        if (environment.CoreRestEndpoint is null)
        {
            throw new InvalidOperationException(
                $"Environment variable {ModuleEnvironment.CoreRestEndpointVariable} is not set.");
        }

        return new DncModuleRestClient(
            new Uri(environment.CoreRestEndpoint, UriKind.Absolute),
            environment.ModuleId,
            ModuleIdentityMetadata.GetModuleToken());
    }

    /// <inheritdoc />
    public async Task<DncCurrentUser> GetCurrentUserAsync(CancellationToken cancellationToken = default)
    {
        using var response = await SendAsync(HttpMethod.Get, "me", content: null, cancellationToken);

        var me = await ReadAsync<CurrentUserDto>(response, cancellationToken);
        return new DncCurrentUser(
            me.UserId ?? string.Empty,
            me.DisplayName ?? string.Empty,
            me.Email ?? string.Empty,
            me.Locale ?? "en-US",
            me.Timezone ?? "UTC",
            me.Roles ?? []);
    }

    /// <inheritdoc />
    public async Task<DncModuleUser?> GetUserAsync(string userId, CancellationToken cancellationToken = default)
    {
        using var response = await SendAsync(
            HttpMethod.Get, $"users/{Uri.EscapeDataString(userId)}", content: null, cancellationToken);

        var result = await ReadAsync<UserResponseDto>(response, cancellationToken);
        return result.Found && result.User is not null ? ToUser(result.User) : null;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<DncModuleUser>> SearchUsersAsync(
        string query,
        int maxResults = 20,
        CancellationToken cancellationToken = default)
    {
        var path = $"users?query={Uri.EscapeDataString(query)}&limit={maxResults}";
        using var response = await SendAsync(HttpMethod.Get, path, content: null, cancellationToken);

        var result = await ReadAsync<UserListDto>(response, cancellationToken);
        return (result.Users ?? []).Select(ToUser).ToArray();
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<DncTeam>> GetTeamsForUserAsync(CancellationToken cancellationToken = default)
    {
        // /me/teams resolves the acting user server-side, so no user id crosses the wire.
        using var response = await SendAsync(HttpMethod.Get, "me/teams", content: null, cancellationToken);

        var result = await ReadAsync<TeamListDto>(response, cancellationToken);
        return (result.Teams ?? []).Select(ToTeam).ToArray();
    }

    /// <inheritdoc />
    public async Task<DncTeam?> GetTeamAsync(string teamId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(teamId);

        using var response = await SendAsync(
            HttpMethod.Get, $"teams/{Uri.EscapeDataString(teamId)}", content: null, cancellationToken);

        var result = await ReadAsync<TeamResponseDto>(response, cancellationToken);
        return result.Found && result.Team is not null ? ToTeam(result.Team) : null;
    }

    /// <inheritdoc />
    public async Task<int> SendNotificationAsync(
        DncNotification notification,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(notification);

        using var response = await SendAsync(
            HttpMethod.Post,
            "notifications",
            JsonContent.Create(
                new
                {
                    title = notification.Title,
                    body = notification.Body,
                    category = notification.Category,
                    link = notification.Link,
                    recipientUserIds = notification.RecipientUserIds,
                },
                options: Json),
            cancellationToken);

        var result = await ReadAsync<NotificationResponseDto>(response, cancellationToken);
        return result.DeliveredCount;
    }

    /// <inheritdoc />
    public async Task<bool> PublishEventAsync(
        string eventType,
        string payloadJson,
        CancellationToken cancellationToken = default)
    {
        using var response = await SendAsync(
            HttpMethod.Post,
            "events",
            JsonContent.Create(new { eventType, payloadJson }, options: Json),
            cancellationToken);

        var result = await ReadAsync<SuccessDto>(response, cancellationToken);
        return result.Success;
    }

    /// <inheritdoc />
    public async Task<bool> SubmitSearchIndexAsync(
        string entityId,
        bool remove = false,
        CancellationToken cancellationToken = default)
    {
        using var response = await SendAsync(
            HttpMethod.Post,
            "search/index",
            JsonContent.Create(new { entityId, action = remove ? 1 : 0 }, options: Json),
            cancellationToken);

        var result = await ReadAsync<SuccessDto>(response, cancellationToken);
        return result.Success;
    }

    /// <inheritdoc />
    public async Task<string?> GetSettingAsync(string key, CancellationToken cancellationToken = default)
    {
        using var response = await SendAsync(
            HttpMethod.Get, $"settings/{Uri.EscapeDataString(key)}", content: null, cancellationToken);

        var result = await ReadAsync<SettingDto>(response, cancellationToken);
        return result.Found ? result.Value : null;
    }

    /// <inheritdoc />
    public async Task<bool> SetSettingAsync(
        string key,
        string value,
        CancellationToken cancellationToken = default)
    {
        using var response = await SendAsync(
            HttpMethod.Put,
            $"settings/{Uri.EscapeDataString(key)}",
            JsonContent.Create(new { value }, options: Json),
            cancellationToken);

        var result = await ReadAsync<SuccessDto>(response, cancellationToken);
        return result.Success;
    }

    /// <inheritdoc />
    public async Task<bool> LogAuditAsync(
        AuditAction action,
        string entityType,
        Guid entityId,
        string? description = null,
        CancellationToken cancellationToken = default)
    {
        using var response = await SendAsync(
            HttpMethod.Post,
            "audit",
            JsonContent.Create(
                new
                {
                    action = (int)action,
                    entityType,
                    entityId = entityId.ToString(),
                    description,
                },
                options: Json),
            cancellationToken);

        var result = await ReadAsync<SuccessDto>(response, cancellationToken);
        return result.Success;
    }

    /// <inheritdoc />
    public void Dispose() => _http.Dispose();

    /// <inheritdoc />
    public async Task<IReadOnlyList<DncFileNode>> ListFilesAsync(
        string? parentId = null,
        int page = 1,
        int pageSize = 200,
        string? scope = null,
        CancellationToken cancellationToken = default)
    {
        var path = $"files?page={page}&pageSize={pageSize}";

        if (!string.IsNullOrEmpty(parentId))
        {
            path += $"&parentId={Uri.EscapeDataString(parentId)}";
        }

        if (!string.IsNullOrEmpty(scope))
        {
            path += $"&scope={Uri.EscapeDataString(scope)}";
        }

        using var response = await SendAsync(HttpMethod.Get, path, content: null, cancellationToken);

        var result = await ReadAsync<FileListDto>(response, cancellationToken);
        return (result.Nodes ?? []).Select(ToFileNode).ToArray();
    }

    /// <inheritdoc />
    public async Task<DncFileNode?> GetNodeInfoAsync(string nodeId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(nodeId);

        using var response = await SendAsync(
            HttpMethod.Get,
            $"files/{Uri.EscapeDataString(nodeId)}",
            content: null,
            cancellationToken);

        var result = await ReadAsync<FileNodeResultDto>(response, cancellationToken);
        return result.Found && result.Node is not null ? ToFileNode(result.Node) : null;
    }

    /// <inheritdoc />
    public async Task<Stream> DownloadFileAsync(string nodeId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(nodeId);

        var path = Path.Combine(Path.GetTempPath(), $"dnc-sdk-file-{Guid.CreateVersion7():N}.tmp");
        var spool = new FileStream(
            path,
            FileMode.CreateNew,
            FileAccess.ReadWrite,
            FileShare.None,
            bufferSize: 64 * 1024,
            FileOptions.Asynchronous | FileOptions.SequentialScan | FileOptions.DeleteOnClose);

        try
        {
            using var response = await SendAsync(
                HttpMethod.Get,
                $"files/{Uri.EscapeDataString(nodeId)}/content",
                content: null,
                cancellationToken);

            await response.Content.CopyToAsync(spool, cancellationToken);

            spool.Position = 0;
            return spool;
        }
        catch
        {
            await spool.DisposeAsync();
            throw;
        }
    }

    /// <inheritdoc />
    public async Task<DncFileExtraction> ExtractFileTextAsync(
        string nodeId,
        int offset = 0,
        int maxChars = 0,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(nodeId);

        var path = $"files/{Uri.EscapeDataString(nodeId)}/extract-text" +
                   $"?offset={offset}&maxChars={maxChars}";
        using var response = await SendAsync(HttpMethod.Post, path, content: null, cancellationToken);

        var result = await ReadAsync<ExtractionDto>(response, cancellationToken);
        return new DncFileExtraction(
            result.Found,
            result.Success,
            result.Error,
            result.Text ?? string.Empty,
            result.TotalChars,
            result.Truncated,
            result.MimeType ?? string.Empty,
            result.Metadata ?? new Dictionary<string, string>());
    }

    /// <inheritdoc />
    public async Task<DncFileSheet> ExtractSheetAsync(
        string nodeId,
        string? sheetName = null,
        int fromRow = 1,
        int maxRows = 50,
        int maxColumns = 30,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(nodeId);

        var path = $"files/{Uri.EscapeDataString(nodeId)}/extract-sheet" +
                   $"?fromRow={fromRow}&maxRows={maxRows}&maxColumns={maxColumns}";
        if (!string.IsNullOrEmpty(sheetName))
        {
            path += $"&sheet={Uri.EscapeDataString(sheetName)}";
        }

        using var response = await SendAsync(HttpMethod.Post, path, content: null, cancellationToken);

        var result = await ReadAsync<SheetDto>(response, cancellationToken);
        return new DncFileSheet(
            result.Found,
            result.Success,
            result.Error,
            result.SheetNames ?? [],
            string.IsNullOrEmpty(result.SheetName) ? null : result.SheetName,
            (result.Rows ?? [])
                .Select(row => new DncFileSheetRow(row.RowNumber, row.Cells ?? []))
                .ToArray(),
            result.TotalRows,
            result.MimeType ?? string.Empty);
    }

    /// <inheritdoc />
    public async Task<DncContentSearchResult> SearchContentAsync(
        string query,
        string? scope = null,
        int page = 1,
        int pageSize = 10,
        CancellationToken cancellationToken = default)
    {
        var path = $"files/search-content?query={Uri.EscapeDataString(query ?? string.Empty)}" +
                   $"&page={page}&pageSize={pageSize}";
        if (!string.IsNullOrEmpty(scope))
        {
            path += $"&scope={Uri.EscapeDataString(scope)}";
        }

        using var response = await SendAsync(HttpMethod.Get, path, content: null, cancellationToken);

        var result = await ReadAsync<SearchContentDto>(response, cancellationToken);
        return new DncContentSearchResult(
            result.Success,
            result.Error,
            result.TotalCount,
            (result.Items ?? [])
                .Select(item => new DncContentSearchHit(
                    item.NodeId ?? string.Empty,
                    item.Name ?? string.Empty,
                    item.PathHint ?? string.Empty,
                    item.Snippet ?? string.Empty,
                    item.Score,
                    item.MimeType ?? string.Empty))
                .ToArray());
    }

    /// <inheritdoc />
    public async Task<DncFileNode> UploadFileAsync(
        string? parentId,
        string fileName,
        string contentType,
        Stream content,
        long totalSize = 0,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);

        var path = $"files?fileName={Uri.EscapeDataString(fileName)}" +
                   $"&contentType={Uri.EscapeDataString(contentType ?? string.Empty)}";

        if (!string.IsNullOrEmpty(parentId))
        {
            path += $"&parentId={Uri.EscapeDataString(parentId)}";
        }

        using var body = new StreamContent(content);
        using var response = await SendAsync(HttpMethod.Post, path, body, cancellationToken);

        var result = await ReadAsync<UploadFileDto>(response, cancellationToken);

        return result.Node is null
            ? throw new DncModuleApiException(
                "MODULE_API_EMPTY_RESPONSE",
                "The core accepted the upload but returned no file node.",
                (int)response.StatusCode)
            : ToFileNode(result.Node);
    }

    /// <inheritdoc />
    public async Task DeleteFileAsync(string nodeId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(nodeId);

        using var response = await SendAsync(
            HttpMethod.Delete,
            $"files/{Uri.EscapeDataString(nodeId)}",
            content: null,
            cancellationToken);

        // success = false means "no live node matched", which is the caller's intended end state.
        _ = await ReadAsync<SuccessDto>(response, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<DncFileNode> CreateFolderAsync(
        string? parentId,
        string name,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        var path = $"files/folders?name={Uri.EscapeDataString(name)}";

        if (!string.IsNullOrEmpty(parentId))
        {
            path += $"&parentId={Uri.EscapeDataString(parentId)}";
        }

        using var response = await SendAsync(HttpMethod.Post, path, content: null, cancellationToken);

        var result = await ReadAsync<FolderDto>(response, cancellationToken);

        return result.Node is null
            ? throw new DncModuleApiException(
                "MODULE_API_EMPTY_RESPONSE",
                "The core accepted the folder request but returned no file node.",
                (int)response.StatusCode)
            : ToFileNode(result.Node);
    }

    /// <inheritdoc />
    public async Task<DncFileNode> CreateModuleFileAsync(
        string? parentId,
        string fileName,
        string contentType,
        string externalId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
        ArgumentException.ThrowIfNullOrWhiteSpace(externalId);

        using var response = await SendAsync(
            HttpMethod.Post,
            "files/module-files",
            JsonContent.Create(
                new
                {
                    parentId,
                    fileName,
                    mimeType = contentType ?? string.Empty,
                    externalId,
                },
                options: Json),
            cancellationToken);

        var result = await ReadAsync<FolderDto>(response, cancellationToken);

        return result.Node is null
            ? throw new DncModuleApiException(
                "MODULE_API_EMPTY_RESPONSE",
                "The core accepted the module file request but returned no node.",
                (int)response.StatusCode)
            : ToFileNode(result.Node);
    }

    /// <inheritdoc />
    public async Task<DncFileNode?> UpdateModuleFileAsync(
        string nodeId,
        string? fileName = null,
        string? contentType = null,
        string? externalId = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(nodeId);

        try
        {
            using var response = await SendAsync(
                HttpMethod.Patch,
                $"files/module-files/{Uri.EscapeDataString(nodeId)}",
                JsonContent.Create(
                    new
                    {
                        fileName,
                        mimeType = contentType,
                        externalId,
                    },
                    options: Json),
                cancellationToken);

            var result = await ReadAsync<FolderDto>(response, cancellationToken);
            return result.Node is null ? null : ToFileNode(result.Node);
        }
        catch (DncModuleApiException ex) when (ex.StatusCode == (int)System.Net.HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    /// <inheritdoc />
    public async Task<DncModuleFileShare> CreateModuleFileShareAsync(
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

        using var response = await SendAsync(
            HttpMethod.Post,
            $"files/module-files/{Uri.EscapeDataString(nodeId)}/shares",
            JsonContent.Create(
                new
                {
                    shareType,
                    sharedWithId,
                    permission = permission ?? string.Empty,
                    expiresAt = expiresAt?.ToString("O", CultureInfo.InvariantCulture),
                },
                options: Json),
            cancellationToken);

        var result = await ReadAsync<ModuleFileShareResponseDto>(response, cancellationToken);
        return result.Share is null
            ? throw new DncModuleApiException(
                "MODULE_API_EMPTY_RESPONSE",
                "The core accepted the share request but returned no share.",
                (int)response.StatusCode)
            : ToModuleFileShare(result.Share);
    }

    /// <inheritdoc />
    public async Task<int> DeleteModuleFileSharesAsync(
        string nodeId,
        string shareType,
        string sharedWithId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(nodeId);
        ArgumentException.ThrowIfNullOrWhiteSpace(shareType);
        ArgumentException.ThrowIfNullOrWhiteSpace(sharedWithId);

        using var response = await SendAsync(
            HttpMethod.Delete,
            $"files/module-files/{Uri.EscapeDataString(nodeId)}/shares" +
            $"?shareType={Uri.EscapeDataString(shareType)}&sharedWithId={Uri.EscapeDataString(sharedWithId)}",
            content: null,
            cancellationToken);

        var result = await ReadAsync<DeleteModuleFileSharesDto>(response, cancellationToken);
        return result.Removed;
    }

    /// <inheritdoc />
    public async Task<DncAnonymousShareLink> CreateAnonymousShareAsync(
        string resourceId,
        DateTimeOffset? expiresAt = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(resourceId);

        using var response = await SendAsync(
            HttpMethod.Post,
            "anonymous-shares",
            JsonContent.Create(
                new
                {
                    resourceId,
                    expiresAt = expiresAt?.ToString("O", CultureInfo.InvariantCulture),
                },
                options: Json),
            cancellationToken);

        var result = await ReadAsync<AnonymousShareResponseDto>(response, cancellationToken);
        if (!result.Success || result.Link is null)
        {
            throw new DncModuleApiException(
                "ANONYMOUS_SHARE_FAILED",
                string.IsNullOrWhiteSpace(result.ErrorMessage)
                    ? "The core did not create the anonymous share link."
                    : result.ErrorMessage,
                (int)response.StatusCode);
        }

        return ToAnonymousShareLink(result.Link);
    }

    /// <inheritdoc />
    public async Task<bool> RevokeAnonymousShareAsync(
        string shareId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(shareId);

        using var response = await SendAsync(
            HttpMethod.Post,
            $"anonymous-shares/{Uri.EscapeDataString(shareId)}/revoke",
            content: null,
            cancellationToken);

        var result = await ReadAsync<AnonymousShareRevokeDto>(response, cancellationToken);
        return result.Success;
    }

    /// <inheritdoc />
    public async Task<DncAnonymousShareLink?> RotateAnonymousShareAsync(
        string shareId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(shareId);

        using var response = await SendAsync(
            HttpMethod.Post,
            $"anonymous-shares/{Uri.EscapeDataString(shareId)}/rotate",
            content: null,
            cancellationToken);

        var result = await ReadAsync<AnonymousShareResponseDto>(response, cancellationToken);
        return result.Success && result.Link is not null
            ? ToAnonymousShareLink(result.Link)
            : null;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<DncMediaLibrarySource>> GetMediaLibrarySourcesAsync(
        CancellationToken cancellationToken = default)
    {
        using var response = await SendAsync(HttpMethod.Get, "media-library/sources", content: null, cancellationToken);
        var result = await ReadAsync<MediaSourcesDto>(response, cancellationToken);
        return (result.Sources ?? []).Select(ToMediaSource).ToArray();
    }

    /// <inheritdoc />
    public async Task<bool> SetMediaLibrarySourcesAsync(
        IReadOnlyList<DncMediaLibrarySource> sources,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(sources);

        using var response = await SendAsync(
            HttpMethod.Put,
            "media-library/sources",
            JsonContent.Create(new { sources = sources.Select(ToMediaSourceDto).ToArray() }, options: Json),
            cancellationToken);

        var result = await ReadAsync<SuccessDto>(response, cancellationToken);
        return result.Success;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<DncMediaLibraryFolder>> ListMediaLibraryFoldersAsync(
        string? parentId = null,
        CancellationToken cancellationToken = default)
    {
        var path = "media-library/folders";

        if (!string.IsNullOrEmpty(parentId))
        {
            path += $"?parentId={Uri.EscapeDataString(parentId)}";
        }

        using var response = await SendAsync(HttpMethod.Get, path, content: null, cancellationToken);
        var result = await ReadAsync<MediaFoldersDto>(response, cancellationToken);
        return (result.Folders ?? []).Select(ToMediaFolder).ToArray();
    }

    /// <inheritdoc />
    public async Task<DncMediaLibraryFolder?> GetMediaLibraryFolderAsync(
        string folderId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folderId);

        using var response = await SendAsync(
            HttpMethod.Get,
            $"media-library/folders/{Uri.EscapeDataString(folderId)}",
            content: null,
            cancellationToken);

        var result = await ReadAsync<MediaFolderResultDto>(response, cancellationToken);
        return result.Found && result.Folder is not null ? ToMediaFolder(result.Folder) : null;
    }

    /// <inheritdoc />
    public async Task<DncMediaScanStartResult> StartMediaLibraryScanAsync(
        CancellationToken cancellationToken = default)
    {
        using var response = await SendAsync(HttpMethod.Post, "media-library/scans", content: null, cancellationToken);
        var result = await ReadAsync<MediaScanStartDto>(response, cancellationToken);
        return new DncMediaScanStartResult(result.Success, result.ScanId, result.ErrorMessage);
    }

    /// <inheritdoc />
    public async Task<DncMediaScanStatus?> GetMediaLibraryScanStatusAsync(
        string scanId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(scanId);

        using var response = await SendAsync(
            HttpMethod.Get,
            $"media-library/scans/{Uri.EscapeDataString(scanId)}",
            content: null,
            cancellationToken);

        var result = await ReadAsync<MediaScanStatusDto>(response, cancellationToken);
        return result.Found
            ? new DncMediaScanStatus(
                scanId,
                result.Running,
                result.Canceled,
                result.Failed,
                result.ErrorMessage,
                result.Phase ?? string.Empty,
                result.CurrentFile,
                result.FilesDiscovered,
                result.FilesProcessed,
                result.TotalFiles,
                result.Imported,
                result.FailedCount,
                result.Removed,
                result.TotalFound,
                result.Skipped,
                result.PercentComplete)
            : null;
    }

    /// <inheritdoc />
    public async Task<bool> CancelMediaLibraryScanAsync(
        string scanId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(scanId);

        using var response = await SendAsync(
            HttpMethod.Post,
            $"media-library/scans/{Uri.EscapeDataString(scanId)}/cancel",
            content: null,
            cancellationToken);

        var result = await ReadAsync<SuccessDto>(response, cancellationToken);
        return result.Success;
    }

    /// <inheritdoc />
    public async Task<DncMediaLibraryOperationResult> CountMediaLibraryItemsNotInSourcesAsync(
        IReadOnlyList<DncMediaLibrarySource> sources,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(sources);

        using var response = await SendAsync(
            HttpMethod.Post,
            "media-library/count-not-in-sources",
            JsonContent.Create(new { sources = sources.Select(ToMediaSourceDto).ToArray() }, options: Json),
            cancellationToken);

        var result = await ReadAsync<MediaOperationDto>(response, cancellationToken);
        return new DncMediaLibraryOperationResult(result.Success, result.Count, result.ErrorMessage);
    }

    /// <inheritdoc />
    public async Task<DncMediaLibraryOperationResult> PruneMediaLibraryItemsNotInSourcesAsync(
        IReadOnlyList<DncMediaLibrarySource> sources,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(sources);

        using var response = await SendAsync(
            HttpMethod.Post,
            "media-library/prune-not-in-sources",
            JsonContent.Create(new { sources = sources.Select(ToMediaSourceDto).ToArray() }, options: Json),
            cancellationToken);

        var result = await ReadAsync<MediaOperationDto>(response, cancellationToken);
        return new DncMediaLibraryOperationResult(result.Success, result.Removed, result.ErrorMessage);
    }

    /// <inheritdoc />
    public async Task<DncAdminOperationResult> ExecuteAdminOperationAsync(
        DncAdminOperationRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        using var response = await SendAsync(
            HttpMethod.Post,
            "admin/operations",
            JsonContent.Create(new
            {
                operation = request.Operation,
                moduleId = request.ModuleId,
                lines = request.Lines,
                level = request.Level,
                conversationId = request.ConversationId,
                component = request.Component,
            }, options: Json),
            cancellationToken);

        var result = await ReadAsync<AdminOperationDto>(response, cancellationToken);
        return new DncAdminOperationResult(
            result.Succeeded,
            result.Status ?? string.Empty,
            string.IsNullOrEmpty(result.Output) ? null : result.Output,
            string.IsNullOrEmpty(result.ErrorMessage) ? null : result.ErrorMessage);
    }

    private async Task<HttpResponseMessage> SendAsync(
        HttpMethod method,
        string path,
        HttpContent? content,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(method, path) { Content = content };

        // Prefer an explicitly captured assertion; otherwise attach the ambient one so a client
        // created from the environment (CreateFromEnvironment) still carries the acting user.
        var assertion = _userAssertion ?? ModuleUserAssertionContext.Current;
        if (!string.IsNullOrEmpty(assertion))
        {
            request.Headers.TryAddWithoutValidation(ModuleIdentityMetadata.UserAssertionHeader, assertion);
        }

        var response = await _http.SendAsync(request, cancellationToken);

        if (!response.IsSuccessStatusCode)
        {
            var error = await ReadErrorAsync(response, cancellationToken);
            response.Dispose();
            throw new DncModuleApiException(error.Code, error.Message, error.Status);
        }

        return response;
    }

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        var value = await response.Content.ReadFromJsonAsync<T>(Json, cancellationToken);

        return value ?? throw new DncModuleApiException(
            "MODULE_API_EMPTY_RESPONSE",
            "The core returned an empty response body.",
            (int)response.StatusCode);
    }

    private static async Task<(string Code, string Message, int Status)> ReadErrorAsync(
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        try
        {
            var error = await response.Content.ReadFromJsonAsync<ErrorDto>(Json, cancellationToken);
            if (error?.Code is { Length: > 0 } code)
            {
                return (code, error.Message ?? "Request failed.", (int)response.StatusCode);
            }
        }
        catch (JsonException)
        {
            // Fall through to the status-based fallback below.
        }

        return ($"HTTP_{(int)response.StatusCode}", "Request failed.", (int)response.StatusCode);
    }

    private static Uri EnsureTrailingSlash(Uri baseAddress) =>
        baseAddress.AbsolutePath.EndsWith('/')
            ? baseAddress
            : new Uri(baseAddress.AbsoluteUri + "/", UriKind.Absolute);

    private static DncModuleUser ToUser(UserDto user) => new(
        user.Id ?? string.Empty,
        user.DisplayName ?? string.Empty,
        user.AvatarUrl ?? string.Empty,
        user.IsActive,
        user.Email ?? string.Empty);

    private static DncFileNode ToFileNode(FileNodeDto node) => new(
        node.Id ?? string.Empty,
        node.Name ?? string.Empty,
        node.NodeType ?? string.Empty,
        node.MimeType ?? string.Empty,
        node.Size,
        node.ParentId ?? string.Empty,
        node.UpdatedAt ?? string.Empty)
    {
        ModuleId = string.IsNullOrEmpty(node.ModuleId) ? null : node.ModuleId,
        ExternalId = string.IsNullOrEmpty(node.ExternalId) ? null : node.ExternalId,
    };

    private static DncModuleFileShare ToModuleFileShare(ModuleFileShareDto share)
    {
        var createdAt = DateTimeOffset.TryParse(
            share.CreatedAt,
            CultureInfo.InvariantCulture,
            DateTimeStyles.RoundtripKind,
            out var parsedCreated)
            ? parsedCreated
            : DateTimeOffset.UnixEpoch;

        DateTimeOffset? expiresAt = DateTimeOffset.TryParse(
            share.ExpiresAt,
            CultureInfo.InvariantCulture,
            DateTimeStyles.RoundtripKind,
            out var parsedExpiry)
            ? parsedExpiry
            : null;

        return new DncModuleFileShare(
            share.ShareId ?? string.Empty,
            share.NodeId ?? string.Empty,
            share.ShareType ?? string.Empty,
            share.SharedWithId ?? string.Empty,
            share.Permission ?? string.Empty,
            expiresAt,
            createdAt);
    }

    private static DncTeam ToTeam(TeamDto team) => new(
        team.Id ?? string.Empty,
        team.OrganizationId ?? string.Empty,
        team.Name ?? string.Empty,
        team.Description ?? string.Empty,
        team.MemberCount,
        team.CreatedAt ?? string.Empty);

    private static DncMediaLibrarySource ToMediaSource(MediaSourceDto source) => new(
        source.SourceKind ?? string.Empty,
        source.FolderId,
        source.SharedFolderId,
        source.RelativePath,
        source.DisplayPath ?? string.Empty,
        source.DisplayName ?? string.Empty,
        source.Enabled);

    private static object ToMediaSourceDto(DncMediaLibrarySource source) => new
    {
        sourceKind = source.SourceKind,
        folderId = source.FolderId,
        sharedFolderId = source.SharedFolderId,
        relativePath = source.RelativePath,
        displayPath = source.DisplayPath,
        displayName = source.DisplayName,
        enabled = source.Enabled,
    };

    private static DncMediaLibraryFolder ToMediaFolder(MediaFolderDto folder) => new(
        folder.Id ?? string.Empty,
        folder.Name ?? string.Empty,
        folder.NodeType ?? string.Empty,
        folder.IsVirtual,
        folder.VirtualSourceKind,
        folder.VirtualSourceId,
        folder.VirtualRelativePath,
        folder.IconName);

    private static DncAnonymousShareLink ToAnonymousShareLink(AnonymousShareLinkDto link)
    {
        var issuedAt = DateTimeOffset.TryParse(
            link.IssuedAt,
            CultureInfo.InvariantCulture,
            DateTimeStyles.RoundtripKind,
            out var parsedIssuedAt)
            ? parsedIssuedAt
            : DateTimeOffset.UnixEpoch;

        DateTimeOffset? expiresAt = DateTimeOffset.TryParse(
            link.ExpiresAt,
            CultureInfo.InvariantCulture,
            DateTimeStyles.RoundtripKind,
            out var parsedExpiresAt)
            ? parsedExpiresAt
            : null;

        return new DncAnonymousShareLink(
            link.ShareId ?? string.Empty,
            link.ModuleId ?? string.Empty,
            link.ResourceId ?? string.Empty,
            link.Scope ?? string.Empty,
            link.Token ?? string.Empty,
            link.RelativeUrl ?? string.Empty,
            issuedAt,
            expiresAt);
    }

    private sealed record AnonymousShareLinkDto(
        string? ShareId,
        string? ModuleId,
        string? ResourceId,
        string? Scope,
        string? Token,
        string? RelativeUrl,
        string? IssuedAt,
        string? ExpiresAt);

    private sealed record AnonymousShareResponseDto(
        bool Success,
        AnonymousShareLinkDto? Link,
        string? ErrorMessage);

    private sealed record AnonymousShareRevokeDto(bool Success, string? ErrorMessage);

    private sealed record MediaSourceDto(
        string? SourceKind,
        string? FolderId,
        string? SharedFolderId,
        string? RelativePath,
        string? DisplayPath,
        string? DisplayName,
        bool Enabled);

    private sealed record MediaSourcesDto(IReadOnlyList<MediaSourceDto>? Sources);

    private sealed record MediaFolderDto(
        string? Id,
        string? Name,
        string? NodeType,
        bool IsVirtual,
        string? VirtualSourceKind,
        string? VirtualSourceId,
        string? VirtualRelativePath,
        string? IconName);

    private sealed record MediaFoldersDto(bool Success, string? ErrorMessage, IReadOnlyList<MediaFolderDto>? Folders);

    private sealed record MediaFolderResultDto(bool Found, string? ErrorMessage, MediaFolderDto? Folder);

    private sealed record MediaScanStartDto(bool Success, string? ScanId, string? ErrorMessage);

    private sealed record MediaScanStatusDto(
        bool Found,
        bool Running,
        bool Canceled,
        bool Failed,
        string? ErrorMessage,
        string? Phase,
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

    private sealed record MediaOperationDto(bool Success, int Count, int Removed, string? ErrorMessage);

    private sealed record AdminOperationDto(
        bool Succeeded,
        string? Status,
        string? Output,
        string? ErrorMessage);

    private sealed record FileNodeDto(
        string? Id,
        string? Name,
        string? NodeType,
        string? MimeType,
        long Size,
        string? ParentId,
        string? UpdatedAt,
        string? ModuleId = null,
        string? ExternalId = null);

    private sealed record ExtractionDto(
        bool Found,
        bool Success,
        string? Error,
        string? Text,
        int TotalChars,
        bool Truncated,
        string? MimeType,
        Dictionary<string, string>? Metadata);

    private sealed record SheetRowDto(int RowNumber, string[]? Cells);

    private sealed record SheetDto(
        bool Found,
        bool Success,
        string? Error,
        string[]? SheetNames,
        string? SheetName,
        SheetRowDto[]? Rows,
        int TotalRows,
        string? MimeType);

    private sealed record SearchContentHitDto(
        string? NodeId,
        string? Name,
        string? PathHint,
        string? Snippet,
        double Score,
        string? MimeType);

    private sealed record SearchContentDto(
        bool Success,
        string? Error,
        int TotalCount,
        SearchContentHitDto[]? Items);

    private sealed record FileListDto(IReadOnlyList<FileNodeDto>? Nodes, int TotalCount);

    private sealed record FileNodeResultDto(bool Found, FileNodeDto? Node);

    private sealed record ModuleFileShareDto(
        string? ShareId,
        string? NodeId,
        string? ShareType,
        string? SharedWithId,
        string? Permission,
        string? ExpiresAt,
        string? CreatedAt);

    private sealed record ModuleFileShareResponseDto(bool Success, ModuleFileShareDto? Share);

    private sealed record DeleteModuleFileSharesDto(bool Success, int Removed);

    private sealed record UploadFileDto(FileNodeDto? Node);

    private sealed record FolderDto(FileNodeDto? Node);

    private sealed record TeamDto(
        string? Id,
        string? OrganizationId,
        string? Name,
        string? Description,
        int MemberCount,
        string? CreatedAt);

    private sealed record TeamListDto(IReadOnlyList<TeamDto>? Teams);

    private sealed record TeamResponseDto(bool Found, TeamDto? Team);

    private sealed record UserDto(string? Id, string? DisplayName, string? AvatarUrl, bool IsActive, string? Email);

    private sealed record UserResponseDto(bool Found, UserDto? User);

    private sealed record UserListDto(IReadOnlyList<UserDto>? Users);

    private sealed record CurrentUserDto(
        string? UserId,
        string? DisplayName,
        string? Email,
        string? Locale,
        string? Timezone,
        IReadOnlyList<string>? Roles);

    private sealed record NotificationResponseDto(bool Success, int DeliveredCount);

    private sealed record SuccessDto(bool Success);

    private sealed record SettingDto(bool Found, string? Value);

    private sealed record ErrorDto(string? Code, string? Message);
}

/// <summary>An error returned by the core module API.</summary>
public sealed class DncModuleApiException : Exception
{
    /// <summary>Initializes a new instance of the <see cref="DncModuleApiException"/> class.</summary>
    /// <param name="code">The stable core error code (for example <c>CAP_NOT_GRANTED</c>).</param>
    /// <param name="message">The error message.</param>
    /// <param name="statusCode">The transport status code.</param>
    public DncModuleApiException(string code, string message, int statusCode)
        : base($"[{code}] {message}")
    {
        Code = code;
        StatusCode = statusCode;
    }

    /// <summary>Gets the stable core error code.</summary>
    public string Code { get; }

    /// <summary>Gets the transport status code (HTTP status for the REST facade).</summary>
    public int StatusCode { get; }
}
