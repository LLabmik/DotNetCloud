using DotNetCloud.Core;
using DotNetCloud.Core.Authorization;
using DotNetCloud.Core.Errors;
using DotNetCloud.Modules.Files.Models;
using DotNetCloud.Modules.Files.Options;
using DotNetCloud.Modules.Files.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using System.IO.Compression;
using SharePermission = DotNetCloud.Modules.Files.Models.SharePermission;

namespace DotNetCloud.Modules.Files.Data.Services;

/// <summary>
/// Reconstructs file content from stored chunks for download.
/// </summary>
internal sealed class DownloadService : IDownloadService
{
    private readonly FilesDbContext _db;
    private readonly IFileStorageEngine _storageEngine;
    private readonly ILogger<DownloadService> _logger;
    private readonly IPermissionService _permissions;
    private readonly IShareAccessMembershipResolver? _shareAccessMembershipResolver;
    private readonly IWholeFileStorageService? _wholeFileStorage;
    private readonly string _tmpPath;
    private readonly long _maxZipSizeBytes;

    public DownloadService(
        FilesDbContext db,
        IFileStorageEngine storageEngine,
        ILogger<DownloadService> logger,
        IPermissionService permissions,
        IOptions<FileUploadOptions> uploadOptions,
        IShareAccessMembershipResolver? shareAccessMembershipResolver = null,
        IWholeFileStorageService? wholeFileStorageService = null)
    {
        _db = db;
        _storageEngine = storageEngine;
        _logger = logger;
        _permissions = permissions;
        _shareAccessMembershipResolver = shareAccessMembershipResolver;
        _wholeFileStorage = wholeFileStorageService;
        _tmpPath = uploadOptions.Value.TmpPath ?? Path.GetTempPath();
        _maxZipSizeBytes = uploadOptions.Value.MaxZipSizeBytes > 0
            ? uploadOptions.Value.MaxZipSizeBytes
            : 4_294_967_296L;
    }

