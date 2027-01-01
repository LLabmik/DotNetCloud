using DotNetCloud.Core;
using DotNetCloud.Core.Authorization;
using FileListScopes = DotNetCloud.Core.Capabilities.FileListScopes;
using IAuditLogger = DotNetCloud.Core.Capabilities.IAuditLogger;
using AuditEntry = DotNetCloud.Core.Capabilities.AuditEntry;
using AuditAction = DotNetCloud.Core.Capabilities.AuditAction;
using DotNetCloud.Core.DTOs.Media;
using DotNetCloud.Core.Errors;
using DotNetCloud.Core.Events;
using DotNetCloud.Core.Services;
using DotNetCloud.Modules.Files.Data;
using DotNetCloud.Modules.Files.Data.Services;
using DotNetCloud.Modules.Files.DTOs;
using DotNetCloud.Modules.Files.Events;
using DotNetCloud.Modules.Files.Host.Protos;
using DotNetCloud.Modules.Files.Models;
using DotNetCloud.Modules.Files.Options;
using DotNetCloud.Modules.Files.Services;
using Grpc.Core;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using System.Security.Claims;

namespace DotNetCloud.Modules.Files.Host.Services;

/// <summary>
/// gRPC service implementation for the Files module.
/// Exposes file system operations (CRUD, tree, sharing, trash, versioning) over gRPC
/// for the core server to invoke.
/// </summary>
public sealed class FilesGrpcService : FilesService.FilesServiceBase
{
    /// <summary>Deepest directory level a media scan will descend into.</summary>
    private const int MaxMediaWalkDepth = 64;

    /// <summary>Largest number of media candidates a single scan will collect.</summary>
    private const int MaxMediaCandidates = 200_000;
    private readonly FilesDbContext _db;
    private readonly IEventBus _eventBus;
    private readonly IFileStorageEngine _storageEngine;
    private readonly IAuditLogger _auditLogger;
    private readonly ILogger<FilesGrpcService> _logger;
    private readonly IFileVersioningSettingsProvider _versioningSettings;
    private readonly IWholeFileStorageService? _wholeFileStorage;
    private readonly DefaultUserContentProvisioner? _defaultUserContentProvisioner;
    private readonly DefaultUserContentQueue? _defaultUserContentQueue;
    private readonly IDownloadService? _downloadService;
    private readonly IFileService? _fileService;
    private readonly IPermissionService? _permissionService;
    private readonly IShareAccessMembershipResolver? _shareAccessMembershipResolver;
    private readonly ITrashService? _trashService;
    private readonly IQuotaService? _quotaService;
    private readonly long _maxFileSizeBytes;
    private readonly int _maxChunkSizeBytes;
    private readonly FileSystemOptions _fileSystemOptions;

    /// <summary>
    /// Initializes a new instance of the <see cref="FilesGrpcService"/> class.
    /// </summary>
    public FilesGrpcService(
        FilesDbContext db,
        IEventBus eventBus,
        IFileStorageEngine storageEngine,
        IAuditLogger auditLogger,
        ILogger<FilesGrpcService> logger,
        IFileVersioningSettingsProvider versioningSettings,
        IWholeFileStorageService? wholeFileStorageService = null,
        DefaultUserContentProvisioner? defaultUserContentProvisioner = null,
        DefaultUserContentQueue? defaultUserContentQueue = null,
        IDownloadService? downloadService = null,
        IFileService? fileService = null,
        IQuotaService? quotaService = null,
        ITrashService? trashService = null,
        IOptions<FileUploadOptions>? uploadOptions = null,
        IOptions<FileSystemOptions>? fileSystemOptions = null,
        IPermissionService? permissionService = null,
        IShareAccessMembershipResolver? shareAccessMembershipResolver = null)
    {
        _db = db;
        _eventBus = eventBus;
        _storageEngine = storageEngine;
        _auditLogger = auditLogger;
        _logger = logger;
        _versioningSettings = versioningSettings;
        _wholeFileStorage = wholeFileStorageService;
        _defaultUserContentProvisioner = defaultUserContentProvisioner;
        _defaultUserContentQueue = defaultUserContentQueue;
        _downloadService = downloadService;
        _fileService = fileService;
        _permissionService = permissionService;
        _shareAccessMembershipResolver = shareAccessMembershipResolver;
        _trashService = trashService;
        _quotaService = quotaService;
        _maxFileSizeBytes = uploadOptions?.Value.MaxFileSizeBytes ?? new FileUploadOptions().MaxFileSizeBytes;
        _maxChunkSizeBytes = uploadOptions?.Value.MaxChunkSizeBytes ?? new FileUploadOptions().MaxChunkSizeBytes;
        _fileSystemOptions = fileSystemOptions?.Value ?? new FileSystemOptions();
    }

    /// <inheritdoc />
    public override async Task<CreateFolderResponse> CreateFolder(
        CreateFolderRequest request, ServerCallContext context)
    {
        if (string.IsNullOrWhiteSpace(request.Name))
        {
            return new CreateFolderResponse { Success = false, ErrorMessage = "Folder name is required." };
        }

        if (!Guid.TryParse(request.UserId, out var userId))
        {
            return new CreateFolderResponse { Success = false, ErrorMessage = "Invalid user ID format." };
        }

        if (!ValidateAuthenticatedCaller(userId, context, out var callerError))
        {
            return new CreateFolderResponse { Success = false, ErrorMessage = callerError };
        }

        Guid? parentId = string.IsNullOrEmpty(request.ParentId)
            ? null
            : Guid.TryParse(request.ParentId, out var pid) ? pid : null;

        if (_fileService is not null)
        {
            // Delegate to the real service so the materialized path, sibling-name uniqueness,
            // sync sequence and search/index events match the UI folder creation path.
            FileNode? created;
            try
            {
                var caller = new CallerContext(userId, Array.Empty<string>(), CallerType.User);
                var createdDto = await _fileService.CreateFolderAsync(
                    new CreateFolderDto { Name = request.Name, ParentId = parentId },
                    caller,
                    context.CancellationToken);

                created = await _db.FileNodes
                    .AsNoTracking()
                    .FirstOrDefaultAsync(n => n.Id == createdDto.Id, context.CancellationToken);
            }
            catch (NotFoundException)
            {
                return new CreateFolderResponse { Success = false, ErrorMessage = "Parent folder not found." };
            }
            catch (DotNetCloudException ex)
            {
                return new CreateFolderResponse { Success = false, ErrorMessage = ex.Message };
            }

            if (created is null)
            {
                return new CreateFolderResponse { Success = false, ErrorMessage = "The folder was not returned." };
            }

            await WriteFolderCreatedAuditAndLogAsync(created, userId, context);
            return new CreateFolderResponse { Success = true, Node = ToMessage(created) };
        }

        // Fallback for hosts without the file service (tests only): keep the parent path exact —
        // appending the parent id again would produce a double-parent materialized path.
        string materializedPath;
        int depth;

        if (parentId.HasValue)
        {
            var parent = await _db.FileNodes
                .AsNoTracking()
                .FirstOrDefaultAsync(n => n.Id == parentId.Value
                                          && n.NodeType == FileNodeType.Folder
                                          && n.OwnerId == userId
                                          && !n.IsDeleted,
                    context.CancellationToken);

            if (parent is null)
            {
                return new CreateFolderResponse { Success = false, ErrorMessage = "Parent folder not found." };
            }

            var duplicate = await _db.FileNodes
                .AsNoTracking()
                .AnyAsync(n => n.ParentId == parentId && n.Name == request.Name && !n.IsDeleted,
                    context.CancellationToken);
            if (duplicate)
            {
                return new CreateFolderResponse
                {
                    Success = false,
                    ErrorMessage = $"A folder named '{request.Name}' already exists in this location."
                };
            }

            materializedPath = parent.MaterializedPath;
            depth = parent.Depth + 1;
        }
        else
        {
            materializedPath = string.Empty;
            depth = 0;
        }

        var folder = new FileNode
        {
            Name = request.Name,
            NodeType = FileNodeType.Folder,
            OwnerId = userId,
            ParentId = parentId,
            Depth = depth
        };
        // Set the full path including this node's ID
        folder.MaterializedPath = string.IsNullOrEmpty(materializedPath)
            ? $"/{folder.Id}"
            : $"{materializedPath}/{folder.Id}";

        _db.FileNodes.Add(folder);
        await _db.SaveChangesAsync(context.CancellationToken);

        await WriteFolderCreatedAuditAndLogAsync(folder, userId, context);

        return new CreateFolderResponse { Success = true, Node = ToMessage(folder) };
    }

    private async Task WriteFolderCreatedAuditAndLogAsync(
        FileNode folder, Guid userId, ServerCallContext context)
    {
        await _auditLogger.LogAsync(new AuditEntry
        {
            Caller = new CallerContext(userId, Array.Empty<string>(), CallerType.User),
            ModuleId = "dotnetcloud.files",
            Action = AuditAction.Create,
            EntityType = "Folder",
            EntityId = folder.Id,
            Description = $"create-folder:{folder.Name}",
        }, context.CancellationToken);

        _logger.LogInformation("Folder {FolderId} '{Name}' created", folder.Id, LogSanitizer.Sanitize(folder.Name));
    }

    /// <inheritdoc />
    public override async Task<CreateModuleFileResponse> CreateModuleFile(
        CreateModuleFileRequest request, ServerCallContext context)
    {
        if (!Guid.TryParse(request.UserId, out var userId))
        {
            return new CreateModuleFileResponse { Success = false, ErrorMessage = "Invalid user ID format." };
        }

        if (!ValidateAuthenticatedCaller(userId, context, out var callerError))
        {
            return new CreateModuleFileResponse { Success = false, ErrorMessage = callerError };
        }

        if (_fileService is null)
        {
            return new CreateModuleFileResponse { Success = false, ErrorMessage = "Module file operations are unavailable." };
        }

        Guid? parentId = string.IsNullOrEmpty(request.ParentId)
            ? null
            : Guid.TryParse(request.ParentId, out var pid) ? pid : null;

        try
        {
            var caller = new CallerContext(userId, [], CallerType.User);
            var created = await _fileService.CreateModuleFileAsync(
                new DotNetCloud.Modules.Files.DTOs.CreateModuleFileDto
                {
                    ParentId = parentId,
                    Name = request.Name,
                    MimeType = request.MimeType,
                    ModuleId = request.ModuleId,
                    ExternalId = request.ExternalId,
                },
                caller,
                context.CancellationToken);

            var node = await _db.FileNodes
                .AsNoTracking()
                .FirstOrDefaultAsync(n => n.Id == created.Id, context.CancellationToken);

            return node is null
                ? new CreateModuleFileResponse { Success = false, ErrorMessage = "The module file node was not returned." }
                : new CreateModuleFileResponse { Success = true, Node = ToMessage(node) };
        }
        catch (DotNetCloudException ex)
        {
            return new CreateModuleFileResponse { Success = false, ErrorMessage = ex.Message };
        }
    }

    /// <inheritdoc />
    public override async Task<UpdateModuleFileResponse> UpdateModuleFile(
        UpdateModuleFileRequest request, ServerCallContext context)
    {
        if (!Guid.TryParse(request.NodeId, out var nodeId) ||
            !Guid.TryParse(request.UserId, out var userId))
        {
            return new UpdateModuleFileResponse { Success = false, ErrorMessage = "Invalid ID format." };
        }

        if (!ValidateAuthenticatedCaller(userId, context, out var callerError))
        {
            return new UpdateModuleFileResponse { Success = false, ErrorMessage = callerError };
        }

        if (_fileService is null)
        {
            return new UpdateModuleFileResponse { Success = false, ErrorMessage = "Module file operations are unavailable." };
        }

        try
        {
            var caller = new CallerContext(userId, [], CallerType.User);
            var updated = await _fileService.UpdateModuleFileAsync(
                nodeId,
                new DotNetCloud.Modules.Files.DTOs.UpdateModuleFileDto
                {
                    ModuleId = request.ModuleId,
                    Name = string.IsNullOrEmpty(request.Name) ? null : request.Name,
                    MimeType = string.IsNullOrEmpty(request.MimeType) ? null : request.MimeType,
                    ExternalId = string.IsNullOrEmpty(request.ExternalId) ? null : request.ExternalId,
                },
                caller,
                context.CancellationToken);

            var node = await _db.FileNodes
                .AsNoTracking()
                .FirstOrDefaultAsync(n => n.Id == updated.Id, context.CancellationToken);

            return node is null
                ? new UpdateModuleFileResponse { Success = false, ErrorMessage = "The module file node was not returned." }
                : new UpdateModuleFileResponse { Success = true, Found = true, Node = ToMessage(node) };
        }
        catch (NotFoundException)
        {
            return UpdateModuleFileNotFound();
        }
        catch (DotNetCloudException)
        {
            // "Not found" and "not permitted" answer identically so the caller cannot probe for
            // the existence of a node it may not own.
            return UpdateModuleFileNotFound();
        }
    }

    private static UpdateModuleFileResponse UpdateModuleFileNotFound() => new()
    {
        Success = false,
        Found = false,
        ErrorMessage = "The module file node was not found or is not owned by this module.",
    };

