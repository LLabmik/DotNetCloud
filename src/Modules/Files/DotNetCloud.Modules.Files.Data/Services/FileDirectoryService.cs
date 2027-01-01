using DotNetCloud.Core.Capabilities;
using DotNetCloud.Core.Authorization;
using DotNetCloud.Modules.Files.Models;
using DotNetCloud.Modules.Files.Services;
using Microsoft.EntityFrameworkCore;

namespace DotNetCloud.Modules.Files.Data.Services;

/// <summary>
/// Implements <see cref="IFileDirectory"/> providing read-only file directory access
/// backed by the Files module database and storage engine.
/// </summary>
/// <remarks>
/// Visibility is resolved through <see cref="IFileService"/> / <see cref="IPermissionService"/>:
/// own nodes, direct user shares, team and group shares, folder inheritance and expiry all follow
/// the same rule the Files UI uses. Every "no access" answer is indistinguishable from
/// "does not exist" (null / empty), so no existence oracle is exposed.
/// </remarks>
public sealed class FileDirectoryService : IFileDirectory
{
    private readonly FilesDbContext _db;
    private readonly IDownloadService _downloadService;
    private readonly IFileService _fileService;

    /// <summary>
    /// Initializes a new instance of <see cref="FileDirectoryService"/>.
    /// </summary>
    public FileDirectoryService(
        FilesDbContext db,
        IDownloadService downloadService,
        IFileService fileService)
    {
        _db = db;
        _downloadService = downloadService;
        _fileService = fileService;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<FileNodeInfo>> ListChildrenAsync(
        Guid userId,
        Guid? parentId,
        FileListScope scope = FileListScope.Own,
        CancellationToken cancellationToken = default)
    {
        if (scope == FileListScope.Own)
        {
            // Virtual root: return the synthetic DotNetCloudRoot folder
            if (parentId is null)
            {
                return
                [
                    new FileNodeInfo
                    {
                        Id = VirtualMountedNodeRegistry.DotNetCloudRootId,
                        Name = "My Files",
                        NodeType = "Folder",
                        Size = 0
                    }
                ];
            }

            // User clicked into DotNetCloudRoot: return real root-level files
            if (parentId == VirtualMountedNodeRegistry.DotNetCloudRootId)
            {
                return await QueryChildrenAsync(userId, null, cancellationToken);
            }

            // Real folder: return its children
            return await QueryChildrenAsync(userId, parentId, cancellationToken);
        }

        var caller = new CallerContext(userId, Array.Empty<string>(), CallerType.User);

        try
        {
            if (parentId.HasValue)
            {
                // Permission-checked: own folder, shared folder or folder inherited from a share.
                var children = await _fileService.ListChildrenAsync(parentId.Value, caller, cancellationToken);
                return children.Select(ToInfo).ToList();
            }

            var shared = (await _fileService.ListSharedWithMeAsync(caller, cancellationToken))
                .Select(ToInfo)
                .ToList();

            if (scope == FileListScope.Shared)
            {
                return shared;
            }

            var own = await QueryChildrenAsync(userId, null, cancellationToken);
            return VisibleFileListing.Merge(own, shared, n => n.Id, n => n.NodeType, n => n.Name);
        }
        catch (DotNetCloud.Core.Errors.ForbiddenException)
        {
            return [];
        }
        catch (DotNetCloud.Core.Errors.NotFoundException)
        {
            return [];
        }
    }

    private async Task<List<FileNodeInfo>> QueryChildrenAsync(
        Guid userId, Guid? parentId, CancellationToken cancellationToken)
    {
        var query = _db.FileNodes
            .AsNoTracking()
            .Where(n => n.OwnerId == userId && !n.IsDeleted);

        if (parentId.HasValue)
            query = query.Where(n => n.ParentId == parentId.Value);
        else
            query = query.Where(n => n.ParentId == null);

        return await query
            .OrderBy(n => n.NodeType == FileNodeType.Folder ? 0 : 1)
            .ThenBy(n => n.Name)
            .Select(n => new FileNodeInfo
            {
                Id = n.Id,
                Name = n.Name,
                NodeType = n.NodeType == FileNodeType.Folder ? "Folder"
                    : n.NodeType == FileNodeType.SymbolicLink ? "SymbolicLink"
                    : "File",
                MimeType = n.MimeType,
                ModuleId = n.ModuleId,
                ExternalId = n.ExternalId,
                Size = n.Size,
                ParentId = n.ParentId
            })
            .ToListAsync(cancellationToken);
    }

    /// <inheritdoc />
    public async Task<FileNodeInfo?> GetFileInfoAsync(
        Guid userId, Guid fileNodeId, CancellationToken cancellationToken = default)
    {
        // Handle virtual root
        if (fileNodeId == VirtualMountedNodeRegistry.DotNetCloudRootId)
        {
            return new FileNodeInfo
            {
                Id = fileNodeId,
                Name = "My Files",
                NodeType = "Folder",
                Size = 0
            };
        }

        // Permission-based lookup: own, ancestor-owned, or shared (user/team/group/inherited).
        var caller = new CallerContext(userId, Array.Empty<string>(), CallerType.User);
        var node = await _fileService.GetNodeAsync(fileNodeId, caller, cancellationToken);
        return node is null ? null : ToInfo(node);
    }

    /// <inheritdoc />
    public async Task<Stream?> OpenReadAsync(
        Guid userId, Guid fileNodeId, CancellationToken cancellationToken = default)
    {
        // Virtual root and folders are not readable
        if (fileNodeId == VirtualMountedNodeRegistry.DotNetCloudRootId)
            return null;

        var node = await _db.FileNodes
            .AsNoTracking()
            .FirstOrDefaultAsync(n => n.Id == fileNodeId && !n.IsDeleted && n.NodeType == FileNodeType.File,
                cancellationToken);

        if (node is null || node.IsModuleOwned)
            return null;

        try
        {
            // DownloadCurrentAsync enforces SharePermission.Read through IPermissionService.
            var caller = new CallerContext(userId, Array.Empty<string>(), CallerType.User);
            return await _downloadService.DownloadCurrentAsync(fileNodeId, caller, cancellationToken);
        }
        catch
        {
            return null;
        }
    }

    private static FileNodeInfo ToInfo(DotNetCloud.Modules.Files.DTOs.FileNodeDto node) => new()
    {
        Id = node.Id,
        Name = node.Name,
        NodeType = node.NodeType,
        MimeType = node.MimeType,
        ModuleId = node.ModuleId,
        ExternalId = node.ExternalId,
        Size = node.Size,
        ParentId = node.ParentId,
        UpdatedAt = node.UpdatedAt == default ? null : new DateTimeOffset(DateTime.SpecifyKind(node.UpdatedAt, DateTimeKind.Utc)),
    };
}
