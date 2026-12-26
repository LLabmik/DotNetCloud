using DotNetCloud.Core.Server.Rest;

namespace DotNetCloud.Core.Server.Extensions;

/// <summary>
/// Maps the internal module REST facade.
/// </summary>
/// <remarks>
/// The facade is mounted under <c>/internal/moduleapi/v1</c> on the core's own listener. It is for
/// process-isolated module backends that have no gRPC client: identity comes from the same
/// <c>dnc-module-id</c>/<c>dnc-module-token</c> credential and optional <c>dnc-user-assertion</c> the
/// gRPC surface uses, and every request is evaluated by the same interceptors (see
/// <see cref="ModuleRestApiService"/>). It is not a browser-facing API: module UI traffic goes
/// through the <c>/api/v1/*</c> proxy with the user's own session.
/// </remarks>
internal static class ModuleRestEndpointExtensions
{
    /// <summary>The path prefix the facade is mounted under.</summary>
    internal const string Prefix = "/internal/moduleapi/v1";

    /// <summary>Maps the module REST endpoints.</summary>
    /// <param name="app">The web application.</param>
    /// <returns>The web application for chaining.</returns>
    public static WebApplication MapModuleApiRestEndpoints(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);

        var group = app.MapGroup(Prefix);

        // Health proves the credential; it deliberately maps to no data.
        group.MapGet("/health", (HttpContext http, ModuleRestApiService api) => api.GetHealthAsync(http));

        group.MapGet("/me", (HttpContext http, ModuleRestApiService api) => api.GetMeAsync(http));
        group.MapGet("/users", (HttpContext http, ModuleRestApiService api, string? query, int? limit) =>
            api.SearchUsersAsync(http, query, limit));
        group.MapGet("/users/{userId}", (HttpContext http, ModuleRestApiService api, string userId) =>
            api.GetUserAsync(http, userId));
        group.MapGet("/users/{userId}/groups", (HttpContext http, ModuleRestApiService api, string userId) =>
            api.GetGroupsForUserAsync(http, userId));
        group.MapGet("/users/{userId}/teams", (HttpContext http, ModuleRestApiService api, string userId) =>
            api.GetTeamsForUserAsync(http, userId));
        group.MapGet("/me/teams", (HttpContext http, ModuleRestApiService api) => api.GetMyTeamsAsync(http));

        group.MapGet("/groups/{groupId}", (HttpContext http, ModuleRestApiService api, string groupId) =>
            api.GetGroupAsync(http, groupId));
        group.MapGet("/teams/{teamId}", (HttpContext http, ModuleRestApiService api, string teamId) =>
            api.GetTeamAsync(http, teamId));

        group.MapPost("/notifications",
            (HttpContext http, ModuleRestApiService api, ModuleRestContracts.NotificationRequest request) =>
                api.SendNotificationAsync(http, request));
        group.MapPost("/events",
            (HttpContext http, ModuleRestApiService api, ModuleRestContracts.EventRequest request) =>
                api.PublishEventAsync(http, request));
        group.MapPost("/search/index",
            (HttpContext http, ModuleRestApiService api, ModuleRestContracts.SearchIndexRequest request) =>
                api.SubmitSearchIndexAsync(http, request));
        group.MapPost("/realtime/broadcast",
            (HttpContext http, ModuleRestApiService api, ModuleRestContracts.RealtimeBroadcastRequest request) =>
                api.BroadcastRealtimeEventAsync(http, request));
        group.MapPost("/audit",
            (HttpContext http, ModuleRestApiService api, ModuleRestContracts.AuditRequest request) =>
                api.LogAuditAsync(http, request));
        group.MapPost("/admin/operations",
            (HttpContext http, ModuleRestApiService api, ModuleRestContracts.AdminOperationRequest request) =>
                api.ExecuteAdminOperationAsync(http, request));

        group.MapGet("/settings/{key}", (HttpContext http, ModuleRestApiService api, string key) =>
            api.GetSettingAsync(http, key));
        group.MapPut("/settings/{key}",
            (HttpContext http, ModuleRestApiService api, string key, ModuleRestContracts.SettingRequest request) =>
                api.SetSettingAsync(http, key, request));

        group.MapGet("/consent/scopes", (HttpContext http, ModuleRestApiService api) =>
            api.GetGrantedScopesAsync(http));
        group.MapGet("/consent/{userId}", (HttpContext http, ModuleRestApiService api, string userId) =>
            api.CheckUserConsentAsync(http, userId));

