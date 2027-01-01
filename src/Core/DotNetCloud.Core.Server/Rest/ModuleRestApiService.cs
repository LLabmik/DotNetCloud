using System.Diagnostics;
using DotNetCloud.Core.Errors;
using DotNetCloud.Core.Server.Grpc.Interceptors;
using DotNetCloud.Core.Server.Grpc.ModuleAccess;
using DotNetCloud.Core.Server.Grpc.Services;
using DotNetCloud.Core.Services.ModuleApis;
using Grpc.Core;
using Api = DotNetCloud.Core.Grpc.ModuleApi.V1;

namespace DotNetCloud.Core.Server.Rest;

/// <summary>
/// Canonical gRPC method paths the REST facade maps onto, so both surfaces share one capability
/// catalog entry, one rate-limit category and one audit trail.
/// </summary>
internal static class ModuleRestMethods
{
    private const string Service = "/dotnetcloud.moduleapi.v1.ModuleApi/";

    /// <summary><c>GET /me</c>.</summary>
    public const string GetCurrentUserContext = Service + "GetCurrentUserContext";

    /// <summary><c>GET /users/{userId}</c>.</summary>
    public const string GetUser = Service + "GetUser";

    /// <summary><c>GET /users?query=</c>.</summary>
    public const string SearchUsers = Service + "SearchUsers";

    /// <summary><c>GET /groups/{groupId}</c>.</summary>
    public const string GetGroup = Service + "GetGroup";

    /// <summary><c>GET /users/{userId}/groups</c>.</summary>
    public const string GetGroupsForUser = Service + "GetGroupsForUser";

    /// <summary><c>GET /teams/{teamId}</c>.</summary>
    public const string GetTeam = Service + "GetTeam";

    /// <summary><c>GET /users/{userId}/teams</c>.</summary>
    public const string GetTeamsForUser = Service + "GetTeamsForUser";

    /// <summary><c>POST /notifications</c>.</summary>
    public const string SendNotification = Service + "SendNotification";

    /// <summary><c>POST /events</c>.</summary>
    public const string PublishEvent = Service + "PublishEvent";

    /// <summary><c>POST /search/index</c>.</summary>
    public const string SubmitSearchIndex = Service + "SubmitSearchIndex";

    /// <summary><c>POST /realtime/broadcast</c>.</summary>
    public const string BroadcastRealtimeEvent = Service + "BroadcastRealtimeEvent";

    /// <summary><c>POST /audit</c>.</summary>
    public const string LogAudit = Service + "LogAudit";

    /// <summary><c>GET /settings/{key}</c>.</summary>
    public const string GetSetting = Service + "GetSetting";

    /// <summary><c>PUT /settings/{key}</c>.</summary>
    public const string SetSetting = Service + "SetSetting";

    /// <summary><c>GET /consent/{userId}</c>.</summary>
    public const string CheckUserConsent = Service + "CheckUserConsent";

    /// <summary><c>GET /consent/scopes</c>.</summary>
    public const string GetGrantedScopes = Service + "GetGrantedScopes";

    /// <summary><c>GET /files</c>.</summary>
    public const string ListFiles = Service + "ListFiles";

    /// <summary><c>GET /files/{nodeId}</c>.</summary>
    public const string GetFileInfo = Service + "GetFileInfo";

    /// <summary><c>GET /files/{nodeId}/content</c>.</summary>
    public const string DownloadFile = Service + "DownloadFile";

    /// <summary><c>POST /files/{nodeId}/extract-text</c>.</summary>
    public const string ExtractFileText = Service + "ExtractFileText";

    /// <summary><c>POST /files/{nodeId}/extract-sheet</c>.</summary>
    public const string ExtractSheet = Service + "ExtractSheet";

    /// <summary><c>GET /files/search-content</c>.</summary>
    public const string SearchContent = Service + "SearchContent";

    /// <summary><c>POST /files</c>.</summary>
    public const string UploadFile = Service + "UploadFile";

    /// <summary><c>DELETE /files/{nodeId}</c>.</summary>
    public const string DeleteFile = Service + "DeleteFile";

    /// <summary><c>POST /files/folders</c>.</summary>
    public const string CreateFolder = Service + "CreateFolder";

    /// <summary><c>POST /files/module-files</c>.</summary>
    public const string CreateModuleFile = Service + "CreateModuleFile";

    /// <summary><c>PATCH /files/module-files/{nodeId}</c>.</summary>
    public const string UpdateModuleFile = Service + "UpdateModuleFile";

    /// <summary><c>POST /files/module-files/{nodeId}/shares</c>.</summary>
    public const string CreateModuleFileShare = Service + "CreateModuleFileShare";

    /// <summary><c>DELETE /files/module-files/{nodeId}/shares</c>.</summary>
    public const string DeleteModuleFileShares = Service + "DeleteModuleFileShares";

    /// <summary><c>POST /anonymous-shares</c>.</summary>
    public const string CreateAnonymousShare = Service + "CreateAnonymousShare";

    /// <summary><c>POST /anonymous-shares/{shareId}/revoke</c>.</summary>
    public const string RevokeAnonymousShare = Service + "RevokeAnonymousShare";

    /// <summary><c>POST /anonymous-shares/{shareId}/rotate</c>.</summary>
    public const string RotateAnonymousShare = Service + "RotateAnonymousShare";

    /// <summary><c>GET /media-library/sources</c>.</summary>
    public const string GetMediaLibrarySources = Service + "GetMediaLibrarySources";

    /// <summary><c>PUT /media-library/sources</c>.</summary>
    public const string SetMediaLibrarySources = Service + "SetMediaLibrarySources";

    /// <summary><c>GET /media-library/folders</c>.</summary>
    public const string ListMediaLibraryFolders = Service + "ListMediaLibraryFolders";

    /// <summary><c>GET /media-library/folders/{folderId}</c>.</summary>
    public const string GetMediaLibraryFolder = Service + "GetMediaLibraryFolder";

    /// <summary><c>POST /media-library/scans</c>.</summary>
    public const string StartMediaLibraryScan = Service + "StartMediaLibraryScan";

    /// <summary><c>GET /media-library/scans/{scanId}</c>.</summary>
    public const string GetMediaLibraryScanStatus = Service + "GetMediaLibraryScanStatus";

    /// <summary><c>POST /media-library/scans/{scanId}/cancel</c>.</summary>
    public const string CancelMediaLibraryScan = Service + "CancelMediaLibraryScan";

    /// <summary><c>POST /media-library/count-not-in-sources</c>.</summary>
    public const string CountMediaLibraryItemsNotInSources = Service + "CountMediaLibraryItemsNotInSources";

