using System.Diagnostics;
using DotNetCloud.Core.Authorization;
using DotNetCloud.Core.Events;
using DotNetCloud.Core.Services;
using DotNetCloud.Modules.Files.Events;
using DotNetCloud.Modules.Files.Models;
using DotNetCloud.Modules.Files.Options;
using DotNetCloud.Modules.Files.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace DotNetCloud.Modules.Files.Data.Services.Background;

/// <summary>
/// Background service that auto-purges trash items older than the configured retention period
/// and garbage-collects unreferenced chunks.
/// </summary>
internal sealed class TrashCleanupService : BackgroundService
{
    private const string ServiceName = "Trash Cleanup";
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<TrashCleanupService> _logger;
    private readonly IBackgroundServiceTracker _tracker;
    private readonly TrashRetentionOptions _options;

    public TrashCleanupService(IServiceScopeFactory scopeFactory, ILogger<TrashCleanupService> logger, IOptions<TrashRetentionOptions> options, IBackgroundServiceTracker tracker)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
        _tracker = tracker;
        _options = options.Value;
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Run immediately on startup
        await RunCycleAsync("initial", stoppingToken);

        using var timer = new PeriodicTimer(_options.CleanupInterval);

        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            await RunCycleAsync("scheduled", stoppingToken);
        }
    }

    private async Task RunCycleAsync(string trigger, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        _tracker.RecordRunStarting(ServiceName);
        try
        {
            _logger.LogInformation("{Service} cycle starting ({Trigger})", ServiceName, trigger);
            await CleanupAsync(ct);
            sw.Stop();
            _tracker.RecordRun(ServiceName, DateTimeOffset.UtcNow, sw.Elapsed, success: true);
            _logger.LogInformation("{Service} cycle completed in {Elapsed:F1}s", ServiceName, sw.Elapsed.TotalSeconds);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            sw.Stop();
            _tracker.RecordRun(ServiceName, DateTimeOffset.UtcNow, sw.Elapsed, success: false, message: ex.Message);
            _logger.LogError(ex, "Error during {Service}", ServiceName);
        }
    }

    internal async Task CleanupAsync(CancellationToken cancellationToken)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<FilesDbContext>();
        var storageEngine = scope.ServiceProvider.GetRequiredService<IFileStorageEngine>();
        var orgResolver = scope.ServiceProvider.GetService<IUserOrganizationResolver>();
        var quotaService = scope.ServiceProvider.GetService<IQuotaService>();
        var eventBus = scope.ServiceProvider.GetService<IEventBus>();

        // Skip if retention is disabled
        if (_options.RetentionDays > 0 || _options.OrganizationOverrides.Count > 0)
        {
            var globalCutoff = _options.RetentionDays > 0
                ? DateTime.UtcNow - TimeSpan.FromDays(_options.RetentionDays)
                : (DateTime?)null;

            // Get all deleted items (we'll filter per-org retention in memory)
            var allTrash = await db.FileNodes
                .IgnoreQueryFilters()
                .Where(n => n.IsDeleted && n.DeletedAt.HasValue)
                .ToListAsync(cancellationToken);

            if (allTrash.Count == 0)
                goto ChunkGC;

            // Starter content is intentionally exempt from retention: a user-deleted template file
            // stays recoverable until they restore, purge it explicitly, or empty the trash.
            // Ancestor folders are protected too, so a purge can never take tracked files with it.
            var protectedIds = await DefaultContentTracking.GetProtectedNodeIdsAsync(db, cancellationToken);
            if (protectedIds.Count > 0)
            {
                allTrash = allTrash.Where(n => !protectedIds.Contains(n.Id)).ToList();
                if (allTrash.Count == 0)
                    goto ChunkGC;
            }

            // Resolve per-org overrides if any are configured
            IReadOnlyDictionary<Guid, Guid>? userOrgs = null;
            if (_options.OrganizationOverrides.Count > 0 && orgResolver is not null)
            {
                var ownerIds = allTrash.Select(n => n.OwnerId).Distinct();
                userOrgs = await orgResolver.GetOrganizationIdsAsync(ownerIds, cancellationToken);
            }

            var expiredTrash = new List<FileNode>();
            foreach (var node in allTrash)
            {
                var retentionDays = _options.RetentionDays;

                // Check for per-org override
                if (userOrgs is not null &&
                    userOrgs.TryGetValue(node.OwnerId, out var orgId) &&
                    _options.OrganizationOverrides.TryGetValue(orgId, out var orgRetention))
                {
                    retentionDays = orgRetention;
                }

                if (retentionDays <= 0)
                    continue;

                var cutoff = DateTime.UtcNow - TimeSpan.FromDays(retentionDays);
                if (node.DeletedAt!.Value < cutoff)
                    expiredTrash.Add(node);
            }

            if (expiredTrash.Count > 0)
            {
                var candidateBlobPaths = new List<string>();
                foreach (var node in expiredTrash)
                {
                    candidateBlobPaths.AddRange(await PermanentDeleteNodeAsync(db, node, cancellationToken));
                }

                // The interactive delete path clears starter-content tombstones and releases
                // quota; retention must do the same or a user stays "full" after their trash
                // was emptied for them.
                await DefaultContentTracking.MarkPurgedAsync(
                    db, expiredTrash.Select(n => n.Id).ToList(), cancellationToken);

                await db.SaveChangesAsync(cancellationToken);

                var purgedBytesByOwner = expiredTrash
                    .Where(n => n.NodeType == FileNodeType.File)
                    .GroupBy(n => n.OwnerId)
                    .ToDictionary(g => g.Key, g => g.Sum(n => n.Size));

                if (quotaService is not null)
                {
                    foreach (var (ownerId, purgedBytes) in purgedBytesByOwner)
                    {
                        await quotaService.AdjustUsedBytesAsync(ownerId, -purgedBytes, cancellationToken);
                        await quotaService.RecomputeExemptionAsync(ownerId, cancellationToken);
                    }
                }

                if (eventBus is not null)
                {
                    foreach (var node in expiredTrash)
                    {
                        await eventBus.PublishAsync(new FileDeletedEvent
                        {
                            EventId = Guid.CreateVersion7(),
                            CreatedAt = DateTime.UtcNow,
                            FileNodeId = node.Id,
                            FileName = node.Name,
                            DeletedByUserId = node.DeletedByUserId ?? node.OwnerId,
                            IsPermanent = true
                        }, new CallerContext(node.OwnerId, [], CallerType.System), cancellationToken);
                    }
                }

                _logger.LogInformation("Auto-purged {Count} trash items (global retention: {Days} days, {OrgOverrides} org overrides)",
                    expiredTrash.Count, _options.RetentionDays, _options.OrganizationOverrides.Count);

                // Reap whole-file media blobs once the version/node rows are gone.
                foreach (var path in candidateBlobPaths.Distinct(StringComparer.Ordinal))
                    await WholeFileBlobCleanup.DeleteIfUnreferencedAsync(db, storageEngine, path, cancellationToken);
            }
        }

    ChunkGC:

        // GC unreferenced chunks (check both ReferenceCount AND actual FK references)
        var orphanChunks = await db.FileChunks
            .Where(c => c.ReferenceCount <= 0)
            .Where(c => !db.FileVersionChunks.Any(vc => vc.FileChunkId == c.Id))
            .ToListAsync(cancellationToken);

        foreach (var chunk in orphanChunks)
        {
            try
            {
                await storageEngine.DeleteAsync(chunk.StoragePath, cancellationToken);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to delete orphan chunk storage at {Path}", chunk.StoragePath);
            }

            db.FileChunks.Remove(chunk);
        }

        if (orphanChunks.Count > 0)
        {
            try
            {
                await db.SaveChangesAsync(cancellationToken);
                _logger.LogInformation("Garbage-collected {Count} unreferenced chunks", orphanChunks.Count);
            }
            catch (DbUpdateConcurrencyException)
            {
                // Another service (e.g. UploadSessionCleanup) already deleted some of these chunks
                _logger.LogDebug("Chunk GC had concurrency conflict (another service already cleaned some chunks)");
            }
        }
    }

    private static async Task<List<string>> PermanentDeleteNodeAsync(FilesDbContext db, FileNode node, CancellationToken cancellationToken)
    {
        // Candidate whole-file blob paths to reap after the rows are deleted.
        var candidateBlobPaths = new List<string>();

        // Delete related data
        var shares = await db.FileShares.Where(s => s.FileNodeId == node.Id).ToListAsync(cancellationToken);
        db.FileShares.RemoveRange(shares);

        var tags = await db.FileTags.Where(t => t.FileNodeId == node.Id).ToListAsync(cancellationToken);
        db.FileTags.RemoveRange(tags);

        var comments = await db.FileComments.IgnoreQueryFilters().Where(c => c.FileNodeId == node.Id).ToListAsync(cancellationToken);
        db.FileComments.RemoveRange(comments);

        var versions = await db.FileVersions.Where(v => v.FileNodeId == node.Id).ToListAsync(cancellationToken);
        foreach (var version in versions)
        {
            var versionChunks = await db.FileVersionChunks.Where(vc => vc.FileVersionId == version.Id).ToListAsync(cancellationToken);
            foreach (var vc in versionChunks)
            {
                await ChunkReferenceHelper.DecrementAsync(db, vc.FileChunkId, cancellationToken);
            }
            db.FileVersionChunks.RemoveRange(versionChunks);

            if (!version.IsChunked && !string.IsNullOrEmpty(version.StoragePath))
                candidateBlobPaths.Add(version.StoragePath);
        }
        db.FileVersions.RemoveRange(versions);

        if (!string.IsNullOrEmpty(node.StoragePath))
            candidateBlobPaths.Add(node.StoragePath);

        db.FileNodes.Remove(node);

        return candidateBlobPaths;
    }
}
