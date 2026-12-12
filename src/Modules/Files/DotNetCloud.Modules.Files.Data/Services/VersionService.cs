using DotNetCloud.Core.Authorization;
using DotNetCloud.Core.Errors;
using DotNetCloud.Core.Events;
using DotNetCloud.Modules.Files.DTOs;
using DotNetCloud.Modules.Files.Events;
using DotNetCloud.Modules.Files.Models;
using DotNetCloud.Modules.Files.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SharePermission = DotNetCloud.Modules.Files.Models.SharePermission;

namespace DotNetCloud.Modules.Files.Data.Services;

/// <summary>
/// Manages file version history.
/// </summary>
internal sealed class VersionService : IVersionService
{
    private readonly FilesDbContext _db;
    private readonly IEventBus _eventBus;
    private readonly ILogger<VersionService> _logger;
    private readonly IPermissionService _permissions;
    private readonly IFileVersioningSettingsProvider _versioningSettings;
    private readonly ISyncChangeNotifier _syncNotifier;
    private readonly IFileStorageEngine? _storageEngine;

    public VersionService(
        FilesDbContext db,
        IEventBus eventBus,
        ILogger<VersionService> logger,
        IPermissionService permissions,
        IFileVersioningSettingsProvider versioningSettings,
        ISyncChangeNotifier syncNotifier,
        IFileStorageEngine? storageEngine = null)
    {
        _db = db;
        _eventBus = eventBus;
        _logger = logger;
        _permissions = permissions;
        _versioningSettings = versioningSettings;
        _syncNotifier = syncNotifier;
        _storageEngine = storageEngine;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<FileVersionDto>> ListVersionsAsync(Guid fileNodeId, CallerContext caller, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(caller);

        await _permissions.RequirePermissionAsync(fileNodeId, caller, SharePermission.Read, cancellationToken);

        // Default content deliberately keeps no history: a single current version is replaced in
        // place when the administrator publishes an update.
        var isDefaultContent = await _db.FileNodes
            .AsNoTracking()
            .Where(n => n.Id == fileNodeId)
            .Select(n => n.IsReadOnly)
            .FirstOrDefaultAsync(cancellationToken);

        if (isDefaultContent)
            return [];

        return await _db.FileVersions
            .AsNoTracking()
            .Where(v => v.FileNodeId == fileNodeId)
            .OrderByDescending(v => v.VersionNumber)
            .Select(v => new FileVersionDto
            {
                Id = v.Id,
                VersionNumber = v.VersionNumber,
                Size = v.Size,
                ContentHash = v.ContentHash,
                MimeType = v.MimeType,
                CreatedByUserId = v.CreatedByUserId,
                CreatedAt = v.CreatedAt,
                Label = v.Label
            })
            .ToListAsync(cancellationToken);
    }

    /// <inheritdoc />
    public async Task<FileVersionDto?> GetVersionAsync(Guid versionId, CallerContext caller, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(caller);

        var version = await _db.FileVersions
            .AsNoTracking()
            .FirstOrDefaultAsync(v => v.Id == versionId, cancellationToken);

        if (version is not null)
            await _permissions.RequirePermissionAsync(version.FileNodeId, caller, SharePermission.Read, cancellationToken);

        return version is null ? null : ToDto(version);
    }

    /// <inheritdoc />
    public async Task<FileVersionDto> RestoreVersionAsync(Guid fileNodeId, Guid versionId, CallerContext caller, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(caller);

        var node = await _db.FileNodes.FindAsync([fileNodeId], cancellationToken)
            ?? throw new NotFoundException("FileNode", fileNodeId);

        await _permissions.RequirePermissionAsync(fileNodeId, caller, SharePermission.ReadWrite, cancellationToken);

        if (node.IsReadOnly)
            throw new FileReadOnlyException("restore-version");

        if (node.NodeType != FileNodeType.File)
            throw new Core.Errors.InvalidOperationException("Cannot restore versions on a folder.");

        var sourceVersion = await _db.FileVersions
            .FirstOrDefaultAsync(v => v.Id == versionId && v.FileNodeId == fileNodeId, cancellationToken)
            ?? throw new NotFoundException("FileVersion", versionId);

        // Create a new version pointing to the same content
        node.CurrentVersion++;
        node.ContentHash = sourceVersion.ContentHash;
        node.StoragePath = sourceVersion.StoragePath;
        node.Size = sourceVersion.Size;
        node.UpdatedAt = DateTime.UtcNow;

        // A restore is a server-originated content change: clear the device stamp so it is not
        // suppressed as "self-origin" on the device that last uploaded the file, then stamp the
        // owner's sync sequence so cursor-based clients download the restored content.
        node.OriginatingDeviceId = null;
        await SyncCursorHelper.AssignNextSequenceAsync(_db, node, node.OwnerId, _syncNotifier, cancellationToken);

        var newVersion = new FileVersion
        {
            FileNodeId = fileNodeId,
            VersionNumber = node.CurrentVersion,
            Size = sourceVersion.Size,
            ContentHash = sourceVersion.ContentHash,
            StoragePath = sourceVersion.StoragePath,
            MimeType = sourceVersion.MimeType,
            CreatedByUserId = caller.UserId,
            Label = $"Restored from v{sourceVersion.VersionNumber}",
            IsChunked = sourceVersion.IsChunked
        };
        _db.FileVersions.Add(newVersion);

        // Copy chunk mappings and increment refcounts — but only for chunked versions. Whole-file
        // versions share the blob at StoragePath directly, so no mappings are copied.
        if (sourceVersion.IsChunked)
        {
            var sourceChunks = await _db.FileVersionChunks
                .Where(vc => vc.FileVersionId == sourceVersion.Id)
                .ToListAsync(cancellationToken);

            foreach (var sc in sourceChunks)
            {
                _db.FileVersionChunks.Add(new FileVersionChunk
                {
                    FileVersionId = newVersion.Id,
                    FileChunkId = sc.FileChunkId,
                    SequenceIndex = sc.SequenceIndex
                });

                await ChunkReferenceHelper.IncrementAsync(_db, sc.FileChunkId, cancellationToken);
            }
        }

        await _db.SaveChangesAsync(cancellationToken);

        // A restore records a new version too, so the policy applies here as well.
        var retentionOptions = await _versioningSettings.GetAsync(cancellationToken);
        var retention = await VersionRetentionEnforcer.ApplyAsync(_db, fileNodeId, retentionOptions, cancellationToken);
        if (retention.PrunedCount > 0)
        {
            await _db.SaveChangesAsync(cancellationToken);
        }

        // Reap the blobs of any pruned whole-file versions that nothing else references.
        if (_storageEngine is not null)
        {
            foreach (var prunedPath in retention.PrunedWholeFilePaths)
                await WholeFileBlobCleanup.DeleteIfUnreferencedAsync(_db, _storageEngine, prunedPath, cancellationToken);
        }

        _logger.LogInformation("File {FileNodeId} restored to version {SourceVersion} as v{NewVersion} by {UserId}",
            fileNodeId, sourceVersion.VersionNumber, newVersion.VersionNumber, caller.UserId);

        await _eventBus.PublishAsync(new FileVersionRestoredEvent
        {
            EventId = Guid.CreateVersion7(),
            CreatedAt = DateTime.UtcNow,
            FileNodeId = fileNodeId,
            FileName = node.Name,
            SourceVersionId = sourceVersion.Id,
            SourceVersionNumber = sourceVersion.VersionNumber,
            NewVersionNumber = newVersion.VersionNumber,
            RestoredByUserId = caller.UserId
        }, caller, cancellationToken);

        return ToDto(newVersion);
    }

    /// <inheritdoc />
    public async Task<FileVersionDto> LabelVersionAsync(Guid versionId, string label, CallerContext caller, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(caller);

        var version = await _db.FileVersions
            .FirstOrDefaultAsync(v => v.Id == versionId, cancellationToken)
            ?? throw new NotFoundException("FileVersion", versionId);

        await _permissions.RequirePermissionAsync(version.FileNodeId, caller, SharePermission.ReadWrite, cancellationToken);

        version.Label = label;

        await _db.SaveChangesAsync(cancellationToken);

        return ToDto(version);
    }

    /// <inheritdoc />
    public async Task DeleteVersionAsync(Guid versionId, CallerContext caller, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(caller);

        var version = await _db.FileVersions
            .FirstOrDefaultAsync(v => v.Id == versionId, cancellationToken)
            ?? throw new NotFoundException("FileVersion", versionId);

        await _permissions.RequirePermissionAsync(version.FileNodeId, caller, SharePermission.Full, cancellationToken);

        // Ensure this is not the only version
        var versionCount = await _db.FileVersions
            .CountAsync(v => v.FileNodeId == version.FileNodeId, cancellationToken);

        if (versionCount <= 1)
            throw new Core.Errors.InvalidOperationException("Cannot delete the only remaining version of a file.");

        // The newest version is the file's current content: downloads resolve the highest version
        // number, so deleting it silently serves older content and lets its unique chunks be reaped.
        var newestVersionId = await _db.FileVersions
            .Where(v => v.FileNodeId == version.FileNodeId)
            .OrderByDescending(v => v.VersionNumber)
            .Select(v => v.Id)
            .FirstOrDefaultAsync(cancellationToken);

        if (newestVersionId == versionId)
            throw new Core.Errors.InvalidOperationException(
                "Cannot delete the current (newest) version of a file. Upload a new version or restore an older one instead.");

        // Decrement refcounts on chunks
        var versionChunks = await _db.FileVersionChunks
            .Where(vc => vc.FileVersionId == versionId)
            .ToListAsync(cancellationToken);

        foreach (var vc in versionChunks)
        {
            await ChunkReferenceHelper.DecrementAsync(_db, vc.FileChunkId, cancellationToken);
        }

        _db.FileVersionChunks.RemoveRange(versionChunks);
        _db.FileVersions.Remove(version);

        await _db.SaveChangesAsync(cancellationToken);

        _logger.LogInformation("Version {VersionId} (v{VersionNumber}) deleted by {UserId}",
            versionId, version.VersionNumber, caller.UserId);
    }

    /// <inheritdoc />
    public async Task<int> DeleteAllVersionsAsync(Guid fileNodeId, CallerContext caller, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(caller);

        var node = await _db.FileNodes.FindAsync([fileNodeId], cancellationToken)
            ?? throw new NotFoundException("FileNode", fileNodeId);

        await _permissions.RequirePermissionAsync(fileNodeId, caller, SharePermission.Full, cancellationToken);

        if (node.NodeType != FileNodeType.File)
            throw new Core.Errors.InvalidOperationException("Cannot delete versions on a folder.");

        // Newest first: the newest version is the content the file currently serves, so it is
        // always kept — its chunk mappings are what the live file points at.
        var versions = await _db.FileVersions
            .Where(v => v.FileNodeId == fileNodeId)
            .OrderByDescending(v => v.VersionNumber)
            .ToListAsync(cancellationToken);

        if (versions.Count <= 1)
            return 0;

        var obsolete = versions.Skip(1).ToList();

        foreach (var version in obsolete)
        {
            // Decrement refcounts on chunks before removing the version's mappings.
            var versionChunks = await _db.FileVersionChunks
                .Where(vc => vc.FileVersionId == version.Id)
                .ToListAsync(cancellationToken);

            foreach (var versionChunk in versionChunks)
            {
                await ChunkReferenceHelper.DecrementAsync(_db, versionChunk.FileChunkId, cancellationToken);
            }

            _db.FileVersionChunks.RemoveRange(versionChunks);
            _db.FileVersions.Remove(version);
        }

        await _db.SaveChangesAsync(cancellationToken);

        _logger.LogInformation("Deleted {Count} past version(s) of file {FileNodeId} by {UserId}",
            obsolete.Count, fileNodeId, caller.UserId);

        return obsolete.Count;
    }

    /// <inheritdoc />
    public async Task<FileVersionDto?> GetVersionByNumberAsync(Guid fileNodeId, int versionNumber, CallerContext caller, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(caller);

        var version = await _db.FileVersions
            .AsNoTracking()
            .FirstOrDefaultAsync(v => v.FileNodeId == fileNodeId && v.VersionNumber == versionNumber, cancellationToken);

        if (version is not null)
            await _permissions.RequirePermissionAsync(fileNodeId, caller, SharePermission.Read, cancellationToken);

        return version is null ? null : ToDto(version);
    }

    private static FileVersionDto ToDto(FileVersion v) => new()
    {
        Id = v.Id,
        VersionNumber = v.VersionNumber,
        Size = v.Size,
        ContentHash = v.ContentHash,
        MimeType = v.MimeType,
        CreatedByUserId = v.CreatedByUserId,
        CreatedAt = v.CreatedAt,
        Label = v.Label
    };
}