    /// <summary><c>POST /media-library/prune-not-in-sources</c>.</summary>
    public const string PruneMediaLibraryItemsNotInSources = Service + "PruneMediaLibraryItemsNotInSources";

    /// <summary><c>POST /health</c>.</summary>
    public const string ReportHealth = Service + "ReportHealth";

    /// <summary><c>POST /admin/operations</c>.</summary>
    public const string ExecuteAdminOperation = Service + "ExecuteAdminOperation";
}

/// <summary>
/// Implements the internal module REST facade: JSON over the module credential and user assertion,
/// evaluated by the same interceptors that guard the gRPC listener.
/// </summary>
/// <remarks>
/// <para>
/// This class holds no authorization policy of its own. Each request is wrapped in a
/// <see cref="ModuleHttpServerCallContext"/> and pushed through
/// <c>AuthenticationInterceptor</c> → <c>CallerContextInterceptor</c> →
/// <c>ModuleRateLimitInterceptor</c> → <c>ModuleAccessInterceptor</c>, then handed to the canonical
/// <see cref="ModuleApiV1Service"/>. A rule added to any of those interceptors therefore applies to
/// both transports at once.
/// </para>
/// <para>
/// Failures are returned as <see cref="ApiErrorResponse"/> with the error code from the gRPC
/// <c>error-code</c> trailer when present, so a REST caller sees the same stable code a gRPC caller
/// would (for example <c>CAP_NOT_GRANTED</c> or <c>MODULE_RATE_LIMITED</c>).
/// </para>
/// </remarks>
internal sealed class ModuleRestApiService
{
    private readonly ModuleApiV1Service _api;
    private readonly AuthenticationInterceptor _authentication;
    private readonly CallerContextInterceptor _callerContext;
    private readonly ModuleRateLimitInterceptor _rateLimit;
    private readonly ModuleAccessInterceptor _access;
    private readonly Services.ModuleFileAccessService _files;

    /// <summary>Initializes a new instance of the <see cref="ModuleRestApiService"/> class.</summary>
    /// <param name="api">The canonical module API implementation.</param>
    /// <param name="authentication">The transport credential check.</param>
    /// <param name="callerContext">The caller-context (user assertion) check.</param>
    /// <param name="rateLimit">The per-module rate limiter.</param>
    /// <param name="access">The capability evaluator adapter.</param>
    /// <param name="files">Broker for the file capabilities.</param>
    public ModuleRestApiService(
        ModuleApiV1Service api,
        AuthenticationInterceptor authentication,
        CallerContextInterceptor callerContext,
        ModuleRateLimitInterceptor rateLimit,
        ModuleAccessInterceptor access,
        Services.ModuleFileAccessService files)
    {
        _api = api;
        _authentication = authentication;
        _callerContext = callerContext;
        _rateLimit = rateLimit;
        _access = access;
        _files = files;
    }

    /// <summary>Gets the authenticated module id for a request that already passed the pipeline.</summary>
    /// <param name="context">A context that has completed the pipeline.</param>
    /// <returns>The verified module id.</returns>
    public static string GetModuleId(ServerCallContext context) =>
        context.UserState.TryGetValue("ModuleId", out var value) && value is string moduleId
            ? moduleId
            : "unknown";

    /// <summary>Handles <c>GET /me</c>.</summary>
    /// <param name="http">The HTTP request.</param>
    /// <returns>The response.</returns>
    public Task<IResult> GetMeAsync(HttpContext http) =>
        ExecuteAsync(http, ModuleRestMethods.GetCurrentUserContext, async context =>
        {
            var response = await _api.GetCurrentUserContext(new Api.GetCurrentUserContextRequest(), context);

            return Json(new
            {
                userId = response.UserId,
                displayName = response.DisplayName,
                email = response.Email,
                locale = response.Locale,
                timezone = response.Timezone,
                roles = response.Roles,
            });
        });

    /// <summary>Handles <c>GET /users/{userId}</c>.</summary>
    /// <param name="http">The HTTP request.</param>
    /// <param name="userId">The user to look up.</param>
    /// <returns>The response.</returns>
    public Task<IResult> GetUserAsync(HttpContext http, string userId) =>
        ExecuteAsync(http, ModuleRestMethods.GetUser, async context =>
        {
            var response = await _api.GetUser(new Api.GetUserRequest { UserId = userId }, context);

            return Json(new
            {
                found = response.Found,
                user = response.User is null ? null : ToProfile(response.User),
            });
        });

    /// <summary>Handles <c>GET /users?query=</c>.</summary>
    /// <param name="http">The HTTP request.</param>
    /// <param name="query">The search term.</param>
    /// <param name="limit">Maximum results (defaults to 20, capped at 50).</param>
    /// <returns>The response.</returns>
    public Task<IResult> SearchUsersAsync(HttpContext http, string? query, int? limit) =>
        ExecuteAsync(http, ModuleRestMethods.SearchUsers, async context =>
        {
            var response = await _api.SearchUsers(
                new Api.SearchUsersRequest
                {
                    Query = query ?? string.Empty,
                    MaxResults = Math.Clamp(limit ?? 20, 1, 50),
                },
                context);

            return Json(new { users = response.Users.Select(ToProfile).ToArray() });
        });

    /// <summary>Handles <c>GET /groups/{groupId}</c>.</summary>
    /// <param name="http">The HTTP request.</param>
    /// <param name="groupId">The group to look up.</param>
    /// <returns>The response.</returns>
    public Task<IResult> GetGroupAsync(HttpContext http, string groupId) =>
        ExecuteAsync(http, ModuleRestMethods.GetGroup, async context =>
        {
            var response = await _api.GetGroup(new Api.GetGroupRequest { GroupId = groupId }, context);

            return Json(new
            {
                found = response.Found,
                group = response.Group is null ? null : ToGroup(response.Group),
            });
        });

    /// <summary>Handles <c>GET /users/{userId}/groups</c>.</summary>
    /// <param name="http">The HTTP request.</param>
    /// <param name="userId">The user whose groups are requested.</param>
    /// <returns>The response.</returns>
    public Task<IResult> GetGroupsForUserAsync(HttpContext http, string userId) =>
        ExecuteAsync(http, ModuleRestMethods.GetGroupsForUser, async context =>
        {
            var response = await _api.GetGroupsForUser(
                new Api.GetGroupsForUserRequest { UserId = userId },
                context);

            return Json(new { groups = response.Groups.Select(ToGroup).ToArray() });
        });

