namespace DotNetCloud.Core.Capabilities;

/// <summary>
/// Lets a module store a file in the acting user's Files tree.
/// </summary>
/// <remarks>
/// <para>
/// <b>Capability tier:</b> Restricted — the install requires an explicit grant, and every call also
/// requires the user's consent to the <c>files:write</c> scope.
/// </para>
/// <para>
/// <b>A narrow write surface.</b> This is not a filesystem: it creates content the user asked to
/// keep (a downloaded attachment, an exported report), creates one folder for that content, and
/// moves a node the module itself owns into the user's Files trash. Renaming, moving and sharing
/// stay with the Files module's own UI. Deletion is recoverable — the Files module soft-deletes the
/// node and the user can restore it — and every call is scoped to the acting user, so a module can
/// never reach another account's tree.
/// </para>
/// <para>
/// <b>No caller-supplied identity.</b> The user is taken from the verified end-user assertion on the
/// call; a module can never pass a user id. Reading files is <see cref="IFileDirectory"/>.
/// </para>
/// </remarks>
public interface IFileWriter : ICapabilityInterface
{
    /// <summary>
    /// Saves content into a folder of the acting user's files.
    /// </summary>
    /// <param name="parentId">Target folder; <see langword="null"/> saves into the user's root.</param>
    /// <param name="fileName">File name. The core sanitizes it and the Files module stores it as given.</param>
    /// <param name="contentType">MIME type of the content.</param>
    /// <param name="content">The bytes to store; read to the end.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The created node, or a new version of the existing file with that name.</returns>
    Task<FileNodeInfo> SaveAsync(
        Guid? parentId,
        string fileName,
        string contentType,
        Stream content,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Moves one of the acting user's files or folders to their Files trash.
    /// </summary>
    /// <param name="nodeId">The node to remove.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>
    /// <see langword="true"/> when the node was removed; <see langword="false"/> when it does not
    /// exist or belongs to another account.
    /// </returns>
    /// <remarks>
    /// The node is soft-deleted, exactly as the Files UI deletes it, so the user can restore it. A
    /// module should only pass ids it obtained for the acting user in the first place.
    /// </remarks>
    Task<bool> DeleteAsync(Guid nodeId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Creates a folder in the acting user's files.
    /// </summary>
    /// <param name="parentId">Parent folder; <see langword="null"/> creates at the user's root.</param>
    /// <param name="name">Folder name. The core reduces it to one path segment.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The created folder node.</returns>
    Task<FileNodeInfo> CreateFolderAsync(
        Guid? parentId,
        string name,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Creates (or returns the existing) module-owned Files node referencing a record in the
    /// calling module. No bytes are stored in Files; the node stores <c>{ moduleId, externalId,
    /// mimeType }</c> so Files can show it and deep-link its "Open" action to the module.
    /// </summary>
    /// <param name="parentId">Parent folder; <see langword="null"/> creates at the user's root.</param>
    /// <param name="fileName">Display name shown in Files (sanitized by the core).</param>
    /// <param name="contentType">MIME type declared by the module's manifest file handler.</param>
    /// <param name="externalId">The module's stable identifier for the referenced record.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The stable module-owned file node.</returns>
    /// <remarks>
    /// The module id is taken from the authenticated module identity and cannot be supplied by the
    /// caller. Calling again with the same owner, module and external id returns the same node id.
    /// </remarks>
    Task<FileNodeInfo> CreateModuleFileAsync(
        Guid? parentId,
        string fileName,
        string contentType,
        string externalId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Updates the display name, MIME type or external id of a node this module owns.
    /// </summary>
    /// <param name="nodeId">The module-owned node id.</param>
    /// <param name="fileName">New display name, or <see langword="null"/> to keep the current one.</param>
    /// <param name="contentType">New MIME type, or <see langword="null"/> to keep the current one.</param>
    /// <param name="externalId">New external id, or <see langword="null"/> to keep the current one.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The updated node, or <see langword="null"/> when the node does not exist or is not owned by this module.</returns>
    Task<FileNodeInfo?> UpdateModuleFileAsync(
        Guid nodeId,
        string? fileName = null,
        string? contentType = null,
        string? externalId = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Creates (or updates) a user, team or group Files share on a module-owned node owned by the
    /// acting user. Requires <c>files:write</c> consent. The node must belong to the calling module
    /// and to the acting user; unknown or foreign nodes are answered not-found.
    /// </summary>
    /// <param name="nodeId">The module-owned node id.</param>
    /// <param name="shareType">Target kind (user, team or group).</param>
    /// <param name="sharedWithId">Target user, team or group id.</param>
    /// <param name="permission">Permission to grant.</param>
    /// <param name="expiresAt">Optional expiry; <see langword="null"/> means no expiry.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The created or updated share.</returns>
    Task<ModuleFileShareInfo> CreateModuleFileShareAsync(
        Guid nodeId,
        ModuleFileShareType shareType,
        Guid sharedWithId,
        ModuleFileSharePermission permission = ModuleFileSharePermission.Read,
        DateTimeOffset? expiresAt = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Removes matching user, team or group Files shares from a module-owned node owned by the
    /// acting user. Requires <c>files:write</c> consent.
    /// </summary>
    /// <param name="nodeId">The module-owned node id.</param>
    /// <param name="shareType">Target kind to remove.</param>
    /// <param name="sharedWithId">Target user, team or group id to remove.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The number of share rows removed; 0 when none matched or the node is not owned.</returns>
    Task<int> DeleteModuleFileSharesAsync(
        Guid nodeId,
        ModuleFileShareType shareType,
        Guid sharedWithId,
        CancellationToken cancellationToken = default);
}
