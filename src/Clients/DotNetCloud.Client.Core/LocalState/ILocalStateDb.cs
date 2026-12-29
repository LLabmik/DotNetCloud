namespace DotNetCloud.Client.Core.LocalState;

/// <summary>
/// A count of pending operations in the local state database.
/// </summary>
public sealed class PendingOperationCount
{
    /// <summary>Number of pending uploads.</summary>
    public int Uploads { get; init; }

    /// <summary>Number of pending downloads.</summary>
    public int Downloads { get; init; }

    /// <summary>Number of pending server-side deletions.</summary>
    public int Deletes { get; init; }

    /// <summary>Number of unresolved conflicts.</summary>
    public int Conflicts { get; init; }
}

/// <summary>
/// Manages the per-context SQLite state database that tracks local file sync state,
/// pending operations, sync checkpoints, and account configuration.
/// </summary>
public interface ILocalStateDb
{
    /// <summary>Initializes (creates if needed) the database at the given path. Runs integrity check and recovers from corruption if detected.</summary>
    Task InitializeAsync(string dbPath, CancellationToken cancellationToken = default);

    /// <summary>Returns true if the local state database at the given path was reset due to corruption during the last call to <see cref="InitializeAsync"/>.</summary>
    bool WasRecentlyReset(string dbPath);

    /// <summary>Checkpoints the SQLite WAL file to truncate it after a sync pass.</summary>
    Task CheckpointWalAsync(string dbPath, CancellationToken cancellationToken = default);

    // ── File Records ────────────────────────────────────────────────────────

    /// <summary>Gets the sync record for a local path. Returns null if not tracked.</summary>
    Task<LocalFileRecord?> GetFileRecordAsync(string dbPath, string localPath, CancellationToken cancellationToken = default);

    /// <summary>Gets the sync record by server node ID. Returns null if not found.</summary>
    Task<LocalFileRecord?> GetFileRecordByNodeIdAsync(string dbPath, Guid nodeId, CancellationToken cancellationToken = default);

    /// <summary>Returns all tracked file records for a context. Used by the local directory scan for bulk comparison.</summary>
    Task<IReadOnlyList<LocalFileRecord>> GetAllFileRecordsAsync(string dbPath, CancellationToken cancellationToken = default);

    /// <summary>
    /// Returns the set of local paths that already have a pending upload operation queued
    /// (including deferred/retrying ones). Used to avoid double-queueing during local scans.
    /// </summary>
    Task<IReadOnlySet<string>> GetPendingUploadPathsAsync(string dbPath, CancellationToken cancellationToken = default);

    /// <summary>
    /// Returns the set of server node IDs that already have a pending delete operation queued.
    /// Used to avoid double-queueing during local deletion detection.
    /// </summary>
    Task<IReadOnlySet<Guid>> GetPendingDeleteNodeIdsAsync(string dbPath, CancellationToken cancellationToken = default);

    /// <summary>Inserts or updates a file sync record.</summary>
    Task UpsertFileRecordAsync(string dbPath, LocalFileRecord record, CancellationToken cancellationToken = default);

    /// <summary>
    /// Updates the local path for a file record identified by its server node ID.
    /// Used by rename/move detection to update the tracked path without triggering
    /// a UNIQUE constraint violation on the LocalPath column (which UpsertFileRecordAsync
    /// would do since it looks up records by LocalPath).
    /// </summary>
    Task UpdateFileRecordPathAsync(string dbPath, Guid nodeId, string newLocalPath, string? contentHash, DateTime localModifiedAt, CancellationToken cancellationToken = default);

    /// <summary>
    /// Inserts or updates multiple file sync records in a single transaction.
    /// Significantly faster than calling <see cref="UpsertFileRecordAsync"/> individually
    /// when processing large batch scans.
    /// </summary>
    Task UpsertFileRecordsBatchAsync(string dbPath, IReadOnlyList<LocalFileRecord> records, CancellationToken cancellationToken = default);

    /// <summary>Removes a file sync record by local path.</summary>
    Task RemoveFileRecordAsync(string dbPath, string localPath, CancellationToken cancellationToken = default);

    /// <summary>
    /// Removes multiple file sync records by local path in a single transaction.
    /// </summary>
    Task RemoveFileRecordsBatchAsync(string dbPath, IReadOnlyList<string> localPaths, CancellationToken cancellationToken = default);