    /// <summary>Handles <c>GET /teams/{teamId}</c>.</summary>
    /// <param name="http">The HTTP request.</param>
    /// <param name="teamId">The team to look up.</param>
    /// <returns>The response.</returns>
    public Task<IResult> GetTeamAsync(HttpContext http, string teamId) =>
        ExecuteAsync(http, ModuleRestMethods.GetTeam, async context =>
        {
            var response = await _api.GetTeam(new Api.GetTeamRequest { TeamId = teamId }, context);

            return Json(new
            {
                found = response.Found,
                team = response.Team is null ? null : ToTeam(response.Team),
            });
        });

    /// <summary>Handles <c>GET /users/{userId}/teams</c>.</summary>
    /// <param name="http">The HTTP request.</param>
    /// <param name="userId">The user whose teams are requested.</param>
    /// <returns>The response.</returns>
    public Task<IResult> GetTeamsForUserAsync(HttpContext http, string userId) =>
        ExecuteAsync(http, ModuleRestMethods.GetTeamsForUser, async context =>
        {
            var response = await _api.GetTeamsForUser(
                new Api.GetTeamsForUserRequest { UserId = userId },
                context);

            return Json(new { teams = response.Teams.Select(ToTeam).ToArray() });
        });

    /// <summary>Handles <c>GET /me/teams</c>: the acting user's teams.</summary>
    /// <param name="http">The HTTP request.</param>
    /// <returns>The acting user's teams.</returns>
    public Task<IResult> GetMyTeamsAsync(HttpContext http) =>
        ExecuteAsync(http, ModuleRestMethods.GetTeamsForUser, async context =>
        {
            var (_, userId) = RequireActingUser(context);

            var response = await _api.GetTeamsForUser(
                new Api.GetTeamsForUserRequest { UserId = userId.ToString() },
                context);

            return Json(new { teams = response.Teams.Select(ToTeam).ToArray() });
        });

    /// <summary>Handles <c>POST /admin/operations</c>.</summary>
    /// <param name="http">The HTTP request.</param>
    /// <param name="request">The allowlisted administration operation.</param>
    /// <returns>The response.</returns>
    public Task<IResult> ExecuteAdminOperationAsync(
        HttpContext http,
        ModuleRestContracts.AdminOperationRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        return ExecuteAsync(http, ModuleRestMethods.ExecuteAdminOperation, async context =>
        {
            var response = await _api.ExecuteAdminOperation(request.ToProto(), context);

            return Json(new
            {
                succeeded = response.Succeeded,
                status = response.Status.ToString(),
                output = response.Output,
                errorMessage = response.ErrorMessage,
            });
        });
    }

    /// <summary>Handles <c>POST /notifications</c>.</summary>
    /// <param name="http">The HTTP request.</param>
    /// <param name="request">The notification to send.</param>
    /// <returns>The response.</returns>
    public Task<IResult> SendNotificationAsync(HttpContext http, ModuleRestContracts.NotificationRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        return ExecuteAsync(http, ModuleRestMethods.SendNotification, async context =>
        {
            var response = await _api.SendNotification(request.ToProto(), context);

            return Json(new { success = response.Success, deliveredCount = response.DeliveredCount });
        });
    }

    /// <summary>Handles <c>POST /events</c>.</summary>
    /// <param name="http">The HTTP request.</param>
    /// <param name="request">The event to publish.</param>
    /// <returns>The response.</returns>
    public Task<IResult> PublishEventAsync(HttpContext http, ModuleRestContracts.EventRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        return ExecuteAsync(http, ModuleRestMethods.PublishEvent, async context =>
        {
            var response = await _api.PublishEvent(request.ToProto(), context);
            var status = response.Success ? StatusCodes.Status200OK : StatusCodes.Status400BadRequest;

            return Results.Json(new { success = response.Success, error = response.Error }, statusCode: status);
        });
    }

    /// <summary>Handles <c>POST /search/index</c>.</summary>
    /// <param name="http">The HTTP request.</param>
    /// <param name="request">The index request.</param>
    /// <returns>The response.</returns>
    public Task<IResult> SubmitSearchIndexAsync(HttpContext http, ModuleRestContracts.SearchIndexRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        return ExecuteAsync(http, ModuleRestMethods.SubmitSearchIndex, async context =>
        {
            var response = await _api.SubmitSearchIndex(request.ToProto(), context);

            return Json(new { success = response.Success });
        });
    }

    /// <summary>Handles <c>POST /realtime/broadcast</c>.</summary>
    /// <param name="http">The HTTP request.</param>
    /// <param name="request">The broadcast.</param>
    /// <returns>The response.</returns>
    public Task<IResult> BroadcastRealtimeEventAsync(
        HttpContext http,
        ModuleRestContracts.RealtimeBroadcastRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        return ExecuteAsync(http, ModuleRestMethods.BroadcastRealtimeEvent, async context =>
        {
            var response = await _api.BroadcastRealtimeEvent(request.ToProto(), context);

            return Json(new { success = response.Success });
        });
    }

    /// <summary>Handles <c>POST /audit</c>.</summary>
    /// <param name="http">The HTTP request.</param>
    /// <param name="request">The audit entry.</param>
    /// <returns>The response.</returns>
    public Task<IResult> LogAuditAsync(HttpContext http, ModuleRestContracts.AuditRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        return ExecuteAsync(http, ModuleRestMethods.LogAudit, async context =>
        {
            var response = await _api.LogAudit(request.ToProto(), context);

            return Json(new { success = response.Success });
        });
    }

    /// <summary>Handles <c>GET /settings/{key}</c>.</summary>
    /// <param name="http">The HTTP request.</param>
    /// <param name="key">The setting key.</param>
    /// <returns>The response.</returns>
    public Task<IResult> GetSettingAsync(HttpContext http, string key) =>
        ExecuteAsync(http, ModuleRestMethods.GetSetting, async context =>
        {
            var response = await _api.GetSetting(new Api.GetSettingRequest { Key = key }, context);

            return Json(new { found = response.Found, value = response.Value });
        });

    /// <summary>Handles <c>PUT /settings/{key}</c>.</summary>
    /// <param name="http">The HTTP request.</param>
    /// <param name="key">The setting key.</param>
    /// <param name="request">The value to store.</param>
    /// <returns>The response.</returns>
    public Task<IResult> SetSettingAsync(
        HttpContext http,
        string key,
        ModuleRestContracts.SettingRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        return ExecuteAsync(http, ModuleRestMethods.SetSetting, async context =>
        {
            var canonical = request.ToProto();
            canonical.Key = key;

            var response = await _api.SetSetting(canonical, context);

            return Json(new { success = response.Success });
        });
    }

