using DotNetCloud.Core.Authorization;
using DotNetCloud.Core.Errors;
using DotNetCloud.Core.Events;
using DotNetCloud.Core.Events.Search;
using DotNetCloud.Modules.Files.DTOs;
using DotNetCloud.Modules.Files.Events;
using DotNetCloud.Modules.Files.Models;
using DotNetCloud.Modules.Files.Services;
using IUserDirectory = DotNetCloud.Core.Capabilities.IUserDirectory;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace DotNetCloud.Modules.Files.Data.Services;

/// <summary>
/// Core WOPI operations for Collabora Online integration.
/// Reads/writes file content via the storage engine and creates new versions on save.
/// </summary>
internal sealed class WopiService : IWopiService
{
    private readonly FilesDbContext _db;
    private readonly IDownloadService _downloadService;
    private readonly IFileStorageEngine _storageEngine;
    private readonly IPermissionService _permissionService;
    private readonly IEventBus _eventBus;
    private readonly ILogger<WopiService> _logger;
    private readonly IFileVersioningSettingsProvider _versioningSettings;
    private readonly ISyncChangeNotifier _syncNotifier;
    private readonly IUserDirectory? _userDirectory;
    private readonly IQuotaService? _quotaService;

    public WopiService(
        FilesDbContext db,
        IDownloadService downloadService,
        IFileStorageEngine storageEngine,
        IPermissionService permissionService,
        IEventBus eventBus,
        ILogger<WopiService> logger,
        IFileVersioningSettingsProvider versioningSettings,
        ISyncChangeNotifier syncNotifier,
        IUserDirectory? userDirectory = null,
        IQuotaService? quotaService = null)
    {
        _db = db;
        _downloadService = downloadService;
        _storageEngine = storageEngine;
        _permissionService = permissionService;
        _eventBus = eventBus;
        _logger = logger;
        _versioningSettings = versioningSettings;
        _syncNotifier = syncNotifier;
        _userDirectory = userDirectory;
        _quotaService = quotaService;
    }

    /// <inheritdoc />
    public async Task<WopiCheckFileInfoResponse?> CheckFileInfoAsync(Guid fileId, CallerContext caller, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(caller);

        var node = await _db.FileNodes
            .AsNoTracking()
            .FirstOrDefaultAsync(n => n.Id == fileId && !n.IsDeleted, cancellationToken);

        if (node is null)
            return null;

        var permission = await _permissionService.GetEffectivePermissionAsync(fileId, caller, cancellationToken);
        if (permission is null)
            return null;

        bool canWrite = permission >= SharePermission.ReadWrite;

        return new WopiCheckFileInfoResponse
        {
            BaseFileName = node.Name,
            OwnerId = node.OwnerId.ToString(),
            Size = node.Size,
            Version = $"{node.CurrentVersion}_{node.UpdatedAt.Ticks}",
            UserCanWrite = canWrite,
            SupportsUpdate = canWrite,
            SHA256 = node.ContentHash ?? string.Empty,
            LastModifiedTime = node.UpdatedAt.ToString("O"),
            UserId = caller.UserId.ToString(),
            UserFriendlyName = await ResolveUserFriendlyNameAsync(caller.UserId, cancellationToken),
            IsAnonymousUser = false
        };
    }

    /// <summary>
    /// Resolves the display name Collabora shows for the editing user ("UserFriendlyName").
    /// Falls back to the user's GUID when the user directory capability is unavailable or the
    /// user cannot be resolved — a directory lookup must never fail opening a document.
    /// </summary>
    private async Task<string> ResolveUserFriendlyNameAsync(Guid userId, CancellationToken cancellationToken)
    {
        if (_userDirectory is null)
            return userId.ToString();

        try
        {
            var names = await _userDirectory.GetDisplayNamesAsync([userId], cancellationToken);
            if (names.TryGetValue(userId, out var displayName) && !string.IsNullOrWhiteSpace(displayName))
                return TruncateForWopi(displayName);

            _logger.LogDebug("No display name resolved for user {UserId}; falling back to the user id", userId);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to resolve display name for user {UserId}; falling back to the user id", userId);
        }

        return userId.ToString();
    }

