// Licensed under the Apache License, Version 2.0.

using System.Runtime.InteropServices;
using DotNetCloud.Client.Core.Api;
using DotNetCloud.Client.Core.LocalState;
using DotNetCloud.Client.Core.Platform.Windows.CfApi;
using DotNetCloud.Client.Core.Sync;
using DotNetCloud.Client.Core.Transfer;
using DotNetCloud.Client.Core.VirtualFiles;
using Microsoft.Extensions.Logging;

namespace DotNetCloud.Client.Core.Platform.Windows;

/// <summary>
/// Windows Cloud Filter API implementation of <see cref="IVirtualFileProvider"/>.
/// Registers a sync root with Windows, creates placeholders via CfApi, and
/// manages on-demand hydration via Cloud Filter callbacks.
/// This is the same API used by OneDrive and Microsoft OneDrive.
/// </summary>
public sealed class CloudFilterSyncProvider : IVirtualFileProvider
{
    /// <summary>
    /// Stable provider GUID passed to <c>CfRegisterSyncRoot</c>. Must never change between
    /// product versions (the platform uses it to correlate telemetry).
    /// </summary>
    private static readonly Guid SyncProviderId = new("8f2c1f5a-6b3d-4f2e-9a1c-2d7e5b4c8a10");

    private readonly IChunkedTransferClient _chunkedTransfer;
    private readonly ILocalStateDb _localStateDb;
    private readonly VirtualFileSettings _settings;
    private readonly ILogger<CloudFilterSyncProvider> _logger;
    private readonly ILogger<CloudFilterCallbacks> _callbacksLogger;

    private CloudFilterCallbacks? _callbacks;
    private string? _syncRootPath;
    private string? _dbPath;
    private long _connectionKey;
    private bool _initialized;
    private bool _disposed;

    /// <summary>
    /// Initializes a new instance of <see cref="CloudFilterSyncProvider"/>.
    /// </summary>
    public CloudFilterSyncProvider(
        IChunkedTransferClient chunkedTransfer,
        ILocalStateDb localStateDb,
        VirtualFileSettings settings,
        ILogger<CloudFilterSyncProvider> logger,
        ILogger<CloudFilterCallbacks> callbacksLogger)
    {
        _chunkedTransfer = chunkedTransfer;
        _localStateDb = localStateDb;
        _settings = settings;
        _logger = logger;
        _callbacksLogger = callbacksLogger;
    }

    /// <inheritdoc/>
    public bool SupportsVirtualFiles => true;

    /// <inheritdoc/>
    public async Task InitializeAsync(SyncContext context, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        _syncRootPath = context.LocalFolderPath;
        _dbPath = context.StateDatabasePath;

        _logger.LogInformation(
            "Initializing CloudFilterSyncProvider for {DisplayName} at {SyncRoot}",
            context.DisplayName, _syncRootPath);

        // Create the callback handler. Hydration must use the context's authenticated client
        // (the DI-registered one has no base address and cannot download).
        _callbacks = new CloudFilterCallbacks(
            context.TransferClient ?? _chunkedTransfer,
            _localStateDb,
            _settings,
            _callbacksLogger);

        _callbacks.SetContextPaths(_dbPath, _syncRootPath);

        try
        {
            // Register the sync root with Windows
            RegisterSyncRoot(context);

            // Connect to receive callbacks
            ConnectSyncRoot();

            _initialized = true;
            _logger.LogInformation(
                "CloudFilterSyncProvider initialized successfully for {DisplayName}",
                context.DisplayName);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to initialize CloudFilterSyncProvider for {DisplayName}", context.DisplayName);
            _callbacks?.Dispose();
            _callbacks = null;
            throw;
        }
    }

