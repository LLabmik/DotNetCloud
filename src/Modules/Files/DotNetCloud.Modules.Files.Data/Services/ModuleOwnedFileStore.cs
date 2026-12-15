using DotNetCloud.Core.Modules.FileHandlers;
using Microsoft.EntityFrameworkCore;

namespace DotNetCloud.Modules.Files.Data.Services;

/// <summary>
/// Files-module implementation of the module-owned node lifecycle store used by module uninstall.
/// </summary>
internal sealed class ModuleOwnedFileStore : IModuleOwnedFileStore
{
    private readonly FilesDbContext _db;

    /// <summary>Initializes a new instance of the <see cref="ModuleOwnedFileStore"/> class.</summary>
    public ModuleOwnedFileStore(FilesDbContext db)
    {
        _db = db;
    }

    /// <inheritdoc />
    public Task<int> CountAsync(string moduleId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(moduleId))
        {
            return Task.FromResult(0);
        }

        return _db.FileNodes
            .IgnoreQueryFilters()
            .CountAsync(node => node.ModuleId == moduleId, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<int> RemoveAsync(string moduleId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(moduleId))
        {
            return 0;
        }

        var nodes = await _db.FileNodes
            .IgnoreQueryFilters()
            .Where(node => node.ModuleId == moduleId)
            .ToListAsync(cancellationToken);

        if (nodes.Count == 0)
        {
            return 0;
        }

        _db.FileNodes.RemoveRange(nodes);
        await _db.SaveChangesAsync(cancellationToken);
        return nodes.Count;
    }
}
