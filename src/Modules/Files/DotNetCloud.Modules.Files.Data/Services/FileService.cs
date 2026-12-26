using DotNetCloud.Core;
using DotNetCloud.Core.Authorization;
using DotNetCloud.Core.DTOs.Search;
using DotNetCloud.Core.Errors;
using DotNetCloud.Core.Events;
using DotNetCloud.Core.Events.Search;
using DotNetCloud.Core.Modules.FileHandlers;
using DotNetCloud.Core.SharedWithMe;
using DotNetCloud.Modules.Files.Data;
using DotNetCloud.Modules.Files.DTOs;
using DotNetCloud.Modules.Files.Events;
using DotNetCloud.Modules.Files.Models;
using DotNetCloud.Modules.Files.Options;
using DotNetCloud.Modules.Files.Services;
using SharePermission = DotNetCloud.Modules.Files.Models.SharePermission;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using System.Text.RegularExpressions;

namespace DotNetCloud.Modules.Files.Data.Services;

/// <summary>
/// Core file and folder operations backed by the Files database.
/// </summary>
internal sealed class FileService : IFileService
{
    /// <summary>Maximum folder depth to prevent runaway nesting.</summary>
    private const int MaxDepth = 50;

    /// <summary>Module id used for the Files module's own virtual "Shared With Me" folder.</summary>
    private const string FilesModuleId = "files";

    // Characters that are illegal in Windows filenames (outside of path separators).
    private static readonly char[] WindowsIllegalChars = ['\\', '/', ':', '*', '?', '"', '<', '>', '|'];

    // Windows reserved device names (case-insensitive, any extension).
    private static readonly HashSet<string> WindowsReservedNames =
        new(StringComparer.OrdinalIgnoreCase)
        {
            "CON", "PRN", "AUX", "NUL",
            "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
            "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
        };

    private static readonly Guid DotNetCloudRootId = VirtualMountedNodeRegistry.DotNetCloudRootId;
    private static readonly Guid SharedWithMeRootId = VirtualMountedNodeRegistry.SharedWithMeRootId;

    private readonly FilesDbContext _db;
    private readonly IEventBus _eventBus;
    private readonly ILogger<FileService> _logger;
    private readonly IPermissionService _permissions;
    private readonly IDeviceContext _deviceContext;
    private readonly ISyncChangeNotifier _syncNotifier;

    private readonly IQuotaService _quotaService;
    private readonly FileSystemOptions _fileSystemOptions;
    private readonly IShareAccessMembershipResolver? _shareAccessMembershipResolver;
    private readonly ISharedWithMeModuleRegistry? _sharedWithMe;
    private readonly IModuleFileAvailabilityResolver? _moduleFileAvailability;

    public FileService(FilesDbContext db, IEventBus eventBus, ILogger<FileService> logger, IPermissionService permissions, IDeviceContext deviceContext, IQuotaService quotaService, IOptions<FileSystemOptions> fileSystemOptions, ISyncChangeNotifier syncNotifier, IShareAccessMembershipResolver? shareAccessMembershipResolver = null, ISharedWithMeModuleRegistry? sharedWithMe = null, IModuleFileAvailabilityResolver? moduleFileAvailability = null)
    {
        _db = db;
        _eventBus = eventBus;
        _logger = logger;
        _permissions = permissions;
        _deviceContext = deviceContext;
        _quotaService = quotaService;
        _fileSystemOptions = fileSystemOptions.Value;
        _syncNotifier = syncNotifier;
        _shareAccessMembershipResolver = shareAccessMembershipResolver;
        _sharedWithMe = sharedWithMe;
        _moduleFileAvailability = moduleFileAvailability;
    }

