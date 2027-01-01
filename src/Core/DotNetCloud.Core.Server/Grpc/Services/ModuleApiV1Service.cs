using System.Globalization;
using System.Text.Json;
using Api = DotNetCloud.Core.Grpc.ModuleApi.V1;
using Legacy = DotNetCloud.Core.Grpc.Capabilities;
using DotNetCloud.Core.Authorization;
using DotNetCloud.Core.Capabilities;
using DotNetCloud.Core.Errors;
using DotNetCloud.Core.Grpc;
using DotNetCloud.Core.Modules;
using DotNetCloud.Core.Modules.ShareLinks;
using DotNetCloud.Core.Server.Grpc.ModuleAccess;
using DotNetCloud.Core.Server.Services;
using DotNetCloud.Core.Server.Supervisor;
using DotNetCloud.Core.Services.ModuleApis;
using Grpc.Core;
using Microsoft.Extensions.Logging;

namespace DotNetCloud.Core.Server.Grpc.Services;

/// <summary>
/// Canonical <c>dotnetcloud.moduleapi.v1.ModuleApi</c> service.
/// </summary>
/// <remarks>
/// <para>
/// This is an adapter, not a second implementation: every RPC translates to the existing
/// <see cref="CoreCapabilitiesServiceImpl"/> handler so both surfaces share one code path,
/// one capability grant check (see <c>CapabilityCatalog</c>) and one set of side effects. The
/// legacy messages that carried a caller-supplied identity are left null on purpose — the
/// authenticated transport and the core-signed user assertion are the only identity sources.
/// </para>
/// <para>
/// Differences from the legacy surface are intentional and narrow:
/// <list type="bullet">
/// <item><c>GetUser</c>/<c>SearchUsers</c> return a minimal profile — an email address is only
/// included when the target user consented to the <c>profile</c> scope.</item>
/// <item><c>ReportHealth</c> is new and recorded in <see cref="ModuleHealthRegistry"/>.</item>
/// <item><c>CheckUserConsent</c>/<c>GetGrantedScopes</c> report stored consent intersected with the
/// scopes the module declared, so a module can request exactly what is missing.</item>
/// </list>
/// </para>
/// </remarks>
internal sealed class ModuleApiV1Service : Api.ModuleApi.ModuleApiBase
{
    private readonly CoreCapabilitiesServiceImpl _legacy;
    private readonly ModuleHealthRegistry _health;
    private readonly ModuleConsentPolicy _consentPolicy;
    private readonly ModuleFileAccessService _files;
    private readonly ModuleMediaLibraryService? _media;
    private readonly IModuleShareLinkService? _shareLinks;
    private readonly IAdminOperations? _adminOperations;
    private readonly ModuleAssertionKeyRing? _assertionKeyRing;
    private readonly ILogger<ModuleApiV1Service> _logger;

    /// <summary>Initializes a new instance of the <see cref="ModuleApiV1Service"/> class.</summary>
    /// <param name="legacy">The legacy capability handlers every RPC delegates to.</param>
    /// <param name="health">Self-reported module health.</param>
    /// <param name="consentPolicy">Consent policy used to read and narrow stored consent.</param>
    /// <param name="files">Broker for the file capabilities (delegates to the Files module).</param>
    /// <param name="logger">Logger.</param>
    /// <param name="media">
    /// Broker for the media-library capability, or <see langword="null"/> in hosts that do not wire
    /// it (unit tests construct this service directly).
    /// </param>
    /// <param name="shareLinks">
    /// Core anonymous share-link service, or <see langword="null"/> in hosts that do not wire it.
    /// </param>
    /// <param name="adminOperations">
    /// Allowlisted administration operations, or <see langword="null"/> in unit-test hosts that do
    /// not wire the capability.
    /// </param>
    /// <param name="assertionKeyRing">
    /// The core's assertion signer/verifier, or <see langword="null"/> in unit-test hosts that do
    /// not wire assertion renewal.
    /// </param>
    public ModuleApiV1Service(
        CoreCapabilitiesServiceImpl legacy,
        ModuleHealthRegistry health,
        ModuleConsentPolicy consentPolicy,
        ModuleFileAccessService files,
        ILogger<ModuleApiV1Service> logger,
        ModuleMediaLibraryService? media = null,
        IModuleShareLinkService? shareLinks = null,
        IAdminOperations? adminOperations = null,
        ModuleAssertionKeyRing? assertionKeyRing = null)
    {
        _legacy = legacy;
        _health = health;
        _consentPolicy = consentPolicy;
        _files = files;
        _logger = logger;
        _media = media;
        _shareLinks = shareLinks;
        _adminOperations = adminOperations;
        _assertionKeyRing = assertionKeyRing;
    }

    /// <inheritdoc />
    public override Task<Api.ReportHealthResponse> ReportHealth(
        Api.ReportHealthRequest request,
        ServerCallContext context)
    {
        var moduleId = GetModuleId(context);

        if (!ModuleHealthRegistry.TryNormalizeStatus(request.Status, out var status))
        {
            _logger.LogWarning(
                "ReportHealth from module {ModuleId} used an unknown status; report discarded",
                LogSanitizer.Sanitize(moduleId));

            return Task.FromResult(new Api.ReportHealthResponse { Acknowledged = false });
        }

        _health.Record(moduleId, status, request.Detail, request.ActiveOperations);

        return Task.FromResult(new Api.ReportHealthResponse { Acknowledged = true });
    }

    /// <inheritdoc />
    public override async Task<Api.GetUserResponse> GetUser(
        Api.GetUserRequest request,
        ServerCallContext context)
    {
        var legacy = await _legacy.GetUser(
            new Legacy.GetUserRequest { UserId = request.UserId },
            context);

        return new Api.GetUserResponse
        {
            Found = legacy.Found,
            User = legacy.User is null
                ? null
                : new Api.ModuleUserProfile
                {
                    Id = legacy.User.Id,
                    DisplayName = legacy.User.DisplayName,
                    AvatarUrl = legacy.User.AvatarUrl,
                    IsActive = legacy.User.IsActive,
                    // Gated by the caller's `profile` consent for this user in the legacy handler.
                    Email = legacy.User.Email,
                },
        };
    }

    /// <inheritdoc />
    public override async Task<Api.SearchUsersResponse> SearchUsers(
        Api.SearchUsersRequest request,
        ServerCallContext context)
    {
        var legacy = await _legacy.SearchUsers(
            new Legacy.SearchUsersRequest
            {
                Query = request.Query,
                MaxResults = request.MaxResults,
            },
            context);

        var response = new Api.SearchUsersResponse();
        response.Users.AddRange(legacy.Users.Select(user => new Api.ModuleUserProfile
        {
            Id = user.Id,
            DisplayName = user.DisplayName,
            AvatarUrl = user.AvatarUrl,
            IsActive = user.IsActive,
            // Gated by the target user's `profile` consent (see CoreCapabilitiesServiceImpl.SearchUsers).
            Email = user.Email,
        }));

        return response;
    }

