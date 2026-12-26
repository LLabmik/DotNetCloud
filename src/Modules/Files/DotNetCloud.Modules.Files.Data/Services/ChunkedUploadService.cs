using System.Text.Json;
using DotNetCloud.Core.Authorization;
using DotNetCloud.Core.Errors;
using DotNetCloud.Core.Events;
using DotNetCloud.Core.Events.Search;
using DotNetCloud.Modules.Files.DTOs;
using DotNetCloud.Modules.Files.Events;
using DotNetCloud.Modules.Files.Models;
using DotNetCloud.Modules.Files.Options;
using DotNetCloud.Modules.Files.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace DotNetCloud.Modules.Files.Data.Services;

/// <summary>
/// Manages chunked file uploads with content-addressable deduplication.
/// </summary>
internal sealed class ChunkedUploadService : IChunkedUploadService
{
    private readonly FilesDbContext _db;
    private readonly IFileStorageEngine _storageEngine;
    private readonly IQuotaService _quotaService;
    private readonly IEventBus _eventBus;
    private readonly IDeviceContext _deviceContext;
    private readonly ISyncChangeNotifier _syncNotifier;
    private readonly ILogger<ChunkedUploadService> _logger;
    private readonly long _maxFileSizeBytes;
    private readonly int _maxChunkSizeBytes;
    private readonly FileSystemOptions _fileSystemOptions;
    private readonly IFileVersioningSettingsProvider _versioningSettings;
    private readonly IPermissionService _permissions;
    private readonly IWholeFileStorageService? _wholeFileStorage;
    private readonly IMediaCaptureTimeService? _captureTimeService;

    public ChunkedUploadService(
        FilesDbContext db,
        IFileStorageEngine storageEngine,
        IQuotaService quotaService,
        IEventBus eventBus,
        IDeviceContext deviceContext,
        ISyncChangeNotifier syncNotifier,
        ILogger<ChunkedUploadService> logger,
        IOptions<FileUploadOptions> uploadOptions,
        IOptions<FileSystemOptions> fileSystemOptions,
        IFileVersioningSettingsProvider versioningSettings,
        IPermissionService permissionService,
        IWholeFileStorageService? wholeFileStorageService = null,
        IMediaCaptureTimeService? captureTimeService = null)
    {
        _db = db;
        _storageEngine = storageEngine;
        _quotaService = quotaService;
        _eventBus = eventBus;
        _deviceContext = deviceContext;
        _syncNotifier = syncNotifier;
        _logger = logger;
        _maxFileSizeBytes = uploadOptions.Value.MaxFileSizeBytes;
        _maxChunkSizeBytes = uploadOptions.Value.MaxChunkSizeBytes;
        _fileSystemOptions = fileSystemOptions.Value;
        _versioningSettings = versioningSettings;
        _permissions = permissionService;
        _wholeFileStorage = wholeFileStorageService;
        _captureTimeService = captureTimeService;
    }