    /// <inheritdoc />
    public async Task<Stream> DownloadCurrentAsync(Guid fileNodeId, CallerContext caller, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(caller);

        var node = await _db.FileNodes
            .AsNoTracking()
            .FirstOrDefaultAsync(n => n.Id == fileNodeId, cancellationToken)
            ;

        if (node is null)
        {
            var virtualStream = await TryDownloadMountedFileAsync(fileNodeId, caller, cancellationToken);
            if (virtualStream is not null)
            {
                return virtualStream;
            }

            throw new NotFoundException("FileNode", fileNodeId);
        }

        await _permissions.RequirePermissionAsync(fileNodeId, caller, SharePermission.Read, cancellationToken);

        if (node.NodeType != FileNodeType.File)
            throw new Core.Errors.InvalidOperationException("Cannot download a folder.");

        if (node.IsModuleOwned)
            throw new Core.Errors.InvalidOperationException(
                "Module-owned files have no stored content; open them in the owning module.");

        var latestVersion = await _db.FileVersions
            .AsNoTracking()
            .Where(v => v.FileNodeId == fileNodeId)
            .OrderByDescending(v => v.VersionNumber)
            .FirstOrDefaultAsync(cancellationToken);

        if (latestVersion is null)
        {
            // Pre-versioning file: try to find matching chunk and auto-repair.
            latestVersion = await TryAutoRepairMissingVersionAsync(node, cancellationToken);
            if (latestVersion is null)
                throw new NotFoundException("No version found for file.", fileNodeId);
        }

        return await BuildStreamFromVersionAsync(latestVersion.Id, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<Stream> DownloadVersionAsync(Guid fileVersionId, CallerContext caller, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(caller);

        var version = await _db.FileVersions
            .AsNoTracking()
            .FirstOrDefaultAsync(v => v.Id == fileVersionId, cancellationToken)
            ?? throw new NotFoundException("FileVersion", fileVersionId);

        await _permissions.RequirePermissionAsync(version.FileNodeId, caller, SharePermission.Read, cancellationToken);

        return await BuildStreamFromVersionAsync(version.Id, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<string>> GetChunkManifestAsync(Guid fileNodeId, CallerContext caller, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(caller);

        var node = await _db.FileNodes
            .AsNoTracking()
            .FirstOrDefaultAsync(n => n.Id == fileNodeId, cancellationToken)
            ?? throw new NotFoundException("FileNode", fileNodeId);

        await _permissions.RequirePermissionAsync(fileNodeId, caller, SharePermission.Read, cancellationToken);

        if (node.NodeType != FileNodeType.File)
            throw new Core.Errors.InvalidOperationException("Cannot get chunk manifest for a folder.");

        var latestVersion = await _db.FileVersions
            .AsNoTracking()
            .Where(v => v.FileNodeId == fileNodeId)
            .OrderByDescending(v => v.VersionNumber)
            .FirstOrDefaultAsync(cancellationToken);

        if (latestVersion is null)
            return [];

        return await _db.FileVersionChunks
            .AsNoTracking()
            .Include(vc => vc.FileChunk)
            .Where(vc => vc.FileVersionId == latestVersion.Id)
            .OrderBy(vc => vc.SequenceIndex)
            .Select(vc => vc.FileChunk!.ChunkHash)
            .ToListAsync(cancellationToken);
    }

    /// <inheritdoc />
    public async Task<Stream?> DownloadChunkByHashAsync(string chunkHash, CallerContext caller, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(caller);
        ArgumentException.ThrowIfNullOrWhiteSpace(chunkHash);

        var relatedNodeIds = await _db.FileVersionChunks
            .AsNoTracking()
            .Where(vc => vc.FileChunk!.ChunkHash == chunkHash)
            .Select(vc => vc.FileVersion!.FileNodeId)
            .Distinct()
            .Take(64)
            .ToListAsync(cancellationToken);

        if (relatedNodeIds.Count == 0)
            return null;

        var canReadChunk = false;
        foreach (var nodeId in relatedNodeIds)
        {
            if (await _permissions.HasPermissionAsync(nodeId, caller, SharePermission.Read, cancellationToken))
            {
                canReadChunk = true;
                break;
            }
        }

        if (!canReadChunk)
            return null;

        var chunk = await _db.FileChunks
            .AsNoTracking()
            .FirstOrDefaultAsync(c => c.ChunkHash == chunkHash, cancellationToken);

        if (chunk is null)
            return null;

        return await _storageEngine.OpenReadStreamAsync(chunk.StoragePath, cancellationToken);
    }

    private async Task<Stream?> TryDownloadMountedFileAsync(Guid nodeId, CallerContext caller, CancellationToken cancellationToken)
    {
        var (found, desc) = await VirtualMountedNodeRegistry.TryGetOrLoadAsync(nodeId, _db, cancellationToken);
        if (!found || desc is null)
        {
            // Descriptor not in memory or DB (e.g. created before DB persistence
            // was added, or DB was reset). Walk the accessible admin shared folders
            // to re-discover the file by recomputing its deterministic GUID.
            desc = await TryRecoverMountedNodeAsync(nodeId, caller, cancellationToken);
            if (desc is null)
                return null;
        }

        if (desc.IsDirectory)
        {
            throw new Core.Errors.InvalidOperationException("Cannot download a folder.");
        }

        var definition = await GetAccessibleAdminSharedFolderByIdAsync(desc.SharedFolderId, caller, cancellationToken);
        if (definition is null)
        {
            return null;
        }

        var physicalPath = CombineMountedPhysicalPath(definition.SourcePath, desc.RelativePath);
        if (!File.Exists(physicalPath))
        {
            throw new NotFoundException("FileNode", nodeId);
        }

        return new FileStream(
            physicalPath,
            FileMode.Open,
            FileAccess.Read,
            System.IO.FileShare.Read,
            81920,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
    }

    /// <summary>
    /// Walks the accessible admin shared folders to find a file or directory whose
    /// deterministic mounted-node GUID matches <paramref name="nodeId"/>. Used as a
    /// recovery path when the virtual node descriptor is absent from the registry.
    /// </summary>
    private async Task<VirtualMountedNodeDescriptor?> TryRecoverMountedNodeAsync(
        Guid nodeId, CallerContext caller, CancellationToken cancellationToken)
    {
        var definitions = await GetAccessibleAdminSharedFoldersAsync(caller, cancellationToken);
        if (definitions.Count == 0)
            return null;

        foreach (var definition in definitions)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var descriptor = await TryRecoverFromSharedFolderAsync(nodeId, definition, cancellationToken);
            if (descriptor is not null)
            {
                // Persist so subsequent lookups hit the registry instead of walking again.
                await VirtualMountedNodeRegistry.RegisterAndPersistAsync(descriptor, _db, cancellationToken);
                RegisterMountedAncestorDescriptors(definition.Id, descriptor.RelativePath);
                _logger.LogInformation(
                    "Recovered virtual mounted node descriptor {NodeId} for shared folder {SharedFolderId} at '{RelativePath}'",
                    nodeId, definition.Id, LogSanitizer.Sanitize(descriptor.RelativePath));
                return descriptor;
            }
        }

        return null;
    }

    /// <summary>
    /// Breadth-first walks a single admin shared folder looking for the entry whose
    /// <see cref="VirtualMountedNodeRegistry.GetMountedNodeId"/> matches the target.
    /// </summary>
    private static async Task<VirtualMountedNodeDescriptor?> TryRecoverFromSharedFolderAsync(
        Guid nodeId, AdminSharedFolderDefinition definition, CancellationToken cancellationToken)
    {
        var root = Path.GetFullPath(definition.SourcePath);
        if (!Directory.Exists(root))
            return null;

        var queue = new Queue<(string PhysicalPath, string RelativePath)>();
        queue.Enqueue((root, string.Empty));

        while (queue.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (currentPhysical, currentRelative) = queue.Dequeue();

            try
            {
                foreach (var filePath in Directory.EnumerateFiles(currentPhysical))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var fileName = Path.GetFileName(filePath);
                    var fileRelative = string.IsNullOrEmpty(currentRelative)
                        ? fileName
                        : $"{currentRelative}/{fileName}";
                    var normalized = VirtualMountedNodeRegistry.NormalizeRelativePath(fileRelative);
                    var candidateId = VirtualMountedNodeRegistry.GetMountedNodeId(
                        definition.Id, normalized, isDirectory: false);

                    if (candidateId == nodeId)
                        return new VirtualMountedNodeDescriptor(nodeId, definition.Id, normalized, IsDirectory: false);
                }

                foreach (var dirPath in Directory.EnumerateDirectories(currentPhysical))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var dirName = Path.GetFileName(dirPath);
                    var dirRelative = string.IsNullOrEmpty(currentRelative)
                        ? dirName
                        : $"{currentRelative}/{dirName}";
                    var normalized = VirtualMountedNodeRegistry.NormalizeRelativePath(dirRelative);
                    var candidateId = VirtualMountedNodeRegistry.GetMountedNodeId(
                        definition.Id, normalized, isDirectory: true);

                    if (candidateId == nodeId)
                        return new VirtualMountedNodeDescriptor(nodeId, definition.Id, normalized, IsDirectory: true);

                    queue.Enqueue((dirPath, normalized));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Skip directories we can't read — they can't contain the target anyway.
            }
        }

        return null;
    }

    /// <summary>
    /// Registers ancestor directory descriptors in memory (but not DB) so that
    /// parent paths can be navigated immediately. Individual ancestors are persisted
    /// lazily when first browsed.
    /// </summary>
    private static void RegisterMountedAncestorDescriptors(Guid sharedFolderId, string relativePath)
    {
        var normalized = VirtualMountedNodeRegistry.NormalizeRelativePath(relativePath);
        if (string.IsNullOrEmpty(normalized) || !normalized.Contains('/'))
            return;

        var segments = normalized.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var currentPath = string.Empty;
        for (var i = 0; i < segments.Length - 1; i++)
        {
            currentPath = string.IsNullOrEmpty(currentPath)
                ? segments[i]
                : $"{currentPath}/{segments[i]}";

            var ancestorId = VirtualMountedNodeRegistry.GetMountedNodeId(
                sharedFolderId, currentPath, isDirectory: true);
            VirtualMountedNodeRegistry.Register(
                new VirtualMountedNodeDescriptor(ancestorId, sharedFolderId, currentPath, IsDirectory: true));
        }
    }

    /// <summary>
    /// Returns all enabled admin shared folders accessible to the caller.
    /// When running in a process-isolated module, the group membership resolver
    /// may return empty (ITeamDirectory/IGroupDirectory aren't available via
    /// gRPC). In that case, fall back to returning all enabled admin shared
    /// folders — the caller is already authenticated by the controller layer.
    /// </summary>
    private async Task<List<AdminSharedFolderDefinition>> GetAccessibleAdminSharedFoldersAsync(
        CallerContext caller, CancellationToken cancellationToken)
    {
        // Fail closed: a resolver that is missing or returns no memberships grants nothing.
        // The previous fallback returned every enabled folder, which exposed server-local
        // directories that were explicitly scoped to specific groups.
        if (_shareAccessMembershipResolver is null)
        {
            _logger.LogWarning(
                "No share-access membership resolver is registered; admin shared folders are not accessible.");
            return [];
        }

        var memberships = await _shareAccessMembershipResolver.ResolveAsync(caller.UserId, cancellationToken);
        var groupIds = memberships.GroupIds;

        if (groupIds.Count == 0)
        {
            return [];
        }

        return await _db.AdminSharedFolders
            .AsNoTracking()
            .Where(d => d.IsEnabled && d.Grants.Any(g => groupIds.Contains(g.GroupId)))
            .ToListAsync(cancellationToken);
    }

    private async Task<AdminSharedFolderDefinition?> GetAccessibleAdminSharedFolderByIdAsync(Guid sharedFolderId, CallerContext caller, CancellationToken cancellationToken)
    {
        // Fail closed: no resolver, no memberships, no folder.
        if (_shareAccessMembershipResolver is null)
        {
            return null;
        }

        var memberships = await _shareAccessMembershipResolver.ResolveAsync(caller.UserId, cancellationToken);
        var groupIds = memberships.GroupIds;

        if (groupIds.Count == 0)
        {
            return null;
        }

        return await _db.AdminSharedFolders
            .AsNoTracking()
            .Where(definition => definition.Id == sharedFolderId
                && definition.IsEnabled
                && definition.Grants.Any(grant => groupIds.Contains(grant.GroupId)))
            .FirstOrDefaultAsync(cancellationToken);
    }

    private static string CombineMountedPhysicalPath(string sourcePath, string relativePath)
    {
        var root = Path.GetFullPath(sourcePath);
        if (string.IsNullOrWhiteSpace(relativePath))
        {
            return root;
        }

        var combined = Path.GetFullPath(Path.Combine(root, relativePath.Replace('/', Path.DirectorySeparatorChar)));
        var rootPrefix = root.EndsWith(Path.DirectorySeparatorChar)
            ? root
            : root + Path.DirectorySeparatorChar;

        // IndexOf on the full path, not StartsWith: the containment check must run on the same
        // resolved variable the filesystem call uses.
        if (!string.Equals(combined, root, StringComparison.Ordinal)
            && combined.IndexOf(rootPrefix, StringComparison.Ordinal) != 0)
        {
            throw new Core.Errors.ValidationException("RelativePath", "Mounted path escapes the configured shared-folder root.");
        }

        return combined;
    }

    /// <inheritdoc />
    public async Task<Stream> DownloadZipAsync(IReadOnlyList<Guid> nodeIds, CallerContext caller, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(caller);
        ArgumentNullException.ThrowIfNull(nodeIds);

        if (nodeIds.Count == 0)
            throw new Core.Errors.InvalidOperationException("No nodes specified for download.");

        if (nodeIds.Count > 500)
            throw new Core.Errors.InvalidOperationException("Cannot download more than 500 items at once.");

        var tempPath = Path.Combine(_tmpPath, $"dotnetcloud-zip-{Guid.CreateVersion7():N}.zip");

        try
        {
            // Load the requested nodes in one query instead of one per id.
            var requestedIds = nodeIds.Distinct().ToList();
            var requestedNodes = await _db.FileNodes
                .AsNoTracking()
                .Where(n => requestedIds.Contains(n.Id))
                .ToListAsync(cancellationToken);
            var nodeById = requestedNodes.ToDictionary(n => n.Id);

            // Permission is evaluated once per requested node, exactly as before.
            var readableNodes = new List<FileNode>(requestedIds.Count);
            foreach (var nodeId in requestedIds)
            {
                if (!nodeById.TryGetValue(nodeId, out var node))
                {
                    continue;
                }

                await _permissions.RequirePermissionAsync(nodeId, caller, SharePermission.Read, cancellationToken);
                readableNodes.Add(node);
            }

            // Load every folder subtree in one query per top-level folder, then walk it in memory.
            var childrenByParent = new Dictionary<Guid, List<FileNode>>();
            var allFiles = readableNodes.Where(n => n.NodeType == FileNodeType.File).ToList();
            foreach (var folder in readableNodes.Where(n => n.NodeType == FileNodeType.Folder))
            {
                var descendants = await _db.FileNodes
                    .AsNoTracking()
                    .Where(n => n.MaterializedPath.StartsWith(folder.MaterializedPath + "/"))
                    .ToListAsync(cancellationToken);

                foreach (var descendant in descendants)
                {
                    if (descendant.ParentId is not { } parentId)
                    {
                        continue;
                    }

                    if (!childrenByParent.TryGetValue(parentId, out var children))
                    {
                        children = [];
                        childrenByParent[parentId] = children;
                    }

                    children.Add(descendant);

                    if (descendant.NodeType == FileNodeType.File)
                    {
                        allFiles.Add(descendant);
                    }
                }
            }

            // Latest version per file and its chunk list, in two queries instead of two per file.
            var latestVersions = await LoadLatestVersionsAsync(allFiles, cancellationToken);
            var chunksByVersion = await LoadChunksAsync(latestVersions.Values, cancellationToken);

            await using (var zipStream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, System.IO.FileShare.None, 81920, FileOptions.Asynchronous))
            using (var archive = new ZipArchive(zipStream, ZipArchiveMode.Create, leaveOpen: false))
            {
                foreach (var node in readableNodes)
                {
                    if (node.NodeType == FileNodeType.Folder)
                    {
                        await AddFolderToZipAsync(archive, node, node.Name, childrenByParent, latestVersions, chunksByVersion, zipStream, cancellationToken);
                    }
                    else
                    {
                        await AddFileToZipAsync(archive, node, node.Name, latestVersions, chunksByVersion, zipStream, cancellationToken);
                    }

                    if (zipStream.Length > _maxZipSizeBytes)
                        throw new ZipSizeLimitExceededException(_maxZipSizeBytes);
                }
            }

            _logger.LogInformation("zip.created {NodeCount} {UserId}", nodeIds.Count, caller.UserId);

            return new FileStream(
                tempPath,
                FileMode.Open,
                FileAccess.Read,
                System.IO.FileShare.Read,
                81920,
                FileOptions.Asynchronous | FileOptions.SequentialScan | FileOptions.DeleteOnClose);
        }
        catch
        {
            try
            { if (File.Exists(tempPath)) File.Delete(tempPath); }
            catch { /* best-effort */ }
            throw;
        }
    }

    private async Task AddFolderToZipAsync(
        ZipArchive archive,
        FileNode folder,
        string pathPrefix,
        IReadOnlyDictionary<Guid, List<FileNode>> childrenByParent,
        IReadOnlyDictionary<Guid, FileVersion> latestVersions,
        IReadOnlyDictionary<Guid, List<FileVersionChunk>> chunksByVersion,
        Stream zipStream,
        CancellationToken cancellationToken)
    {
        // Add an empty directory entry
        archive.CreateEntry(pathPrefix + "/");

        if (!childrenByParent.TryGetValue(folder.Id, out var children))
        {
            return;
        }

        foreach (var child in children)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var childPath = $"{pathPrefix}/{SanitizeArchiveEntryName(child.Name)}";

            if (child.NodeType == FileNodeType.Folder)
            {
                await AddFolderToZipAsync(archive, child, childPath, childrenByParent, latestVersions, chunksByVersion, zipStream, cancellationToken);
            }
            else
            {
                await AddFileToZipAsync(archive, child, childPath, latestVersions, chunksByVersion, zipStream, cancellationToken);
            }

            if (zipStream.Length > _maxZipSizeBytes)
                throw new ZipSizeLimitExceededException(_maxZipSizeBytes);
        }
    }

    /// <summary>
    /// Makes one file name safe to use as a ZIP entry. A name such as <c>../../x</c> would write an
    /// entry that escapes the extraction directory on the client, so separators and dot-segments
    /// are removed here even if a bad row got past the upload gates.
    /// </summary>
    private static string SanitizeArchiveEntryName(string name)
    {
        var parts = name.Replace('\\', '/')
            .Split('/', StringSplitOptions.RemoveEmptyEntries)
            .Where(part => !string.Equals(part, ".", StringComparison.Ordinal)
                        && !string.Equals(part, "..", StringComparison.Ordinal))
            .ToArray();

        var safe = string.Join('/', parts);
        return string.IsNullOrEmpty(safe) ? "_" : safe;
    }

    private async Task AddFileToZipAsync(
        ZipArchive archive,
        FileNode fileNode,
        string entryPath,
        IReadOnlyDictionary<Guid, FileVersion> latestVersions,
        IReadOnlyDictionary<Guid, List<FileVersionChunk>> chunksByVersion,
        Stream zipStream,
        CancellationToken cancellationToken)
    {
        var entry = archive.CreateEntry(entryPath, CompressionLevel.Fastest);

        if (!latestVersions.TryGetValue(fileNode.Id, out var latestVersion))
            return;

        // Whole-file media: copy the blob straight into the zip entry (no chunk reassembly).
        if (!latestVersion.IsChunked)
        {
            var blobStream = await _storageEngine.OpenReadStreamAsync(latestVersion.StoragePath, cancellationToken);
            if (blobStream is null)
            {
                _logger.LogWarning("Whole-file blob missing for version {VersionId} during ZIP assembly for file '{EntryPath}'.",
                    latestVersion.Id, entryPath);
                throw new NotFoundException(
                    $"File content is unavailable: whole-file blob for version {latestVersion.Id} is missing from storage.");
            }

            await using (blobStream)
            await using (var entryStream = entry.Open())
            {
                await blobStream.CopyToAsync(entryStream, cancellationToken);
            }

            if (zipStream.Length > _maxZipSizeBytes)
                throw new ZipSizeLimitExceededException(_maxZipSizeBytes);

            return;
        }

        await using (var entryStream = entry.Open())
        {
            if (!chunksByVersion.TryGetValue(latestVersion.Id, out var versionChunks))
            {
                return;
            }

            foreach (var vc in versionChunks)
            {
                if (vc.FileChunk!.Size == 0)
                    continue;

                var chunkStream = await _storageEngine.OpenReadStreamAsync(vc.FileChunk.StoragePath, cancellationToken);
                if (chunkStream is null)
                {
                    _logger.LogWarning("Chunk blob missing from storage for hash '{ChunkHash}' during ZIP assembly for file '{EntryPath}'.",
                        vc.FileChunk.ChunkHash, entryPath);
                    throw new NotFoundException(
                        $"File content is unavailable: chunk '{vc.FileChunk.ChunkHash[..8]}…' blob is missing from storage.");
                }

                await using (chunkStream)
                {
                    await chunkStream.CopyToAsync(entryStream, cancellationToken);
                }
            }
        }

        if (zipStream.Length > _maxZipSizeBytes)
            throw new ZipSizeLimitExceededException(_maxZipSizeBytes);
    }

    /// <summary>
    /// Loads the newest version of every file in the archive in one query.
    /// </summary>
    private async Task<Dictionary<Guid, FileVersion>> LoadLatestVersionsAsync(
        IReadOnlyCollection<FileNode> files,
        CancellationToken cancellationToken)
    {
        if (files.Count == 0)
        {
            return [];
        }

        var fileIds = files.Select(f => f.Id).Distinct().ToList();
        var versions = await _db.FileVersions
            .AsNoTracking()
            .Where(v => fileIds.Contains(v.FileNodeId))
            .OrderByDescending(v => v.VersionNumber)
            .ToListAsync(cancellationToken);

        return versions
            .GroupBy(v => v.FileNodeId)
            .ToDictionary(group => group.Key, group => group.First());
    }

    /// <summary>
    /// Loads the ordered chunk lists for every chunked version in one query.
    /// </summary>
    private async Task<Dictionary<Guid, List<FileVersionChunk>>> LoadChunksAsync(
        IEnumerable<FileVersion> versions,
        CancellationToken cancellationToken)
    {
        var versionIds = versions.Where(v => v.IsChunked).Select(v => v.Id).ToList();
        if (versionIds.Count == 0)
        {
            return [];
        }

        var chunks = await _db.FileVersionChunks
            .AsNoTracking()
            .Include(vc => vc.FileChunk)
            .Where(vc => versionIds.Contains(vc.FileVersionId))
            .ToListAsync(cancellationToken);

        return chunks
            .GroupBy(vc => vc.FileVersionId)
            .ToDictionary(
                group => group.Key,
                group => group.OrderBy(vc => vc.SequenceIndex).ToList());
    }

    /// <summary>
    /// Attempts to auto-repair a file that has no <see cref="FileVersion"/> record
    /// by locating the matching chunk(s) in the database. Creates the missing
    /// version and version-chunk records so subsequent downloads work normally.
    /// </summary>
    private async Task<FileVersion?> TryAutoRepairMissingVersionAsync(FileNode node, CancellationToken cancellationToken)
    {
        // Whole-file media whose blob already exists on disk (e.g. the version row was lost): create a
        // whole-file version pointing straight at the blob instead of hunting for chunks.
        if (_wholeFileStorage is not null
            && !string.IsNullOrEmpty(node.StoragePath)
            && _wholeFileStorage.ShouldStoreWholeFile(node.MimeType, node.Name)
            && await _storageEngine.ExistsAsync(node.StoragePath, cancellationToken))
        {
            var wholeFileVersion = new FileVersion
            {
                FileNodeId = node.Id,
                VersionNumber = node.CurrentVersion,
                Size = node.Size,
                ContentHash = node.ContentHash ?? string.Empty,
                StoragePath = node.StoragePath,
                MimeType = node.MimeType,
                CreatedByUserId = node.OwnerId,
                CreatedAt = node.CreatedAt,
                IsChunked = false
            };
            _db.FileVersions.Add(wholeFileVersion);
            try
            {
                await _db.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException ex) when (DbExceptionClassifier.IsUniqueConstraintViolation(ex))
            {
                // A concurrent GET repaired this node first; return the row it created.
                _db.ChangeTracker.Clear();
                var repaired = await _db.FileVersions
                    .AsNoTracking()
                    .Where(v => v.FileNodeId == node.Id)
                    .OrderByDescending(v => v.VersionNumber)
                    .FirstOrDefaultAsync(cancellationToken);

                if (repaired is not null)
                {
                    return repaired;
                }

                throw;
            }

            _logger.LogInformation(
                "Auto-repaired whole-file media FileNode {NodeId} '{Name}': created FileVersion {VersionId} backed by blob {StoragePath}.",
                node.Id, node.Name, wholeFileVersion.Id, node.StoragePath);

            return wholeFileVersion;
        }

        if (string.IsNullOrEmpty(node.ContentHash))
            return null;

        // For single-chunk files, find a chunk whose manifest hash matches the node's ContentHash.
        // Bounded and restricted to live chunks: this runs from a GET, so an unbounded scan of every
        // same-size chunk in the instance made one old file slow down every download of it.
        var candidateChunks = await _db.FileChunks
            .AsNoTracking()
            .Where(c => c.Size == node.Size && c.ReferenceCount > 0)
            .Take(200)
            .ToListAsync(cancellationToken);

        FileChunk? matchedChunk = null;
        foreach (var chunk in candidateChunks)
        {
            var manifestHash = ContentHasher.ComputeManifestHash([chunk.ChunkHash]);
            if (manifestHash == node.ContentHash)
            {
                matchedChunk = chunk;
                break;
            }
        }

        if (matchedChunk is null)
        {
            _logger.LogWarning("Auto-repair failed for FileNode {NodeId} '{Name}': no matching chunk found for ContentHash {Hash}.",
                node.Id, node.Name, node.ContentHash[..12]);
            return null;
        }

        // Create missing FileVersion + FileVersionChunk records.
        var version = new FileVersion
        {
            FileNodeId = node.Id,
            VersionNumber = node.CurrentVersion,
            Size = node.Size,
            ContentHash = node.ContentHash,
            StoragePath = node.StoragePath ?? ContentHasher.GetFileStoragePath(node.ContentHash),
            MimeType = node.MimeType,
            CreatedByUserId = node.OwnerId,
            CreatedAt = node.CreatedAt
        };
        _db.FileVersions.Add(version);

        _db.FileVersionChunks.Add(new FileVersionChunk
        {
            FileVersionId = version.Id,
            FileChunkId = matchedChunk.Id,
            SequenceIndex = 0,
            Offset = 0,
            ChunkSize = (int)matchedChunk.Size
        });

        try
        {
            await _db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (DbExceptionClassifier.IsUniqueConstraintViolation(ex))
        {
            // Two concurrent GETs both saw no version and both inserted VersionNumber = CurrentVersion.
            // The unique index rejects the loser; return the winner's row instead of a 500.
            _db.ChangeTracker.Clear();
            var repaired = await _db.FileVersions
                .AsNoTracking()
                .Where(v => v.FileNodeId == node.Id)
                .OrderByDescending(v => v.VersionNumber)
                .FirstOrDefaultAsync(cancellationToken);

            if (repaired is not null)
            {
                return repaired;
            }

            throw;
        }

        _logger.LogInformation("Auto-repaired FileNode {NodeId} '{Name}': created FileVersion {VersionId} linked to chunk {ChunkHash}.",
            node.Id, node.Name, version.Id, matchedChunk.ChunkHash[..12]);

        return version;
    }

    private async Task<Stream> BuildStreamFromVersionAsync(Guid versionId, CancellationToken cancellationToken)
    {
        var version = await _db.FileVersions
            .AsNoTracking()
            .FirstOrDefaultAsync(v => v.Id == versionId, cancellationToken);

        if (version is null)
            return Stream.Null;

        // Whole-file media: hand out the blob stream directly — no temp copy, seekable for range requests.
        if (!version.IsChunked)
        {
            var blob = await _storageEngine.OpenReadStreamAsync(version.StoragePath, cancellationToken);
            if (blob is not null)
                return blob;

            // The blob is gone. If the version still has chunk mappings (e.g. a legacy conversion
            // that flipped the flag without ever leaving a durable blob) the content is still
            // recoverable — reassemble from chunks instead of failing the download outright.
            _logger.LogWarning(
                "Whole-file blob missing for version {VersionId} at {StoragePath}; attempting chunk reassembly.",
                versionId, version.StoragePath);

            if (await _db.FileVersionChunks.AnyAsync(vc => vc.FileVersionId == versionId, cancellationToken))
            {
                return await ConcatenateChunksAsync(versionId, cancellationToken);
            }

            throw new NotFoundException(
                $"File content is unavailable: whole-file blob for version {versionId} is missing from storage and no chunks remain to rebuild it.");
        }

        // Lazy conversion: chunked immutable media is converted on first read, then served from the blob.
        if (_wholeFileStorage is not null)
        {
            var fileName = await _db.FileNodes
                .AsNoTracking()
                .Where(n => n.Id == version.FileNodeId)
                .Select(n => n.Name)
                .FirstOrDefaultAsync(cancellationToken);

            if (_wholeFileStorage.ShouldStoreWholeFile(version.MimeType, fileName)
                && await _wholeFileStorage.ConvertVersionToWholeFileAsync(versionId, cancellationToken))
            {
                var blob = await _storageEngine.OpenReadStreamAsync(version.StoragePath, cancellationToken);
                if (blob is not null)
                    return blob;
            }
        }

        return await ConcatenateChunksAsync(versionId, cancellationToken);
    }

    private async Task<Stream> ConcatenateChunksAsync(Guid versionId, CancellationToken cancellationToken)
    {
        var versionChunks = await _db.FileVersionChunks
            .AsNoTracking()
            .Include(vc => vc.FileChunk)
            .Where(vc => vc.FileVersionId == versionId)
            .OrderBy(vc => vc.SequenceIndex)
            .ToListAsync(cancellationToken);

        if (versionChunks.Count == 0)
            return Stream.Null;

        // All chunks are zero-byte (e.g. empty file): serve empty stream without touching storage.
        if (versionChunks.All(vc => vc.FileChunk!.Size == 0))
            return Stream.Null;

        var parts = versionChunks
            .Where(vc => vc.FileChunk!.Size > 0)
            .Select(vc => new ChunkSequenceStream.Part(vc.FileChunk!.StoragePath, vc.FileChunk.Size))
            .ToList();

        // Open the first blob now so a lost first chunk still produces a clean 404 before the
        // response starts. Later chunks are opened as the stream reaches them.
        var firstStream = await _storageEngine.OpenReadStreamAsync(parts[0].StoragePath, cancellationToken);
        if (firstStream is null)
        {
            _logger.LogWarning(
                "Chunk blob missing from storage for version {VersionId} at {StoragePath}.",
                versionId, parts[0].StoragePath);
            throw new NotFoundException("File content is unavailable: a chunk blob is missing from storage.");
        }

        _logger.LogDebug(
            "Streaming {ChunkCount} chunks for version {VersionId} directly from storage.",
            parts.Count, versionId);

        return new ChunkSequenceStream(_storageEngine, parts, _logger, firstStream);
    }
}

/// <summary>
/// A seekable read-only stream over an ordered list of stored chunks. It opens one chunk at a
/// time, so a 20 GiB download neither copies the file to temp storage nor opens thousands of file
/// handles at once.
/// </summary>
internal sealed class ChunkSequenceStream : Stream
{
    internal readonly record struct Part(string StoragePath, long Length);

    private readonly IFileStorageEngine _storage;
    private readonly IReadOnlyList<Part> _parts;
    private readonly ILogger _logger;
    private readonly long[] _starts;
    private long _position;
    private int _currentIndex = -1;
    private Stream? _current;

    internal ChunkSequenceStream(
        IFileStorageEngine storage,
        IReadOnlyList<Part> parts,
        ILogger logger,
        Stream? firstStream = null)
    {
        _storage = storage;
        _parts = parts;
        _logger = logger;
        _starts = new long[parts.Count + 1];
        for (var i = 0; i < parts.Count; i++)
        {
            _starts[i + 1] = _starts[i] + parts[i].Length;
        }

        if (firstStream is not null)
        {
            _current = firstStream;
            _currentIndex = 0;
        }
    }

    /// <inheritdoc />
    public override bool CanRead => true;

    /// <inheritdoc />
    public override bool CanSeek => true;

    /// <inheritdoc />
    public override bool CanWrite => false;

    /// <inheritdoc />
    public override long Length => _starts[^1];

    /// <inheritdoc />
    public override long Position
    {
        get => _position;
        set => Seek(value, SeekOrigin.Begin);
    }

    /// <inheritdoc />
    public override long Seek(long offset, SeekOrigin origin)
    {
        var target = origin switch
        {
            SeekOrigin.Begin => offset,
            SeekOrigin.Current => _position + offset,
            SeekOrigin.End => Length + offset,
            _ => throw new ArgumentOutOfRangeException(nameof(origin))
        };

        if (target < 0)
            throw new IOException("Cannot seek before the beginning of the stream.");

        _position = Math.Min(target, Length);
        return _position;
    }

    /// <inheritdoc />
    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        var totalRead = 0;

        while (totalRead < buffer.Length && _position < Length)
        {
            var index = FindPart(_position);
            if (index < 0)
                break;

            if (_current is null || _currentIndex != index)
            {
                await OpenPartAsync(index, cancellationToken);
            }
            else
            {
                // A Seek may have moved the logical position inside the current chunk.
                var within = _position - _starts[index];
                if (within > 0 && (!_current.CanSeek || _current.Position != within))
                {
                    if (!_current.CanSeek)
                        throw new NotSupportedException("The storage provider returned a non-seekable chunk stream.");

                    _current.Seek(within, SeekOrigin.Begin);
                }
            }

            var read = await _current!.ReadAsync(buffer[totalRead..], cancellationToken);
            if (read == 0)
            {
                // End of this chunk: move to the next one instead of reporting end-of-stream.
                await ReleaseCurrentAsync();
                _position = _starts[index + 1];
                continue;
            }

            _position += read;
            totalRead += read;
        }

        return totalRead;
    }

    /// <inheritdoc />
    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    /// <inheritdoc />
    public override int Read(byte[] buffer, int offset, int count) =>
        ReadAsync(buffer.AsMemory(offset, count), CancellationToken.None).AsTask().GetAwaiter().GetResult();

    /// <inheritdoc />
    public override void Flush() { }

    /// <inheritdoc />
    public override void SetLength(long value) => throw new NotSupportedException();

    /// <inheritdoc />
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    private int FindPart(long position)
    {
        // Binary search for the part whose [start, start + length) contains the position.
        var low = 0;
        var high = _parts.Count - 1;
        while (low <= high)
        {
            var mid = (low + high) / 2;
            if (position < _starts[mid])
            {
                high = mid - 1;
            }
            else if (position >= _starts[mid + 1])
            {
                low = mid + 1;
            }
            else
            {
                return mid;
            }
        }

        return -1;
    }

    private async Task OpenPartAsync(int index, CancellationToken cancellationToken)
    {
        await ReleaseCurrentAsync();

        var part = _parts[index];
        var stream = await _storage.OpenReadStreamAsync(part.StoragePath, cancellationToken);
        if (stream is null)
        {
            _logger.LogWarning("Chunk blob missing from storage at {StoragePath}.", part.StoragePath);
            throw new NotFoundException(
                "File content is unavailable: a chunk blob is missing from storage.");
        }

        _current = stream;
        _currentIndex = index;

        var within = _position - _starts[index];
        if (within > 0)
        {
            if (!stream.CanSeek)
            {
                await ReleaseCurrentAsync();
                throw new NotSupportedException("The storage provider returned a non-seekable chunk stream.");
            }

            stream.Seek(within, SeekOrigin.Begin);
        }
    }

    private async Task ReleaseCurrentAsync()
    {
        if (_current is not null)
        {
            await _current.DisposeAsync();
            _current = null;
        }

        _currentIndex = -1;
    }

    /// <inheritdoc />
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _current?.Dispose();
            _current = null;
        }