    /// <summary>Removes all file sync records whose <c>LocalPath</c> starts with the given folder path.
    /// Used to clean up child records after a folder-level server cascade delete.</summary>
    Task RemoveFileRecordsUnderPathAsync(string dbPath, string folderPath, CancellationToken cancellationToken = default);

    // ── Pending Operations ──────────────────────────────────────────────────

    /// <summary>Queues a pending operation.</summary>
    Task QueueOperationAsync(string dbPath, PendingOperationRecord operation, CancellationToken cancellationToken = default);

    /// <summary>
    /// Queues multiple pending operations in a single transaction with dedup checks.
    /// Significantly faster than calling <see cref="QueueOperationAsync"/> individually.
    /// </summary>
    Task QueueOperationsBatchAsync(string dbPath, IReadOnlyList<PendingOperationRecord> operations, CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets pending operations that are eligible to run now, ordered by queue time.
    /// Operations with a future <c>NextRetryAt</c> are excluded until their scheduled time.
    /// </summary>
    Task<IReadOnlyList<PendingOperationRecord>> GetPendingOperationsAsync(string dbPath, CancellationToken cancellationToken = default);

    /// <summary>Gets pending operation counts.</summary>
    Task<PendingOperationCount> GetPendingOperationCountAsync(string dbPath, CancellationToken cancellationToken = default);

    /// <summary>Removes a completed or cancelled operation.</summary>
    Task RemoveOperationAsync(string dbPath, int operationId, CancellationToken cancellationToken = default);

    /// <summary>Removes all pending upload operations for the given local path.</summary>
    Task RemovePendingOperationByPathAsync(string dbPath, string localPath, CancellationToken cancellationToken = default);

    /// <summary>
    /// Removes all pending operations (uploads, downloads and deletes) whose local path is the
    /// given folder or lies underneath it. Used when a folder is excluded from sync — any queued
    /// work for that subtree must be discarded so it cannot be propagated to the server.
    /// </summary>
    Task RemovePendingOperationsUnderPathAsync(string dbPath, string folderPath, CancellationToken cancellationToken = default);

    /// <summary>Clears all pending operations (uploads, downloads, deletes) — used on engine startup to prevent stale operations from blocking file detection after a crash.</summary>
    Task ClearPendingOperationsAsync(string dbPath, CancellationToken cancellationToken = default);

    /// <summary>Clears all active upload sessions — used on engine startup to prevent stale sessions from a crashed process from blocking file detection.</summary>
    Task ClearActiveUploadSessionsAsync(string dbPath, CancellationToken cancellationToken = default);

    /// <summary>Updates retry metadata for a pending operation after a transient failure.</summary>
    Task UpdateOperationRetryAsync(string dbPath, int operationId, int retryCount, DateTime? nextRetryAt, string? lastError, CancellationToken cancellationToken = default);

    /// <summary>
    /// Moves a permanently-failed operation to the failed operations table and removes it from pending.
    /// Called after <see cref="PendingOperationRecord.RetryCount"/> reaches the maximum.
    /// </summary>
    Task MoveToFailedAsync(string dbPath, PendingOperationRecord operation, string lastError, CancellationToken cancellationToken = default);

    /// <summary>Returns the number of operations that exhausted their retries.</summary>
    Task<int> GetFailedOperationCountAsync(string dbPath, CancellationToken cancellationToken = default);

    /// <summary>
    /// Returns true when a download operation for the same node/path recently failed with
    /// a terminal 404/not-found style error and should not be re-queued immediately.
    /// </summary>
    Task<bool> HasRecentTerminalDownloadFailureAsync(string dbPath, Guid nodeId, string localPath, CancellationToken cancellationToken = default);

    // ── Sync Checkpoint ─────────────────────────────────────────────────────

    /// <summary>Gets the last sync checkpoint timestamp. Returns null if never synced.</summary>
    Task<DateTime?> GetCheckpointAsync(string dbPath, CancellationToken cancellationToken = default);

    /// <summary>Updates the last sync checkpoint timestamp (for UI display).</summary>
    Task UpdateCheckpointAsync(string dbPath, DateTime checkpoint, CancellationToken cancellationToken = default);

    /// <summary>Gets the stored server-issued sync cursor. Returns null if no cursor yet (triggers full sync on next call).</summary>
    Task<string?> GetSyncCursorAsync(string dbPath, CancellationToken cancellationToken = default);

    /// <summary>Persists the server-issued sync cursor after each page of changes for crash resilience.</summary>
    Task UpdateSyncCursorAsync(string dbPath, string cursor, CancellationToken cancellationToken = default);

    /// <summary>
    /// Resets the tracking state for a switch from Files On Demand (virtual) to Download All
    /// (physical): records whose content is not on disk become cloud-only placeholders again and
    /// the sync cursor is cleared so the next pass replays the tree like a full sync. Without
    /// this, virtual-mode records (files hydrated on demand, folders created in the mount) have
    /// no file on disk in physical mode and the physical scan treats them as local deletions.
    /// Records whose content IS on disk keep their state, so a library that is already downloaded
    /// is not deleted and fetched again by the switch.
    /// </summary>
    Task ResetForPhysicalResyncAsync(string dbPath, CancellationToken cancellationToken = default);

    // ── Active Upload Sessions ──────────────────────────────────────────────

    /// <summary>Saves a new active upload session record after <c>InitiateUploadAsync</c> succeeds.</summary>
    Task SaveActiveUploadSessionAsync(string dbPath, ActiveUploadSessionRecord record, CancellationToken cancellationToken = default);

    /// <summary>Updates the set of successfully uploaded chunk hashes for an active session.</summary>
    Task UpdateActiveUploadSessionChunksAsync(string dbPath, Guid sessionId, IReadOnlyList<string> uploadedChunkHashes, CancellationToken cancellationToken = default);

    /// <summary>Deletes an active upload session record after <c>CompleteUploadAsync</c> succeeds.</summary>
    Task DeleteActiveUploadSessionAsync(string dbPath, Guid sessionId, CancellationToken cancellationToken = default);

    /// <summary>Gets all active (incomplete) upload sessions.</summary>
    Task<IReadOnlyList<ActiveUploadSessionRecord>> GetActiveUploadSessionsAsync(string dbPath, CancellationToken cancellationToken = default);

    /// <summary>Deletes upload session records created before the given timestamp (stale session cleanup).</summary>
    Task DeleteStaleActiveUploadSessionsAsync(string dbPath, DateTime olderThan, CancellationToken cancellationToken = default);

    // ── Conflict Records ────────────────────────────────────────────────────

    /// <summary>Inserts a new conflict record (detected or auto-resolved).</summary>
    Task SaveConflictRecordAsync(string dbPath, ConflictRecord record, CancellationToken cancellationToken = default);

    /// <summary>Returns all conflict records that have not yet been resolved.</summary>
    Task<IReadOnlyList<ConflictRecord>> GetUnresolvedConflictsAsync(string dbPath, CancellationToken cancellationToken = default);

    /// <summary>Returns conflict records detected or resolved within the last 30 days.</summary>
    Task<IReadOnlyList<ConflictRecord>> GetConflictHistoryAsync(string dbPath, CancellationToken cancellationToken = default);

    /// <summary>
    /// Marks the conflict with <paramref name="conflictId"/> as resolved with the given
    /// <paramref name="resolution"/> string, setting <c>ResolvedAt</c> to UTC now.
    /// </summary>
    Task ResolveConflictAsync(string dbPath, int conflictId, string resolution, CancellationToken cancellationToken = default);

    /// <summary>
    /// Marks all unresolved conflicts in the given database as resolved with the specified
    /// <paramref name="resolution"/> string. Returns the number of conflicts resolved.
    /// </summary>
    Task<int> BatchResolveConflictsAsync(string dbPath, string resolution, CancellationToken cancellationToken = default);

    // ── Sync Folder Rules ───────────────────────────────────────────────────

    /// <summary>Gets all sync folder rules (manual selective-sync + size-limit decisions) for a context.</summary>
    Task<IReadOnlyList<SyncFolderRule>> GetSyncFolderRulesAsync(string dbPath, CancellationToken cancellationToken = default);

    /// <summary>
    /// Replaces the full set of sync folder rules for a context in one transaction.
    /// Any previously stored rules are deleted and the provided set is inserted.
    /// </summary>
    Task ReplaceSyncFolderRulesAsync(string dbPath, IReadOnlyList<SyncFolderRule> rules, CancellationToken cancellationToken = default);
}
