using System.Text.Json;
using DotNetCloud.Client.Core.Api;
using DotNetCloud.Client.Core.Auth;
using DotNetCloud.Client.Core.Conflict;
using DotNetCloud.Client.Core.LocalState;
using DotNetCloud.Client.Core.Platform;
using DotNetCloud.Client.Core.SelectiveSync;
using DotNetCloud.Client.Core.Sync;
using DotNetCloud.Client.Core.SyncIgnore;
using DotNetCloud.Client.Core.Transfer;
using DotNetCloud.Client.Core.VirtualFiles;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace DotNetCloud.Client.Core.Sync;

/// <summary>
/// Manages multiple sync contexts (one per OS-user + server-account pair),
/// creating and supervising a dedicated <see cref="ISyncEngine"/> for each.
/// </summary>
public sealed class SyncContextManager : ISyncContextManager, IAsyncDisposable
{
    private static readonly JsonSerializerOptions JsonOptions =
        new() { WriteIndented = true, PropertyNameCaseInsensitive = true };

    private readonly string _registryPath;
    private readonly string _dataRoot;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILoggerFactory _loggerFactory;
    private readonly ILogger<SyncContextManager> _logger;
    private readonly VirtualFileSettings? _virtualFileSettings;
    private readonly IVirtualFileProviderFactory? _vfsProviderFactory;

    // Dictionary is protected by _lock after startup.
    // LoadContextsAsync is called once before IPC server starts (no lock needed there).
    private readonly Dictionary<Guid, RunningContext> _contexts = [];
    private readonly SemaphoreSlim _lock = new(1, 1);
    private const string DataRootEnvVar = "DOTNETCLOUD_SYNC_DATA_ROOT";

    /// <summary>
    /// Marker file written into a context's data directory when the user switches Storage Mode
    /// from Files On Demand to Download All. The next physical start resets the context's state
    /// for a full resync (<see cref="ILocalStateDb.ResetForPhysicalResyncAsync"/>) before the
    /// engine's first pass and deletes the marker.
    /// </summary>
    public const string PhysicalResyncMarkerFileName = "pending-physical-resync";

    /// <inheritdoc/>
    public event EventHandler<SyncProgressEventArgs>? SyncProgress;

    /// <inheritdoc/>
    public event EventHandler<SyncCompleteEventArgs>? SyncComplete;

    /// <inheritdoc/>
    public event EventHandler<SyncErrorEventArgs>? SyncError;

    /// <inheritdoc/>
    public event EventHandler<SyncConflictDetectedEventArgs>? ConflictDetected;

    /// <inheritdoc/>
    public event EventHandler<SyncConflictAutoResolvedEventArgs>? ConflictAutoResolved;

    /// <inheritdoc/>
    public event EventHandler<ContextTransferProgressEventArgs>? TransferProgress;

    /// <inheritdoc/>
    public event EventHandler<ContextTransferCompleteEventArgs>? TransferComplete;

    /// <inheritdoc/>
    public event EventHandler<SizeLimitDecisionRequestedEventArgs>? SizeLimitDecisionRequested;

    /// <summary>Initializes a new <see cref="SyncContextManager"/>.</summary>
    public SyncContextManager(
        IHttpClientFactory httpClientFactory,
        ILoggerFactory loggerFactory,
        ILogger<SyncContextManager> logger,
        VirtualFileSettings? virtualFileSettings = null,
        IVirtualFileProviderFactory? vfsProviderFactory = null)
    {
        _httpClientFactory = httpClientFactory;
        _loggerFactory = loggerFactory;
        _logger = logger;
        _virtualFileSettings = virtualFileSettings;
        _vfsProviderFactory = vfsProviderFactory;

        _dataRoot = GetSystemDataRoot();
        _registryPath = Path.Combine(_dataRoot, "contexts.json");
        Directory.CreateDirectory(_dataRoot);
    }

    // ── Lifecycle ──────────────────────────────────────────────────────────

    /// <inheritdoc/>
    public async Task LoadContextsAsync(CancellationToken cancellationToken = default)
    {
        var registrations = await LoadRegistrationsAsync(cancellationToken);
        _logger.LogInformation("Loading {Count} persisted sync context(s).", registrations.Count);

        // Pre-register every context (offline) so each engine can compute its sibling
        // scoped-folder exclusions while the contexts are still starting up.
        foreach (var reg in registrations)
        {
            RegisterOfflineContext(reg);
        }

        foreach (var reg in registrations)
        {
            try
            {
                // Called at startup (sequential, before IPC accepts connections — no lock needed).
                await StartContextInternalAsync(reg, cancellationToken);

                // Best-effort reconcile of the server-side sync folder registration.
                var startedRunning = await GetRunningContextAsync(reg.Id);
                if (startedRunning is not null)
                    await TryReconcileServerRegistrationAsync(startedRunning, cancellationToken);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to start sync engine for context {ContextId} ({DisplayName}). Registering as offline.",
                    reg.Id, reg.DisplayName);

                // Register the context without a running engine so it still
                // appears in ListContexts (shown as offline/error in the UI).
                RegisterOfflineContext(reg, FormatStartFailure(ex));
            }
        }