    /// <summary>
    /// WOPI caps <c>UserFriendlyName</c> at 128 characters; longer values are rejected by
    /// Collabora or truncated when rendered.
    /// </summary>
    private static string TruncateForWopi(string value) =>
        value.Length <= 128 ? value : value[..128];

    /// <inheritdoc />
    public async Task<(Stream Content, string MimeType, string FileName)?> GetFileAsync(Guid fileId, CallerContext caller, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(caller);

        var node = await _db.FileNodes
            .AsNoTracking()
            .FirstOrDefaultAsync(n => n.Id == fileId && !n.IsDeleted, cancellationToken);

        if (node is null)
            return null;

        await _permissionService.RequirePermissionAsync(fileId, caller, SharePermission.Read, cancellationToken);

        var stream = await _downloadService.DownloadCurrentAsync(fileId, caller, cancellationToken);

        // An empty MIME type (a client that sent "" instead of null) must fall back too:
        // ControllerBase.File parses the content type strictly, so "" throws FormatException
        // and turns WOPI GetFile into a 500 — Collabora then closes the session and shows its
        // generic "reverse proxy might be misconfigured" banner.
        var mimeType = string.IsNullOrWhiteSpace(node.MimeType) ? "application/octet-stream" : node.MimeType;

        _logger.LogInformation("WOPI GetFile: {FileId} ({FileName}), user {UserId}", fileId, node.Name, caller.UserId);

        return (stream, mimeType, node.Name);
    }

