using DotNetCloud.Core.Authorization;
using DotNetCloud.Modules.Files.DTOs;

namespace DotNetCloud.Modules.Files.Services;

/// <summary>
/// Core file and folder operations: CRUD, tree navigation, move/copy, favorites.
/// </summary>
public interface IFileService
{
    /// <summary>Creates a new folder.</summary>
    Task<FileNodeDto> CreateFolderAsync(CreateFolderDto dto, CallerContext caller, CancellationToken cancellationToken = default);

    /// <summary>Gets a file or folder by ID.</summary>
    Task<FileNodeDto?> GetNodeAsync(Guid nodeId, CallerContext caller, CancellationToken cancellationToken = default);

    /// <summary>Lists children of a folder.</summary>
    Task<IReadOnlyList<FileNodeDto>> ListChildrenAsync(Guid folderId, CallerContext caller, CancellationToken cancellationToken = default);

    /// <summary>
    /// Lists the nodes visible to the caller for a scope: <c>own</c>, <c>shared</c> (user, team and
    /// group shares, folder inheritance, non-expired) or <c>visible</c> (own plus shared).
    /// </summary>
    /// <remarks>
    /// <c>shared</c> at the root lists the roots of shared subtrees and <c>shared</c> with a
    /// <c>parentId</c> browses inside an accessible shared folder; a folder the caller owns is
    /// rejected under <c>shared</c> (use <c>own</c> or <c>visible</c>).
    /// </remarks>
    Task<PagedResult<FileNodeDto>> ListVisibleAsync(
        CallerContext caller,
        Guid? parentId,
        string scope,
        int page,
        int pageSize,
        CancellationToken cancellationToken = default);

    /// <summary>Lists root-level nodes for the caller.</summary>
    Task<IReadOnlyList<FileNodeDto>> ListRootAsync(CallerContext caller, CancellationToken cancellationToken = default);

    /// <summary>
    /// Lists non-owned nodes the caller can access through team or group shares.
    /// This mounted-access view feeds the future <c>_DotNetCloud</c> shared root.
    /// </summary>
    Task<IReadOnlyList<FileNodeDto>> ListMountedAccessAsync(CallerContext caller, CancellationToken cancellationToken = default);

    /// <summary>Resolves a mounted admin shared-folder node from its source folder and relative path.</summary>
    Task<FileNodeDto?> ResolveMountedNodeAsync(Guid sharedFolderId, string? relativePath, CallerContext caller, CancellationToken cancellationToken = default);

    /// <summary>Renames a file or folder.</summary>
    Task<FileNodeDto> RenameAsync(Guid nodeId, RenameNodeDto dto, CallerContext caller, CancellationToken cancellationToken = default);

    /// <summary>Moves a file or folder to a new parent.</summary>
    Task<FileNodeDto> MoveAsync(Guid nodeId, MoveNodeDto dto, CallerContext caller, CancellationToken cancellationToken = default);

    /// <summary>Copies a file or folder to a new parent. Null target means root.</summary>
    Task<FileNodeDto> CopyAsync(Guid nodeId, Guid? targetParentId, CallerContext caller, CancellationToken cancellationToken = default);

    /// <summary>Soft-deletes a file or folder (moves to trash).</summary>
    Task DeleteAsync(Guid nodeId, CallerContext caller, CancellationToken cancellationToken = default);

    /// <summary>
    /// Creates (or returns the existing) module-owned file node referencing a module record.
    /// </summary>
    Task<FileNodeDto> CreateModuleFileAsync(CreateModuleFileDto dto, CallerContext caller, CancellationToken cancellationToken = default);

    /// <summary>
    /// Updates a module-owned file node's name, MIME type or external id.
    /// </summary>
    Task<FileNodeDto> UpdateModuleFileAsync(Guid nodeId, UpdateModuleFileDto dto, CallerContext caller, CancellationToken cancellationToken = default);

    /// <summary>Toggles the favorite status of a node.</summary>
    Task<FileNodeDto> ToggleFavoriteAsync(Guid nodeId, CallerContext caller, CancellationToken cancellationToken = default);

    /// <summary>Lists the caller's favorite nodes.</summary>
    Task<IReadOnlyList<FileNodeDto>> ListFavoritesAsync(CallerContext caller, CancellationToken cancellationToken = default);

    /// <summary>Searches for files and folders by name.</summary>
    Task<PagedResult<FileNodeDto>> SearchAsync(string query, int page, int pageSize, CallerContext caller, CancellationToken cancellationToken = default);

    /// <summary>Lists the most recently updated files for the caller.</summary>
    Task<IReadOnlyList<FileNodeDto>> ListRecentAsync(int count, CallerContext caller, CancellationToken cancellationToken = default);

    /// <summary>
    /// Returns the content-addressable storage path for a file node, or <c>null</c>
    /// if the node does not exist or is not a file. Internal/server-side use only.
    /// </summary>
    Task<string?> GetStoragePathAsync(Guid fileNodeId, CancellationToken cancellationToken = default);
}
