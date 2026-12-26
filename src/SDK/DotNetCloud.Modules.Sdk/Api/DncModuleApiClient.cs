using System.Globalization;
using System.Text.Json;
using DotNetCloud.Core.Capabilities;
using DotNetCloud.Core.Grpc;
using Grpc.Core;
using Grpc.Core.Interceptors;
using Grpc.Net.Client;
using ModuleApiV1 = global::DotNetCloud.Core.Grpc.ModuleApi.V1;

namespace DotNetCloud.Modules.Sdk.Api;

/// <summary>
/// gRPC implementation of <see cref="IDncModuleApi"/> for the canonical
/// <c>dotnetcloud.moduleapi.v1.ModuleApi</c> service.
/// </summary>
/// <remarks>
/// Every call carries the supervisor-issued module credential through
/// <see cref="ModuleIdentityMetadata.Create(string, string?)"/>, which also attaches the ambient
/// end-user assertion for the request being served. There is deliberately no way to pass a caller or
/// module identity as an argument: the core ignores anything a payload claims.
/// </remarks>
public sealed class DncModuleApiClient : IDncModuleApi, IDisposable
{
    private readonly GrpcChannel _channel;
    private readonly ModuleApiV1.ModuleApi.ModuleApiClient _client;
    private readonly ModuleEnvironment _environment;
    private readonly ModuleAssertionRefresher _refresher;
    private bool _disposed;

    /// <summary>Initializes a new instance of the <see cref="DncModuleApiClient"/> class.</summary>
    /// <param name="environment">The module's runtime environment.</param>
    /// <param name="channel">Optional pre-built channel (tests, custom transports).</param>
    public DncModuleApiClient(ModuleEnvironment environment, GrpcChannel? channel = null)
    {
        ArgumentNullException.ThrowIfNull(environment);

        _environment = environment;
        _channel = channel ?? GrpcChannel.ForAddress(environment.CoreEndpoint);

        // Renews the ambient user assertion before it expires (every module→core call, including
        // long tool loops and queued work, keeps working past the 60-second lifetime).
        _refresher = new ModuleAssertionRefresher(_channel, environment.ModuleId);
        var callInvoker = _channel
            .CreateCallInvoker()
            .Intercept(new ModuleAssertionRefreshInterceptor(_refresher));
        _client = new ModuleApiV1.ModuleApi.ModuleApiClient(callInvoker);
    }

    /// <summary>
    /// Creates a client from the environment the supervisor provides.
    /// </summary>
    /// <returns>The client.</returns>
    public static DncModuleApiClient CreateFromEnvironment() =>
        new(ModuleEnvironment.FromEnvironment());

    /// <inheritdoc />
    public async Task<DncCurrentUser> GetCurrentUserAsync(CancellationToken cancellationToken = default)
    {
        var response = await _client.GetCurrentUserContextAsync(
            new ModuleApiV1.GetCurrentUserContextRequest(),
            Metadata(),
            cancellationToken: cancellationToken);

        return new DncCurrentUser(
            response.UserId,
            response.DisplayName,
            response.Email,
            response.Locale,
            response.Timezone,
            response.Roles.ToArray());
    }

