namespace DotNetCloud.Core.Modules.Ui;

/// <summary>
/// A manifest-declared embedded view resolved from an active, installed module.
/// </summary>
public sealed record ResolvedModuleEmbed
{
    /// <summary>Gets the owning module id.</summary>
    public required string ModuleId { get; init; }

    /// <summary>Gets the human-readable module display name.</summary>
    public required string ModuleName { get; init; }

    /// <summary>Gets the embed id declared in the manifest.</summary>
    public required string EmbedId { get; init; }

    /// <summary>Gets the expanded, rooted module-relative path (for example <c>/embed/board-1</c>).</summary>
    public required string Path { get; init; }

    /// <summary>Gets the default rendered height in CSS pixels.</summary>
    public int DefaultHeight { get; init; } = 480;

    /// <summary>Gets a value indicating whether the embed is read-only.</summary>
    public bool ReadOnly { get; init; } = true;
}

/// <summary>
/// Resolves the embed contract (<c>manifest.embeds</c>) against the currently active modules.
/// </summary>
public interface IModuleEmbedResolver
{
    /// <summary>
    /// Resolves a specific embed by module id and embed id.
    /// </summary>
    /// <param name="moduleId">The module that owns the embed.</param>
    /// <param name="embedId">The manifest embed id.</param>
    /// <param name="resourceId">The resource id substituted into the embed path.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The resolved embed, or <see langword="null"/> when the module is not active or declares no such embed.</returns>
    Task<ResolvedModuleEmbed?> ResolveAsync(
        string moduleId,
        string embedId,
        string resourceId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Finds an active embed by one of its match tokens.
    /// </summary>
    /// <param name="match">The match token from rich content (for example <c>whiteboard</c>).</param>
    /// <param name="resourceId">The resource id substituted into the embed path.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The resolved embed, or <see langword="null"/> when no active module matches.</returns>
    Task<ResolvedModuleEmbed?> FindByMatchAsync(
        string match,
        string resourceId,
        CancellationToken cancellationToken = default);
}