        base.Dispose(disposing);
    }

    /// <inheritdoc />
    public override async ValueTask DisposeAsync()
    {
        await ReleaseCurrentAsync();
        GC.SuppressFinalize(this);
    }
}

/// <summary>
/// A read-only stream that concatenates multiple inner streams in sequence.
/// Supports seeking when all inner streams are seekable.
/// Disposes all inner streams when disposed.
/// </summary>
internal sealed class ConcatenatedStream : Stream
{
    private readonly IReadOnlyList<Stream> _streams;
    private int _currentIndex;
    private long _position;

    public ConcatenatedStream(IReadOnlyList<Stream> streams)
    {
        _streams = streams;
    }

    /// <inheritdoc />
    public override bool CanRead => true;

    /// <inheritdoc />
    public override bool CanSeek => _streams.Count == 0 || _streams.All(s => s.CanSeek);

    /// <inheritdoc />
    public override bool CanWrite => false;

    /// <inheritdoc />
    public override long Length => _streams.Sum(s => s.Length);

    /// <inheritdoc />
    public override long Position
    {
        get => _position;
        set => Seek(value, SeekOrigin.Begin);
    }

    /// <inheritdoc />
    public override long Seek(long offset, SeekOrigin origin)
    {
        if (!CanSeek)
            throw new NotSupportedException("One or more inner streams do not support seeking.");

        var length = Length;
        long targetPosition = origin switch
        {
            SeekOrigin.Begin => offset,
            SeekOrigin.Current => _position + offset,
            SeekOrigin.End => length + offset,
            _ => throw new ArgumentOutOfRangeException(nameof(origin))
        };

        if (targetPosition < 0)
            throw new IOException("Cannot seek before the beginning of the stream.");

        targetPosition = Math.Min(targetPosition, length);

        if (_streams.Count == 0)
        {
            _position = targetPosition;
            return _position;
        }

        // Find which inner stream contains the target position
        long accumulated = 0;
        for (var i = 0; i < _streams.Count; i++)
        {
            var streamLen = _streams[i].Length;
            var isLast = i == _streams.Count - 1;

            if (targetPosition <= accumulated + streamLen || isLast)
            {
                _currentIndex = i;
                _streams[i].Seek(targetPosition - accumulated, SeekOrigin.Begin);

                // Reset subsequent streams to their beginning so they're read correctly next
                for (var j = i + 1; j < _streams.Count; j++)
                    _streams[j].Seek(0, SeekOrigin.Begin);

                break;
            }

            accumulated += streamLen;
        }

        _position = targetPosition;
        return _position;
    }

