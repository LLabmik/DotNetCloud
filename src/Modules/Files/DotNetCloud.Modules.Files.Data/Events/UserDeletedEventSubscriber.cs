using DotNetCloud.Core.Events;
using DotNetCloud.Modules.Files.Models;
using DotNetCloud.Modules.Files.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace DotNetCloud.Modules.Files.Data.Events;

/// <summary>
/// Handles <see cref="UserDeletedEvent"/> by cleaning up all Files module data
/// associated with the deleted user: quota, sync devices, sync counters,
/// upload sessions, file nodes, and physical file storage.
/// </summary>
/// <remarks>
/// This subscriber is critical for demo mode auto-cleanup but also serves
/// general user deletion scenarios. Chunk cleanup is content-address aware:
/// chunks still referenced by other users' files are preserved.
/// </remarks>
public sealed class UserDeletedEventSubscriber : IEventHandler<UserDeletedEvent>
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<UserDeletedEventSubscriber> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="UserDeletedEventSubscriber"/> class.
    /// </summary>
    public UserDeletedEventSubscriber(
        IServiceScopeFactory scopeFactory,
        ILogger<UserDeletedEventSubscriber> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task HandleAsync(UserDeletedEvent @event, CancellationToken cancellationToken = default)
    {
        _logger.LogInformation(
            "Cleaning up Files data for deleted user {UserId}",
            @event.UserId);

        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FilesDbContext>();
        var storageEngine = scope.ServiceProvider.GetRequiredService<IFileStorageEngine>();

        var userId = @event.UserId;

        try
        {
            // ── Step 1: Collect storage paths before deleting FileNodes ──
            var storagePaths = await db.FileNodes
                .Where(f => f.OwnerId == userId && f.StoragePath != null)
                .Select(f => f.StoragePath!)
                .Distinct()
                .ToListAsync(cancellationToken);

            // Whole-file media blobs are referenced by FileVersion.StoragePath; collect them too so
            // the sweep in step 7 considers (and preserves or reclaims) them correctly.
            var versionStoragePaths = await db.FileVersions
                .Where(v => !v.IsChunked && v.StoragePath != null && v.FileNode!.OwnerId == userId)
                .Select(v => v.StoragePath)
                .Distinct()
                .ToListAsync(cancellationToken);

            foreach (var path in versionStoragePaths)
            {
                if (!storagePaths.Contains(path))
                    storagePaths.Add(path);
            }

            // Chunked files are the default for non-media content. Their bytes are referenced
            // through FileVersionChunks, not through the paths collected above, so they must be
            // gathered here — after the nodes are gone there is no way to find them again.
            var userChunkIds = await (
                from vc in db.FileVersionChunks
                join v in db.FileVersions on vc.FileVersionId equals v.Id
                join n in db.FileNodes on v.FileNodeId equals n.Id
                where n.OwnerId == userId
                select vc.FileChunkId)
                .Distinct()
                .ToListAsync(cancellationToken);

            _logger.LogDebug(
                "Found {Count} distinct storage paths for user {UserId}",
                storagePaths.Count,
                userId);

            // ── Step 2: Delete FileNode records owned by the user ──
            var deletedFileCount = await db.FileNodes
                .Where(f => f.OwnerId == userId)
                .ExecuteDeleteAsync(cancellationToken);

            _logger.LogInformation(
                "Deleted {Count} FileNode records for user {UserId}",
                deletedFileCount,
                userId);

            // ── Step 3: Delete FileQuota ──
            var deletedQuotaCount = await db.FileQuotas
                .Where(q => q.UserId == userId)
                .ExecuteDeleteAsync(cancellationToken);

            _logger.LogDebug(
                "Deleted {Count} FileQuota records for user {UserId}",
                deletedQuotaCount,
                userId);

            // ── Step 3b: Delete default-content tracking and queue rows ──
            // Without this, a user id that is ever reused could inherit another account's
            // "RemovedByUser" tombstones (and never receive starter content).
            await db.UserDefaultContentItems
                .Where(i => i.UserId == userId)
                .ExecuteDeleteAsync(cancellationToken);

            await db.UserContentProvisioning
                .Where(p => p.UserId == userId)
                .ExecuteDeleteAsync(cancellationToken);

            // ── Step 4: Delete SyncDevice records ──
            var deletedDeviceCount = await db.SyncDevices
                .Where(d => d.UserId == userId)
                .ExecuteDeleteAsync(cancellationToken);

            _logger.LogDebug(
                "Deleted {Count} SyncDevice records for user {UserId}",
                deletedDeviceCount,
                userId);

            // ── Step 5: Delete UserSyncCounter ──
            var deletedCounterCount = await db.UserSyncCounters
                .Where(c => c.UserId == userId)
                .ExecuteDeleteAsync(cancellationToken);

            _logger.LogDebug(
                "Deleted {Count} UserSyncCounter records for user {UserId}",
                deletedCounterCount,
                userId);

            // ── Step 6: Delete ChunkedUploadSession records owned by this user ──
            // Sessions carry the user id, so this is one statement instead of loading every
            // session in the system and querying once per row.
            var deletedSessionCount = await db.UploadSessions
                .Where(s => s.UserId == userId)
                .ExecuteDeleteAsync(cancellationToken);

            _logger.LogDebug(
                "Deleted {Count} orphaned ChunkedUploadSession records for user {UserId}",
                deletedSessionCount,
                userId);

            // ── Step 7: Clean up physical files (content-address aware) ──
            foreach (var storagePath in storagePaths)
            {
                // Check if any remaining FileNode references this storage path
                var stillReferenced = await db.FileNodes
                    .AnyAsync(f => f.StoragePath == storagePath, cancellationToken);

                if (!stillReferenced)
                {
                    try
                    {
                        // Delete from disk; storage engine may throw if path is malformed
                        await storageEngine.DeleteAsync(storagePath, cancellationToken);
                        _logger.LogDebug(
                            "Deleted unreferenced chunk: {StoragePath}",
                            storagePath);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(
                            ex,
                            "Failed to delete chunk {StoragePath} for user {UserId}",
                            storagePath,
                            userId);
                    }
                }
                else
                {
                    _logger.LogDebug(
                        "Chunk {StoragePath} is still referenced by other files; preserving",
                        storagePath);
                }
            }

            // ── Step 8: Reclaim chunked content ──
            // Chunks are content-addressed and may still be referenced by other users' files, so
            // each one is checked before deletion; otherwise the byte count is corrected.
            if (userChunkIds.Count > 0)
            {
                var userChunks = await db.FileChunks
                    .Where(c => userChunkIds.Contains(c.Id))
                    .ToListAsync(cancellationToken);

                foreach (var chunk in userChunks)
                {
                    var remainingRefs = await db.FileVersionChunks
                        .CountAsync(vc => vc.FileChunkId == chunk.Id, cancellationToken);

                    if (remainingRefs > 0)
                    {
                        chunk.ReferenceCount = remainingRefs;
                        continue;
                    }

                    try
                    {
                        await storageEngine.DeleteAsync(chunk.StoragePath, cancellationToken);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "Failed to delete chunk {StoragePath} for user {UserId}",
                            chunk.StoragePath, userId);
                        continue;
                    }

                    db.FileChunks.Remove(chunk);
                }

                await db.SaveChangesAsync(cancellationToken);
            }

            _logger.LogInformation(
                "Completed Files cleanup for deleted user {UserId}: {FileCount} files, " +
                "{QuotaCount} quotas, {DeviceCount} devices, {PathCount} storage paths checked",
                userId,
                deletedFileCount,
                deletedQuotaCount,
                deletedDeviceCount,
                storagePaths.Count);
        }
        catch (Exception ex)
        {
            _logger.LogError(
                ex,
                "Error cleaning up Files data for deleted user {UserId}",
                userId);
            // Don't rethrow — handler isolation: failure in one subscriber
            // should not affect other subscribers.
        }
    }
}
