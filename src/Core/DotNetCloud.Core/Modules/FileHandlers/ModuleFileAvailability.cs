namespace DotNetCloud.Core.Modules.FileHandlers;

/// <summary>
/// Availability of a module-owned Files node, computed from the current installation state rather
/// than from a stored MIME type string.
/// </summary>
public enum ModuleFileAvailabilityState
{
    /// <summary>The owning module is installed, enabled and declares a matching file handler.</summary>
    Available,

    /// <summary>The owning module is not installed (for example after an uninstall that retained data).</summary>
    ModuleNotInstalled,

    /// <summary>The owning module is installed but disabled.</summary>
    ModuleDisabled,

    /// <summary>The owning module is enabled but its process is not running.</summary>
    ModuleStopped,

    /// <summary>The owning module is active but its manifest no longer declares a handler for this file type.</summary>
    HandlerUnavailable,
}

/// <summary>
/// The resolved availability of a module-owned Files node.
/// </summary>
public sealed record ModuleFileAvailability
{
    /// <summary>Gets the availability state.</summary>
    public required ModuleFileAvailabilityState State { get; init; }

    /// <summary>Gets the owning module id, when one was stored on the node.</summary>
    public string? ModuleId { get; init; }

    /// <summary>Gets the human-readable module display name.</summary>
    public string? ModuleName { get; init; }

    /// <summary>
    /// Gets the core shell URL that opens the referenced record when <see cref="State"/> is
    /// <see cref="ModuleFileAvailabilityState.Available"/>; otherwise <see langword="null"/>.
    /// </summary>
    public string? OpenUrl { get; init; }

    /// <summary>Gets a user-safe explanation / install hint when the node cannot be opened.</summary>
    public string? Message { get; init; }

    /// <summary>Gets a value indicating whether the "Open" action is currently safe to offer.</summary>
    public bool IsOpenable =>
        State == ModuleFileAvailabilityState.Available && !string.IsNullOrWhiteSpace(OpenUrl);
}

/// <summary>
/// A module file handler resolved from an active, installed module manifest.
/// </summary>
public sealed record ModuleFileHandlerMatch
{
    /// <summary>Gets the owning module id.</summary>
    public required string ModuleId { get; init; }

    /// <summary>Gets the human-readable module display name.</summary>
    public required string ModuleName { get; init; }

    /// <summary>Gets the MIME type the handler declares.</summary>
    public required string MimeType { get; init; }

    /// <summary>Gets the core shell URL to open the referenced record.</summary>
    public required string OpenUrl { get; init; }
}

/// <summary>
/// Resolves file-handler availability from the currently installed, enabled module manifests.
/// </summary>
/// <remarks>
/// Never resolve a handler from a stored MIME type alone: the handler exists only while the module
/// that declared it is installed, enabled and active. When it is not, the node remains visible with
/// an explicit availability state and install/enable hint instead of a dead "Open" link.
/// </remarks>
public interface IModuleFileAvailabilityResolver
{
    /// <summary>
    /// Resolves whether a module-owned node can be opened right now.
    /// </summary>
    /// <param name="moduleId">The owning module id stored on the node.</param>
    /// <param name="mimeType">The node MIME type.</param>
    /// <param name="externalId">The module record identifier stored on the node.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The availability state, hint and (when openable) core open URL.</returns>
    Task<ModuleFileAvailability> ResolveAsync(
        string moduleId,
        string? mimeType,
        string externalId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Finds an active handler for an ordinary (byte-backed) file, such as an exported
    /// <c>.whiteboard.json</c> scene. Only handlers that opt in to plain file-node ids are returned.
    /// </summary>
    /// <param name="mimeType">The file MIME type, when known.</param>
    /// <param name="fileName">The display name, used for extension matching.</param>
    /// <param name="fileNodeId">The ordinary file node id passed as the handler's external id.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The matching handler, or <see langword="null"/> when none is active.</returns>
    Task<ModuleFileHandlerMatch?> FindHandlerAsync(
        string? mimeType,
        string? fileName,
        string fileNodeId,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Core-side storage operations for module-owned Files nodes during module lifecycle changes.
/// </summary>
/// <remarks>
/// Implemented by the Files module data layer. The core calls it when a module is uninstalled so
/// the retention decision lives beside the node rows rather than in an admin endpoint.
/// </remarks>
public interface IModuleOwnedFileStore
{
    /// <summary>Counts module-owned nodes (including trashed ones) for a module.</summary>
    /// <param name="moduleId">The module id.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The number of rows referencing the module.</returns>
    Task<int> CountAsync(string moduleId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Permanently removes every module-owned node referencing the module.
    /// </summary>
    /// <param name="moduleId">The module id.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The number of rows removed.</returns>
    Task<int> RemoveAsync(string moduleId, CancellationToken cancellationToken = default);
}