    /// <inheritdoc />
    public async Task<FileNodeDto> CreateFolderAsync(CreateFolderDto dto, CallerContext caller, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(dto);
        ArgumentNullException.ThrowIfNull(caller);

        await MountedWriteAccessGuard.EnsureWritableFolderAsync(_db, dto.ParentId, cancellationToken);

        // Validate the folder name for cross-platform compatibility before any DB work.
        ValidateFilenameCompatibility(dto.Name, _fileSystemOptions);

        string parentPath;
        int parentDepth;
        var ownerId = caller.UserId;

        if (dto.ParentId.HasValue)
        {
            var parent = await _db.FileNodes.FindAsync([dto.ParentId.Value], cancellationToken)
                ?? throw new NotFoundException("FileNode", dto.ParentId.Value);

            if (parent.NodeType != FileNodeType.Folder)
                throw new Core.Errors.ValidationException("ParentId", "Parent must be a folder.");

            await _permissions.RequirePermissionAsync(dto.ParentId.Value, caller, SharePermission.ReadWrite, cancellationToken);
            await ValidateNameUniqueAsync(dto.ParentId.Value, dto.Name, null, cancellationToken);

            parentPath = parent.MaterializedPath;
            parentDepth = parent.Depth;
            // A folder created inside someone else's shared folder belongs to that folder's owner,
            // so it survives the creator leaving and is charged to the right storage quota.
            ownerId = parent.OwnerId;
        }
        else
        {
            await ValidateRootNameUniqueAsync(caller.UserId, dto.Name, null, cancellationToken);
            parentPath = "";
            parentDepth = -1;
        }

        if (parentDepth + 1 >= MaxDepth)
            throw new Core.Errors.ValidationException("Depth", $"Maximum folder depth of {MaxDepth} exceeded.");

        var folder = new FileNode
        {
            Name = dto.Name,
            NodeType = FileNodeType.Folder,
            ParentId = dto.ParentId,
            OwnerId = ownerId,
            Depth = parentDepth + 1,
            OriginatingDeviceId = _deviceContext.DeviceId
        };
        folder.MaterializedPath = string.IsNullOrEmpty(parentPath)
            ? $"/{folder.Id}"
            : $"{parentPath}/{folder.Id}";

        _db.FileNodes.Add(folder);
        await SyncCursorHelper.AssignNextSequenceAsync(_db, folder, folder.OwnerId, _syncNotifier, cancellationToken);

        try
        {
            await _db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (DbExceptionClassifier.IsUniqueConstraintViolation(ex))
        {
            _db.ChangeTracker.Clear();
            throw new Core.Errors.ValidationException("Name", $"A folder named '{dto.Name}' already exists in this location.");
        }

        _logger.LogInformation("Folder '{Name}' created by {UserId} under {ParentId}",
            LogSanitizer.Sanitize(dto.Name), caller.UserId, LogSanitizer.Sanitize(dto.ParentId?.ToString()));

        await _eventBus.PublishAsync(new SearchIndexRequestEvent
        {
            EventId = Guid.CreateVersion7(),
            CreatedAt = DateTime.UtcNow,
            ModuleId = "files",
            EntityId = folder.Id.ToString(),
            Action = SearchIndexAction.Index
        }, caller, cancellationToken);

        return ToDto(folder);
    }

    /// <inheritdoc />
    public async Task<FileNodeDto> CreateModuleFileAsync(
        CreateModuleFileDto dto,
        CallerContext caller,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(dto);
        ArgumentNullException.ThrowIfNull(caller);

        await MountedWriteAccessGuard.EnsureWritableFolderAsync(_db, dto.ParentId, cancellationToken);
        ValidateFilenameCompatibility(dto.Name, _fileSystemOptions);

        var moduleId = RequireBoundedToken(dto.ModuleId, nameof(dto.ModuleId), 200);
        var externalId = RequireBoundedToken(dto.ExternalId, nameof(dto.ExternalId), 200);
        var mimeType = RequireBoundedToken(dto.MimeType, nameof(dto.MimeType), 255);

        string parentPath;
        int parentDepth;
        Guid ownerId;

        if (dto.ParentId.HasValue)
        {
            var parent = await _db.FileNodes.FindAsync([dto.ParentId.Value], cancellationToken)
                ?? throw new NotFoundException("FileNode", dto.ParentId.Value);

            if (parent.NodeType != FileNodeType.Folder)
                throw new Core.Errors.ValidationException("ParentId", "Parent must be a folder.");

            await _permissions.RequirePermissionAsync(dto.ParentId.Value, caller, SharePermission.ReadWrite, cancellationToken);

            parentPath = parent.MaterializedPath;
            parentDepth = parent.Depth;
            ownerId = parent.OwnerId;
        }
        else
        {
            parentPath = string.Empty;
            parentDepth = -1;
            ownerId = caller.UserId;
        }

        // Idempotent by (effective owner, module, external id): a module retrying after a timeout
        // gets the stable node it already owns instead of a duplicate Files entry. The node owner
        // is the parent folder's owner when created inside a shared folder, so the lookup must use
        // that same effective owner rather than the caller.
        var existing = await _db.FileNodes
            .FirstOrDefaultAsync(
                n => n.OwnerId == ownerId
                     && n.ModuleId == moduleId
                     && n.ExternalId == externalId,
                cancellationToken);

        if (existing is not null)
        {
            var changed = false;
            if (!string.Equals(existing.Name, dto.Name, StringComparison.Ordinal))
            {
                existing.Name = dto.Name;
                changed = true;
            }

            if (!string.Equals(existing.MimeType, mimeType, StringComparison.Ordinal))
            {
                existing.MimeType = mimeType;
                changed = true;
            }

            if (changed)
            {
                existing.UpdatedAt = DateTime.UtcNow;
                await SyncCursorHelper.AssignNextSequenceAsync(_db, existing, existing.OwnerId, _syncNotifier, cancellationToken);
                await _db.SaveChangesAsync(cancellationToken);
            }

            return await EnrichDtoAsync(ToDto(existing), cancellationToken);
        }

        if (dto.ParentId.HasValue)
        {
            await ValidateNameUniqueAsync(dto.ParentId.Value, dto.Name, null, cancellationToken);
        }
        else
        {
            await ValidateRootNameUniqueAsync(caller.UserId, dto.Name, null, cancellationToken);
        }

        if (parentDepth + 1 >= MaxDepth)
            throw new Core.Errors.ValidationException("Depth", $"Maximum folder depth of {MaxDepth} exceeded.");

        var node = new FileNode
        {
            Name = dto.Name,
            NodeType = FileNodeType.File,
            MimeType = mimeType,
            ModuleId = moduleId,
            ExternalId = externalId,
            ParentId = dto.ParentId,
            OwnerId = ownerId,
            Depth = parentDepth + 1,
            Size = 0,
            CurrentVersion = 1,
            OriginatingDeviceId = _deviceContext.DeviceId
        };
        node.MaterializedPath = string.IsNullOrEmpty(parentPath)
            ? $"/{node.Id}"
            : $"{parentPath}/{node.Id}";

        _db.FileNodes.Add(node);
        await SyncCursorHelper.AssignNextSequenceAsync(_db, node, node.OwnerId, _syncNotifier, cancellationToken);

        try
        {
            await _db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (DbExceptionClassifier.IsUniqueConstraintViolation(ex))
        {
            _db.ChangeTracker.Clear();
            throw new Core.Errors.ValidationException("Name", $"A file named '{dto.Name}' already exists in this location.");
        }

        _logger.LogInformation(
            "Module file node {NodeId} created for module {ModuleId}",
            node.Id, LogSanitizer.Sanitize(moduleId));

        await _eventBus.PublishAsync(new SearchIndexRequestEvent
        {
            EventId = Guid.CreateVersion7(),
            CreatedAt = DateTime.UtcNow,
            ModuleId = "files",
            EntityId = node.Id.ToString(),
            Action = SearchIndexAction.Index
        }, caller, cancellationToken);

        return await EnrichDtoAsync(ToDto(node), cancellationToken);
    }

    /// <inheritdoc />
    public async Task<FileNodeDto> UpdateModuleFileAsync(
        Guid nodeId,
        UpdateModuleFileDto dto,
        CallerContext caller,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(dto);
        ArgumentNullException.ThrowIfNull(caller);

        await MountedWriteAccessGuard.EnsureWritableNodeAsync(_db, nodeId, cancellationToken);

        var node = await _db.FileNodes.FindAsync([nodeId], cancellationToken)
            ?? throw new NotFoundException("FileNode", nodeId);

        await _permissions.RequirePermissionAsync(nodeId, caller, SharePermission.ReadWrite, cancellationToken);

        if (!string.Equals(node.ModuleId, dto.ModuleId, StringComparison.Ordinal))
        {
            // A module may only update nodes it owns; do not leak another module's association.
            throw new Core.Errors.ValidationException("ModuleId", "The node is not owned by this module.");
        }

        if (dto.Name is not null)
        {
            ValidateFilenameCompatibility(dto.Name, _fileSystemOptions);
            if (node.ParentId.HasValue)
                await ValidateNameUniqueAsync(node.ParentId.Value, dto.Name, nodeId, cancellationToken);
            else
                await ValidateRootNameUniqueAsync(node.OwnerId, dto.Name, nodeId, cancellationToken);

            node.Name = dto.Name;
        }

        if (dto.MimeType is not null)
        {
            node.MimeType = RequireBoundedToken(dto.MimeType, nameof(dto.MimeType), 255);
        }

        if (dto.ExternalId is not null)
        {
            node.ExternalId = RequireBoundedToken(dto.ExternalId, nameof(dto.ExternalId), 200);
        }

        node.UpdatedAt = DateTime.UtcNow;
        await SyncCursorHelper.AssignNextSequenceAsync(_db, node, node.OwnerId, _syncNotifier, cancellationToken);
        await _db.SaveChangesAsync(cancellationToken);

        return await EnrichDtoAsync(ToDto(node), cancellationToken);
    }

    private static string RequireBoundedToken(string value, string field, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > maxLength)
        {
            throw new Core.Errors.ValidationException(field, $"{field} must be a non-empty value of at most {maxLength} characters.");
        }

        if (value.Any(ch => char.IsControl(ch)))
        {
            throw new Core.Errors.ValidationException(field, $"{field} must not contain control characters.");
        }

        return value.Trim();
    }

    /// <inheritdoc />
    public async Task<FileNodeDto?> GetNodeAsync(Guid nodeId, CallerContext caller, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(caller);

        var virtualNode = await GetVirtualNodeAsync(nodeId, caller, cancellationToken);
        if (virtualNode is not null)
            return virtualNode;

        var node = await _db.FileNodes
            .AsNoTrackingWithIdentityResolution()
            .Include(n => n.Tags)
            .FirstOrDefaultAsync(n => n.Id == nodeId, cancellationToken);

        if (node is null)
            return null;

        // Return null (rather than 403) to avoid leaking node existence.
        var perm = await _permissions.GetEffectivePermissionAsync(nodeId, caller, cancellationToken);
        if (perm is null)
            return null;

        var childCount = node.NodeType == FileNodeType.Folder
            ? await _db.FileNodes.CountAsync(n => n.ParentId == nodeId, cancellationToken)
            : 0;

        return await EnrichDtoAsync(ToDto(node, childCount), cancellationToken);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<FileNodeDto>> ListChildrenAsync(Guid folderId, CallerContext caller, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(caller);

        var virtualChildren = await GetVirtualChildrenAsync(folderId, caller, cancellationToken);
        if (virtualChildren is not null)
            return virtualChildren;

        await _permissions.RequirePermissionAsync(folderId, caller, SharePermission.Read, cancellationToken);

        var children = await _db.FileNodes
            .AsNoTrackingWithIdentityResolution()
            .Include(n => n.Tags)
            .Where(n => n.ParentId == folderId)
            .OrderBy(n => n.NodeType)
            .ThenBy(n => n.Name)
            .ToListAsync(cancellationToken);

        var childCounts = await GetChildCountsAsync(children, cancellationToken);
        var subtreeSizes = await GetSubtreeSizesAsync(children, cancellationToken);
        return await EnrichListAsync(
            children.Select(n => ToDto(n, childCounts.GetValueOrDefault(n.Id), subtreeSizes.GetValueOrDefault(n.Id))).ToList(),
            cancellationToken);
    }

    /// <inheritdoc />
    public async Task<PagedResult<FileNodeDto>> ListVisibleAsync(
        CallerContext caller,
        Guid? parentId,
        string scope,
        int page,
        int pageSize,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(caller);

        if (!DotNetCloud.Core.Capabilities.FileListScopes.TryNormalize(scope, out var normalizedScope))
        {
            throw new Core.Errors.ValidationException(
                "scope", "scope must be 'own', 'shared' or 'visible'.");
        }

        var safePage = page > 0 ? page : 1;
        var safePageSize = pageSize > 0 ? Math.Min(pageSize, MaxVisiblePageSize) : 200;
        // Computed in long: (page - 1) * pageSize overflows int for large page numbers.
        var skip = (long)(safePage - 1) * safePageSize;
        var skipCount = (int)Math.Min(skip, int.MaxValue);

        if (normalizedScope == DotNetCloud.Core.Capabilities.FileListScopes.Own)
        {
            var ownQuery = _db.FileNodes
                .AsNoTrackingWithIdentityResolution()
                .Include(n => n.Tags)
                .Where(n => !n.IsDeleted && n.OwnerId == caller.UserId && n.ParentId == parentId)
                .OrderBy(n => n.NodeType)
                .ThenBy(n => n.Name);

            var ownTotal = await ownQuery.CountAsync(cancellationToken);
            var ownNodes = await ownQuery
                .Skip(skipCount)
                .Take(safePageSize)
                .ToListAsync(cancellationToken);

            return new PagedResult<FileNodeDto>
            {
                Items = ownNodes.Select(n => ToDto(n)).ToList(),
                TotalCount = ownTotal,
                Page = safePage,
                PageSize = safePageSize
            };
        }

        if (parentId is { } folderId)
        {
            if (await _permissions.GetEffectivePermissionAsync(folderId, caller, cancellationToken) is null)
            {
                return EmptyVisiblePage(safePage, safePageSize);
            }

            if (normalizedScope == DotNetCloud.Core.Capabilities.FileListScopes.Shared)
            {
                // 'shared' lists the shared subtrees the caller can reach. Browsing a folder the
                // caller owns under it would silently return own children, so reject it and let
                // the caller use 'own' or 'visible' instead.
                var ownedByCaller = await _db.FileNodes
                    .AsNoTracking()
                    .AnyAsync(
                        n => n.Id == folderId && n.OwnerId == caller.UserId && !n.IsDeleted,
                        cancellationToken);
                if (ownedByCaller)
                {
                    throw new Core.Errors.ValidationException(
                        "scope",
                        "'shared' scope cannot browse a folder you own; use 'own' or 'visible'.");
                }
            }

            var childrenQuery = _db.FileNodes
                .AsNoTrackingWithIdentityResolution()
                .Include(n => n.Tags)
                .Where(n => !n.IsDeleted && n.ParentId == folderId)
                .OrderBy(n => n.NodeType)
                .ThenBy(n => n.Name);

            var total = await childrenQuery.CountAsync(cancellationToken);
            var children = await childrenQuery
                .Skip(skipCount)
                .Take(safePageSize)
                .ToListAsync(cancellationToken);

            return new PagedResult<FileNodeDto>
            {
                Items = children.Select(n => ToDto(n)).ToList(),
                TotalCount = total,
                Page = safePage,
                PageSize = safePageSize
            };
        }

        var sharedRoots = await ListSharedRootNodesAsync(caller, cancellationToken);
        List<FileNode> nodes;
        if (normalizedScope == DotNetCloud.Core.Capabilities.FileListScopes.Shared)
        {
            nodes = sharedRoots;
        }
        else
        {
            var ownRoots = await _db.FileNodes
                .AsNoTrackingWithIdentityResolution()
                .Include(n => n.Tags)
                .Where(n => !n.IsDeleted && n.OwnerId == caller.UserId && n.ParentId == null)
                .ToListAsync(cancellationToken);

            var byId = new Dictionary<Guid, FileNode>(ownRoots.Count + sharedRoots.Count);
            foreach (var node in ownRoots)
            {
                byId[node.Id] = node;
            }

            foreach (var node in sharedRoots)
            {
                byId.TryAdd(node.Id, node);
            }

            nodes = byId.Values
                .OrderBy(n => n.NodeType)
                .ThenBy(n => n.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        if (normalizedScope == DotNetCloud.Core.Capabilities.FileListScopes.Shared)
        {
            nodes = nodes
                .OrderBy(n => n.NodeType)
                .ThenBy(n => n.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        var totalCount = nodes.Count;
        var pageItems = nodes
            .Skip(skipCount)
            .Take(safePageSize)
            .Select(n => ToDto(n))
            .ToList();

        return new PagedResult<FileNodeDto>
        {
            Items = pageItems,
            TotalCount = totalCount,
            Page = safePage,
            PageSize = safePageSize
        };
    }

    private const int MaxVisiblePageSize = 500;

    private static PagedResult<FileNodeDto> EmptyVisiblePage(int page, int pageSize) => new()
    {
        Items = [],
        TotalCount = 0,
        Page = page,
        PageSize = pageSize
    };

    /// <summary>
    /// Lists the roots of shared subtrees (the nodes the caller can reach through a non-expired
    /// user, team or group share but does not own), hiding children already covered by a shared or
    /// owned ancestor. Folder shares therefore expose their descendants by listing the folder.
    /// </summary>
    private async Task<List<FileNode>> ListSharedRootNodesAsync(
        CallerContext caller,
        CancellationToken cancellationToken)
    {
        var memberships = _shareAccessMembershipResolver is null
            ? ShareAccessMembership.Empty
            : await _shareAccessMembershipResolver.ResolveAsync(caller.UserId, cancellationToken);

        var teamIds = memberships.TeamIds.ToArray();
        var groupIds = memberships.GroupIds.ToArray();
        var now = DateTime.UtcNow;

        var candidateIds = await _db.FileShares
            .AsNoTracking()
            .Where(s =>
                s.ShareType != ShareType.PublicLink
                && (s.ExpiresAt == null || s.ExpiresAt > now)
                && ((s.ShareType == ShareType.User && s.SharedWithUserId == caller.UserId)
                    || (teamIds.Length > 0 && s.ShareType == ShareType.Team && s.SharedWithTeamId.HasValue && teamIds.Contains(s.SharedWithTeamId.Value))
                    || (groupIds.Length > 0 && s.ShareType == ShareType.Group && s.SharedWithGroupId.HasValue && groupIds.Contains(s.SharedWithGroupId.Value))))
            .Select(s => s.FileNodeId)
            .Distinct()
            .ToArrayAsync(cancellationToken);

        if (candidateIds.Length == 0)
        {
            return [];
        }

        var candidates = await _db.FileNodes
            .AsNoTrackingWithIdentityResolution()
            .Include(n => n.Tags)
            .Where(n => candidateIds.Contains(n.Id) && !n.IsDeleted && n.OwnerId != caller.UserId)
            .ToListAsync(cancellationToken);

        if (candidates.Count == 0)
        {
            return [];
        }

        var candidateSet = candidates.Select(n => n.Id).ToHashSet();
        var ancestorIds = candidates
            .SelectMany(n => ParseNodeIds(n.MaterializedPath).Where(id => id != n.Id))
            .ToHashSet();

        var coveredAncestors = new HashSet<Guid>();
        if (ancestorIds.Count > 0)
        {
            var covered = await _db.FileNodes
                .AsNoTracking()
                .Where(n => ancestorIds.Contains(n.Id)
                    && (n.OwnerId == caller.UserId || candidateSet.Contains(n.Id)))
                .Select(n => n.Id)
                .ToListAsync(cancellationToken);

            coveredAncestors = covered.ToHashSet();
        }

        return candidates
            .Where(n => !ParseNodeIds(n.MaterializedPath)
                .Any(id => id != n.Id && coveredAncestors.Contains(id)))
            .ToList();
    }

    private static IEnumerable<Guid> ParseNodeIds(string? materializedPath) =>
        (materializedPath ?? string.Empty)
            .Split('/', StringSplitOptions.RemoveEmptyEntries)
            .Select(segment => Guid.TryParse(segment, out var id) ? id : (Guid?)null)
            .Where(id => id.HasValue)
            .Select(id => id!.Value);

    /// <inheritdoc />
    public async Task<IReadOnlyList<FileNodeDto>> ListRootAsync(CallerContext caller, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(caller);

        var roots = await _db.FileNodes
            .AsNoTrackingWithIdentityResolution()
            .Include(n => n.Tags)
            .Where(n => n.OwnerId == caller.UserId && n.ParentId == null)
            .OrderBy(n => n.NodeType)
            .ThenBy(n => n.Name)
            .ToListAsync(cancellationToken);

        var childCounts = await GetChildCountsAsync(roots, cancellationToken);
        var subtreeSizes = await GetSubtreeSizesAsync(roots, cancellationToken);
        var result = await EnrichListAsync(
            roots.Select(n => ToDto(n, childCounts.GetValueOrDefault(n.Id), subtreeSizes.GetValueOrDefault(n.Id))).ToList(),
            cancellationToken);
        result.Insert(0, await CreateDotNetCloudRootDtoAsync(caller, cancellationToken));
        return result;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<FileNodeDto>> ListMountedAccessAsync(CallerContext caller, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(caller);

        var memberships = _shareAccessMembershipResolver is null
            ? ShareAccessMembership.Empty
            : await _shareAccessMembershipResolver.ResolveAsync(caller.UserId, cancellationToken);

        var teamIds = memberships.TeamIds.ToArray();
        var groupIds = memberships.GroupIds.ToArray();
        if (teamIds.Length == 0 && groupIds.Length == 0)
            return [];

        var now = DateTime.UtcNow;

        var nodeIds = await _db.FileShares
            .AsNoTracking()
            .Where(s =>
                (s.ExpiresAt == null || s.ExpiresAt > now)
                && ((teamIds.Length > 0 && s.ShareType == ShareType.Team && s.SharedWithTeamId.HasValue && teamIds.Contains(s.SharedWithTeamId.Value))
                    || (groupIds.Length > 0 && s.ShareType == ShareType.Group && s.SharedWithGroupId.HasValue && groupIds.Contains(s.SharedWithGroupId.Value))))
            .Select(s => s.FileNodeId)
            .Distinct()
            .ToArrayAsync(cancellationToken);

        if (nodeIds.Length == 0)
            return [];

        var nodes = await _db.FileNodes
            .AsNoTrackingWithIdentityResolution()
            .Include(n => n.Tags)
            .Where(n => nodeIds.Contains(n.Id) && n.OwnerId != caller.UserId)
            .OrderBy(n => n.NodeType)
            .ThenBy(n => n.Name)
            .ToListAsync(cancellationToken);

        var childCounts = await GetChildCountsAsync(nodes, cancellationToken);
        var subtreeSizes = await GetSubtreeSizesAsync(nodes, cancellationToken);
        return await EnrichListAsync(
            nodes.Select(n => ToDto(n, childCounts.GetValueOrDefault(n.Id), subtreeSizes.GetValueOrDefault(n.Id))).ToList(),
            cancellationToken);
    }

    /// <summary>
    /// Lists the file nodes surfaced under the virtual "Shared With Me" folder: the nodes the caller
    /// can reach through team/group mounted access plus the nodes shared with the caller directly
    /// (direct user shares — the same set the sidebar's <c>GET /api/v1/files/shared-with-me</c> returns).
    /// De-duplicated by node id (a node shared both directly and via a team appears once).
    /// </summary>
    private async Task<IReadOnlyList<FileNodeDto>> ListSharedWithMeFileNodesAsync(CallerContext caller, CancellationToken cancellationToken)
    {
        var mounted = await ListMountedAccessAsync(caller, cancellationToken);
        var direct = await ListDirectUserShareNodesAsync(caller, cancellationToken);

        if (direct.Count == 0)
            return mounted;

        if (mounted.Count == 0)
            return direct;

        var byId = new Dictionary<Guid, FileNodeDto>(mounted.Count + direct.Count);
        foreach (var node in mounted)
            byId[node.Id] = node;
        foreach (var node in direct)
            byId.TryAdd(node.Id, node);

        return byId.Values
            .OrderBy(n => n.NodeType)
            .ThenBy(n => n.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>
    /// Lists the nodes shared with the caller through a direct user share
    /// (<see cref="ShareType.User"/>), excluding the caller's own nodes and expired shares.
    /// This mirrors <c>ShareService.GetSharedWithMeAsync</c> so the folder tree and the sidebar agree.
    /// </summary>
    private async Task<IReadOnlyList<FileNodeDto>> ListDirectUserShareNodesAsync(CallerContext caller, CancellationToken cancellationToken)
    {
        var now = DateTime.UtcNow;

        var nodeIds = await _db.FileShares
            .AsNoTracking()
            .Where(s => s.ShareType == ShareType.User
                && s.SharedWithUserId == caller.UserId
                && (s.ExpiresAt == null || s.ExpiresAt > now))
            .Select(s => s.FileNodeId)
            .Distinct()
            .ToArrayAsync(cancellationToken);

        if (nodeIds.Length == 0)
            return [];

        var nodes = await _db.FileNodes
            .AsNoTrackingWithIdentityResolution()
            .Include(n => n.Tags)
            .Where(n => nodeIds.Contains(n.Id) && n.OwnerId != caller.UserId)
            .OrderBy(n => n.NodeType)
            .ThenBy(n => n.Name)
            .ToListAsync(cancellationToken);

        var childCounts = await GetChildCountsAsync(nodes, cancellationToken);
        var subtreeSizes = await GetSubtreeSizesAsync(nodes, cancellationToken);
        return await EnrichListAsync(
            nodes.Select(n => ToDto(n, childCounts.GetValueOrDefault(n.Id), subtreeSizes.GetValueOrDefault(n.Id))).ToList(),
            cancellationToken);
    }

    /// <inheritdoc />
    public async Task<FileNodeDto?> ResolveMountedNodeAsync(Guid sharedFolderId, string? relativePath, CallerContext caller, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(caller);

        var definition = await GetAccessibleAdminSharedFolderByIdAsync(sharedFolderId, caller, cancellationToken);
        if (definition is null)
        {
            return null;
        }

        var normalizedRelativePath = VirtualMountedNodeRegistry.NormalizeRelativePath(relativePath ?? string.Empty);
        RegisterMountedAncestorDescriptors(sharedFolderId, normalizedRelativePath);

        if (string.IsNullOrEmpty(normalizedRelativePath))
        {
            return await CreateAdminSharedFolderRootDtoAsync(definition, cancellationToken);
        }

        var physicalPath = CombineMountedPhysicalPath(definition.SourcePath, normalizedRelativePath);
        var isDirectory = Directory.Exists(physicalPath);
        if (!isDirectory && !File.Exists(physicalPath))
        {
            return null;
        }

        var nodeId = VirtualMountedNodeRegistry.GetMountedNodeId(sharedFolderId, normalizedRelativePath, isDirectory);
        await VirtualMountedNodeRegistry.RegisterAndPersistAsync(new VirtualMountedNodeDescriptor(nodeId, sharedFolderId, normalizedRelativePath, isDirectory), _db, cancellationToken);

        return await CreateMountedEntryDtoAsync(
            definition,
            normalizedRelativePath,
            isDirectory,
            GetMountedNodeParentId(definition.Id, normalizedRelativePath),
            cancellationToken);
    }

    /// <inheritdoc />
    public async Task<FileNodeDto> RenameAsync(Guid nodeId, RenameNodeDto dto, CallerContext caller, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(dto);
        ArgumentNullException.ThrowIfNull(caller);
        ArgumentException.ThrowIfNullOrWhiteSpace(dto.Name);

        await MountedWriteAccessGuard.EnsureWritableNodeAsync(_db, nodeId, cancellationToken);
        await ReadOnlyContentGuard.EnsureWritableAsync(_db, nodeId, "rename", cancellationToken);

        ValidateFilenameCompatibility(dto.Name, _fileSystemOptions);

        var node = await _db.FileNodes.FindAsync([nodeId], cancellationToken)
            ?? throw new NotFoundException("FileNode", nodeId);

        await _permissions.RequirePermissionAsync(nodeId, caller, SharePermission.ReadWrite, cancellationToken);

        if (node.ParentId.HasValue)
            await ValidateNameUniqueAsync(node.ParentId.Value, dto.Name, nodeId, cancellationToken);
        else
            await ValidateRootNameUniqueAsync(node.OwnerId, dto.Name, nodeId, cancellationToken);

        node.Name = dto.Name;
        node.UpdatedAt = DateTime.UtcNow;
        await SyncCursorHelper.AssignNextSequenceAsync(_db, node, node.OwnerId, _syncNotifier, cancellationToken);

        await _db.SaveChangesAsync(cancellationToken);

        _logger.LogInformation("Node {NodeId} renamed to '{Name}' by {UserId}", nodeId, LogSanitizer.Sanitize(dto.Name), caller.UserId);

        if (node.IsModuleOwned)
        {
            await _eventBus.PublishAsync(new ModuleFileRenamedEvent
            {
                FileNodeId = node.Id,
                ModuleId = node.ModuleId!,
                ExternalId = node.ExternalId!,
                Name = node.Name,
            }, caller, cancellationToken);
        }

        await _eventBus.PublishAsync(new SearchIndexRequestEvent
        {
            EventId = Guid.CreateVersion7(),
            CreatedAt = DateTime.UtcNow,
            ModuleId = "files",
            EntityId = nodeId.ToString(),
            Action = SearchIndexAction.Index
        }, caller, cancellationToken);

        return ToDto(node);
    }

    /// <inheritdoc />
    public async Task<FileNodeDto> MoveAsync(Guid nodeId, MoveNodeDto dto, CallerContext caller, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(dto);
        ArgumentNullException.ThrowIfNull(caller);

        await MountedWriteAccessGuard.EnsureWritableNodeAsync(_db, nodeId, cancellationToken);
        await MountedWriteAccessGuard.EnsureWritableFolderAsync(_db, dto.TargetParentId, cancellationToken);
        await ReadOnlyContentGuard.EnsureWritableAsync(_db, nodeId, "move", cancellationToken);

        var node = await _db.FileNodes.FindAsync([nodeId], cancellationToken)
            ?? throw new NotFoundException("FileNode", nodeId);

        await _permissions.RequirePermissionAsync(nodeId, caller, SharePermission.ReadWrite, cancellationToken);

        FileNode? targetParent = null;
        if (dto.TargetParentId.HasValue)
        {
            targetParent = await _db.FileNodes.FindAsync([dto.TargetParentId.Value], cancellationToken)
                ?? throw new NotFoundException("FileNode", dto.TargetParentId.Value);

            if (targetParent.NodeType != FileNodeType.Folder)
                throw new Core.Errors.ValidationException("TargetParentId", "Target must be a folder.");

            await _permissions.RequirePermissionAsync(dto.TargetParentId.Value, caller, SharePermission.ReadWrite, cancellationToken);
        }

        // Prevent circular move: target cannot be self or a descendant
        if (dto.TargetParentId == nodeId)
            throw new Core.Errors.ValidationException("TargetParentId", "Cannot move a node into itself.");

        if (node.NodeType == FileNodeType.Folder && targetParent is not null)
        {
            var targetPath = targetParent.MaterializedPath;
            if (targetPath.StartsWith(node.MaterializedPath, StringComparison.Ordinal))
                throw new Core.Errors.ValidationException("TargetParentId", "Cannot move a folder into one of its descendants.");
        }

        var targetDepth = targetParent is not null ? targetParent.Depth + 1 : 0;
        if (targetDepth >= MaxDepth)
            throw new Core.Errors.ValidationException("Depth", $"Maximum folder depth of {MaxDepth} exceeded.");

        if (dto.TargetParentId.HasValue)
            await ValidateNameUniqueAsync(dto.TargetParentId.Value, node.Name, nodeId, cancellationToken);
        else
            await ValidateRootNameUniqueAsync(node.OwnerId, node.Name, nodeId, cancellationToken);

        var previousParentId = node.ParentId;
        var oldPath = node.MaterializedPath;

        node.ParentId = dto.TargetParentId;
        node.Depth = targetDepth;
        var newPath = targetParent is not null
            ? $"{targetParent.MaterializedPath}/{node.Id}"
            : $"/{node.Id}";
        node.MaterializedPath = newPath;
        node.UpdatedAt = DateTime.UtcNow;
        await SyncCursorHelper.AssignNextSequenceAsync(_db, node, node.OwnerId, _syncNotifier, cancellationToken);

        // Batch update descendant paths
        if (node.NodeType == FileNodeType.Folder)
        {
            var descendants = await _db.FileNodes
                .Where(n => n.MaterializedPath.StartsWith(oldPath + "/"))
                .ToListAsync(cancellationToken);

            foreach (var desc in descendants)
            {
                desc.MaterializedPath = newPath + desc.MaterializedPath[oldPath.Length..];
                desc.Depth = desc.MaterializedPath.Count(c => c == '/') - 1;
            }
        }

        await _db.SaveChangesAsync(cancellationToken);

        await _eventBus.PublishAsync(new FileMovedEvent
        {
            EventId = Guid.CreateVersion7(),
            CreatedAt = DateTime.UtcNow,
            FileNodeId = nodeId,
            FileName = node.Name,
            PreviousParentId = previousParentId,
            NewParentId = dto.TargetParentId,
            MovedByUserId = caller.UserId
        }, caller, cancellationToken);

        await _eventBus.PublishAsync(new SearchIndexRequestEvent
        {
            EventId = Guid.CreateVersion7(),
            CreatedAt = DateTime.UtcNow,
            ModuleId = "files",
            EntityId = nodeId.ToString(),
            Action = SearchIndexAction.Index
        }, caller, cancellationToken);

        _logger.LogInformation("Node {NodeId} moved to parent {ParentId} by {UserId}",
            nodeId, LogSanitizer.Sanitize(dto.TargetParentId?.ToString()), caller.UserId);

        return ToDto(node);
    }

    /// <inheritdoc />
    public async Task<FileNodeDto> CopyAsync(Guid nodeId, Guid? targetParentId, CallerContext caller, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(caller);

        await MountedWriteAccessGuard.EnsureWritableNodeAsync(_db, nodeId, cancellationToken);
        await MountedWriteAccessGuard.EnsureWritableFolderAsync(_db, targetParentId, cancellationToken);

        var source = await _db.FileNodes
            .AsNoTracking()
            .FirstOrDefaultAsync(n => n.Id == nodeId, cancellationToken)
            ?? throw new NotFoundException("FileNode", nodeId);

        if (source.IsModuleOwned)
        {
            throw new Core.Errors.ValidationException(
                "Copy",
                "Module-owned files cannot be copied from Files; duplicate the item in the owning module.");
        }

        await _permissions.RequirePermissionAsync(nodeId, caller, SharePermission.Read, cancellationToken);

        FileNode? targetParent = null;
        if (targetParentId.HasValue)
        {
            targetParent = await _db.FileNodes.FindAsync([targetParentId.Value], cancellationToken)
                ?? throw new NotFoundException("FileNode", targetParentId.Value);

            if (targetParent.NodeType != FileNodeType.Folder)
                throw new Core.Errors.ValidationException("TargetParentId", "Target must be a folder.");

            await _permissions.RequirePermissionAsync(targetParentId.Value, caller, SharePermission.ReadWrite, cancellationToken);
        }

        // Reserve quota atomically before writing. A read-only check let two concurrent copies
        // both see free space and both add to UsedBytes afterwards, exceeding the quota.
        var copySize = await CalculateSubtreeSizeAsync(nodeId, source, cancellationToken);
        var quotaReserved = copySize > 0
            && await _quotaService.TryReserveQuotaAsync(caller.UserId, copySize, cancellationToken);
        if (copySize > 0 && !quotaReserved)
            throw new Core.Errors.ValidationException("Quota", "Insufficient storage quota to copy this item.");

        var copyName = await GetCopyNameAsync(targetParentId, source.Name, cancellationToken);

        var copy = new FileNode
        {
            Name = copyName,
            NodeType = source.NodeType,
            MimeType = source.MimeType,
            Size = source.NodeType == FileNodeType.File ? source.Size : 0,
            ParentId = targetParentId,
            OwnerId = caller.UserId,
            Depth = targetParent is not null ? targetParent.Depth + 1 : 0,
            ContentHash = source.NodeType == FileNodeType.File ? source.ContentHash : null,
            StoragePath = source.NodeType == FileNodeType.File ? source.StoragePath : null,
            CurrentVersion = 1
        };
        copy.MaterializedPath = targetParent is not null
            ? $"{targetParent.MaterializedPath}/{copy.Id}"
            : $"/{copy.Id}";

        try
        {
            await SyncCursorHelper.AssignNextSequenceAsync(_db, copy, caller.UserId, _syncNotifier, cancellationToken);
            _db.FileNodes.Add(copy);

            // A copy needs its own version row (and, for chunked content, its own chunk mappings with
            // raised reference counts). Without it the copy has nothing to download and its blobs can
            // be garbage-collected together with the source.
            await CreateVersionForCopyAsync(source, copy, caller.UserId, cancellationToken);

            // Deep copy children for folders
            if (source.NodeType == FileNodeType.Folder)
            {
                await CopyChildrenAsync(nodeId, copy, caller, cancellationToken);
            }

            await _db.SaveChangesAsync(cancellationToken);
        }
        catch
        {
            // The copy failed: release the reservation so the user is not charged for bytes
            // that were never written.
            if (quotaReserved)
            {
                await _quotaService.AdjustUsedBytesAsync(caller.UserId, -copySize, cancellationToken);
            }

            throw;
        }

        _logger.LogInformation("Node {SourceId} copied to {TargetParentId} as {CopyId} by {UserId}",
            nodeId, LogSanitizer.Sanitize(targetParentId?.ToString()), copy.Id, caller.UserId);

        return ToDto(copy);
    }

    /// <inheritdoc />
    public async Task DeleteAsync(Guid nodeId, CallerContext caller, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(caller);

        await MountedWriteAccessGuard.EnsureWritableNodeAsync(_db, nodeId, cancellationToken);

        var node = await _db.FileNodes.FindAsync([nodeId], cancellationToken)
            ?? throw new NotFoundException("FileNode", nodeId);

        await _permissions.RequirePermissionAsync(nodeId, caller, SharePermission.Full, cancellationToken);

        node.IsDeleted = true;
        node.DeletedAt = DateTime.UtcNow;
        node.DeletedByUserId = caller.UserId;
        node.OriginalParentId = node.ParentId;
        node.ParentId = null;
        await SyncCursorHelper.AssignNextSequenceAsync(_db, node, node.OwnerId, _syncNotifier, cancellationToken);

        // Collect all affected node IDs (for share removal)
        var allNodeIds = new List<Guid> { nodeId };

        // Soft-delete descendants
        if (node.NodeType == FileNodeType.Folder)
        {
            var descendants = await _db.FileNodes
                .Where(n => n.MaterializedPath.StartsWith(node.MaterializedPath + "/"))
                .ToListAsync(cancellationToken);

            foreach (var desc in descendants)
            {
                desc.IsDeleted = true;
                desc.DeletedAt = DateTime.UtcNow;
                desc.DeletedByUserId = caller.UserId;
                desc.OriginalParentId = desc.ParentId;
                allNodeIds.Add(desc.Id);
            }
        }

        // Shares are deliberately kept while the item is in the trash. The node is hidden by the
        // soft-delete query filter, so the share rows grant nothing while trashed, and restoring the
        // item brings its collaborators back. Permanent delete removes the share rows.
        await _db.SaveChangesAsync(cancellationToken);

        // Starter content the user deleted is remembered as RemovedByUser so convergence never
        // recreates it, and it stops being quota-exempt.
        await DefaultContentTracking.MarkRemovedAsync(_db, allNodeIds, cancellationToken);
        await _db.SaveChangesAsync(cancellationToken);
        await _quotaService.RecomputeExemptionAsync(node.OwnerId, cancellationToken);

        await _eventBus.PublishAsync(new FileDeletedEvent
        {
            EventId = Guid.CreateVersion7(),
            CreatedAt = DateTime.UtcNow,
            FileNodeId = nodeId,
            FileName = node.Name,
            DeletedByUserId = caller.UserId,
            IsPermanent = false
        }, caller, cancellationToken);

        await _eventBus.PublishAsync(new SearchIndexRequestEvent
        {
            EventId = Guid.CreateVersion7(),
            CreatedAt = DateTime.UtcNow,
            ModuleId = "files",
            EntityId = nodeId.ToString(),
            Action = SearchIndexAction.Remove
        }, caller, cancellationToken);

        if (node.IsModuleOwned)
        {
            await _eventBus.PublishAsync(new ModuleFileDeletedEvent
            {
                FileNodeId = node.Id,
                ModuleId = node.ModuleId!,
                ExternalId = node.ExternalId!,
            }, caller, cancellationToken);
        }

        _logger.LogInformation("Node {NodeId} soft-deleted by {UserId}", nodeId, caller.UserId);
    }

    /// <inheritdoc />
    public async Task<FileNodeDto> ToggleFavoriteAsync(Guid nodeId, CallerContext caller, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(caller);

        await MountedWriteAccessGuard.EnsureWritableNodeAsync(_db, nodeId, cancellationToken);

        var node = await _db.FileNodes.FindAsync([nodeId], cancellationToken)
            ?? throw new NotFoundException("FileNode", nodeId);

        EnsureOwnerOrSystem(node, caller);

        node.IsFavorite = !node.IsFavorite;
        node.UpdatedAt = DateTime.UtcNow;

        await _db.SaveChangesAsync(cancellationToken);

        return ToDto(node);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<FileNodeDto>> ListFavoritesAsync(CallerContext caller, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(caller);

        var favorites = await _db.FileNodes
            .AsNoTrackingWithIdentityResolution()
            .Include(n => n.Tags)
            .Where(n => n.OwnerId == caller.UserId && n.IsFavorite)
            .OrderBy(n => n.Name)
            .ToListAsync(cancellationToken);

        return await EnrichListAsync(favorites.Select(n => ToDto(n)).ToList(), cancellationToken);
    }

    /// <inheritdoc />
    public async Task<PagedResult<FileNodeDto>> SearchAsync(string query, int page, int pageSize, CallerContext caller, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(caller);
        ArgumentException.ThrowIfNullOrWhiteSpace(query);

        if (page < 1)
            page = 1;
        if (pageSize < 1)
            pageSize = 20;
        if (pageSize > 100)
            pageSize = 100;

        var baseQuery = _db.FileNodes
            .AsNoTracking()
            .Where(n => n.OwnerId == caller.UserId && n.Name.Contains(query));

        var totalCount = await baseQuery.CountAsync(cancellationToken);

        var items = await baseQuery
            .OrderBy(n => n.Name)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(cancellationToken);

        return new PagedResult<FileNodeDto>
        {
            Items = await EnrichListAsync(items.Select(n => ToDto(n)).ToList(), cancellationToken),
            TotalCount = totalCount,
            Page = page,
            PageSize = pageSize
        };
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<FileNodeDto>> ListRecentAsync(int count, CallerContext caller, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(caller);
        if (count < 1)
            count = 10;
        if (count > 100)
            count = 100;

        var nodes = await _db.FileNodes
            .AsNoTracking()
            .Where(n => n.OwnerId == caller.UserId && n.NodeType == FileNodeType.File)
            .OrderByDescending(n => n.UpdatedAt)
            .Take(count)
            .ToListAsync(cancellationToken);

        return await EnrichListAsync(nodes.Select(n => ToDto(n)).ToList(), cancellationToken);
    }

    private async Task ValidateNameUniqueAsync(Guid parentId, string name, Guid? excludeId, CancellationToken cancellationToken)
    {
        var query = _db.FileNodes.Where(n => n.ParentId == parentId && n.Name == name);
        if (excludeId.HasValue)
            query = query.Where(n => n.Id != excludeId.Value);

        if (await query.AnyAsync(cancellationToken))
            throw new Core.Errors.ValidationException("Name", $"A node named '{name}' already exists in this folder.");

        // Prevent case-insensitive name collisions that would cause data loss on Windows/macOS.
        if (_fileSystemOptions.EnforceCaseInsensitiveUniqueness)
        {
            var caseQuery = _db.FileNodes.Where(n => n.ParentId == parentId && n.Name.ToLower() == name.ToLower() && n.Name != name);
            if (excludeId.HasValue)
                caseQuery = caseQuery.Where(n => n.Id != excludeId.Value);

            var conflictingName = await caseQuery.Select(n => n.Name).FirstOrDefaultAsync(cancellationToken);
            if (conflictingName is not null)
                throw new NameConflictException(conflictingName);
        }
    }

    private async Task ValidateRootNameUniqueAsync(Guid ownerId, string name, Guid? excludeId, CancellationToken cancellationToken)
    {
        var query = _db.FileNodes.Where(n => n.OwnerId == ownerId && n.ParentId == null && n.Name == name);
        if (excludeId.HasValue)
            query = query.Where(n => n.Id != excludeId.Value);

        if (await query.AnyAsync(cancellationToken))
            throw new Core.Errors.ValidationException("Name", $"A node named '{name}' already exists at the root level.");

        // Prevent case-insensitive name collisions that would cause data loss on Windows/macOS.
        if (_fileSystemOptions.EnforceCaseInsensitiveUniqueness)
        {
            var caseQuery = _db.FileNodes.Where(n => n.OwnerId == ownerId && n.ParentId == null && n.Name.ToLower() == name.ToLower() && n.Name != name);
            if (excludeId.HasValue)
                caseQuery = caseQuery.Where(n => n.Id != excludeId.Value);

            var conflictingName = await caseQuery.Select(n => n.Name).FirstOrDefaultAsync(cancellationToken);
            if (conflictingName is not null)
                throw new NameConflictException(conflictingName);
        }
    }

    private async Task<string> GetCopyNameAsync(Guid? parentId, string originalName, CancellationToken cancellationToken)
    {
        var name = originalName;
        var counter = 1;

        while (await _db.FileNodes.AnyAsync(n => n.ParentId == parentId && n.Name == name, cancellationToken))
        {
            var ext = Path.GetExtension(originalName);
            var baseName = Path.GetFileNameWithoutExtension(originalName);
            name = $"{baseName} ({counter}){ext}";
            counter++;
        }

        return name;
    }

    private async Task CopyChildrenAsync(Guid sourceParentId, FileNode copyParent, CallerContext caller, CancellationToken cancellationToken)
    {
        var children = await _db.FileNodes
            .AsNoTracking()
            .Where(n => n.ParentId == sourceParentId)
            .ToListAsync(cancellationToken);

        foreach (var child in children)
        {
            var childCopy = new FileNode
            {
                Name = child.Name,
                NodeType = child.NodeType,
                MimeType = child.MimeType,
                Size = child.NodeType == FileNodeType.File ? child.Size : 0,
                ParentId = copyParent.Id,
                OwnerId = caller.UserId,
                Depth = copyParent.Depth + 1,
                ContentHash = child.NodeType == FileNodeType.File ? child.ContentHash : null,
                StoragePath = child.NodeType == FileNodeType.File ? child.StoragePath : null,
                CurrentVersion = 1
            };
            childCopy.MaterializedPath = $"{copyParent.MaterializedPath}/{childCopy.Id}";

            _db.FileNodes.Add(childCopy);
            await CreateVersionForCopyAsync(child, childCopy, caller.UserId, cancellationToken);

            if (child.NodeType == FileNodeType.Folder)
            {
                await CopyChildrenAsync(child.Id, childCopy, caller, cancellationToken);
            }
        }
    }

    /// <summary>
    /// Creates the first version row for a copied file and, when the source version is chunked,
    /// copies its version-chunk mappings and raises each chunk's reference count. Legacy files
    /// that predate versioning have no source version; their copies keep the previous behaviour
    /// and rely on the download-time auto-repair.
    /// </summary>
    private async Task CreateVersionForCopyAsync(FileNode source, FileNode copy, Guid userId, CancellationToken cancellationToken)
    {
        if (copy.NodeType != FileNodeType.File)
            return;

        var sourceVersion = await _db.FileVersions
            .AsNoTracking()
            .Where(v => v.FileNodeId == source.Id)
            .OrderByDescending(v => v.VersionNumber)
            .FirstOrDefaultAsync(cancellationToken);

        if (sourceVersion is null)
            return;

        var newVersion = new FileVersion
        {
            FileNodeId = copy.Id,
            VersionNumber = 1,
            Size = sourceVersion.Size,
            ContentHash = sourceVersion.ContentHash,
            StoragePath = sourceVersion.StoragePath,
            MimeType = sourceVersion.MimeType,
            CreatedByUserId = userId,
            CreatedAt = DateTime.UtcNow,
            Label = sourceVersion.Label,
            ScanStatus = sourceVersion.ScanStatus,
            PosixMode = sourceVersion.PosixMode,
            IsChunked = sourceVersion.IsChunked
        };
        _db.FileVersions.Add(newVersion);

        // Whole-file versions share the blob at StoragePath; that blob is reaped only when no
        // version references it, so no per-chunk bookkeeping is needed.
        if (!sourceVersion.IsChunked)
            return;

        var sourceChunks = await _db.FileVersionChunks
            .AsNoTracking()
            .Where(vc => vc.FileVersionId == sourceVersion.Id)
            .OrderBy(vc => vc.SequenceIndex)
            .ToListAsync(cancellationToken);

        foreach (var sourceChunk in sourceChunks)
        {
            _db.FileVersionChunks.Add(new FileVersionChunk
            {
                FileVersionId = newVersion.Id,
                FileChunkId = sourceChunk.FileChunkId,
                SequenceIndex = sourceChunk.SequenceIndex,
                Offset = sourceChunk.Offset,
                ChunkSize = sourceChunk.ChunkSize
            });
        }

        if (sourceChunks.Count > 0)
        {
            await ChunkReferenceHelper.IncrementBatchAsync(
                _db,
                sourceChunks.Select(c => c.FileChunkId).ToList(),
                cancellationToken);
        }
    }

    /// <summary>Returns the total file size of a node and all its non-deleted descendants.</summary>
    private async Task<long> CalculateSubtreeSizeAsync(Guid nodeId, FileNode source, CancellationToken cancellationToken)
    {
        if (source.NodeType == FileNodeType.File)
            return source.Size;

        // Sum all non-deleted file nodes whose materialized path begins under this folder
        var subtreeSize = await _db.FileNodes
            .AsNoTracking()
            .Where(n => n.MaterializedPath.StartsWith(source.MaterializedPath + "/")
                        && n.NodeType == FileNodeType.File
                        && !n.IsDeleted)
            .SumAsync(n => n.Size, cancellationToken);

        return subtreeSize;
    }

    private static void EnsureOwnerOrSystem(FileNode node, CallerContext caller)
    {
        if (caller.Type == CallerType.System)
            return;

        if (node.OwnerId != caller.UserId)
            throw new ForbiddenException("You do not have permission to modify this node.");
    }

    /// <summary>Batch-computes the recursive total size of all descendants for each folder in the list.</summary>
    private async Task<Dictionary<Guid, long>> GetSubtreeSizesAsync(List<FileNode> nodes, CancellationToken ct)
    {
        var folders = nodes
            .Where(n => n.NodeType == FileNodeType.Folder && !string.IsNullOrEmpty(n.MaterializedPath))
            .ToList();

        if (folders.Count == 0)
            return [];

        var result = new Dictionary<Guid, long>(folders.Count);

        // One query per distinct parent folder instead of one per child folder. The old loop ran a
        // SUM with a LIKE prefix per subfolder, which PostgreSQL answers with a full scan; opening a
        // folder with 300 subfolders meant 300 scans of the node table.
        foreach (var siblingGroup in folders.GroupBy(f => GetMaterializedParentPath(f.MaterializedPath)))
        {
            var prefix = siblingGroup.Key.Length == 0 ? "/" : siblingGroup.Key + "/";

            // Map the first path segment below the parent to the child folder it belongs to.
            var folderIdBySegment = new Dictionary<string, Guid>(StringComparer.Ordinal);
            foreach (var folder in siblingGroup)
            {
                if (!folder.MaterializedPath.StartsWith(prefix, StringComparison.Ordinal))
                    continue;

                var remainder = folder.MaterializedPath[prefix.Length..];
                var slash = remainder.IndexOf('/');
                var segment = slash < 0 ? remainder : remainder[..slash];
                if (segment.Length > 0)
                    folderIdBySegment[segment] = folder.Id;
            }

            if (folderIdBySegment.Count == 0)
                continue;

            // Materialsed paths are "/{id}/{id}/…" with the default 36-character Guid form, so the
            // first segment below the parent starts right after the prefix and is always 36 chars
            // long. Group and sum in SQL: the old version pulled every descendant row of every
            // sibling group into memory (a 500k-file account opened a folder and materialised it all).
            var sums = await _db.FileNodes
                .AsNoTracking()
                .Where(n => n.MaterializedPath.StartsWith(prefix)
                            && n.NodeType == FileNodeType.File
                            && !n.IsDeleted)
                .GroupBy(n => n.MaterializedPath.Substring(prefix.Length, GuidSegmentLength))
                .Select(g => new { Segment = g.Key, Total = g.Sum(n => n.Size) })
                .ToListAsync(ct);

            foreach (var row in sums)
            {
                if (folderIdBySegment.TryGetValue(row.Segment, out var folderId))
                    result[folderId] = result.GetValueOrDefault(folderId) + row.Total;
            }
        }

        return result;
    }

    private const int GuidSegmentLength = 36;

    private static string GetMaterializedParentPath(string materializedPath)
    {
        var trimmed = materializedPath.TrimEnd('/');
        var lastSlash = trimmed.LastIndexOf('/');
        return lastSlash <= 0 ? string.Empty : trimmed[..lastSlash];
    }

    /// <summary>Batch-fetches child counts for all folder nodes in a single query.</summary>
    private async Task<Dictionary<Guid, int>> GetChildCountsAsync(List<FileNode> nodes, CancellationToken ct)
    {
        var folderIds = nodes
            .Where(n => n.NodeType == FileNodeType.Folder)
            .Select(n => n.Id)
            .ToList();

        if (folderIds.Count == 0)
            return [];

        // Materialize parent IDs first, then group in memory.
        // Avoids GroupBy translation issues with some EF Core providers.
        var parentIds = await _db.FileNodes
            .Where(n => n.ParentId != null && folderIds.Contains(n.ParentId.Value))
            .Select(n => n.ParentId!.Value)
            .ToListAsync(ct);

        return parentIds
            .GroupBy(id => id)
            .ToDictionary(g => g.Key, g => g.Count());
    }

    private async Task<FileNodeDto?> GetVirtualNodeAsync(Guid nodeId, CallerContext caller, CancellationToken cancellationToken)
    {
        if (nodeId == DotNetCloudRootId)
        {
            return await CreateDotNetCloudRootDtoAsync(caller, cancellationToken);
        }

        if (nodeId == SharedWithMeRootId)
        {
            return await CreateSharedWithMeFolderDtoAsync(caller, cancellationToken);
        }

        if (_sharedWithMe is not null && FindSharedWithMeModuleFolder(nodeId) is { } sharedWithMeModule)
        {
            return await CreateSharedWithMeModuleFolderDtoAsync(sharedWithMeModule, caller, cancellationToken);
        }

        var adminRootDefinition = await GetAccessibleAdminSharedFolderByVirtualRootIdAsync(nodeId, caller, cancellationToken);
        if (adminRootDefinition is not null)
        {
            return await CreateAdminSharedFolderRootDtoAsync(adminRootDefinition, cancellationToken);
        }

        var (found, desc) = await VirtualMountedNodeRegistry.TryGetOrLoadAsync(nodeId, _db, cancellationToken);
        if (!found || desc is null)
        {
            // Quick check: if this node exists in the regular FileNodes table,
            // it's not a virtual mounted node — skip the expensive recovery.
            var isRegularNode = await _db.FileNodes.AnyAsync(n => n.Id == nodeId, cancellationToken);
            if (isRegularNode)
            {
                return null;
            }

            _logger.LogWarning("VIRTUAL_DEBUG: GUID {NodeId} not in registry, attempting recovery", nodeId);
            // GUID not in registry — walk accessible admin shared folders to
            // re-discover the file by recomputing its deterministic GUID.
            desc = await TryRecoverMountedNodeAsync(nodeId, caller, cancellationToken);
            if (desc is null)
            {
                _logger.LogWarning("VIRTUAL_DEBUG: Recovery returned null for {NodeId}", nodeId);
                return null;
            }
            _logger.LogWarning("VIRTUAL_DEBUG: Recovery SUCCEEDED for {NodeId}: folder={Folder} path={Path}",
                nodeId, desc.SharedFolderId, LogSanitizer.Sanitize(desc.RelativePath));
        }

        var definition = await GetAccessibleAdminSharedFolderByIdAsync(desc.SharedFolderId, caller, cancellationToken);
        if (definition is null)
        {
            return null;
        }

        return await CreateMountedEntryDtoAsync(definition, desc.RelativePath, desc.IsDirectory, GetMountedNodeParentId(definition.Id, desc.RelativePath), cancellationToken);
    }

    /// <summary>
    /// Walks all accessible admin shared folders to find a virtual node by its
    /// deterministic GUID. When found, persists the descriptor so subsequent
    /// lookups bypass filesystem walking.
    /// </summary>
    private async Task<VirtualMountedNodeDescriptor?> TryRecoverMountedNodeAsync(
        Guid nodeId, CallerContext caller, CancellationToken cancellationToken)
    {
        var definitions = await ListAccessibleAdminSharedFoldersAsync(caller, cancellationToken);
        if (definitions.Count == 0)
            return null;

        foreach (var definition in definitions)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var descriptor = await TryRecoverFromSharedFolderAsync(nodeId, definition, cancellationToken);
            if (descriptor is not null)
            {
                await VirtualMountedNodeRegistry.RegisterAndPersistAsync(descriptor, _db, cancellationToken);
                RegisterMountedAncestorDescriptors(definition.Id, descriptor.RelativePath);
                _logger.LogInformation(
                    "Recovered virtual mounted node descriptor {NodeId} for shared folder {SharedFolderId} at '{RelativePath}'",
                    nodeId, definition.Id, LogSanitizer.Sanitize(descriptor.RelativePath));
                return descriptor;
            }
        }

        return null;
    }

    /// <summary>
    /// Breadth-first walks a single admin shared folder looking for the entry whose
    /// <see cref="VirtualMountedNodeRegistry.GetMountedNodeId"/> matches the target.
    /// </summary>
    private static async Task<VirtualMountedNodeDescriptor?> TryRecoverFromSharedFolderAsync(
        Guid nodeId, AdminSharedFolderDefinition definition, CancellationToken cancellationToken)
    {
        var root = Path.GetFullPath(definition.SourcePath);
        if (!Directory.Exists(root))
            return null;

        var queue = new Queue<(string PhysicalPath, string RelativePath)>();
        queue.Enqueue((root, string.Empty));

        while (queue.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (currentPhysical, currentRelative) = queue.Dequeue();

            try
            {
                foreach (var filePath in Directory.EnumerateFiles(currentPhysical))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var fileName = Path.GetFileName(filePath);
                    var fileRelative = string.IsNullOrEmpty(currentRelative)
                        ? fileName
                        : $"{currentRelative}/{fileName}";
                    var normalized = VirtualMountedNodeRegistry.NormalizeRelativePath(fileRelative);
                    var candidateId = VirtualMountedNodeRegistry.GetMountedNodeId(
                        definition.Id, normalized, isDirectory: false);

                    if (candidateId == nodeId)
                        return new VirtualMountedNodeDescriptor(nodeId, definition.Id, normalized, IsDirectory: false);
                }

                foreach (var dirPath in Directory.EnumerateDirectories(currentPhysical))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var dirName = Path.GetFileName(dirPath);
                    var dirRelative = string.IsNullOrEmpty(currentRelative)
                        ? dirName
                        : $"{currentRelative}/{dirName}";
                    var normalized = VirtualMountedNodeRegistry.NormalizeRelativePath(dirRelative);
                    var candidateId = VirtualMountedNodeRegistry.GetMountedNodeId(
                        definition.Id, normalized, isDirectory: true);

                    if (candidateId == nodeId)
                        return new VirtualMountedNodeDescriptor(nodeId, definition.Id, normalized, IsDirectory: true);

                    queue.Enqueue((dirPath, normalized));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Skip directories we can't read — they can't contain the target anyway.
            }
        }

        return null;
    }

    private async Task<IReadOnlyList<FileNodeDto>?> GetVirtualChildrenAsync(Guid folderId, CallerContext caller, CancellationToken cancellationToken)
    {
        if (folderId == DotNetCloudRootId)
        {
            return await ListDotNetCloudChildrenAsync(caller, cancellationToken);
        }

        if (folderId == SharedWithMeRootId)
        {
            return await ListSharedWithMeChildrenAsync(caller, cancellationToken);
        }

        if (_sharedWithMe is not null && FindSharedWithMeModuleFolder(folderId) is { } sharedWithMeModule)
        {
            return await ListSharedWithMeModuleChildrenAsync(sharedWithMeModule, caller, cancellationToken);
        }

        var definition = await GetAccessibleAdminSharedFolderByVirtualRootIdAsync(folderId, caller, cancellationToken);
        if (definition is not null)
        {
            return await ListAdminSharedFolderChildrenAsync(definition, string.Empty, folderId, cancellationToken);
        }

        var (vFound, vDescriptor) = await VirtualMountedNodeRegistry.TryGetOrLoadAsync(folderId, _db, cancellationToken);
        if (!vFound || !vDescriptor!.IsDirectory)
        {
            return null;
        }

        definition = await GetAccessibleAdminSharedFolderByIdAsync(vDescriptor.SharedFolderId, caller, cancellationToken);
        if (definition is null)
        {
            return [];
        }

        return await ListAdminSharedFolderChildrenAsync(definition, vDescriptor.RelativePath, folderId, cancellationToken);
    }

    private async Task<FileNodeDto> CreateDotNetCloudRootDtoAsync(CallerContext caller, CancellationToken cancellationToken)
    {
        var adminFolders = await ListAccessibleAdminSharedFoldersAsync(caller, cancellationToken);
        return CreateVirtualFolderDto(
            DotNetCloudRootId,
            VirtualNodeSourceKinds.DotNetCloudRootDisplayName,
            parentId: null,
            caller.UserId,
            1 + adminFolders.Count,
            DateTime.UtcNow,
            isReadOnly: true,
            sourceKind: VirtualNodeSourceKinds.DotNetCloudRoot,
            iconName: VirtualNodeSourceKinds.DotNetCloudRootIcon);
    }

    private async Task<IReadOnlyList<FileNodeDto>> ListDotNetCloudChildrenAsync(CallerContext caller, CancellationToken cancellationToken)
    {
        var adminFolders = await ListAccessibleAdminSharedFoldersAsync(caller, cancellationToken);

        var result = new List<FileNodeDto>(adminFolders.Count + 1)
        {
            await CreateSharedWithMeFolderDtoAsync(caller, cancellationToken)
        };

        foreach (var definition in adminFolders)
        {
            result.Add(await CreateAdminSharedFolderRootDtoAsync(definition, cancellationToken));
        }

        return result;
    }

    /// <summary>
    /// Builds the virtual "Shared With Me" folder node. When a shared-with-me module registry is
    /// present (core process), its children are per-module folders (Files + providers); otherwise
    /// the legacy layout is preserved where file-share items are listed directly beneath it.
    /// </summary>
    private async Task<FileNodeDto> CreateSharedWithMeFolderDtoAsync(CallerContext caller, CancellationToken cancellationToken)
    {
        if (_sharedWithMe is null)
        {
            var sharedItems = await ListSharedWithMeFileNodesAsync(caller, cancellationToken);
            return CreateVirtualFolderDto(
                SharedWithMeRootId,
                "Shared With Me",
                DotNetCloudRootId,
                caller.UserId,
                sharedItems.Count,
                DateTime.UtcNow,
                isReadOnly: true,
                sourceKind: "SharedWithMeRoot");
        }

        var moduleFolders = await ListSharedWithMeModuleFoldersAsync(caller, cancellationToken);
        return CreateVirtualFolderDto(
            SharedWithMeRootId,
            "Shared With Me",
            DotNetCloudRootId,
            caller.UserId,
            moduleFolders.Count,
            DateTime.UtcNow,
            isReadOnly: true,
            sourceKind: "SharedWithMeRoot");
    }

    /// <summary>
    /// Lists the children of the virtual "Shared With Me" folder. With a shared-with-me module
    /// registry present this is one virtual folder per module that currently has shared items
    /// (Files first, then each registered provider). Without a registry the legacy file-share-only
    /// listing is preserved.
    /// </summary>
    private async Task<IReadOnlyList<FileNodeDto>> ListSharedWithMeChildrenAsync(CallerContext caller, CancellationToken cancellationToken)
    {
        if (_sharedWithMe is null)
        {
            var sharedItems = await ListSharedWithMeFileNodesAsync(caller, cancellationToken);
            return sharedItems
                .Select(node => node with
                {
                    ParentId = SharedWithMeRootId,
                    VirtualSourceKind = "SharedWithMe",
                    VirtualSourceId = SharedWithMeRootId,
                })
                .ToList();
        }

        var moduleFolders = await ListSharedWithMeModuleFoldersAsync(caller, cancellationToken);
        var result = new List<FileNodeDto>(moduleFolders.Count);
        foreach (var (module, childCount) in moduleFolders)
        {
            result.Add(CreateSharedWithMeModuleFolderDto(module, childCount, caller.UserId));
        }

        return result;
    }

    /// <summary>
    /// Enumerates the module folders to surface under "Shared With Me" together with their current
    /// child count. The Files module folder is included only when the caller has mounted file-share
    /// items; each registered provider is included only when it currently reports shared items — so
    /// the UI never shows an empty folder for a module.
    /// </summary>
    private async Task<List<(SharedWithMeModule Module, int ChildCount)>> ListSharedWithMeModuleFoldersAsync(CallerContext caller, CancellationToken cancellationToken)
    {
        var result = new List<(SharedWithMeModule, int)>();

        if (_sharedWithMe is null)
        {
            return result;
        }

        var fileShareCount = (await ListSharedWithMeFileNodesAsync(caller, cancellationToken)).Count;
        if (fileShareCount > 0)
        {
            result.Add((new SharedWithMeModule(FilesModuleId, "Files", "folder"), fileShareCount));
        }

        foreach (var module in _sharedWithMe.Modules)
        {
            var count = await _sharedWithMe.CountAsync(module.ModuleId, caller.UserId, cancellationToken);
            if (count > 0)
            {
                result.Add((module, count));
            }
        }

        return result;
    }

    /// <summary>
    /// Resolves a module-folder virtual id (Files or any registered provider) back to its module
    /// descriptor, or returns <see langword="null"/> when the id is not a known module folder.
    /// </summary>
    private SharedWithMeModule? FindSharedWithMeModuleFolder(Guid nodeId)
    {
        if (_sharedWithMe is null)
        {
            return null;
        }

        if (nodeId == VirtualMountedNodeRegistry.GetSharedWithMeModuleFolderId(FilesModuleId))
        {
            return new SharedWithMeModule(FilesModuleId, "Files", "folder");
        }

        foreach (var module in _sharedWithMe.Modules)
        {
            if (nodeId == VirtualMountedNodeRegistry.GetSharedWithMeModuleFolderId(module.ModuleId))
            {
                return module;
            }
        }

        return null;
    }

    /// <summary>
    /// Builds a virtual module folder node (e.g. "Files" or "Notes") inside "Shared With Me".
    /// </summary>
    private static FileNodeDto CreateSharedWithMeModuleFolderDto(SharedWithMeModule module, int childCount, Guid ownerUserId)
    {
        var folderId = VirtualMountedNodeRegistry.GetSharedWithMeModuleFolderId(module.ModuleId);
        var dto = CreateVirtualFolderDto(
            folderId,
            module.DisplayName,
            SharedWithMeRootId,
            ownerUserId,
            childCount,
            DateTime.UtcNow,
            isReadOnly: true,
            sourceKind: "SharedWithMeModule",
            sourceId: folderId);

        return dto with { ModuleId = module.ModuleId, IconName = module.IconName };
    }

    /// <summary>
    /// Builds a single shared-with-me module folder node (used when resolving a module folder id
    /// directly, e.g. when the browser opens it to check read-only state).
    /// </summary>
    private async Task<FileNodeDto> CreateSharedWithMeModuleFolderDtoAsync(SharedWithMeModule module, CallerContext caller, CancellationToken cancellationToken)
    {
        var childCount = module.ModuleId == FilesModuleId
            ? (await ListMountedAccessAsync(caller, cancellationToken)).Count
            : await _sharedWithMe!.CountAsync(module.ModuleId, caller.UserId, cancellationToken);

        return CreateSharedWithMeModuleFolderDto(module, childCount, caller.UserId);
    }

    /// <summary>
    /// Lists the children of a shared-with-me module folder. The Files folder returns the caller's
    /// mounted file-share items; other module folders return the module provider's shared items
    /// mapped to virtual deep-link entries.
    /// </summary>
    private async Task<IReadOnlyList<FileNodeDto>> ListSharedWithMeModuleChildrenAsync(SharedWithMeModule module, CallerContext caller, CancellationToken cancellationToken)
    {
        var folderId = VirtualMountedNodeRegistry.GetSharedWithMeModuleFolderId(module.ModuleId);

        if (module.ModuleId == FilesModuleId)
        {
            var sharedItems = await ListSharedWithMeFileNodesAsync(caller, cancellationToken);
            return sharedItems
                .Select(node => node with
                {
                    ParentId = folderId,
                    VirtualSourceKind = "SharedWithMe",
                    VirtualSourceId = folderId,
                })
                .ToList();
        }

        var items = await _sharedWithMe!.ListAsync(module.ModuleId, caller.UserId, cancellationToken);
        return items
            .Select(item => CreateSharedWithMeModuleItemDto(item, folderId, caller.UserId))
            .ToList();
    }

    /// <summary>
    /// Maps a module's shared-with-me item to a synthetic read-only virtual file node that the UI
    /// opens by navigating to the item's deep link.
    /// </summary>
    private static FileNodeDto CreateSharedWithMeModuleItemDto(SharedWithMeModuleItem item, Guid parentFolderId, Guid ownerUserId)
    {
        var itemId = VirtualMountedNodeRegistry.GetSharedWithMeItemId(item.ModuleId, item.EntityType, item.EntityId);
        var updatedAt = item.UpdatedAt ?? DateTime.UtcNow;

        var dto = CreateVirtualFileDto(
            itemId,
            item.Title,
            parentFolderId,
            ownerUserId,
            size: 0,
            updatedAt,
            mimeType: null,
            sourceKind: "SharedWithMeModule",
            sourceId: itemId);

        return dto with
        {
            ModuleId = item.ModuleId,
            EntityType = item.EntityType,
            SourceEntityId = item.EntityId,
            DeepLinkUrl = item.DeepLink,
            IconName = item.IconName,
        };
    }

    private async Task<FileNodeDto> CreateAdminSharedFolderRootDtoAsync(AdminSharedFolderDefinition definition, CancellationToken cancellationToken)
    {
        var childCount = await CountImmediateEntriesAsync(definition.SourcePath, cancellationToken);
        return CreateVirtualFolderDto(
            VirtualMountedNodeRegistry.GetAdminSharedFolderRootId(definition.Id),
            definition.DisplayName,
            DotNetCloudRootId,
            definition.CreatedByUserId,
            childCount,
            definition.UpdatedAt,
            isReadOnly: true,
            sourceKind: "AdminSharedFolder",
            sourceId: definition.Id,
            relativePath: string.Empty);
    }

    private async Task<IReadOnlyList<FileNodeDto>> ListAdminSharedFolderChildrenAsync(AdminSharedFolderDefinition definition, string relativePath, Guid parentId, CancellationToken cancellationToken)
    {
        var physicalPath = CombineMountedPhysicalPath(definition.SourcePath, relativePath);
        if (!Directory.Exists(physicalPath))
        {
            return [];
        }

        try
        {
            var directoryInfo = new DirectoryInfo(physicalPath);
            var entries = directoryInfo.EnumerateFileSystemInfos()
                .OrderBy(info => info is DirectoryInfo)
                .ThenBy(info => info.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();

            var result = new List<FileNodeDto>(entries.Count);
            var foundIds = new HashSet<Guid>(entries.Count);
            foreach (var entry in entries)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var entryRelativePath = string.IsNullOrEmpty(relativePath)
                    ? entry.Name
                    : $"{relativePath}/{entry.Name}";
                var isDirectory = entry is DirectoryInfo;
                var id = VirtualMountedNodeRegistry.GetMountedNodeId(definition.Id, entryRelativePath, isDirectory);
                foundIds.Add(id);
                await VirtualMountedNodeRegistry.RegisterAndPersistAsync(new VirtualMountedNodeDescriptor(id, definition.Id, entryRelativePath, isDirectory), _db, cancellationToken);

                var dto = await CreateMountedEntryDtoAsync(definition, entryRelativePath, isDirectory, parentId, cancellationToken);
                if (dto is not null)
                {
                    result.Add(dto);
                }
            }

            // Clean up stale entries for files/folders that were deleted from disk
            var pathPrefix = string.IsNullOrEmpty(relativePath) ? "" : relativePath + "/";
            var persistedEntries = await _db.MountedNodeEntries
                .AsNoTracking()
                .Where(e => e.SharedFolderId == definition.Id && e.RelativePath.StartsWith(pathPrefix))
                .ToListAsync(cancellationToken);

            var staleEntries = persistedEntries
                .Where(e => !e.RelativePath[pathPrefix.Length..].Contains('/') && !foundIds.Contains(e.Id))
                .ToList();

            if (staleEntries.Count > 0)
            {
                _db.MountedNodeEntries.RemoveRange(staleEntries);
                await _db.SaveChangesAsync(cancellationToken);
            }

            return result;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Failed to enumerate admin shared folder {SharedFolderId} at {SourcePath}", definition.Id, definition.SourcePath);
            return [];
        }
    }

    private async Task<FileNodeDto?> CreateMountedEntryDtoAsync(AdminSharedFolderDefinition definition, string relativePath, bool isDirectory, Guid parentId, CancellationToken cancellationToken)
    {
        var physicalPath = CombineMountedPhysicalPath(definition.SourcePath, relativePath);
        if (isDirectory)
        {
            if (!Directory.Exists(physicalPath))
            {
                return null;
            }

            var directoryInfo = new DirectoryInfo(physicalPath);
            return CreateVirtualFolderDto(
                VirtualMountedNodeRegistry.GetMountedNodeId(definition.Id, relativePath, isDirectory: true),
                directoryInfo.Name,
                parentId,
                definition.CreatedByUserId,
                await CountImmediateEntriesAsync(physicalPath, cancellationToken),
                directoryInfo.LastWriteTimeUtc,
                isReadOnly: true,
                sourceKind: "AdminSharedFolder",
                sourceId: definition.Id,
                relativePath: relativePath);
        }

        if (!File.Exists(physicalPath))
        {
            return null;
        }

        var fileInfo = new FileInfo(physicalPath);
        return CreateVirtualFileDto(
            VirtualMountedNodeRegistry.GetMountedNodeId(definition.Id, relativePath, isDirectory: false),
            fileInfo.Name,
            parentId,
            definition.CreatedByUserId,
            fileInfo.Length,
            fileInfo.LastWriteTimeUtc,
            mimeType: GetVirtualMimeType(fileInfo.Name),
            sourceKind: "AdminSharedFolder",
            sourceId: definition.Id,
            relativePath: relativePath);
    }

    private async Task<IReadOnlyList<AdminSharedFolderDefinition>> ListAccessibleAdminSharedFoldersAsync(CallerContext caller, CancellationToken cancellationToken)
    {
        // Fail closed: a resolver that is missing or returns no memberships grants nothing.
        // The previous fallback returned every enabled admin shared folder to any authenticated
        // user, which disclosed server-local directories scoped to specific groups.
        if (_shareAccessMembershipResolver is null)
        {
            _logger.LogWarning(
                "No share-access membership resolver is registered; admin shared folders are not accessible.");
            return [];
        }

        var memberships = await _shareAccessMembershipResolver.ResolveAsync(caller.UserId, cancellationToken);
        var groupIds = memberships.GroupIds;

        if (groupIds.Count == 0)
        {
            return [];
        }

        return await _db.AdminSharedFolders
            .AsNoTracking()
            .Where(definition => definition.IsEnabled && definition.Grants.Any(grant => groupIds.Contains(grant.GroupId)))
            .OrderBy(definition => definition.DisplayName)
            .ToListAsync(cancellationToken);
    }

    private async Task<AdminSharedFolderDefinition?> GetAccessibleAdminSharedFolderByIdAsync(Guid sharedFolderId, CallerContext caller, CancellationToken cancellationToken)
    {
        var definitions = await ListAccessibleAdminSharedFoldersAsync(caller, cancellationToken);
        return definitions.FirstOrDefault(definition => definition.Id == sharedFolderId);
    }

    private async Task<AdminSharedFolderDefinition?> GetAccessibleAdminSharedFolderByVirtualRootIdAsync(Guid nodeId, CallerContext caller, CancellationToken cancellationToken)
    {
        var definitions = await ListAccessibleAdminSharedFoldersAsync(caller, cancellationToken);
        return definitions.FirstOrDefault(definition => VirtualMountedNodeRegistry.GetAdminSharedFolderRootId(definition.Id) == nodeId);
    }

    private static Guid GetMountedNodeParentId(Guid sharedFolderId, string relativePath)
    {
        var normalized = VirtualMountedNodeRegistry.NormalizeRelativePath(relativePath);
        if (!normalized.Contains('/'))
        {
            return VirtualMountedNodeRegistry.GetAdminSharedFolderRootId(sharedFolderId);
        }

        var parentRelativePath = normalized[..normalized.LastIndexOf('/')];
        return VirtualMountedNodeRegistry.GetMountedNodeId(sharedFolderId, parentRelativePath, isDirectory: true);
    }

    private static void RegisterMountedAncestorDescriptors(Guid sharedFolderId, string relativePath)
    {
        var normalized = VirtualMountedNodeRegistry.NormalizeRelativePath(relativePath);
        if (string.IsNullOrEmpty(normalized) || !normalized.Contains('/'))
        {
            return;
        }

        var segments = normalized.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var currentPath = string.Empty;
        for (var index = 0; index < segments.Length - 1; index++)
        {
            currentPath = string.IsNullOrEmpty(currentPath)
                ? segments[index]
                : $"{currentPath}/{segments[index]}";

            var nodeId = VirtualMountedNodeRegistry.GetMountedNodeId(sharedFolderId, currentPath, isDirectory: true);
            VirtualMountedNodeRegistry.Register(new VirtualMountedNodeDescriptor(nodeId, sharedFolderId, currentPath, IsDirectory: true));
        }
    }

    private static string CombineMountedPhysicalPath(string sourcePath, string relativePath)
    {
        var root = Path.GetFullPath(sourcePath);
        if (string.IsNullOrWhiteSpace(relativePath))
        {
            return root;
        }

        var combined = Path.GetFullPath(Path.Combine(root, relativePath.Replace('/', Path.DirectorySeparatorChar)));
        var rootPrefix = root.EndsWith(Path.DirectorySeparatorChar)
            ? root
            : root + Path.DirectorySeparatorChar;

        // IndexOf on the full path, not StartsWith: the containment check must run on the same
        // resolved variable the filesystem call uses.
        if (!string.Equals(combined, root, StringComparison.Ordinal)
            && combined.IndexOf(rootPrefix, StringComparison.Ordinal) != 0)
        {
            throw new Core.Errors.ValidationException("RelativePath", "Mounted path escapes the configured shared-folder root.");
        }

        return combined;
    }

    private static async Task<int> CountImmediateEntriesAsync(string physicalPath, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!Directory.Exists(physicalPath))
        {
            return 0;
        }

        try
        {
            return new DirectoryInfo(physicalPath).EnumerateFileSystemInfos().Count();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    private static string? GetVirtualMimeType(string fileName)
    {
        return Path.GetExtension(fileName).ToLowerInvariant() switch
        {
            ".txt" or ".log" or ".ini" or ".cfg" or ".conf" or ".env" => "text/plain",
            ".md" or ".markdown" => "text/markdown",
            ".json" => "application/json",
            ".xml" => "application/xml",
            ".html" or ".htm" => "text/html",
            ".css" => "text/css",
            ".js" => "text/javascript",
            ".ts" => "text/typescript",
            ".cs" => "text/x-csharp",
            ".py" => "text/x-python",
            ".sh" or ".bash" => "text/x-shellscript",
            ".sql" => "text/x-sql",
            ".yaml" or ".yml" => "text/yaml",
            ".toml" => "text/toml",
            ".csv" => "text/csv",
            ".png" => "image/png",
            ".jpg" or ".jpeg" => "image/jpeg",
            ".gif" => "image/gif",
            ".webp" => "image/webp",
            ".svg" => "image/svg+xml",
            ".pdf" => "application/pdf",
            ".mp4" => "video/mp4",
            ".webm" => "video/webm",
            ".mp3" => "audio/mpeg",
            ".wav" => "audio/wav",
            ".flac" => "audio/flac",
            ".docx" => "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
            ".xlsx" => "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            ".pptx" => "application/vnd.openxmlformats-officedocument.presentationml.presentation",
            ".odt" => "application/vnd.oasis.opendocument.text",
            ".ods" => "application/vnd.oasis.opendocument.spreadsheet",
            ".odp" => "application/vnd.oasis.opendocument.presentation",
            _ => null,
        };
    }

    private static FileNodeDto CreateVirtualFolderDto(
        Guid id,
        string name,
        Guid? parentId,
        Guid ownerId,
        int childCount,
        DateTime updatedAt,
        bool isReadOnly,
        string sourceKind,
        Guid? sourceId = null,
        string? relativePath = null,
        string? iconName = null)
        => new()
        {
            Id = id,
            Name = name,
            NodeType = FileNodeType.Folder.ToString(),
            ParentId = parentId,
            OwnerId = ownerId,
            CurrentVersion = 1,
            CreatedAt = updatedAt,
            UpdatedAt = updatedAt,
            ChildCount = childCount,
            IsVirtual = true,
            IsReadOnly = isReadOnly,
            VirtualSourceKind = sourceKind,
            VirtualSourceId = sourceId,
            VirtualRelativePath = relativePath,
            IconName = iconName,
        };

    private static FileNodeDto CreateVirtualFileDto(
        Guid id,
        string name,
        Guid? parentId,
        Guid ownerId,
        long size,
        DateTime updatedAt,
        string? mimeType,
        string sourceKind,
        Guid? sourceId = null,
        string? relativePath = null)
        => new()
        {
            Id = id,
            Name = name,
            NodeType = FileNodeType.File.ToString(),
            MimeType = mimeType,
            Size = size,
            ParentId = parentId,
            OwnerId = ownerId,
            CurrentVersion = 1,
            CreatedAt = updatedAt,
            UpdatedAt = updatedAt,
            IsVirtual = true,
            IsReadOnly = true,
            VirtualSourceKind = sourceKind,
            VirtualSourceId = sourceId,
            VirtualRelativePath = relativePath,
        };

    private async Task<FileNodeDto> EnrichDtoAsync(FileNodeDto dto, CancellationToken cancellationToken)
    {
        if (_moduleFileAvailability is null || dto.IsVirtual)
        {
            return dto;
        }

        if (!string.IsNullOrWhiteSpace(dto.ModuleId))
        {
            var availability = await _moduleFileAvailability.ResolveAsync(
                dto.ModuleId,
                dto.MimeType,
                dto.ExternalId ?? string.Empty,
                cancellationToken);

            return dto with
            {
                ModuleAvailability = availability.State.ToString(),
                ModuleDisplayName = availability.ModuleName,
                ModuleAvailabilityMessage = availability.Message,
                ModuleOpenUrl = availability.IsOpenable ? availability.OpenUrl : null,
            };
        }

        if (!string.Equals(dto.NodeType, "File", StringComparison.Ordinal))
        {
            return dto;
        }

        var handler = await _moduleFileAvailability.FindHandlerAsync(
            dto.MimeType,
            dto.Name,
            dto.Id.ToString(),
            cancellationToken);

        return handler is null
            ? dto
            : dto with
            {
                OpenWithModuleId = handler.ModuleId,
                OpenWithModuleName = handler.ModuleName,
                OpenWithUrl = handler.OpenUrl,
            };
    }

    private async Task<List<FileNodeDto>> EnrichListAsync(IReadOnlyList<FileNodeDto> dtos, CancellationToken cancellationToken)
    {
        var result = new List<FileNodeDto>(dtos.Count);
        foreach (var dto in dtos)
        {
            result.Add(await EnrichDtoAsync(dto, cancellationToken));
        }

        return result;
    }

    private static FileNodeDto ToDto(FileNode node, int? childCount = null, long? totalSize = null) => new()
    {
        Id = node.Id,
        Name = node.Name,
        NodeType = node.NodeType.ToString(),
        MimeType = node.MimeType,
        ModuleId = node.ModuleId,
        ExternalId = node.ExternalId,
        Size = node.Size,
        TotalSize = totalSize ?? 0,
        ParentId = node.ParentId,
        OwnerId = node.OwnerId,
        CurrentVersion = node.CurrentVersion,
        IsFavorite = node.IsFavorite,
        ContentHash = node.ContentHash,
        CreatedAt = node.CreatedAt,
        UpdatedAt = node.UpdatedAt,
        CapturedAt = node.CapturedAtUtc,
        ChildCount = childCount ?? 0,
        Tags = node.Tags?.Select(t => new FileTagDto { Id = t.Id, Name = t.Name, Color = t.Color, CreatedAt = t.CreatedAt }).ToList() ?? [],
        PosixMode = node.PosixMode,
        PosixOwnerHint = node.PosixOwnerHint,
        LinkTarget = node.LinkTarget,
        IsReadOnly = node.IsReadOnly,
        IsDefaultContent = node.IsReadOnly
    };

    /// <summary>
    /// Validates that <paramref name="name"/> is safe to use on all target platforms.
    /// Throws <see cref="Core.Errors.ValidationException"/> when the name contains
    /// Windows-illegal characters or is a Windows reserved device name.
    /// </summary>
    /// <param name="name">The filename or folder name to validate.</param>
    /// <param name="options">Current <see cref="FileSystemOptions"/>.</param>
    internal static void ValidateFilenameCompatibility(string name, FileSystemOptions options)
    {
        if (!options.EnforceWindowsFilenameCompatibility)
            return;

        // Check for Windows-illegal characters (\ / : * ? " < > | and 0x00–0x1F control chars)
        foreach (var ch in name)
        {
            if (ch < 0x20 || WindowsIllegalChars.Contains(ch))
            {
                throw new Core.Errors.ValidationException(
                    "Name",
                    $"Filename '{name}' contains the character '{(ch < 0x20 ? $"\\x{(int)ch:X2}" : ch.ToString())}' " +
                    "which is not supported on Windows. Please rename the file or folder.");
            }
        }

        // Check for Windows reserved device names (base name without extension)
        var baseName = Path.GetFileNameWithoutExtension(name);
        if (WindowsReservedNames.Contains(baseName))
        {
            throw new Core.Errors.ValidationException(
                "Name",
                $"Filename '{name}' is a reserved device name on Windows ('{baseName}') and cannot be synced to Windows clients. Please choose a different name.");
        }
    }

    /// <inheritdoc />
    public async Task<string?> GetStoragePathAsync(Guid fileNodeId, CancellationToken cancellationToken = default)
    {
        return await _db.FileNodes.IgnoreQueryFilters()
            .Where(n => n.Id == fileNodeId && n.NodeType == FileNodeType.File)
            .Select(n => n.StoragePath)
            .FirstOrDefaultAsync(cancellationToken);
    }

}