    /// <inheritdoc />
    public async Task<UploadSessionDto> InitiateUploadAsync(InitiateUploadDto dto, CallerContext caller, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(dto);
        ArgumentNullException.ThrowIfNull(caller);

        await MountedWriteAccessGuard.EnsureWritableNodeAsync(_db, dto.TargetFileNodeId ?? Guid.Empty, cancellationToken);
        await MountedWriteAccessGuard.EnsureWritableFolderAsync(_db, dto.ParentId, cancellationToken);
        await ReadOnlyContentGuard.EnsureWritableAsync(_db, dto.TargetFileNodeId, "replace", cancellationToken);

        // Authorization: the guards above only cover mounted/read-only content. Without this the
        // caller could name any folder or file node and write into another user's tree.
        await EnsureWriteAccessAsync(dto.TargetFileNodeId, dto.ParentId, caller, cancellationToken);

        // A name is a single path segment. ValidateFilenameCompatibility only covers Windows
        // illegal characters, so separators and dot-segments must be rejected explicitly — they
        // would otherwise reach archive entries and client extractors.
        if (string.IsNullOrWhiteSpace(dto.FileName)
            || dto.FileName is "." or ".."
            || dto.FileName.IndexOfAny(['/', '\\', '\0']) >= 0)
        {
            throw new Core.Errors.ValidationException("Name", "The file name is not valid.");
        }

        FileService.ValidateFilenameCompatibility(dto.FileName, _fileSystemOptions);

        if (dto.TotalSize > _maxFileSizeBytes)
            throw new Core.Errors.ValidationException("TotalSize",
                $"File size {dto.TotalSize:N0} bytes exceeds the maximum allowed size of {_maxFileSizeBytes:N0} bytes.");

        // The chunk manifest is the contract. Without this a client can declare TotalSize = 1,
        // reserve one byte of quota, and then stream arbitrary data into the session.
        // A zero-byte file is the one legitimate exception: there is nothing to stream, so an empty
        // manifest is exactly right. The "new document" / blank-file flows initiate with TotalSize 0
        // and no chunk hashes, then complete immediately to create the empty node.
        if (dto.ChunkHashes.Count == 0 && dto.TotalSize > 0)
            throw new Core.Errors.ValidationException("ChunkHashes", "At least one chunk hash is required.");

        // The manifest is serialised into a text column and re-parsed on every chunk PUT. Bound it to
        // what the maximum file size can actually contain, and reject a zero-byte upload that claims
        // several chunks (the only legitimate zero-size manifest is empty).
        var maxManifestChunks = _maxChunkSizeBytes > 0
            ? (_maxFileSizeBytes / _maxChunkSizeBytes) + 1
            : _maxFileSizeBytes;

        if (dto.ChunkHashes.Count > maxManifestChunks)
            throw new Core.Errors.ValidationException("ChunkHashes",
                $"The chunk manifest declares {dto.ChunkHashes.Count:N0} chunks, more than the maximum file size allows.");

        if (dto.TotalSize == 0 && dto.ChunkHashes.Count > 1)
            throw new Core.Errors.ValidationException("ChunkHashes",
                "A zero-byte upload cannot declare more than one chunk.");

        if (dto.ChunkSizes is { Count: > 0 })
        {
            if (dto.ChunkSizes.Count != dto.ChunkHashes.Count)
                throw new Core.Errors.ValidationException("ChunkSizes",
                    $"ChunkSizes ({dto.ChunkSizes.Count}) must match ChunkHashes ({dto.ChunkHashes.Count}).");

            var declaredTotal = dto.ChunkSizes.Sum(size => (long)size);
            if (declaredTotal != dto.TotalSize)
                throw new Core.Errors.ValidationException("TotalSize",
                    $"Declared chunk sizes sum to {declaredTotal:N0} bytes but TotalSize is {dto.TotalSize:N0} bytes.");
        }

        // Ensure every uploader has a quota row before checking available space.
        await _quotaService.GetOrCreateQuotaAsync(caller.UserId, caller, cancellationToken);

        // Atomically reserve the quota to prevent TOCTOU race conditions.
        if (!await _quotaService.TryReserveQuotaAsync(caller.UserId, dto.TotalSize, cancellationToken))
            throw new Core.Errors.ValidationException("Quota", "Insufficient storage quota for this upload.");

        // Identify which chunks already exist (dedup) — verify BOTH the DB record
        // AND that the blob actually exists on disk to prevent "ghost chunk" scenarios
        // where the record exists but the data was lost/never written.
        var candidateChunks = await _db.FileChunks
            .AsNoTracking()
            .Where(c => dto.ChunkHashes.Contains(c.ChunkHash) && c.ReferenceCount > 0)
            .Select(c => new { c.ChunkHash, c.StoragePath })
            .ToListAsync(cancellationToken);

        var existingHashes = new List<string>();
        foreach (var candidate in candidateChunks)
        {
            if (await _storageEngine.ExistsAsync(candidate.StoragePath, cancellationToken))
            {
                existingHashes.Add(candidate.ChunkHash);
            }
            else
            {
                _logger.LogWarning("Ghost chunk detected: hash {ChunkHash} exists in DB but blob missing on disk. Will re-request upload.",
                    candidate.ChunkHash[..12]);
            }
        }

        var existingSet = new HashSet<string>(existingHashes);
        var missingHashes = dto.ChunkHashes.Where(h => !existingSet.Contains(h)).ToList();

        var session = new ChunkedUploadSession
        {
            TargetFileNodeId = dto.TargetFileNodeId,
            TargetParentId = dto.ParentId,
            FileName = dto.FileName,
            TotalSize = dto.TotalSize,
            // A client that sends "" rather than null must still get the extension guess;
            // storing "" leaves the node with an unusable content type (WOPI GetFile 500).
            MimeType = string.IsNullOrWhiteSpace(dto.MimeType)
                ? GuessMimeTypeFromFileName(dto.FileName)
                : dto.MimeType,
            TotalChunks = dto.ChunkHashes.Count,
            ReceivedChunks = existingHashes.Count,
            ChunkManifest = JsonSerializer.Serialize(dto.ChunkHashes),
            ChunkSizesManifest = dto.ChunkSizes is { Count: > 0 }
                ? JsonSerializer.Serialize(dto.ChunkSizes)
                : null,
            PosixMode = dto.PosixMode,
            PosixOwnerHint = dto.PosixOwnerHint,
            UserId = caller.UserId,
            DeviceId = _deviceContext.DeviceId,
            Status = UploadSessionStatus.InProgress
        };

        _db.UploadSessions.Add(session);
        await _db.SaveChangesAsync(cancellationToken);

        _logger.LogInformation("Upload session {SessionId} initiated for '{FileName}' by {UserId}. {Existing}/{Total} chunks already exist.",
            session.Id, dto.FileName, caller.UserId, existingHashes.Count, dto.ChunkHashes.Count);

        if (session.DeviceId is null)
        {
            _logger.LogWarning("Upload session {SessionId} has NULL DeviceId at initiation (DeviceContext.DeviceId={ContextDeviceId}). Echo suppression will not work for this upload.",
                session.Id, _deviceContext.DeviceId);
        }

        return new UploadSessionDto
        {
            SessionId = session.Id,
            TotalChunks = session.TotalChunks,
            ReceivedChunks = session.ReceivedChunks,
            Status = session.Status,
            ExistingChunks = existingHashes,
            MissingChunks = missingHashes,
            ExpiresAt = session.ExpiresAt
        };
    }