    /// <inheritdoc />
    public override async Task<CreateModuleFileShareResponse> CreateModuleFileShare(
        CreateModuleFileShareRequest request, ServerCallContext context)
    {
        if (!Guid.TryParse(request.NodeId, out var nodeId)
            || !Guid.TryParse(request.UserId, out var userId)
            || !Guid.TryParse(request.SharedWithId, out var sharedWithId)
            || sharedWithId == Guid.Empty)
        {
            return new CreateModuleFileShareResponse { Success = false, ErrorMessage = "Invalid share request id." };
        }

        if (!ValidateAuthenticatedCaller(userId, context, out var callerError))
        {
            return new CreateModuleFileShareResponse { Success = false, ErrorMessage = callerError };
        }

        if (!Enum.TryParse<ShareType>(request.ShareType, ignoreCase: true, out var shareType)
            || shareType is not (ShareType.User or ShareType.Team or ShareType.Group))
        {
            return new CreateModuleFileShareResponse { Success = false, ErrorMessage = "Invalid share type." };
        }

        if (!Enum.TryParse<SharePermission>(request.Permission, ignoreCase: true, out var permission))
        {
            return new CreateModuleFileShareResponse { Success = false, ErrorMessage = "Invalid permission." };
        }

        DateTime? expiresAt = null;
        if (!string.IsNullOrWhiteSpace(request.ExpiresAt))
        {
            if (!DateTimeOffset.TryParse(
                    request.ExpiresAt,
                    System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.RoundtripKind,
                    out var parsedExpiry))
            {
                return new CreateModuleFileShareResponse { Success = false, ErrorMessage = "expires_at must be an RFC 3339 timestamp." };
            }

            expiresAt = parsedExpiry.UtcDateTime;
        }

        // Only the acting user's own node: a module cannot share another account's file. A
        // module-owned node must also belong to the calling module, so one module cannot share
        // another module's record. Ordinary user-owned files (for example an attachment the module
        // uploaded through UploadFileAsync) remain shareable because the acting user owns them.
        var node = await _db.FileNodes
            .AsNoTracking()
            .FirstOrDefaultAsync(
                n => n.Id == nodeId
                     && n.OwnerId == userId
                     && (string.IsNullOrEmpty(n.ModuleId) || n.ModuleId == request.ModuleId)
                     && !n.IsDeleted,
                context.CancellationToken);

        if (node is null)
        {
            return new CreateModuleFileShareResponse { Success = false, Found = false, ErrorMessage = "Node not found." };
        }

        var share = await _db.FileShares.FirstOrDefaultAsync(
            s => s.FileNodeId == nodeId
                 && s.CreatedByUserId == userId
                 && s.ShareType == shareType
                 && ((s.SharedWithUserId == sharedWithId && shareType == ShareType.User)
                     || (s.SharedWithTeamId == sharedWithId && shareType == ShareType.Team)
                     || (s.SharedWithGroupId == sharedWithId && shareType == ShareType.Group)),
            context.CancellationToken);

        if (share is null)
        {
            share = new Models.FileShare
            {
                FileNodeId = nodeId,
                ShareType = shareType,
                Permission = permission,
                CreatedByUserId = userId,
                ExpiresAt = expiresAt,
                Note = "module-managed",
                SharedWithUserId = shareType == ShareType.User ? sharedWithId : null,
                SharedWithTeamId = shareType == ShareType.Team ? sharedWithId : null,
                SharedWithGroupId = shareType == ShareType.Group ? sharedWithId : null,
            };
            _db.FileShares.Add(share);
        }
        else
        {
            share.Permission = permission;
            share.ExpiresAt = expiresAt;
        }

        await _db.SaveChangesAsync(context.CancellationToken);

        await _auditLogger.LogAsync(new AuditEntry
        {
            Caller = new CallerContext(userId, Array.Empty<string>(), CallerType.User),
            ModuleId = "dotnetcloud.files",
            Action = AuditAction.Share,
            EntityType = "FileShare",
            EntityId = share.Id,
            Description = $"create-module-file-share:{nodeId}:{shareType}:{permission}",
        }, context.CancellationToken);

        return new CreateModuleFileShareResponse
        {
            Success = true,
            Found = true,
            Share = ToShareMessage(share),
        };
    }

    /// <inheritdoc />
    public override async Task<DeleteModuleFileSharesResponse> DeleteModuleFileShares(
        DeleteModuleFileSharesRequest request, ServerCallContext context)
    {
        if (!Guid.TryParse(request.NodeId, out var nodeId)
            || !Guid.TryParse(request.UserId, out var userId)
            || !Guid.TryParse(request.SharedWithId, out var sharedWithId)
            || sharedWithId == Guid.Empty)
        {
            return new DeleteModuleFileSharesResponse { Success = false, ErrorMessage = "Invalid share request id." };
        }

        if (!ValidateAuthenticatedCaller(userId, context, out var callerError))
        {
            return new DeleteModuleFileSharesResponse { Success = false, ErrorMessage = callerError };
        }

        if (!Enum.TryParse<ShareType>(request.ShareType, ignoreCase: true, out var shareType)
            || shareType is not (ShareType.User or ShareType.Team or ShareType.Group))
        {
            return new DeleteModuleFileSharesResponse { Success = false, ErrorMessage = "Invalid share type." };
        }

        var nodeExists = await _db.FileNodes
            .AsNoTracking()
            .AnyAsync(
                n => n.Id == nodeId
                     && n.OwnerId == userId
                     && (string.IsNullOrEmpty(n.ModuleId) || n.ModuleId == request.ModuleId)
                     && !n.IsDeleted,
                context.CancellationToken);

        if (!nodeExists)
        {
            return new DeleteModuleFileSharesResponse { Success = false, Found = false, ErrorMessage = "Node not found." };
        }

        var shares = await _db.FileShares
            .Where(s => s.FileNodeId == nodeId
                        && s.CreatedByUserId == userId
                        && s.ShareType == shareType
                        && ((s.SharedWithUserId == sharedWithId && shareType == ShareType.User)
                            || (s.SharedWithTeamId == sharedWithId && shareType == ShareType.Team)
                            || (s.SharedWithGroupId == sharedWithId && shareType == ShareType.Group)))
            .ToListAsync(context.CancellationToken);

        if (shares.Count > 0)
        {
            _db.FileShares.RemoveRange(shares);
            await _db.SaveChangesAsync(context.CancellationToken);

            foreach (var share in shares)
            {
                await _auditLogger.LogAsync(new AuditEntry
                {
                    Caller = new CallerContext(userId, Array.Empty<string>(), CallerType.User),
                    ModuleId = "dotnetcloud.files",
                    Action = AuditAction.Unshare,
                    EntityType = "FileShare",
                    EntityId = share.Id,
                    Description = $"delete-module-file-shares:{nodeId}:{shareType}",
                }, context.CancellationToken);
            }
        }

        return new DeleteModuleFileSharesResponse { Success = true, Found = true, Removed = shares.Count };
    }

    /// <inheritdoc />
    public override async Task<ListNodesResponse> ListNodes(
        ListNodesRequest request, ServerCallContext context)
    {
        var response = new ListNodesResponse();

        if (!Guid.TryParse(request.UserId, out var userId))
        {
            return response;
        }

        if (!ValidateAuthenticatedCaller(userId, context, out _))
        {
            return response;
        }

        if (!FileListScopes.TryNormalize(request.Scope, out var scope))
        {
            return response;
        }

        Guid? parentId = string.IsNullOrEmpty(request.ParentId)
            ? null
            : Guid.TryParse(request.ParentId, out var pid) ? pid : null;

        var pageSize = request.PageSize > 0 ? Math.Min(request.PageSize, 500) : 50;
        var page = request.Page > 0 ? request.Page : 1;

        if (_fileService is not null)
        {
            var caller = new CallerContext(userId, Array.Empty<string>(), CallerType.User);
            var pageResult = await _fileService.ListVisibleAsync(
                caller, parentId, scope, page, pageSize, context.CancellationToken);

            response.TotalCount = pageResult.TotalCount;
            response.Nodes.AddRange(pageResult.Items.Select(ToMessage));
            return response;
        }

        // Fallback for hosts/tests without IFileService: owner-only; shared/visible fail closed.
        if (scope != FileListScopes.Own)
        {
            return response;
        }

        var query = _db.FileNodes
            .AsNoTracking()
            .Where(n => n.OwnerId == userId && n.ParentId == parentId);

        // Sorting
        query = request.SortBy?.ToLowerInvariant() switch
        {
            "size" => request.SortDesc ? query.OrderByDescending(n => n.Size) : query.OrderBy(n => n.Size),
            "updated_at" => request.SortDesc ? query.OrderByDescending(n => n.UpdatedAt) : query.OrderBy(n => n.UpdatedAt),
            "created_at" => request.SortDesc ? query.OrderByDescending(n => n.CreatedAt) : query.OrderBy(n => n.CreatedAt),
            _ => request.SortDesc
                ? query.OrderByDescending(n => n.NodeType).ThenByDescending(n => n.Name)
                : query.OrderBy(n => n.NodeType).ThenBy(n => n.Name)
        };

        response.TotalCount = await query.CountAsync(context.CancellationToken);

        var nodes = await query
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(context.CancellationToken);

        response.Nodes.AddRange(nodes.Select(ToMessage));
        return response;
    }

    /// <inheritdoc />
    public override async Task<GetNodeResponse> GetNode(
        GetNodeRequest request, ServerCallContext context)
    {
        if (!Guid.TryParse(request.NodeId, out var nodeId) ||
            !Guid.TryParse(request.UserId, out var userId))
        {
            return new GetNodeResponse { Found = false };
        }

        if (!ValidateAuthenticatedCaller(userId, context, out _))
        {
            return new GetNodeResponse { Found = false };
        }

        // Parity with IFileDirectory.GetFileInfoAsync: the virtual root resolves as a folder node.
        if (nodeId == VirtualMountedNodeRegistry.DotNetCloudRootId)
        {
            return new GetNodeResponse
            {
                Found = true,
                Node = new FileNodeMessage
                {
                    Id = nodeId.ToString(),
                    Name = "My Files",
                    NodeType = "Folder",
                    OwnerId = userId.ToString(),
                },
            };
        }

        if (_permissionService is not null)
        {
            var caller = new CallerContext(userId, Array.Empty<string>(), CallerType.User);
            var permission = await _permissionService.GetEffectivePermissionAsync(
                nodeId, caller, context.CancellationToken);
            if (permission is null)
            {
                return new GetNodeResponse { Found = false };
            }

            var accessibleNode = await _db.FileNodes
                .AsNoTracking()
                .FirstOrDefaultAsync(n => n.Id == nodeId && !n.IsDeleted, context.CancellationToken);

            return accessibleNode is null
                ? new GetNodeResponse { Found = false }
                : new GetNodeResponse { Found = true, Node = ToMessage(accessibleNode) };
        }

        var node = await _db.FileNodes
            .AsNoTracking()
            .FirstOrDefaultAsync(n => n.Id == nodeId && n.OwnerId == userId && !n.IsDeleted, context.CancellationToken);

        if (node is null)
        {
            return new GetNodeResponse { Found = false };
        }

        return new GetNodeResponse { Found = true, Node = ToMessage(node) };
    }

    /// <inheritdoc />
    public override async Task<ListMediaFoldersResponse> ListMediaFolders(
        ListMediaFoldersRequest request, ServerCallContext context)
    {
        var response = new ListMediaFoldersResponse();

        if (!Guid.TryParse(request.UserId, out var userId))
        {
            response.ErrorMessage = "Invalid user ID format.";
            return response;
        }

        if (!ValidateAuthenticatedCaller(userId, context, out var callerError))
        {
            response.ErrorMessage = callerError;
            return response;
        }

        if (_fileService is null)
        {
            response.ErrorMessage = "Folder listing is unavailable.";
            return response;
        }

        var caller = new CallerContext(userId, [], CallerType.User);
        IReadOnlyList<DotNetCloud.Modules.Files.DTOs.FileNodeDto> nodes;

        if (string.IsNullOrWhiteSpace(request.ParentId))
        {
            // ListRootAsync includes the virtual _DotNetCloud root (and its shared mounts) first.
            nodes = await _fileService.ListRootAsync(caller, context.CancellationToken);
        }
        else if (Guid.TryParse(request.ParentId, out var parentId))
        {
            nodes = await _fileService.ListChildrenAsync(parentId, caller, context.CancellationToken);
        }
        else
        {
            response.ErrorMessage = "Invalid parent folder id.";
            return response;
        }

        response.Success = true;
        response.Folders.AddRange(nodes
            .Where(node => string.Equals(node.NodeType, "Folder", StringComparison.OrdinalIgnoreCase))
            .Select(ToMediaFolderMessage));

        return response;
    }

    /// <inheritdoc />
    public override async Task<GetMediaFolderResponse> GetMediaFolder(
        GetMediaFolderRequest request, ServerCallContext context)
    {
        var response = new GetMediaFolderResponse();

        if (!Guid.TryParse(request.UserId, out var userId))
        {
            response.ErrorMessage = "Invalid user ID format.";
            return response;
        }

        if (!ValidateAuthenticatedCaller(userId, context, out var callerError))
        {
            response.ErrorMessage = callerError;
            return response;
        }

        if (_fileService is null)
        {
            response.ErrorMessage = "Folder lookup is unavailable.";
            return response;
        }

        if (!Guid.TryParse(request.FolderId, out var folderId))
        {
            response.ErrorMessage = "Invalid folder id.";
            return response;
        }

        var caller = new CallerContext(userId, [], CallerType.User);
        var node = await _fileService.GetNodeAsync(folderId, caller, context.CancellationToken);
        if (node is null)
        {
            return response;
        }

        response.Found = true;
        response.Folder = ToMediaFolderMessage(node);
        return response;
    }

