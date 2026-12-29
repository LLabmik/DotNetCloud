// Licensed under the Apache License, Version 2.0.

#if !WINDOWS_BUILD

#pragma warning disable CA1416 // Platform checks handled by conditional compilation

using System.Diagnostics;
using DotNetCloud.Client.Core.Api;
using DotNetCloud.Client.Core.LocalState;
using DotNetCloud.Client.Core.Sync;
using DotNetCloud.Client.Core.Transfer;
using DotNetCloud.Client.Core.VirtualFiles;
using FuseDotNet;
using Microsoft.Extensions.Logging;

namespace DotNetCloud.Client.Core.Platform.Linux;

/// <summary>
/// Linux FUSE implementation of <see cref="IVirtualFileProvider"/>.
/// Mounts a FUSE filesystem at the sync folder path and presents the server's
/// file tree as a local directory. Content is downloaded on demand when files
/// are opened for reading.
/// </summary>
public sealed class FuseSyncFilesystem : IVirtualFileProvider
{
    private readonly IChunkedTransferClient _chunkedTransfer;
    private IChunkedTransferClient _effectiveTransfer = default!;
    private readonly ILocalStateDb _localStateDb;
    private readonly VirtualFileSettings _settings;
    private readonly LruCacheManager _cache;
    private readonly ILogger<FuseSyncFilesystem> _logger;
    private readonly ILogger<DotNetCloudFuseOperations> _operationsLogger;

    private DotNetCloudFuseOperations? _operations;
    private VfsContentStore? _contentStore;
    private Thread? _mountThread;
    private CancellationTokenSource? _shutdownCts;
    private string? _syncRootPath;
    private string? _dbPath;
    private bool _initialized;
    private bool _disposed;
    private volatile bool _mountFailed;

    /// <summary>
    /// Initializes a new instance of <see cref="FuseSyncFilesystem"/>.
    /// </summary>
    public FuseSyncFilesystem(
        IChunkedTransferClient chunkedTransfer,
        ILocalStateDb localStateDb,
        VirtualFileSettings settings,
        LruCacheManager cache,
        ILogger<FuseSyncFilesystem> logger,
        ILogger<DotNetCloudFuseOperations> operationsLogger)
    {
        _chunkedTransfer = chunkedTransfer ?? throw new ArgumentNullException(nameof(chunkedTransfer));
        _localStateDb = localStateDb ?? throw new ArgumentNullException(nameof(localStateDb));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _cache = cache ?? throw new ArgumentNullException(nameof(cache));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _operationsLogger = operationsLogger ?? throw new ArgumentNullException(nameof(operationsLogger));
    }

    /// <inheritdoc/>
    public bool SupportsVirtualFiles => true;

    /// <inheritdoc/>
    public bool ViewIsStateDbBacked => true;

    /// <inheritdoc/>
    public async Task InitializeAsync(SyncContext context, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        _syncRootPath = context.LocalFolderPath;
        _dbPath = context.StateDatabasePath;

        _logger.LogInformation(
            "Initializing FuseSyncFilesystem for {DisplayName} at {SyncRoot}",
            context.DisplayName, _syncRootPath);

        // A daemon that was killed left the mount behind; every access to the folder would block
        // until that connection is gone.
        ClearStaleMount();

        // Verify FUSE is available
        CheckFuseAvailability();

        // Ensure the sync directory exists
        Directory.CreateDirectory(_syncRootPath);

        // Content lives beside the state database, never inside the mount: a FUSE callback that
        // opens its own mount deadlocks the whole filesystem.
        var dataDirectory = Path.GetDirectoryName(_dbPath) ?? _syncRootPath;
        _contentStore = new VfsContentStore(Path.Combine(dataDirectory, "vfs-content"));

        // Hydration must use the context's authenticated client (the DI-registered one has no
        // base address and cannot download).
        _effectiveTransfer = context.TransferClient ?? _chunkedTransfer;

        // Create the operations handler
        _operations = new DotNetCloudFuseOperations(
            _localStateDb,
            _effectiveTransfer,
            _settings,
            _cache,
            _contentStore,
            _operationsLogger);

        _operations.SetContextPaths(_syncRootPath, _dbPath);

        // Mount FUSE on a background thread (Fuse.Mount blocks until unmounted)
        _shutdownCts = new CancellationTokenSource();
        var folderName = Path.GetFileName(Path.TrimEndingDirectorySeparator(context.LocalFolderPath));
        if (string.IsNullOrWhiteSpace(folderName))
            folderName = context.Id.ToString("N")[..8];
        _mountThread = new Thread(() => MountFuse(context.DisplayName, folderName))
        {
            Name = $"FUSE-{context.DisplayName}",
            IsBackground = true,
        };
        _mountThread.Start();

        // Give the mount a moment to initialize
        await Task.Delay(500, ct);

        _initialized = true;

        if (_mountFailed)
        {
            _logger.LogWarning(
                "FuseSyncFilesystem started for {DisplayName}, but the FUSE mount failed — see the error above. " +
                "On-demand files will not appear until the mount succeeds.",
                context.DisplayName);
        }
        else
        {
            _logger.LogInformation(
                "FuseSyncFilesystem initialized successfully for {DisplayName}",
                context.DisplayName);
        }
    }