    /// <inheritdoc/>
    public async Task CreatePlaceholdersAsync(SyncTreeNodeResponse tree, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        AssertInitialized();

        _logger.LogInformation("Creating placeholders from server tree root: {Name}", tree.Name);

        var allocatedPointers = new List<IntPtr>();
        try
        {
            // Group placeholder entries by their parent directory: CfCreatePlaceholders takes a
            // base directory and entry names relative to it (no path separators), so each
            // directory gets its own call(s). Dictionary preserves insertion order, and the
            // depth-first traversal inserts a parent directory's group before its children's.
            var groups = new Dictionary<string, List<CF_PLACEHOLDER_CREATE_INFO>>(StringComparer.OrdinalIgnoreCase);
            foreach (var child in tree.Children)
                BuildPlaceholderList(child, string.Empty, groups, allocatedPointers);

            var totalCount = groups.Values.Sum(g => g.Count);
            if (totalCount == 0)
            {
                _logger.LogInformation("No placeholders to create — tree is empty.");
                return;
            }

            const int batchSize = 100;
            foreach (var (relativeDirectory, entries) in groups)
            {
                ct.ThrowIfCancellationRequested();

                var baseDirectory = string.IsNullOrEmpty(relativeDirectory)
                    ? _syncRootPath!
                    : Path.Combine(_syncRootPath!, relativeDirectory);

                if (!Directory.Exists(baseDirectory))
                {
                    _logger.LogWarning(
                        "Skipping placeholder batch — base directory does not exist: {Directory}", baseDirectory);
                    continue;
                }

                for (int i = 0; i < entries.Count; i += batchSize)
                {
                    ct.ThrowIfCancellationRequested();

                    var batch = entries.Skip(i).Take(batchSize).ToArray();
                    var hResult = CfApiNative.CfCreatePlaceholders(
                        baseDirectory,
                        batch,
                        (uint)batch.Length,
                        CF_CREATE_FLAGS.NONE,
                        out var entriesProcessed);

                    if (hResult < 0)
                    {
                        _logger.LogWarning(
                            "CfCreatePlaceholders returned HRESULT=0x{HResult:X8} for {Directory} (batch {Batch}). Processed {Processed}/{Count}.",
                            hResult, baseDirectory, i / batchSize, entriesProcessed, batch.Length);
                    }

                    // Log individual placeholder failures for diagnostics
                    for (int j = 0; j < batch.Length; j++)
                    {
                        if (batch[j].Result < 0)
                        {
                            var name = Marshal.PtrToStringUni(batch[j].RelativeFileName);
                            _logger.LogWarning(
                                "Placeholder creation failed for {Directory}\\{Name}: HRESULT=0x{HResult:X8}",
                                baseDirectory, name, batch[j].Result);
                        }
                    }

                    // Placeholder creation failed for a batch — only the entries the platform
                    // actually processed carry a meaningful Result. Later entries are untouched
                    // (Result == 0), and aligning those would downgrade records whose placeholder
                    // was never created.
                    var processedCount = hResult < 0
                        ? (int)Math.Min(entriesProcessed, (uint)batch.Length)
                        : batch.Length;

                    // Placeholders created just now have no local content. Flip any pre-existing
                    // state record that still claims the file is Hydrated to CloudOnly, so a later
                    // switch to Download All cannot mistake the missing placeholder for a user
                    // deletion and delete the file on the server.
                    await AlignPlaceholderRecordHydrationAsync(batch, processedCount, ct);
                }
            }

            _logger.LogInformation(
                "Created {Count} placeholders from server tree.", totalCount);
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
        finally
        {
            foreach (var ptr in allocatedPointers)
                Marshal.FreeHGlobal(ptr);
        }
    }

    /// <inheritdoc/>
    public Task HydrateFileAsync(string localPath, Guid nodeId, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        AssertInitialized();
        ct.ThrowIfCancellationRequested();

        _logger.LogDebug("Hydrating file: {LocalPath} (NodeId={NodeId})", localPath, nodeId);

        // Cloud Filter hydrates through the provider's FETCH_DATA callback: request hydration
        // of the whole file and let the callback transfer the data.
        var openResult = CfApiNative.CfOpenFileWithOplock(localPath, CF_OPEN_FILE_FLAGS.NONE, out var handle);
        if (openResult < 0)
        {
            throw new InvalidOperationException(
                $"Failed to open placeholder for hydration. HRESULT=0x{openResult:X8}");
        }

        try
        {
            var hydrateResult = CfApiNative.CfHydratePlaceholder(
                handle, 0, -1, CF_HYDRATE_FLAGS.NONE, IntPtr.Zero);
            if (hydrateResult < 0)
            {
                throw new InvalidOperationException(
                    $"Failed to hydrate placeholder. HRESULT=0x{hydrateResult:X8}");
            }
        }
        finally
        {
            CfApiNative.CfCloseHandle(handle);
        }

        _logger.LogInformation("Hydrate requested for {LocalPath}", localPath);
        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    public async Task DehydrateFileAsync(string localPath, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        AssertInitialized();

        _logger.LogDebug("Dehydrating file: {LocalPath}", localPath);

        try
        {
            // Unpin so Windows may dehydrate, then request dehydration of the whole file.
            SetPinState(localPath, CF_PIN_STATE.UNPINNED);
            DehydratePlaceholder(localPath);

            // Update hydration state in local DB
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
            SetPinState(localPath, CF_PIN_STATE.PINNED);

            // Update settings pin list
            _settings.PinList.Add(localPath);

            // Update local DB
            var record = await _localStateDb.GetFileRecordAsync(_dbPath!, localPath, ct);
            if (record != null)
            {
                record.HydrationState = HydrationState.Pinned;
                await _localStateDb.UpsertFileRecordAsync(_dbPath!, record, ct);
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
            SetPinState(localPath, CF_PIN_STATE.UNPINNED);

            // Update settings pin list
            _settings.PinList.Remove(localPath);

            // Update local DB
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
    public bool SupportsLocalChangeScan => true;

    /// <summary>
    /// Converts a path to the Win32 extended-length form (<c>\\?\C:\...</c> or
    /// <c>\\?\UNC\server\share\...</c>) so APIs that do not opt into long paths still work beyond
    /// MAX_PATH.
    /// </summary>
    private static string ToExtendedPath(string path)
    {
        if (path.StartsWith(@"\\?\", StringComparison.Ordinal))
            return path;

        var fullPath = Path.GetFullPath(path);
        return fullPath.StartsWith(@"\\", StringComparison.Ordinal)
            ? @"\\?\UNC\" + fullPath[2..]
            : @"\\?\" + fullPath;
    }

    /// <inheritdoc/>
    public bool IsPlaceholderInSync(string localPath)
    {
        try
        {
            // FindFirstFile reads the directory entry only — unlike CfOpenFileWithOplock it does
            // not open the file, so a cloud-only placeholder is not hydrated by this probe. The
            // extended-length prefix keeps paths beyond MAX_PATH working: without it FindFirstFile
            // fails, the probe reports "not in sync" and the scan hydrates/re-uploads the file.
            var findHandle = CfApiNative.FindFirstFile(ToExtendedPath(localPath), out var findData);
            if (findHandle == new IntPtr(-1))
                return false;

            CfApiNative.FindClose(findHandle);

            var state = (CF_PLACEHOLDER_STATE)CfApiNative.CfGetPlaceholderStateFromAttributeTag(
                findData.FileAttributes,
                findData.ReparseTag);

            return state.HasFlag(CF_PLACEHOLDER_STATE.PLACEHOLDER)
                && state.HasFlag(CF_PLACEHOLDER_STATE.IN_SYNC);
        }
        catch (Exception ex)
        {
            // Unknown state must never be mistaken for "unchanged" — treat as "not a placeholder
            // in sync" so the normal (mtime/size) comparison decides.
            _logger.LogDebug(ex, "Could not read placeholder state for {LocalPath}", localPath);
            return false;
        }
    }

    /// <inheritdoc/>
    public Task<bool> IsHydratedAsync(string localPath, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        AssertInitialized();

        try
        {
            var fileInfo = new FileInfo(localPath);
            if (!fileInfo.Exists)
                return Task.FromResult(false);

            // A file without the Cloud Filter reparse point is a regular local file — its content
            // is on disk (e.g. a file downloaded while the context was in Download All mode).
            if ((fileInfo.Attributes & FileAttributes.ReparsePoint) == 0)
                return Task.FromResult(true);

            var openResult = CfApiNative.CfOpenFileWithOplock(localPath, CF_OPEN_FILE_FLAGS.NONE, out var handle);
            if (openResult < 0)
            {
                _logger.LogWarning("CfOpenFileWithOplock returned HRESULT=0x{HResult:X8} for {LocalPath}", openResult, localPath);
                return Task.FromResult(false);
            }

            try
            {
                // The struct has a variable-length FileIdentity trailing array — leave headroom.
                var infoSize = Marshal.SizeOf<CF_PLACEHOLDER_STANDARD_INFO>() + 256;
                var infoPtr = Marshal.AllocHGlobal(infoSize);
                try
                {
                    var hResult = CfApiNative.CfGetPlaceholderInfo(
                        handle,
                        CF_PLACEHOLDER_INFO_CLASS.STANDARD,
                        infoPtr,
                        (uint)infoSize,
                        out _);

                    if (hResult < 0)
                    {
                        _logger.LogWarning("CfGetPlaceholderInfo returned HRESULT=0x{HResult:X8} for {LocalPath}", hResult, localPath);
                        return Task.FromResult(false);
                    }

                    var info = Marshal.PtrToStructure<CF_PLACEHOLDER_STANDARD_INFO>(infoPtr);
                    return Task.FromResult(info.OnDiskDataSize >= fileInfo.Length);
                }
                finally
                {
                    Marshal.FreeHGlobal(infoPtr);
                }
            }
            finally
            {
                CfApiNative.CfCloseHandle(handle);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to check hydration state for {LocalPath}", localPath);
            return Task.FromResult(false);
        }
    }

    /// <inheritdoc/>
    public Task ShutdownAsync(CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        _logger.LogInformation("Shutting down CloudFilterSyncProvider");

        if (_initialized)
        {
            try
            {
                int hResult;

                // Disconnect from callbacks
                if (_connectionKey != 0)
                {
                    hResult = CfApiNative.CfDisconnectSyncRoot(_connectionKey);
                    if (hResult < 0)
                    {
                        _logger.LogWarning("CfDisconnectSyncRoot returned HRESULT=0x{HResult:X8}", hResult);
                    }

                    _connectionKey = 0;
                }

                // Unregister the sync root
                if (_syncRootPath != null)
                {
                    hResult = CfApiNative.CfUnregisterSyncRoot(_syncRootPath);
                    if (hResult < 0)
                    {
                        _logger.LogWarning("CfUnregisterSyncRoot returned HRESULT=0x{HResult:X8}", hResult);
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error during CloudFilterSyncProvider shutdown");
            }

            _initialized = false;
        }

        _callbacks?.Dispose();
        _callbacks = null;

        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        if (_disposed)
            return;

        await ShutdownAsync();
        _disposed = true;
    }

    /// <summary>
    /// Registers the sync root with the Windows Cloud Filter platform.
    /// This enables shell integration: icon overlays, status column, right-click context menu.
    /// </summary>
    private void RegisterSyncRoot(SyncContext context)
    {
        var providerName = Marshal.StringToHGlobalUni("DotNetCloud");
        var providerVersion = Marshal.StringToHGlobalUni("0.1.0");

        try
        {
            var registration = new CF_SYNC_REGISTRATION
            {
                StructSize = (uint)Marshal.SizeOf<CF_SYNC_REGISTRATION>(),
                ProviderName = providerName,
                ProviderVersion = providerVersion,
                SyncRootIdentity = IntPtr.Zero,
                SyncRootIdentityLength = 0,
                FileIdentity = IntPtr.Zero,
                FileIdentityLength = 0,
                // Stable provider identity — must be the same for every version of the product.
                ProviderId = SyncProviderId,
            };

            var policies = new CF_SYNC_POLICIES
            {
                StructSize = (uint)Marshal.SizeOf<CF_SYNC_POLICIES>(),
                // PROGRESSIVE: a read (e.g. an Explorer thumbnail or app seek) completes with only the
                // requested range. FULL would hydrate the entire file even for a 1-byte read, so
                // merely opening a folder would hydrate every file in it.
                HydrationPolicyPrimary = CF_HYDRATION_POLICY_PRIMARY.PROGRESSIVE,
                HydrationPolicyModifier = CF_HYDRATION_POLICY_MODIFIER.NONE,
                // ALWAYS_FULL: placeholders are materialised eagerly (CfCreatePlaceholders on
                // start-up and for each new remote file), so the provider owns the directory
                // contents. With PARTIAL, Windows asks FETCH_PLACEHOLDERS for the sync-root
                // directory when resolving a name underneath it — creating a file directly in the
                // sync root then failed with ERROR_CANT_RESOLVE_FILENAME (0x80070781).
                PopulationPolicyPrimary = CF_POPULATION_POLICY_PRIMARY.ALWAYS_FULL,
                PopulationPolicyModifier = CF_POPULATION_POLICY_MODIFIER.NONE,
                InSyncPolicy = CF_INSYNC_POLICY.NONE,
                HardLinkPolicy = CF_HARDLINK_POLICY.NONE,
            };

            // UPDATE re-applies the policies on an already-registered sync root, so a policy
            // change ships with the next app update without the user re-creating the sync root.
            // DISABLE_ON_DEMAND_POPULATION_ON_ROOT keeps Windows from asking the provider to
            // enumerate the sync root itself — the provider materialises all placeholders eagerly.
            var hResult = CfApiNative.CfRegisterSyncRoot(
                _syncRootPath!,
                in registration,
                in policies,
                CF_REGISTER_FLAGS.UPDATE | CF_REGISTER_FLAGS.DISABLE_ON_DEMAND_POPULATION_ON_ROOT);

            if (hResult < 0)
            {
                // Not registered yet — a plain first-time registration.
                hResult = CfApiNative.CfRegisterSyncRoot(
                    _syncRootPath!,
                    in registration,
                    in policies,
                    CF_REGISTER_FLAGS.DISABLE_ON_DEMAND_POPULATION_ON_ROOT);
            }

            if (hResult < 0 && hResult != CfHResult.HR_CLOUD_FILE_ALREADY_CONNECTED)
            {
                _logger.LogWarning(
                    "CfRegisterSyncRoot returned HRESULT=0x{HResult:X8}. Sync root may already be registered.",
                    hResult);
            }
        }
        finally
        {
            Marshal.FreeHGlobal(providerName);
            Marshal.FreeHGlobal(providerVersion);
        }
    }

    /// <summary>
    /// Connects to the sync root to receive Cloud Filter callbacks.
    /// </summary>
    private void ConnectSyncRoot()
    {
        var callbackTable = _callbacks!.GetCallbackRegistrationTable();

        var hResult = CfApiNative.CfConnectSyncRoot(
            _syncRootPath!,
            callbackTable,
            IntPtr.Zero,
            CF_CONNECT_FLAGS.REQUIRE_FULL_FILE_PATH | CF_CONNECT_FLAGS.REQUIRE_PROCESS_INFO,
            out _connectionKey);

        if (hResult < 0)
        {
            _logger.LogError("CfConnectSyncRoot failed with HRESULT={HResult}", hResult);
            throw new InvalidOperationException(
                $"Failed to connect sync root. HRESULT=0x{hResult:X8}");
        }

        _logger.LogDebug("Connected to sync root. ConnectionKey={Key}", _connectionKey);
    }

    /// <summary>
    /// Sets the pin state of a placeholder using an oplock handle.
    /// </summary>
    private void SetPinState(string localPath, CF_PIN_STATE pinState)
    {
        var openResult = CfApiNative.CfOpenFileWithOplock(localPath, CF_OPEN_FILE_FLAGS.NONE, out var handle);
        if (openResult < 0)
        {
            _logger.LogWarning(
                "CfOpenFileWithOplock returned HRESULT=0x{HResult:X8} for {LocalPath}", openResult, localPath);
            return;
        }

        try
        {
            var hResult = CfApiNative.CfSetPinState(handle, pinState, CF_SET_PIN_FLAGS.NONE, IntPtr.Zero);
            if (hResult < 0)
            {
                _logger.LogWarning(
                    "CfSetPinState({PinState}) returned HRESULT=0x{HResult:X8} for {LocalPath}",
                    pinState, hResult, localPath);
            }
        }
        finally
        {
            CfApiNative.CfCloseHandle(handle);
        }
    }

    /// <summary>
    /// Dehydrates a placeholder file (removes the local copy).
    /// </summary>
    private void DehydratePlaceholder(string localPath)
    {
        var openResult = CfApiNative.CfOpenFileWithOplock(localPath, CF_OPEN_FILE_FLAGS.NONE, out var handle);
        if (openResult < 0)
        {
            _logger.LogWarning(
                "CfOpenFileWithOplock returned HRESULT=0x{HResult:X8} for {LocalPath}", openResult, localPath);
            return;
        }

        try
        {
            var hResult = CfApiNative.CfDehydratePlaceholder(handle, 0, -1, CF_DEHYDRATE_FLAGS.NONE, IntPtr.Zero);
            if (hResult < 0)
            {
                _logger.LogWarning(
                    "CfDehydratePlaceholder returned HRESULT=0x{HResult:X8} for {LocalPath}", hResult, localPath);
            }
        }
        finally
        {
            CfApiNative.CfCloseHandle(handle);
        }
    }

    /// <summary>
    /// Marks the state-DB records of freshly created placeholders as cloud-only.
    /// A state DB written by an earlier build, restored from a backup, or left over from a
    /// context that previously ran in Download All mode can carry
    /// <see cref="HydrationState.Hydrated"/> records for files that has just been turned into a
    /// metadata-only placeholder. If such a record survives the later switch back to Download
    /// All, Windows deletes the un-hydrated placeholder when the sync root is unregistered and
    /// the physical scan then propagates the missing file to the server as a user deletion.
    /// Only entries that were created by this call (<c>Result &gt;= 0</c>) are touched — entries
    /// reporting <c>ERROR_ALREADY_EXISTS</c> are left alone so genuinely hydrated files keep
    /// their state.
    /// </summary>
    private async Task AlignPlaceholderRecordHydrationAsync(
        CF_PLACEHOLDER_CREATE_INFO[] batch,
        int processedCount,
        CancellationToken ct)
    {
        if (_dbPath is null)
            return;

        var downgraded = new List<LocalFileRecord>();
        for (var index = 0; index < Math.Min(processedCount, batch.Length); index++)
        {
            var entry = batch[index];
            if (entry.Result < 0 || entry.FileIdentity == IntPtr.Zero || entry.FileIdentityLength < 16u)
                continue;

            var identity = new byte[16];
            Marshal.Copy(entry.FileIdentity, identity, 0, 16);
            var nodeId = new Guid(identity);
            if (nodeId == Guid.Empty)
                continue;

            try
            {
                var record = await _localStateDb.GetFileRecordByNodeIdAsync(_dbPath, nodeId, ct);
                if (record is null || record.HydrationState != HydrationState.Hydrated)
                    continue;

                record.HydrationState = HydrationState.CloudOnly;
                downgraded.Add(record);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogDebug(ex, "Could not read state record for placeholder {NodeId}.", nodeId);
            }
        }

        if (downgraded.Count == 0)
            return;

        await _localStateDb.UpsertFileRecordsBatchAsync(_dbPath, downgraded, ct);
        _logger.LogInformation(
            "Marked {Count} freshly created placeholder record(s) as cloud-only.", downgraded.Count);
    }

    /// <summary>
    /// Recursively builds placeholder entries grouped by parent directory from the server tree.
    /// </summary>
    private void BuildPlaceholderList(
        SyncTreeNodeResponse node,
        string parentRelativePath,
        Dictionary<string, List<CF_PLACEHOLDER_CREATE_INFO>> groups,
        List<IntPtr> allocatedPointers)
    {
        // A server-supplied name is a single path segment. Reject anything that could escape the
        // sync root (rooted paths, separators, "..") before it reaches the cloud filter API.
        if (!IsSafeNodeName(node.Name))
        {
            _logger.LogWarning("Skipping server node with unsafe name: {Name}", node.Name);
            return;
        }

        var relativePath = string.IsNullOrEmpty(parentRelativePath)
            ? node.Name!
            : Path.Combine(parentRelativePath, node.Name!);

        if (!IsWithinSyncRoot(relativePath))
        {
            _logger.LogWarning("Skipping server node outside the sync root: {Path}", relativePath);
            return;
        }

        var isFolder = string.Equals(node.NodeType, "Folder", StringComparison.OrdinalIgnoreCase);

        var updatedUtc = SyncTime.ToUtc(node.UpdatedAt);

        var fsMetadata = new CF_FS_METADATA
        {
            CreationTime = updatedUtc.ToFileTimeUtc(),
            LastAccessTime = DateTime.UtcNow.ToFileTimeUtc(),
            LastWriteTime = updatedUtc.ToFileTimeUtc(),
            ChangeTime = updatedUtc.ToFileTimeUtc(),
            FileAttributes = isFolder ? (uint)System.IO.FileAttributes.Directory : (uint)System.IO.FileAttributes.Normal,
            FileSize = isFolder ? 0 : node.Size,
        };

        // Entry name is the leaf name relative to the parent directory — must stay alive until
        // CfCreatePlaceholders returns.
        var namePtr = Marshal.StringToHGlobalUni(node.Name!);
        allocatedPointers.Add(namePtr);

        // Store the server node id in the placeholder's file identity so FETCH_DATA callbacks
        // can download the correct content without a path lookup.
        var fileIdentityPtr = IntPtr.Zero;
        uint fileIdentityLength = 0;
        if (node.NodeId != Guid.Empty)
        {
            var identityBytes = node.NodeId.ToByteArray();
            fileIdentityPtr = Marshal.AllocHGlobal(identityBytes.Length);
            Marshal.Copy(identityBytes, 0, fileIdentityPtr, identityBytes.Length);
            allocatedPointers.Add(fileIdentityPtr);
            fileIdentityLength = (uint)identityBytes.Length;
        }

        var flags = CF_PLACEHOLDER_CREATE_FLAGS.MARK_IN_SYNC;
        if (isFolder)
        {
            // Directory contents are populated explicitly by CfCreatePlaceholders, not on demand.
            flags |= CF_PLACEHOLDER_CREATE_FLAGS.DISABLE_ON_DEMAND_POPULATION;
        }

        var placeholderInfo = new CF_PLACEHOLDER_CREATE_INFO
        {
            RelativeFileName = namePtr,
            FsMetadata = fsMetadata,
            FileIdentity = fileIdentityPtr,
            FileIdentityLength = fileIdentityLength,
            Flags = flags,
            Result = 0,
            CreateUsn = 0,
        };

        if (!groups.TryGetValue(parentRelativePath, out var group))
        {
            group = new List<CF_PLACEHOLDER_CREATE_INFO>();
            groups[parentRelativePath] = group;
        }

        group.Add(placeholderInfo);

        // Recurse into children
        if (isFolder && node.Children != null)
        {
            foreach (var child in node.Children)
            {
                BuildPlaceholderList(child, relativePath, groups, allocatedPointers);
            }
        }
    }

    private static bool IsSafeNodeName(string? name) =>
        !string.IsNullOrWhiteSpace(name)
        && name is not "." and not ".."
        && !Path.IsPathRooted(name)
        && name.IndexOf(Path.DirectorySeparatorChar) < 0
        && name.IndexOf(Path.AltDirectorySeparatorChar) < 0;

    private bool IsWithinSyncRoot(string relativePath)
    {
        if (string.IsNullOrEmpty(_syncRootPath))
            return false;

        var root = Path.GetFullPath(_syncRootPath);
        var candidate = Path.GetFullPath(Path.Combine(root, relativePath));
        var prefix = root.EndsWith(Path.DirectorySeparatorChar) ? root : root + Path.DirectorySeparatorChar;
        return string.Equals(candidate, root, StringComparison.OrdinalIgnoreCase)
            || candidate.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    private void AssertInitialized()
    {
        if (!_initialized)
        {
            throw new InvalidOperationException(
                "CloudFilterSyncProvider has not been initialized. Call InitializeAsync first.");
        }
    }
}