        ApplyScopedFolderExclusions();
    }

    /// <inheritdoc/>
    public async Task StopAllAsync(CancellationToken cancellationToken = default)
    {
        // Snapshot and detach every context under the lock, then stop engines and providers
        // outside it: Linux FUSE unmounts can wait up to 10 s per mount and must not block
        // other callers of the context manager.
        List<RunningContext> contexts;
        await _lock.WaitAsync(cancellationToken);
        try
        {
            contexts = _contexts.Values.ToList();
            _contexts.Clear();
        }
        finally
        {
            _lock.Release();
        }

        var stopTasks = contexts.Select(async ctx =>
        {
            try
            {
                if (ctx.Engine is not null)
                {
                    await ctx.Engine.StopAsync(cancellationToken);
                    await ctx.Engine.DisposeAsync();
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error stopping context {ContextId}.", ctx.Registration.Id);
            }

            // Provider shutdowns run in parallel across contexts (Linux FUSE unmount can
            // wait up to 10 s per mount).
            await ShutdownProviderAsync(ctx.VfsProvider, ctx.Registration.Id);
        });

        await Task.WhenAll(stopTasks);
    }

    // ── Context management ─────────────────────────────────────────────────

    /// <inheritdoc/>
    public async Task<IReadOnlyList<SyncContextRegistration>> GetContextsAsync()
    {
        await _lock.WaitAsync();
        try
        {
            return _contexts.Values.Select(c => c.Registration).ToList();
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<SyncContextRegistration>> GetPersistedContextsAsync(
        CancellationToken cancellationToken = default)
        => await LoadRegistrationsAsync(cancellationToken);

    /// <inheritdoc/>
    public async Task<IChunkedTransferClient?> GetTransferClientAsync(
        Guid contextId,
        CancellationToken cancellationToken = default)
    {
        await _lock.WaitAsync(cancellationToken);
        try
        {
            return _contexts.TryGetValue(contextId, out var running) ? running.Transfer : null;
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <inheritdoc/>
    public async Task<SyncContextRegistration> AddContextAsync(
        AddAccountRequest request,
        CancellationToken cancellationToken = default)
    {
        var contextId = Guid.CreateVersion7();
        var dataDirectory = Path.Combine(_dataRoot, contextId.ToString("N"));
        Directory.CreateDirectory(dataDirectory);

        var accountKey = BuildAccountKey(request.ServerBaseUrl, request.UserId);
        var registration = new SyncContextRegistration
        {
            Id = contextId,
            ServerBaseUrl = request.ServerBaseUrl,
            UserId = request.UserId,
            LocalFolderPath = request.LocalFolderPath,
            DisplayName = request.DisplayName,
            AccountKey = accountKey,
            OsUserName = request.OsUserName,
            DataDirectory = dataDirectory,
            FullScanInterval = request.FullScanInterval,
            ServerFolderId = request.ServerFolderId,
            ServerFolderDisplayPath = request.ServerFolderDisplayPath,
        };

        // Persist tokens before starting the engine so RefreshAccessTokenAsync finds them
        var tokenStore = CreateTokenStore(dataDirectory);
        await tokenStore.SaveAsync(accountKey, new TokenInfo
        {
            AccessToken = request.AccessToken,
            RefreshToken = request.RefreshToken,
            ExpiresAt = request.ExpiresAt,
        }, cancellationToken);

        await _lock.WaitAsync(cancellationToken);
        try
        {
            try
            {
                await StartContextInternalAsync(registration, cancellationToken);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex,
                    "Failed to start sync engine for new context {ContextId}. " +
                    "Account will be saved as offline.",
                    contextId);

                // Register the context as offline so the account still appears in the UI.
                RegisterOfflineContext(registration, FormatStartFailure(ex));
            }

            ApplyScopedFolderExclusions();
            await SaveRegistrationsAsync(cancellationToken);
        }
        finally
        {
            _lock.Release();
        }

        _logger.LogInformation("Added sync context {ContextId}.", contextId);

        // Best-effort server-side registration of the sync folder.
        var addedRunning = await GetRunningContextAsync(contextId);
        if (addedRunning is not null)
            await TryRegisterSyncFolderOnServerAsync(addedRunning, cancellationToken);

        return registration;
    }

    /// <inheritdoc/>
    public async Task<SyncContextRegistration> AddFolderAsync(
        Guid existingContextId,
        string localFolderPath,
        Guid? serverFolderId,
        string? serverFolderDisplayPath,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(localFolderPath))
            throw new ArgumentException("A local folder path is required.", nameof(localFolderPath));

        var source = await GetRunningContextAsync(existingContextId);
        if (source is null)
            throw new InvalidOperationException("Source sync context not found.");

        var sourceRegistration = source.Registration;
        var contextId = Guid.CreateVersion7();
        var dataDirectory = Path.Combine(_dataRoot, contextId.ToString("N"));
        Directory.CreateDirectory(dataDirectory);

        // Copy the existing account's tokens so the new folder shares the same account (no re-auth).
        var sourceTokenStore = CreateTokenStore(sourceRegistration.DataDirectory);
        var token = await sourceTokenStore.LoadAsync(sourceRegistration.AccountKey, cancellationToken);
        if (token is null)
            throw new InvalidOperationException("No stored tokens are available for the account.");

        var newTokenStore = CreateTokenStore(dataDirectory);
        await newTokenStore.SaveAsync(sourceRegistration.AccountKey, token, cancellationToken);

        var newRegistration = new SyncContextRegistration
        {
            Id = contextId,
            ServerBaseUrl = sourceRegistration.ServerBaseUrl,
            UserId = sourceRegistration.UserId,
            LocalFolderPath = localFolderPath,
            DisplayName = sourceRegistration.DisplayName,
            AccountKey = sourceRegistration.AccountKey,
            OsUserName = sourceRegistration.OsUserName,
            DataDirectory = dataDirectory,
            FullScanInterval = sourceRegistration.FullScanInterval,
            ServerFolderId = serverFolderId,
            ServerFolderDisplayPath = serverFolderDisplayPath,
        };

        await _lock.WaitAsync(cancellationToken);
        try
        {
            try
            {
                await StartContextInternalAsync(newRegistration, cancellationToken);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to start sync engine for new folder context {ContextId}.", contextId);
                RegisterOfflineContext(newRegistration, FormatStartFailure(ex));
            }

            // Make sibling engines (e.g. the whole-account context) exclude the new scoped folder.
            ApplyScopedFolderExclusions();
            await SaveRegistrationsAsync(cancellationToken);
        }
        finally
        {
            _lock.Release();
        }

        // Best-effort server-side registration of the sync folder.
        var addedRunning = await GetRunningContextAsync(contextId);
        if (addedRunning is not null)
            await TryRegisterSyncFolderOnServerAsync(addedRunning, cancellationToken);

        _logger.LogInformation("Added sync folder {LocalFolder} for context {ContextId}.",
            localFolderPath, existingContextId);
        return newRegistration;
    }

    /// <inheritdoc/>
    public async Task RemoveContextAsync(Guid contextId, CancellationToken cancellationToken = default)
    {
        IDotNetCloudApiClient? removedApiClient = null;
        Guid? removedServerFolderId = null;
        string? removedDataDirectory = null;
        IVirtualFileProvider? removedVfsProvider = null;

        await _lock.WaitAsync(cancellationToken);
        try
        {
            if (!_contexts.TryGetValue(contextId, out var running))
            {
                _logger.LogWarning("Context {ContextId} not found for removal.", contextId);
                return;
            }

            if (running.Engine is not null)
            {
                await running.Engine.StopAsync(cancellationToken);
                await running.Engine.DisposeAsync();
            }

            // Capture before removal so the best-effort cleanup (outside the lock) can use it.
            removedApiClient = running.ApiClient;
            removedServerFolderId = running.Registration.ServerFolderId;
            removedDataDirectory = running.Registration.DataDirectory;
            removedVfsProvider = running.VfsProvider;

            var tokenStore = CreateTokenStore(running.Registration.DataDirectory);
            await tokenStore.DeleteAsync(running.Registration.AccountKey, cancellationToken);

            _contexts.Remove(contextId);

            // Drop the removed context's scoped folder from sibling engines' exclusions.
            ApplyScopedFolderExclusions();
            await SaveRegistrationsAsync(cancellationToken);
        }
        finally
        {
            _lock.Release();
        }

        // Best-effort server-side unregistration of the sync folder, in parallel with the
        // provider shutdown (Linux fusermount3 -u can wait up to 10 s).
        await Task.WhenAll(
            TryUnregisterSyncFolderOnServerAsync(removedApiClient, removedServerFolderId, cancellationToken),
            ShutdownProviderAsync(removedVfsProvider, contextId));

        // Best-effort cleanup of the removed context's data directory (state DB, tokens, …)
        // so it doesn't linger as an orphan after the context is removed.
        if (removedDataDirectory is not null)
        {
            try
            {
                // Microsoft.Data.Sqlite pools connections: a pooled handle to the removed context's
                // state.db keeps the file open after the engine is disposed, so the directory
                // delete failed with "state.db is being used by another process". Clear the pools
                // first — remaining contexts simply reopen on their next query.
                SqliteConnection.ClearAllPools();

                if (Directory.Exists(removedDataDirectory))
                    Directory.Delete(removedDataDirectory, recursive: true);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex,
                    "Could not remove data directory for removed context {ContextId}.", contextId);
            }
        }

        _logger.LogInformation("Removed sync context {ContextId}.", contextId);
    }

    /// <inheritdoc/>
    public async Task<int> ReauthenticateAccountAsync(
        Guid contextId,
        string accessToken,
        string refreshToken,
        DateTimeOffset expiresAt,
        CancellationToken cancellationToken = default)
    {
        await _lock.WaitAsync(cancellationToken);
        try
        {
            if (!_contexts.TryGetValue(contextId, out var primary))
                throw new InvalidOperationException("Account context not found for re-authentication.");

            var accountKey = primary.Registration.AccountKey;

            // Snapshot BEFORE restarting: StartContextInternalAsync replaces entries in
            // _contexts while iterating, which would otherwise throw on enumeration.
            var targets = _contexts.Values
                .Where(c => string.Equals(c.Registration.AccountKey, accountKey, StringComparison.OrdinalIgnoreCase))
                .ToList();

            var updated = 0;
            foreach (var running in targets)
            {
                var registration = running.Registration;

                // Persist the fresh tokens so engines (re)started later find them.
                var tokenStore = CreateTokenStore(registration.DataDirectory);
                await tokenStore.SaveAsync(accountKey, new TokenInfo
                {
                    AccessToken = accessToken,
                    RefreshToken = refreshToken,
                    ExpiresAt = expiresAt,
                }, cancellationToken);

                // Refresh the in-memory access token for running API clients.
                if (running.ApiClient is not null)
                    running.ApiClient.AccessToken = accessToken;

                // Restart engines that failed to start (offline) so the account comes back online.
                if (running.Engine is null)
                {
                    _logger.LogInformation(
                        "Restarting offline sync engine for context {ContextId} after re-authentication.",
                        registration.Id);
                    try
                    {
                        await StartContextInternalAsync(registration, cancellationToken);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogError(ex,
                            "Failed to restart sync engine for context {ContextId} after re-authentication.",
                            registration.Id);
                        RegisterOfflineContext(registration, FormatStartFailure(ex));
                    }
                }

                updated++;
            }

            ApplyScopedFolderExclusions();

            _logger.LogInformation(
                "Re-authenticated account: updated {Count} context(s).",
                updated);
            return updated;
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <inheritdoc/>
    public async Task<int> UpdateAccountDisplayNameAsync(
        Guid contextId,
        string displayName,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(displayName))
            throw new ArgumentException("A display name is required.", nameof(displayName));

        await _lock.WaitAsync(cancellationToken);
        try
        {
            if (!_contexts.TryGetValue(contextId, out var primary))
                return 0;

            var accountKey = primary.Registration.AccountKey;
            var updated = 0;

            // Every folder context of the account mirrors the same account display name.
            foreach (var kvp in _contexts.ToList())
            {
                var running = kvp.Value;
                if (!string.Equals(running.Registration.AccountKey, accountKey, StringComparison.OrdinalIgnoreCase))
                    continue;

                running.Registration.DisplayName = displayName;
                running.SyncContext.DisplayName = displayName;
                updated++;
            }

            if (updated > 0)
                await SaveRegistrationsAsync(cancellationToken);

            _logger.LogInformation(
                "Updated display name for account (context {ContextId}, {Count} context(s)).",
                contextId, updated);
            return updated;
        }
        finally
        {
            _lock.Release();
        }
    }

    // ── Per-context operations ─────────────────────────────────────────────

    /// <inheritdoc/>
    public async Task<SyncStatus?> GetStatusAsync(
        Guid contextId,
        CancellationToken cancellationToken = default)
    {
        await _lock.WaitAsync(cancellationToken);
        try
        {
            if (!_contexts.TryGetValue(contextId, out var running))
                return null;

            if (running.Engine is null)
            {
                var reason = string.IsNullOrWhiteSpace(running.OfflineReason)
                    ? "Sync engine failed to start."
                    : $"Sync engine failed to start: {running.OfflineReason}";
                return new SyncStatus { State = SyncState.Error, LastError = reason };
            }

            return await running.Engine.GetStatusAsync(running.SyncContext, cancellationToken);
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <inheritdoc/>
    public async Task PauseAsync(Guid contextId, CancellationToken cancellationToken = default)
    {
        var running = await GetRunningContextAsync(contextId);
        if (running?.Engine is null)
            return;
        await running.Engine.PauseAsync(running.SyncContext, cancellationToken);
    }

    /// <inheritdoc/>
    public async Task ResumeAsync(Guid contextId, CancellationToken cancellationToken = default)
    {
        var running = await GetRunningContextAsync(contextId);
        if (running?.Engine is null)
            return;
        await running.Engine.ResumeAsync(running.SyncContext, cancellationToken);
    }

    /// <inheritdoc/>
    public async Task SyncNowAsync(Guid contextId, CancellationToken cancellationToken = default)
    {
        var running = await GetRunningContextAsync(contextId);
        if (running?.Engine is null)
            return;
        await running.Engine.SyncAsync(running.SyncContext, cancellationToken);
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<DotNetCloud.Client.Core.LocalState.ConflictRecord>> ListConflictsAsync(
        Guid contextId, bool includeHistory, CancellationToken cancellationToken = default)
    {
        var running = await GetRunningContextAsync(contextId);
        if (running?.StateDb is null)
            return [];

        var dbPath = running.SyncContext.StateDatabasePath;
        if (includeHistory)
            return await running.StateDb.GetConflictHistoryAsync(dbPath, cancellationToken);

        return await running.StateDb.GetUnresolvedConflictsAsync(dbPath, cancellationToken);
    }

    /// <inheritdoc/>
    public async Task ResolveConflictAsync(
        Guid contextId, int conflictId, string resolution,
        CancellationToken cancellationToken = default)
    {
        var running = await GetRunningContextAsync(contextId);
        if (running?.StateDb is null)
            return;

        await running.StateDb.ResolveConflictAsync(
            running.SyncContext.StateDatabasePath, conflictId, resolution, cancellationToken);
    }

    /// <inheritdoc/>
    public async Task<int> BatchResolveConflictsAsync(
        string resolution, CancellationToken cancellationToken = default)
    {
        var total = 0;
        foreach (var contextId in _contexts.Keys)
        {
            var running = await GetRunningContextAsync(contextId);
            if (running?.StateDb is null)
                continue;

            var count = await running.StateDb.BatchResolveConflictsAsync(
                running.SyncContext.StateDatabasePath, resolution, cancellationToken);
            total += count;

            if (count > 0)
            {
                _logger.LogInformation(
                    "Batch-resolved {Count} conflict(s) for context {ContextId} with resolution '{Resolution}'.",
                    count, contextId, resolution);
            }
        }
        return total;
    }

    /// <inheritdoc/>
    public async Task UpdateBandwidthAsync(
        decimal uploadLimitKbps, decimal downloadLimitKbps,
        CancellationToken cancellationToken = default)
    {
        // Persist to sync-settings.json so new contexts pick up the values.
        await PersistBandwidthSettingsAsync(uploadLimitKbps, downloadLimitKbps, cancellationToken);

        _logger.LogInformation(
            "Bandwidth limits updated: upload={Upload} KB/s, download={Download} KB/s.",
            uploadLimitKbps, downloadLimitKbps);
    }

    /// <inheritdoc/>
    public async Task UpdateSelectiveSyncAsync(
        Guid contextId,
        IReadOnlyList<SelectiveSyncRule> rules,
        CancellationToken cancellationToken = default)
    {
        var running = await GetRunningContextAsync(contextId);
        if (running is null || running.SelectiveSync is null || running.StateDb is null)
            return;

        // Snapshot the previously excluded paths so we can detect newly excluded folders.
        var previouslyExcluded = new HashSet<string>(
            running.SelectiveSync.GetRules(contextId)
                .Where(r => !r.IsInclude)
                .Select(r => NormalizeRulePath(r.FolderPath)),
            StringComparer.OrdinalIgnoreCase);

        running.SelectiveSync.ClearRules(contextId);
        foreach (var rule in rules)
        {
            if (rule.IsInclude)
                running.SelectiveSync.Include(contextId, rule.FolderPath);
            else
                running.SelectiveSync.Exclude(contextId, rule.FolderPath);
        }

        await running.SelectiveSync.SaveAsync(running.StateDb, running.SyncContext.StateDatabasePath, contextId, cancellationToken);

        // Newly excluded folders: discard any queued work for that subtree. A queued server
        // deletion here would be the destructive result of the client-side cleanup that
        // removes the local copies of an ignored folder — it must never reach the server.
        var newlyExcluded = running.SelectiveSync.GetRules(contextId)
            .Where(r => !r.IsInclude)
            .Select(r => r.FolderPath)
            .Where(p => !previouslyExcluded.Contains(NormalizeRulePath(p)))
            .ToList();

        if (newlyExcluded.Count == 0)
            return;

        foreach (var rulePath in newlyExcluded)
        {
            var relative = rulePath.Replace('/', Path.DirectorySeparatorChar).Trim(Path.DirectorySeparatorChar);
            var localPath = relative.Length == 0
                ? running.SyncContext.LocalFolderPath
                : Path.Combine(running.SyncContext.LocalFolderPath, relative);

            await running.StateDb.RemovePendingOperationsUnderPathAsync(
                running.SyncContext.StateDatabasePath, localPath, cancellationToken);
        }

        _logger.LogInformation(
            "Excluded {Count} folder(s) from sync for context {ContextId}; discarded queued operations for those subtrees.",
            newlyExcluded.Count, contextId);
    }

    private static string NormalizeRulePath(string path) =>
        "/" + path.Replace('\\', '/').Trim('/');

    /// <inheritdoc/>
    public async Task<IReadOnlyList<SelectiveSyncRule>> GetSelectiveSyncRulesAsync(
        Guid contextId, CancellationToken cancellationToken = default)
    {
        var running = await GetRunningContextAsync(contextId);
        if (running?.SelectiveSync is null)
            return [];

        return running.SelectiveSync.GetRules(contextId);
    }

    /// <inheritdoc/>
    public async Task ApplySizeLimitDecisionAsync(
        Guid contextId, string relativePath, bool syncFolder, CancellationToken cancellationToken = default)
    {
        var running = await GetRunningContextAsync(contextId);
        if (running is null || running.SelectiveSync is null || running.StateDb is null)
            return;

        running.SelectiveSync.SetRule(contextId, "/" + relativePath.TrimStart('/'), syncFolder, "SizeLimit");
        await running.SelectiveSync.SaveAsync(running.StateDb, running.SyncContext.StateDatabasePath, contextId, cancellationToken);
    }

    /// <inheritdoc/>
    public async Task SetSizeLimitSettingsAsync(bool enabled, long maxFolderSizeBytes, CancellationToken cancellationToken = default)
    {
        await _lock.WaitAsync(cancellationToken);
        try
        {
            foreach (var running in _contexts.Values)
            {
                if (running.Engine is not null)
                {
                    running.Engine.SizeLimitEnabled = enabled;
                    running.Engine.MaxFolderSizeBytes = maxFolderSizeBytes;
                }
            }
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <inheritdoc/>
    public async Task<SyncTreeNodeResponse?> GetFolderTreeAsync(
        Guid contextId, CancellationToken cancellationToken = default)
    {
        var running = await GetRunningContextAsync(contextId);
        if (running?.ApiClient is null)
            return null;

        // The access token may not be set yet if this is called before the first
        // sync pass (e.g. immediately after add-account). Load it from the token store.
        await EnsureAccessTokenAsync(running, cancellationToken);

        return await running.ApiClient.GetFolderTreeAsync(null, cancellationToken);
    }

    /// <inheritdoc/>
    public async Task<FileNodeResponse> CreateRemoteFolderAsync(
        Guid contextId, string name, Guid? parentId,
        CancellationToken cancellationToken = default)
    {
        var running = await GetRunningContextAsync(contextId);
        if (running?.ApiClient is null)
            throw new InvalidOperationException("Sync context not found or not running.");

        // The access token may not be set yet if this is called outside the sync loop.
        await EnsureAccessTokenAsync(running, cancellationToken);

        return await running.ApiClient.CreateFolderAsync(name, parentId, cancellationToken);
    }

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        await StopAllAsync(CancellationToken.None);
        _lock.Dispose();
    }

    // ── Private helpers ───────────────────────────────────────────────────

    /// <summary>
    /// Creates and starts a sync engine for <paramref name="registration"/>,
    /// then stores it in <see cref="_contexts"/>.
    /// Must be called either at startup (before IPC server) or while <see cref="_lock"/> is held.
    /// </summary>
    private async Task StartContextInternalAsync(
        SyncContextRegistration registration,
        CancellationToken cancellationToken)
    {
        // Create the engine first so the context can carry its authenticated transfer client
        // (files-on-demand hydration downloads through it).
        var (engine, conflictResolver, stateDb, apiClient, transfer, selectiveSync, syncIgnore) = CreateEngine(registration);

        var syncContext = new SyncContext
        {
            Id = registration.Id,
            ServerBaseUrl = registration.ServerBaseUrl,
            UserId = registration.UserId,
            LocalFolderPath = registration.LocalFolderPath,
            DisplayName = registration.DisplayName,
            StateDatabasePath = Path.Combine(registration.DataDirectory, "state.db"),
            AccountKey = registration.AccountKey,
            FullScanInterval = registration.FullScanInterval,
            UploadLimitKbps = registration.UploadLimitKbps,
            DownloadLimitKbps = registration.DownloadLimitKbps,
            ServerFolderId = registration.ServerFolderId,
            ServerFolderDisplayPath = registration.ServerFolderDisplayPath,
            TransferClient = transfer,
        };

        var stateDatabasePath = Path.Combine(registration.DataDirectory, "state.db");

        // Keep this context from syncing remote subtrees owned by sibling scoped contexts.
        engine.ExcludedServerFolderIds = ComputeExcludedFolderIds(registration);

        // Ensure the per-context state DB schema is current BEFORE loading selective-sync
        // rules. On a brand-new DB, EnsureCreatedAsync creates every table; on an existing
        // DB it is a no-op and RunSchemaEvolutionAsync must run explicitly to add newer
        // tables (e.g. SyncFolderRules). SyncEngine.StartAsync runs this again later, which
        // is idempotent.
        await stateDb.InitializeAsync(stateDatabasePath, cancellationToken);

        // A Files On Demand → Download All switch leaves virtual-mode records (files hydrated on
        // demand, folders created in the mount) without a file on disk. Reset the context for a
        // full physical resync before the engine's first pass — otherwise the physical scan reads
        // those records as local deletions and deletes the folders on the server.
        if (!engine.VirtualFileMode)
        {
            var resyncMarker = Path.Combine(registration.DataDirectory, PhysicalResyncMarkerFileName);
            if (File.Exists(resyncMarker))
            {
                await stateDb.ResetForPhysicalResyncAsync(stateDatabasePath, cancellationToken);
                try
                { File.Delete(resyncMarker); }
                catch (IOException ex)
                {
                    _logger.LogWarning(ex, "Could not delete the physical-resync marker {Path}.", resyncMarker);
                }

                _logger.LogInformation(
                    "Reset context {ContextId} for a full physical resync after switching to Download All.",
                    registration.Id);
            }
        }

        await selectiveSync.LoadAsync(stateDb, stateDatabasePath, registration.Id, cancellationToken);

        // One-time migration from the legacy per-folder .selective-sync.json file (if present).
        await MigrateLegacySelectiveSyncAsync(registration, stateDb, stateDatabasePath, selectiveSync, cancellationToken);

        // Forward conflict events with the context ID
        conflictResolver.ConflictDetected += (_, args) =>
            ConflictDetected?.Invoke(this, new SyncConflictDetectedEventArgs
            {
                ContextId = registration.Id,
                OriginalPath = args.OriginalPath,
                ConflictCopyPath = args.ConflictCopyPath,
            });

        conflictResolver.AutoResolved += (_, args) =>
            ConflictAutoResolved?.Invoke(this, new SyncConflictAutoResolvedEventArgs
            {
                ContextId = registration.Id,
                LocalPath = args.LocalPath,
                Strategy = args.Strategy,
                Resolution = args.Resolution,
            });

        // Forward per-file transfer progress with throttling (max 2 events/sec per file).
        // Key: "{contextId}:{fileName}:{direction}"
        var progressThrottle = new System.Collections.Concurrent.ConcurrentDictionary<string, DateTime>();
        engine.FileTransferProgress += (_, args) =>
        {
            var throttleKey = $"{registration.Id}:{args.FileName}:{args.Direction}";
            var now = DateTime.UtcNow;
            // Allow event if last event for this file was >500ms ago (or never sent).
            if (progressThrottle.TryGetValue(throttleKey, out var lastSent)
                && (now - lastSent).TotalMilliseconds < 500)
                return;
            progressThrottle[throttleKey] = now;

            TransferProgress?.Invoke(this, new ContextTransferProgressEventArgs
            {
                ContextId = registration.Id,
                FileName = args.FileName,
                Direction = args.Direction,
                BytesTransferred = args.Progress.BytesTransferred,
                TotalBytes = args.Progress.TotalBytes,
                ChunksTransferred = args.Progress.ChunksTransferred,
                TotalChunks = args.Progress.TotalChunks,
                PercentComplete = args.Progress.PercentComplete,
            });
        };

        engine.FileTransferComplete += (_, args) =>
        {
            // Remove throttle entry for the completed file.
            progressThrottle.TryRemove($"{registration.Id}:{args.FileName}:{args.Direction}", out DateTime _);
            TransferComplete?.Invoke(this, new ContextTransferCompleteEventArgs
            {
                ContextId = registration.Id,
                FileName = args.FileName,
                Direction = args.Direction,
                TotalBytes = args.TotalBytes,
            });
        };

        // Forward status changes as service-level events
        engine.StatusChanged += (_, args) => OnEngineStatusChanged(registration.Id, args.Status);

        // Forward folder size-limit prompts with the context ID.
        engine.SizeLimitDecisionRequested += (_, args) =>
            SizeLimitDecisionRequested?.Invoke(this, new SizeLimitDecisionRequestedEventArgs
            {
                ContextId = registration.Id,
                RelativePath = args.RelativePath,
                SizeBytes = args.SizeBytes,
                LimitBytes = args.LimitBytes,
            });

        // Load the access token before the virtual provider connects. A virtual sync root can
        // receive FETCH_DATA callbacks as soon as it is connected (e.g. the engine reading
        // .syncignore during StartAsync), and those hydration downloads need the authenticated
        // API client — otherwise they fail with HTTP 401.
        await EnsureAccessTokenAsync(
            new RunningContext
            {
                Registration = registration,
                SyncContext = syncContext,
                ApiClient = apiClient,
                SelectiveSync = selectiveSync,
            },
            cancellationToken);

        // Virtual (files-on-demand) contexts need their own provider (FUSE mount / Cloud Filter
        // sync root) initialised before the engine starts so the first sync pass is metadata-only.
        IVirtualFileProvider? vfsProvider = null;
        if (engine.VirtualFileMode && _vfsProviderFactory is not null)
        {
            vfsProvider = _vfsProviderFactory.Create();
            try
            {
                await vfsProvider.InitializeAsync(syncContext, cancellationToken);
            }
            catch
            {
                await DisposeProviderAsync(vfsProvider, registration.Id);
                throw;
            }
        }

        // Hand the provider to the engine so remote files discovered while it runs can be
        // materialised as placeholders without waiting for the next restart.
        if (engine is SyncEngine syncEngine)
            syncEngine.VirtualFileProvider = vfsProvider;

        try
        {
            await engine.StartAsync(syncContext, cancellationToken);
        }
        catch
        {
            if (vfsProvider is not null)
                await DisposeProviderAsync(vfsProvider, registration.Id);
            throw;
        }

        var runningContext = new RunningContext
        {
            Registration = registration,
            SyncContext = syncContext,
            Engine = engine,
            StateDb = stateDb,
            ApiClient = apiClient,
            Transfer = transfer,
            SelectiveSync = selectiveSync,
            VfsProvider = vfsProvider,
        };

        _contexts[registration.Id] = runningContext;

        // Virtual (files-on-demand) contexts: materialise the server tree as platform
        // placeholders (Windows Cloud Filter) once the engine has started. FUSE mounts
        // synthesise their view from the state DB and treat this as a no-op.
        // Runs outside the manager lock: the tree fetch and token refresh can take long on a slow
        // or unreachable server, and the lock also guards GetContextsAsync and StopAllAsync — a
        // caller holding it would block shutdown.
        if (vfsProvider is not null)
        {
            var excludedFolderIds = engine.ExcludedServerFolderIds;
            _ = Task.Run(() => MaterializePlaceholdersAsync(
                runningContext, vfsProvider, selectiveSync, syncIgnore, excludedFolderIds, cancellationToken));
        }

        _logger.LogDebug("Started sync engine for context {ContextId}.", registration.Id);
    }

    /// <summary>
    /// Creates the platform placeholders for everything the context syncs. Best-effort: a failure
    /// only delays placeholders until the next sync pass.
    /// </summary>
    private async Task MaterializePlaceholdersAsync(
        RunningContext runningContext,
        IVirtualFileProvider vfsProvider,
        SelectiveSyncConfig selectiveSync,
        ISyncIgnoreParser syncIgnore,
        IReadOnlyList<Guid> excludedFolderIds,
        CancellationToken cancellationToken)
    {
        var registration = runningContext.Registration;
        var syncContext = runningContext.SyncContext;

        try
        {
            await EnsureAccessTokenAsync(runningContext, cancellationToken);

            // Fetch the subtree this context actually syncs. A scoped context (added via
            // "Add Folder") must only materialise its own server folder — passing null
            // returned the whole account tree and dumped every folder into its local root.
            var apiClient = runningContext.ApiClient;
            if (apiClient is null)
                return;

            var tree = await apiClient.GetFolderTreeAsync(syncContext.ServerFolderId, cancellationToken);
            if (tree is null)
                return;

            // Only materialise placeholders for the part of the tree this context syncs.
            var filteredTree = PruneExcludedNodes(
                tree,
                string.Empty,
                relativePath => selectiveSync.IsIncluded(registration.Id, relativePath)
                                && !syncIgnore.IsIgnored(relativePath),
                excludedFolderIds);

            await vfsProvider.CreatePlaceholdersAsync(filteredTree, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            // Shutdown — placeholders are created on the next start.
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                ex, "Failed to create virtual file placeholders for context {ContextId}.", registration.Id);
        }
    }

    /// <summary>Best-effort shutdown + dispose of a per-context VFS provider.</summary>
    private async Task ShutdownProviderAsync(IVirtualFileProvider? provider, Guid contextId)
    {
        if (provider is null)
            return;

        try
        {
            await provider.ShutdownAsync();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Error shutting down VFS provider for context {ContextId}.", contextId);
        }

        await DisposeProviderAsync(provider, contextId);
    }

    private async Task DisposeProviderAsync(IVirtualFileProvider? provider, Guid contextId)
    {
        if (provider is null)
            return;

        try
        {
            await provider.DisposeAsync();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Error disposing VFS provider for context {ContextId}.", contextId);
        }
    }

    /// <summary>
    /// Registers a context as offline (no running engine) so it still appears in
    /// <see cref="GetContextsAsync"/> and the tray can show it with an error/offline state.
    /// </summary>
    /// <param name="registration">The persisted context registration.</param>
    /// <param name="failureReason">Optional human-readable reason the engine could not start.</param>
    private void RegisterOfflineContext(SyncContextRegistration registration, string? failureReason = null)
    {
        var syncContext = new SyncContext
        {
            Id = registration.Id,
            ServerBaseUrl = registration.ServerBaseUrl,
            UserId = registration.UserId,
            LocalFolderPath = registration.LocalFolderPath,
            DisplayName = registration.DisplayName,
            StateDatabasePath = Path.Combine(registration.DataDirectory, "state.db"),
            AccountKey = registration.AccountKey,
            FullScanInterval = registration.FullScanInterval,
        };

        _contexts[registration.Id] = new RunningContext
        {
            Registration = registration,
            SyncContext = syncContext,
            Engine = null,
            StateDb = null,
            ApiClient = null,
            SelectiveSync = new SelectiveSyncConfig(),
            OfflineReason = failureReason,
        };

        _logger.LogWarning("Registered context {ContextId} as offline. Reason: {Reason}",
            registration.Id, failureReason);
    }

    /// <summary>
    /// Computes the server folder NodeIds this context must NOT sync — the remote subtrees
    /// owned by sibling scoped contexts of the same account. Prevents a whole-account context
    /// from syncing folders that a dedicated scoped context manages (e.g. an added Pictures
    /// folder), which would otherwise cause the two contexts to fight over the same remote folder.
    /// </summary>
    private IReadOnlyList<Guid> ComputeExcludedFolderIds(SyncContextRegistration registration)
    {
        return _contexts.Values
            .Where(c => c.Registration.Id != registration.Id
                && c.Registration.ServerFolderId.HasValue
                && string.Equals(c.Registration.AccountKey, registration.AccountKey, StringComparison.OrdinalIgnoreCase))
            .Select(c => c.Registration.ServerFolderId!.Value)
            .ToList();
    }

    /// <summary>
    /// Pushes the current scoped-folder exclusions onto every running engine. Call while holding
    /// <see cref="_lock"/> (or during single-threaded startup) so sibling engines pick up (or drop)
    /// exclusions after contexts are added, removed, or re-authenticated.
    /// </summary>
    private void ApplyScopedFolderExclusions()
    {
        foreach (var running in _contexts.Values)
        {
            if (running.Engine is not null)
                running.Engine.ExcludedServerFolderIds = ComputeExcludedFolderIds(running.Registration);
        }
    }

    private (ISyncEngine engine, ConflictResolver conflictResolver, LocalStateDb stateDb, IDotNetCloudApiClient apiClient, IChunkedTransferClient transfer, SelectiveSyncConfig selectiveSync, ISyncIgnoreParser syncIgnore) CreateEngine(
        SyncContextRegistration registration)
    {
        var tokenStore = CreateTokenStore(registration.DataDirectory);

        // Resolve or generate a stable device ID for this installation.
        var deviceIdProvider = new DeviceIdProvider(_loggerFactory.CreateLogger<DeviceIdProvider>());
        var deviceId = deviceIdProvider.GetOrCreateDeviceId(_dataRoot);

        // Each context gets its own API client configured with the correct base URL.
        // When bandwidth limits are set, build a custom pipeline with ThrottledHttpHandler.
        var uploadBytes = (long)(registration.UploadLimitKbps * 1024);
        var downloadBytes = (long)(registration.DownloadLimitKbps * 1024);

        HttpClient httpClient;
        if (uploadBytes > 0 || downloadBytes > 0)
        {
            var throttledHandler = new ThrottledHttpHandler(uploadBytes, downloadBytes)
            {
                InnerHandler = new DeviceIdentityHandler(
                    deviceId,
                    _loggerFactory.CreateLogger<DeviceIdentityHandler>())
                {
                    InnerHandler = new CorrelationIdHandler(
                        _loggerFactory.CreateLogger<CorrelationIdHandler>())
                    {
                        InnerHandler = OAuthHttpClientHandlerFactory.CreateHandler()
                    }
                }
            };
            httpClient = new HttpClient(new TimeoutHandler(TimeSpan.FromSeconds(60))
            {
                InnerHandler = throttledHandler
            })
            {
                BaseAddress = new Uri(registration.ServerBaseUrl.TrimEnd('/') + '/')
            };
        }
        else
        {
            httpClient = _httpClientFactory.CreateClient("DotNetCloudSync");
            httpClient.BaseAddress = new Uri(registration.ServerBaseUrl.TrimEnd('/') + '/');
        }

        var apiClient = new DotNetCloudApiClient(
            httpClient,
            _loggerFactory.CreateLogger<DotNetCloudApiClient>());

        var stateDb = new LocalStateDb(
            _loggerFactory.CreateLogger<LocalStateDb>());

        var conflictResolver = new ConflictResolver(
            stateDb,
            _loggerFactory.CreateLogger<ConflictResolver>());

        // Issue #55: load conflict resolution settings from sync-settings.json.
        conflictResolver.Settings = LoadConflictResolutionSettings();

        var transfer = new ChunkedTransferClient(
            apiClient,
            stateDb,
            _loggerFactory.CreateLogger<ChunkedTransferClient>())
        {
            // Enable gRPC client-streaming upload. Falls back to HTTP on RpcException.
            EnableGrpcStreaming = true,
        };

        var selectiveSync = new SelectiveSyncConfig();

        var syncIgnore = new SyncIgnoreParser();

        // Use VssLockedFileReader on Windows (SYSTEM privilege required for VSS).
        // Use NoOpLockedFileReader on Linux/macOS (advisory locks rarely block reads there).
        ILockedFileReader lockedFileReader = OperatingSystem.IsWindows()
            ? new VssLockedFileReader(_loggerFactory.CreateLogger<VssLockedFileReader>())
            : new NoOpLockedFileReader();

        // Create a dedicated HttpClient for the SSE stream listener (long-lived connection).
        var sseHttpClient = new HttpClient(OAuthHttpClientHandlerFactory.CreateHandler())
        {
            BaseAddress = httpClient.BaseAddress,
            Timeout = Timeout.InfiniteTimeSpan
        };
        var streamListener = new SyncStreamListener(
            sseHttpClient,
            _loggerFactory.CreateLogger<SyncStreamListener>());

        var engine = new SyncEngine(
            apiClient,
            tokenStore,
            transfer,
            conflictResolver,
            stateDb,
            selectiveSync,
            syncIgnore,
            lockedFileReader,
            _loggerFactory.CreateLogger<SyncEngine>(),
            streamListener)
        {
            DeviceId = deviceId,
            InitialSyncOnStartup = true,
            VirtualFileMode = _virtualFileSettings?.StorageMode == VirtualFileStorageMode.FilesOnDemand,
        };

        return (engine, conflictResolver, stateDb, apiClient, transfer, selectiveSync, syncIgnore);
    }

    /// <summary>
    /// Returns a copy of <paramref name="node"/> with subtrees removed that are excluded from
    /// this context (selective-sync rules, .syncignore, or folders owned by sibling contexts).
    /// </summary>
    private static SyncTreeNodeResponse PruneExcludedNodes(
        SyncTreeNodeResponse node,
        string relativePath,
        Func<string, bool> isIncluded,
        IReadOnlyList<Guid> excludedServerFolderIds)
    {
        var children = new List<SyncTreeNodeResponse>(node.Children.Count);
        foreach (var child in node.Children)
        {
            var childPath = string.IsNullOrEmpty(relativePath) ? child.Name : $"{relativePath}/{child.Name}";

            if (excludedServerFolderIds.Contains(child.NodeId))
                continue;

            if (!isIncluded(childPath))
                continue;

            children.Add(PruneExcludedNodes(child, childPath, isIncluded, excludedServerFolderIds));
        }

        return node with { Children = children };
    }

    private async Task MigrateLegacySelectiveSyncAsync(
        SyncContextRegistration registration,
        LocalStateDb stateDb,
        string stateDatabasePath,
        ISelectiveSyncConfig selectiveSync,
        CancellationToken cancellationToken)
    {
        var legacyConfigPath = Path.Combine(registration.LocalFolderPath, ".selective-sync.json");
        if (!File.Exists(legacyConfigPath))
            return;

        try
        {
            var legacyRules = await ReadLegacySelectiveSyncJsonAsync(legacyConfigPath, cancellationToken);
            foreach (var rule in legacyRules)
            {
                if (rule.IsInclude)
                    selectiveSync.Include(registration.Id, rule.FolderPath);
                else
                    selectiveSync.Exclude(registration.Id, rule.FolderPath);
            }

            await selectiveSync.SaveAsync(stateDb, stateDatabasePath, registration.Id, cancellationToken);
            File.Delete(legacyConfigPath);
            _logger.LogInformation("Migrated legacy selective-sync config for context {ContextId}.", registration.Id);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to migrate legacy selective-sync config for context {ContextId}.", registration.Id);
        }
    }

    private static async Task<List<SelectiveSyncRule>> ReadLegacySelectiveSyncJsonAsync(string filePath, CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var loaded = await JsonSerializer.DeserializeAsync<Dictionary<string, List<SelectiveSyncRule>>>(stream, cancellationToken: cancellationToken);
        if (loaded is null)
            return [];

        return loaded.Values.SelectMany(v => v).ToList();
    }

    /// <summary>
    /// Ensures the API client for <paramref name="running"/> has a valid access token loaded.
    /// Called before out-of-band API calls (e.g. folder tree) that happen outside the sync loop.
    /// </summary>
    private async Task EnsureAccessTokenAsync(RunningContext running, CancellationToken cancellationToken)
    {
        if (running.ApiClient is null)
            return;
        if (running.ApiClient.AccessToken is not null)
            return;

        var tokenStore = CreateTokenStore(running.Registration.DataDirectory);
        var tokens = await tokenStore.LoadAsync(running.Registration.AccountKey, cancellationToken);
        if (tokens is null)
        {
            _logger.LogWarning("No tokens found for context {ContextId} when loading for API call.",
                running.Registration.Id);
            return;
        }

        // If expired and refreshable, try to refresh.
        if (tokens.IsExpired && tokens.CanRefresh)
        {
            try
            {
                var refreshed = await running.ApiClient.RefreshTokenAsync(
                    tokens.RefreshToken!, OAuthConstants.ClientId, cancellationToken);
                tokens = new TokenInfo
                {
                    AccessToken = refreshed.AccessToken,
                    RefreshToken = refreshed.RefreshToken ?? tokens.RefreshToken,
                    ExpiresAt = DateTimeOffset.UtcNow.AddSeconds(refreshed.ExpiresIn),
                };
                await tokenStore.SaveAsync(running.Registration.AccountKey, tokens, cancellationToken);
                _logger.LogInformation("Refreshed expired token for context {ContextId}.", running.Registration.Id);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to refresh token for context {ContextId}. Using existing token.",
                    running.Registration.Id);
            }
        }

        running.ApiClient.AccessToken = tokens.AccessToken;
    }

    private EncryptedFileTokenStore CreateTokenStore(string dataDirectory) =>
        new(dataDirectory, _loggerFactory.CreateLogger<EncryptedFileTokenStore>());

    private void OnEngineStatusChanged(Guid contextId, SyncStatus status)
    {
        if (status.State == SyncState.Idle)
        {
            SyncComplete?.Invoke(this, new SyncCompleteEventArgs
            {
                ContextId = contextId,
                Status = status,
            });
        }
        else
        {
            SyncProgress?.Invoke(this, new SyncProgressEventArgs
            {
                ContextId = contextId,
                Status = status,
            });
        }

        if (status.State == SyncState.Error && status.LastError is not null)
        {
            SyncError?.Invoke(this, new SyncErrorEventArgs
            {
                ContextId = contextId,
                ErrorMessage = status.LastError,
            });
        }
    }

    private async Task TryRegisterSyncFolderOnServerAsync(RunningContext running, CancellationToken cancellationToken)
    {
        if (running.ApiClient is null || !running.Registration.ServerFolderId.HasValue)
            return;

        try
        {
            await EnsureAccessTokenAsync(running, cancellationToken);
            await running.ApiClient.RegisterSyncFolderAsync(running.Registration.ServerFolderId.Value, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to register sync folder on server for context {ContextId}.", running.Registration.Id);
        }
    }

    private async Task TryUnregisterSyncFolderOnServerAsync(IDotNetCloudApiClient? apiClient, Guid? serverFolderId, CancellationToken cancellationToken)
    {
        if (apiClient is null || !serverFolderId.HasValue)
            return;

        try
        {
            await apiClient.DeleteSyncFolderAsync(serverFolderId.Value, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to unregister sync folder on server.");
        }
    }

    private async Task TryReconcileServerRegistrationAsync(RunningContext running, CancellationToken cancellationToken)
    {
        if (running.ApiClient is null || !running.Registration.ServerFolderId.HasValue)
            return;

        try
        {
            await EnsureAccessTokenAsync(running, cancellationToken);
            var serverRegistrations = await running.ApiClient.ListSyncFoldersAsync(cancellationToken);
            if (serverRegistrations.All(r => r.RemoteFolderNodeId != running.Registration.ServerFolderId.Value))
            {
                await running.ApiClient.RegisterSyncFolderAsync(running.Registration.ServerFolderId.Value, cancellationToken);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to reconcile sync folder registration for context {ContextId}.", running.Registration.Id);
        }
    }

    private async Task<RunningContext?> GetRunningContextAsync(Guid contextId)
    {
        await _lock.WaitAsync();
        try
        {
            _contexts.TryGetValue(contextId, out var running);
            if (running is null)
                _logger.LogWarning("Context {ContextId} not found.", contextId);
            return running;
        }
        finally
        {
            _lock.Release();
        }
    }

    private async Task<List<SyncContextRegistration>> LoadRegistrationsAsync(
        CancellationToken cancellationToken)
    {
        if (!File.Exists(_registryPath))
            return [];

        try
        {
            await using var stream = File.OpenRead(_registryPath);
            var result = await JsonSerializer.DeserializeAsync<List<SyncContextRegistration>>(
                stream, JsonOptions, cancellationToken);
            return result ?? [];
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to load context registry from {Path}.", _registryPath);
            return [];
        }
    }

    // Caller must hold _lock (or be at startup before IPC server starts).
    private async Task SaveRegistrationsAsync(CancellationToken cancellationToken)
    {
        var registrations = _contexts.Values.Select(c => c.Registration).ToList();
        await using var stream = File.Create(_registryPath);
        await JsonSerializer.SerializeAsync(stream, registrations, JsonOptions, cancellationToken);
    }

    private static string BuildAccountKey(string serverBaseUrl, Guid userId) =>
        $"{serverBaseUrl.TrimEnd('/')}:{userId}";

    /// <summary>Returns the platform-appropriate root directory for service data.</summary>
    internal static string GetSystemDataRoot()
    {
        var configuredPath = Environment.GetEnvironmentVariable(DataRootEnvVar);
        if (!string.IsNullOrWhiteSpace(configuredPath))
        {
            return configuredPath;
        }

        var userRoot = GetUserLocalDataRoot();

        if (OperatingSystem.IsWindows())
        {
            // MSIX-packaged processes run in a sandbox that cannot rely on write access
            // to ProgramData, so always use the per-user location for them.
            if (AppContext.BaseDirectory.Contains(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase))
            {
                return userRoot;
            }

            // Prefer the machine-wide location, but only when the current user can write it —
            // including the state files that already exist there. See ResolveDataRoot.
            return ResolveDataRoot(GetMachineDataRoot(), userRoot);
        }

        // Prefer the system-wide location when writable (service/root context).
        return ResolveDataRoot("/var/lib/dotnetcloud/sync", userRoot);
    }

    /// <summary>
    /// Chooses between the machine-wide state root (<paramref name="preferredRoot"/>) and the
    /// per-user root (<paramref name="userRoot"/>).
    /// </summary>
    /// <remarks>
    /// The machine-wide root is only usable when the current user can write it, including state
    /// files that already exist there. Files created by an elevated run (for example the updater
    /// relaunching SyncTray as Administrator) are owned by Administrators, so SQLite opens the
    /// state database read-only and every write fails with SQLITE_READONLY ("attempt to write a
    /// readonly database"). In that case the existing state is copied to the per-user root —
    /// which the current user owns — so accounts, tokens and sync state survive without a full
    /// resync. A per-user root that already holds state always wins, so a stale machine-wide copy
    /// cannot take over again if its ACLs are repaired later.
    /// </remarks>
    /// <param name="preferredRoot">Machine-wide root (ProgramData on Windows).</param>
    /// <param name="userRoot">Per-user root (%LOCALAPPDATA% on Windows).</param>
    /// <returns>The root the current user can write.</returns>
    internal static string ResolveDataRoot(string preferredRoot, string userRoot)
    {
        if (HasStateData(userRoot))
        {
            return userRoot;
        }

        if (CanUseDirectory(preferredRoot))
        {
            return preferredRoot;
        }

        // The machine-wide root holds state this user cannot overwrite. Copy it to the per-user
        // root so the current user owns it and the account keeps working without a resync.
        if (HasStateData(preferredRoot) && TryCopyStateData(preferredRoot, userRoot))
        {
            return userRoot;
        }

        // Fallback for non-root developer/runtime sessions.
        return userRoot;
    }

    private static bool HasStateData(string root) =>
        File.Exists(Path.Combine(root, "contexts.json"));

    /// <summary>
    /// Copies the state files (context registry, tokens, per-context state databases and
    /// settings) from the machine-wide root to the per-user root.
    /// </summary>
    /// <returns><see langword="true"/> when the target ends up with a usable registry.</returns>
    private static bool TryCopyStateData(string sourceRoot, string targetRoot)
    {
        try
        {
            Directory.CreateDirectory(targetRoot);

            foreach (var sourceFile in Directory.EnumerateFiles(sourceRoot, "*", SearchOption.AllDirectories))
            {
                // SQLite rebuilds its shared-memory index on open; copying a stale one can
                // bring back pages the database no longer has.
                if (sourceFile.EndsWith("-shm", StringComparison.OrdinalIgnoreCase))
                    continue;

                var relativePath = Path.GetRelativePath(sourceRoot, sourceFile);
                var targetFile = Path.Combine(targetRoot, relativePath);
                Directory.CreateDirectory(Path.GetDirectoryName(targetFile)!);
                File.Copy(sourceFile, targetFile, overwrite: true);
            }

            return HasStateData(targetRoot);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static string GetMachineDataRoot() =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "DotNetCloud",
            "Sync");

    private static string GetUserLocalDataRoot() =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "DotNetCloud",
            "Sync");

    /// <summary>
    /// Verifies the current user can write under <paramref name="path"/>: every existing state
    /// file must be openable for writing, and every directory must accept a new probe file that
    /// can be written, overwritten and deleted. Existing-file and overwrite checks matter — a
    /// folder can allow creating new files while refusing to replace files owned by another
    /// user (e.g. written by an elevated run).
    /// </summary>
    private static bool CanUseDirectory(string path)
    {
        try
        {
            Directory.CreateDirectory(path);

            // Files created by an elevated run are owned by Administrators: readable, but not
            // writable by the current user. SQLite would open the state database read-only and
            // fail every write with SQLITE_READONLY, so treat that root as unusable.
            foreach (var existingFile in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
            {
                using var stream = new FileStream(
                    existingFile,
                    FileMode.Open,
                    FileAccess.ReadWrite,
                    FileShare.ReadWrite | FileShare.Delete);
            }

            foreach (var directory in Directory.EnumerateDirectories(path, "*", SearchOption.AllDirectories).Prepend(path))
            {
                var probePath = Path.Combine(directory, $".write-test-{Guid.CreateVersion7():N}");
                using (var stream = File.Create(probePath))
                {
                    stream.WriteByte(0x1);
                }

                // Re-open and overwrite to mirror how token/state files are updated in place.
                using (var stream = File.Create(probePath))
                {
                    stream.WriteByte(0x2);
                }

                File.Delete(probePath);
            }

            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Flattens a start-up failure into a single, human-readable line for the UI.</summary>
    private static string FormatStartFailure(Exception ex) => SyncExceptionFormatter.Describe(ex);

    /// <summary>
    /// Persists bandwidth limits to <c>sync-settings.json</c> so they survive service restarts.
    /// </summary>
    private async Task PersistBandwidthSettingsAsync(
        decimal uploadLimitKbps, decimal downloadLimitKbps,
        CancellationToken cancellationToken)
    {
        var settingsPath = FindOrCreateSyncSettingsPath();
        try
        {
            Dictionary<string, object> root;
            if (File.Exists(settingsPath))
            {
                await using var readStream = File.OpenRead(settingsPath);
                root = await JsonSerializer.DeserializeAsync<Dictionary<string, object>>(
                    readStream, JsonOptions, cancellationToken) ?? [];
            }
            else
            {
                root = [];
            }

            root["bandwidth"] = new Dictionary<string, decimal>
            {
                ["uploadLimitKbps"] = uploadLimitKbps,
                ["downloadLimitKbps"] = downloadLimitKbps,
            };

            await using var writeStream = File.Create(settingsPath);
            await JsonSerializer.SerializeAsync(writeStream, root, JsonOptions, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to persist bandwidth settings to {Path}.", settingsPath);
        }
    }

    /// <summary>
    /// Loads bandwidth limits from <c>sync-settings.json</c>.
    /// Returns (0, 0) if the file or section is not found.
    /// </summary>
    internal static (decimal uploadKbps, decimal downloadKbps) LoadBandwidthSettings()
    {
        var candidates = new[]
        {
            Path.Combine(AppContext.BaseDirectory, "sync-settings.json"),
            Path.Combine(GetSystemDataRoot(), "sync-settings.json"),
            Path.Combine(Directory.GetCurrentDirectory(), "sync-settings.json"),
        };

        var settingsPath = candidates.FirstOrDefault(File.Exists);
        if (settingsPath is null)
            return (0, 0);

        try
        {
            using var stream = File.OpenRead(settingsPath);
            using var doc = System.Text.Json.JsonDocument.Parse(stream);

            if (!doc.RootElement.TryGetProperty("bandwidth", out var bw))
                return (0, 0);

            var upload = bw.TryGetProperty("uploadLimitKbps", out var u) && u.TryGetDecimal(out var uv)
                ? uv : 0;
            var download = bw.TryGetProperty("downloadLimitKbps", out var d) && d.TryGetDecimal(out var dv)
                ? dv : 0;

            return (upload, download);
        }
        catch
        {
            return (0, 0);
        }
    }

    /// <summary>
    /// Loads conflict resolution settings from <c>sync-settings.json</c>.
    /// Returns defaults if the file or section is not found.
    /// </summary>
    internal static ConflictResolutionSettings LoadConflictResolutionSettings()
    {
        var candidates = new[]
        {
            Path.Combine(AppContext.BaseDirectory, "sync-settings.json"),
            Path.Combine(GetSystemDataRoot(), "sync-settings.json"),
            Path.Combine(Directory.GetCurrentDirectory(), "sync-settings.json"),
        };

        var settingsPath = candidates.FirstOrDefault(File.Exists);
        if (settingsPath is null)
            return new ConflictResolutionSettings();

        try
        {
            using var stream = File.OpenRead(settingsPath);
            using var doc = System.Text.Json.JsonDocument.Parse(stream);

            if (!doc.RootElement.TryGetProperty("conflictResolution", out var cr))
                return new ConflictResolutionSettings();

            var settings = new ConflictResolutionSettings();

            if (cr.TryGetProperty("autoResolveEnabled", out var are))
                settings.AutoResolveEnabled = are.GetBoolean();

            if (cr.TryGetProperty("newerWinsThresholdMinutes", out var nwt) && nwt.TryGetInt32(out var nwtVal))
                settings.NewerWinsThresholdMinutes = nwtVal;

            if (cr.TryGetProperty("enabledStrategies", out var es) && es.ValueKind == System.Text.Json.JsonValueKind.Array)
            {
                settings.EnabledStrategies = [];
                foreach (var item in es.EnumerateArray())
                {
                    var val = item.GetString();
                    if (val is not null)
                        settings.EnabledStrategies.Add(val);
                }
            }

            return settings;
        }
        catch
        {
            return new ConflictResolutionSettings();
        }
    }

    /// <summary>
    /// Persists conflict resolution settings to <c>sync-settings.json</c>.
    /// </summary>
    public async Task PersistConflictResolutionSettingsAsync(
        ConflictResolutionSettings settings,
        CancellationToken cancellationToken)
    {
        var settingsPath = FindOrCreateSyncSettingsPath();
        try
        {
            Dictionary<string, object> root;
            if (File.Exists(settingsPath))
            {
                await using var readStream = File.OpenRead(settingsPath);
                root = await JsonSerializer.DeserializeAsync<Dictionary<string, object>>(
                    readStream, JsonOptions, cancellationToken) ?? [];
            }
            else
            {
                root = [];
            }

            root["conflictResolution"] = new Dictionary<string, object>
            {
                ["autoResolveEnabled"] = settings.AutoResolveEnabled,
                ["newerWinsThresholdMinutes"] = settings.NewerWinsThresholdMinutes,
                ["enabledStrategies"] = settings.EnabledStrategies,
            };

            await using var writeStream = File.Create(settingsPath);
            await JsonSerializer.SerializeAsync(writeStream, root, JsonOptions, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to persist conflict resolution settings to {Path}.", settingsPath);
        }
    }

    private string FindOrCreateSyncSettingsPath()
    {
        var candidates = new[]
        {
            Path.Combine(AppContext.BaseDirectory, "sync-settings.json"),
            Path.Combine(_dataRoot, "sync-settings.json"),
            Path.Combine(Directory.GetCurrentDirectory(), "sync-settings.json"),
        };

        return candidates.FirstOrDefault(File.Exists) ?? candidates[1];
    }

    private sealed class RunningContext
    {
        public required SyncContextRegistration Registration { get; init; }
        public required SyncContext SyncContext { get; init; }

        /// <summary>Null when the engine failed to start (context is offline).</summary>
        public ISyncEngine? Engine { get; init; }

        /// <summary>Null when the engine failed to start (context is offline).</summary>
        public LocalStateDb? StateDb { get; init; }

        /// <summary>Null when the engine failed to start (context is offline).</summary>
        public IDotNetCloudApiClient? ApiClient { get; init; }

        /// <summary>Per-context authenticated transfer client; null when offline.</summary>
        public IChunkedTransferClient? Transfer { get; init; }

        /// <summary>Selective sync rules used by the running engine and persisted config file.</summary>
        public required ISelectiveSyncConfig SelectiveSync { get; init; }

        /// <summary>Per-context virtual file provider (virtual mode only); null when offline or physical.</summary>
        public IVirtualFileProvider? VfsProvider { get; init; }

        /// <summary>True when the sync engine is running.</summary>
        public bool IsOnline => Engine is not null;

        /// <summary>
        /// Human-readable reason the engine failed to start (surfaced via
        /// <see cref="GetStatusAsync"/> when the context is offline). Null when online.
        /// </summary>
        public string? OfflineReason { get; init; }
    }
}