    /// <inheritdoc/>
    public async Task CreatePlaceholdersAsync(SyncTreeNodeResponse tree, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        AssertInitialized();

        _logger.LogInformation("Creating placeholders from server tree root: {Name}", tree.Name);

        try
        {
            var placeholders = new List<(string LocalPath, Guid NodeId, bool IsDirectory, long Size, string? ContentHash, DateTime UpdatedAt)>();

            // The tree root is an anchor, not an entry of the mount: for the whole account it is
            // a virtual node named "/", and for a folder-scoped context it is the scoped folder
            // itself (whose children live at the mount root). Walk its children — the Windows
            // Cloud Filter provider does the same.
            foreach (var child in tree.Children)
            {
                BuildPlaceholderList(child, _syncRootPath!, placeholders);
            }

            if (placeholders.Count == 0)
            {
                _logger.LogInformation("No placeholders to create — tree is empty.");
                return;
            }

            var created = 0;
            foreach (var (localPath, nodeId, isDir, size, contentHash, updatedAt) in placeholders)
            {
                ct.ThrowIfCancellationRequested();

                // The FUSE view is synthesised from the state DB, and the sync engine owns the
                // records it creates (they may already be hydrated). Only seed missing metadata
                // rows — never reset a hydrated record to cloud-only.
                if (await _localStateDb.GetFileRecordAsync(_dbPath!, localPath, ct) is not null)
                    continue;

                var record = new LocalFileRecord
                {
                    LocalPath = localPath,
                    NodeId = nodeId,
                    SyncStateTag = isDir ? "Directory" : "Synced",
                    HydrationState = HydrationState.CloudOnly,
                    ContentHash = isDir ? null : contentHash,
                    FileSize = isDir ? null : size,
                    LastSyncedAt = DateTime.UtcNow,
                    LocalModifiedAt = isDir ? DateTime.UtcNow : updatedAt,
                };

                await _localStateDb.UpsertFileRecordAsync(_dbPath!, record, ct);
                created++;
            }

            _logger.LogInformation(
                "Created {Count} placeholder metadata entries from server tree.",
                created);
        }
        catch (OperationCanceledException)
        {
            _logger.LogInformation("Placeholder creation was cancelled.");
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to create placeholders from server tree.");
            throw;
        }
    }

    /// <inheritdoc/>
    public async Task HydrateFileAsync(string localPath, Guid nodeId, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        AssertInitialized();

        _logger.LogDebug("Hydrating file: {LocalPath} (NodeId={NodeId})", localPath, nodeId);

        try
        {
            // Check cache first
            if (_cache[localPath] != null)
            {
                _logger.LogTrace("File already cached: {LocalPath}", localPath);
                return;
            }

            // Download content
            using var contentStream = await _effectiveTransfer.DownloadAsync(
                nodeId,
                cancellationToken: ct);

            if (contentStream == null)
            {
                _logger.LogWarning("Download returned null for {LocalPath}", localPath);
                return;
            }

            using var ms = new MemoryStream();
            await contentStream.CopyToAsync(ms, ct);
            var data = ms.ToArray();

            // Store in cache and in the backing store outside the mount so the content
            // survives a restart.
            _cache[localPath] = data;
            _contentStore!.Write(localPath, nodeId, data);

            // Update hydration state and recorded size
            var record = await _localStateDb.GetFileRecordAsync(_dbPath!, localPath, ct);
            if (record != null)
            {
                record.HydrationState = HydrationState.Hydrated;
                record.FileSize = data.Length;
                await _localStateDb.UpsertFileRecordAsync(_dbPath!, record, ct);
            }

            _logger.LogInformation("Successfully hydrated {LocalPath} ({Length} bytes)", localPath, data.Length);
        }
        catch (OperationCanceledException)
        {
            _logger.LogInformation("Hydration cancelled for {LocalPath}", localPath);
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to hydrate file {LocalPath}", localPath);
            throw;
        }
    }