    /// <summary>Handles <c>GET /consent/{userId}</c> (answers 501 until phase A3).</summary>
    /// <param name="http">The HTTP request.</param>
    /// <param name="userId">The user to check.</param>
    /// <returns>The response.</returns>
    public Task<IResult> CheckUserConsentAsync(HttpContext http, string userId) =>
        ExecuteAsync(http, ModuleRestMethods.CheckUserConsent, async context =>
        {
            var canonical = new Api.CheckUserConsentRequest { UserId = userId };
            var response = await _api.CheckUserConsent(canonical, context);

            return Json(new { granted = response.Granted, missingScopes = response.MissingScopes });
        });

    /// <summary>Handles <c>GET /consent/scopes</c> (answers 501 until phase A3).</summary>
    /// <param name="http">The HTTP request.</param>
    /// <returns>The response.</returns>
    public Task<IResult> GetGrantedScopesAsync(HttpContext http) =>
        ExecuteAsync(http, ModuleRestMethods.GetGrantedScopes, async context =>
        {
            var response = await _api.GetGrantedScopes(new Api.GetGrantedScopesRequest(), context);

            return Json(new { scopes = response.Scopes });
        });

    // --- Files (IFileDirectory / IFileWriter) ----------------------------------------------------

    /// <summary>Handles <c>GET /files?parentId=</c>: lists one folder of the acting user's files.</summary>
    /// <param name="http">The HTTP request.</param>
    /// <param name="parentId">Folder to list; empty or absent lists the user's root.</param>
    /// <param name="page">One-based page number.</param>
    /// <param name="pageSize">Requested page size (the core caps it).</param>
    /// <param name="scope">Listing scope: <c>own</c> (default), <c>shared</c> or <c>visible</c>.</param>
    /// <returns>The folder listing.</returns>
    public Task<IResult> ListFilesAsync(HttpContext http, string? parentId, int? page, int? pageSize, string? scope = null) =>
        ExecuteAsync(http, ModuleRestMethods.ListFiles, async context =>
        {
            var response = await _api.ListFiles(
                new Api.ListFilesRequest
                {
                    ParentId = parentId ?? string.Empty,
                    Page = page ?? 1,
                    PageSize = pageSize ?? 200,
                    Scope = scope ?? string.Empty,
                },
                context);

            return Json(new
            {
                nodes = response.Nodes.Select(ToFileNode).ToArray(),
                totalCount = response.TotalCount,
            });
        });

    /// <summary>Handles <c>GET /files/{nodeId}</c>: resolves metadata for one node.</summary>
    /// <param name="http">The HTTP request.</param>
    /// <param name="nodeId">The file or folder node.</param>
    /// <returns>The node, or <c>found = false</c> when it is unknown or not owned by the user.</returns>
    public Task<IResult> GetFileInfoAsync(HttpContext http, string nodeId) =>
        ExecuteAsync(http, ModuleRestMethods.GetFileInfo, async context =>
        {
            var (moduleId, userId) = RequireActingUser(context);

            if (!Guid.TryParse(nodeId, out var id) || id == Guid.Empty)
            {
                throw new RpcException(new Status(StatusCode.InvalidArgument, "nodeId must be a GUID."));
            }

            var node = await _files.GetNodeInfoAsync(moduleId, userId, id, context.CancellationToken);

            return Json(new
            {
                found = node is not null,
                node = node is null ? null : ToFileNode(node),
            });
        });

    /// <summary>Handles <c>GET /files/{nodeId}/content</c>: streams one file's current content.</summary>
    /// <param name="http">The HTTP request.</param>
    /// <param name="nodeId">The file node.</param>
    /// <returns>The content stream.</returns>
    /// <remarks>
    /// The facade streams straight from the Files module's spooled content. The MIME type is not
    /// echoed: the caller already listed the folder and knows which node it asked for, and a wrong
    /// content type is worse than a generic one for a byte-exact copy.
    /// </remarks>
    public Task<IResult> DownloadFileAsync(HttpContext http, string nodeId) =>
        ExecuteAsync(http, ModuleRestMethods.DownloadFile, async context =>
        {
            var (moduleId, userId) = RequireActingUser(context);

            if (!Guid.TryParse(nodeId, out var id))
            {
                throw new RpcException(new Status(StatusCode.InvalidArgument, "nodeId must be a GUID."));
            }

            var read = await _files.OpenReadAsync(moduleId, userId, id, context.CancellationToken);

            return Results.Stream(read.Content!, "application/octet-stream");
        });

    /// <summary>Handles <c>POST /files/{nodeId}/extract-text</c>: extracts bounded text from a document.</summary>
    /// <param name="http">The HTTP request.</param>
    /// <param name="nodeId">The document node.</param>
    /// <param name="offset">Zero-based character offset.</param>
    /// <param name="maxChars">Maximum characters to return.</param>
    /// <returns>The extracted slice and metadata.</returns>
    public Task<IResult> ExtractFileTextAsync(HttpContext http, string nodeId, int? offset, int? maxChars) =>
        ExecuteAsync(http, ModuleRestMethods.ExtractFileText, async context =>
        {
            var response = await _api.ExtractFileText(
                new Api.ExtractFileTextRequest
                {
                    NodeId = nodeId,
                    Offset = offset ?? 0,
                    MaxChars = maxChars ?? 0,
                },
                context);

            return Json(new
            {
                found = response.Found,
                success = response.Success,
                error = response.Error,
                text = response.Text,
                totalChars = response.TotalChars,
                truncated = response.Truncated,
                mimeType = response.MimeType,
                metadata = string.IsNullOrWhiteSpace(response.Metadata)
                    ? new Dictionary<string, string>()
                    : System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(response.Metadata),
            });
        });

    /// <summary>Handles <c>POST /files/{nodeId}/extract-sheet</c>: reads a bounded spreadsheet range.</summary>
    /// <param name="http">The HTTP request.</param>
    /// <param name="nodeId">The spreadsheet node.</param>
    /// <param name="sheet">Sheet name; empty reads the first sheet.</param>
    /// <param name="fromRow">1-based first row.</param>
    /// <param name="maxRows">Maximum rows; 0 lists sheet names only.</param>
    /// <param name="maxColumns">Maximum columns per row.</param>
    /// <returns>The sheet names and rows.</returns>
    public Task<IResult> ExtractSheetAsync(
        HttpContext http,
        string nodeId,
        string? sheet,
        int? fromRow,
        int? maxRows,
        int? maxColumns) =>
        ExecuteAsync(http, ModuleRestMethods.ExtractSheet, async context =>
        {
            var response = await _api.ExtractSheet(
                new Api.ExtractSheetRequest
                {
                    NodeId = nodeId,
                    Sheet = sheet ?? string.Empty,
                    FromRow = fromRow ?? 1,
                    MaxRows = maxRows ?? 50,
                    MaxColumns = maxColumns ?? 30,
                },
                context);

            return Json(new
            {
                found = response.Found,
                success = response.Success,
                error = response.Error,
                sheetNames = response.SheetNames.ToArray(),
                sheetName = response.SheetName,
                totalRows = response.TotalRows,
                mimeType = response.MimeType,
                rows = response.Rows.Select(row => new
                {
                    rowNumber = row.RowNumber,
                    cells = row.Cells.ToArray(),
                }).ToArray(),
            });
        });