    /// <inheritdoc />
    public override async Task<Api.GetCurrentUserContextResponse> GetCurrentUserContext(
        Api.GetCurrentUserContextRequest request,
        ServerCallContext context)
    {
        var legacy = await _legacy.GetCurrentUser(new Legacy.GetCurrentUserRequest(), context);

        var response = new Api.GetCurrentUserContextResponse
        {
            UserId = legacy.UserId,
            DisplayName = legacy.DisplayName,
            Email = legacy.Email,
            Locale = legacy.Locale,
            Timezone = legacy.Timezone,
        };

        response.Roles.AddRange(legacy.Roles);
        return response;
    }

    /// <inheritdoc />
    public override async Task<Api.GetGroupResponse> GetGroup(
        Api.GetGroupRequest request,
        ServerCallContext context)
    {
        var legacy = await _legacy.GetGroup(
            new Legacy.GetGroupRequest { GroupId = request.GroupId },
            context);

        return new Api.GetGroupResponse
        {
            Found = legacy.Found,
            Group = legacy.Group is null
                ? null
                : new Api.ModuleGroup
                {
                    Id = legacy.Group.Id,
                    OrganizationId = legacy.Group.OrganizationId,
                    Name = legacy.Group.Name,
                    Description = legacy.Group.Description,
                    IsAllUsersGroup = legacy.Group.IsAllUsersGroup,
                    MemberCount = legacy.Group.MemberCount,
                    CreatedAt = legacy.Group.CreatedAt,
                },
        };
    }

    /// <inheritdoc />
    public override async Task<Api.GetGroupsForUserResponse> GetGroupsForUser(
        Api.GetGroupsForUserRequest request,
        ServerCallContext context)
    {
        var legacy = await _legacy.GetGroupsForUser(
            new Legacy.GetGroupsForUserRequest { UserId = request.UserId },
            context);

        var response = new Api.GetGroupsForUserResponse();
        response.Groups.AddRange(legacy.Groups.Select(group => new Api.ModuleGroup
        {
            Id = group.Id,
            OrganizationId = group.OrganizationId,
            Name = group.Name,
            Description = group.Description,
            IsAllUsersGroup = group.IsAllUsersGroup,
            MemberCount = group.MemberCount,
            CreatedAt = group.CreatedAt,
        }));

        return response;
    }

    /// <inheritdoc />
    public override async Task<Api.GetTeamResponse> GetTeam(
        Api.GetTeamRequest request,
        ServerCallContext context)
    {
        var legacy = await _legacy.GetTeam(
            new Legacy.GetTeamRequest { TeamId = request.TeamId },
            context);

        return new Api.GetTeamResponse
        {
            Found = legacy.Found,
            Team = legacy.Team is null
                ? null
                : new Api.ModuleTeam
                {
                    Id = legacy.Team.Id,
                    OrganizationId = legacy.Team.OrganizationId,
                    Name = legacy.Team.Name,
                    Description = legacy.Team.Description,
                    MemberCount = legacy.Team.MemberCount,
                    CreatedAt = legacy.Team.CreatedAt,
                },
        };
    }

    /// <inheritdoc />
    public override async Task<Api.GetTeamsForUserResponse> GetTeamsForUser(
        Api.GetTeamsForUserRequest request,
        ServerCallContext context)
    {
        var legacy = await _legacy.GetTeamsForUser(
            new Legacy.GetTeamsForUserRequest { UserId = request.UserId },
            context);

        var response = new Api.GetTeamsForUserResponse();
        response.Teams.AddRange(legacy.Teams.Select(team => new Api.ModuleTeam
        {
            Id = team.Id,
            OrganizationId = team.OrganizationId,
            Name = team.Name,
            Description = team.Description,
            MemberCount = team.MemberCount,
            CreatedAt = team.CreatedAt,
        }));

        return response;
    }

    /// <inheritdoc />
    public override async Task<Api.GetUserOrganizationsResponse> GetUserOrganizations(
        Api.GetUserOrganizationsRequest request,
        ServerCallContext context)
    {
        var legacy = await _legacy.GetUserOrganizations(
            new Legacy.GetUserOrganizationsRequest { UserId = request.UserId },
            context);

        var response = new Api.GetUserOrganizationsResponse();
        response.Organizations.AddRange(legacy.Organizations.Select(organization => new Api.ModuleOrganization
        {
            Id = organization.Id,
            Name = organization.Name,
            Description = organization.Description,
            MemberCount = organization.MemberCount,
            TeamCount = organization.TeamCount,
            CreatedAt = organization.CreatedAt,
        }));

        return response;
    }

    /// <inheritdoc />
    public override async Task<Api.SendNotificationResponse> SendNotification(
        Api.SendNotificationRequest request,
        ServerCallContext context)
    {
        var legacyRequest = new Legacy.SendNotificationRequest
        {
            Title = request.Title,
            Body = request.Body,
            Category = request.Category,
            Link = request.Link,
        };
        legacyRequest.RecipientUserIds.AddRange(request.RecipientUserIds);

        var legacy = await _legacy.SendNotification(legacyRequest, context);

        return new Api.SendNotificationResponse
        {
            Success = legacy.Success,
            DeliveredCount = legacy.DeliveredCount,
        };
    }

    /// <inheritdoc />
    public override async Task<Api.PublishEventResponse> PublishEvent(
        Api.PublishEventRequest request,
        ServerCallContext context)
    {
        var legacy = await _legacy.PublishEvent(
            new Legacy.PublishEventRequest
            {
                EventType = request.EventType,
                PayloadJson = request.PayloadJson,
            },
            context);

        return new Api.PublishEventResponse
        {
            Success = legacy.Success,
            Error = legacy.Error,
        };
    }

    /// <inheritdoc />
    public override async Task<Api.GetSettingResponse> GetSetting(
        Api.GetSettingRequest request,
        ServerCallContext context)
    {
        // The legacy handler already derives the namespace from the authenticated module id.
        var legacy = await _legacy.GetSetting(
            new Legacy.GetSettingRequest { Key = request.Key },
            context);

        return new Api.GetSettingResponse
        {
            Found = legacy.Found,
            Value = legacy.Value,
        };
    }

    /// <inheritdoc />
    public override async Task<Api.SetSettingResponse> SetSetting(
        Api.SetSettingRequest request,
        ServerCallContext context)
    {
        var legacy = await _legacy.SetSetting(
            new Legacy.SetSettingRequest
            {
                Key = request.Key,
                Value = request.Value,
            },
            context);

        return new Api.SetSettingResponse { Success = legacy.Success };
    }