    /// <inheritdoc />
    public override int Read(byte[] buffer, int offset, int count)
    {
        var totalRead = 0;

        while (totalRead < count && _currentIndex < _streams.Count)
        {
            var read = _streams[_currentIndex].Read(buffer, offset + totalRead, count - totalRead);
            if (read == 0)
            {
                _currentIndex++;
                continue;
            }
            totalRead += read;
        }

        _position += totalRead;
        return totalRead;
    }

    /// <inheritdoc />
    public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
    {
        var totalRead = 0;

        while (totalRead < count && _currentIndex < _streams.Count)
        {
            var read = await _streams[_currentIndex].ReadAsync(
                buffer.AsMemory(offset + totalRead, count - totalRead), cancellationToken);
            if (read == 0)
            {
                _currentIndex++;
                continue;
            }
            totalRead += read;
        }

        _position += totalRead;
        return totalRead;
    }

    /// <inheritdoc />
    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        var totalRead = 0;

        while (totalRead < buffer.Length && _currentIndex < _streams.Count)
        {
            var read = await _streams[_currentIndex].ReadAsync(buffer[totalRead..], cancellationToken);
            if (read == 0)
            {
                _currentIndex++;
                continue;
            }
            totalRead += read;
        }

        _position += totalRead;
        return totalRead;
    }

    /// <inheritdoc />
    public override void Flush() { }

    /// <inheritdoc />
    public override void SetLength(long value) => throw new NotSupportedException();

    /// <inheritdoc />
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    /// <inheritdoc />
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            foreach (var stream in _streams)
                stream.Dispose();
        }
        base.Dispose(disposing);
    }

    /// <inheritdoc />
    public override async ValueTask DisposeAsync()
    {
        foreach (var stream in _streams)
            await stream.DisposeAsync();

        GC.SuppressFinalize(this);
    }
}