    /// <inheritdoc />
    public async Task<string> PutFileAsync(Guid fileId, Stream content, CallerContext caller, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(caller);

        var node = await _db.FileNodes
            .FirstOrDefaultAsync(n => n.Id == fileId && !n.IsDeleted, cancellationToken)
            ?? throw new Core.Errors.NotFoundException($"File {fileId} not found.");

        if (node.NodeType != FileNodeType.File)
            throw new Core.Errors.InvalidOperationException("Cannot save content to a folder.");

        if (node.IsReadOnly)
            throw new FileReadOnlyException("edit");

        await _permissionService.RequirePermissionAsync(fileId, caller, SharePermission.ReadWrite, cancellationToken);

        // Stream the save to a private temp file while hashing 4 MiB chunks. The old code kept every
        // chunk as a byte[] in a list, so a 1.5 GiB .ods save allocated more than 1.5 GiB of managed
        // memory before touching the database.
        var chunkHashes = new List<string>();
        var chunkSizes = new List<int>();
        long totalSize = 0;
        var tempPath = Path.Combine(Path.GetTempPath(), $"dnc-wopi-{Guid.NewGuid():N}.tmp");
        var quotaDelta = 0L;
        var reservedQuota = false;
        string manifestHash;
        Dictionary<string, FileChunk> chunksByHash;

        try
        {
            await using (var tempWrite = new FileStream(
                tempPath,
                FileMode.CreateNew,
                FileAccess.Write,
                System.IO.FileShare.None,
                bufferSize: 81920,
                options: FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                var buffer = new byte[ContentHasher.DefaultChunkSize];
                int bytesRead;
                while ((bytesRead = await ContentHasher.ReadFullChunkAsync(content, buffer, cancellationToken)) > 0)
                {
                    chunkHashes.Add(ContentHasher.ComputeHash(buffer.AsSpan(0, bytesRead)));
                    chunkSizes.Add(bytesRead);
                    totalSize += bytesRead;
                    await tempWrite.WriteAsync(buffer.AsMemory(0, bytesRead), cancellationToken);
                }
            }

            manifestHash = ContentHasher.ComputeManifestHash(chunkHashes);

            // Byte-identical saves must not grow the version history. Collabora autosaves every
            // AutoSaveIntervalSeconds and flushes again on close, so without this guard a single
            // editing session adds several identical FileVersion rows. Refresh UpdatedAt so the
            // returned LastModifiedTime still advances (hosts treat a stale value as a failed save
            // and retry), but leave the version counter, size and content hash untouched, and skip
            // the chunk storage and change events — nothing about the content changed.
            if (!string.IsNullOrEmpty(node.ContentHash)
                && string.Equals(node.ContentHash, manifestHash, StringComparison.Ordinal))
            {
                node.UpdatedAt = DateTime.UtcNow;
                await _db.SaveChangesAsync(cancellationToken);
                TryDeleteFile(tempPath);

                _logger.LogInformation(
                    "WOPI PutFile: {FileId} ({FileName}) content unchanged (v{Version}, {Size} bytes, hash {Hash}); skipped new version.",
                    fileId, node.Name, node.CurrentVersion, node.Size, manifestHash);

                return node.UpdatedAt.ToString("O");
            }

            // A web-editor save grows the user's stored bytes just like an upload. Reserve the
            // increase atomically before storing anything; a decrease is released after the save.
            quotaDelta = totalSize - node.Size;
            if (quotaDelta > 0 && _quotaService is not null)
            {
                if (!await _quotaService.TryReserveQuotaAsync(node.OwnerId, quotaDelta, cancellationToken))
                    throw new Core.Errors.ValidationException("Quota", "Insufficient storage quota for this save.");

                reservedQuota = true;
            }

            // Store new chunks (deduplication: skip existing) and track by hash for mapping. Chunks
            // are read back from the temp file one at a time, so memory stays at one chunk.
            chunksByHash = new Dictionary<string, FileChunk>(chunkHashes.Count, StringComparer.Ordinal);
            await using (var tempRead = new FileStream(
                tempPath,
                FileMode.Open,
                FileAccess.Read,
                System.IO.FileShare.Read,
                bufferSize: 81920,
                options: FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                for (var i = 0; i < chunkHashes.Count; i++)
                {
                    var hash = chunkHashes[i];
                    var data = new byte[chunkSizes[i]];
                    await tempRead.ReadExactlyAsync(data, cancellationToken);

                    if (chunksByHash.TryGetValue(hash, out var repeated))
                    {
                        // The same content appears again in this save; count the extra reference.
                        if (_db.Entry(repeated).State == EntityState.Added)
                            repeated.ReferenceCount++;
                        else
                            await ChunkReferenceHelper.IncrementAsync(_db, repeated.Id, cancellationToken);
                        continue;
                    }

                    var existing = await _db.FileChunks
                        .FirstOrDefaultAsync(c => c.ChunkHash == hash, cancellationToken);

                    if (existing is not null)
                    {
                        await ChunkReferenceHelper.IncrementAsync(_db, existing.Id, cancellationToken);
                        if (!ChunkReferenceHelper.IsInMemoryProvider(_db))
                            _db.Entry(existing).State = EntityState.Detached;

                        chunksByHash[hash] = existing;
                    }
                    else
                    {
                        var storagePath = ContentHasher.GetChunkStoragePath(hash);
                        await _storageEngine.WriteChunkAsync(storagePath, data, cancellationToken);

                        var newChunk = new FileChunk
                        {
                            ChunkHash = hash,
                            Size = data.Length,
                            StoragePath = storagePath,
                            ReferenceCount = 1
                        };
                        _db.FileChunks.Add(newChunk);
                        chunksByHash[hash] = newChunk;
                    }
                }
            }
        }
        catch
        {
            TryDeleteFile(tempPath);
            if (reservedQuota && _quotaService is not null)
                await _quotaService.AdjustUsedBytesAsync(node.OwnerId, -quotaDelta, cancellationToken);
            throw;
        }

        TryDeleteFile(tempPath);

        // Create new version
        var newVersionNumber = node.CurrentVersion + 1;
        var fileVersion = new FileVersion
        {
            FileNodeId = fileId,
            VersionNumber = newVersionNumber,
            Size = totalSize,
            ContentHash = manifestHash,
            StoragePath = ContentHasher.GetFileStoragePath(manifestHash),
            MimeType = node.MimeType,
            CreatedByUserId = caller.UserId
        };
        _db.FileVersions.Add(fileVersion);

        // Create version-chunk mappings using tracked entities. Record the byte offset and size so a
        // reader can seek within the reconstructed file without re-deriving them.
        long chunkOffset = 0;
        for (int i = 0; i < chunkHashes.Count; i++)
        {
            _db.FileVersionChunks.Add(new FileVersionChunk
            {
                FileVersionId = fileVersion.Id,
                FileChunkId = chunksByHash[chunkHashes[i]].Id,
                SequenceIndex = i,
                Offset = chunkOffset,
                ChunkSize = chunkSizes[i]
            });
            chunkOffset += chunkSizes[i];
        }

        // Update node metadata
        node.CurrentVersion = newVersionNumber;
        node.Size = totalSize;
        node.ContentHash = manifestHash;
        node.StoragePath = ContentHasher.GetFileStoragePath(manifestHash);
        node.UpdatedAt = DateTime.UtcNow;

        // A web-editor save is a server-originated change: clear the device stamp so the change
        // is not suppressed as "self-origin" for the device that last uploaded the file, then
        // stamp the owner's sync sequence so cursor-based clients see it in sync/changes and
        // receive the SSE notification.
        node.OriginatingDeviceId = null;
        await SyncCursorHelper.AssignNextSequenceAsync(_db, node, node.OwnerId, _syncNotifier, cancellationToken);

        try
        {
            await _db.SaveChangesAsync(cancellationToken);
        }
        catch
        {
            if (reservedQuota && _quotaService is not null)
                await _quotaService.AdjustUsedBytesAsync(node.OwnerId, -quotaDelta, cancellationToken);
            throw;
        }

        // The increase was reserved above; release a shrink now that the new size is durable.
        if (quotaDelta < 0 && _quotaService is not null)
            await _quotaService.AdjustUsedBytesAsync(node.OwnerId, quotaDelta, cancellationToken);

        // Apply the version policy immediately so a disabled or capped policy takes effect on save.
        var retentionOptions = await _versioningSettings.GetAsync(cancellationToken);
        var retention = await VersionRetentionEnforcer.ApplyAsync(_db, fileId, retentionOptions, cancellationToken);
        if (retention.PrunedCount > 0)
        {
            await _db.SaveChangesAsync(cancellationToken);
        }

        // Reap the blobs of any pruned whole-file versions that nothing else references.
        foreach (var prunedPath in retention.PrunedWholeFilePaths)
            await WholeFileBlobCleanup.DeleteIfUnreferencedAsync(_db, _storageEngine, prunedPath, cancellationToken);

        _logger.LogInformation("WOPI PutFile: {FileId} ({FileName}) → v{Version}, {Size} bytes, user {UserId}",
            fileId, node.Name, newVersionNumber, totalSize, caller.UserId);

        // Publish event
        await _eventBus.PublishAsync(new FileUploadedEvent
        {
            EventId = Guid.CreateVersion7(),
            CreatedAt = DateTime.UtcNow,
            FileNodeId = fileId,
            FileName = node.Name,
            UploadedByUserId = caller.UserId,
            Size = totalSize,
            MimeType = node.MimeType,
            ParentId = node.ParentId,
            StoragePath = node.StoragePath
        }, caller);

        await _eventBus.PublishAsync(new SearchIndexRequestEvent
        {
            EventId = Guid.CreateVersion7(),
            CreatedAt = DateTime.UtcNow,
            ModuleId = "files",
            EntityId = fileId.ToString(),
            Action = SearchIndexAction.Index
        }, caller);

        return node.UpdatedAt.ToString("O");
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch
        {
            // Best-effort cleanup only; the original save result is what matters.
        }
    }
}