    /// <summary>Handles <c>GET /files/search-content</c>: full-text search across visible files.</summary>
    /// <param name="http">The HTTP request.</param>
    /// <param name="query">The search text.</param>
    /// <param name="scope">Reserved for future scope filtering.</param>
    /// <param name="page">One-based page number.</param>
    /// <param name="pageSize">Requested page size (capped at 10).</param>
    /// <returns>The matching files.</returns>
    public Task<IResult> SearchContentAsync(HttpContext http, string? query, string? scope, int? page, int? pageSize) =>
        ExecuteAsync(http, ModuleRestMethods.SearchContent, async context =>
        {
            var response = await _api.SearchContent(
                new Api.SearchContentRequest
                {
                    Query = query ?? string.Empty,
                    Scope = scope ?? string.Empty,
                    Page = page ?? 1,
                    PageSize = pageSize ?? 10,
                },
                context);

            return Json(new
            {
                success = response.Success,
                error = response.Error,
                totalCount = response.TotalCount,
                items = response.Items.Select(item => new
                {
                    nodeId = item.NodeId,
                    name = item.Name,
                    pathHint = item.PathHint,
                    snippet = item.Snippet,
                    score = item.Score,
                    mimeType = item.MimeType,
                }).ToArray(),
            });
        });

    /// <summary>Handles <c>POST /files?parentId=&amp;fileName=</c>: stores a file in the user's files.</summary>
    /// <param name="http">The HTTP request; its body is the file content.</param>
    /// <param name="parentId">Target folder; empty stores in the user's root.</param>
    /// <param name="fileName">File name.</param>
    /// <param name="contentType">MIME type.</param>
    /// <returns>The stored node.</returns>
    public Task<IResult> UploadFileAsync(
        HttpContext http,
        string? parentId,
        string fileName,
        string? contentType) =>
        ExecuteAsync(http, ModuleRestMethods.UploadFile, async context =>
        {
            var (moduleId, userId) = RequireActingUser(context);

            Guid? folderId = null;
            if (!string.IsNullOrWhiteSpace(parentId))
            {
                if (!Guid.TryParse(parentId, out var parsedParent) || parsedParent == Guid.Empty)
                {
                    throw new RpcException(new Status(StatusCode.InvalidArgument, "parentId must be a GUID."));
                }

                folderId = parsedParent;
            }

            var saved = await _files.SaveAsync(
                moduleId,
                userId,
                folderId,
                fileName,
                contentType ?? "application/octet-stream",
                http.Request.Body,
                context.CancellationToken);

            return Json(new { node = ToFileNode(saved.Node!) });
        });

    /// <summary>Handles <c>DELETE /files/{nodeId}</c>: moves a node to the user's Files trash.</summary>
    /// <param name="http">The HTTP request.</param>
    /// <param name="nodeId">The node to remove.</param>
    /// <returns>Whether a live node was moved to the trash.</returns>
    public Task<IResult> DeleteFileAsync(HttpContext http, string nodeId) =>
        ExecuteAsync(http, ModuleRestMethods.DeleteFile, async context =>
        {
            var (moduleId, userId) = RequireActingUser(context);

            if (!Guid.TryParse(nodeId, out var id) || id == Guid.Empty)
            {
                throw new RpcException(new Status(StatusCode.InvalidArgument, "nodeId must be a GUID."));
            }

            var result = await _files.DeleteAsync(moduleId, userId, id, context.CancellationToken);

            return Json(new { success = result.Status == FilesAccessStatus.Success });
        });

    /// <summary>Handles <c>POST /files/folders?parentId=&amp;name=</c>: creates a folder.</summary>
    /// <param name="http">The HTTP request.</param>
    /// <param name="parentId">Parent folder; empty creates at the user's root.</param>
    /// <param name="name">Folder name.</param>
    /// <returns>The created folder.</returns>
    public Task<IResult> CreateFolderAsync(HttpContext http, string? parentId, string name) =>
        ExecuteAsync(http, ModuleRestMethods.CreateFolder, async context =>
        {
            var (moduleId, userId) = RequireActingUser(context);

            var created = await _files.CreateFolderAsync(
                moduleId,
                userId,
                Guid.TryParse(parentId, out var folderId) && folderId != Guid.Empty ? folderId : null,
                name,
                context.CancellationToken);

            return Json(new { node = ToFileNode(created.Node!) });
        });

    /// <summary>Handles <c>POST /files/module-files</c>: creates a module-owned node.</summary>
    /// <param name="http">The HTTP request.</param>
    /// <param name="request">The module-file request body.</param>
    /// <returns>The created node.</returns>
    public Task<IResult> CreateModuleFileAsync(
        HttpContext http,
        ModuleRestContracts.CreateModuleFileRequest request) =>
        ExecuteAsync(http, ModuleRestMethods.CreateModuleFile, async context =>
        {
            var (moduleId, userId) = RequireActingUser(context);

            var created = await _files.CreateModuleFileAsync(
                moduleId,
                userId,
                Guid.TryParse(request.ParentId, out var folderId) && folderId != Guid.Empty ? folderId : null,
                request.FileName ?? string.Empty,
                request.MimeType ?? string.Empty,
                request.ExternalId ?? string.Empty,
                context.CancellationToken);

            return Json(new { node = ToFileNode(created.Node!) });
        });

    /// <summary>Handles <c>PATCH /files/module-files/{nodeId}</c>: updates a module-owned node.</summary>
    /// <param name="http">The HTTP request.</param>
    /// <param name="nodeId">The node id.</param>
    /// <param name="request">The update body.</param>
    /// <returns>The updated node.</returns>
    public Task<IResult> UpdateModuleFileAsync(
        HttpContext http,
        string nodeId,
        ModuleRestContracts.UpdateModuleFileRequest request) =>
        ExecuteAsync(http, ModuleRestMethods.UpdateModuleFile, async context =>
        {
            var (moduleId, userId) = RequireActingUser(context);

            if (!Guid.TryParse(nodeId, out var id) || id == Guid.Empty)
            {
                throw new RpcException(new Status(StatusCode.InvalidArgument, "nodeId must be a GUID."));
            }

            var updated = await _files.UpdateModuleFileAsync(
                moduleId,
                userId,
                id,
                request.FileName,
                request.MimeType,
                request.ExternalId,
                context.CancellationToken);

            return Json(new { node = ToFileNode(updated.Node!) });
        });