    /// <inheritdoc />
    public override async Task<RenameNodeResponse> RenameNode(
        RenameNodeRequest request, ServerCallContext context)
    {
        if (string.IsNullOrWhiteSpace(request.NewName))
        {
            return new RenameNodeResponse { Success = false, ErrorMessage = "New name is required." };
        }

        if (!Guid.TryParse(request.NodeId, out var nodeId) ||
            !Guid.TryParse(request.UserId, out var userId))
        {
            return new RenameNodeResponse { Success = false, ErrorMessage = "Invalid node/user ID format." };
        }

        if (!ValidateAuthenticatedCaller(userId, context, out var callerError))
        {
            return new RenameNodeResponse { Success = false, ErrorMessage = callerError };
        }

        if (_fileService is not null)
        {
            // Delegate to the real service so read-only guards, sibling-name uniqueness, the sync
            // sequence and rename events match the UI path.
            try
            {
                var caller = new CallerContext(userId, Array.Empty<string>(), CallerType.User);
                await _fileService.RenameAsync(
                    nodeId,
                    new RenameNodeDto { Name = request.NewName },
                    caller,
                    context.CancellationToken);

                _logger.LogInformation(
                    "Node {NodeId} renamed to '{NewName}'", nodeId, LogSanitizer.Sanitize(request.NewName));
                return new RenameNodeResponse { Success = true };
            }
            catch (NotFoundException)
            {
                return new RenameNodeResponse { Success = false, ErrorMessage = "Node not found." };
            }
            catch (DotNetCloudException ex)
            {
                return new RenameNodeResponse { Success = false, ErrorMessage = ex.Message };
            }
        }

        var node = await _db.FileNodes
            .FirstOrDefaultAsync(n => n.Id == nodeId && n.OwnerId == userId && !n.IsDeleted, context.CancellationToken);
        if (node is null)
        {
            return new RenameNodeResponse { Success = false, ErrorMessage = "Node not found." };
        }

        if (node.IsReadOnly)
        {
            return new RenameNodeResponse
            {
                Success = false,
                ErrorMessage = "FILE_READ_ONLY: Default content is read-only and cannot be renamed."
            };
        }

        node.Name = request.NewName;
        node.UpdatedAt = DateTime.UtcNow;

        await _db.SaveChangesAsync(context.CancellationToken);

        _logger.LogInformation("Node {NodeId} renamed to '{NewName}'", nodeId, LogSanitizer.Sanitize(request.NewName));

        return new RenameNodeResponse { Success = true };
    }

    /// <inheritdoc />
    public override async Task<MoveNodeResponse> MoveNode(
        MoveNodeRequest request, ServerCallContext context)
    {
        if (!Guid.TryParse(request.NodeId, out var nodeId) ||
            !Guid.TryParse(request.UserId, out var userId))
        {
            return new MoveNodeResponse { Success = false, ErrorMessage = "Invalid node/user ID." };
        }

        if (!ValidateAuthenticatedCaller(userId, context, out var callerError))
        {
            return new MoveNodeResponse { Success = false, ErrorMessage = callerError };
        }

        if (!Guid.TryParse(request.TargetParentId, out var targetParentId))
        {
            return new MoveNodeResponse { Success = false, ErrorMessage = "Invalid target parent ID." };
        }

        if (_fileService is not null)
        {
            // Delegate to the real service so descendant materialized paths are rewritten (an
            // inherited share is revoked when a subtree leaves a shared folder), read-only guards,
            // sibling-name uniqueness and move events are all applied consistently.
            try
            {
                var caller = new CallerContext(userId, Array.Empty<string>(), CallerType.User);
                await _fileService.MoveAsync(
                    nodeId,
                    new MoveNodeDto { TargetParentId = targetParentId },
                    caller,
                    context.CancellationToken);

                _logger.LogInformation("Node {NodeId} moved to parent {TargetParentId}", nodeId, targetParentId);
                return new MoveNodeResponse { Success = true };
            }
            catch (NotFoundException)
            {
                return new MoveNodeResponse { Success = false, ErrorMessage = "Target folder not found." };
            }
            catch (DotNetCloudException ex)
            {
                return new MoveNodeResponse { Success = false, ErrorMessage = ex.Message };
            }
        }

        var node = await _db.FileNodes
            .FirstOrDefaultAsync(n => n.Id == nodeId && n.OwnerId == userId && !n.IsDeleted, context.CancellationToken);
        if (node is null)
        {
            return new MoveNodeResponse { Success = false, ErrorMessage = "Node not found." };
        }

        if (node.IsReadOnly)
        {
            return new MoveNodeResponse
            {
                Success = false,
                ErrorMessage = "FILE_READ_ONLY: Default content is read-only and cannot be moved."
            };
        }

        var targetParent = await _db.FileNodes
            .AsNoTracking()
            .FirstOrDefaultAsync(n => n.Id == targetParentId
                                      && n.NodeType == FileNodeType.Folder
                                      && n.OwnerId == userId
                                      && !n.IsDeleted,
                context.CancellationToken);

        if (targetParent is null)
        {
            return new MoveNodeResponse { Success = false, ErrorMessage = "Target folder not found." };
        }

        // Prevent moving a folder into itself or its descendants
        if (node.NodeType == FileNodeType.Folder &&
            targetParent.MaterializedPath.StartsWith(node.MaterializedPath, StringComparison.Ordinal))
        {
            return new MoveNodeResponse { Success = false, ErrorMessage = "Cannot move a folder into itself or a descendant." };
        }

        // Fallback path (tests only): rewrite descendant materialized paths on a subtree move.
        var previousPath = node.MaterializedPath;
        node.ParentId = targetParentId;
        node.Depth = targetParent.Depth + 1;
        var newPath = $"{targetParent.MaterializedPath}/{node.Id}";
        node.MaterializedPath = newPath;
        node.UpdatedAt = DateTime.UtcNow;

        if (node.NodeType == FileNodeType.Folder && !string.IsNullOrEmpty(previousPath))
        {
            var descendants = await _db.FileNodes
                .Where(n => n.MaterializedPath.StartsWith(previousPath + "/"))
                .ToListAsync(context.CancellationToken);

            foreach (var descendant in descendants)
            {
                descendant.MaterializedPath = newPath + descendant.MaterializedPath[previousPath.Length..];
                descendant.Depth = descendant.MaterializedPath.Count(c => c == '/') - 1;
            }
        }

        await _db.SaveChangesAsync(context.CancellationToken);

        _logger.LogInformation("Node {NodeId} moved to parent {TargetParentId}", nodeId, targetParentId);

        return new MoveNodeResponse { Success = true };
    }

    /// <inheritdoc />
    public override async Task<CopyNodeResponse> CopyNode(
        CopyNodeRequest request, ServerCallContext context)
    {
        if (!Guid.TryParse(request.NodeId, out var nodeId) ||
            !Guid.TryParse(request.TargetParentId, out var targetParentId) ||
            !Guid.TryParse(request.UserId, out var userId))
        {
            return new CopyNodeResponse { Success = false, ErrorMessage = "Invalid ID format." };
        }

        if (!ValidateAuthenticatedCaller(userId, context, out var callerError))
        {
            return new CopyNodeResponse { Success = false, ErrorMessage = callerError };
        }

        if (_fileService is null)
        {
            return new CopyNodeResponse { Success = false, ErrorMessage = "Copy is unavailable." };
        }

        try
        {
            // Delegate to the real service so permission, quota, version and chunk-reference
            // bookkeeping match the UI copy path instead of being re-implemented here.
            var caller = new CallerContext(userId, [], CallerType.User);
            var copied = await _fileService.CopyAsync(nodeId, targetParentId, caller, context.CancellationToken);

            var copiedNode = await _db.FileNodes
                .AsNoTracking()
                .FirstOrDefaultAsync(n => n.Id == copied.Id, context.CancellationToken);

            _logger.LogInformation("Node {SourceId} copied to {CopyId} in parent {TargetParentId}",
                nodeId, copied.Id, targetParentId);

            return new CopyNodeResponse
            {
                Success = true,
                CopiedNode = copiedNode is null ? null : ToMessage(copiedNode)
            };
        }
        catch (DotNetCloudException ex)
        {
            return new CopyNodeResponse { Success = false, ErrorMessage = ex.Message };
        }
    }

    /// <inheritdoc />
    public override async Task<DeleteNodeResponse> DeleteNode(
        DeleteNodeRequest request, ServerCallContext context)
    {
        if (!Guid.TryParse(request.NodeId, out var nodeId) ||
            !Guid.TryParse(request.UserId, out var userId))
        {
            return new DeleteNodeResponse { Success = false, ErrorMessage = "Invalid ID format." };
        }

        if (!ValidateAuthenticatedCaller(userId, context, out var callerError))
        {
            return new DeleteNodeResponse { Success = false, ErrorMessage = callerError };
        }

        if (_fileService is null)
        {
            return new DeleteNodeResponse { Success = false, ErrorMessage = "Delete is unavailable." };
        }

        try
        {
            // Delegate to the real service: it clears the parent, cascades to a folder's
            // descendants, removes shares, stamps the sync sequence and updates default-content
            // tracking. The old inline soft-delete skipped all of that.
            var caller = new CallerContext(userId, [], CallerType.User);
            await _fileService.DeleteAsync(nodeId, caller, context.CancellationToken);
        }
        catch (NotFoundException)
        {
            return new DeleteNodeResponse
            {
                Success = false,
                Found = false,
                ErrorMessage = "Node not found.",
            };
        }
        catch (DotNetCloudException ex)
        {
            return new DeleteNodeResponse { Success = false, ErrorMessage = ex.Message };
        }

        await _auditLogger.LogAsync(new AuditEntry
        {
            Caller = new CallerContext(userId, Array.Empty<string>(), CallerType.User),
            ModuleId = "dotnetcloud.files",
            Action = AuditAction.Delete,
            EntityType = "FileNode",
            EntityId = nodeId,
            Description = $"delete-node:{nodeId}",
        }, context.CancellationToken);

        _logger.LogInformation("Node {NodeId} moved to trash by user {UserId}", nodeId, userId);

        return new DeleteNodeResponse { Success = true };
    }

    /// <inheritdoc />
    public override async Task<ListTrashResponse> ListTrash(
        ListTrashRequest request, ServerCallContext context)
    {
        var response = new ListTrashResponse();

        if (!Guid.TryParse(request.UserId, out var userId))
        {
            return response;
        }

        if (!ValidateAuthenticatedCaller(userId, context, out _))
        {
            return response;
        }

        var trashedNodes = await _db.FileNodes
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(n => n.OwnerId == userId && n.IsDeleted)
            .OrderByDescending(n => n.DeletedAt)
            .ToListAsync(context.CancellationToken);

        response.Nodes.AddRange(trashedNodes.Select(ToMessage));
        return response;
    }

    /// <inheritdoc />
    public override async Task<RestoreNodeResponse> RestoreNode(
        RestoreNodeRequest request, ServerCallContext context)
    {
        if (!Guid.TryParse(request.NodeId, out var nodeId) ||
            !Guid.TryParse(request.UserId, out var userId))
        {
            return new RestoreNodeResponse { Success = false, ErrorMessage = "Invalid node/user ID." };
        }

        if (!ValidateAuthenticatedCaller(userId, context, out var callerError))
        {
            return new RestoreNodeResponse { Success = false, ErrorMessage = callerError };
        }

        var node = await _db.FileNodes
            .IgnoreQueryFilters()
            .FirstOrDefaultAsync(n => n.Id == nodeId && n.OwnerId == userId && n.IsDeleted, context.CancellationToken);

        if (node is null)
        {
            return new RestoreNodeResponse { Success = false, ErrorMessage = "Trashed node not found." };
        }

        node.IsDeleted = false;
        node.DeletedAt = null;
        node.DeletedByUserId = null;
        node.ParentId = node.OriginalParentId;
        node.OriginalParentId = null;
        node.UpdatedAt = DateTime.UtcNow;

        await _db.SaveChangesAsync(context.CancellationToken);

        _logger.LogInformation("Node {NodeId} restored from trash", nodeId);

        return new RestoreNodeResponse { Success = true };
    }

    /// <inheritdoc />
    public override async Task<PurgeNodeResponse> PurgeNode(
        PurgeNodeRequest request, ServerCallContext context)
    {
        if (!Guid.TryParse(request.NodeId, out var nodeId) ||
            !Guid.TryParse(request.UserId, out var userId))
        {
            return new PurgeNodeResponse { Success = false, ErrorMessage = "Invalid node/user ID." };
        }

        if (!ValidateAuthenticatedCaller(userId, context, out var callerError))
        {
            return new PurgeNodeResponse { Success = false, ErrorMessage = callerError };
        }

        var node = await _db.FileNodes
            .IgnoreQueryFilters()
            .FirstOrDefaultAsync(n => n.Id == nodeId && n.OwnerId == userId && n.IsDeleted, context.CancellationToken);

        if (node is null)
        {
            return new PurgeNodeResponse { Success = false, ErrorMessage = "Trashed node not found." };
        }

        // Delegating to TrashService is what releases the chunk reference counts, the reserved quota
        // and whole-file blobs. Removing the row directly left ReferenceCount above zero, so the
        // bytes could never be collected.
        if (_trashService is not null)
        {
            await _trashService.PermanentDeleteAsync(
                nodeId, new CallerContext(userId, [], CallerType.User), context.CancellationToken);
        }
        else
        {
            _db.FileNodes.Remove(node);
            await _db.SaveChangesAsync(context.CancellationToken);
        }

        _logger.LogInformation("Node {NodeId} permanently deleted", nodeId);

        return new PurgeNodeResponse { Success = true };
    }