    /// <inheritdoc/>
    public async Task DehydrateFileAsync(string localPath, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        AssertInitialized();

        _logger.LogDebug("Dehydrating file: {LocalPath}", localPath);

        try
        {
            // Check if pinned
            if (_settings.PinList.Contains(localPath))
            {
                _logger.LogWarning("Cannot dehydrate pinned file: {LocalPath}", localPath);
                return;
            }

            // Remove from cache
            _cache.Remove(localPath);

            // Update hydration state
            var record = await _localStateDb.GetFileRecordAsync(_dbPath!, localPath, ct);
            if (record != null)
            {
                record.HydrationState = HydrationState.CloudOnly;
                await _localStateDb.UpsertFileRecordAsync(_dbPath!, record, ct);
            }

            _logger.LogInformation("Successfully dehydrated {LocalPath}", localPath);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to dehydrate file {LocalPath}", localPath);
            throw;
        }
    }

    /// <inheritdoc/>
    public async Task PinFileAsync(string localPath, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        AssertInitialized();

        _logger.LogDebug("Pinning file: {LocalPath}", localPath);

        try
        {
            _settings.PinList.Add(localPath);

            // Ensure hydrated
            if (_cache[localPath] == null)
            {
                var record = await _localStateDb.GetFileRecordAsync(_dbPath!, localPath, ct);
                if (record != null && record.HydrationState == HydrationState.CloudOnly)
                {
                    await HydrateFileAsync(localPath, record.NodeId, ct);
                }
            }

            // Update hydration state
            var fileRecord = await _localStateDb.GetFileRecordAsync(_dbPath!, localPath, ct);
            if (fileRecord != null)
            {
                fileRecord.HydrationState = HydrationState.Pinned;
                await _localStateDb.UpsertFileRecordAsync(_dbPath!, fileRecord, ct);
            }

            _logger.LogInformation("Pinned file {LocalPath}", localPath);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to pin file {LocalPath}", localPath);
            throw;
        }
    }

    /// <inheritdoc/>
    public async Task UnpinFileAsync(string localPath, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        AssertInitialized();

        _logger.LogDebug("Unpinning file: {LocalPath}", localPath);

        try
        {
            _settings.PinList.Remove(localPath);

            // Update hydration state
            var record = await _localStateDb.GetFileRecordAsync(_dbPath!, localPath, ct);
            if (record != null)
            {
                record.HydrationState = HydrationState.Hydrated;
                await _localStateDb.UpsertFileRecordAsync(_dbPath!, record, ct);
            }

            _logger.LogInformation("Unpinned file {LocalPath}", localPath);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to unpin file {LocalPath}", localPath);
            throw;
        }
    }

    /// <inheritdoc/>
    public async Task<bool> IsHydratedAsync(string localPath, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        AssertInitialized();

        try
        {
            // Check cache first
            if (_cache[localPath] != null)
                return true;

            var record = await _localStateDb.GetFileRecordAsync(_dbPath!, localPath, ct);
            if (record == null)
                return false;

            return record.HydrationState != HydrationState.CloudOnly;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to check hydration state for {LocalPath}", localPath);
            return false;
        }
    }

    /// <inheritdoc/>
    public Task ShutdownAsync(CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        _logger.LogInformation("Shutting down FuseSyncFilesystem");

        if (_initialized)
        {
            try
            {
                // Unmount FUSE
                UnmountFuse();

                _shutdownCts?.Cancel();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error during FUSE shutdown");
            }

            _initialized = false;
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        if (_disposed)
            return;

        await ShutdownAsync();
        _shutdownCts?.Dispose();
        _disposed = true;
    }

    // ── Private helpers ─────────────────────────────────────────────────────

    /// <summary>
    /// Probes for FUSE support at runtime: <c>fusermount3</c> on <c>PATH</c> and /dev/fuse.
    /// </summary>
    internal static bool IsFuseAvailable()
        => ProbeFuseAvailability() == FuseAvailability.Available;

    /// <summary>Outcome of a FUSE availability probe (keeps per-failure error messages specific).</summary>
    private enum FuseAvailability
    {
        /// <summary><c>fusermount3</c> is on <c>PATH</c> and /dev/fuse exists.</summary>
        Available,

        /// <summary><c>which fusermount3</c> exited non-zero.</summary>
        FusermountNotFound,

        /// <summary>The probe process could not be started or timed out.</summary>
        ProbeFailed,

        /// <summary><c>fusermount3</c> is present but /dev/fuse is missing.</summary>
        DeviceMissing,
    }

    private static FuseAvailability ProbeFuseAvailability()
    {
        try
        {
            using var proc = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = "which",
                    Arguments = "fusermount3",
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                }
            };
            proc.Start();

            if (!proc.WaitForExit(5000))
            {
                try { proc.Kill(); }
                catch { /* best-effort */ }
                return FuseAvailability.ProbeFailed;
            }

            if (proc.ExitCode != 0)
                return FuseAvailability.FusermountNotFound;
        }
        catch
        {
            return FuseAvailability.ProbeFailed;
        }