    /// <summary>Handles <c>POST /files/module-files/{nodeId}/shares</c>: creates or updates a Files share.</summary>
    /// <param name="http">The HTTP request.</param>
    /// <param name="nodeId">The module-owned node id.</param>
    /// <param name="request">The share request body.</param>
    /// <returns>The created or updated share.</returns>
    public Task<IResult> CreateModuleFileShareAsync(
        HttpContext http,
        string nodeId,
        ModuleRestContracts.CreateModuleFileShareRequest request) =>
        ExecuteAsync(http, ModuleRestMethods.CreateModuleFileShare, async context =>
        {
            var response = await _api.CreateModuleFileShare(
                new Api.CreateModuleFileShareRequest
                {
                    NodeId = nodeId ?? string.Empty,
                    ShareType = request.ShareType ?? string.Empty,
                    SharedWithId = request.SharedWithId ?? string.Empty,
                    Permission = request.Permission ?? string.Empty,
                    ExpiresAt = request.ExpiresAt ?? string.Empty,
                },
                context);

            return Json(new
            {
                success = response.Success,
                share = response.Share is null ? null : ToModuleFileShare(response.Share),
            });
        });

    /// <summary>Handles <c>DELETE /files/module-files/{nodeId}/shares?shareType=&amp;sharedWithId=</c>.</summary>
    /// <param name="http">The HTTP request.</param>
    /// <param name="nodeId">The module-owned node id.</param>
    /// <param name="shareType">Target kind.</param>
    /// <param name="sharedWithId">Target user, team or group id.</param>
    /// <returns>The number of share rows removed.</returns>
    public Task<IResult> DeleteModuleFileSharesAsync(
        HttpContext http,
        string nodeId,
        string? shareType,
        string? sharedWithId) =>
        ExecuteAsync(http, ModuleRestMethods.DeleteModuleFileShares, async context =>
        {
            var response = await _api.DeleteModuleFileShares(
                new Api.DeleteModuleFileSharesRequest
                {
                    NodeId = nodeId ?? string.Empty,
                    ShareType = shareType ?? string.Empty,
                    SharedWithId = sharedWithId ?? string.Empty,
                },
                context);

            return Json(new { success = response.Success, removed = response.Removed });
        });

    /// <summary>Handles <c>POST /anonymous-shares</c>: creates a read-only anonymous share link.</summary>
    /// <param name="http">The HTTP request.</param>
    /// <param name="request">The create body.</param>
    /// <returns>The created link.</returns>
    public Task<IResult> CreateAnonymousShareAsync(
        HttpContext http,
        ModuleRestContracts.CreateAnonymousShareRequest request) =>
        ExecuteAsync(http, ModuleRestMethods.CreateAnonymousShare, async context =>
        {
            var response = await _api.CreateAnonymousShare(
                new Api.CreateAnonymousShareRequest
                {
                    ResourceId = request.ResourceId ?? string.Empty,
                    ExpiresAt = request.ExpiresAt ?? string.Empty,
                },
                context);

            return Json(new
            {
                success = response.Success,
                link = response.Link is null ? null : ToAnonymousShareLink(response.Link),
                errorMessage = response.ErrorMessage,
            });
        });

    /// <summary>Handles <c>POST /anonymous-shares/{shareId}/revoke</c>.</summary>
    /// <param name="http">The HTTP request.</param>
    /// <param name="shareId">The share id.</param>
    /// <returns>The revoke outcome.</returns>
    public Task<IResult> RevokeAnonymousShareAsync(HttpContext http, string shareId) =>
        ExecuteAsync(http, ModuleRestMethods.RevokeAnonymousShare, async context =>
        {
            var response = await _api.RevokeAnonymousShare(
                new Api.RevokeAnonymousShareRequest { ShareId = shareId ?? string.Empty },
                context);

            return Json(new { success = response.Success, errorMessage = response.ErrorMessage });
        });

    /// <summary>Handles <c>POST /anonymous-shares/{shareId}/rotate</c>.</summary>
    /// <param name="http">The HTTP request.</param>
    /// <param name="shareId">The share id.</param>
    /// <returns>The rotated link.</returns>
    public Task<IResult> RotateAnonymousShareAsync(HttpContext http, string shareId) =>
        ExecuteAsync(http, ModuleRestMethods.RotateAnonymousShare, async context =>
        {
            var response = await _api.RotateAnonymousShare(
                new Api.RotateAnonymousShareRequest { ShareId = shareId ?? string.Empty },
                context);

            return Json(new
            {
                success = response.Success,
                link = response.Link is null ? null : ToAnonymousShareLink(response.Link),
                errorMessage = response.ErrorMessage,
            });
        });

    // --- Media library (IMediaLibrary) ----------------------------------------------------------

    /// <summary>Handles <c>GET /media-library/sources</c>.</summary>
    /// <param name="http">The HTTP request.</param>
    /// <returns>The module's persisted sources for the acting user.</returns>
    public Task<IResult> GetMediaLibrarySourcesAsync(HttpContext http) =>
        ExecuteAsync(http, ModuleRestMethods.GetMediaLibrarySources, async context =>
        {
            var response = await _api.GetMediaLibrarySources(new Api.GetMediaLibrarySourcesRequest(), context);
            return Json(new { sources = response.Sources.Select(ToMediaSource).ToArray() });
        });

    /// <summary>Handles <c>PUT /media-library/sources</c>.</summary>
    /// <param name="http">The HTTP request.</param>
    /// <param name="request">The replacement source list.</param>
    /// <returns>Whether the list was stored.</returns>
    public Task<IResult> SetMediaLibrarySourcesAsync(HttpContext http, ModuleRestContracts.MediaSourcesRequest request) =>
        ExecuteAsync(http, ModuleRestMethods.SetMediaLibrarySources, async context =>
        {
            var proto = new Api.SetMediaLibrarySourcesRequest();
            proto.Sources.AddRange(request.ToProto());

            var response = await _api.SetMediaLibrarySources(proto, context);
            return Json(new { success = response.Success });
        });

    /// <summary>Handles <c>GET /media-library/folders?parentId=</c>.</summary>
    /// <param name="http">The HTTP request.</param>
    /// <param name="parentId">Folder to list; empty lists the user's root.</param>
    /// <returns>The folder listing.</returns>
    public Task<IResult> ListMediaLibraryFoldersAsync(HttpContext http, string? parentId) =>
        ExecuteAsync(http, ModuleRestMethods.ListMediaLibraryFolders, async context =>
        {
            var response = await _api.ListMediaLibraryFolders(
                new Api.ListMediaLibraryFoldersRequest { ParentId = parentId ?? string.Empty }, context);

            return Json(new
            {
                success = response.Success,
                errorMessage = response.ErrorMessage,
                folders = response.Folders.Select(ToMediaFolder).ToArray(),
            });
        });

