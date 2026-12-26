using DotNetCloud.Core.Capabilities;
using DotNetCloud.Core.DTOs.Media;

namespace DotNetCloud.Core.Services.ModuleApis;

/// <summary>
/// gRPC API client interface for the Files module.
/// </summary>
public interface IFilesApiClient
{
    /// <summary>
    /// Lists one folder of a user's files.
    /// </summary>
    /// <param name="ownerId">The acting user (from the verified assertion).</param>
    /// <param name="parentId">Folder to list; <see langword="null"/> lists the root for the scope.</param>
    /// <param name="page">One-based page number.</param>
    /// <param name="pageSize">Page size (the module caps it).</param>
    /// <param name="scope">
    /// <c>own</c> (default), <c>shared</c> or <c>visible</c>; resolved against the Files module's
    /// effective permissions.
    /// </param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The folder's children, or why they could not be read.</returns>
    Task<FileListResult> ListChildrenAsync(
        Guid ownerId,
        Guid? parentId,
        int page = 1,
        int pageSize = 200,
        string? scope = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Resolves metadata for one node in a user's Files tree.
    /// </summary>
    /// <param name="ownerId">The acting user; permissions are checked through shared access as well as ownership.</param>
    /// <param name="nodeId">The file or folder node id.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The node, or a not-found/failure result.</returns>
    Task<FileNodeResult> GetNodeAsync(
        Guid ownerId,
        Guid nodeId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Opens the current content of one of a user's files.
    /// </summary>
    /// <param name="ownerId">The user who owns the file.</param>
    /// <param name="nodeId">The file node.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The content stream, or why it could not be read. The caller owns the stream.</returns>
    Task<FileReadResult> OpenReadAsync(
        Guid ownerId,
        Guid nodeId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Stores content in a user's Files tree as a new file, or as a new version when a file with the
    /// same name already exists in the folder.
    /// </summary>
    /// <param name="ownerId">The user whose files receive the content.</param>
    /// <param name="parentId">Target folder; <see langword="null"/> stores in the user's root.</param>
    /// <param name="fileName">File name, already sanitized by the caller.</param>
    /// <param name="contentType">MIME type.</param>
    /// <param name="content">The bytes to store, read to the end.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The stored node, or why it could not be stored.</returns>
    Task<FileWriteResult> UploadFileAsync(
        Guid ownerId,
        Guid? parentId,
        string fileName,
        string contentType,
        Stream content,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Moves a node of a user's Files tree to that user's trash.
    /// </summary>
    /// <param name="ownerId">The acting user; permissions are checked through shared access as well as ownership.</param>
    /// <param name="nodeId">The node to remove.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The outcome, or why the node could not be removed.</returns>
    Task<FileDeleteResult> DeleteNodeAsync(
        Guid ownerId,
        Guid nodeId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Creates a folder in a user's Files tree.
    /// </summary>
    /// <param name="ownerId">The user whose files receive the folder.</param>
    /// <param name="parentId">Parent folder; <see langword="null"/> creates at the user's root.</param>
    /// <param name="name">Folder name, already sanitized by the caller.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The created folder, or why it could not be created.</returns>
    Task<FileWriteResult> CreateFolderAsync(
        Guid ownerId,
        Guid? parentId,
        string name,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Creates (or returns the existing) module-owned Files node referencing a module record.
    /// </summary>
    /// <param name="ownerId">The acting user; permissions are checked through shared access as well as ownership.</param>
    /// <param name="parentId">Parent folder; <see langword="null"/> creates at the root.</param>
    /// <param name="fileName">Display name.</param>
    /// <param name="contentType">MIME type.</param>
    /// <param name="moduleId">Owning module id (set by the core from the authenticated module).</param>
    /// <param name="externalId">The module's stable record id.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The created or existing node.</returns>
    Task<FileWriteResult> CreateModuleFileAsync(
        Guid ownerId,
        Guid? parentId,
        string fileName,
        string contentType,
        string moduleId,
        string externalId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Updates a module-owned Files node owned by <paramref name="moduleId"/>.
    /// </summary>
    /// <param name="ownerId">The acting user; permissions are checked through shared access as well as ownership.</param>
    /// <param name="nodeId">The node id.</param>
    /// <param name="moduleId">The owning module id.</param>
    /// <param name="fileName">New display name, or <see langword="null"/>.</param>
    /// <param name="contentType">New MIME type, or <see langword="null"/>.</param>
    /// <param name="externalId">New external id, or <see langword="null"/>.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The updated node or a not-found/failure result.</returns>
    Task<FileWriteResult> UpdateModuleFileAsync(
        Guid ownerId,
        Guid nodeId,
        string moduleId,
        string? fileName,
        string? contentType,
        string? externalId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Creates or updates a user, team or group share on a module-owned node.
    /// </summary>
    /// <param name="ownerId">The acting user, who must own the node.</param>
    /// <param name="nodeId">The module-owned node id.</param>
    /// <param name="moduleId">The owning module id.</param>
    /// <param name="shareType">Target kind.</param>
    /// <param name="sharedWithId">Target user, team or group id.</param>
    /// <param name="permission">Permission to grant.</param>
    /// <param name="expiresAt">Optional expiry.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The created or updated share.</returns>
    Task<FileShareResult> CreateModuleFileShareAsync(
        Guid ownerId,
        Guid nodeId,
        string moduleId,
        ModuleFileShareType shareType,
        Guid sharedWithId,
        ModuleFileSharePermission permission,
        DateTimeOffset? expiresAt,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Removes matching user, team or group shares from a module-owned node.
    /// </summary>
    /// <param name="ownerId">The acting user, who must own the node.</param>
    /// <param name="nodeId">The module-owned node id.</param>
    /// <param name="moduleId">The owning module id.</param>
    /// <param name="shareType">Target kind to remove.</param>
    /// <param name="sharedWithId">Target user, team or group id to remove.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The number of rows removed.</returns>
    Task<FileShareDeleteResult> DeleteModuleFileSharesAsync(
        Guid ownerId,
        Guid nodeId,
        string moduleId,
        ModuleFileShareType shareType,
        Guid sharedWithId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Lists one folder for the media-library source picker, including the virtual
    /// <c>_DotNetCloud</c> root and the admin shared mounts beneath it.
    /// </summary>
    /// <param name="ownerId">The user whose tree to list.</param>
    /// <param name="parentId">Folder to list; <see langword="null"/> lists the user's root.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The folder's sub-folders, or why they could not be read.</returns>
    Task<MediaFolderListResult> ListMediaFoldersAsync(
        Guid ownerId,
        Guid? parentId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Resolves one folder (owned or virtual) for the media-library source picker.
    /// </summary>
    /// <param name="ownerId">The user who owns or can reach the folder.</param>
    /// <param name="folderId">The folder node id.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The folder, or why it could not be read.</returns>
    Task<MediaFolderResult> GetMediaFolderAsync(
        Guid ownerId,
        Guid folderId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Scans virtual file nodes for media files matching the given media type.
    /// Returns discovered file candidates without performing indexing.
    /// </summary>
    /// <param name="sources">The media library sources to scan.</param>
    /// <param name="ownerId">User ID whose files to scan.</param>
    /// <param name="mediaType">Type of media to scan for: "Photos", "Music", "Video", or "All".</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Result with discovered file candidates.</returns>
    Task<MediaScanCandidatesResult> ScanMediaFoldersAsync(
        IReadOnlyCollection<MediaLibrarySource> sources,
        Guid ownerId,
        string mediaType,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Immediately provisions administrator-managed default content for a newly created user.
    /// Failures are reported, never thrown: account creation must not depend on this call.
    /// </summary>
    /// <param name="userId">The new user.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    Task<ProvisionUserDefaultsResult> ProvisionUserDefaultsAsync(
        Guid userId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Queues a convergence pass for a batch of users. Used by the start-up sweep and daily pass.
    /// </summary>
    /// <param name="userIds">Users to converge (the call is chunked internally).</param>
    /// <param name="allowDeletions">Whether the pass may delete content (automatic passes never do).</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    Task<EnqueueProvisioningResult> EnqueueProvisioningAsync(
        IReadOnlyCollection<Guid> userIds,
        bool allowDeletions = false,
        CancellationToken cancellationToken = default);
}