        return File.Exists("/dev/fuse")
            ? FuseAvailability.Available
            : FuseAvailability.DeviceMissing;
    }

    private static void CheckFuseAvailability()
    {
        switch (ProbeFuseAvailability())
        {
            case FuseAvailability.Available:
                return;
            case FuseAvailability.FusermountNotFound:
                throw new InvalidOperationException(
                    "fusermount3 not found. Please install fuse3: sudo apt install fuse3");
            case FuseAvailability.DeviceMissing:
                throw new InvalidOperationException(
                    "/dev/fuse not found. FUSE kernel module may not be loaded. " +
                    "Try: sudo modprobe fuse");
            default:
                throw new InvalidOperationException(
                    "Failed to check for fusermount3. Please ensure fuse3 is installed: sudo apt install fuse3");
        }
    }

    /// <summary>
    /// Makes a display name safe for the FUSE <c>fsname</c> mount option.
    /// </summary>
    /// <remarks>
    /// <c>fsname</c> is one comma-separated option value on a native command line; an account
    /// display name may contain commas or control characters, so only letters, digits and a few
    /// separators are kept.
    /// </remarks>
    private static string SanitizeFsName(string value)
    {
        var sanitized = new char[value.Length];
        for (var i = 0; i < value.Length; i++)
        {
            var character = value[i];
            sanitized[i] = char.IsLetterOrDigit(character) || character is '-' or '_' or '.'
                ? character
                : '-';
        }

        return new string(sanitized);
    }

    private void MountFuse(string displayName, string folderName)
    {
        try
        {
            // FuseDotNet imports "fuse3", which the runtime probes as "libfuse3.so" — a name only
            // the libfuse3-dev package installs. Map it to the versioned runtime soname first.
            FuseNativeLibrary.EnsureResolver();

            var mountArgs = new List<string>
            {
                // Native FUSE command line: argv[0] is the program name and the mountpoint is the
                // last argument. Passing the mountpoint first made libfuse treat it as argv[0],
                // find no mountpoint and fail the mount with ENOENT.
                "dotnetcloud-sync",
                "-f", // Foreground mode (required for library-based mounting)
                // Include the folder name so multiple folders of one account are distinguishable
                // in /proc/mounts.
                "-o", $"fsname=dotnetcloud-{SanitizeFsName(displayName)}-{SanitizeFsName(folderName)}",
                "-o", "default_permissions",
                // auto_unmount makes fusermount3 drop the mount when this process dies (including
                // SIGKILL). Without it the helper keeps the /dev/fuse fd open and a request that
                // was in flight (e.g. `ls`) blocks forever in request_wait_answer.
                "-o", "auto_unmount",
                // allow_other is deliberately not requested: it requires user_allow_other in
                // /etc/fuse.conf, and the mount is private to the account running the tray.
                _syncRootPath!,
            };

            var fuseLogger = new FuseLoggerAdapter(
                _operationsLogger);

            _logger.LogInformation(
                "Mounting FUSE filesystem at {SyncRoot} for {DisplayName}",
                _syncRootPath, displayName);

            Fuse.Mount(_operations!, mountArgs, fuseLogger);

            _logger.LogInformation(
                "FUSE filesystem unmounted for {DisplayName}",
                displayName);
        }
        catch (Exception ex)
        {
            if (_shutdownCts?.IsCancellationRequested == true)
            {
                _logger.LogInformation(
                    "FUSE mount was cancelled for {DisplayName}", displayName);
            }
            else
            {
                _mountFailed = true;
                _logger.LogError(ex,
                    "FUSE mount failed for {DisplayName} at {SyncRoot}",
                    displayName, _syncRootPath);
            }
        }
    }

    private void UnmountFuse()
    {
        if (string.IsNullOrEmpty(_syncRootPath))
            return;

        try
        {
            _logger.LogInformation("Unmounting FUSE at {SyncRoot}", _syncRootPath);

            var fuseStartInfo = new ProcessStartInfo
            {
                FileName = "fusermount3",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            fuseStartInfo.ArgumentList.Add("-u");
            fuseStartInfo.ArgumentList.Add(_syncRootPath);

            using var proc = new Process { StartInfo = fuseStartInfo };
            proc.Start();
            proc.WaitForExit(10000);

            if (proc.ExitCode == 0)
            {
                _logger.LogInformation("FUSE unmounted successfully from {SyncRoot}", _syncRootPath);
            }
            else
            {
                var stderr = proc.StandardError.ReadToEnd();
                _logger.LogWarning(
                    "fusermount3 -u returned exit code {ExitCode}: {Stderr}; retrying lazily",
                    proc.ExitCode, stderr);
                UnmountLazily();
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to unmount FUSE at {SyncRoot}; retrying lazily", _syncRootPath);
            UnmountLazily();
        }
    }

    /// <summary>
    /// Last-resort lazy unmount: detaches the mountpoint even when a request is still pending, so a
    /// stuck helper can never leave the folder in a "Transport endpoint is not connected" state.
    /// </summary>
    private void UnmountLazily()
    {
        try
        {
            var fuseStartInfo = new ProcessStartInfo
            {
                FileName = "fusermount3",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            fuseStartInfo.ArgumentList.Add("-uz");
            fuseStartInfo.ArgumentList.Add(_syncRootPath!);

            using var proc = new Process { StartInfo = fuseStartInfo };
            proc.Start();
            proc.WaitForExit(10000);

            if (proc.ExitCode == 0)
                _logger.LogInformation("FUSE lazily unmounted from {SyncRoot}", _syncRootPath);
            else
                _logger.LogWarning(
                    "fusermount3 -uz returned exit code {ExitCode}: {Stderr}",
                    proc.ExitCode, proc.StandardError.ReadToEnd());
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Lazy unmount failed for {SyncRoot}", _syncRootPath);
        }
    }

    /// <summary>
    /// Builds the placeholder metadata for every file/folder in the server tree.
    /// </summary>
    /// <summary>
    /// Detaches a FUSE mount left behind by a crashed or killed daemon. Without this, the next
    /// start fails to mount and every access to the folder blocks in <c>request_wait_answer</c>
    /// until the stale connection is aborted.
    /// </summary>
    private void ClearStaleMount()
        => StaleMountCleanup.TryDetach(_syncRootPath!, _logger);

    private void BuildPlaceholderList(
        SyncTreeNodeResponse node,
        string parentLocalPath,
        List<(string LocalPath, Guid NodeId, bool IsDirectory, long Size, string? ContentHash, DateTime UpdatedAt)> result)
    {
        // A server-supplied name is a single path segment. Reject anything that could escape the
        // mount point (rooted paths, separators, "..").
        if (string.IsNullOrWhiteSpace(node.Name)
            || node.Name is "." or ".."
            || Path.IsPathRooted(node.Name)
            || node.Name.IndexOf(Path.DirectorySeparatorChar) >= 0
            || node.Name.IndexOf(Path.AltDirectorySeparatorChar) >= 0)
        {
            _logger.LogWarning("Skipping server node with unsafe name: {Name}", node.Name);
            return;
        }

        var localPath = Path.GetFullPath(Path.Combine(parentLocalPath, node.Name));
        var root = Path.GetFullPath(_syncRootPath ?? parentLocalPath);
        var prefix = root.EndsWith(Path.DirectorySeparatorChar) ? root : root + Path.DirectorySeparatorChar;
        if (!string.Equals(localPath, root, StringComparison.Ordinal)
            && !localPath.StartsWith(prefix, StringComparison.Ordinal))
        {
            _logger.LogWarning("Skipping server node outside the sync root: {Path}", localPath);
            return;
        }

        if (node.NodeType == "Folder" || node.Children?.Count > 0)
        {
            // A folder node with no server id is a synthetic intermediate segment (built by the
            // engine when a new remote file arrives while running). The real folder record
            // already exists — never overwrite it with an empty node id.
            if (node.NodeId != Guid.Empty)
                result.Add((localPath, node.NodeId, true, 0, null, SyncTime.ToUtc(node.UpdatedAt)));

            if (node.Children != null)
            {
                foreach (var child in node.Children)
                {
                    BuildPlaceholderList(child, localPath, result);
                }
            }
        }
        else
        {
            result.Add((localPath, node.NodeId, false, node.Size, node.ContentHash, SyncTime.ToUtc(node.UpdatedAt)));
        }
    }

    private void AssertInitialized()
    {
        if (!_initialized)
            throw new InvalidOperationException("FuseSyncFilesystem has not been initialized.");
    }
}

#endif