    /// <inheritdoc />
    public async Task<DncModuleUser?> GetUserAsync(string userId, CancellationToken cancellationToken = default)
    {
        var response = await _client.GetUserAsync(
            new ModuleApiV1.GetUserRequest { UserId = userId },
            Metadata(),
            cancellationToken: cancellationToken);

        return response.Found && response.User is not null ? ToUser(response.User) : null;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<DncModuleUser>> SearchUsersAsync(
        string query,
        int maxResults = 20,
        CancellationToken cancellationToken = default)
    {
        var response = await _client.SearchUsersAsync(
            new ModuleApiV1.SearchUsersRequest { Query = query, MaxResults = maxResults },
            Metadata(),
            cancellationToken: cancellationToken);

        return response.Users.Select(ToUser).ToArray();
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<DncTeam>> GetTeamsForUserAsync(CancellationToken cancellationToken = default)
    {
        // An empty target means "the acting user", so no id ever crosses the wire.
        var response = await _client.GetTeamsForUserAsync(
            new ModuleApiV1.GetTeamsForUserRequest(),
            Metadata(),
            cancellationToken: cancellationToken);

        return response.Teams.Select(ToTeam).ToArray();
    }

    /// <inheritdoc />
    public async Task<DncTeam?> GetTeamAsync(string teamId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(teamId);

        var response = await _client.GetTeamAsync(
            new ModuleApiV1.GetTeamRequest { TeamId = teamId },
            Metadata(),
            cancellationToken: cancellationToken);

        return response.Found && response.Team is not null ? ToTeam(response.Team) : null;
    }

    /// <inheritdoc />
    public async Task<int> SendNotificationAsync(
        DncNotification notification,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(notification);

        var request = new ModuleApiV1.SendNotificationRequest
        {
            Title = notification.Title,
            Body = notification.Body ?? string.Empty,
            Category = notification.Category ?? string.Empty,
            Link = notification.Link ?? string.Empty,
        };
        request.RecipientUserIds.AddRange(notification.RecipientUserIds);

        var response = await _client.SendNotificationAsync(
            request, Metadata(), cancellationToken: cancellationToken);

        return response.DeliveredCount;
    }

    /// <inheritdoc />
    public async Task<bool> PublishEventAsync(
        string eventType,
        string payloadJson,
        CancellationToken cancellationToken = default)
    {
        var response = await _client.PublishEventAsync(
            new ModuleApiV1.PublishEventRequest { EventType = eventType, PayloadJson = payloadJson },
            Metadata(),
            cancellationToken: cancellationToken);

        return response.Success;
    }

    /// <inheritdoc />
    public async Task<bool> SubmitSearchIndexAsync(
        string entityId,
        bool remove = false,
        CancellationToken cancellationToken = default)
    {
        var response = await _client.SubmitSearchIndexAsync(
            new ModuleApiV1.SubmitSearchIndexRequest { EntityId = entityId, Action = remove ? 1 : 0 },
            Metadata(),
            cancellationToken: cancellationToken);

        return response.Success;
    }

    /// <inheritdoc />
    public async Task<string?> GetSettingAsync(string key, CancellationToken cancellationToken = default)
    {
        var response = await _client.GetSettingAsync(
            new ModuleApiV1.GetSettingRequest { Key = key },
            Metadata(),
            cancellationToken: cancellationToken);

        return response.Found ? response.Value : null;
    }

    /// <inheritdoc />
    public async Task<bool> SetSettingAsync(
        string key,
        string value,
        CancellationToken cancellationToken = default)
    {
        var response = await _client.SetSettingAsync(
            new ModuleApiV1.SetSettingRequest { Key = key, Value = value },
            Metadata(),
            cancellationToken: cancellationToken);

        return response.Success;
    }

    /// <inheritdoc />
    public async Task<bool> LogAuditAsync(
        AuditAction action,
        string entityType,
        Guid entityId,
        string? description = null,
        CancellationToken cancellationToken = default)
    {
        var response = await _client.LogAuditAsync(
            new ModuleApiV1.LogAuditRequest
            {
                Action = (int)action,
                EntityType = entityType,
                EntityId = entityId.ToString(),
                Description = description ?? string.Empty,
            },
            Metadata(),
            cancellationToken: cancellationToken);

        return response.Success;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<DncMediaLibrarySource>> GetMediaLibrarySourcesAsync(
        CancellationToken cancellationToken = default)
    {
        var response = await _client.GetMediaLibrarySourcesAsync(
            new ModuleApiV1.GetMediaLibrarySourcesRequest(),
            Metadata(),
            cancellationToken: cancellationToken);

        return response.Sources.Select(ToMediaSource).ToArray();
    }

    /// <inheritdoc />
    public async Task<bool> SetMediaLibrarySourcesAsync(
        IReadOnlyList<DncMediaLibrarySource> sources,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(sources);

        var request = new ModuleApiV1.SetMediaLibrarySourcesRequest();
        request.Sources.AddRange(sources.Select(ToMediaSourceMessage));

        var response = await _client.SetMediaLibrarySourcesAsync(
            request,
            Metadata(),
            cancellationToken: cancellationToken);

        return response.Success;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<DncMediaLibraryFolder>> ListMediaLibraryFoldersAsync(
        string? parentId = null,
        CancellationToken cancellationToken = default)
    {
        var response = await _client.ListMediaLibraryFoldersAsync(
            new ModuleApiV1.ListMediaLibraryFoldersRequest { ParentId = parentId ?? string.Empty },
            Metadata(),
            cancellationToken: cancellationToken);

        return response.Folders.Select(ToMediaFolder).ToArray();
    }

    /// <inheritdoc />
    public async Task<DncMediaLibraryFolder?> GetMediaLibraryFolderAsync(
        string folderId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folderId);

        var response = await _client.GetMediaLibraryFolderAsync(
            new ModuleApiV1.GetMediaLibraryFolderRequest { FolderId = folderId },
            Metadata(),
            cancellationToken: cancellationToken);

        return response.Found && response.Folder is not null ? ToMediaFolder(response.Folder) : null;
    }

    /// <inheritdoc />
    public async Task<DncMediaScanStartResult> StartMediaLibraryScanAsync(
        CancellationToken cancellationToken = default)
    {
        var response = await _client.StartMediaLibraryScanAsync(
            new ModuleApiV1.StartMediaLibraryScanRequest(),
            Metadata(),
            cancellationToken: cancellationToken);

        return new DncMediaScanStartResult(
            response.Success,
            response.Success ? response.ScanId : null,
            response.ErrorMessage.Length > 0 ? response.ErrorMessage : null);
    }

    /// <inheritdoc />
    public async Task<DncMediaScanStatus?> GetMediaLibraryScanStatusAsync(
        string scanId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(scanId);

        var response = await _client.GetMediaLibraryScanStatusAsync(
            new ModuleApiV1.GetMediaLibraryScanStatusRequest { ScanId = scanId },
            Metadata(),
            cancellationToken: cancellationToken);

        if (!response.Found)
        {
            return null;
        }

        return new DncMediaScanStatus(
            scanId,
            response.Running,
            response.Canceled,
            response.Failed,
            response.ErrorMessage.Length > 0 ? response.ErrorMessage : null,
            response.Phase,
            response.CurrentFile.Length > 0 ? response.CurrentFile : null,
            response.FilesDiscovered,
            response.FilesProcessed,
            response.TotalFiles,
            response.Imported,
            response.FailedCount,
            response.Removed,
            response.TotalFound,
            response.Skipped,
            response.PercentComplete);
    }

    /// <inheritdoc />
    public async Task<bool> CancelMediaLibraryScanAsync(
        string scanId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(scanId);

        var response = await _client.CancelMediaLibraryScanAsync(
            new ModuleApiV1.CancelMediaLibraryScanRequest { ScanId = scanId },
            Metadata(),
            cancellationToken: cancellationToken);

        return response.Success;
    }

    /// <inheritdoc />
    public async Task<DncMediaLibraryOperationResult> CountMediaLibraryItemsNotInSourcesAsync(
        IReadOnlyList<DncMediaLibrarySource> sources,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(sources);

        var request = new ModuleApiV1.CountMediaLibraryItemsNotInSourcesRequest();
        request.Sources.AddRange(sources.Select(ToMediaSourceMessage));

        var response = await _client.CountMediaLibraryItemsNotInSourcesAsync(
            request,
            Metadata(),
            cancellationToken: cancellationToken);

        return new DncMediaLibraryOperationResult(
            response.Success,
            response.Count,
            response.ErrorMessage.Length > 0 ? response.ErrorMessage : null);
    }

    /// <inheritdoc />
    public async Task<DncMediaLibraryOperationResult> PruneMediaLibraryItemsNotInSourcesAsync(
        IReadOnlyList<DncMediaLibrarySource> sources,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(sources);

        var request = new ModuleApiV1.PruneMediaLibraryItemsNotInSourcesRequest();
        request.Sources.AddRange(sources.Select(ToMediaSourceMessage));

        var response = await _client.PruneMediaLibraryItemsNotInSourcesAsync(
            request,
            Metadata(),
            cancellationToken: cancellationToken);

        return new DncMediaLibraryOperationResult(
            response.Success,
            response.Removed,
            response.ErrorMessage.Length > 0 ? response.ErrorMessage : null);
    }

    /// <inheritdoc />
    public async Task<DncAdminOperationResult> ExecuteAdminOperationAsync(
        DncAdminOperationRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var response = await _client.ExecuteAdminOperationAsync(
            new ModuleApiV1.ExecuteAdminOperationRequest
            {
                Operation = request.Operation ?? string.Empty,
                TargetModuleId = request.ModuleId ?? string.Empty,
                Lines = request.Lines ?? 0,
                Level = request.Level ?? string.Empty,
                ConversationId = request.ConversationId ?? string.Empty,
                Component = request.Component ?? string.Empty,
            },
            Metadata(),
            cancellationToken: cancellationToken);

        return new DncAdminOperationResult(
            response.Succeeded,
            response.Status.ToString(),
            response.Output.Length > 0 ? response.Output : null,
            response.ErrorMessage.Length > 0 ? response.ErrorMessage : null);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _refresher.Dispose();
        _channel.Dispose();
        _disposed = true;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<DncFileNode>> ListFilesAsync(
        string? parentId = null,
        int page = 1,
        int pageSize = 200,
        string? scope = null,
        CancellationToken cancellationToken = default)
    {
        var response = await _client.ListFilesAsync(
            new ModuleApiV1.ListFilesRequest
            {
                ParentId = parentId ?? string.Empty,
                Page = page,
                PageSize = pageSize,
                Scope = scope ?? string.Empty,
            },
            Metadata(),
            cancellationToken: cancellationToken);

        return response.Nodes.Select(ToFileNode).ToArray();
    }

    /// <inheritdoc />
    public async Task<DncFileNode?> GetNodeInfoAsync(string nodeId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(nodeId);

        try
        {
            var response = await _client.GetFileInfoAsync(
                new ModuleApiV1.GetFileInfoRequest { NodeId = nodeId },
                Metadata(),
                cancellationToken: cancellationToken);

            return response.Found && response.Node is not null ? ToFileNode(response.Node) : null;
        }
        catch (RpcException ex) when (ex.StatusCode == StatusCode.NotFound)
        {
            return null;
        }
    }

    /// <inheritdoc />
    public async Task<Stream> DownloadFileAsync(string nodeId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(nodeId);

        // Spooled so the caller owns a seekable stream that is independent of the call's lifetime,
        // and so a large attachment is not pinned in the heap.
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
            using var call = _client.DownloadFile(
                new ModuleApiV1.DownloadFileRequest { NodeId = nodeId },
                Metadata(),
                cancellationToken: cancellationToken);

            await foreach (var chunk in call.ResponseStream.ReadAllAsync(cancellationToken))
            {
                if (chunk.Data.Length > 0)
                {
                    await spool.WriteAsync(chunk.Data.Memory, cancellationToken);
                }
            }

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

        var response = await _client.ExtractFileTextAsync(
            new ModuleApiV1.ExtractFileTextRequest
            {
                NodeId = nodeId,
                Offset = offset,
                MaxChars = maxChars,
            },
            Metadata(),
            cancellationToken: cancellationToken);

        return new DncFileExtraction(
            response.Found,
            response.Success,
            EmptyToNull(response.Error),
            response.Text,
            response.TotalChars,
            response.Truncated,
            response.MimeType,
            ParseMetadata(response.Metadata));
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

        var response = await _client.ExtractSheetAsync(
            new ModuleApiV1.ExtractSheetRequest
            {
                NodeId = nodeId,
                Sheet = sheetName ?? string.Empty,
                FromRow = fromRow,
                MaxRows = maxRows,
                MaxColumns = maxColumns,
            },
            Metadata(),
            cancellationToken: cancellationToken);

        return new DncFileSheet(
            response.Found,
            response.Success,
            EmptyToNull(response.Error),
            response.SheetNames.ToArray(),
            EmptyToNull(response.SheetName),
            response.Rows
                .Select(row => new DncFileSheetRow(row.RowNumber, row.Cells.ToArray()))
                .ToArray(),
            response.TotalRows,
            response.MimeType);
    }

    /// <inheritdoc />
    public async Task<DncContentSearchResult> SearchContentAsync(
        string query,
        string? scope = null,
        int page = 1,
        int pageSize = 10,
        CancellationToken cancellationToken = default)
    {
        var response = await _client.SearchContentAsync(
            new ModuleApiV1.SearchContentRequest
            {
                Query = query ?? string.Empty,
                Scope = scope ?? string.Empty,
                Page = page,
                PageSize = pageSize,
            },
            Metadata(),
            cancellationToken: cancellationToken);

        return new DncContentSearchResult(
            response.Success,
            EmptyToNull(response.Error),
            response.TotalCount,
            response.Items
                .Select(item => new DncContentSearchHit(
                    item.NodeId,
                    item.Name,
                    item.PathHint,
                    item.Snippet,
                    item.Score,
                    item.MimeType))
                .ToArray());
    }

    private static IReadOnlyDictionary<string, string> ParseMetadata(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return new Dictionary<string, string>();
        }

        try
        {
            return JsonSerializer.Deserialize<Dictionary<string, string>>(json)
                ?? new Dictionary<string, string>();
        }
        catch (JsonException)
        {
            return new Dictionary<string, string>();
        }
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

        using var call = _client.UploadFile(Metadata(), cancellationToken: cancellationToken);

        await call.RequestStream.WriteAsync(
            new ModuleApiV1.UploadFileRequest
            {
                Metadata = new ModuleApiV1.ModuleFileUploadMetadata
                {
                    ParentId = parentId ?? string.Empty,
                    FileName = fileName,
                    MimeType = contentType ?? string.Empty,
                    TotalSize = totalSize,
                },
            },
            cancellationToken);

        var buffer = new byte[64 * 1024];
        int read;

        while ((read = await content.ReadAsync(buffer, cancellationToken)) > 0)
        {
            await call.RequestStream.WriteAsync(
                new ModuleApiV1.UploadFileRequest
                {
                    Chunk = new ModuleApiV1.FileContentChunk
                    {
                        Data = Google.Protobuf.ByteString.CopyFrom(buffer, 0, read),
                    },
                },
                cancellationToken);
        }

        await call.RequestStream.CompleteAsync();

        var response = await call.ResponseAsync;

        if (response.Node is null)
        {
            throw new DncModuleApiException(
                "MODULE_API_EMPTY_RESPONSE",
                "The core accepted the upload but returned no file node.",
                statusCode: 200);
        }

        return ToFileNode(response.Node);
    }

    /// <inheritdoc />
    public async Task DeleteFileAsync(string nodeId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(nodeId);

        // success = false means "no live node matched", which is the caller's intended end state.
        await _client.DeleteFileAsync(
            new ModuleApiV1.DeleteFileRequest { NodeId = nodeId },
            Metadata(),
            cancellationToken: cancellationToken);
    }

    /// <inheritdoc />
    public async Task<DncFileNode> CreateFolderAsync(
        string? parentId,
        string name,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        var response = await _client.CreateFolderAsync(
            new ModuleApiV1.CreateFolderRequest
            {
                ParentId = parentId ?? string.Empty,
                Name = name,
            },
            Metadata(),
            cancellationToken: cancellationToken);

        return response.Node is null
            ? throw new DncModuleApiException(
                "MODULE_API_EMPTY_RESPONSE",
                "The core accepted the folder request but returned no node.",
                statusCode: 200)
            : ToFileNode(response.Node);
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

        var response = await _client.CreateModuleFileAsync(
            new ModuleApiV1.CreateModuleFileRequest
            {
                ParentId = parentId ?? string.Empty,
                FileName = fileName,
                MimeType = contentType ?? string.Empty,
                ExternalId = externalId,
            },
            Metadata(),
            cancellationToken: cancellationToken);

        return response.Node is null
            ? throw new DncModuleApiException(
                "MODULE_API_EMPTY_RESPONSE",
                "The core accepted the module file request but returned no node.",
                statusCode: 200)
            : ToFileNode(response.Node);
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
            var response = await _client.UpdateModuleFileAsync(
                new ModuleApiV1.UpdateModuleFileRequest
                {
                    NodeId = nodeId,
                    FileName = fileName ?? string.Empty,
                    MimeType = contentType ?? string.Empty,
                    ExternalId = externalId ?? string.Empty,
                },
                Metadata(),
                cancellationToken: cancellationToken);

            return response.Success && response.Node is not null ? ToFileNode(response.Node) : null;
        }
        catch (RpcException ex) when (ex.StatusCode == StatusCode.NotFound)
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

        var response = await _client.CreateModuleFileShareAsync(
            new ModuleApiV1.CreateModuleFileShareRequest
            {
                NodeId = nodeId,
                ShareType = shareType,
                SharedWithId = sharedWithId,
                Permission = permission ?? string.Empty,
                ExpiresAt = expiresAt?.ToString("O", CultureInfo.InvariantCulture) ?? string.Empty,
            },
            Metadata(),
            cancellationToken: cancellationToken);

        if (response.Share is null)
        {
            throw new DncModuleApiException(
                "MODULE_API_EMPTY_RESPONSE",
                "The core accepted the share request but returned no share.",
                statusCode: 200);
        }

        return ToModuleFileShare(response.Share);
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

        var response = await _client.DeleteModuleFileSharesAsync(
            new ModuleApiV1.DeleteModuleFileSharesRequest
            {
                NodeId = nodeId,
                ShareType = shareType,
                SharedWithId = sharedWithId,
            },
            Metadata(),
            cancellationToken: cancellationToken);

        return response.Removed;
    }

    /// <inheritdoc />
    public async Task<DncAnonymousShareLink> CreateAnonymousShareAsync(
        string resourceId,
        DateTimeOffset? expiresAt = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(resourceId);

        var response = await _client.CreateAnonymousShareAsync(
            new ModuleApiV1.CreateAnonymousShareRequest
            {
                ResourceId = resourceId,
                ExpiresAt = expiresAt?.ToString("O", CultureInfo.InvariantCulture) ?? string.Empty,
            },
            Metadata(),
            cancellationToken: cancellationToken);

        if (!response.Success || response.Link is null)
        {
            throw new DncModuleApiException(
                "ANONYMOUS_SHARE_FAILED",
                string.IsNullOrWhiteSpace(response.ErrorMessage)
                    ? "The core did not create the anonymous share link."
                    : response.ErrorMessage,
                statusCode: 200);
        }

        return ToAnonymousShareLink(response.Link);
    }

    /// <inheritdoc />
    public async Task<bool> RevokeAnonymousShareAsync(
        string shareId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(shareId);

        var response = await _client.RevokeAnonymousShareAsync(
            new ModuleApiV1.RevokeAnonymousShareRequest { ShareId = shareId },
            Metadata(),
            cancellationToken: cancellationToken);

        return response.Success;
    }

    /// <inheritdoc />
    public async Task<DncAnonymousShareLink?> RotateAnonymousShareAsync(
        string shareId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(shareId);

        var response = await _client.RotateAnonymousShareAsync(
            new ModuleApiV1.RotateAnonymousShareRequest { ShareId = shareId },
            Metadata(),
            cancellationToken: cancellationToken);

        return response.Success && response.Link is not null
            ? ToAnonymousShareLink(response.Link)
            : null;
    }

    private Metadata Metadata() => _environment.CreateMetadata();

    private static DncModuleFileShare ToModuleFileShare(ModuleApiV1.ModuleFileShare share)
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
            share.ShareId,
            share.NodeId,
            share.ShareType,
            share.SharedWithId,
            share.Permission,
            expiresAt,
            createdAt);
    }