        // Files (IFileDirectory / IFileWriter). The request body is the file content on POST, and the
        // response body is the file content on GET, so neither side needs a base64 envelope.
        group.MapGet("/files", (HttpContext http, ModuleRestApiService api, string? parentId, int? page, int? pageSize, string? scope) =>
            api.ListFilesAsync(http, parentId, page, pageSize, scope));
        group.MapGet("/files/{nodeId}", (HttpContext http, ModuleRestApiService api, string nodeId) =>
            api.GetFileInfoAsync(http, nodeId));
        group.MapGet("/files/{nodeId}/content", (HttpContext http, ModuleRestApiService api, string nodeId) =>
            api.DownloadFileAsync(http, nodeId));
        group.MapPost("/files/{nodeId}/extract-text",
            (HttpContext http, ModuleRestApiService api, string nodeId, int? offset, int? maxChars) =>
                api.ExtractFileTextAsync(http, nodeId, offset, maxChars));
        group.MapPost("/files/{nodeId}/extract-sheet",
            (HttpContext http, ModuleRestApiService api, string nodeId, string? sheet, int? fromRow, int? maxRows, int? maxColumns) =>
                api.ExtractSheetAsync(http, nodeId, sheet, fromRow, maxRows, maxColumns));
        group.MapGet("/files/search-content",
            (HttpContext http, ModuleRestApiService api, string? query, string? scope, int? page, int? pageSize) =>
                api.SearchContentAsync(http, query, scope, page, pageSize));
        group.MapPost("/files", (HttpContext http, ModuleRestApiService api, string? parentId, string fileName, string? contentType) =>
            api.UploadFileAsync(http, parentId, fileName, contentType));
        group.MapDelete("/files/{nodeId}", (HttpContext http, ModuleRestApiService api, string nodeId) =>
            api.DeleteFileAsync(http, nodeId));
        group.MapPost("/files/folders", (HttpContext http, ModuleRestApiService api, string? parentId, string name) =>
            api.CreateFolderAsync(http, parentId, name));
        group.MapPost("/files/module-files",
            (HttpContext http, ModuleRestApiService api, ModuleRestContracts.CreateModuleFileRequest request) =>
                api.CreateModuleFileAsync(http, request));
        group.MapMethods("/files/module-files/{nodeId}", ["PATCH"],
            (HttpContext http, ModuleRestApiService api, string nodeId, ModuleRestContracts.UpdateModuleFileRequest request) =>
                api.UpdateModuleFileAsync(http, nodeId, request));
        group.MapPost("/files/module-files/{nodeId}/shares",
            (HttpContext http, ModuleRestApiService api, string nodeId, ModuleRestContracts.CreateModuleFileShareRequest request) =>
                api.CreateModuleFileShareAsync(http, nodeId, request));
        group.MapDelete("/files/module-files/{nodeId}/shares",
            (HttpContext http, ModuleRestApiService api, string nodeId, string? shareType, string? sharedWithId) =>
                api.DeleteModuleFileSharesAsync(http, nodeId, shareType, sharedWithId));

        // Anonymous share links (IModuleShareLinks): read-only viewer grants for module resources.
        group.MapPost("/anonymous-shares",
            (HttpContext http, ModuleRestApiService api, ModuleRestContracts.CreateAnonymousShareRequest request) =>
                api.CreateAnonymousShareAsync(http, request));
        group.MapPost("/anonymous-shares/{shareId}/revoke",
            (HttpContext http, ModuleRestApiService api, string shareId) =>
                api.RevokeAnonymousShareAsync(http, shareId));
        group.MapPost("/anonymous-shares/{shareId}/rotate",
            (HttpContext http, ModuleRestApiService api, string shareId) =>
                api.RotateAnonymousShareAsync(http, shareId));

        // Media library (IMediaLibrary): per-module sources, folder picker and core-side scans.
        group.MapGet("/media-library/sources", (HttpContext http, ModuleRestApiService api) =>
            api.GetMediaLibrarySourcesAsync(http));
        group.MapPut("/media-library/sources",
            (HttpContext http, ModuleRestApiService api, ModuleRestContracts.MediaSourcesRequest request) =>
                api.SetMediaLibrarySourcesAsync(http, request));
        group.MapGet("/media-library/folders", (HttpContext http, ModuleRestApiService api, string? parentId) =>
            api.ListMediaLibraryFoldersAsync(http, parentId));
        group.MapGet("/media-library/folders/{folderId}", (HttpContext http, ModuleRestApiService api, string folderId) =>
            api.GetMediaLibraryFolderAsync(http, folderId));
        group.MapPost("/media-library/scans", (HttpContext http, ModuleRestApiService api) =>
            api.StartMediaLibraryScanAsync(http));
        group.MapGet("/media-library/scans/{scanId}", (HttpContext http, ModuleRestApiService api, string scanId) =>
            api.GetMediaLibraryScanStatusAsync(http, scanId));
        group.MapPost("/media-library/scans/{scanId}/cancel", (HttpContext http, ModuleRestApiService api, string scanId) =>
            api.CancelMediaLibraryScanAsync(http, scanId));
        group.MapPost("/media-library/count-not-in-sources",
            (HttpContext http, ModuleRestApiService api, ModuleRestContracts.MediaSourcesRequest request) =>
                api.CountMediaLibraryItemsNotInSourcesAsync(http, request));
        group.MapPost("/media-library/prune-not-in-sources",
            (HttpContext http, ModuleRestApiService api, ModuleRestContracts.MediaSourcesRequest request) =>
                api.PruneMediaLibraryItemsNotInSourcesAsync(http, request));

        return app;
    }
}
