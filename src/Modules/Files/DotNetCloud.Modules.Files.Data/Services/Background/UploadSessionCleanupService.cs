using System.Diagnostics;
using DotNetCloud.Core.Services;
using DotNetCloud.Modules.Files.Models;
using DotNetCloud.Modules.Files.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace DotNetCloud.Modules.Files.Data.Services.Background;

/// <summary>
/// Background service that periodically cleans up expired upload sessions and orphaned chunks.
/// Runs every hour.
/// </summary>
internal sealed class UploadSessionCleanupService : BackgroundService
{
    private const string ServiceName = "Upload Session Cleanup";
    private static readonly TimeSpan Interval = TimeSpan.FromHours(1);

    /// <summary>
    /// How long a finished (non-<see cref="UploadSessionStatus.InProgress"/>) session row is kept
    /// after it expires before the row itself is deleted. Clients may poll a completed session for a
    /// short while after the last chunk, so a grace window is required.
    /// </summary>
    private static readonly TimeSpan TerminalSessionRetention = TimeSpan.FromDays(7);

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<UploadSessionCleanupService> _logger;
    private readonly IBackgroundServiceTracker _tracker;

    public UploadSessionCleanupService(IServiceScopeFactory scopeFactory, ILogger<UploadSessionCleanupService> logger, IBackgroundServiceTracker tracker)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
        _tracker = tracker;
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Run immediately on startup
        await RunCycleAsync("initial", stoppingToken);

        using var timer = new PeriodicTimer(Interval);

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
        var quotaService = scope.ServiceProvider.GetRequiredService<IQuotaService>();
        var storageEngine = scope.ServiceProvider.GetRequiredService<IFileStorageEngine>();

        var now = DateTime.UtcNow;

        // Expire stale in-progress sessions and release reserved quota
        var expiredSessions = await db.UploadSessions
            .Where(s => s.Status == UploadSessionStatus.InProgress && s.ExpiresAt < now)
            .ToListAsync(cancellationToken);

        foreach (var session in expiredSessions)
        {
            session.Status = UploadSessionStatus.Expired;
            session.UpdatedAt = now;

            // Release the quota that was reserved for this expired session
            if (session.TotalSize > 0)
            {
                await quotaService.AdjustUsedBytesAsync(session.UserId, -session.TotalSize, cancellationToken);
            }
        }

        if (expiredSessions.Count > 0)
        {
            await db.SaveChangesAsync(cancellationToken);
            _logger.LogInformation("Expired {Count} stale upload sessions and released reserved quota", expiredSessions.Count);
        }

        // GC orphaned chunks: chunks with no file version references (ReferenceCount = 0)
        // These arise from sessions that were cancelled, expired, or had network failures
        // Also verify no actual FK references exist (guards against stale ReferenceCount)
        // A chunk is written with ReferenceCount = 0 and only counted when the upload completes.
        // Without this exclusion the hourly cycle deleted the chunks of any upload that ran longer
        // than the interval, and CompleteUpload then failed with "Missing N chunk(s)".
        var activeChunkHashes = await ActiveUploadChunks.LoadAsync(db, DateTime.UtcNow, cancellationToken);

        var orphanChunks = (await db.FileChunks
                .Where(c => c.ReferenceCount <= 0)
                .Where(c => !db.FileVersionChunks.Any(vc => vc.FileChunkId == c.Id))
                .ToListAsync(cancellationToken))
            .Where(c => !activeChunkHashes.Contains(c.ChunkHash))
            .ToList();

        if (orphanChunks.Count > 0)
        {
            // Row first, bytes second — see TrashCleanupService for why the old order could delete
            // a blob that an upload had just started referencing.
            db.FileChunks.RemoveRange(orphanChunks);
            try
            {
                await db.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateConcurrencyException)
            {
                _logger.LogDebug("Chunk GC had concurrency conflict (another service already cleaned some chunks)");
                return;
            }

            foreach (var chunk in orphanChunks)
            {
                // A concurrent upload of the same content can re-create the row and blob at the same
                // content-addressed path between the save above and this unlink. Re-check first.
                if (await db.FileChunks.AnyAsync(c => c.ChunkHash == chunk.ChunkHash, cancellationToken))
                {
                    continue;
                }

                try
                {
                    await storageEngine.DeleteAsync(chunk.StoragePath, cancellationToken);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Failed to delete orphan chunk storage at {Path}", chunk.StoragePath);
                }
            }

            _logger.LogInformation("Garbage-collected {Count} orphaned chunks from failed upload sessions", orphanChunks.Count);
        }

        // Purge finished session rows. Without this the table grows forever: every completed
        // upload leaves a row behind and nothing else ever deletes it.
        var purgeCutoff = now - TerminalSessionRetention;
        var staleSessions = await db.UploadSessions
            .Where(s => s.Status != UploadSessionStatus.InProgress && s.ExpiresAt < purgeCutoff)
            .ToListAsync(cancellationToken);

        if (staleSessions.Count > 0)
        {
            db.UploadSessions.RemoveRange(staleSessions);
            await db.SaveChangesAsync(cancellationToken);
            _logger.LogInformation(
                "Purged {Count} finished upload sessions that expired before {Cutoff:O} (retention {Days} days)",
                staleSessions.Count, purgeCutoff, TerminalSessionRetention.TotalDays);
        }
    }
}