    private static DncAnonymousShareLink ToAnonymousShareLink(ModuleApiV1.AnonymousShareLink link)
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
            link.ShareId,
            link.ModuleId,
            link.ResourceId,
            link.Scope,
            link.Token,
            link.RelativeUrl,
            issuedAt,
            expiresAt);
    }

    private static DncFileNode ToFileNode(ModuleApiV1.ModuleFileNode node) => new(
        node.Id,
        node.Name,
        node.NodeType,
        node.MimeType,
        node.Size,
        node.ParentId,
        node.UpdatedAt)
    {
        ModuleId = EmptyToNull(node.ModuleId),
        ExternalId = EmptyToNull(node.ExternalId),
    };

    private static DncModuleUser ToUser(ModuleApiV1.ModuleUserProfile user) => new(
        user.Id,
        user.DisplayName,
        user.AvatarUrl,
        user.IsActive,
        user.Email);

    private static DncTeam ToTeam(ModuleApiV1.ModuleTeam team) => new(
        team.Id,
        team.OrganizationId,
        team.Name,
        team.Description,
        team.MemberCount,
        team.CreatedAt);

    private static DncMediaLibrarySource ToMediaSource(ModuleApiV1.ModuleMediaLibrarySource source) => new(
        source.SourceKind,
        EmptyToNull(source.FolderId),
        EmptyToNull(source.SharedFolderId),
        EmptyToNull(source.RelativePath),
        source.DisplayPath,
        source.DisplayName,
        source.Enabled);

    private static ModuleApiV1.ModuleMediaLibrarySource ToMediaSourceMessage(DncMediaLibrarySource source) => new()
    {
        SourceKind = source.SourceKind,
        FolderId = source.FolderId ?? string.Empty,
        SharedFolderId = source.SharedFolderId ?? string.Empty,
        RelativePath = source.RelativePath ?? string.Empty,
        DisplayPath = source.DisplayPath,
        DisplayName = source.DisplayName,
        Enabled = source.Enabled,
    };

    private static DncMediaLibraryFolder ToMediaFolder(ModuleApiV1.ModuleMediaLibraryFolder folder) => new(
        folder.Id,
        folder.Name,
        folder.NodeType,
        folder.IsVirtual,
        EmptyToNull(folder.VirtualSourceKind),
        EmptyToNull(folder.VirtualSourceId),
        EmptyToNull(folder.VirtualRelativePath),
        EmptyToNull(folder.IconName));

    private static string? EmptyToNull(string value) => string.IsNullOrEmpty(value) ? null : value;
}
