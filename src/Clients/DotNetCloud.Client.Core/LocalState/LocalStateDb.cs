using System.Collections.Concurrent;
using System.Data;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace DotNetCloud.Client.Core.LocalState;

/// <summary>
/// EF Core SQLite implementation of <see cref="ILocalStateDb"/>.
/// A separate DbContext instance is created per operation to support concurrent access.
/// </summary>
public sealed class LocalStateDb : ILocalStateDb
{
    private readonly ILogger<LocalStateDb> _logger;

    // Tracks db paths that were recreated from scratch due to corruption during the last InitializeAsync call.
    private readonly ConcurrentDictionary<string, bool> _resetPaths = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Initializes a new <see cref="LocalStateDb"/>.</summary>
    public LocalStateDb(ILogger<LocalStateDb> logger)
    {
        _logger = logger;
    }

    /// <inheritdoc/>
    public async Task InitializeAsync(string dbPath, CancellationToken cancellationToken = default)
    {
        // Verify write access up front. A state.db restored from a backup/copy keeps the Windows
        // Read-only attribute, and a folder whose permissions deny the current user fails the same
        // way: SQLite opens the file for reading and every later write dies with SQLITE_READONLY
        // (error 8) — surfaced much later as "An error occurred while saving the entity changes".
        // Failing here (outside the corruption handling below) keeps the healthy database intact
        // and reports the real cause at startup.
        EnsureStateDbWritable(dbPath);

        var isCorrupt = false;

        try
        {
            await using var ctx = CreateContext(dbPath);
            await ctx.Database.EnsureCreatedAsync(cancellationToken);
            await RunSchemaEvolutionAsync(dbPath, cancellationToken);

            // Integrity check via raw ADO.NET to avoid interfering with EF connection state
            using var conn = new SqliteConnection(BuildConnectionString(dbPath));
            await conn.OpenAsync(cancellationToken);
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "PRAGMA integrity_check;";
            var integrityResult = (string?)await cmd.ExecuteScalarAsync(cancellationToken);

            if (!string.Equals(integrityResult, "ok", StringComparison.OrdinalIgnoreCase))
            {
                isCorrupt = true;
                _logger.LogError(
                    "SQLite integrity check returned '{Result}' for database at {DbPath}. Archiving and recreating.",
                    integrityResult, dbPath);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            isCorrupt = true;
            _logger.LogError(ex, "Failed to open or verify local state DB at {DbPath}. Treating as corrupt.", dbPath);
        }

        if (isCorrupt)
        {
            // Release all SQLite connection pool handles to allow file rename on Windows
            SqliteConnection.ClearAllPools();

            var timestamp = DateTime.UtcNow.ToString("yyyyMMddHHmmss");
            RenameIfExists(dbPath, $"{dbPath}.corrupt.{timestamp}");
            RenameIfExists($"{dbPath}-wal", $"{dbPath}-wal.corrupt.{timestamp}");
            RenameIfExists($"{dbPath}-shm", $"{dbPath}-shm.corrupt.{timestamp}");

            _resetPaths[dbPath] = true;

            await using var freshCtx = CreateContext(dbPath);
            await freshCtx.Database.EnsureCreatedAsync(cancellationToken);

            _logger.LogInformation(
                "Fresh local state DB created at {DbPath}. Corrupt files archived with .corrupt.{Timestamp} suffix. Full resync required.",
                dbPath, timestamp);
        }
        else
        {
            _resetPaths.TryRemove(dbPath, out _);
            _logger.LogDebug("Local state DB initialized at {DbPath}.", dbPath);
        }
    }

    /// <inheritdoc/>
    public bool WasRecentlyReset(string dbPath) => _resetPaths.ContainsKey(dbPath);

    /// <inheritdoc/>
    public async Task CheckpointWalAsync(string dbPath, CancellationToken cancellationToken = default)
    {
        await using var ctx = CreateContext(dbPath);
        await ctx.Database.ExecuteSqlRawAsync("PRAGMA wal_checkpoint(TRUNCATE);", cancellationToken);
        _logger.LogDebug("WAL checkpoint completed for {DbPath}.", dbPath);
    }

    // ── File Records ────────────────────────────────────────────────────────

    /// <inheritdoc/>
    public async Task<LocalFileRecord?> GetFileRecordAsync(string dbPath, string localPath, CancellationToken cancellationToken = default)
    {
        await using var ctx = CreateContext(dbPath);
        return await ctx.FileRecords.FirstOrDefaultAsync(r => r.LocalPath == localPath, cancellationToken);
    }

    /// <inheritdoc/>
    public async Task<LocalFileRecord?> GetFileRecordByNodeIdAsync(string dbPath, Guid nodeId, CancellationToken cancellationToken = default)
    {
        await using var ctx = CreateContext(dbPath);
        return await ctx.FileRecords.FirstOrDefaultAsync(r => r.NodeId == nodeId, cancellationToken);
    }

    /// <inheritdoc/>
    public async Task UpsertFileRecordAsync(string dbPath, LocalFileRecord record, CancellationToken cancellationToken = default)
    {
        // Two writers can race on the same LocalPath: placeholder seeding and the remote-change
        // loop both look the row up, see nothing, and insert — the loser dies with
        // "UNIQUE constraint failed: FileRecords.LocalPath". Retry once: the winning row is now
        // there, so the second attempt takes the update branch instead of inserting.
        const int maxAttempts = 2;
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await using var ctx = CreateContext(dbPath);
                var existing = await ctx.FileRecords.FirstOrDefaultAsync(r => r.LocalPath == record.LocalPath, cancellationToken);
                if (existing is null)
                {
                    ctx.FileRecords.Add(record);
                }
                else
                {
                    existing.NodeId = record.NodeId;
                    existing.ContentHash = record.ContentHash;
                    existing.LastSyncedAt = record.LastSyncedAt;
                    existing.LocalModifiedAt = record.LocalModifiedAt;
                    existing.SyncStateTag = record.SyncStateTag;
                    existing.PosixMode = record.PosixMode;
                    existing.LinkTarget = record.LinkTarget;
                    existing.HydrationState = record.HydrationState;
                    existing.FileSize = record.FileSize;
                }

                await ctx.SaveChangesAsync(cancellationToken);
                return;
            }
            catch (DbUpdateException ex) when (attempt < maxAttempts && IsTransientWriteConflict(ex))
            {
                _logger.LogDebug(
                    ex, "Concurrent upsert for {LocalPath}; retrying once.", record.LocalPath);
            }
        }
    }

    /// <summary>
    /// Returns <see langword="true"/> for the SQLite write conflicts an upsert can recover from by
    /// retrying once: a UNIQUE violation (error 19 — a concurrent writer inserted the same row) or
    /// a busy database (error 5).
    /// </summary>
    private static bool IsTransientWriteConflict(DbUpdateException ex) =>
        ex.InnerException is SqliteException { SqliteErrorCode: 19 or 5 };

    /// <inheritdoc/>
    public async Task<IReadOnlyList<LocalFileRecord>> GetAllFileRecordsAsync(string dbPath, CancellationToken cancellationToken = default)
    {
        await using var ctx = CreateContext(dbPath);
        return await ctx.FileRecords.ToListAsync(cancellationToken);
    }

    /// <inheritdoc/>
    public async Task<IReadOnlySet<string>> GetPendingUploadPathsAsync(string dbPath, CancellationToken cancellationToken = default)
    {
        await using var ctx = CreateContext(dbPath);
        var paths = await ctx.PendingOperations
            .Where(r => r.OperationType == "Upload" && r.LocalPath != null)
            .Select(r => r.LocalPath!)
            .ToListAsync(cancellationToken);
        return new HashSet<string>(paths, StringComparer.OrdinalIgnoreCase);
    }

    /// <inheritdoc/>
    public async Task<IReadOnlySet<Guid>> GetPendingDeleteNodeIdsAsync(string dbPath, CancellationToken cancellationToken = default)
    {
        await using var ctx = CreateContext(dbPath);
        var nodeIds = await ctx.PendingOperations
            .Where(r => r.OperationType == "Delete" && r.NodeId != null)
            .Select(r => r.NodeId!.Value)
            .ToListAsync(cancellationToken);
        return new HashSet<Guid>(nodeIds);
    }

    /// <inheritdoc/>
    public async Task RemoveFileRecordAsync(string dbPath, string localPath, CancellationToken cancellationToken = default)
    {
        await using var ctx = CreateContext(dbPath);
        var existing = await ctx.FileRecords.FirstOrDefaultAsync(r => r.LocalPath == localPath, cancellationToken);
        if (existing is not null)
        {
            ctx.FileRecords.Remove(existing);
            await ctx.SaveChangesAsync(cancellationToken);
        }
    }

    /// <inheritdoc/>
    public async Task UpdateFileRecordPathAsync(string dbPath, Guid nodeId, string newLocalPath, string? contentHash, DateTime localModifiedAt, CancellationToken cancellationToken = default)
    {
        await using var ctx = CreateContext(dbPath);
        var record = await ctx.FileRecords.FirstOrDefaultAsync(r => r.NodeId == nodeId, cancellationToken);
        if (record is not null)
        {
            record.LocalPath = newLocalPath;
            record.ContentHash = contentHash;
            record.LastSyncedAt = DateTime.UtcNow;
            record.LocalModifiedAt = localModifiedAt;
            await ctx.SaveChangesAsync(cancellationToken);
        }
    }

    /// <inheritdoc/>
    public async Task UpsertFileRecordsBatchAsync(string dbPath, IReadOnlyList<LocalFileRecord> records, CancellationToken cancellationToken = default)
    {
        if (records.Count == 0)
            return;
        await using var ctx = CreateContext(dbPath);
        for (int i = 0; i < records.Count; i++)
        {
            var record = records[i];
            var existing = await ctx.FileRecords.FirstOrDefaultAsync(r => r.LocalPath == record.LocalPath, cancellationToken);
            if (existing is null)
            {
                ctx.FileRecords.Add(record);
            }
            else
            {
                existing.NodeId = record.NodeId;
                existing.ContentHash = record.ContentHash;
                existing.LastSyncedAt = record.LastSyncedAt;
                existing.LocalModifiedAt = record.LocalModifiedAt;
                existing.SyncStateTag = record.SyncStateTag;
                existing.PosixMode = record.PosixMode;
                existing.LinkTarget = record.LinkTarget;
                existing.HydrationState = record.HydrationState;
                existing.FileSize = record.FileSize;
            }
        }
        await ctx.SaveChangesAsync(cancellationToken);
        _logger.LogDebug("Batch upserted {Count} file records in {DbPath}.", records.Count, dbPath);
    }

    /// <inheritdoc/>
    public async Task RemoveFileRecordsBatchAsync(string dbPath, IReadOnlyList<string> localPaths, CancellationToken cancellationToken = default)
    {
        if (localPaths.Count == 0)
            return;
        await using var ctx = CreateContext(dbPath);
        var existing = await ctx.FileRecords
            .Where(r => localPaths.Contains(r.LocalPath))
            .ToListAsync(cancellationToken);
        if (existing.Count > 0)
        {
            ctx.FileRecords.RemoveRange(existing);
            await ctx.SaveChangesAsync(cancellationToken);
            _logger.LogDebug("Batch removed {Count} file records in {DbPath}.", existing.Count, dbPath);
        }
    }

    /// <inheritdoc/>
    public async Task RemoveFileRecordsUnderPathAsync(string dbPath, string folderPath, CancellationToken cancellationToken = default)
    {
        await using var ctx = CreateContext(dbPath);
        var normalized = folderPath.TrimEnd('/', '\\');
        // Infer the separator from the path itself so callers using either convention work correctly.
        var sep = normalized.Contains('/') ? '/' : Path.DirectorySeparatorChar;
        var prefix = normalized + sep;
        var records = await ctx.FileRecords
            .Where(r => r.LocalPath.StartsWith(prefix))
            .ToListAsync(cancellationToken);
        if (records.Count > 0)
        {
            ctx.FileRecords.RemoveRange(records);
            await ctx.SaveChangesAsync(cancellationToken);
        }
    }

    // ── Pending Operations ──────────────────────────────────────────────────

    /// <inheritdoc/>
    public async Task QueueOperationAsync(string dbPath, PendingOperationRecord operation, CancellationToken cancellationToken = default)
    {
        await using var ctx = CreateContext(dbPath);

        // Dedup: skip if an identical operation is already queued for the same local path.
        if (operation is PendingUpload upload)
        {
            var alreadyQueued = await ctx.PendingOperations.AnyAsync(
                r => r.OperationType == "Upload"
                  && r.LocalPath != null
                  && r.LocalPath == upload.LocalPath,
                cancellationToken);
            if (alreadyQueued)
            {
                _logger.LogDebug(
                    "Skipping duplicate upload queue for {LocalPath} — already pending.",
                    upload.LocalPath);
                return;
            }
        }
        else if (operation is PendingDownload download)
        {
            var alreadyQueued = await ctx.PendingOperations.AnyAsync(
                r => r.OperationType == "Download"
                  && r.NodeId == download.NodeId,
                cancellationToken);
            if (alreadyQueued)
            {
                _logger.LogDebug(
                    "Skipping duplicate download queue for NodeId={NodeId} — already pending.",
                    download.NodeId);
                return;
            }
        }
        else if (operation is PendingDelete delete)
        {
            var alreadyQueued = await ctx.PendingOperations.AnyAsync(
                r => r.OperationType == "Delete"
                  && r.NodeId == delete.NodeId,
                cancellationToken);
            if (alreadyQueued)
            {
                _logger.LogDebug(
                    "Skipping duplicate delete queue for NodeId={NodeId} — already pending.",
                    delete.NodeId);
                return;
            }
        }

        var row = MapToRow(operation);
        ctx.PendingOperations.Add(row);
        await ctx.SaveChangesAsync(cancellationToken);
    }

    /// <inheritdoc/>
    public async Task QueueOperationsBatchAsync(string dbPath, IReadOnlyList<PendingOperationRecord> operations, CancellationToken cancellationToken = default)
    {
        if (operations.Count == 0)
            return;
        await using var ctx = CreateContext(dbPath);

        // Load existing pending paths/NodeIds for dedup in one query each.
        var existingUploadPaths = await ctx.PendingOperations
            .Where(r => r.OperationType == "Upload" && r.LocalPath != null)
            .Select(r => r.LocalPath!)
            .ToListAsync(cancellationToken);
        var existingDownloadNodeIds = await ctx.PendingOperations
            .Where(r => r.OperationType == "Download" && r.NodeId != null)
            .Select(r => r.NodeId!.Value)
            .ToListAsync(cancellationToken);
        var existingDeleteNodeIds = await ctx.PendingOperations
            .Where(r => r.OperationType == "Delete" && r.NodeId != null)
            .Select(r => r.NodeId!.Value)
            .ToListAsync(cancellationToken);

        var uploadPaths = new HashSet<string>(existingUploadPaths, StringComparer.OrdinalIgnoreCase);
        var downloadIds = new HashSet<Guid>(existingDownloadNodeIds);
        var deleteIds = new HashSet<Guid>(existingDeleteNodeIds);

        int added = 0;
        for (int i = 0; i < operations.Count; i++)
        {
            var op = operations[i];
            bool shouldSkip = op switch
            {
                PendingUpload u => !uploadPaths.Add(u.LocalPath),   // false = already present
                PendingDownload d => !downloadIds.Add(d.NodeId),
                PendingDelete d => !deleteIds.Add(d.NodeId),
                _ => false,
            };
            if (!shouldSkip)
            {
                ctx.PendingOperations.Add(MapToRow(op));
                added++;
            }
        }

        if (added > 0)
        {
            await ctx.SaveChangesAsync(cancellationToken);
            _logger.LogDebug("Batch queued {Count} operations (deduped from {Total}) in {DbPath}.",
                added, operations.Count, dbPath);
        }
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<PendingOperationRecord>> GetPendingOperationsAsync(string dbPath, CancellationToken cancellationToken = default)
    {
        await using var ctx = CreateContext(dbPath);
        var now = DateTime.UtcNow;
        var rows = await ctx.PendingOperations
            .Where(r => r.NextRetryAt == null || r.NextRetryAt <= now)
            .OrderBy(r => r.QueuedAt)
            .ToListAsync(cancellationToken);
        return rows.Select(MapFromRow).ToList();
    }

    /// <inheritdoc/>
    public async Task<PendingOperationCount> GetPendingOperationCountAsync(string dbPath, CancellationToken cancellationToken = default)
    {
        await using var ctx = CreateContext(dbPath);
        var uploads = await ctx.PendingOperations.CountAsync(r => r.OperationType == "Upload", cancellationToken);
        var downloads = await ctx.PendingOperations.CountAsync(r => r.OperationType == "Download", cancellationToken);
        var deletes = await ctx.PendingOperations.CountAsync(r => r.OperationType == "Delete", cancellationToken);
        return new PendingOperationCount { Uploads = uploads, Downloads = downloads, Deletes = deletes };
    }

    /// <inheritdoc/>
    public async Task RemoveOperationAsync(string dbPath, int operationId, CancellationToken cancellationToken = default)
    {
        await using var ctx = CreateContext(dbPath);
        var row = await ctx.PendingOperations.FindAsync([operationId], cancellationToken);
        if (row is not null)
        {
            ctx.PendingOperations.Remove(row);
            await ctx.SaveChangesAsync(cancellationToken);
        }
    }

    /// <inheritdoc/>
    public async Task RemovePendingOperationByPathAsync(string dbPath, string localPath, CancellationToken cancellationToken = default)
    {
        await using var ctx = CreateContext(dbPath);
        var rows = await ctx.PendingOperations
            .Where(r => r.LocalPath == localPath)
            .ToListAsync(cancellationToken);
        if (rows.Count > 0)
        {
            ctx.PendingOperations.RemoveRange(rows);
            await ctx.SaveChangesAsync(cancellationToken);
        }
    }

    /// <inheritdoc/>
    public async Task RemovePendingOperationsUnderPathAsync(string dbPath, string folderPath, CancellationToken cancellationToken = default)
    {
        await using var ctx = CreateContext(dbPath);
        var normalized = folderPath.TrimEnd('/', '\\');
        // Infer the separator from the path itself so callers using either convention work correctly.
        var sep = normalized.Contains('/') ? '/' : Path.DirectorySeparatorChar;
        var prefix = normalized + sep;
        var rows = await ctx.PendingOperations
            .Where(r => r.LocalPath == normalized || (r.LocalPath != null && r.LocalPath.StartsWith(prefix)))
            .ToListAsync(cancellationToken);
        if (rows.Count > 0)
        {
            ctx.PendingOperations.RemoveRange(rows);
            await ctx.SaveChangesAsync(cancellationToken);
            _logger.LogDebug(
                "Removed {Count} pending operation(s) under {Folder} in {DbPath}.",
                rows.Count, normalized, dbPath);
        }
    }

    /// <inheritdoc/>
    public async Task UpdateOperationRetryAsync(
        string dbPath,
        int operationId,
        int retryCount,
        DateTime? nextRetryAt,
        string? lastError,
        CancellationToken cancellationToken = default)
    {
        await using var ctx = CreateContext(dbPath);
        var row = await ctx.PendingOperations.FindAsync([operationId], cancellationToken);
        if (row is not null)
        {
            row.RetryCount = retryCount;
            row.NextRetryAt = nextRetryAt;
            row.LastError = lastError;
            await ctx.SaveChangesAsync(cancellationToken);
        }
    }

    /// <inheritdoc/>
    public async Task MoveToFailedAsync(
        string dbPath,
        PendingOperationRecord operation,
        string lastError,
        CancellationToken cancellationToken = default)
    {
        await using var ctx = CreateContext(dbPath);

        var pendingRow = await ctx.PendingOperations.FindAsync([operation.Id], cancellationToken);
        if (pendingRow is not null)
            ctx.PendingOperations.Remove(pendingRow);

        ctx.FailedOperations.Add(new FailedOperationDbRow
        {
            OperationType = operation.OperationType,
            LocalPath = operation switch
            {
                PendingUpload u => u.LocalPath,
                PendingDownload d => d.LocalPath,
                _ => null,
            },
            NodeId = operation switch
            {
                PendingUpload u => u.NodeId,
                PendingDownload d => d.NodeId,
                _ => null,
            },
            QueuedAt = operation.QueuedAt,
            RetryCount = operation.RetryCount,
            LastError = lastError,
            FailedAt = DateTime.UtcNow,
        });

        await ctx.SaveChangesAsync(cancellationToken);
    }

    /// <inheritdoc/>
    public async Task<int> GetFailedOperationCountAsync(string dbPath, CancellationToken cancellationToken = default)
    {
        await using var ctx = CreateContext(dbPath);
        return await ctx.FailedOperations.CountAsync(cancellationToken);
    }

    /// <inheritdoc/>
    public async Task<bool> HasRecentTerminalDownloadFailureAsync(
        string dbPath,
        Guid nodeId,
        string localPath,
        CancellationToken cancellationToken = default)
    {
        await using var ctx = CreateContext(dbPath);
        var cutoff = DateTime.UtcNow.AddHours(-24);

        return await ctx.FailedOperations.AnyAsync(
            f => f.OperationType == "Download"
                && f.NodeId == nodeId
                && f.LocalPath == localPath
                && f.FailedAt >= cutoff
                && (
                    EF.Functions.Like(f.LastError ?? string.Empty, "%404%")
                    || EF.Functions.Like(f.LastError ?? string.Empty, "%Not Found%")
                ),
            cancellationToken);
    }

    // ── Sync Checkpoint ─────────────────────────────────────────────────────

    /// <inheritdoc/>
    public async Task<DateTime?> GetCheckpointAsync(string dbPath, CancellationToken cancellationToken = default)
    {
        await using var ctx = CreateContext(dbPath);
        var row = await ctx.Checkpoints.FindAsync([1], cancellationToken);
        return row?.LastSyncedAt;
    }

    /// <inheritdoc/>
    public async Task UpdateCheckpointAsync(string dbPath, DateTime checkpoint, CancellationToken cancellationToken = default)
    {
        await using var ctx = CreateContext(dbPath);
        var row = await ctx.Checkpoints.FindAsync([1], cancellationToken);
        if (row is null)
        {
            ctx.Checkpoints.Add(new SyncCheckpointRow { Id = 1, LastSyncedAt = checkpoint });
        }
        else
        {
            row.LastSyncedAt = checkpoint;
        }
        await ctx.SaveChangesAsync(cancellationToken);
    }

    /// <inheritdoc/>
    public async Task<string?> GetSyncCursorAsync(string dbPath, CancellationToken cancellationToken = default)
    {
        await using var ctx = CreateContext(dbPath);
        var row = await ctx.Checkpoints.FindAsync([1], cancellationToken);
        return row?.SyncCursor;
    }

    /// <inheritdoc/>
    public async Task UpdateSyncCursorAsync(string dbPath, string cursor, CancellationToken cancellationToken = default)
    {
        await using var ctx = CreateContext(dbPath);
        var row = await ctx.Checkpoints.FindAsync([1], cancellationToken);
        if (row is null)
        {
            ctx.Checkpoints.Add(new SyncCheckpointRow { Id = 1, SyncCursor = cursor });
        }
        else
        {
            row.SyncCursor = cursor;
        }
        await ctx.SaveChangesAsync(cancellationToken);
    }

    /// <inheritdoc/>
    public async Task ResetForPhysicalResyncAsync(string dbPath, CancellationToken cancellationToken = default)
    {
        await using var ctx = CreateContext(dbPath);

        // A record whose content is NOT on disk is the dangerous one: in physical mode the scan
        // reads a missing file as a user deletion. Demote exactly those to cloud-only placeholders
        // — the scan skips them and the tree reconciliation re-downloads them. Records whose
        // content is already on disk keep their state, so switching back to Download All does not
        // delete and re-download a library that is already local.
        var records = await ctx.FileRecords.ToListAsync(cancellationToken);
        foreach (var record in records)
        {
            if (record.HydrationState == HydrationState.CloudOnly)
                continue;

            var contentOnDisk = string.Equals(record.SyncStateTag, "Directory", StringComparison.Ordinal)
                ? Directory.Exists(record.LocalPath)
                : File.Exists(record.LocalPath);
            if (contentOnDisk)
                continue;

            record.HydrationState = HydrationState.CloudOnly;
        }

        await ctx.SaveChangesAsync(cancellationToken);

        // Clear the sync cursor so the next pass replays the tree like a full sync — the folder
        // changes recreate the directory structure, including empty folders.
        var checkpoint = await ctx.Checkpoints.FindAsync([1], cancellationToken);
        if (checkpoint is not null)
        {
            checkpoint.SyncCursor = null;
            await ctx.SaveChangesAsync(cancellationToken);
        }
    }

    // ── Active Upload Sessions ───────────────────────────────────────────

    /// <inheritdoc/>
    public async Task SaveActiveUploadSessionAsync(string dbPath, ActiveUploadSessionRecord record, CancellationToken cancellationToken = default)
    {
        await using var ctx = CreateContext(dbPath);
        ctx.ActiveUploadSessions.Add(record);
        await ctx.SaveChangesAsync(cancellationToken);
    }

    /// <inheritdoc/>
    public async Task UpdateActiveUploadSessionChunksAsync(string dbPath, Guid sessionId, IReadOnlyList<string> uploadedChunkHashes, CancellationToken cancellationToken = default)
    {
        await using var ctx = CreateContext(dbPath);
        var row = await ctx.ActiveUploadSessions.FirstOrDefaultAsync(r => r.SessionId == sessionId, cancellationToken);
        if (row is not null)
        {
            row.UploadedChunkHashesJson = JsonSerializer.Serialize(uploadedChunkHashes);
            await ctx.SaveChangesAsync(cancellationToken);
        }
    }

    /// <inheritdoc/>
    public async Task DeleteActiveUploadSessionAsync(string dbPath, Guid sessionId, CancellationToken cancellationToken = default)
    {
        await using var ctx = CreateContext(dbPath);
        var row = await ctx.ActiveUploadSessions.FirstOrDefaultAsync(r => r.SessionId == sessionId, cancellationToken);
        if (row is not null)
        {
            ctx.ActiveUploadSessions.Remove(row);
            await ctx.SaveChangesAsync(cancellationToken);
        }
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<ActiveUploadSessionRecord>> GetActiveUploadSessionsAsync(string dbPath, CancellationToken cancellationToken = default)
    {
        await using var ctx = CreateContext(dbPath);
        return await ctx.ActiveUploadSessions.ToListAsync(cancellationToken);
    }

    /// <inheritdoc/>
    public async Task ClearPendingOperationsAsync(string dbPath, CancellationToken cancellationToken = default)
    {
        await using var ctx = CreateContext(dbPath);
        var count = await ctx.PendingOperations.CountAsync(cancellationToken);
        if (count > 0)
        {
            ctx.PendingOperations.RemoveRange(ctx.PendingOperations);
            await ctx.SaveChangesAsync(cancellationToken);
            _logger.LogInformation("Cleared {Count} stale pending operation(s) on engine startup from {DbPath}.", count, dbPath);
        }
        else
        {
            _logger.LogDebug("No pending operations to clear on engine startup from {DbPath}.", dbPath);
        }
    }

    /// <inheritdoc/>
    public async Task ClearActiveUploadSessionsAsync(string dbPath, CancellationToken cancellationToken = default)
    {
        await using var ctx = CreateContext(dbPath);
        var count = await ctx.ActiveUploadSessions.CountAsync(cancellationToken);
        if (count > 0)
        {
            ctx.ActiveUploadSessions.RemoveRange(ctx.ActiveUploadSessions);
            await ctx.SaveChangesAsync(cancellationToken);
            _logger.LogInformation("Cleared {Count} stale active upload session(s) on engine startup from {DbPath}.", count, dbPath);
        }
        else
        {
            _logger.LogInformation("No active upload sessions to clear on engine startup from {DbPath}.", dbPath);
        }
    }

    /// <inheritdoc/>
    public async Task DeleteStaleActiveUploadSessionsAsync(string dbPath, DateTime olderThan, CancellationToken cancellationToken = default)
    {
        await using var ctx = CreateContext(dbPath);
        var stale = await ctx.ActiveUploadSessions
            .Where(r => r.CreatedAt < olderThan)
            .ToListAsync(cancellationToken);
        if (stale.Count > 0)
        {
            ctx.ActiveUploadSessions.RemoveRange(stale);
            await ctx.SaveChangesAsync(cancellationToken);
            _logger.LogInformation("Cleaned up {Count} stale upload session record(s) from {DbPath}.", stale.Count, dbPath);
        }
    }

    // ── Conflict Records ─────────────────────────────────────────────────

    /// <inheritdoc/>
    public async Task SaveConflictRecordAsync(string dbPath, ConflictRecord record, CancellationToken cancellationToken = default)
    {
        await using var ctx = CreateContext(dbPath);
        ctx.ConflictRecords.Add(record);
        await ctx.SaveChangesAsync(cancellationToken);
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<ConflictRecord>> GetUnresolvedConflictsAsync(string dbPath, CancellationToken cancellationToken = default)
    {
        await using var ctx = CreateContext(dbPath);
        return await ctx.ConflictRecords
            .Where(r => r.ResolvedAt == null)
            .OrderByDescending(r => r.DetectedAt)
            .ToListAsync(cancellationToken);
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<ConflictRecord>> GetConflictHistoryAsync(string dbPath, CancellationToken cancellationToken = default)
    {
        var cutoff = DateTime.UtcNow.AddDays(-30);
        await using var ctx = CreateContext(dbPath);
        return await ctx.ConflictRecords
            .Where(r => r.DetectedAt >= cutoff)
            .OrderByDescending(r => r.DetectedAt)
            .ToListAsync(cancellationToken);
    }

    /// <inheritdoc/>
    public async Task ResolveConflictAsync(string dbPath, int conflictId, string resolution, CancellationToken cancellationToken = default)
    {
        await using var ctx = CreateContext(dbPath);
        var row = await ctx.ConflictRecords.FindAsync([conflictId], cancellationToken);
        if (row is not null)
        {
            row.Resolution = resolution;
            row.ResolvedAt = DateTime.UtcNow;
            await ctx.SaveChangesAsync(cancellationToken);
        }
    }

    /// <inheritdoc />
    public async Task<int> BatchResolveConflictsAsync(string dbPath, string resolution, CancellationToken cancellationToken = default)
    {
        await using var ctx = CreateContext(dbPath);
        var now = DateTime.UtcNow;
        var count = await ctx.ConflictRecords
            .Where(r => r.ResolvedAt == null)
            .ExecuteUpdateAsync(
                s => s.SetProperty(r => r.Resolution, resolution)
                      .SetProperty(r => r.ResolvedAt, now),
                cancellationToken);
        return count;
    }

    // ── Sync Folder Rules ─────────────────────────────────────────────────

    /// <inheritdoc/>
    public async Task<IReadOnlyList<SyncFolderRule>> GetSyncFolderRulesAsync(string dbPath, CancellationToken cancellationToken = default)
    {
        await using var ctx = CreateContext(dbPath);
        return await ctx.SyncFolderRules
            .OrderBy(r => r.RelativePath)
            .ToListAsync(cancellationToken);
    }

    /// <inheritdoc/>
    public async Task ReplaceSyncFolderRulesAsync(string dbPath, IReadOnlyList<SyncFolderRule> rules, CancellationToken cancellationToken = default)
    {
        await using var ctx = CreateContext(dbPath);
        ctx.SyncFolderRules.RemoveRange(ctx.SyncFolderRules);
        if (rules.Count > 0)
        {
            ctx.SyncFolderRules.AddRange(rules);
        }

        await ctx.SaveChangesAsync(cancellationToken);
    }

    // ── Private helpers ─────────────────────────────────────────────────────

    /// <summary>
    /// Clears the Windows Read-only attribute from the state database files when present and
    /// verifies the current process can open the database read-write and create files next to it
    /// (SQLite must create its journal/WAL files in the same folder).
    /// </summary>
    /// <param name="dbPath">Path of the per-context SQLite state database.</param>
    /// <exception cref="UnauthorizedAccessException">The database or its folder is not writable.</exception>
    private void EnsureStateDbWritable(string dbPath)
    {
        var fullPath = Path.GetFullPath(dbPath);
        var directory = Path.GetDirectoryName(fullPath);

        try
        {
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw BuildNotWritable(dbPath, ex);
        }

        foreach (var file in new[] { fullPath, fullPath + "-wal", fullPath + "-shm" })
        {
            if (!File.Exists(file))
                continue;

            try
            {
                if (OperatingSystem.IsWindows())
                {
                    var attributes = File.GetAttributes(file);
                    if ((attributes & FileAttributes.ReadOnly) != 0)
                    {
                        File.SetAttributes(file, attributes & ~FileAttributes.ReadOnly);
                        _logger.LogWarning(
                            "Cleared the Read-only attribute from local state DB file {Path}.", file);
                    }
                }

                // Confirm this process can write an existing database file. Shared access mirrors
                // how SQLite opens its own files, so an idle pooled connection does not block us.
                using var stream = new FileStream(
                    file, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw BuildNotWritable(dbPath, ex);
            }
        }

        if (!string.IsNullOrEmpty(directory))
        {
            var probePath = Path.Combine(directory, $".state-write-probe-{Guid.CreateVersion7():N}");
            try
            {
                using (var probe = File.Create(probePath))
                    probe.WriteByte(0x1);
                File.Delete(probePath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                try
                {
                    if (File.Exists(probePath))
                        File.Delete(probePath);
                }
                catch
                {
                    // Best-effort cleanup.
                }

                throw BuildNotWritable(dbPath, ex);
            }
        }
    }

    private static UnauthorizedAccessException BuildNotWritable(string dbPath, Exception inner)
    {
        if (OperatingSystem.IsWindows())
        {
            return new UnauthorizedAccessException(
                $"The local sync state database '{dbPath}' is not writable. Clear the Read-only " +
                "attribute on the file and its folder, or repair the folder permissions " +
                "(elevated PowerShell: icacls \"<sync data folder>\" /grant \"Users:(OI)(CI)F\" /T) " +
                "if it was created by an elevated run, then restart SyncTray.",
                inner);
        }

        return new UnauthorizedAccessException(
            $"The local sync state database '{dbPath}' is not writable. Ensure the current user " +
            "owns the sync data directory and has write permission on it, then restart SyncTray.",
            inner);
    }

    private static string BuildConnectionString(string dbPath) =>
        $"Data Source={dbPath}";

    private static LocalStateDbContext CreateContext(string dbPath)
    {
        var options = new DbContextOptionsBuilder<LocalStateDbContext>()
            .UseSqlite(BuildConnectionString(dbPath))
            .Options;
        return new LocalStateDbContext(options);
    }

    /// <summary>
    /// Adds any missing columns/tables to an existing DB that was created before the current schema.
    /// EnsureCreatedAsync only creates tables for a brand-new DB; this handles upgrades.
    /// </summary>
    private static async Task RunSchemaEvolutionAsync(string dbPath, CancellationToken cancellationToken)
    {
        using var conn = new SqliteConnection(BuildConnectionString(dbPath));
        await conn.OpenAsync(cancellationToken);

        // Enable WAL mode — persisted in the DB file header, so only needs to run once
        await ExecuteNonQueryAsync(conn, "PRAGMA journal_mode=WAL;", cancellationToken);

        // Add new columns to PendingOperations if the DB predates them
        var pendingColumns = await GetColumnNamesAsync(conn, "PendingOperations", cancellationToken);
        if (!pendingColumns.Contains("NextRetryAt"))
            await ExecuteNonQueryAsync(conn, "ALTER TABLE PendingOperations ADD COLUMN NextRetryAt TEXT NULL", cancellationToken);
        if (!pendingColumns.Contains("LastError"))
            await ExecuteNonQueryAsync(conn, "ALTER TABLE PendingOperations ADD COLUMN LastError TEXT NULL", cancellationToken);

        // Create FailedOperations table if it doesn't exist (EnsureCreatedAsync on existing DBs doesn't add new tables)
        await ExecuteNonQueryAsync(conn, @"
            CREATE TABLE IF NOT EXISTS FailedOperations (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                OperationType TEXT NOT NULL,
                LocalPath TEXT NULL,
                NodeId TEXT NULL,
                QueuedAt TEXT NOT NULL DEFAULT '0001-01-01 00:00:00',
                RetryCount INTEGER NOT NULL DEFAULT 0,
                LastError TEXT NULL,
                FailedAt TEXT NOT NULL DEFAULT '0001-01-01 00:00:00'
            )", cancellationToken);

        // Create ActiveUploadSessions table for crash-resilient upload resumption
        await ExecuteNonQueryAsync(conn, @"
            CREATE TABLE IF NOT EXISTS ActiveUploadSessions (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                SessionId TEXT NOT NULL,
                LocalPath TEXT NOT NULL,
                NodeId TEXT NULL,
                TotalChunks INTEGER NOT NULL DEFAULT 0,
                UploadedChunkHashesJson TEXT NOT NULL DEFAULT '[]',
                FileSize INTEGER NOT NULL DEFAULT 0,
                FileModifiedAt TEXT NOT NULL DEFAULT '0001-01-01 00:00:00',
                CreatedAt TEXT NOT NULL DEFAULT '0001-01-01 00:00:00'
            )", cancellationToken);

        // Add ChunkMetadataJson column to ActiveUploadSessions for hash-cache on resume
        var uploadSessionColumns = await GetColumnNamesAsync(conn, "ActiveUploadSessions", cancellationToken);
        if (!uploadSessionColumns.Contains("ChunkMetadataJson"))
            await ExecuteNonQueryAsync(conn, "ALTER TABLE ActiveUploadSessions ADD COLUMN ChunkMetadataJson TEXT NULL", cancellationToken);

        // Create ConflictRecords table for conflict tracking and auto-resolution history
        await ExecuteNonQueryAsync(conn, @"
            CREATE TABLE IF NOT EXISTS ConflictRecords (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                OriginalPath TEXT NOT NULL,
                ConflictCopyPath TEXT NOT NULL DEFAULT '',
                NodeId TEXT NOT NULL DEFAULT '00000000-0000-0000-0000-000000000000',
                LocalModifiedAt TEXT NOT NULL DEFAULT '0001-01-01 00:00:00',
                RemoteModifiedAt TEXT NOT NULL DEFAULT '0001-01-01 00:00:00',
                DetectedAt TEXT NOT NULL DEFAULT '0001-01-01 00:00:00',
                ResolvedAt TEXT NULL,
                Resolution TEXT NULL,
                BaseContentHash TEXT NULL,
                AutoResolved INTEGER NOT NULL DEFAULT 0
            )", cancellationToken);

        // Create SyncFolderRules table for manual selective-sync and size-limit decisions
        await ExecuteNonQueryAsync(conn, @"
            CREATE TABLE IF NOT EXISTS SyncFolderRules (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                RelativePath TEXT NOT NULL,
                IsInclude INTEGER NOT NULL,
                Source TEXT NOT NULL DEFAULT 'Manual',
                UpdatedAt TEXT NOT NULL DEFAULT '0001-01-01 00:00:00'
            )", cancellationToken);
        await ExecuteNonQueryAsync(conn, @"
            CREATE UNIQUE INDEX IF NOT EXISTS ux_sync_folder_rules_path_source
                ON SyncFolderRules (RelativePath, Source)
        ", cancellationToken);

        // Add SyncCursor column to Checkpoints table if it predates cursor-based sync
        var checkpointColumns = await GetColumnNamesAsync(conn, "Checkpoints", cancellationToken);
        if (!checkpointColumns.Contains("SyncCursor"))
            await ExecuteNonQueryAsync(conn, "ALTER TABLE Checkpoints ADD COLUMN SyncCursor TEXT NULL", cancellationToken);

        // Add PosixMode column to PendingOperations if it predates POSIX permission sync
        var pendingCols2 = await GetColumnNamesAsync(conn, "PendingOperations", cancellationToken);
        if (!pendingCols2.Contains("PosixMode"))
            await ExecuteNonQueryAsync(conn, "ALTER TABLE PendingOperations ADD COLUMN PosixMode INTEGER NULL", cancellationToken);

        // Add PosixMode column to FileRecords if it predates POSIX permission sync
        var fileRecordColumns = await GetColumnNamesAsync(conn, "FileRecords", cancellationToken);
        if (!fileRecordColumns.Contains("PosixMode"))
            await ExecuteNonQueryAsync(conn, "ALTER TABLE FileRecords ADD COLUMN PosixMode INTEGER NULL", cancellationToken);

        // Add LinkTarget column to FileRecords if it predates symbolic link support
        if (!fileRecordColumns.Contains("LinkTarget"))
            await ExecuteNonQueryAsync(conn, "ALTER TABLE FileRecords ADD COLUMN LinkTarget TEXT NULL", cancellationToken);

        // Add LinkTarget column to PendingOperations if it predates symbolic link support
        var pendingCols3 = await GetColumnNamesAsync(conn, "PendingOperations", cancellationToken);
        if (!pendingCols3.Contains("LinkTarget"))
            await ExecuteNonQueryAsync(conn, "ALTER TABLE PendingOperations ADD COLUMN LinkTarget TEXT NULL", cancellationToken);

        // Add HydrationState column to FileRecords for virtual file (files on-demand) support
        var fileRecordCols2 = await GetColumnNamesAsync(conn, "FileRecords", cancellationToken);
        if (!fileRecordCols2.Contains("HydrationState"))
            await ExecuteNonQueryAsync(conn,
                "ALTER TABLE FileRecords ADD COLUMN HydrationState INTEGER NOT NULL DEFAULT 0",
                cancellationToken);

        // Add FileSize column to FileRecords — the FUSE provider reports st_size from it for
        // cloud-only placeholders (without it every placeholder looks like a 0-byte file).
        if (!fileRecordCols2.Contains("FileSize"))
            await ExecuteNonQueryAsync(conn,
                "ALTER TABLE FileRecords ADD COLUMN FileSize INTEGER NULL",
                cancellationToken);
    }

    private static async Task<HashSet<string>> GetColumnNamesAsync(SqliteConnection conn, string tableName, CancellationToken cancellationToken)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"PRAGMA table_info({tableName})";
        using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (await reader.ReadAsync(cancellationToken))
            columns.Add(reader.GetString(1)); // column index 1 is "name"
        return columns;
    }

    private static async Task ExecuteNonQueryAsync(SqliteConnection conn, string sql, CancellationToken cancellationToken)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        await cmd.ExecuteNonQueryAsync(cancellationToken);
    }

    private static void RenameIfExists(string source, string destination)
    {
        if (File.Exists(source))
            File.Move(source, destination, overwrite: true);
    }

    private static PendingOperationDbRow MapToRow(PendingOperationRecord op) => op switch
    {
        PendingUpload u => new PendingOperationDbRow
        {
            OperationType = "Upload",
            LocalPath = u.LocalPath,
            NodeId = u.NodeId,
            QueuedAt = u.QueuedAt,
            RetryCount = u.RetryCount,
            NextRetryAt = u.NextRetryAt,
            LastError = u.LastError,
        },
        PendingDownload d => new PendingOperationDbRow
        {
            OperationType = "Download",
            LocalPath = d.LocalPath,
            NodeId = d.NodeId,
            QueuedAt = d.QueuedAt,
            RetryCount = d.RetryCount,
            NextRetryAt = d.NextRetryAt,
            LastError = d.LastError,
            PosixMode = d.PosixMode,
            LinkTarget = d.LinkTarget,
        },
        PendingDelete del => new PendingOperationDbRow
        {
            OperationType = "Delete",
            LocalPath = del.LocalPath,
            NodeId = del.NodeId,
            QueuedAt = del.QueuedAt,
            RetryCount = del.RetryCount,
            NextRetryAt = del.NextRetryAt,
            LastError = del.LastError,
        },
        _ => throw new ArgumentException($"Unknown operation type: {op.GetType().Name}"),
    };

    private static PendingOperationRecord MapFromRow(PendingOperationDbRow row) => row.OperationType switch
    {
        "Upload" => new PendingUpload
        {
            Id = row.Id,
            LocalPath = row.LocalPath ?? string.Empty,
            NodeId = row.NodeId,
            QueuedAt = row.QueuedAt,
            RetryCount = row.RetryCount,
            NextRetryAt = row.NextRetryAt,
            LastError = row.LastError,
        },
        "Download" => new PendingDownload
        {
            Id = row.Id,
            NodeId = row.NodeId ?? Guid.Empty,
            LocalPath = row.LocalPath ?? string.Empty,
            QueuedAt = row.QueuedAt,
            RetryCount = row.RetryCount,
            NextRetryAt = row.NextRetryAt,
            LastError = row.LastError,
            PosixMode = row.PosixMode,
            LinkTarget = row.LinkTarget,
        },
        "Delete" => new PendingDelete
        {
            Id = row.Id,
            NodeId = row.NodeId ?? Guid.Empty,
            LocalPath = row.LocalPath ?? string.Empty,
            QueuedAt = row.QueuedAt,
            RetryCount = row.RetryCount,
            NextRetryAt = row.NextRetryAt,
            LastError = row.LastError,
        },
        _ => throw new ArgumentException($"Unknown operation type: {row.OperationType}"),
    };
}