    /// <inheritdoc />
    public override async Task<Api.LogAuditResponse> LogAudit(
        Api.LogAuditRequest request,
        ServerCallContext context)
    {
        var legacy = await _legacy.LogAudit(
            new Legacy.LogAuditRequest
            {
                Action = request.Action,
                EntityType = request.EntityType,
                EntityId = request.EntityId,
                Description = request.Description,
            },
            context);

        return new Api.LogAuditResponse { Success = legacy.Success };
    }

    /// <inheritdoc />
    public override async Task<Api.SubmitSearchIndexResponse> SubmitSearchIndex(
        Api.SubmitSearchIndexRequest request,
        ServerCallContext context)
    {
        var legacy = await _legacy.SubmitSearchIndex(
            new Legacy.SubmitSearchIndexRequest
            {
                EntityId = request.EntityId,
                Action = request.Action,
            },
            context);

        return new Api.SubmitSearchIndexResponse { Success = legacy.Success };
    }

    /// <inheritdoc />
    public override async Task<Api.BroadcastRealtimeEventResponse> BroadcastRealtimeEvent(
        Api.BroadcastRealtimeEventRequest request,
        ServerCallContext context)
    {
        var legacy = await _legacy.BroadcastRealtimeEvent(
            new Legacy.BroadcastRealtimeEventRequest
            {
                Group = request.Group,
                EventName = request.EventName,
                PayloadJson = request.PayloadJson,
                TargetUserId = request.TargetUserId,
            },
            context);

        return new Api.BroadcastRealtimeEventResponse { Success = legacy.Success };
    }

    /// <inheritdoc />
    public override async Task<Api.CheckUserConsentResponse> CheckUserConsent(
        Api.CheckUserConsentRequest request,
        ServerCallContext context)
    {
        var moduleId = GetModuleId(context);
        var userId = ResolveConsentSubject(context, request.UserId);

        var requested = request.Scopes
            .Where(scope => !string.IsNullOrWhiteSpace(scope))
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        var granted = await GetEffectiveScopesAsync(moduleId, userId, context.CancellationToken);
        var grantedSet = new HashSet<string>(granted, StringComparer.Ordinal);

        var response = new Api.CheckUserConsentResponse
        {
            Granted = requested.All(grantedSet.Contains),
        };

        response.MissingScopes.AddRange(requested.Where(scope => !grantedSet.Contains(scope)));

        return response;
    }

    /// <inheritdoc />
    public override async Task<Api.GetGrantedScopesResponse> GetGrantedScopes(
        Api.GetGrantedScopesRequest request,
        ServerCallContext context)
    {
        var moduleId = GetModuleId(context);
        var userId = ResolveConsentSubject(context, request.UserId);

        var response = new Api.GetGrantedScopesResponse();
        response.Scopes.AddRange(await GetEffectiveScopesAsync(moduleId, userId, context.CancellationToken));

        return response;
    }

    // --- Files (IFileDirectory / IFileWriter) ----------------------------------------------------

    /// <inheritdoc />
    public override async Task<Api.ListFilesResponse> ListFiles(
        Api.ListFilesRequest request,
        ServerCallContext context)
    {
        var userId = RequireActingUser(context);

        var result = await _files.ListAsync(
            GetModuleId(context),
            userId,
            ParseOptionalGuid(request.ParentId),
            request.Page,
            request.PageSize,
            request.Scope,
            context.CancellationToken);

        var response = new Api.ListFilesResponse { TotalCount = result.TotalCount };
        response.Nodes.AddRange(result.Nodes.Select(ToModuleFileNode));

        return response;
    }