    /// <summary>Handles <c>GET /media-library/folders/{folderId}</c>.</summary>
    /// <param name="http">The HTTP request.</param>
    /// <param name="folderId">The folder node.</param>
    /// <returns>The folder.</returns>
    public Task<IResult> GetMediaLibraryFolderAsync(HttpContext http, string folderId) =>
        ExecuteAsync(http, ModuleRestMethods.GetMediaLibraryFolder, async context =>
        {
            var response = await _api.GetMediaLibraryFolder(
                new Api.GetMediaLibraryFolderRequest { FolderId = folderId }, context);

            return Json(new
            {
                found = response.Found,
                folder = response.Folder is null ? null : ToMediaFolder(response.Folder),
            });
        });

    /// <summary>Handles <c>POST /media-library/scans</c>.</summary>
    /// <param name="http">The HTTP request.</param>
    /// <returns>The scan handle, or why no scan could start.</returns>
    public Task<IResult> StartMediaLibraryScanAsync(HttpContext http) =>
        ExecuteAsync(http, ModuleRestMethods.StartMediaLibraryScan, async context =>
        {
            var response = await _api.StartMediaLibraryScan(new Api.StartMediaLibraryScanRequest(), context);
            return Json(new
            {
                success = response.Success,
                scanId = response.ScanId,
                errorMessage = response.ErrorMessage,
            });
        });

    /// <summary>Handles <c>GET /media-library/scans/{scanId}</c>.</summary>
    /// <param name="http">The HTTP request.</param>
    /// <param name="scanId">The scan handle.</param>
    /// <returns>The scan status.</returns>
    public Task<IResult> GetMediaLibraryScanStatusAsync(HttpContext http, string scanId) =>
        ExecuteAsync(http, ModuleRestMethods.GetMediaLibraryScanStatus, async context =>
        {
            var response = await _api.GetMediaLibraryScanStatus(
                new Api.GetMediaLibraryScanStatusRequest { ScanId = scanId }, context);

            return Json(new
            {
                found = response.Found,
                running = response.Running,
                canceled = response.Canceled,
                failed = response.Failed,
                errorMessage = response.ErrorMessage,
                phase = response.Phase,
                currentFile = response.CurrentFile,
                filesDiscovered = response.FilesDiscovered,
                filesProcessed = response.FilesProcessed,
                totalFiles = response.TotalFiles,
                imported = response.Imported,
                failedCount = response.FailedCount,
                removed = response.Removed,
                totalFound = response.TotalFound,
                skipped = response.Skipped,
                percentComplete = response.PercentComplete,
            });
        });

    /// <summary>Handles <c>POST /media-library/scans/{scanId}/cancel</c>.</summary>
    /// <param name="http">The HTTP request.</param>
    /// <param name="scanId">The scan handle.</param>
    /// <returns>Whether a matching scan was found.</returns>
    public Task<IResult> CancelMediaLibraryScanAsync(HttpContext http, string scanId) =>
        ExecuteAsync(http, ModuleRestMethods.CancelMediaLibraryScan, async context =>
        {
            var response = await _api.CancelMediaLibraryScan(
                new Api.CancelMediaLibraryScanRequest { ScanId = scanId }, context);

            return Json(new { success = response.Success });
        });

    /// <summary>Handles <c>POST /media-library/count-not-in-sources</c>.</summary>
    /// <param name="http">The HTTP request.</param>
    /// <param name="request">The sources that would remain.</param>
    /// <returns>The count, or a caller-safe error.</returns>
    public Task<IResult> CountMediaLibraryItemsNotInSourcesAsync(
        HttpContext http,
        ModuleRestContracts.MediaSourcesRequest request) =>
        ExecuteAsync(http, ModuleRestMethods.CountMediaLibraryItemsNotInSources, async context =>
        {
            var proto = new Api.CountMediaLibraryItemsNotInSourcesRequest();
            proto.Sources.AddRange(request.ToProto());

            var response = await _api.CountMediaLibraryItemsNotInSources(proto, context);
            return Json(new
            {
                success = response.Success,
                count = response.Count,
                errorMessage = response.ErrorMessage,
            });
        });

    /// <summary>Handles <c>POST /media-library/prune-not-in-sources</c>.</summary>
    /// <param name="http">The HTTP request.</param>
    /// <param name="request">The sources that remain.</param>
    /// <returns>The removed count, or a caller-safe error.</returns>
    public Task<IResult> PruneMediaLibraryItemsNotInSourcesAsync(
        HttpContext http,
        ModuleRestContracts.MediaSourcesRequest request) =>
        ExecuteAsync(http, ModuleRestMethods.PruneMediaLibraryItemsNotInSources, async context =>
        {
            var proto = new Api.PruneMediaLibraryItemsNotInSourcesRequest();
            proto.Sources.AddRange(request.ToProto());

            var response = await _api.PruneMediaLibraryItemsNotInSources(proto, context);
            return Json(new
            {
                success = response.Success,
                removed = response.Removed,
                errorMessage = response.ErrorMessage,
            });
        });

    /// <summary>Handles <c>GET /health</c>: proves the credential and returns the module identity.</summary>
    /// <param name="http">The HTTP request.</param>
    /// <returns>The response.</returns>
    public async Task<IResult> GetHealthAsync(HttpContext http)
    {
        var context = new ModuleHttpServerCallContext(http, ModuleRestMethods.ReportHealth);

        try
        {
            await _authentication.UnaryServerHandler<object, object>(
                new object(), context, static (_, _) => Task.FromResult(new object()));
        }
        catch (RpcException ex)
        {
            return FromRpcException(http, ex);
        }

        return Json(new { status = "ok", moduleId = GetModuleId(context) });
    }

    private async Task<IResult> ExecuteAsync(
        HttpContext http,
        string rpcMethod,
        Func<ServerCallContext, Task<IResult>> handler)
    {
        var context = new ModuleHttpServerCallContext(http, rpcMethod);

        try
        {
            // Same order as the gRPC pipeline in SupervisorServiceExtensions. Each interceptor only
            // performs its check; the no-op continuation means "the call may proceed".
            await _authentication.UnaryServerHandler<object, object>(
                new object(), context, static (_, _) => Task.FromResult(new object()));

            await _callerContext.UnaryServerHandler<object, object>(
                new object(), context, static (_, _) => Task.FromResult(new object()));

            await _rateLimit.UnaryServerHandler<object, object>(
                new object(), context, static (_, _) => Task.FromResult(new object()));

            await _access.UnaryServerHandler<object, object>(
                new object(), context, static (_, _) => Task.FromResult(new object()));

            return await handler(context);
        }
        catch (RpcException ex)
        {
            return FromRpcException(http, ex);
        }
    }