    /// <inheritdoc />
    public override async Task<EmptyTrashResponse> EmptyTrash(
        EmptyTrashRequest request, ServerCallContext context)
    {
        if (!Guid.TryParse(request.UserId, out var userId))
        {
            return new EmptyTrashResponse { Success = false };
        }

        if (!ValidateAuthenticatedCaller(userId, context, out _))
        {
            return new EmptyTrashResponse { Success = false };
        }

        var trashedNodes = await _db.FileNodes
            .IgnoreQueryFilters()
            .Where(n => n.OwnerId == userId && n.IsDeleted)
            .ToListAsync(context.CancellationToken);

        if (_trashService is not null)
        {
            // Same reason as PurgeNode: the service releases chunk refcounts, quota and blobs.
            await _trashService.EmptyTrashAsync(
                new CallerContext(userId, [], CallerType.User), context.CancellationToken);
        }
        else
        {
            _db.FileNodes.RemoveRange(trashedNodes);
            await _db.SaveChangesAsync(context.CancellationToken);
        }

        _logger.LogInformation("Trash emptied for user: {Count} items purged", trashedNodes.Count);

        return new EmptyTrashResponse { Success = true, PurgedCount = trashedNodes.Count };
    }

    /// <inheritdoc />
    public override async Task<InitiateUploadResponse> InitiateUpload(
        InitiateUploadRequest request, ServerCallContext context)
    {
        if (string.IsNullOrWhiteSpace(request.FileName))
        {
            return new InitiateUploadResponse { Success = false, ErrorMessage = "File name is required." };
        }

        if (!Guid.TryParse(request.UserId, out var userId))
        {
            return new InitiateUploadResponse { Success = false, ErrorMessage = "Invalid user ID." };
        }

        if (!ValidateAuthenticatedCaller(userId, context, out var callerError))
        {
            return new InitiateUploadResponse { Success = false, ErrorMessage = callerError };
        }

        // The gRPC path is used by Email attachments, media import and third-party modules, so it
        // must apply the same gates as the REST upload: no separators in the name, a real size
        // ceiling, a consistent manifest, and reserved quota.
        var fileNameError = ValidateUploadFileName(request.FileName);
        if (fileNameError is not null)
        {
            return new InitiateUploadResponse { Success = false, ErrorMessage = fileNameError };
        }

        try
        {
            FileService.ValidateFilenameCompatibility(request.FileName, _fileSystemOptions);
        }
        catch (DotNetCloudException ex)
        {
            return new InitiateUploadResponse { Success = false, ErrorMessage = ex.Message };
        }

        if (request.TotalSize > _maxFileSizeBytes)
        {
            return new InitiateUploadResponse
            {
                Success = false,
                ErrorMessage = $"File size {request.TotalSize:N0} bytes exceeds the maximum allowed size of {_maxFileSizeBytes:N0} bytes."
            };
        }

        if (request.ChunkHashes.Count == 0 && request.TotalSize > 0)
        {
            return new InitiateUploadResponse { Success = false, ErrorMessage = "At least one chunk hash is required." };
        }

        if (request.ChunkSizes.Count > 0)
        {
            if (request.ChunkSizes.Count != request.ChunkHashes.Count)
            {
                return new InitiateUploadResponse
                {
                    Success = false,
                    ErrorMessage = $"ChunkSizes ({request.ChunkSizes.Count}) must match ChunkHashes ({request.ChunkHashes.Count})."
                };
            }

            var declaredTotal = request.ChunkSizes.Sum(size => (long)size);
            if (declaredTotal != request.TotalSize)
            {
                return new InitiateUploadResponse
                {
                    Success = false,
                    ErrorMessage = $"Declared chunk sizes sum to {declaredTotal:N0} bytes but TotalSize is {request.TotalSize:N0} bytes."
                };
            }
        }

        var reservedQuota = false;
        if (_quotaService is not null && request.TotalSize > 0)
        {
            // The REST path creates the quota row first; a module user may never have had one.
            await _quotaService.GetOrCreateQuotaAsync(userId, UserCaller(userId), context.CancellationToken);
            reservedQuota = await _quotaService.TryReserveQuotaAsync(userId, request.TotalSize, context.CancellationToken);
            if (!reservedQuota)
            {
                return new InitiateUploadResponse { Success = false, ErrorMessage = "Insufficient storage quota for this upload." };
            }
        }

        // Check which chunks already exist (deduplication)
        var existingHashes = await _db.FileChunks
            .AsNoTracking()
            .Where(c => request.ChunkHashes.Contains(c.ChunkHash))
            .Select(c => c.ChunkHash)
            .ToListAsync(context.CancellationToken);

        var missingHashes = request.ChunkHashes
            .Except(existingHashes)
            .ToList();

        Guid? parentId = string.IsNullOrEmpty(request.ParentId)
            ? null
            : Guid.TryParse(request.ParentId, out var pid) ? pid : (Guid?)null;

        if (parentId.HasValue)
        {
            var parentExists = await _db.FileNodes
                .AsNoTracking()
                .AnyAsync(n => n.Id == parentId.Value
                               && n.OwnerId == userId
                               && n.NodeType == FileNodeType.Folder
                               && !n.IsDeleted,
                    context.CancellationToken);

            if (!parentExists)
            {
                return new InitiateUploadResponse { Success = false, ErrorMessage = "Target parent folder not found." };
            }
        }

        var session = new ChunkedUploadSession
        {
            FileName = request.FileName,
            TargetParentId = parentId,
            TotalSize = request.TotalSize,
            // gRPC strings default to "", not null — a desktop upload for an extension the
            // client does not map arrives as "". Fall back to the shared extension guesser so
            // the node is never stored with an empty MIME type.
            MimeType = string.IsNullOrWhiteSpace(request.MimeType)
                ? MimeTypeGuesser.FromFileName(request.FileName)
                : request.MimeType,
            TotalChunks = request.ChunkHashes.Count,
            ReceivedChunks = existingHashes.Count,
            ChunkManifest = System.Text.Json.JsonSerializer.Serialize(request.ChunkHashes.ToList()),
            ChunkSizesManifest = request.ChunkSizes.Count > 0
                ? System.Text.Json.JsonSerializer.Serialize(request.ChunkSizes.ToList())
                : null,
            PosixMode = request.HasPosixMode ? request.PosixMode : null,
            PosixOwnerHint = string.IsNullOrEmpty(request.PosixOwnerHint) ? null : request.PosixOwnerHint,
            UserId = userId
        };

        try
        {
            _db.UploadSessions.Add(session);
            await _db.SaveChangesAsync(context.CancellationToken);
        }
        catch
        {
            if (reservedQuota && _quotaService is not null)
            {
                await _quotaService.AdjustUsedBytesAsync(userId, -request.TotalSize, context.CancellationToken);
            }

            throw;
        }

        _logger.LogInformation(
            "Upload session {SessionId} initiated for '{FileName}' ({TotalChunks} chunks, {Existing} existing)",
            session.Id, LogSanitizer.Sanitize(request.FileName), request.ChunkHashes.Count, existingHashes.Count);

        var response = new InitiateUploadResponse
        {
            Success = true,
            SessionId = session.Id.ToString()
        };
        response.ExistingChunks.AddRange(existingHashes);
        response.MissingChunks.AddRange(missingHashes);

        return response;
    }

    /// <inheritdoc />
    public override async Task<UploadChunkResponse> UploadChunk(
        UploadChunkRequest request, ServerCallContext context)
    {
        if (string.IsNullOrWhiteSpace(request.ChunkHash) || request.ChunkData.IsEmpty)
        {
            return new UploadChunkResponse { Success = false, ErrorMessage = "Chunk hash and data are required." };
        }

        if (!Guid.TryParse(request.SessionId, out var sessionId))
        {
            return new UploadChunkResponse { Success = false, ErrorMessage = "Invalid upload session ID." };
        }

        var session = await _db.UploadSessions
            .FirstOrDefaultAsync(s => s.Id == sessionId, context.CancellationToken);

        if (session is null)
        {
            return new UploadChunkResponse { Success = false, ErrorMessage = "Upload session not found." };
        }

        if (!ValidateAuthenticatedCaller(session.UserId, context, out var callerError))
        {
            return new UploadChunkResponse { Success = false, ErrorMessage = callerError };
        }

        if (session.Status != UploadSessionStatus.InProgress || session.ExpiresAt <= DateTime.UtcNow)
        {
            return new UploadChunkResponse { Success = false, ErrorMessage = "Upload session is not active." };
        }

        if (request.ChunkData.Length > _maxChunkSizeBytes)
        {
            return new UploadChunkResponse
            {
                Success = false,
                ErrorMessage = $"Chunk of {request.ChunkData.Length:N0} bytes exceeds the maximum chunk size of {_maxChunkSizeBytes:N0} bytes."
            };
        }

        if (request.ChunkData.Length > session.TotalSize)
        {
            return new UploadChunkResponse { Success = false, ErrorMessage = "Chunk is larger than the declared file size for this session." };
        }

        var manifest = System.Text.Json.JsonSerializer.Deserialize<List<string>>(session.ChunkManifest) ?? [];
        if (!manifest.Contains(request.ChunkHash, StringComparer.OrdinalIgnoreCase))
        {
            return new UploadChunkResponse { Success = false, ErrorMessage = "Chunk hash is not part of the upload manifest." };
        }

        var computedChunkHash = Convert.ToHexStringLower(
            System.Security.Cryptography.SHA256.HashData(request.ChunkData.Span));

        if (!string.Equals(computedChunkHash, request.ChunkHash, StringComparison.OrdinalIgnoreCase))
        {
            return new UploadChunkResponse { Success = false, ErrorMessage = "Chunk data does not match declared hash." };
        }

        // Check if chunk already exists (deduplication)
        var existingChunk = await _db.FileChunks
            .FirstOrDefaultAsync(c => c.ChunkHash == request.ChunkHash, context.CancellationToken);

        if (existingChunk is not null)
        {
            // Ghost chunk: DB record exists but blob is missing on disk. Re-write it.
            if (!await _storageEngine.ExistsAsync(existingChunk.StoragePath, context.CancellationToken))
            {
                _logger.LogWarning("Re-writing ghost chunk blob for hash {ChunkHash}", request.ChunkHash[..12]);
                await _storageEngine.WriteChunkAsync(existingChunk.StoragePath, request.ChunkData.ToByteArray(), context.CancellationToken);
            }

            // Reference counts are raised once, at completion (same as the REST path). Counting
            // here leaked a reference for every abandoned session, which the orphan GC
            // (ReferenceCount <= 0) could then never reclaim.
        }
        else
        {
            // Store chunk to disk (content-addressable path)
            var storagePath = $"chunks/{request.ChunkHash[..2]}/{request.ChunkHash[2..4]}/{request.ChunkHash}";

            await _storageEngine.WriteChunkAsync(storagePath, request.ChunkData.ToByteArray(), context.CancellationToken);

            var chunk = new FileChunk
            {
                ChunkHash = request.ChunkHash,
                Size = request.ChunkData.Length,
                StoragePath = storagePath
            };
            _db.FileChunks.Add(chunk);
        }

        session.ReceivedChunks++;
        session.UpdatedAt = DateTime.UtcNow;

        await _db.SaveChangesAsync(context.CancellationToken);

        return new UploadChunkResponse { Success = true };
    }