    /// <summary>
    /// Requires read-write permission on the upload target and its parent folder.
    /// </summary>
    /// <remarks>
    /// A null (or empty) parent means the caller's own root, which only the caller owns, so no
    /// check is needed there. Everything else is a node the caller may have received as a
    /// read-only share, which must not be escalated to write by naming it in an upload request.
    /// </remarks>
    private async Task EnsureWriteAccessAsync(
        Guid? targetFileNodeId,
        Guid? parentId,
        CallerContext caller,
        CancellationToken cancellationToken)
    {
        if (targetFileNodeId.HasValue && targetFileNodeId.Value != Guid.Empty)
        {
            await _permissions.RequirePermissionAsync(
                targetFileNodeId.Value, caller, SharePermission.ReadWrite, cancellationToken);
        }

        if (parentId.HasValue && parentId.Value != Guid.Empty)
        {
            await _permissions.RequirePermissionAsync(
                parentId.Value, caller, SharePermission.ReadWrite, cancellationToken);
        }
    }

    /// <inheritdoc />
    public async Task UploadChunkAsync(Guid sessionId, string chunkHash, ReadOnlyMemory<byte> data, CallerContext caller, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(caller);
        ArgumentException.ThrowIfNullOrWhiteSpace(chunkHash);

        // Per-chunk ceiling: protects the shared data volume from an unbounded stream.
        if (data.Length > _maxChunkSizeBytes)
            throw new Core.Errors.ValidationException("Chunk",
                $"Chunk of {data.Length:N0} bytes exceeds the maximum chunk size of {_maxChunkSizeBytes:N0} bytes.");

        var session = await GetActiveSessionAsync(sessionId, caller, cancellationToken);

        // No single chunk can be larger than the file it belongs to.
        if (data.Length > session.TotalSize)
            throw new Core.Errors.ValidationException("Chunk",
                "Chunk is larger than the declared file size for this session.");

        var manifest = JsonSerializer.Deserialize<List<string>>(session.ChunkManifest)!;
        if (!manifest.Contains(chunkHash))
            throw new Core.Errors.ValidationException("ChunkHash", "Chunk hash not found in the session manifest.");

        // Verify data hash
        var computedHash = ContentHasher.ComputeHash(data.Span);
        if (!string.Equals(computedHash, chunkHash, StringComparison.OrdinalIgnoreCase))
            throw new Core.Errors.ValidationException("ChunkHash", "Uploaded data does not match the declared chunk hash.");

        // Check if chunk already exists (concurrent upload or dedup)
        var existingChunk = await _db.FileChunks
            .FirstOrDefaultAsync(c => c.ChunkHash == chunkHash, cancellationToken);

        if (existingChunk is null)
        {
            var storagePath = ContentHasher.GetChunkStoragePath(chunkHash);
            await _storageEngine.WriteChunkAsync(storagePath, data, cancellationToken);

            _db.FileChunks.Add(new FileChunk
            {
                ChunkHash = chunkHash,
                Size = data.Length,
                StoragePath = storagePath,
                ReferenceCount = 0 // Will be incremented on CompleteUpload
            });
        }
        else if (!await _storageEngine.ExistsAsync(existingChunk.StoragePath, cancellationToken))
        {
            // Ghost chunk: DB record exists but blob is missing on disk. Re-write it.
            _logger.LogWarning("Re-writing ghost chunk blob for hash {ChunkHash}", chunkHash[..12]);
            await _storageEngine.WriteChunkAsync(existingChunk.StoragePath, data, cancellationToken);
        }

        session.ReceivedChunks++;
        session.UpdatedAt = DateTime.UtcNow;

        try
        {
            await _db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (DbExceptionClassifier.IsUniqueConstraintViolation(ex))
        {
            // Another concurrent upload won the race for the same chunk hash.
            // Detach the duplicate chunk entity and re-save only the session progress.
            _db.ChangeTracker.Clear();

            session = await GetActiveSessionAsync(sessionId, caller, cancellationToken);
            session.ReceivedChunks++;
            session.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync(cancellationToken);
        }

        _logger.LogDebug("Chunk {ChunkHash} uploaded for session {SessionId}. {Received}/{Total}",
            chunkHash, sessionId, session.ReceivedChunks, session.TotalChunks);
    }

    /// <inheritdoc />
    public async Task<FileNodeDto> CompleteUploadAsync(Guid sessionId, CallerContext caller, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(caller);

        var session = await GetActiveSessionAsync(sessionId, caller, cancellationToken);

        if (session.TargetFileNodeId.HasValue)
        {
            await MountedWriteAccessGuard.EnsureWritableNodeAsync(_db, session.TargetFileNodeId.Value, cancellationToken);
            await ReadOnlyContentGuard.EnsureWritableAsync(_db, session.TargetFileNodeId, "replace", cancellationToken);
        }

        await MountedWriteAccessGuard.EnsureWritableFolderAsync(_db, session.TargetParentId, cancellationToken);

        // Re-check before mutating: the share may have been downgraded or revoked since the
        // session was initiated, and completion is the point where bytes become visible.
        await EnsureWriteAccessAsync(session.TargetFileNodeId, session.TargetParentId, caller, cancellationToken);

        var manifest = JsonSerializer.Deserialize<List<string>>(session.ChunkManifest)!;

        // Load every chunk the manifest needs once, keyed by hash. The previous code ran a
        // FirstOrDefaultAsync per manifest entry inside the completion transaction — thousands of
        // round trips for a large file, all while the transaction and connection stayed open.
        var chunksByHash = await _db.FileChunks
            .Where(c => manifest.Contains(c.ChunkHash))
            .ToDictionaryAsync(c => c.ChunkHash, c => c, cancellationToken);

        var missing = manifest
            .Distinct(StringComparer.Ordinal)
            .Where(hash => !chunksByHash.ContainsKey(hash))
            .ToList();

        if (missing.Count > 0)
        {
            // Update session to reflect reality — prevents stale ReceivedChunks from
            // misleading clients after orphaned chunks are garbage-collected.
            session.ReceivedChunks = chunksByHash.Count;
            session.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync(cancellationToken);
            throw new Core.Errors.ValidationException("Chunks", $"Missing {missing.Count} chunk(s). Upload them before completing.");
        }

        // Stored bytes are the single source of truth. The client-declared TotalSize only reserved
        // quota; the real size is what is actually on disk, so a session that declared 1 byte but
        // stored 64 MiB must not be recorded as a 1-byte file.
        long actualTotalSize = 0;
        foreach (var hash in manifest)
        {
            actualTotalSize += chunksByHash[hash].Size;
        }

        if (actualTotalSize != session.TotalSize)
        {
            throw new Core.Errors.ValidationException("TotalSize",
                $"The uploaded chunks total {actualTotalSize:N0} bytes but the session declared {session.TotalSize:N0} bytes.");
        }

        // Create or update the file node
        var contentHash = ContentHasher.ComputeManifestHash(manifest);
        var storagePath = ContentHasher.GetFileStoragePath(contentHash);

        FileNode fileNode = null!;
        FileVersion version = null!;
        long quotaDelta = 0;

        // Wrap DB mutations in an execution-strategy-aware transaction to ensure
        // FileNode/FileVersion/FileVersionChunks are atomic.  NpgsqlRetryingExecutionStrategy
        // does not allow bare BeginTransactionAsync — the whole unit must be wrapped in
        // CreateExecutionStrategy().ExecuteAsync() so EF can replay on transient failures.
        // InMemory provider does not support transactions, so skip in test scenarios.
        var useTransaction = !ChunkReferenceHelper.IsInMemoryProvider(_db);

        async Task ExecuteTransactionBody()
        {
            var transaction = useTransaction ? await _db.Database.BeginTransactionAsync(cancellationToken) : null;
            try
            {

                if (session.TargetFileNodeId.HasValue)
                {
                    fileNode = await _db.FileNodes.FindAsync([session.TargetFileNodeId.Value], cancellationToken)
                        ?? throw new NotFoundException("FileNode", session.TargetFileNodeId.Value);
                    quotaDelta = actualTotalSize - fileNode.Size; // size delta for file update
                    fileNode.Size = actualTotalSize;
                    fileNode.ContentHash = contentHash;
                    fileNode.StoragePath = storagePath;
                    fileNode.CurrentVersion++;
                    fileNode.UpdatedAt = DateTime.UtcNow;
                    // Preserve existing POSIX metadata when Windows client re-uploads (sends null)
                    fileNode.PosixMode = session.PosixMode ?? fileNode.PosixMode;
                    fileNode.PosixOwnerHint = session.PosixOwnerHint ?? fileNode.PosixOwnerHint;
                    fileNode.OriginatingDeviceId = session.DeviceId ?? _deviceContext.DeviceId ?? fileNode.OriginatingDeviceId;
                }
                else
                {
                    // Compute parent path for new file
                    string parentPath = "";
                    int parentDepth = -1;
                    var ownerId = caller.UserId;

                    if (session.TargetParentId.HasValue)
                    {
                        var parent = await _db.FileNodes.FindAsync([session.TargetParentId.Value], cancellationToken);
                        if (parent is not null)
                        {
                            parentPath = parent.MaterializedPath;
                            parentDepth = parent.Depth;
                            // A file uploaded into someone else's shared folder belongs to the folder
                            // owner: it survives the uploader's erasure and is charged to the owner's quota.
                            ownerId = parent.OwnerId;
                        }
                    }

                    IQueryable<FileNode> siblingQuery = session.TargetParentId.HasValue
                        ? _db.FileNodes.Where(n => n.ParentId == session.TargetParentId.Value)
                        : _db.FileNodes.Where(n => n.OwnerId == caller.UserId && n.ParentId == null);

                    // If a file with the same name already exists, treat as a version update
                    var existingNode = await siblingQuery
                        .Where(n => n.Name == session.FileName && n.NodeType == FileNodeType.File)
                        .FirstOrDefaultAsync(cancellationToken);

                    if (existingNode is not null)
                    {
                        // A same-name upload would replace the user's default-content copy. That is an
                        // edit of the default file, which is not allowed: copy it first.
                        if (existingNode.IsReadOnly)
                            throw new FileReadOnlyException("replace");

                        // Re-upload of same file → create new version of the existing node
                        quotaDelta = actualTotalSize - existingNode.Size;
                        existingNode.Size = actualTotalSize;
                        existingNode.ContentHash = contentHash;
                        existingNode.StoragePath = storagePath;
                        existingNode.CurrentVersion++;
                        existingNode.UpdatedAt = DateTime.UtcNow;
                        existingNode.PosixMode = session.PosixMode ?? existingNode.PosixMode;
                        existingNode.PosixOwnerHint = session.PosixOwnerHint ?? existingNode.PosixOwnerHint;
                        existingNode.OriginatingDeviceId = session.DeviceId ?? _deviceContext.DeviceId ?? existingNode.OriginatingDeviceId;
                        if (string.IsNullOrWhiteSpace(existingNode.MimeType) && !string.IsNullOrWhiteSpace(session.MimeType))
                            existingNode.MimeType = session.MimeType;
                        fileNode = existingNode;
                    }
                    else
                    {
                        // Guard against case-insensitive name collisions before creating the node.
                        if (_fileSystemOptions.EnforceCaseInsensitiveUniqueness)
                        {
                            var conflictingName = await siblingQuery
                                .Where(n => n.Name.ToLower() == session.FileName.ToLower() && n.Name != session.FileName)
                                .Select(n => n.Name)
                                .FirstOrDefaultAsync(cancellationToken);

                            if (conflictingName is not null)
                                throw new NameConflictException(conflictingName);
                        }

                        fileNode = new FileNode
                        {
                            Name = session.FileName,
                            NodeType = FileNodeType.File,
                            MimeType = session.MimeType,
                            Size = actualTotalSize,
                            ParentId = session.TargetParentId,
                            OwnerId = ownerId,
                            ContentHash = contentHash,
                            StoragePath = storagePath,
                            Depth = parentDepth + 1,
                            PosixMode = session.PosixMode,
                            PosixOwnerHint = session.PosixOwnerHint,
                            OriginatingDeviceId = session.DeviceId ?? _deviceContext.DeviceId
                        };

                        if (fileNode.OriginatingDeviceId is null)
                        {
                            _logger.LogWarning("CompleteUpload: new FileNode '{FileName}' has NULL OriginatingDeviceId (session.DeviceId={SessionDeviceId}, context.DeviceId={ContextDeviceId}).",
                                session.FileName, session.DeviceId, _deviceContext.DeviceId);
                        }

                        fileNode.MaterializedPath = string.IsNullOrEmpty(parentPath)
                            ? $"/{fileNode.Id}"
                            : $"{parentPath}/{fileNode.Id}";

                        _db.FileNodes.Add(fileNode);
                        quotaDelta = actualTotalSize; // full size for new file
                    }
                }

                // Create file version
                version = new FileVersion
                {
                    FileNodeId = fileNode.Id,
                    VersionNumber = fileNode.CurrentVersion,
                    Size = actualTotalSize,
                    ContentHash = contentHash,
                    StoragePath = storagePath,
                    MimeType = session.MimeType,
                    CreatedByUserId = caller.UserId,
                    PosixMode = fileNode.PosixMode
                };
                _db.FileVersions.Add(version);

                // Create version-chunk mappings and collect chunk IDs for batched refcount increment.
                var chunkSizes = session.ChunkSizesManifest is not null
                    ? JsonSerializer.Deserialize<List<int>>(session.ChunkSizesManifest)!
                    : null;

                long byteOffset = 0;
                var chunkIds = new List<Guid>(manifest.Count);
                var chunkEntities = new List<FileChunk>(manifest.Count);
                for (var i = 0; i < manifest.Count; i++)
                {
                    if (!chunksByHash.TryGetValue(manifest[i], out var chunk))
                    {
                        throw new Core.Errors.ValidationException("Chunks",
                            $"Chunk '{manifest[i][..12]}…' was removed during completion. Retry the upload.");
                    }

                    var chunkSize = chunkSizes?[i] ?? chunk.Size;

                    _db.FileVersionChunks.Add(new FileVersionChunk
                    {
                        FileVersionId = version.Id,
                        FileChunkId = chunk.Id,
                        SequenceIndex = i,
                        Offset = byteOffset,
                        ChunkSize = chunkSize
                    });

                    byteOffset += chunkSize;
                    chunkIds.Add(chunk.Id);
                    chunkEntities.Add(chunk);
                }

                // Batch increment all chunk refcounts in a single DB round-trip.
                await ChunkReferenceHelper.IncrementBatchAsync(_db, chunkIds, cancellationToken);

                // Detach all chunk entities so EF doesn't overwrite the atomically-set values.
                if (!ChunkReferenceHelper.IsInMemoryProvider(_db))
                {
                    foreach (var chunk in chunkEntities)
                        _db.Entry(chunk).State = EntityState.Detached;
                }

                // Mark session as completed
                session.Status = UploadSessionStatus.Completed;
                session.TargetFileNodeId = fileNode.Id;
                session.UpdatedAt = DateTime.UtcNow;

                await SyncCursorHelper.AssignNextSequenceAsync(_db, fileNode, fileNode.OwnerId, _syncNotifier, cancellationToken);

                try
                {
                    await _db.SaveChangesAsync(cancellationToken);
                }
                catch (DbUpdateException ex) when (DbExceptionClassifier.IsUniqueConstraintViolation(ex))
                {
                    // Another concurrent upload won the race for the same filename in the same folder.
                    // Discard tracked changes and return the existing node (idempotent behavior).
                    _db.ChangeTracker.Clear();

                    var scope = session.TargetParentId.HasValue ? "this folder" : "the root level";
                    throw new Core.Errors.ValidationException("Name", $"A node named '{session.FileName}' already exists in {scope}.");
                }

                if (transaction is not null)
                    await transaction.CommitAsync(cancellationToken);

            } // end transaction try
            finally
            {
                if (transaction is not null)
                    await transaction.DisposeAsync();
            }
        } // end ExecuteTransactionBody

        if (useTransaction)
        {
            var strategy = _db.Database.CreateExecutionStrategy();
            await strategy.ExecuteAsync(ExecuteTransactionBody);
        }
        else
        {
            await ExecuteTransactionBody();
        }

        // Update quota usage in real time (outside transaction — idempotent).
        // Quota was already reserved at initiate time via TryReserveQuotaAsync.
        // For new files: quotaDelta == session.TotalSize (reserved), so adjust is 0.
        // For version updates (re-upload): quotaDelta = newSize - oldSize, so
        // we need to release the old file size that is no longer counted.
        var reservedQuota = session.TotalSize;
        if (fileNode.OwnerId == caller.UserId)
        {
            var finalQuotaAdjustment = quotaDelta - reservedQuota;
            if (finalQuotaAdjustment != 0)
                await _quotaService.AdjustUsedBytesAsync(caller.UserId, finalQuotaAdjustment, cancellationToken);
        }
        else
        {
            // The caller reserved the space at initiate time, but the node belongs to the folder
            // owner. Release the caller's reservation and charge the owner only the size change.
            if (reservedQuota != 0)
                await _quotaService.AdjustUsedBytesAsync(caller.UserId, -reservedQuota, cancellationToken);

            if (quotaDelta != 0)
                await _quotaService.AdjustUsedBytesAsync(fileNode.OwnerId, quotaDelta, cancellationToken);
        }

        // Enforce the version retention policy as the file changes. The version row for the new
        // content is always written (the chunk mappings hang off it), so "versioning disabled" and a
        // version cap both mean: keep the new version and release the older ones right away instead of
        // waiting for the next scheduled sweep.
        var retentionOptions = await _versioningSettings.GetAsync(cancellationToken);
        var retention = await VersionRetentionEnforcer.ApplyAsync(_db, fileNode.Id, retentionOptions, cancellationToken);
        if (retention.PrunedCount > 0)
        {
            await _db.SaveChangesAsync(cancellationToken);
            _logger.LogInformation("File {FileNodeId} '{FileName}': released {Count} version(s) per the version retention policy.",
                fileNode.Id, fileNode.Name, retention.PrunedCount);
        }

        // Reap the blobs of any pruned whole-file versions that nothing else references.
        foreach (var prunedPath in retention.PrunedWholeFilePaths)
            await WholeFileBlobCleanup.DeleteIfUnreferencedAsync(_db, _storageEngine, prunedPath, cancellationToken);

        // Immutable media (photos/music/video) is stored as a single whole-file blob instead of
        // chunks, so reads can serve the blob directly. Conversion is idempotent and safe.
        if (_wholeFileStorage is not null)
        {
            await _wholeFileStorage.ConvertVersionToWholeFileAsync(version.Id, cancellationToken);
        }

        // Photo listings show when a picture was taken: read the EXIF capture time straight from the
        // just-written whole-file blob. (The module host's event bus has no subscribers, so this must
        // not depend on FileUploadedEvent handlers.)
        if (_captureTimeService is not null)
        {
            await _captureTimeService.TryCaptureFromStorageAsync(
                fileNode.Id, fileNode.StoragePath, fileNode.MimeType, cancellationToken);
        }

        await _eventBus.PublishAsync(new FileUploadedEvent
        {
            EventId = Guid.CreateVersion7(),
            CreatedAt = DateTime.UtcNow,
            FileNodeId = fileNode.Id,
            FileName = fileNode.Name,
            Size = fileNode.Size,
            MimeType = fileNode.MimeType,
            ParentId = fileNode.ParentId,
            UploadedByUserId = caller.UserId,
            StoragePath = storagePath
        }, caller, cancellationToken);

        await _eventBus.PublishAsync(new SearchIndexRequestEvent
        {
            EventId = Guid.CreateVersion7(),
            CreatedAt = DateTime.UtcNow,
            ModuleId = "files",
            EntityId = fileNode.Id.ToString(),
            Action = SearchIndexAction.Index
        }, caller, cancellationToken);

        _logger.LogInformation("Upload session {SessionId} completed. File {FileNodeId} '{FileName}' created/updated.",
            sessionId, fileNode.Id, fileNode.Name);

        return new FileNodeDto
        {
            Id = fileNode.Id,
            Name = fileNode.Name,
            NodeType = fileNode.NodeType.ToString(),
            MimeType = fileNode.MimeType,
            Size = fileNode.Size,
            ParentId = fileNode.ParentId,
            OwnerId = fileNode.OwnerId,
            CurrentVersion = fileNode.CurrentVersion,
            IsFavorite = fileNode.IsFavorite,
            ContentHash = fileNode.ContentHash,
            CreatedAt = fileNode.CreatedAt,
            UpdatedAt = fileNode.UpdatedAt,
            CapturedAt = fileNode.CapturedAtUtc,
            PosixMode = fileNode.PosixMode,
            PosixOwnerHint = fileNode.PosixOwnerHint
        };
    }

    /// <summary>
    /// Guesses a MIME type from a file name's extension when the client sends null.
    /// The mapping is shared with the default-content import path so both produce the same value.
    /// </summary>
    private static string? GuessMimeTypeFromFileName(string fileName) =>
        MimeTypeGuesser.FromFileName(fileName);

    /// <inheritdoc />
    public async Task CancelUploadAsync(Guid sessionId, CallerContext caller, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(caller);

        var session = await GetActiveSessionAsync(sessionId, caller, cancellationToken);

        session.Status = UploadSessionStatus.Cancelled;
        session.UpdatedAt = DateTime.UtcNow;

        await _db.SaveChangesAsync(cancellationToken);

        // Release the reserved quota that was never used for a real file
        await _quotaService.AdjustUsedBytesAsync(caller.UserId, -session.TotalSize, cancellationToken);

        _logger.LogInformation("Upload session {SessionId} cancelled by {UserId}, released {TotalSize} bytes of reserved quota",
            sessionId, caller.UserId, session.TotalSize);
    }

    /// <inheritdoc />
    public async Task<UploadSessionDto?> GetSessionAsync(Guid sessionId, CallerContext caller, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(caller);

        var session = await _db.UploadSessions
            .AsNoTracking()
            .FirstOrDefaultAsync(s => s.Id == sessionId, cancellationToken);

        if (session is null || (session.UserId != caller.UserId && caller.Type != CallerType.System))
            return null;

        var manifest = JsonSerializer.Deserialize<List<string>>(session.ChunkManifest)!;
        var existingHashes = await _db.FileChunks
            .AsNoTracking()
            .Where(c => manifest.Contains(c.ChunkHash))
            .Select(c => c.ChunkHash)
            .ToListAsync(cancellationToken);

        var existingSet = new HashSet<string>(existingHashes);

        return new UploadSessionDto
        {
            SessionId = session.Id,
            TotalChunks = session.TotalChunks,
            ReceivedChunks = session.ReceivedChunks,
            Status = session.Status,
            ExistingChunks = existingHashes,
            MissingChunks = manifest.Where(h => !existingSet.Contains(h)).ToList(),
            ExpiresAt = session.ExpiresAt
        };
    }

    private async Task<ChunkedUploadSession> GetActiveSessionAsync(Guid sessionId, CallerContext caller, CancellationToken cancellationToken)
    {
        var session = await _db.UploadSessions
            .FirstOrDefaultAsync(s => s.Id == sessionId, cancellationToken)
            ?? throw new NotFoundException("UploadSession", sessionId);

        if (session.UserId != caller.UserId && caller.Type != CallerType.System)
            throw new ForbiddenException("You do not own this upload session.");

        if (session.Status != UploadSessionStatus.InProgress)
            throw new Core.Errors.InvalidOperationException("Upload session is not active.");

        if (session.ExpiresAt < DateTime.UtcNow)
        {
            session.Status = UploadSessionStatus.Expired;
            await _db.SaveChangesAsync(cancellationToken);
            throw new Core.Errors.InvalidOperationException("Upload session has expired.");
        }

        return session;
    }

}