    /// <inheritdoc />
    public override async Task<Api.GetFileInfoResponse> GetFileInfo(
        Api.GetFileInfoRequest request,
        ServerCallContext context)
    {
        var userId = RequireActingUser(context);

        if (!Guid.TryParse(request.NodeId, out var nodeId) || nodeId == Guid.Empty)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "node_id must be a GUID."));
        }

        var node = await _files.GetNodeInfoAsync(
            GetModuleId(context),
            userId,
            nodeId,
            context.CancellationToken);

        return node is null
            ? new Api.GetFileInfoResponse { Found = false }
            : new Api.GetFileInfoResponse { Found = true, Node = ToModuleFileNode(node) };
    }

    /// <inheritdoc />
    public override async Task DownloadFile(
        Api.DownloadFileRequest request,
        IServerStreamWriter<Api.FileContentChunk> responseStream,
        ServerCallContext context)
    {
        var userId = RequireActingUser(context);

        if (!Guid.TryParse(request.NodeId, out var nodeId))
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "node_id must be a GUID."));
        }

        await using var content = (await _files.OpenReadAsync(
            GetModuleId(context),
            userId,
            nodeId,
            context.CancellationToken)).Content;

        if (content is null)
        {
            throw new RpcException(new Status(StatusCode.NotFound, "The file has no readable content."));
        }

        var buffer = new byte[64 * 1024];
        int read;
        while ((read = await content.ReadAsync(buffer, context.CancellationToken)) > 0)
        {
            await responseStream.WriteAsync(
                new Api.FileContentChunk { Data = Google.Protobuf.ByteString.CopyFrom(buffer, 0, read) },
                context.CancellationToken);
        }
    }

    /// <inheritdoc />
    public override async Task<Api.ExtractFileTextResponse> ExtractFileText(
        Api.ExtractFileTextRequest request,
        ServerCallContext context)
    {
        var userId = RequireActingUser(context);
        if (!Guid.TryParse(request.NodeId, out var nodeId) || nodeId == Guid.Empty)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "node_id must be a GUID."));
        }

        var result = await _files.ExtractTextAsync(
            GetModuleId(context),
            userId,
            nodeId,
            request.Offset,
            request.MaxChars,
            context.CancellationToken);

        return new Api.ExtractFileTextResponse
        {
            Found = result.Status != FilesAccessStatus.NotFound,
            Success = result.Success,
            Error = result.ErrorMessage ?? string.Empty,
            Text = result.Text,
            TotalChars = result.TotalChars,
            Truncated = result.Truncated,
            MimeType = result.MimeType,
            Metadata = result.Metadata.Count == 0 ? "{}" : JsonSerializer.Serialize(result.Metadata)
        };
    }

    /// <inheritdoc />
    public override async Task<Api.ExtractSheetResponse> ExtractSheet(
        Api.ExtractSheetRequest request,
        ServerCallContext context)
    {
        var userId = RequireActingUser(context);
        if (!Guid.TryParse(request.NodeId, out var nodeId) || nodeId == Guid.Empty)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "node_id must be a GUID."));
        }

        var result = await _files.ExtractSheetAsync(
            GetModuleId(context),
            userId,
            nodeId,
            request.Sheet,
            request.FromRow,
            request.MaxRows,
            request.MaxColumns,
            context.CancellationToken);

        var response = new Api.ExtractSheetResponse
        {
            Found = result.Status != FilesAccessStatus.NotFound,
            Success = result.Success,
            Error = result.ErrorMessage ?? string.Empty,
            SheetName = result.SheetName ?? string.Empty,
            TotalRows = result.TotalRows,
            MimeType = result.MimeType
        };
        response.SheetNames.AddRange(result.SheetNames);
        foreach (var row in result.Rows)
        {
            var message = new Api.FileSheetRow { RowNumber = row.RowNumber };
            message.Cells.AddRange(row.Cells);
            response.Rows.Add(message);
        }

        return response;
    }

    /// <inheritdoc />
    public override async Task<Api.SearchContentResponse> SearchContent(
        Api.SearchContentRequest request,
        ServerCallContext context)
    {
        var userId = RequireActingUser(context);

        var result = await _files.SearchContentAsync(
            GetModuleId(context),
            userId,
            request.Query,
            request.Page,
            request.PageSize,
            context.CancellationToken);

        var response = new Api.SearchContentResponse
        {
            Success = result.Success,
            Error = result.ErrorMessage ?? string.Empty,
            TotalCount = result.Total
        };
        response.Items.AddRange(result.Hits.Select(hit => new Api.SearchContentHit
        {
            NodeId = hit.NodeId,
            Name = hit.Name,
            PathHint = hit.PathHint,
            Snippet = hit.Snippet,
            Score = hit.Score,
            MimeType = hit.MimeType
        }));

        return response;
    }

    /// <inheritdoc />
    public override async Task<Api.UploadFileResponse> UploadFile(
        IAsyncStreamReader<Api.UploadFileRequest> requestStream,
        ServerCallContext context)
    {
        var userId = RequireActingUser(context);
        var moduleId = GetModuleId(context);

        Api.ModuleFileUploadMetadata? metadata = null;
        long received = 0;

        // The stream is spooled to a temp file: chunks arrive incrementally and the Files client
        // reads the content twice (hash pass, then upload), which a network stream cannot support.
        var path = Path.Combine(Path.GetTempPath(), $"dnc-module-upload-{Guid.CreateVersion7():N}.tmp");
        await using var spool = new FileStream(
            path,
            FileMode.CreateNew,
            FileAccess.ReadWrite,
            FileShare.None,
            bufferSize: 64 * 1024,
            FileOptions.Asynchronous | FileOptions.SequentialScan | FileOptions.DeleteOnClose);

        await foreach (var message in requestStream.ReadAllAsync(context.CancellationToken))
        {
            switch (message.PayloadCase)
            {
                case Api.UploadFileRequest.PayloadOneofCase.Metadata:
                    if (metadata is not null)
                    {
                        throw new RpcException(new Status(
                            StatusCode.InvalidArgument,
                            "Upload metadata may only be sent once, as the first message."));
                    }

                    metadata = message.Metadata;

                    if (metadata.TotalSize > ModuleFileAccessService.MaxUploadBytes)
                    {
                        throw new RpcException(new Status(
                            StatusCode.ResourceExhausted,
                            $"A module may store at most {ModuleFileAccessService.MaxUploadBytes} bytes in one call."));
                    }

                    break;

                case Api.UploadFileRequest.PayloadOneofCase.Chunk:
                    if (metadata is null)
                    {
                        throw new RpcException(new Status(
                            StatusCode.InvalidArgument,
                            "The first upload message must carry metadata."));
                    }

                    received += message.Chunk.Data.Length;

                    if (received > ModuleFileAccessService.MaxUploadBytes)
                    {
                        throw new RpcException(new Status(
                            StatusCode.ResourceExhausted,
                            $"A module may store at most {ModuleFileAccessService.MaxUploadBytes} bytes in one call."));
                    }

                    await spool.WriteAsync(message.Chunk.Data.Memory, context.CancellationToken);
                    break;

                default:
                    throw new RpcException(new Status(
                        StatusCode.InvalidArgument,
                        "An upload message must carry metadata or chunk data."));
            }
        }

        if (metadata is null)
        {
            throw new RpcException(new Status(
                StatusCode.InvalidArgument,
                "The upload stream carried no metadata message."));
        }

        spool.Position = 0;

        var saved = await _files.SaveAsync(
            moduleId,
            userId,
            ParseOptionalGuid(metadata.ParentId),
            metadata.FileName,
            metadata.MimeType,
            spool,
            context.CancellationToken);

        if (saved.Node is null)
        {
            throw new RpcException(new Status(
                StatusCode.Internal,
                "The Files module did not return the stored node."));
        }

        return new Api.UploadFileResponse { Node = ToModuleFileNode(saved.Node) };
    }

    /// <inheritdoc />
    public override async Task<Api.DeleteFileResponse> DeleteFile(
        Api.DeleteFileRequest request,
        ServerCallContext context)
    {
        var userId = RequireActingUser(context);

        if (!Guid.TryParse(request.NodeId, out var nodeId) || nodeId == Guid.Empty)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "node_id must be a GUID."));
        }

        var result = await _files.DeleteAsync(
            GetModuleId(context),
            userId,
            nodeId,
            context.CancellationToken);

        // "Not found" is reported as success = false rather than an error: a module cleaning up a
        // pointer should not have to treat an already-deleted file as a failed operation.
        return new Api.DeleteFileResponse { Success = result.Status == FilesAccessStatus.Success };
    }

    /// <inheritdoc />
    public override async Task<Api.CreateFolderResponse> CreateFolder(
        Api.CreateFolderRequest request,
        ServerCallContext context)
    {
        var userId = RequireActingUser(context);

        var result = await _files.CreateFolderAsync(
            GetModuleId(context),
            userId,
            ParseOptionalGuid(request.ParentId),
            request.Name,
            context.CancellationToken);

        if (result.Node is null)
        {
            throw new RpcException(new Status(
                StatusCode.Internal,
                "The Files module did not return the created folder."));
        }

        return new Api.CreateFolderResponse { Node = ToModuleFileNode(result.Node) };
    }

    /// <inheritdoc />
    public override async Task<Api.CreateModuleFileResponse> CreateModuleFile(
        Api.CreateModuleFileRequest request,
        ServerCallContext context)
    {
        var userId = RequireActingUser(context);

        var result = await _files.CreateModuleFileAsync(
            GetModuleId(context),
            userId,
            ParseOptionalGuid(request.ParentId),
            request.FileName,
            request.MimeType,
            request.ExternalId,
            context.CancellationToken);

        if (result.Node is null)
        {
            throw new RpcException(new Status(
                StatusCode.Internal,
                "The Files module did not return the module file node."));
        }

        return new Api.CreateModuleFileResponse { Node = ToModuleFileNode(result.Node) };
    }

    /// <inheritdoc />
    public override async Task<Api.UpdateModuleFileResponse> UpdateModuleFile(
        Api.UpdateModuleFileRequest request,
        ServerCallContext context)
    {
        var userId = RequireActingUser(context);

        if (!Guid.TryParse(request.NodeId, out var nodeId) || nodeId == Guid.Empty)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "node_id must be a GUID."));
        }

        var result = await _files.UpdateModuleFileAsync(
            GetModuleId(context),
            userId,
            nodeId,
            string.IsNullOrEmpty(request.FileName) ? null : request.FileName,
            string.IsNullOrEmpty(request.MimeType) ? null : request.MimeType,
            string.IsNullOrEmpty(request.ExternalId) ? null : request.ExternalId,
            context.CancellationToken);

        if (result.Node is null)
        {
            throw new RpcException(new Status(
                StatusCode.Internal,
                "The Files module did not return the updated module file node."));
        }

        return new Api.UpdateModuleFileResponse { Success = true, Node = ToModuleFileNode(result.Node) };
    }

    /// <inheritdoc />
    public override async Task<Api.CreateModuleFileShareResponse> CreateModuleFileShare(
        Api.CreateModuleFileShareRequest request,
        ServerCallContext context)
    {
        var userId = RequireActingUser(context);

        if (!Guid.TryParse(request.NodeId, out var nodeId) || nodeId == Guid.Empty)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "node_id must be a GUID."));
        }

        if (!Guid.TryParse(request.SharedWithId, out var sharedWithId) || sharedWithId == Guid.Empty)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "shared_with_id must be a GUID."));
        }

        if (!Enum.TryParse<ModuleFileShareType>(request.ShareType, ignoreCase: true, out var shareType)
            || !Enum.IsDefined(shareType))
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "share_type must be User, Team or Group."));
        }

        if (!Enum.TryParse<ModuleFileSharePermission>(request.Permission, ignoreCase: true, out var permission)
            || !Enum.IsDefined(permission))
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "permission must be Read, ReadWrite or Full."));
        }

        DateTimeOffset? expiresAt = null;
        if (!string.IsNullOrWhiteSpace(request.ExpiresAt))
        {
            if (!DateTimeOffset.TryParse(
                    request.ExpiresAt,
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.RoundtripKind,
                    out var parsedExpiry))
            {
                throw new RpcException(new Status(
                    StatusCode.InvalidArgument,
                    "expires_at must be an RFC 3339 timestamp."));
            }

            expiresAt = parsedExpiry;
        }

        var share = await _files.CreateModuleFileShareAsync(
            GetModuleId(context),
            userId,
            nodeId,
            shareType,
            sharedWithId,
            permission,
            expiresAt,
            context.CancellationToken);

        return new Api.CreateModuleFileShareResponse
        {
            Success = true,
            Share = ToModuleFileShare(share),
        };
    }

    /// <inheritdoc />
    public override async Task<Api.DeleteModuleFileSharesResponse> DeleteModuleFileShares(
        Api.DeleteModuleFileSharesRequest request,
        ServerCallContext context)
    {
        var userId = RequireActingUser(context);

        if (!Guid.TryParse(request.NodeId, out var nodeId) || nodeId == Guid.Empty)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "node_id must be a GUID."));
        }

        if (!Guid.TryParse(request.SharedWithId, out var sharedWithId) || sharedWithId == Guid.Empty)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "shared_with_id must be a GUID."));
        }

        if (!Enum.TryParse<ModuleFileShareType>(request.ShareType, ignoreCase: true, out var shareType)
            || !Enum.IsDefined(shareType))
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "share_type must be User, Team or Group."));
        }

        var removed = await _files.DeleteModuleFileSharesAsync(
            GetModuleId(context),
            userId,
            nodeId,
            shareType,
            sharedWithId,
            context.CancellationToken);

        return new Api.DeleteModuleFileSharesResponse { Success = true, Removed = removed };
    }

    // --- Anonymous share links (IModuleShareLinks) ----------------------------------------------

    /// <inheritdoc />
    public override async Task<Api.CreateAnonymousShareResponse> CreateAnonymousShare(
        Api.CreateAnonymousShareRequest request,
        ServerCallContext context)
    {
        var links = RequireShareLinks();
        var userId = RequireActingUser(context);
        var moduleId = GetModuleId(context);

        DateTimeOffset? expiresAt = null;
        if (!string.IsNullOrWhiteSpace(request.ExpiresAt))
        {
            if (!DateTimeOffset.TryParse(
                    request.ExpiresAt,
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.RoundtripKind,
                    out var parsedExpiry))
            {
                throw new RpcException(new Status(
                    StatusCode.InvalidArgument,
                    "expires_at must be an RFC 3339 timestamp."));
            }

            expiresAt = parsedExpiry;
        }

        try
        {
            var created = await links.CreateAsync(
                moduleId,
                request.ResourceId,
                userId,
                expiresAt,
                context.CancellationToken);

            return new Api.CreateAnonymousShareResponse
            {
                Success = true,
                Link = ToAnonymousShareLink(created),
            };
        }
        catch (ValidationException ex)
        {
            return new Api.CreateAnonymousShareResponse
            {
                Success = false,
                ErrorMessage = ex.Message,
            };
        }
    }

    /// <inheritdoc />
    public override async Task<Api.RevokeAnonymousShareResponse> RevokeAnonymousShare(
        Api.RevokeAnonymousShareRequest request,
        ServerCallContext context)
    {
        var links = RequireShareLinks();
        var userId = RequireActingUser(context);

        if (!Guid.TryParse(request.ShareId, out var shareId) || shareId == Guid.Empty)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "share_id must be a GUID."));
        }

        var revoked = await links.RevokeAsync(
            shareId,
            GetModuleId(context),
            userId,
            context.CancellationToken);

        return new Api.RevokeAnonymousShareResponse
        {
            Success = revoked,
            ErrorMessage = revoked ? string.Empty : "Share link not found.",
        };
    }

    /// <inheritdoc />
    public override async Task<Api.RotateAnonymousShareResponse> RotateAnonymousShare(
        Api.RotateAnonymousShareRequest request,
        ServerCallContext context)
    {
        var links = RequireShareLinks();
        var userId = RequireActingUser(context);

        if (!Guid.TryParse(request.ShareId, out var shareId) || shareId == Guid.Empty)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "share_id must be a GUID."));
        }

        var rotated = await links.RotateAsync(
            shareId,
            GetModuleId(context),
            userId,
            context.CancellationToken);

        return rotated is null
            ? new Api.RotateAnonymousShareResponse
            {
                Success = false,
                ErrorMessage = "Share link not found or no longer active.",
            }
            : new Api.RotateAnonymousShareResponse
            {
                Success = true,
                Link = ToAnonymousShareLink(rotated),
            };
    }

    // --- Media library (IMediaLibrary) ----------------------------------------------------------

    /// <inheritdoc />
    public override async Task<Api.GetMediaLibrarySourcesResponse> GetMediaLibrarySources(
        Api.GetMediaLibrarySourcesRequest request,
        ServerCallContext context)
    {
        var media = RequireMediaBroker();
        var userId = RequireActingUser(context);
        var mediaType = RequireMediaType(GetModuleId(context));

        var sources = await media.GetSourcesAsync(mediaType, userId, context.CancellationToken);

        var response = new Api.GetMediaLibrarySourcesResponse();
        response.Sources.AddRange(sources.Select(ToModuleMediaSource));
        return response;
    }

    /// <inheritdoc />
    public override async Task<Api.SetMediaLibrarySourcesResponse> SetMediaLibrarySources(
        Api.SetMediaLibrarySourcesRequest request,
        ServerCallContext context)
    {
        var media = RequireMediaBroker();
        var userId = RequireActingUser(context);
        var mediaType = RequireMediaType(GetModuleId(context));

        var sources = request.Sources.Select(ToCoreMediaSource).ToArray();
        await media.SetSourcesAsync(mediaType, userId, sources);

        return new Api.SetMediaLibrarySourcesResponse { Success = true };
    }

    /// <inheritdoc />
    public override async Task<Api.ListMediaLibraryFoldersResponse> ListMediaLibraryFolders(
        Api.ListMediaLibraryFoldersRequest request,
        ServerCallContext context)
    {
        var media = RequireMediaBroker();
        var moduleId = GetModuleId(context);
        var userId = RequireActingUser(context);
        await media.RequireFileConsentAsync(moduleId, userId, context.CancellationToken);

        var result = await media.ListFoldersAsync(
            userId,
            ParseOptionalGuid(request.ParentId),
            context.CancellationToken);

        var response = new Api.ListMediaLibraryFoldersResponse
        {
            Success = result.Status == FilesAccessStatus.Success,
            ErrorMessage = result.ErrorMessage ?? string.Empty,
        };

        if (result.Status == FilesAccessStatus.Success)
        {
            response.Folders.AddRange(result.Folders.Select(ToModuleMediaFolder));
        }
        else
        {
            response.ErrorMessage = "The files module is unavailable.";
        }

        return response;
    }

    /// <inheritdoc />
    public override async Task<Api.GetMediaLibraryFolderResponse> GetMediaLibraryFolder(
        Api.GetMediaLibraryFolderRequest request,
        ServerCallContext context)
    {
        var media = RequireMediaBroker();
        var moduleId = GetModuleId(context);
        var userId = RequireActingUser(context);
        await media.RequireFileConsentAsync(moduleId, userId, context.CancellationToken);

        if (!Guid.TryParse(request.FolderId, out var folderId))
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "folder_id must be a GUID."));
        }

        var result = await media.GetFolderAsync(userId, folderId, context.CancellationToken);
        if (result.Status != FilesAccessStatus.Success || result.Folder is null)
        {
            return new Api.GetMediaLibraryFolderResponse { Found = false };
        }

        return new Api.GetMediaLibraryFolderResponse
        {
            Found = true,
            Folder = ToModuleMediaFolder(result.Folder),
        };
    }

    /// <inheritdoc />
    public override async Task<Api.StartMediaLibraryScanResponse> StartMediaLibraryScan(
        Api.StartMediaLibraryScanRequest request,
        ServerCallContext context)
    {
        var media = RequireMediaBroker();
        var moduleId = GetModuleId(context);
        var userId = RequireActingUser(context);
        var mediaType = RequireMediaType(moduleId, out var scanType);
        await media.RequireFileConsentAsync(moduleId, userId, context.CancellationToken);

        var sources = await media.GetSourcesAsync(mediaType, userId, context.CancellationToken);
        if (sources.Count == 0)
        {
            return new Api.StartMediaLibraryScanResponse
            {
                Success = false,
                ErrorMessage = "No library sources are configured. Add a folder first.",
            };
        }

        var scanId = media.StartScan(moduleId, scanType, userId, sources);
        return new Api.StartMediaLibraryScanResponse { Success = true, ScanId = scanId.ToString() };
    }

    /// <inheritdoc />
    public override async Task<Api.GetMediaLibraryScanStatusResponse> GetMediaLibraryScanStatus(
        Api.GetMediaLibraryScanStatusRequest request,
        ServerCallContext context)
    {
        var media = RequireMediaBroker();
        var moduleId = GetModuleId(context);
        var userId = RequireActingUser(context);
        // Every media RPC needs files:read consent; the status reports a file name.
        await media.RequireFileConsentAsync(moduleId, userId, context.CancellationToken);

        if (!Guid.TryParse(request.ScanId, out var scanId))
        {
            return new Api.GetMediaLibraryScanStatusResponse { Found = false };
        }

        var snapshot = media.GetScanStatus(moduleId, userId, scanId);
        if (snapshot is null)
        {
            return new Api.GetMediaLibraryScanStatusResponse { Found = false };
        }

        return new Api.GetMediaLibraryScanStatusResponse
        {
            Found = true,
            Running = snapshot.Running,
            Canceled = snapshot.Canceled,
            Failed = snapshot.Failed,
            ErrorMessage = snapshot.ErrorMessage ?? string.Empty,
            Phase = snapshot.Phase,
            CurrentFile = snapshot.CurrentFile ?? string.Empty,
            FilesDiscovered = snapshot.FilesDiscovered,
            FilesProcessed = snapshot.FilesProcessed,
            TotalFiles = snapshot.TotalFiles,
            Imported = snapshot.Imported,
            FailedCount = snapshot.FailedCount,
            Removed = snapshot.Removed,
            TotalFound = snapshot.TotalFound,
            Skipped = snapshot.Skipped,
            PercentComplete = snapshot.PercentComplete,
        };
    }

    /// <inheritdoc />
    public override async Task<Api.CancelMediaLibraryScanResponse> CancelMediaLibraryScan(
        Api.CancelMediaLibraryScanRequest request,
        ServerCallContext context)
    {
        var media = RequireMediaBroker();
        var moduleId = GetModuleId(context);
        var userId = RequireActingUser(context);
        await media.RequireFileConsentAsync(moduleId, userId, context.CancellationToken);

        if (!Guid.TryParse(request.ScanId, out var scanId))
        {
            return new Api.CancelMediaLibraryScanResponse { Success = false };
        }

        var canceled = media.CancelScan(moduleId, userId, scanId);
        return new Api.CancelMediaLibraryScanResponse { Success = canceled };
    }

    /// <inheritdoc />
    public override async Task<Api.CountMediaLibraryItemsNotInSourcesResponse> CountMediaLibraryItemsNotInSources(
        Api.CountMediaLibraryItemsNotInSourcesRequest request,
        ServerCallContext context)
    {
        var media = RequireMediaBroker();
        var moduleId = GetModuleId(context);
        var userId = RequireActingUser(context);
        var scanType = RequireScanType(moduleId);
        await media.RequireFileConsentAsync(moduleId, userId, context.CancellationToken);

        var sources = request.Sources.Select(ToCoreMediaSource).ToArray();
        var (count, error) = await media.CountNotInSourcesAsync(
            sources, userId, scanType, context.CancellationToken);

        return new Api.CountMediaLibraryItemsNotInSourcesResponse
        {
            Success = error is null,
            Count = count,
            ErrorMessage = error ?? string.Empty,
        };
    }

    /// <inheritdoc />
    public override async Task<Api.PruneMediaLibraryItemsNotInSourcesResponse> PruneMediaLibraryItemsNotInSources(
        Api.PruneMediaLibraryItemsNotInSourcesRequest request,
        ServerCallContext context)
    {
        var media = RequireMediaBroker();
        var moduleId = GetModuleId(context);
        var userId = RequireActingUser(context);
        var scanType = RequireScanType(moduleId);
        await media.RequireFileConsentAsync(moduleId, userId, context.CancellationToken);

        var sources = request.Sources.Select(ToCoreMediaSource).ToArray();
        var (removed, error) = await media.PruneNotInSourcesAsync(
            sources, userId, scanType, context.CancellationToken);

        return new Api.PruneMediaLibraryItemsNotInSourcesResponse
        {
            Success = error is null,
            Removed = removed,
            ErrorMessage = error ?? string.Empty,
        };
    }

    private ModuleMediaLibraryService RequireMediaBroker() =>
        _media ?? throw new RpcException(new Status(
            StatusCode.Unavailable,
            "The media library capability is not available in this core."));

    private static string RequireMediaType(string moduleId)
        => RequireMediaType(moduleId, out _);

    private static string RequireMediaType(string moduleId, out string scanType)
    {
        if (!ModuleMediaLibraryService.TryResolveMediaType(moduleId, out var mediaType, out scanType))
        {
            throw new RpcException(new Status(
                StatusCode.FailedPrecondition,
                "This module does not own a media library."));
        }

        return mediaType;
    }

    private static string RequireScanType(string moduleId)
    {
        RequireMediaType(moduleId, out var scanType);
        return scanType;
    }

    private static Api.ModuleMediaLibrarySource ToModuleMediaSource(DotNetCloud.Core.DTOs.Media.MediaLibrarySource source) =>
        new()
        {
            SourceKind = source.SourceKind.ToString(),
            FolderId = source.FolderId?.ToString() ?? string.Empty,
            SharedFolderId = source.SharedFolderId?.ToString() ?? string.Empty,
            RelativePath = source.RelativePath ?? string.Empty,
            DisplayPath = source.DisplayPath,
            DisplayName = source.DisplayName,
            Enabled = source.Enabled,
        };

    private static DotNetCloud.Core.DTOs.Media.MediaLibrarySource ToCoreMediaSource(Api.ModuleMediaLibrarySource source)
    {
        if (!Enum.TryParse<DotNetCloud.Core.DTOs.Media.MediaLibrarySourceKind>(
                source.SourceKind, ignoreCase: true, out var kind))
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "source_kind is not a known media source kind."));
        }

        return new DotNetCloud.Core.DTOs.Media.MediaLibrarySource
        {
            SourceKind = kind,
            FolderId = ParseOptionalGuid(source.FolderId),
            SharedFolderId = ParseOptionalGuid(source.SharedFolderId),
            RelativePath = string.IsNullOrWhiteSpace(source.RelativePath) ? null : source.RelativePath,
            DisplayPath = source.DisplayPath,
            DisplayName = source.DisplayName,
            Enabled = source.Enabled,
        };
    }

    private static Api.ModuleMediaLibraryFolder ToModuleMediaFolder(MediaFolderInfo folder) =>
        new()
        {
            Id = folder.Id.ToString(),
            Name = folder.Name,
            NodeType = folder.NodeType,
            IsVirtual = folder.IsVirtual,
            VirtualSourceKind = folder.VirtualSourceKind ?? string.Empty,
            VirtualSourceId = folder.VirtualSourceId?.ToString() ?? string.Empty,
            VirtualRelativePath = folder.VirtualRelativePath ?? string.Empty,
            IconName = folder.IconName ?? string.Empty,
        };

    /// <summary>
    /// Requires the call to act for a verified end user.
    /// </summary>
    /// <param name="context">The gRPC call context.</param>
    /// <returns>The acting user id.</returns>
    /// <remarks>
    /// File operations have no module-scope form: a module uploading "for nobody" would either have
    /// to name a user itself (which the core never accepts) or write into a shared namespace. Both
    /// are refused instead of guessed at.
    /// </remarks>
    private static Guid RequireActingUser(ServerCallContext context)
    {
        var binding = CallerSubjectGuard.Bind(context, requestedUserId: null);

        if (!binding.IsAllowed || binding.IsModuleScope || binding.UserId == Guid.Empty)
        {
            throw new RpcException(new Status(
                StatusCode.Unauthenticated,
                "File access requires a verified end-user assertion."));
        }

        return binding.UserId;
    }

    /// <inheritdoc />
    public override async Task<Api.ExecuteAdminOperationResponse> ExecuteAdminOperation(
        Api.ExecuteAdminOperationRequest request,
        ServerCallContext context)
    {
        var operation = request.Operation ?? string.Empty;
        var adminOperations = _adminOperations ?? throw new RpcException(new Status(
            StatusCode.Unimplemented,
            "Administration operations are not wired in this host."));

        var userId = RequireActingUser(context);

        var adminRequest = new AdminOperationRequest
        {
            Operation = operation,
            ModuleId = string.IsNullOrWhiteSpace(request.TargetModuleId) ? null : request.TargetModuleId,
            Lines = request.Lines > 0 ? request.Lines : null,
            Level = string.IsNullOrWhiteSpace(request.Level) ? null : request.Level,
            Component = string.IsNullOrWhiteSpace(request.Component) ? null : request.Component,
            ConversationId = ParseOptionalGuid(request.ConversationId),
        };

        var result = await adminOperations.ExecuteAsync(userId, adminRequest, context.CancellationToken);

        return new Api.ExecuteAdminOperationResponse
        {
            Succeeded = result.Succeeded,
            Status = result.Status switch
            {
                AdminOperationStatus.Succeeded => Api.AdminOperationResultStatus.Succeeded,
                AdminOperationStatus.Refused => Api.AdminOperationResultStatus.Refused,
                AdminOperationStatus.Forbidden => Api.AdminOperationResultStatus.Forbidden,
                AdminOperationStatus.NotFound => Api.AdminOperationResultStatus.NotFound,
                _ => Api.AdminOperationResultStatus.Failed,
            },
            Output = result.Output ?? string.Empty,
            ErrorMessage = result.ErrorMessage ?? string.Empty,
        };
    }

    /// <inheritdoc />
    public override Task<Api.RenewUserAssertionResponse> RenewUserAssertion(
        Api.RenewUserAssertionRequest request,
        ServerCallContext context)
    {
        var moduleId = GetModuleId(context);
        var presented = context.RequestHeaders.Get(ModuleIdentityMetadata.UserAssertionHeader)?.Value;
        var token = request.Assertion;

        // The renewal must be for the same currently valid assertion the call presented: a module
        // cannot use one valid assertion to renew a different (for example another user's) token.
        if (_assertionKeyRing is null
            || string.IsNullOrWhiteSpace(token)
            || !string.Equals(token, presented, StringComparison.Ordinal)
            || !_assertionKeyRing.TryValidate(token, moduleId, out var assertion)
            || assertion is null)
        {
            throw new RpcException(new Status(StatusCode.Unauthenticated, "assertion renewal refused"));
        }

        var renewed = _assertionKeyRing.Renew(assertion);
        if (string.IsNullOrEmpty(renewed))
        {
            throw new RpcException(new Status(StatusCode.Unauthenticated, "assertion renewal refused"));
        }

        return Task.FromResult(new Api.RenewUserAssertionResponse
        {
            Assertion = renewed,
            Success = true,
        });
    }

    /// <inheritdoc />
    private IModuleShareLinkService RequireShareLinks() =>
        _shareLinks ?? throw new RpcException(new Status(
            StatusCode.Unimplemented,
            "Anonymous share links are not wired in this host."));

    /// <summary>Maps a share link onto the wire shape.</summary>
    /// <param name="link">The created/rotated link.</param>
    /// <returns>The proto link.</returns>
    private static Api.AnonymousShareLink ToAnonymousShareLink(ModuleShareLinkCreated link) => new()
    {
        ShareId = link.ShareId.ToString(),
        ModuleId = link.ModuleId,
        ResourceId = link.ResourceId,
        Scope = link.Scope,
        Token = link.Token,
        RelativeUrl = link.RelativeUrl,
        IssuedAt = link.IssuedAtUtc.ToString("O", CultureInfo.InvariantCulture),
        ExpiresAt = link.ExpiresAtUtc?.ToString("O", CultureInfo.InvariantCulture) ?? string.Empty,
    };

    /// <summary>Maps a module file share onto the wire shape.</summary>
    /// <param name="share">The share.</param>
    /// <returns>The proto share.</returns>
    private static Api.ModuleFileShare ToModuleFileShare(ModuleFileShareInfo share) =>
        new()
        {
            ShareId = share.ShareId.ToString(),
            NodeId = share.NodeId.ToString(),
            ShareType = share.ShareType.ToString(),
            SharedWithId = share.SharedWithId.ToString(),
            Permission = share.Permission.ToString(),
            ExpiresAt = share.ExpiresAt?.ToString("O", CultureInfo.InvariantCulture) ?? string.Empty,
            CreatedAt = share.CreatedAt.ToString("O", CultureInfo.InvariantCulture),
        };

    /// <summary>Maps a capability-level file node onto the wire shape.</summary>
    /// <param name="node">The node.</param>
    /// <returns>The proto node.</returns>
    private static Api.ModuleFileNode ToModuleFileNode(FileNodeInfo node) =>
        new()
        {
            Id = node.Id.ToString(),
            Name = node.Name,
            NodeType = node.NodeType,
            MimeType = node.MimeType ?? string.Empty,
            Size = node.Size,
            ParentId = node.ParentId?.ToString() ?? string.Empty,
            UpdatedAt = node.UpdatedAt?.ToString("O") ?? string.Empty,
            ModuleId = node.ModuleId ?? string.Empty,
            ExternalId = node.ExternalId ?? string.Empty,
        };

    /// <summary>Parses an optional GUID field, where empty means "not set".</summary>
    /// <param name="value">The wire value.</param>
    /// <returns>The GUID, or <see langword="null"/>.</returns>
    private static Guid? ParseOptionalGuid(string? value) =>
        Guid.TryParse(value, out var parsed) && parsed != Guid.Empty ? parsed : null;

    /// <summary>
    /// Resolves the user a consent query is about, binding it to the verified caller identity.
    /// </summary>
    /// <param name="context">The gRPC call context.</param>
    /// <param name="requestedUserId">The payload user id; empty means the acting user.</param>
    /// <returns>The user id, or <see cref="Guid.Empty"/> when the call carries no user subject.</returns>
    private static Guid ResolveConsentSubject(ServerCallContext context, string? requestedUserId)
    {
        var binding = CallerSubjectGuard.Bind(context, requestedUserId);
        if (!binding.IsAllowed)
        {
            throw CallerSubjectGuard.CreateDeniedException(binding.Outcome);
        }

        return binding.UserId;
    }

    /// <summary>
    /// Gets the scopes the module may actually use for a user: stored consent intersected with the
    /// scopes the module declared. A scope the manifest does not declare can never be granted.
    /// </summary>
    /// <param name="moduleId">The authenticated module id.</param>
    /// <param name="userId">The user id, or <see cref="Guid.Empty"/>.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The effective scopes, in catalog order.</returns>
    private async Task<IReadOnlyList<string>> GetEffectiveScopesAsync(
        string moduleId,
        Guid userId,
        CancellationToken cancellationToken)
    {
        if (userId == Guid.Empty)
        {
            return [];
        }

        var granted = await _consentPolicy.GetGrantedScopesAsync(moduleId, userId, cancellationToken);
        var declared = _consentPolicy.GetDeclaredScopes(moduleId);

        return declared is null
            ? granted
            : granted.Where(scope => declared.Contains(scope, StringComparer.Ordinal)).ToArray();
    }

    /// <summary>
    /// Gets the verified module id. <c>AuthenticationInterceptor</c> runs before this service, so
    /// a missing value means the interceptor chain is misconfigured and the call fails closed.
    /// </summary>
    private static string GetModuleId(ServerCallContext context)
    {
        if (context.UserState.TryGetValue("ModuleId", out var value) && value is string moduleId
            && !string.IsNullOrWhiteSpace(moduleId))
        {
            return moduleId;
        }

        throw new RpcException(new Status(
            StatusCode.Unauthenticated,
            "No authenticated module identity is available for this call"));
    }
}