    /// <inheritdoc />
    public override async Task<CompleteUploadResponse> CompleteUpload(
        CompleteUploadRequest request, ServerCallContext context)
    {
        if (!Guid.TryParse(request.SessionId, out var sessionId) ||
            !Guid.TryParse(request.UserId, out var userId))
        {
            return new CompleteUploadResponse { Success = false, ErrorMessage = "Invalid ID format." };
        }

        if (!ValidateAuthenticatedCaller(userId, context, out var callerError))
        {
            return new CompleteUploadResponse { Success = false, ErrorMessage = callerError };
        }

        var session = await _db.UploadSessions.FindAsync([sessionId], context.CancellationToken);
        if (session is null)
        {
            return new CompleteUploadResponse { Success = false, ErrorMessage = "Upload session not found." };
        }

        if (session.UserId != userId)
        {
            return new CompleteUploadResponse { Success = false, ErrorMessage = "Upload session does not belong to this user." };
        }

        // Compute overall content hash from chunk manifest
        var chunkHashes = System.Text.Json.JsonSerializer.Deserialize<List<string>>(session.ChunkManifest) ?? [];
        var combinedHash = ComputeManifestHash(chunkHashes);

        // Build the file storage path
        var storagePath = $"files/{combinedHash[..2]}/{combinedHash[2..4]}/{combinedHash}";

        // Determine parent path
        string materializedPath;
        int depth;

        if (session.TargetParentId.HasValue)
        {
            var parent = await _db.FileNodes
                .AsNoTracking()
                .FirstOrDefaultAsync(n => n.Id == session.TargetParentId.Value && n.OwnerId == userId && !n.IsDeleted, context.CancellationToken);

            if (parent is null)
            {
                return new CompleteUploadResponse { Success = false, ErrorMessage = "Target parent folder not found." };
            }

            materializedPath = parent.MaterializedPath;
            depth = parent.Depth + 1;
        }
        else
        {
            materializedPath = string.Empty;
            depth = 0;
        }

        // ── Check for existing file with same name+parent → version bump ──
        // The gRPC InitiateUploadRequest proto does not include TargetFileNodeId,
        // so every upload appears as a new-file creation. Detect existing files by
        // name collision so updates don't violate the unique index or create orphans.
        FileNode? existingNode = null;
        if (session.TargetParentId.HasValue)
        {
            existingNode = await _db.FileNodes
                .Where(n => n.ParentId == session.TargetParentId.Value
                    && n.Name == session.FileName
                    && n.NodeType == FileNodeType.File
                    && n.OwnerId == userId)
                .FirstOrDefaultAsync(context.CancellationToken);
        }
        else
        {
            existingNode = await _db.FileNodes
                .Where(n => n.OwnerId == userId
                    && n.ParentId == null
                    && n.Name == session.FileName
                    && n.NodeType == FileNodeType.File)
                .FirstOrDefaultAsync(context.CancellationToken);
        }

        FileNode fileNode;
        int newVersionNumber;
        long quotaDelta;

        if (existingNode is not null)
        {
            // A same-name upload would replace the user's default-content copy — an edit of a
            // read-only file. Copy it first.
            if (existingNode.IsReadOnly)
            {
                return new CompleteUploadResponse
                {
                    Success = false,
                    ErrorMessage = "FILE_READ_ONLY: Default content is read-only. Copy it before uploading changes."
                };
            }

            // ── Update existing node (version bump) ──
            quotaDelta = session.TotalSize - existingNode.Size;
            existingNode.Size = session.TotalSize;
            existingNode.ContentHash = combinedHash;
            existingNode.StoragePath = storagePath;
            existingNode.CurrentVersion++;
            existingNode.UpdatedAt = DateTime.UtcNow;
            newVersionNumber = existingNode.CurrentVersion;
            fileNode = existingNode;
        }
        else
        {
            // ── Create new file node ──
            fileNode = new FileNode
            {
                Name = session.FileName,
                NodeType = FileNodeType.File,
                MimeType = session.MimeType,
                Size = session.TotalSize,
                ParentId = session.TargetParentId,
                OwnerId = userId,
                ContentHash = combinedHash,
                StoragePath = storagePath,
                CurrentVersion = 1,
                Depth = depth
            };
            fileNode.MaterializedPath = string.IsNullOrEmpty(materializedPath)
                ? $"/{fileNode.Id}"
                : $"{materializedPath}/{fileNode.Id}";
            _db.FileNodes.Add(fileNode);
            newVersionNumber = 1;
            quotaDelta = session.TotalSize;
        }

        // Create a FileVersion record
        var version = new FileVersion
        {
            FileNodeId = fileNode.Id,
            VersionNumber = newVersionNumber,
            Size = session.TotalSize,
            ContentHash = combinedHash,
            StoragePath = storagePath,
            MimeType = session.MimeType,
            CreatedByUserId = userId
        };
        _db.FileVersions.Add(version);

        // Every chunk named by the manifest must be present. Silently skipping a missing one wrote a
        // version whose recorded size and hash did not match its bytes, and the truncated file
        // downloaded with HTTP 200.
        var manifestChunks = await _db.FileChunks
            .Where(c => chunkHashes.Contains(c.ChunkHash))
            .ToDictionaryAsync(c => c.ChunkHash, context.CancellationToken);

        var missingChunks = chunkHashes.Where(h => !manifestChunks.ContainsKey(h)).ToList();
        if (missingChunks.Count > 0)
        {
            return new CompleteUploadResponse
            {
                Success = false,
                ErrorMessage = $"Missing {missingChunks.Count} chunk(s). Upload them before completing."
            };
        }

        var actualSize = chunkHashes.Sum(h => manifestChunks[h].Size);
        if (actualSize != session.TotalSize)
        {
            return new CompleteUploadResponse
            {
                Success = false,
                ErrorMessage = $"The uploaded chunks total {actualSize:N0} bytes but the session declared {session.TotalSize:N0} bytes."
            };
        }

        for (var i = 0; i < chunkHashes.Count; i++)
        {
            _db.FileVersionChunks.Add(new FileVersionChunk
            {
                FileVersionId = version.Id,
                FileChunkId = manifestChunks[chunkHashes[i]].Id,
                SequenceIndex = i
            });
        }

        // Mark session complete
        session.Status = UploadSessionStatus.Completed;
        session.UpdatedAt = DateTime.UtcNow;

        // Sync clients read only rows with a SyncSequence. Without this, files created through
        // Email, media import or a module upload were invisible to desktop and Android sync.
        await SyncCursorHelper.AssignNextSequenceAsync(_db, fileNode, userId, null, context.CancellationToken);

        await _db.SaveChangesAsync(context.CancellationToken);

        // Quota was reserved at initiate time; release the difference. For a new file the delta is
        // zero; for a version update it releases the old size. A manual UsedBytes += lost updates
        // under concurrent uploads and never reserved anything.
        var finalQuotaAdjustment = quotaDelta - session.TotalSize;
        if (_quotaService is not null && finalQuotaAdjustment != 0)
        {
            await _quotaService.AdjustUsedBytesAsync(userId, finalQuotaAdjustment, context.CancellationToken);
        }

        await ChunkReferenceHelper.IncrementBatchAsync(
            _db,
            chunkHashes.Select(h => manifestChunks[h].Id).ToList(),
            context.CancellationToken);

        // Apply the version retention policy right after the new version is written.
        var retentionOptions = await _versioningSettings.GetAsync(context.CancellationToken);
        var retention = await VersionRetentionEnforcer.ApplyAsync(_db, fileNode.Id, retentionOptions, context.CancellationToken);
        if (retention.PrunedCount > 0)
        {
            await _db.SaveChangesAsync(context.CancellationToken);
        }

        // Reap the blobs of any pruned whole-file versions that nothing else references.
        foreach (var prunedPath in retention.PrunedWholeFilePaths)
            await WholeFileBlobCleanup.DeleteIfUnreferencedAsync(_db, _storageEngine, prunedPath, context.CancellationToken);

        // Immutable media (photos/music/video) is stored as a single whole-file blob instead of
        // chunks, so reads can serve the blob directly. Conversion is idempotent and safe.
        if (_wholeFileStorage is not null)
        {
            await _wholeFileStorage.ConvertVersionToWholeFileAsync(version.Id, context.CancellationToken);
        }

        _logger.LogInformation(
            "Upload completed: {FileName} ({Size} bytes) -> node {NodeId}",
            LogSanitizer.Sanitize(session.FileName), session.TotalSize, fileNode.Id);

        // Publish event so thumbnail generation and other handlers can react
        var caller = new DotNetCloud.Core.Authorization.CallerContext(
            userId, [], DotNetCloud.Core.Authorization.CallerType.User);
        await _eventBus.PublishAsync(new FileUploadedEvent
        {
            EventId = Guid.CreateVersion7(),
            CreatedAt = DateTime.UtcNow,
            FileNodeId = fileNode.Id,
            FileName = session.FileName,
            Size = session.TotalSize,
            MimeType = session.MimeType,
            ParentId = session.TargetParentId,
            UploadedByUserId = userId,
            StoragePath = storagePath
        }, caller, context.CancellationToken);

        return new CompleteUploadResponse { Success = true, Node = ToMessage(fileNode) };
    }

