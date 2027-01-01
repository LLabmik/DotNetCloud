using DotNetCloud.Modules.Files.DTOs;

namespace DotNetCloud.Modules.Files.Services;

/// <summary>
/// Combines the caller's own root nodes with the nodes shared with them into one "visible"
/// listing. Shared by the capability path (<c>FileDirectoryService</c>) and the gRPC path
/// (<c>FilesGrpcService</c>) so the two can never disagree about de-duplication or ordering.
/// </summary>
public static class VisibleFileListing
{
    /// <summary>
    /// Merges own and shared nodes, de-duplicated by id (the own node wins), folders first and then
    /// by name (case-insensitive).
    /// </summary>
    /// <typeparam name="T">Node shape (for example <see cref="FileNodeDto"/>).</typeparam>
    /// <param name="own">Nodes owned by the caller.</param>
    /// <param name="shared">Nodes shared with the caller.</param>
    /// <param name="id">Reads the node id.</param>
    /// <param name="nodeType">Reads the node type (<c>Folder</c>, <c>File</c>, …).</param>
    /// <param name="name">Reads the display name.</param>
    /// <returns>The merged, ordered listing.</returns>
    public static List<T> Merge<T>(
        IEnumerable<T> own,
        IEnumerable<T> shared,
        Func<T, Guid> id,
        Func<T, string> nodeType,
        Func<T, string> name)
    {
        ArgumentNullException.ThrowIfNull(own);
        ArgumentNullException.ThrowIfNull(shared);
        ArgumentNullException.ThrowIfNull(id);
        ArgumentNullException.ThrowIfNull(nodeType);
        ArgumentNullException.ThrowIfNull(name);

        var byId = new Dictionary<Guid, T>();
        foreach (var node in own)
        {
            byId[id(node)] = node;
        }

        foreach (var node in shared)
        {
            byId.TryAdd(id(node), node);
        }

        return byId.Values
            .OrderBy(node => string.Equals(nodeType(node), "Folder", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ThenBy(name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>
    /// Merges own and shared <see cref="FileNodeDto"/> nodes, de-duplicated by id, folders first
    /// and then by name (case-insensitive).
    /// </summary>
    /// <param name="own">Nodes owned by the caller.</param>
    /// <param name="shared">Nodes shared with the caller.</param>
    /// <returns>The merged, ordered listing.</returns>
    public static List<FileNodeDto> Merge(IEnumerable<FileNodeDto> own, IEnumerable<FileNodeDto> shared)
        => Merge(own, shared, node => node.Id, node => node.NodeType, node => node.Name);
}