    internal static IResult FromRpcException(HttpContext http, RpcException exception)
    {
        var status = exception.StatusCode switch
        {
            StatusCode.Unauthenticated => StatusCodes.Status401Unauthorized,
            StatusCode.PermissionDenied => StatusCodes.Status403Forbidden,
            StatusCode.InvalidArgument => StatusCodes.Status400BadRequest,
            StatusCode.NotFound => StatusCodes.Status404NotFound,
            StatusCode.ResourceExhausted => StatusCodes.Status429TooManyRequests,
            StatusCode.Unimplemented => StatusCodes.Status501NotImplemented,
            StatusCode.Unavailable => StatusCodes.Status503ServiceUnavailable,
            _ => StatusCodes.Status500InternalServerError,
        };

        var code = exception.Trailers.GetValue("error-code") ?? exception.StatusCode switch
        {
            StatusCode.Unauthenticated => ErrorCodes.Unauthorized,
            StatusCode.PermissionDenied => ErrorCodes.Forbidden,
            StatusCode.InvalidArgument => "INVALID_ARGUMENT",
            StatusCode.NotFound => "NOT_FOUND",
            StatusCode.ResourceExhausted => "MODULE_RATE_LIMITED",
            StatusCode.Unimplemented => "NOT_IMPLEMENTED",
            StatusCode.Unavailable => "SERVICE_UNAVAILABLE",
            _ => "INTERNAL_ERROR",
        };

        var error = new ApiErrorResponse(code, exception.Status.Detail)
        {
            Path = http.Request.Path,
            TraceId = Activity.Current?.Id,
        };

        // Consent denials carry the scopes the user still has to approve, so a REST caller can
        // launch the consent flow without guessing what is missing. They travel as a response
        // header as well as in the body: the module SDK reads `consent-scopes` from the header, the
        // same contract the gRPC trailer uses, and falls back to `profile` when it is absent.
        var consentScopes = exception.Trailers.GetValue(ModuleConsentPolicy.MissingScopesTrailer);
        http.Response.Headers["error-code"] = code;
        if (!string.IsNullOrWhiteSpace(consentScopes))
        {
            http.Response.Headers[ModuleConsentPolicy.MissingScopesTrailer] = consentScopes;
            error.Details = new
            {
                consentScopes = consentScopes.Split(' ', StringSplitOptions.RemoveEmptyEntries),
            };
        }

        return Results.Json(error, statusCode: status);
    }

    private static IResult Json(object value) => Results.Json(value);

    private static object ToProfile(Api.ModuleUserProfile user) => new
    {
        id = user.Id,
        displayName = user.DisplayName,
        avatarUrl = user.AvatarUrl,
        isActive = user.IsActive,
        email = user.Email,
    };

    private static object ToGroup(Api.ModuleGroup group) => new
    {
        id = group.Id,
        organizationId = group.OrganizationId,
        name = group.Name,
        description = group.Description,
        isAllUsersGroup = group.IsAllUsersGroup,
        memberCount = group.MemberCount,
        createdAt = group.CreatedAt,
    };

    private static object ToTeam(Api.ModuleTeam team) => new
    {
        id = team.Id,
        organizationId = team.OrganizationId,
        name = team.Name,
        description = team.Description,
        memberCount = team.MemberCount,
        createdAt = team.CreatedAt,
    };

    private static object ToAnonymousShareLink(Api.AnonymousShareLink link) => new
    {
        shareId = link.ShareId,
        moduleId = link.ModuleId,
        resourceId = link.ResourceId,
        scope = link.Scope,
        token = link.Token,
        relativeUrl = link.RelativeUrl,
        issuedAt = link.IssuedAt,
        expiresAt = link.ExpiresAt,
    };

    private static object ToModuleFileShare(Api.ModuleFileShare share) => new
    {
        shareId = share.ShareId,
        nodeId = share.NodeId,
        shareType = share.ShareType,
        sharedWithId = share.SharedWithId,
        permission = share.Permission,
        expiresAt = share.ExpiresAt,
        createdAt = share.CreatedAt,
    };

    private static object ToFileNode(Api.ModuleFileNode node) => new
    {
        id = node.Id,
        name = node.Name,
        nodeType = node.NodeType,
        mimeType = node.MimeType,
        size = node.Size,
        parentId = node.ParentId,
        updatedAt = node.UpdatedAt,
        moduleId = node.ModuleId,
        externalId = node.ExternalId,
    };

    private static object ToFileNode(DotNetCloud.Core.Capabilities.FileNodeInfo node) => new
    {
        id = node.Id.ToString(),
        name = node.Name,
        nodeType = node.NodeType,
        mimeType = node.MimeType ?? string.Empty,
        size = node.Size,
        parentId = node.ParentId?.ToString() ?? string.Empty,
        updatedAt = node.UpdatedAt?.ToString("O") ?? string.Empty,
        moduleId = node.ModuleId ?? string.Empty,
        externalId = node.ExternalId ?? string.Empty,
    };

    private static object ToMediaSource(Api.ModuleMediaLibrarySource source) => new
    {
        sourceKind = source.SourceKind,
        folderId = source.FolderId,
        sharedFolderId = source.SharedFolderId,
        relativePath = source.RelativePath,
        displayPath = source.DisplayPath,
        displayName = source.DisplayName,
        enabled = source.Enabled,
    };

    private static object ToMediaFolder(Api.ModuleMediaLibraryFolder folder) => new
    {
        id = folder.Id,
        name = folder.Name,
        nodeType = folder.NodeType,
        isVirtual = folder.IsVirtual,
        virtualSourceKind = folder.VirtualSourceKind,
        virtualSourceId = folder.VirtualSourceId,
        virtualRelativePath = folder.VirtualRelativePath,
        iconName = folder.IconName,
    };

    /// <summary>
    /// Gets the module and acting user a file call is made for.
    /// </summary>
    /// <param name="context">A call context that has completed the pipeline.</param>
    /// <returns>The verified module id and user id.</returns>
    private static (string ModuleId, Guid UserId) RequireActingUser(ServerCallContext context)
    {
        var binding = CallerSubjectGuard.Bind(context, requestedUserId: null);

        if (!binding.IsAllowed || binding.IsModuleScope || binding.UserId == Guid.Empty)
        {
            throw new RpcException(new Status(
                StatusCode.Unauthenticated,
                "File access requires a verified end-user assertion."));
        }

        return (GetModuleId(context), binding.UserId);
    }
}