    /// <inheritdoc />
    /// <remarks>
    /// Content comes from <see cref="IDownloadService"/>, which knows whether the file is stored as
    /// chunks or as one whole blob and enforces the caller's read permission. Streaming the resolved
    /// version keeps versioning, whole-file storage and mounted media consistent with the REST download.
    /// </remarks>
    public override async Task DownloadFile(
        DownloadFileRequest request,
        IServerStreamWriter<DownloadFileResponse> responseStream,
        ServerCallContext context)
    {
        if (!Guid.TryParse(request.NodeId, out var nodeId) ||
            !Guid.TryParse(request.UserId, out var userId))
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "Invalid node or user id."));
        }

        if (!ValidateAuthenticatedCaller(userId, context, out var callerError))
        {
            throw new RpcException(new Status(StatusCode.PermissionDenied, callerError));
        }

        if (request.VersionNumber > 0)
        {
            // Only current content is exposed here; answering with the latest version for a historic
            // version number would mislabel which bytes the caller received.
            throw new RpcException(new Status(
                StatusCode.InvalidArgument,
                "Only the current version can be streamed; send version_number = 0."));
        }

        if (_downloadService is null)
        {
            throw new RpcException(new Status(
                StatusCode.Internal,
                "The download service is not available in this host."));
        }

        var caller = new CallerContext(userId, Array.Empty<string>(), CallerType.User);

        Stream content;
        try
        {
            content = await _downloadService.DownloadCurrentAsync(nodeId, caller, context.CancellationToken);
        }
        catch (DotNetCloud.Core.Errors.NotFoundException ex)
        {
            throw new RpcException(new Status(StatusCode.NotFound, ex.Message));
        }
        catch (DotNetCloud.Core.Errors.ForbiddenException ex)
        {
            throw new RpcException(new Status(StatusCode.PermissionDenied, ex.Message));
        }
        catch (Core.Errors.InvalidOperationException ex)
        {
            throw new RpcException(new Status(StatusCode.FailedPrecondition, ex.Message));
        }

        const int bufferSize = 64 * 1024;
        var buffer = new byte[bufferSize];

        await using (content)
        {
            int read;
            while ((read = await content.ReadAsync(buffer, context.CancellationToken)) > 0)
            {
                await responseStream.WriteAsync(
                    new DownloadFileResponse { ChunkData = Google.Protobuf.ByteString.CopyFrom(buffer, 0, read) },
                    context.CancellationToken);
            }
        }
    }

    /// <inheritdoc />
    public override async Task<ListVersionsResponse> ListVersions(
        ListVersionsRequest request, ServerCallContext context)
    {
        var response = new ListVersionsResponse();

        if (!Guid.TryParse(request.NodeId, out var nodeId) ||
            !Guid.TryParse(request.UserId, out var userId))
        {
            return response;
        }

        if (!ValidateAuthenticatedCaller(userId, context, out _))
        {
            return response;
        }

        var hasNodeAccess = await _db.FileNodes
            .AsNoTracking()
            .AnyAsync(n => n.Id == nodeId && n.OwnerId == userId && !n.IsDeleted, context.CancellationToken);

        if (!hasNodeAccess)
            return response;

        var versions = await _db.FileVersions
            .AsNoTracking()
            .Where(v => v.FileNodeId == nodeId)
            .OrderByDescending(v => v.VersionNumber)
            .ToListAsync(context.CancellationToken);

        response.Versions.AddRange(versions.Select(ToVersionMessage));
        return response;
    }

    /// <inheritdoc />
    public override async Task<RestoreVersionResponse> RestoreVersion(
        RestoreVersionRequest request, ServerCallContext context)
    {
        if (!Guid.TryParse(request.NodeId, out var nodeId) ||
            !Guid.TryParse(request.UserId, out var userId))
        {
            return new RestoreVersionResponse { Success = false, ErrorMessage = "Invalid ID format." };
        }

        if (!ValidateAuthenticatedCaller(userId, context, out var callerError))
        {
            return new RestoreVersionResponse { Success = false, ErrorMessage = callerError };
        }

        var version = await _db.FileVersions
            .AsNoTracking()
            .FirstOrDefaultAsync(v => v.FileNodeId == nodeId && v.VersionNumber == request.VersionNumber,
                context.CancellationToken);

        if (version is null)
        {
            return new RestoreVersionResponse { Success = false, ErrorMessage = "Version not found." };
        }

        var node = await _db.FileNodes.FindAsync([nodeId], context.CancellationToken);
        if (node is null || node.OwnerId != userId || node.IsDeleted)
        {
            return new RestoreVersionResponse { Success = false, ErrorMessage = "File not found or access denied." };
        }

        if (node.IsReadOnly)
        {
            return new RestoreVersionResponse
            {
                Success = false,
                ErrorMessage = "FILE_READ_ONLY: Default content keeps no version history and cannot be restored."
            };
        }

        // Create a new version from the old one
        var maxVersion = await _db.FileVersions
            .Where(v => v.FileNodeId == nodeId)
            .MaxAsync(v => v.VersionNumber, context.CancellationToken);

        var restoredVersion = new FileVersion
        {
            FileNodeId = nodeId,
            VersionNumber = maxVersion + 1,
            Size = version.Size,
            ContentHash = version.ContentHash,
            StoragePath = version.StoragePath,
            MimeType = version.MimeType,
            CreatedByUserId = userId,
            Label = $"Restored from v{version.VersionNumber}",
            IsChunked = version.IsChunked
        };
        _db.FileVersions.Add(restoredVersion);

        // Copy chunk mappings for chunked versions; whole-file versions share the blob directly.
        if (version.IsChunked)
        {
            var sourceChunks = await _db.FileVersionChunks
                .AsNoTracking()
                .Where(vc => vc.FileVersionId == version.Id)
                .ToListAsync(context.CancellationToken);

            foreach (var sc in sourceChunks)
            {
                _db.FileVersionChunks.Add(new FileVersionChunk
                {
                    FileVersionId = restoredVersion.Id,
                    FileChunkId = sc.FileChunkId,
                    SequenceIndex = sc.SequenceIndex
                });

                await ChunkReferenceHelper.IncrementAsync(_db, sc.FileChunkId, context.CancellationToken);
            }
        }

        // Update node to point to restored content
        node.ContentHash = version.ContentHash;
        node.StoragePath = version.StoragePath;
        node.Size = version.Size;
        node.CurrentVersion = restoredVersion.VersionNumber;
        node.UpdatedAt = DateTime.UtcNow;

        await _db.SaveChangesAsync(context.CancellationToken);

        // A restore records a new version, so the retention policy applies here too.
        var restoreRetentionOptions = await _versioningSettings.GetAsync(context.CancellationToken);
        var restoreRetention = await VersionRetentionEnforcer.ApplyAsync(_db, nodeId, restoreRetentionOptions, context.CancellationToken);
        if (restoreRetention.PrunedCount > 0)
        {
            await _db.SaveChangesAsync(context.CancellationToken);
        }

        // Reap the blobs of any pruned whole-file versions that nothing else references.
        foreach (var prunedPath in restoreRetention.PrunedWholeFilePaths)
            await WholeFileBlobCleanup.DeleteIfUnreferencedAsync(_db, _storageEngine, prunedPath, context.CancellationToken);

        _logger.LogInformation("File {NodeId} restored to version {Version}", nodeId, request.VersionNumber);

        return new RestoreVersionResponse { Success = true };
    }

    /// <inheritdoc />
    public override async Task<CreateShareResponse> CreateShare(
        CreateShareRequest request, ServerCallContext context)
    {
        if (!Guid.TryParse(request.NodeId, out var nodeId) ||
            !Guid.TryParse(request.UserId, out var userId))
        {
            return new CreateShareResponse { Success = false, ErrorMessage = "Invalid ID format." };
        }

        if (!ValidateAuthenticatedCaller(userId, context, out var callerError))
        {
            return new CreateShareResponse { Success = false, ErrorMessage = callerError };
        }

        if (!Enum.TryParse<ShareType>(request.ShareType, true, out var shareType))
        {
            return new CreateShareResponse { Success = false, ErrorMessage = "Invalid share type." };
        }

        if (!Enum.TryParse<SharePermission>(request.Permission, true, out var permission))
        {
            permission = SharePermission.Read;
        }

        var node = await _db.FileNodes
            .AsNoTracking()
            .FirstOrDefaultAsync(n => n.Id == nodeId && n.OwnerId == userId && !n.IsDeleted, context.CancellationToken);

        if (node is null)
        {
            return new CreateShareResponse { Success = false, ErrorMessage = "Node not found." };
        }

        var share = new Models.FileShare
        {
            FileNodeId = nodeId,
            ShareType = shareType,
            Permission = permission,
            CreatedByUserId = userId,
            Note = request.Note
        };

        // Parse target IDs based on share type
        if (shareType == ShareType.User && Guid.TryParse(request.SharedWithId, out var targetUserId))
        {
            share.SharedWithUserId = targetUserId;
        }
        else if (shareType == ShareType.Team && Guid.TryParse(request.SharedWithId, out var targetTeamId))
        {
            share.SharedWithTeamId = targetTeamId;
        }
        else if (shareType == ShareType.Group && Guid.TryParse(request.SharedWithId, out var targetGroupId))
        {
            share.SharedWithGroupId = targetGroupId;
        }
        else if (shareType == ShareType.PublicLink)
        {
            share.LinkToken = GenerateLinkToken();

            if (!string.IsNullOrWhiteSpace(request.LinkPassword))
            {
                share.LinkPasswordHash = HashPassword(request.LinkPassword);
            }

            if (request.MaxDownloads > 0)
            {
                share.MaxDownloads = request.MaxDownloads;
            }
        }

        if (!string.IsNullOrWhiteSpace(request.ExpiresAt) &&
            DateTime.TryParse(request.ExpiresAt, out var expiresAt))
        {
            share.ExpiresAt = expiresAt.ToUniversalTime();
        }

        _db.FileShares.Add(share);
        await _db.SaveChangesAsync(context.CancellationToken);

        await _auditLogger.LogAsync(new AuditEntry
        {
            Caller = new CallerContext(userId, Array.Empty<string>(), CallerType.User),
            ModuleId = "dotnetcloud.files",
            Action = AuditAction.Share,
            EntityType = "FileShare",
            EntityId = share.Id,
            Description = $"create-share:{nodeId}:{shareType}:{permission}",
        }, context.CancellationToken);

        _logger.LogInformation("Share {ShareId} created for node {NodeId} by user {UserId}", share.Id, nodeId, userId);

        return new CreateShareResponse { Success = true, Share = ToShareMessage(share) };
    }

    /// <inheritdoc />
    public override async Task<ListSharesResponse> ListShares(
        ListSharesRequest request, ServerCallContext context)
    {
        var response = new ListSharesResponse();

        if (!Guid.TryParse(request.NodeId, out var nodeId) ||
            !Guid.TryParse(request.UserId, out var userId))
        {
            return response;
        }

        if (!ValidateAuthenticatedCaller(userId, context, out _))
        {
            return response;
        }

        var hasNodeAccess = await _db.FileNodes
            .AsNoTracking()
            .AnyAsync(n => n.Id == nodeId && n.OwnerId == userId && !n.IsDeleted, context.CancellationToken);

        if (!hasNodeAccess)
            return response;

        var shares = await _db.FileShares
            .AsNoTracking()
            .Where(s => s.FileNodeId == nodeId)
            .OrderByDescending(s => s.CreatedAt)
            .ToListAsync(context.CancellationToken);

        response.Shares.AddRange(shares.Select(ToShareMessage));
        return response;
    }

    /// <inheritdoc />
    public override async Task<RevokeShareResponse> RevokeShare(
        RevokeShareRequest request, ServerCallContext context)
    {
        if (!Guid.TryParse(request.ShareId, out var shareId) ||
            !Guid.TryParse(request.UserId, out var userId))
        {
            return new RevokeShareResponse { Success = false, ErrorMessage = "Invalid share/user ID." };
        }

        if (!ValidateAuthenticatedCaller(userId, context, out var callerError))
        {
            return new RevokeShareResponse { Success = false, ErrorMessage = callerError };
        }

        var share = await _db.FileShares
            .FirstOrDefaultAsync(s => s.Id == shareId && s.CreatedByUserId == userId, context.CancellationToken);
        if (share is null)
        {
            return new RevokeShareResponse { Success = false, ErrorMessage = "Share not found." };
        }

        _db.FileShares.Remove(share);
        await _db.SaveChangesAsync(context.CancellationToken);

        await _auditLogger.LogAsync(new AuditEntry
        {
            Caller = new CallerContext(userId, Array.Empty<string>(), CallerType.User),
            ModuleId = "dotnetcloud.files",
            Action = AuditAction.Unshare,
            EntityType = "FileShare",
            EntityId = share.Id,
            Description = $"revoke-share:{share.FileNodeId}",
        }, context.CancellationToken);

        _logger.LogInformation("Share {ShareId} revoked", shareId);

        return new RevokeShareResponse { Success = true };
    }

    /// <inheritdoc />
    public override async Task<GetQuotaResponse> GetQuota(
        GetQuotaRequest request, ServerCallContext context)
    {
        if (!Guid.TryParse(request.UserId, out var userId))
        {
            return new GetQuotaResponse();
        }

        if (!ValidateAuthenticatedCaller(userId, context, out _))
        {
            return new GetQuotaResponse();
        }

        var quota = await _db.FileQuotas
            .AsNoTracking()
            .FirstOrDefaultAsync(q => q.UserId == userId, context.CancellationToken);

        if (quota is null)
        {
            // Return default unlimited quota
            return new GetQuotaResponse
            {
                MaxBytes = 0,
                UsedBytes = 0,
                RemainingBytes = long.MaxValue,
                UsagePercent = 0.0
            };
        }

        return new GetQuotaResponse
        {
            MaxBytes = quota.MaxBytes,
            UsedBytes = quota.UsedBytes,
            RemainingBytes = quota.RemainingBytes,
            UsagePercent = quota.UsagePercent
        };
    }

    /// <inheritdoc />
    public override async Task<ToggleFavoriteResponse> ToggleFavorite(
        ToggleFavoriteRequest request, ServerCallContext context)
    {
        if (!Guid.TryParse(request.NodeId, out var nodeId) ||
            !Guid.TryParse(request.UserId, out var userId))
        {
            return new ToggleFavoriteResponse { Success = false };
        }

        if (!ValidateAuthenticatedCaller(userId, context, out _))
        {
            return new ToggleFavoriteResponse { Success = false };
        }

        var node = await _db.FileNodes
            .FirstOrDefaultAsync(n => n.Id == nodeId && n.OwnerId == userId && !n.IsDeleted, context.CancellationToken);
        if (node is null)
        {
            return new ToggleFavoriteResponse { Success = false };
        }

        node.IsFavorite = !node.IsFavorite;
        node.UpdatedAt = DateTime.UtcNow;

        await _db.SaveChangesAsync(context.CancellationToken);

        return new ToggleFavoriteResponse { Success = true, IsFavorite = node.IsFavorite };
    }

    // --- Helper methods ---

    private static bool ValidateAuthenticatedCaller(Guid requestedUserId, ServerCallContext context, out string error)
    {
        var principal = context.GetHttpContext().User;
        if (principal.Identity?.IsAuthenticated != true)
        {
            error = "Authentication is required.";
            return false;
        }

        var claim = principal.FindFirstValue(ClaimTypes.NameIdentifier)
            ?? principal.FindFirstValue("sub");

        if (!Guid.TryParse(claim, out var authenticatedUserId))
        {
            error = "Authenticated user identifier is invalid.";
            return false;
        }

        if (authenticatedUserId != requestedUserId)
        {
            error = "Caller user ID does not match authenticated identity.";
            return false;
        }

        error = string.Empty;
        return true;
    }

    private static CallerContext UserCaller(Guid userId) =>
        new(userId, [], CallerType.User);

    private static string? ValidateUploadFileName(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name is "." or "..")
        {
            return "File name is required.";
        }

        if (name.IndexOfAny(['/', '\\', '\0']) >= 0)
        {
            return "File name must not contain path separators.";
        }

        return null;
    }

    private static FileNodeMessage ToMessage(DotNetCloud.Modules.Files.DTOs.FileNodeDto node)
    {
        var message = new FileNodeMessage
        {
            Id = node.Id.ToString(),
            Name = node.Name,
            NodeType = node.NodeType,
            MimeType = node.MimeType ?? string.Empty,
            Size = node.Size,
            ParentId = node.ParentId?.ToString() ?? string.Empty,
            OwnerId = node.OwnerId.ToString(),
            CurrentVersion = node.CurrentVersion,
            IsFavorite = node.IsFavorite,
            ContentHash = node.ContentHash ?? string.Empty,
            CreatedAt = node.CreatedAt.ToString("O"),
            UpdatedAt = node.UpdatedAt.ToString("O"),
            PosixOwnerHint = node.PosixOwnerHint ?? string.Empty,
            LinkTarget = node.LinkTarget ?? string.Empty,
            ModuleId = node.ModuleId ?? string.Empty,
            ExternalId = node.ExternalId ?? string.Empty,
            ChildCount = node.ChildCount
        };
        if (node.PosixMode.HasValue)
            message.PosixMode = node.PosixMode.Value;
        return message;
    }

    private static FileNodeMessage ToMessage(FileNode node)
    {
        var message = new FileNodeMessage
        {
            Id = node.Id.ToString(),
            Name = node.Name,
            NodeType = node.NodeType.ToString(),
            MimeType = node.MimeType ?? string.Empty,
            Size = node.Size,
            ParentId = node.ParentId?.ToString() ?? string.Empty,
            OwnerId = node.OwnerId.ToString(),
            CurrentVersion = node.CurrentVersion,
            IsFavorite = node.IsFavorite,
            ContentHash = node.ContentHash ?? string.Empty,
            CreatedAt = node.CreatedAt.ToString("O"),
            UpdatedAt = node.UpdatedAt.ToString("O"),
            PosixOwnerHint = node.PosixOwnerHint ?? string.Empty,
            LinkTarget = node.LinkTarget ?? string.Empty,
            ModuleId = node.ModuleId ?? string.Empty,
            ExternalId = node.ExternalId ?? string.Empty
        };
        if (node.PosixMode.HasValue)
            message.PosixMode = node.PosixMode.Value;
        return message;
    }

    private static MediaFolderMessage ToMediaFolderMessage(DotNetCloud.Modules.Files.DTOs.FileNodeDto node)
    {
        return new MediaFolderMessage
        {
            Id = node.Id.ToString(),
            Name = node.Name,
            NodeType = node.NodeType,
            ParentId = node.ParentId?.ToString() ?? string.Empty,
            IsVirtual = node.IsVirtual,
            VirtualSourceKind = node.VirtualSourceKind ?? string.Empty,
            VirtualSourceId = node.VirtualSourceId?.ToString() ?? string.Empty,
            VirtualRelativePath = node.VirtualRelativePath ?? string.Empty,
            IconName = node.IconName ?? string.Empty,
        };
    }

    private static FileVersionMessage ToVersionMessage(FileVersion version)
    {
        return new FileVersionMessage
        {
            Id = version.Id.ToString(),
            VersionNumber = version.VersionNumber,
            Size = version.Size,
            ContentHash = version.ContentHash,
            MimeType = version.MimeType ?? string.Empty,
            CreatedByUserId = version.CreatedByUserId.ToString(),
            CreatedAt = version.CreatedAt.ToString("O"),
            Label = version.Label ?? string.Empty
        };
    }

    private static FileShareMessage ToShareMessage(Models.FileShare share)
    {
        var sharedWithId = share.SharedWithUserId?.ToString()
            ?? share.SharedWithTeamId?.ToString()
            ?? share.SharedWithGroupId?.ToString()
            ?? string.Empty;

        return new FileShareMessage
        {
            Id = share.Id.ToString(),
            NodeId = share.FileNodeId.ToString(),
            ShareType = share.ShareType.ToString(),
            SharedWithId = sharedWithId,
            Permission = share.Permission.ToString(),
            LinkToken = share.LinkToken ?? string.Empty,
            ExpiresAt = share.ExpiresAt?.ToString("O") ?? string.Empty,
            DownloadCount = share.DownloadCount,
            MaxDownloads = share.MaxDownloads ?? 0,
            CreatedAt = share.CreatedAt.ToString("O"),
            Note = share.Note ?? string.Empty
        };
    }

    private static string GenerateLinkToken()
    {
        return Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32))
            .Replace("+", "-")
            .Replace("/", "_")
            .TrimEnd('=');
    }

    private static string HashPassword(string password)
    {
        var hash = System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(password));
        return Convert.ToHexStringLower(hash);
    }

    private static string ComputeManifestHash(List<string> chunkHashes)
    {
        var combined = string.Join(":", chunkHashes);
        var hash = System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(combined));
        return Convert.ToHexStringLower(hash);
    }

    /// <inheritdoc />
    public override async Task GetSearchableDocuments(
        GetSearchableDocumentsRequest request,
        IServerStreamWriter<SearchableDocument> responseStream,
        ServerCallContext context)
    {
        var nodes = await _db.FileNodes
            .Where(n => !n.IsDeleted)
            .OrderBy(n => n.Id)
            .ToListAsync(context.CancellationToken);

        foreach (var node in nodes)
        {
            var doc = MapToSearchableDocument(node);
            await responseStream.WriteAsync(doc, context.CancellationToken);
        }
    }

    /// <inheritdoc />
    public override async Task<SearchableDocumentResponse> GetSearchableDocument(
        GetSearchableDocumentRequest request, ServerCallContext context)
    {
        if (!Guid.TryParse(request.EntityId, out var entityId))
            return new SearchableDocumentResponse { Found = false };

        var node = await _db.FileNodes
            .FirstOrDefaultAsync(n => n.Id == entityId && !n.IsDeleted, context.CancellationToken);

        if (node is null)
            return new SearchableDocumentResponse { Found = false };

        return new SearchableDocumentResponse
        {
            Found = true,
            Document = MapToSearchableDocument(node)
        };
    }

    private static SearchableDocument MapToSearchableDocument(FileNode node)
    {
        var doc = new SearchableDocument
        {
            ModuleId = "files",
            EntityId = node.Id.ToString(),
            EntityType = node.NodeType.ToString(),
            Title = node.Name,
            Content = string.Empty,
            Summary = node.NodeType == FileNodeType.Folder
                ? $"Folder: {node.Name}"
                : $"{node.MimeType ?? "file"} ({FormatSize(node.Size)})",
            OwnerId = node.OwnerId.ToString(),
            CreatedAt = node.CreatedAt.ToString("O"),
            UpdatedAt = node.UpdatedAt.ToString("O")
        };

        doc.Metadata["MimeType"] = node.MimeType ?? string.Empty;
        doc.Metadata["Path"] = node.MaterializedPath;
        doc.Metadata["Size"] = node.Size.ToString();
        doc.Metadata["NodeType"] = node.NodeType.ToString();

        return doc;
    }

    private static string FormatSize(long bytes)
    {
        return bytes switch
        {
            < 1024 => $"{bytes} B",
            < 1024 * 1024 => $"{bytes / 1024.0:F1} KB",
            < 1024 * 1024 * 1024 => $"{bytes / (1024.0 * 1024):F1} MB",
            _ => $"{bytes / (1024.0 * 1024 * 1024):F1} GB"
        };
    }

    /// <inheritdoc />
    public override async Task<ScanMediaFoldersResponse> ScanMediaFolders(
        ScanMediaFoldersRequest request, ServerCallContext context)
    {
        if (!Guid.TryParse(request.UserId, out var userId))
        {
            return new ScanMediaFoldersResponse { Success = false, ErrorMessage = "Invalid user ID format." };
        }

        // NOTE: Internal server-to-server call — Core.Server has already
        // authenticated the user. The HTTP auth context is not available
        // on internal gRPC calls. Trust the userId parameter.

        var mediaType = request.MediaType?.ToLowerInvariant() ?? "all";
        var extensions = GetExtensionsForMediaType(mediaType);

        // Deserialize sources from JSON (must match FilesGrpcApiClient serialization format)
        IReadOnlyList<MediaLibrarySource> sources;
        try
        {
            sources = System.Text.Json.JsonSerializer.Deserialize<List<MediaLibrarySource>>(
                request.SourcesJson,
                new System.Text.Json.JsonSerializerOptions
                {
                    PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase,
                    DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
                    Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() }
                }) ?? [];
        }
        catch (System.Text.Json.JsonException ex)
        {
            _logger.LogWarning(ex, "Failed to deserialize media library sources");
            return new ScanMediaFoldersResponse { Success = false, ErrorMessage = "Invalid sources JSON." };
        }

        var normalizedSources = MediaLibrarySourceSettings.Normalize(sources.ToList());
        var enabledSources = normalizedSources.Where(source => source.Enabled).ToList();

        var candidates = new List<MediaFileCandidateMessage>();
        var visitedFolders = new HashSet<Guid>();

        foreach (var source in enabledSources)
        {
            if (source.SourceKind == MediaLibrarySourceKind.SharedMount)
            {
                // Shared mounts use filesystem walking, not FileNode traversal
                await CollectMatchingFilesystemFilesAsync(
                    source, userId, extensions, candidates, context.CancellationToken);
                continue;
            }

            var roots = await ResolveScanSourceRootsAsync(source, userId, context.CancellationToken);
            if (roots.Count == 0)
            {
                continue;
            }

            var collectionName = string.IsNullOrWhiteSpace(source.DisplayName) ? null : source.DisplayName.TrimEnd();

            foreach (var root in roots)
            {
                await CollectMatchingFileNodesAsync(
                    root.Id, userId, extensions, candidates, visitedFolders,
                    collectionName, null, context.CancellationToken);
            }
        }

        var response = new ScanMediaFoldersResponse
        {
            Success = true,
            TotalFound = candidates.Count,
        };
        response.Candidates.AddRange(candidates);
        return response;
    }

    private async Task CollectMatchingFilesystemFilesAsync(
        MediaLibrarySource source,
        Guid userId,
        HashSet<string> extensions,
        List<MediaFileCandidateMessage> candidates,
        CancellationToken cancellationToken)
    {
        if (!source.SharedFolderId.HasValue)
            return;

        // Fail closed: a media source must not let the caller enumerate an admin shared folder
        // that is disabled or not granted to one of the caller's groups.
        if (!await IsSharedFolderAccessibleAsync(source.SharedFolderId.Value, userId, cancellationToken))
        {
            _logger.LogWarning(
                "Ignoring media scan source for shared folder {SharedFolderId}: not accessible to the acting user.",
                source.SharedFolderId);
            return;
        }

        var folder = await _db.AdminSharedFolders
            .AsNoTracking()
            .FirstOrDefaultAsync(f => f.Id == source.SharedFolderId.Value, cancellationToken);

        if (folder is null)
        {
            _logger.LogWarning("Shared mount source folder not found: {SharedFolderId}", source.SharedFolderId);
            return;
        }

        var sharedFolderRoot = Path.GetFullPath(folder.SourcePath);
        var basePath = sharedFolderRoot;
        if (!string.IsNullOrEmpty(source.RelativePath))
        {
            basePath = Path.GetFullPath(Path.Combine(
                sharedFolderRoot,
                VirtualMountedNodeRegistry.NormalizeRelativePath(source.RelativePath)));
        }

        // RelativePath is a per-user setting and NormalizeRelativePath only trims slashes, so
        // "../.." used to walk outside the admin shared folder and list any readable directory.
        if (!IsPathWithinDirectory(sharedFolderRoot, basePath))
        {
            _logger.LogWarning(
                "Shared mount source path escapes shared folder {SharedFolderId}; ignoring it.",
                source.SharedFolderId);
            return;
        }

        if (!Directory.Exists(basePath))
        {
            _logger.LogWarning(
                "Shared mount source path does not exist: {SourcePath} (from shared folder {SharedFolderId})",
                LogSanitizer.Sanitize(basePath), source.SharedFolderId);
            return;
        }

        var sourceName = string.IsNullOrWhiteSpace(source.DisplayName) ? null : source.DisplayName.TrimEnd();

        // Mounted-node ids are always derived from a path relative to the shared folder's root — that
        // is what the Files browse/download paths use. A scan rooted at a subfolder source must carry
        // that prefix too, otherwise every candidate id is a dead end that no lookup can resolve.
        var sharePathPrefix = VirtualMountedNodeRegistry.NormalizeRelativePath(source.RelativePath ?? string.Empty);

        // Media candidates are created from the filesystem walk, not from browsing, so their virtual
        // node descriptors do not exist yet. Without them, DownloadService has to recover each node by
        // walking the whole shared folder from the root (one full tree walk per imported file). Record
        // every candidate here so the import resolves each file with a single indexed lookup.
        var mountedEntries = new List<(Guid Id, string RelativePath, bool IsDirectory)>();
        AddMountedDirectoryAncestors(sharePathPrefix, source.SharedFolderId.Value, mountedEntries);

        _logger.LogInformation(
            "Scanning filesystem for shared mount: {SourcePath} (sharedFolderId={SharedFolderId}, extensions={Extensions})",
            LogSanitizer.Sanitize(basePath), source.SharedFolderId, string.Join(",", extensions));

        await WalkFilesystemForMediaAsync(
            basePath, source.SharedFolderId.Value, string.Empty, sharePathPrefix,
            extensions, candidates, mountedEntries, sourceName, cancellationToken, depth: 0);

        await PersistMountedNodeEntriesAsync(source.SharedFolderId.Value, mountedEntries, cancellationToken);
    }

    /// <summary>
    /// Adds a mounted-node descriptor for every directory between the shared folder root and
    /// <paramref name="shareRelativeDirectory"/>, so navigating to a scan root never falls back to
    /// the recovery walk either. No-op for the shared folder root itself.
    /// </summary>
    private static void AddMountedDirectoryAncestors(
        string shareRelativeDirectory,
        Guid sharedFolderId,
        List<(Guid Id, string RelativePath, bool IsDirectory)> entries)
    {
        if (string.IsNullOrEmpty(shareRelativeDirectory))
        {
            return;
        }

        var segments = shareRelativeDirectory.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var currentPath = string.Empty;
        for (var i = 0; i < segments.Length; i++)
        {
            currentPath = i == 0 ? segments[i] : $"{currentPath}/{segments[i]}";
            var id = VirtualMountedNodeRegistry.GetMountedNodeId(sharedFolderId, currentPath, isDirectory: true);
            entries.Add((id, currentPath, true));
        }
    }

    /// <summary>
    /// Persists the mounted-node descriptors discovered by a shared-mount walk. Existing ids are
    /// skipped (after one lookup for the shared folder), so repeated scans and discovery checks stay
    /// read-only once the descriptors are recorded.
    /// </summary>
    private async Task PersistMountedNodeEntriesAsync(
        Guid sharedFolderId,
        List<(Guid Id, string RelativePath, bool IsDirectory)> entries,
        CancellationToken cancellationToken)
    {
        if (entries.Count == 0)
        {
            return;
        }

        const int BatchSize = 500;

        var existingIds = (await _db.MountedNodeEntries
            .AsNoTracking()
            .Where(e => e.SharedFolderId == sharedFolderId)
            .Select(e => e.Id)
            .ToListAsync(cancellationToken)).ToHashSet();

        var missing = new List<MountedNodeEntry>(entries.Count);
        var queuedIds = new HashSet<Guid>();
        foreach (var entry in entries)
        {
            if (existingIds.Contains(entry.Id) || !queuedIds.Add(entry.Id))
            {
                continue;
            }

            missing.Add(new MountedNodeEntry
            {
                Id = entry.Id,
                SharedFolderId = sharedFolderId,
                RelativePath = entry.RelativePath,
                IsDirectory = entry.IsDirectory,
            });
        }

        for (var offset = 0; offset < missing.Count; offset += BatchSize)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var batch = missing.GetRange(offset, Math.Min(BatchSize, missing.Count - offset));
            _db.MountedNodeEntries.AddRange(batch);
            try
            {
                await _db.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException ex)
            {
                // A concurrent browse or import persisted one of the same descriptors first. Drop
                // this batch's inserts (the unique path index rejects the duplicates) and keep going:
                // the rows that did land are still usable.
                foreach (var entry in batch)
                {
                    _db.Entry(entry).State = EntityState.Detached;
                }

                _logger.LogDebug(ex,
                    "Skipped {Count} mounted-node descriptor(s) already persisted for shared folder {SharedFolderId}.",
                    batch.Count, sharedFolderId);
            }
        }
    }

    /// <summary>
    /// Returns true when <paramref name="candidatePath"/> is the root or lies beneath it.
    /// </summary>
    private static bool IsPathWithinDirectory(string rootPath, string candidatePath)
    {
        var root = Path.GetFullPath(rootPath);
        var candidate = Path.GetFullPath(candidatePath);

        var comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

        var rootWithSeparator = root.EndsWith(Path.DirectorySeparatorChar)
            ? root
            : root + Path.DirectorySeparatorChar;

        return string.Equals(candidate, root, comparison)
            || candidate.IndexOf(rootWithSeparator, comparison) == 0;
    }

    /// <summary>
    /// Combines the shared-folder-relative prefix of a media source with a path relative to the
    /// source root, returning a normalized path relative to the shared folder.
    /// </summary>
    private static string CombineShareRelativePath(string sharePathPrefix, string sourceRelativePath)
    {
        var combined = string.IsNullOrEmpty(sharePathPrefix)
            ? sourceRelativePath
            : string.IsNullOrEmpty(sourceRelativePath)
                ? sharePathPrefix
                : $"{sharePathPrefix}/{sourceRelativePath}";
        return VirtualMountedNodeRegistry.NormalizeRelativePath(combined);
    }

    /// <summary>
    /// Returns true for a symlink or other reparse point, or when the attributes cannot be read.
    /// </summary>
    private static bool IsReparsePoint(string path)
    {
        try
        {
            return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    private async Task WalkFilesystemForMediaAsync(
        string currentPath,
        Guid sharedFolderId,
        string relativePath,
        string sharePathPrefix,
        HashSet<string> extensions,
        List<MediaFileCandidateMessage> candidates,
        List<(Guid Id, string RelativePath, bool IsDirectory)> mountedEntries,
        string? sourceName,
        CancellationToken cancellationToken,
        int depth)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (depth > MaxMediaWalkDepth || candidates.Count >= MaxMediaCandidates)
        {
            return;
        }

        try
        {
            // Process files in current directory
            foreach (var filePath in Directory.EnumerateFiles(currentPath))
            {
                cancellationToken.ThrowIfCancellationRequested();

                // A symlinked file is not content the shared folder owns.
                if (IsReparsePoint(filePath))
                {
                    continue;
                }

                var fileName = Path.GetFileName(filePath);
                var extension = Path.GetExtension(fileName).ToLowerInvariant();
                if (!extensions.Contains(extension))
                    continue;

                var fileInfo = new FileInfo(filePath);
                var fileRelativePath = string.IsNullOrEmpty(relativePath)
                    ? fileName
                    : $"{relativePath}/{fileName}";

                // The deterministic id must be derived from the shared-folder-relative path (what the
                // Files browse/download paths use), not the source-relative one.
                var shareRelativePath = CombineShareRelativePath(sharePathPrefix, fileRelativePath);
                var nodeId = VirtualMountedNodeRegistry.GetMountedNodeId(
                    sharedFolderId, shareRelativePath, isDirectory: false);
                mountedEntries.Add((nodeId, shareRelativePath, false));

                candidates.Add(new MediaFileCandidateMessage
                {
                    Id = nodeId.ToString(),
                    Name = fileName,
                    Size = fileInfo.Length,
                    MimeType = GetMimeTypeForExtension(extension),
                    IsVirtual = false,
                    SourceName = sourceName ?? string.Empty,
                    SubFolderPath = relativePath ?? string.Empty,
                });
            }

            // Recurse into subdirectories
            foreach (var dirPath in Directory.EnumerateDirectories(currentPath))
            {
                cancellationToken.ThrowIfCancellationRequested();

                // Directory symlinks are followed by EnumerateDirectories; a loop recursed until the
                // module process died. Skip reparse points and stop at the depth cap.
                if (IsReparsePoint(dirPath))
                {
                    continue;
                }

                var dirName = Path.GetFileName(dirPath);
                var dirRelativePath = string.IsNullOrEmpty(relativePath)
                    ? dirName
                    : $"{relativePath}/{dirName}";

                var dirShareRelativePath = CombineShareRelativePath(sharePathPrefix, dirRelativePath);
                var dirId = VirtualMountedNodeRegistry.GetMountedNodeId(
                    sharedFolderId, dirShareRelativePath, isDirectory: true);
                mountedEntries.Add((dirId, dirShareRelativePath, true));

                await WalkFilesystemForMediaAsync(
                    dirPath, sharedFolderId, dirRelativePath, sharePathPrefix,
                    extensions, candidates, mountedEntries, sourceName, cancellationToken, depth + 1);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Failed to walk filesystem path {Path}", LogSanitizer.Sanitize(currentPath));
        }
    }

    private static string GetMimeTypeForExtension(string extension) => extension switch
    {
        // Video
        ".mp4" => "video/mp4",
        ".m4v" => "video/x-m4v",
        ".mkv" => "video/x-matroska",
        ".avi" => "video/x-msvideo",
        ".mov" => "video/quicktime",
        ".wmv" => "video/x-ms-wmv",
        ".flv" => "video/x-flv",
        ".webm" => "video/webm",
        ".3gp" => "video/3gpp",
        ".mpg" or ".mpeg" => "video/mpeg",
        ".ts" => "video/mp2t",
        // Music
        ".mp3" => "audio/mpeg",
        ".flac" => "audio/flac",
        ".ogg" or ".oga" => "audio/ogg",
        ".opus" => "audio/opus",
        ".aac" => "audio/aac",
        ".m4a" => "audio/mp4",
        ".wav" => "audio/wav",
        ".wma" => "audio/x-ms-wma",
        ".aiff" or ".aif" => "audio/aiff",
        ".wv" => "audio/wavpack",
        ".ape" => "audio/ape",
        // Photos
        ".jpg" or ".jpeg" => "image/jpeg",
        ".png" => "image/png",
        ".gif" => "image/gif",
        ".webp" => "image/webp",
        ".bmp" => "image/bmp",
        ".tiff" or ".tif" => "image/tiff",
        ".svg" => "image/svg+xml",
        ".heic" => "image/heic",
        ".heif" => "image/heif",
        _ => "application/octet-stream",
    };

    private async Task<bool> IsSharedFolderAccessibleAsync(
        Guid sharedFolderId,
        Guid userId,
        CancellationToken cancellationToken)
    {
        if (_shareAccessMembershipResolver is null)
        {
            return false;
        }

        var memberships = await _shareAccessMembershipResolver.ResolveAsync(userId, cancellationToken);
        var groupIds = memberships.GroupIds;
        if (groupIds.Count == 0)
        {
            return false;
        }

        return await _db.AdminSharedFolders
            .AsNoTracking()
            .AnyAsync(
                folder => folder.Id == sharedFolderId
                          && folder.IsEnabled
                          && folder.Grants.Any(grant => groupIds.Contains(grant.GroupId)),
                cancellationToken);
    }

    private async Task<List<FileNode>> ResolveScanSourceRootsAsync(
        MediaLibrarySource source, Guid userId, CancellationToken cancellationToken)
    {
        switch (source.SourceKind)
        {
            case MediaLibrarySourceKind.OwnedFileNode when source.FolderId.HasValue:
            {
                var node = await _db.FileNodes
                    .AsNoTracking()
                    .FirstOrDefaultAsync(n => n.Id == source.FolderId.Value
                                              && n.OwnerId == userId
                                              && !n.IsDeleted,
                        cancellationToken);
                return node is null || node.NodeType != FileNodeType.Folder ? [] : [node];
            }

            case MediaLibrarySourceKind.OwnedFileNode:
            {
                var rootNodes = await _db.FileNodes
                    .AsNoTracking()
                    .Where(n => n.OwnerId == userId && n.ParentId == null && !n.IsDeleted)
                    .ToListAsync(cancellationToken);
                return rootNodes.Where(n => n.NodeType == FileNodeType.Folder).ToList();
            }

            // SharedMount sources are handled by CollectMatchingFilesystemFilesAsync,
            // not via FileNode traversal.
            default:
                return [];
        }
    }

    private async Task CollectMatchingFileNodesAsync(
        Guid parentId, Guid userId, HashSet<string> extensions,
        List<MediaFileCandidateMessage> candidates, HashSet<Guid> visitedFolders,
        string? sourceName, string? currentRelativePath,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!visitedFolders.Add(parentId))
            return;

        List<FileNode> children;
        try
        {
            children = await _db.FileNodes
                .AsNoTracking()
                .Where(n => n.ParentId == parentId && !n.IsDeleted)
                .ToListAsync(cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to enumerate folder {FolderId}", parentId);
            return;
        }

        foreach (var child in children)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (child.NodeType == FileNodeType.Folder)
            {
                var childRelativePath = string.IsNullOrEmpty(currentRelativePath)
                    ? child.Name
                    : $"{currentRelativePath}/{child.Name}";
                await CollectMatchingFileNodesAsync(
                    child.Id, userId, extensions, candidates, visitedFolders,
                    sourceName, childRelativePath, cancellationToken);
            }
            else if (child.NodeType == FileNodeType.File)
            {
                var extension = Path.GetExtension(child.Name).ToLowerInvariant();
                if (!extensions.Contains(extension))
                    continue;

                candidates.Add(new MediaFileCandidateMessage
                {
                    Id = child.Id.ToString(),
                    Name = child.Name,
                    Size = child.Size,
                    MimeType = child.MimeType ?? string.Empty,
                    IsVirtual = false,
                    SourceName = sourceName ?? string.Empty,
                    SubFolderPath = currentRelativePath ?? string.Empty,
                });
            }
        }
    }

    private static HashSet<string> GetExtensionsForMediaType(string mediaType) => mediaType switch
    {
        "photos" => PhotoExtensions,
        "music" => MusicExtensions,
        "video" => VideoExtensions,
        "all" => [.. PhotoExtensions, .. MusicExtensions, .. VideoExtensions],
        _ => throw new ArgumentOutOfRangeException(nameof(mediaType), $"Unknown media type: {mediaType}")
    };

    private static readonly HashSet<string> PhotoExtensions =
    [
        ".jpg", ".jpeg", ".png", ".gif", ".webp", ".bmp", ".tiff", ".tif",
        ".svg", ".heic", ".heif", ".raw", ".cr2", ".nef", ".arw"
    ];

    private static readonly HashSet<string> MusicExtensions =
    [
        ".mp3", ".flac", ".ogg", ".oga", ".opus", ".aac", ".m4a",
        ".wav", ".wma", ".aiff", ".aif", ".wv", ".ape"
    ];

    private static readonly HashSet<string> VideoExtensions =
    [
        ".mp4", ".m4v", ".mkv", ".avi", ".mov", ".wmv", ".flv",
        ".webm", ".3gp", ".mpg", ".mpeg", ".ts"
    ];

    /// <inheritdoc />
    public override async Task<ProvisionUserDefaultsResponse> ProvisionUserDefaults(
        ProvisionUserDefaultsRequest request, ServerCallContext context)
    {
        if (!Guid.TryParse(request.UserId, out var userId))
        {
            return new ProvisionUserDefaultsResponse
            {
                Success = false,
                Status = nameof(UserContentProvisioningStatus.Failed),
                ErrorMessage = "Invalid user ID format."
            };
        }

        // Internal, loopback-only call: Core.Server has already authenticated the user.
        if (_defaultUserContentProvisioner is null)
        {
            return new ProvisionUserDefaultsResponse
            {
                Success = false,
                Status = nameof(UserContentProvisioningStatus.Failed),
                ErrorMessage = "Default-content provisioning is not registered in this host."
            };
        }

        try
        {
            var result = await _defaultUserContentProvisioner
                .ReconcileAsync(userId, ReconcileMode.AddOnly, context.CancellationToken);

            return new ProvisionUserDefaultsResponse
            {
                Success = result.Status != UserContentProvisioningStatus.Failed,
                Status = result.Status.ToString(),
                ItemsCreated = result.ItemsCreated,
                ItemsSkipped = result.ItemsSkipped,
                BytesCopied = result.BytesCopied,
                ErrorMessage = result.Error ?? string.Empty
            };
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Default-content provisioning failed for {UserId}.", userId);
            return new ProvisionUserDefaultsResponse
            {
                Success = false,
                Status = nameof(UserContentProvisioningStatus.Failed),
                ErrorMessage = ex.Message
            };
        }
    }

    /// <inheritdoc />
    public override async Task<EnqueueProvisioningResponse> EnqueueProvisioning(
        EnqueueProvisioningRequest request, ServerCallContext context)
    {
        if (_defaultUserContentQueue is null)
            return new EnqueueProvisioningResponse();

        var userIds = new List<Guid>(Math.Min(request.UserIds.Count, 1000));
        foreach (var text in request.UserIds.Take(1000))
        {
            if (Guid.TryParse(text, out var id))
                userIds.Add(id);
        }

        var (queued, skipped) = await _defaultUserContentQueue
            .EnqueueAsync(userIds, resetAttempts: false, context.CancellationToken);

        return new EnqueueProvisioningResponse { Queued = queued, Skipped = skipped };
    }
}
