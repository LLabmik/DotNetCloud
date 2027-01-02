using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using DotNetCloud.Core.Capabilities;
using DotNetCloud.Core.Data.Context;
using DotNetCloud.Core.Data.Entities.Modules;
using DotNetCloud.Core.Data.Services;
using DotNetCloud.Core.DTOs;
using DotNetCloud.Core.Grpc;
using DotNetCloud.Core.Grpc.Lifecycle;
using DotNetCloud.Core;
using DotNetCloud.Core.Modules;
using DotNetCloud.Core.Modules.Supervisor;
using DotNetCloud.Core.Server.Configuration;
using DotNetCloud.Core.Server.ModuleLoading;
using DotNetCloud.Core.Server.Sandbox;
using DotNetCloud.Core.Server.Services;
using DotNetCloud.Core.Services;
using Grpc.Core;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace DotNetCloud.Core.Server.Supervisor;

/// <summary>
/// Manages the lifecycle of module processes: spawning, health monitoring,
/// restart policies, resource limiting, and graceful shutdown.
/// Runs as a hosted background service.
/// </summary>
internal sealed class ProcessSupervisor : BackgroundService, IProcessSupervisor
{
    private readonly ILogger<ProcessSupervisor> _logger;
    private readonly ProcessSupervisorOptions _options;
    private readonly ModuleDiscoveryService _discoveryService;
    private readonly ModuleManifestLoader _manifestLoader;
    private readonly IModuleManifestRegistry _manifestRegistry;
    private readonly GrpcChannelManager _channelManager;
    private readonly ResourceLimiter _resourceLimiter;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ModuleSchemaService _moduleSchemaService;
    private readonly ModuleCredentialStore _credentials;
    private readonly ModuleAssertionKeyRing _assertions;
    private readonly IModuleDataStoreProvisioningService _dataStoreProvisioning;
    private readonly CoreDatabaseOptions _database;
    private readonly Quotas.ModuleQuotaResolver _quotas;
    private readonly ModuleEndpointAllocator _endpoints;
    private readonly ModuleOutputTail _outputTail;
    private readonly DatabaseConnectivityState? _dbState;
    private readonly IReadOnlySet<string>? _enabledModuleSelection;
    private readonly IAdminEmailDispatcher? _adminEmail;
    private readonly ConcurrentDictionary<string, ModuleProcessHandle> _modules = new();
    private readonly SemaphoreSlim _startStopLock = new(1, 1);

    // Start/stop must be serialised per module: the batch paths take _startStopLock, but a CLI
    // restart and the crash path can otherwise both pass the IsRunning check and spawn twice.
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _moduleGates =
        new(StringComparer.OrdinalIgnoreCase);

    // Restart attempts survive the handle they were recorded on. A fresh ModuleProcessHandle is
    // built on every start, so counting on the handle made MaxRestartAttempts unreachable and the
    // backoff exponent always zero.
    private readonly ConcurrentDictionary<string, int> _restartAttempts =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>When the current (or last) status reconcile pass started; used for diagnostics.</summary>
    private DateTime _lastStatusReconcileUtc = DateTime.MinValue;

    /// <summary>1 while a status reconcile pass is in flight; the re-entrancy guard.</summary>
    private int _statusReconcileRunning;

    /// <summary>
    /// How long to wait before restarting a supervisor loop that ended unexpectedly. Kept short and
    /// independent of <see cref="ProcessSupervisorOptions.HealthCheckInterval"/> so a faulted loop
    /// resumes promptly instead of staying dead until the next (possibly 30-minute) probe tick.
    /// </summary>
    private static readonly TimeSpan LoopRestartDelay = TimeSpan.FromSeconds(1);

    /// <summary>
    /// Module ids already reported as Enabled with no binaries on this host, so the reconcile loop
    /// says it once per module rather than once per pass. An entry is dropped when the binaries show up.
    /// </summary>
    private readonly ConcurrentDictionary<string, byte> _missingModuleDirectories =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Modules with a health probe in flight. A probe that enters a restart backoff can take minutes;
    /// the next tick must not queue another one behind it.
    /// </summary>
    private readonly ConcurrentDictionary<string, byte> _healthChecksInFlight =
        new(StringComparer.OrdinalIgnoreCase);

    public ProcessSupervisor(
        ILogger<ProcessSupervisor> logger,
        IOptions<ProcessSupervisorOptions> options,
        ModuleDiscoveryService discoveryService,
        ModuleManifestLoader manifestLoader,
        IModuleManifestRegistry manifestRegistry,
        GrpcChannelManager channelManager,
        ResourceLimiter resourceLimiter,
        IServiceScopeFactory scopeFactory,
        ModuleSchemaService moduleSchemaService,
        ModuleCredentialStore credentials,
        ModuleAssertionKeyRing assertions,
        IModuleDataStoreProvisioningService dataStoreProvisioning,
        CoreDatabaseOptions database,
        Quotas.ModuleQuotaResolver quotas,
        ModuleEndpointAllocator endpoints,
        ModuleOutputTail? outputTail = null,
        DatabaseConnectivityState? dbState = null,
        IConfiguration? configuration = null,
        IAdminEmailDispatcher? adminEmail = null)
    {
        _logger = logger;
        _options = options.Value;
        _discoveryService = discoveryService;
        _manifestLoader = manifestLoader;
        _manifestRegistry = manifestRegistry;
        _channelManager = channelManager;
        _resourceLimiter = resourceLimiter;
        // Optional so the existing tests that build a supervisor by hand keep working; the host
        // registers a singleton, so the development log endpoint sees the same ring.
        _outputTail = outputTail ?? new ModuleOutputTail();
        _scopeFactory = scopeFactory;
        _moduleSchemaService = moduleSchemaService;
        _credentials = credentials;
        _assertions = assertions;
        _dataStoreProvisioning = dataStoreProvisioning;
        _database = database;
        _quotas = quotas;
        _endpoints = endpoints;
        _dbState = dbState;
        // Optional so the existing tests that build a supervisor by hand keep working. The host
        // registers IConfiguration, so the setup wizard's enabledModules selection is available.
        _enabledModuleSelection = ModuleSelectionConfiguration.FromConfiguration(configuration);
        _adminEmail = adminEmail;
    }

    // ---- IProcessSupervisor ----

    /// <inheritdoc />
    public async Task StartAllModulesAsync(CancellationToken cancellationToken = default)
    {
        await _startStopLock.WaitAsync(cancellationToken);
        try
        {
            var discovered = _discoveryService.DiscoverModules();

            if (discovered.Count == 0)
            {
                _logger.LogInformation("No modules discovered. Supervisor idle.");
                return;
            }

            _logger.LogInformation("Starting {Count} discovered modules", discovered.Count);

            await SyncDiscoveredModulesToDatabaseAsync(discovered, cancellationToken);

            // A module the operator disabled (admin API or `dotnetcloud module stop`) must stay down
            // across restarts instead of silently coming back with the core.
            var disabled = await GetDisabledModuleIdsAsync(cancellationToken);
            if (disabled.Count > 0)
            {
                discovered = discovered
                    .Where(module => !disabled.Contains(module.ModuleId))
                    .ToList();
                _logger.LogInformation(
                    "Skipping {Count} disabled module(s) at startup: {Modules}",
                    disabled.Count, string.Join(", ", disabled));
            }

            // Ensure every module's database schema exists BEFORE its host process is spawned.
            // On a fresh database the InstalledModules table is empty when core startup runs, so
            // the normal pre-start schema pass (Program.InitializeDatabaseAsync) is a no-op, and
            // the lazy pass (ModuleUiRegistrationHostedService) skipped schema creation because the
            // supervisor had just synced the module records above. Module hosts would then query
            // tables that don't exist yet and crash with 42P01 until a container restart. Creating
            // schemas here, before any host starts, makes first boot deterministic and self-healing.
            await EnsureModuleSchemasAsync(discovered, cancellationToken);

            foreach (var module in discovered)
            {
                cancellationToken.ThrowIfCancellationRequested();

                try
                {
                    await StartModuleCoreAsync(module, cancellationToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogError(ex, "Failed to start module {ModuleId}", LogSanitizer.Sanitize(module.ModuleId));
                }
            }
        }
        finally
        {
            _startStopLock.Release();
        }
    }

    /// <inheritdoc />
    public async Task StopAllModulesAsync(CancellationToken cancellationToken = default)
    {
        await _startStopLock.WaitAsync(cancellationToken);
        try
        {
            var moduleIds = _modules.Keys.ToList();
            _logger.LogInformation("Stopping {Count} modules gracefully", moduleIds.Count);

            var stopTasks = moduleIds.Select(id => StopModuleCoreAsync(id, cancellationToken));
            await Task.WhenAll(stopTasks);

            _logger.LogInformation("All modules stopped");
        }
        finally
        {
            _startStopLock.Release();
        }
    }

    /// <inheritdoc />
    public async Task StartModuleAsync(string moduleId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(moduleId);

        var discovered = _discoveryService.DiscoverModule(moduleId);
        if (discovered is null)
        {
            _logger.LogWarning("Cannot start module {ModuleId}: not found on filesystem", SanitizeForLog(moduleId));
            return;
        }

        // The binaries are here, so stop treating the absence as current: the reconcile loop will
        // probe this module again from now on.
        _missingModuleDirectories.TryRemove(moduleId, out _);

        // An explicit operator start is a new beginning: a module that exhausted its restart budget
        // before the operator fixed it must not fail on its first crash again.
        _restartAttempts.TryRemove(moduleId, out _);

        await StartModuleCoreAsync(discovered, cancellationToken);
    }

    /// <inheritdoc />
    public async Task StopModuleAsync(string moduleId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(moduleId);
        await StopModuleCoreAsync(moduleId, cancellationToken);
    }

    /// <inheritdoc />
    public async Task RestartModuleAsync(string moduleId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(moduleId);

        _logger.LogInformation("Restarting module {ModuleId}", LogSanitizer.Sanitize(moduleId));
        _restartAttempts.TryRemove(moduleId, out _);
        await StopModuleCoreAsync(moduleId, cancellationToken);

        var discovered = _discoveryService.DiscoverModule(moduleId);
        if (discovered is not null)
        {
            _missingModuleDirectories.TryRemove(moduleId, out _);
            await StartModuleCoreAsync(discovered, cancellationToken);
        }
        else
        {
            // Discovery reports absence only at debug now, so a restart that cannot find the binaries
            // has to say so itself or it would look like a silent no-op.
            _logger.LogWarning(
                "Cannot restart module {ModuleId}: not found on filesystem", SanitizeForLog(moduleId));
        }
    }

    /// <inheritdoc />
    public ModuleProcessInfo? GetModuleInfo(string moduleId)
    {
        ArgumentNullException.ThrowIfNull(moduleId);
        return _modules.TryGetValue(moduleId, out var handle)
            ? handle.ToProcessInfo()
            : null;
    }

    /// <inheritdoc />
    public IReadOnlyCollection<ModuleProcessInfo> GetAllModuleInfo()
    {
        return _modules.Values.Select(h => h.ToProcessInfo()).ToList().AsReadOnly();
    }

    /// <inheritdoc />
    public bool IsModuleRunning(string moduleId)
    {
        ArgumentNullException.ThrowIfNull(moduleId);
        return _modules.TryGetValue(moduleId, out var handle) && handle.IsRunning;
    }

    // ---- BackgroundService ----

    /// <summary>
    /// Starts all discovered modules on application startup, then runs the health monitor and the
    /// status reconcile loops side by side.
    /// </summary>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Yield so the rest of the host can finish starting
        await Task.Yield();

        try
        {
            await StartAllModulesAsync(stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error during module startup");
        }

        // Two loops with unrelated cadences: probing every module and applying database-requested
        // lifecycle changes. Their lifetimes are deliberately independent: an earlier version let
        // the first loop to end cancel its sibling, so one transient database error inside a health
        // probe (for example the module-data-store lookup during a crash restart) stopped the health
        // monitor for the life of the process and every module stayed frozen in Degraded. Each loop
        // catches its own per-iteration failures, and the wrapper restarts a loop that still ends,
        // so BackgroundServiceExceptionBehavior.Ignore can never leave one dead.
        await Task.WhenAll(
            RunLoopWithRestartAsync("health monitor", RunHealthMonitorLoopAsync, stoppingToken),
            RunLoopWithRestartAsync("status reconcile", RunStatusReconcileLoopAsync, stoppingToken));
    }

    /// <summary>
    /// Runs a supervisor loop and restarts it if it ends for any reason other than host shutdown.
    /// </summary>
    /// <remarks>
    /// The loops already catch their own per-iteration failures. This wrapper is the last line of
    /// defence: a loop that faults or returns without the stopping token being cancelled is logged
    /// and restarted after <see cref="LoopRestartDelay"/>, so no single bad pass can silently
    /// disable health probing or database-driven lifecycle changes.
    /// </remarks>
    /// <param name="loopName">Diagnostic name used in log messages.</param>
    /// <param name="loop">The loop to run.</param>
    /// <param name="stoppingToken">The host shutdown token.</param>
    private async Task RunLoopWithRestartAsync(
        string loopName,
        Func<CancellationToken, Task> loop,
        CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await loop(stoppingToken);

                if (stoppingToken.IsCancellationRequested)
                {
                    return;
                }

                _logger.LogWarning(
                    "Supervisor {LoopName} loop ended unexpectedly; restarting it", loopName);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                _logger.LogError(
                    ex, "Supervisor {LoopName} loop failed; restarting it", loopName);
            }

            try
            {
                await Task.Delay(LoopRestartDelay, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    /// <summary>
    /// Gracefully stops all modules when the host shuts down.
    /// </summary>
    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        _logger.LogInformation("Process supervisor shutting down - stopping all modules");

        try
        {
            await StopAllModulesAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Error stopping modules during shutdown");
        }

        await base.StopAsync(cancellationToken);
    }

    // ---- Start / Stop Core ----

    private SemaphoreSlim GetModuleGate(string moduleId) =>
        _moduleGates.GetOrAdd(moduleId, static _ => new SemaphoreSlim(1, 1));

    private async Task StartModuleCoreAsync(DiscoveredModule discovered, CancellationToken cancellationToken)
    {
        var gate = GetModuleGate(discovered.ModuleId);
        await gate.WaitAsync(cancellationToken);
        try
        {
            await StartModuleCoreLockedAsync(discovered, cancellationToken);
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task StartModuleCoreLockedAsync(DiscoveredModule discovered, CancellationToken cancellationToken)
    {
        var moduleId = discovered.ModuleId;

        if (_modules.TryGetValue(moduleId, out var existing) && existing.IsRunning)
        {
            _logger.LogWarning("Module {ModuleId} is already running (PID {Pid})", SanitizeForLog(moduleId), existing.ProcessId);
            return;
        }

        _logger.LogInformation("Starting module {ModuleId} from {Path}", SanitizeForLog(moduleId), SanitizeForLog(discovered.ExecutablePath));

        var manifest = LoadManifest(discovered);

        if (ModuleCompatibility.TryGetIncompatibilityReason(manifest, out var incompatibilityReason))
        {
            // Refuse the start instead of launching a host that cannot work against this core.
            // The handle is recorded so the admin surface shows why the module is not running.
            _logger.LogError(
                "Module {ModuleId} v{Version} is incompatible with this core: {Reason}",
                SanitizeForLog(moduleId), SanitizeForLog(manifest.Version), incompatibilityReason);

            RecordRejectedStart(discovered, manifest, incompatibilityReason!);
            return;
        }

        // Resource quotas are resolved before anything is provisioned or spawned: the database
        // connection limit feeds principal creation, and memory/CPU/pids feed the cgroup/job.
        // The manifest only requests; policy and the admin override may lower it.
        var quota = await _quotas.ResolveAsync(moduleId, BuildQuotaRequest(manifest), cancellationToken);

        // A module suspended for exceeding a measured quota stays down until its usage drops or an
        // admin raises the quota; starting it would immediately re-exceed the limit.
        if (await GetSandboxStatusAsync(moduleId, cancellationToken) == ModuleSandboxStatus.QuotaExceeded)
        {
            const string overQuota = "Module data usage is over its quota; raise the quota or remove data before starting it.";
            _logger.LogWarning("Module {ModuleId} cannot start: {Reason}", SanitizeForLog(moduleId), overQuota);
            RecordRejectedStart(discovered, manifest, overQuota);
            return;
        }

        // Sandboxed modules own a scoped database principal. Provision it before the host starts so
        // the process never launches without the store it was promised.
        string? moduleConnectionString = null;
        string? sandboxSchema = null;
        var useLegacyLayout = !ModuleLaunchEnvironment.IsSandboxed(manifest);
        if (ModuleLaunchEnvironment.IsSandboxed(manifest))
        {
            if (manifest.EffectiveDataStoreMode == ModuleDataStoreMode.Isolated)
            {
                var provisioned = await _dataStoreProvisioning.EnsureProvisionedAsync(
                    moduleId, quota.ConnectionLimit, cancellationToken);

                if (!provisioned.Success)
                {
                    // Transitional override (§9.5): a bundled module whose store cannot be
                    // provisioned may keep the legacy config/data layout so the server still boots.
                    // Store-tier modules never qualify.
                    if (await TryEnterLegacyOverrideAsync(moduleId, provisioned.Error ?? "unknown error", cancellationToken))
                    {
                        useLegacyLayout = true;
                    }
                    else
                    {
                        _logger.LogError(
                            "Module {ModuleId} cannot start: {Reason}", SanitizeForLog(moduleId), provisioned.Error);
                        RecordRejectedStart(
                            discovered, manifest, $"Data-store provisioning failed: {provisioned.Error}");
                        await SetSandboxStatusAsync(moduleId, ModuleSandboxStatus.Error, cancellationToken);
                        return;
                    }
                }
                else
                {
                    moduleConnectionString = await _dataStoreProvisioning.GetConnectionStringAsync(
                        moduleId, cancellationToken);
                    sandboxSchema = provisioned.SchemaName;

                    if (string.IsNullOrEmpty(moduleConnectionString))
                    {
                        const string reason = "The module data store is provisioned but its connection string could not be read.";
                        _logger.LogError("Module {ModuleId} cannot start: {Reason}", SanitizeForLog(moduleId), reason);
                        RecordRejectedStart(discovered, manifest, reason);
                        await SetSandboxStatusAsync(moduleId, ModuleSandboxStatus.Error, cancellationToken);
                        return;
                    }
                }
            }

            if (!useLegacyLayout)
            {
                await SetSandboxStatusAsync(moduleId, ModuleSandboxStatus.Active, cancellationToken);
            }
        }

        var restartPolicy = ParseRestartPolicy(manifest.RestartPolicy);
        var memoryLimitMb = quota.MemoryLimitMb ?? 0;

        // Endpoint transport is decided once for the process (see ModuleTransportSelection) and
        // minted here: a per-module Unix socket / named pipe, or a loopback TCP port.
        var endpoint = _endpoints.Resolve(moduleId, GetActiveEndpoints(moduleId));
        if (!ModuleRuntimeArtifacts.Prepare(endpoint, runDirectory: null))
        {
            _logger.LogWarning(
                "Could not prepare the {Transport} endpoint for module {ModuleId}; the module may fail to bind",
                endpoint.Transport, SanitizeForLog(moduleId));
        }

        var grpcEndpoint = endpoint.ToEndpointString();

        var handle = new ModuleProcessHandle
        {
            ModuleId = moduleId,
            ModuleName = manifest.Name,
            Version = manifest.Version,
            ExecutablePath = discovered.ExecutablePath,
            GrpcEndpoint = grpcEndpoint,
            RestartPolicy = restartPolicy,
            MaxRestartAttempts = _options.MaxRestartAttempts
        };

        // Carry the attempts recorded on the previous handle so the cap and the backoff survive a
        // restart. The cap was unreachable while the count lived on the discarded handle.
        if (_restartAttempts.TryGetValue(moduleId, out var priorAttempts))
        {
            handle.SeedRestartCount(priorAttempts);
        }

        handle.SetStatus(ModuleProcessStatus.Starting);

        // Mint a fresh credential for this launch. The module echoes it on every capability call,
        // so a process that did not come from this supervisor cannot impersonate the module.
        var moduleToken = _credentials.Issue(moduleId);

        var process = await SpawnModuleProcess(
            discovered, manifest, grpcEndpoint, moduleToken, moduleConnectionString, sandboxSchema, useLegacyLayout);
        if (process is null)
        {
            _credentials.Revoke(moduleId);
            handle.SetStatus(ModuleProcessStatus.Failed, "Failed to spawn process");
            _modules[moduleId] = handle;
            return;
        }

        handle.SetProcess(process);
        _modules[moduleId] = handle;

        // Always apply the containment: on Windows the job object is what kills the module with the
        // platform. The quotas inside it are only handed over when resource limits are enabled.
        var limitBytes = _options.EnableResourceLimits && memoryLimitMb > 0
            ? (long)memoryLimitMb * 1024 * 1024
            : (long?)null;
        var applied = _resourceLimiter.ApplyLimits(
            moduleId,
            process,
            limitBytes,
            _options.EnableResourceLimits ? quota.CpuPercent : null,
            _options.EnableResourceLimits ? quota.PidsLimit : null);
        if (!applied)
        {
            _logger.LogWarning("Could not apply resource limits for module {ModuleId}", SanitizeForLog(moduleId));
        }

        // A module host answers health probes as soon as Kestrel is listening — before it has been
        // initialized. Wait for that (any status), then drive the contract's Initialize → Start so
        // the module reports Healthy instead of "not initialized".
        var responsive = await WaitForModuleResponsiveAsync(moduleId, grpcEndpoint, cancellationToken);
        if (!responsive)
        {
            _logger.LogWarning(
                "Module {ModuleId} did not respond to a health probe within startup timeout",
                SanitizeForLog(moduleId));
            handle.SetStatus(ModuleProcessStatus.Degraded, "Startup health check timed out");
            return;
        }

        // The socket is created by Kestrel with the process umask, so restrict it to the
        // service account once the listener exists. Defence in depth only — the module
        // credential, not the file mode, is the API identity control.
        if (endpoint.IsSocketTransport)
        {
            ModuleRuntimeArtifacts.RestrictSocket(endpoint);
        }

        var handshake = await InitializeAndStartModuleAsync(
            moduleId, manifest, discovered, grpcEndpoint, cancellationToken);
        if (!handshake.Success)
        {
            _logger.LogWarning(
                "Module {ModuleId} did not complete initialization: {Reason}",
                SanitizeForLog(moduleId), SanitizeForLog(handshake.Error ?? "unknown error"));
            handle.SetStatus(ModuleProcessStatus.Degraded, $"Initialization failed: {handshake.Error}");
            return;
        }

        var healthStatus = await WaitForModuleHealthyAsync(moduleId, grpcEndpoint, cancellationToken);
        if (healthStatus == HealthStatus.Unhealthy)
        {
            _logger.LogWarning("Module {ModuleId} did not become healthy within startup timeout", SanitizeForLog(moduleId));
            handle.SetStatus(ModuleProcessStatus.Degraded, "Startup health check timed out");
        }
        else if (healthStatus == HealthStatus.Degraded)
        {
            _logger.LogWarning(
                "Module {ModuleId} started in a degraded state (PID {Pid}); keeping the process running",
                SanitizeForLog(moduleId), handle.ProcessId);
            handle.RecordDegradedCheck("Startup health check reported degraded");
        }
        else
        {
            handle.RecordHealthCheck();

            _logger.LogInformation(
                "Module {ModuleId} is running (PID {Pid}, endpoint {Endpoint})",
                SanitizeForLog(moduleId), handle.ProcessId, SanitizeForLog(grpcEndpoint));
        }
    }

    private async Task StopModuleCoreAsync(string moduleId, CancellationToken cancellationToken)
    {
        var gate = GetModuleGate(moduleId);
        await gate.WaitAsync(cancellationToken);
        try
        {
            await StopModuleCoreLockedAsync(moduleId, cancellationToken);
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task StopModuleCoreLockedAsync(string moduleId, CancellationToken cancellationToken)
    {
        if (!_modules.TryGetValue(moduleId, out var handle))
        {
            _logger.LogDebug("Module {ModuleId} not found in supervisor", SanitizeForLog(moduleId));
            return;
        }

        if (!handle.IsRunning)
        {
            _logger.LogDebug("Module {ModuleId} is not running", SanitizeForLog(moduleId));
            handle.SetStatus(ModuleProcessStatus.Stopped);
            return;
        }

        _logger.LogInformation(
            "Stopping module {ModuleId} (PID {Pid})", SanitizeForLog(moduleId), handle.ProcessId);
        handle.SetStatus(ModuleProcessStatus.Stopping);

        // 1. Send gRPC Stop request for graceful drain
        var grpcStopSuccess = await SendGrpcStopAsync(moduleId, handle.GrpcEndpoint, cancellationToken);
        if (grpcStopSuccess)
        {
            _logger.LogDebug("gRPC Stop acknowledged by module {ModuleId}", SanitizeForLog(moduleId));
        }

        // 2. Wait for graceful exit
        var exited = await WaitForProcessExitAsync(handle, _options.GracefulShutdownTimeout, cancellationToken);

        // 3. Force kill if still running
        if (!exited && handle.IsRunning)
        {
            // The module did not exit within the grace period. It may have acknowledged Stop and
            // then ignored it (a host that never shuts its listener down), so say so plainly: this
            // is the line that explains why an install or restart took the full timeout.
            _logger.LogWarning(
                "Module {ModuleId} did not exit within {TimeoutSeconds}s of Stop (gRPC stop acknowledged: {Acknowledged}); force-killing PID {Pid}",
                SanitizeForLog(moduleId), _options.GracefulShutdownTimeout.TotalSeconds, grpcStopSuccess, handle.ProcessId);
            ForceKillProcess(handle);
        }

        // 4. Clean up resources
        var pid = handle.ProcessId;
        if (pid.HasValue)
        {
            _resourceLimiter.RemoveLimits(moduleId, pid.Value);
        }

        await _channelManager.RemoveChannelAsync(moduleId);
        _credentials.Revoke(moduleId);
        handle.SetStatus(ModuleProcessStatus.Stopped);

        // A stale socket file would make the next bind fail with "address already in use".
        if (ModuleEndpoint.TryParse(handle.GrpcEndpoint, out var stoppedEndpoint))
        {
            ModuleRuntimeArtifacts.Remove(stoppedEndpoint);
        }

        _logger.LogInformation("Module {ModuleId} stopped", SanitizeForLog(moduleId));
    }

    // ---- Process Spawning ----

    private async Task<Process?> SpawnModuleProcess(
        DiscoveredModule discovered,
        ModuleManifestData manifest,
        string grpcEndpoint,
        string moduleToken,
        string? moduleConnectionString,
        string? sandboxSchema,
        bool useLegacyLayout)
    {
        try
        {
            // Validate that the discovered executable and directory paths are
            // within the configured modules directory to prevent path traversal
            // or execution of arbitrary binaries (CWE-078).
            //
            // A prefix comparison would accept a sibling directory such as
            // "<modulesDir>-evil"; resolve both paths and compare them relatively instead.
            var modulesDir = Path.GetFullPath(GetModulesDirectory());

            if (!PathContainment.TryResolveWithin(modulesDir, discovered.ExecutablePath, out var fullExePath))
            {
                _logger.LogError(
                    "Module {ModuleId} executable path {Path} is outside the modules directory",
                    SanitizeForLog(discovered.ModuleId), SanitizeForLog(discovered.ExecutablePath));
                return null;
            }

            // Containment is checked on the discovered directory, then the value actually launched is
            // read back from the modules root's own listing below. The check decides whether to go on;
            // the listing supplies the strings, so nothing handed to ProcessStartInfo is a path this
            // method assembled from an identifier.
            if (!PathContainment.TryResolveWithin(modulesDir, discovered.ModuleDirectory, out _))
            {
                _logger.LogError(
                    "Module {ModuleId} directory {Path} is outside the modules directory",
                    SanitizeForLog(discovered.ModuleId), SanitizeForLog(discovered.ModuleDirectory));
                return null;
            }

            // Validate the executable actually exists on disk
            if (!File.Exists(fullExePath))
            {
                _logger.LogError(
                    "Module {ModuleId} executable not found at {Path}",
                    SanitizeForLog(discovered.ModuleId), SanitizeForLog(fullExePath));
                return null;
            }

            // Read the launch paths back from disk instead of reusing the derived ones. The module's
            // directory is one of the modules root's children, and the executable is one of that
            // directory's files - so the values that reach ProcessStartInfo are the entry names that
            // exist inside the contained root, and a module id can at most select among them. It also
            // keeps the process independent of any path a caller could have reshaped.
            var moduleDirectory = Directory.GetDirectories(modulesDir)
                .FirstOrDefault(directory => string.Equals(
                    Path.GetFileName(directory), discovered.ModuleId, StringComparison.OrdinalIgnoreCase));

            var executablePath = moduleDirectory is null
                ? null
                : Directory.GetFiles(moduleDirectory)
                    .FirstOrDefault(file => string.Equals(
                        Path.GetFileName(file), Path.GetFileName(fullExePath), StringComparison.OrdinalIgnoreCase));

            if (moduleDirectory is null || executablePath is null)
            {
                _logger.LogError(
                    "Module {ModuleId} could not be resolved to a directory and executable inside the modules directory",
                    SanitizeForLog(discovered.ModuleId));
                return null;
            }

            var isDll = executablePath.EndsWith(".dll", StringComparison.OrdinalIgnoreCase);
            var startInfo = new ProcessStartInfo
            {
                FileName = isDll ? "dotnet" : executablePath,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                RedirectStandardInput = true
            };

            if (isDll)
            {
                startInfo.ArgumentList.Add(executablePath);
            }

            var moduleVariables = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["DOTNETCLOUD_MODULE_ID"] = discovered.ModuleId,
                // The contract's lifecycle service reports this in its health response, and the base
                // class reads it from the environment because a module host has no other channel for
                // its own version.
                ["DOTNETCLOUD_MODULE_VERSION"] = manifest.Version,
                // The credential is written to stdin below. Environment variables of one module
                // are readable by every other process running as the same OS user.
                [ModuleIdentityMetadata.ModuleTokenStdinEnvironmentVariable] = "1",
                // Public half only: a module can verify a user assertion but cannot mint one.
                ["DOTNETCLOUD_ASSERTION_PUBLIC_KEY"] = _assertions.PublicKeyBase64,
                // Socket (unix://… / net.pipe://…) or TCP (http://localhost:<port>) form, parsed by the
                // shared host binding helper. Never rewritten to http:// here.
                ["DOTNETCLOUD_GRPC_ENDPOINT"] = ForceHttpForInternalGrpc(grpcEndpoint),
                ["DOTNETCLOUD_CORE_ENDPOINT"] = ForceHttpForInternalGrpc(BuildCoreEndpoint()),
            };

            // The JSON facade lives on the core's own listener, so a module backend without a gRPC
            // client reaches it at the same address under /internal/moduleapi/v1.
            moduleVariables[ModuleIdentityMetadata.CoreRestEndpointEnvironmentVariable] =
                ForceHttpForInternalGrpc(BuildCoreEndpoint()) + Extensions.ModuleRestEndpointExtensions.Prefix + "/";

            var launchEnvironment = ModuleLaunchEnvironment.Resolve(
                manifest,
                _options,
                discovered.ModuleId,
                GetDataRootDirectory(),
                moduleConnectionString,
                useLegacyLayout,
                Environment.GetEnvironmentVariable(ModuleLaunchEnvironment.LegacyConfigDirectoryVariable),
                Environment.GetEnvironmentVariable(ModuleLaunchEnvironment.LegacyDataDirectoryVariable));

            foreach (var (name, value) in launchEnvironment.Variables)
            {
                moduleVariables[name] = value;
            }

            // ProcessStartInfo inherits the core process's environment. Replace it with an allow-list
            // so a module cannot read the core connection string or core config/data directories.
            // The module's own configuration section (Files__, Video__, …) is forwarded so settings
            // that exist only in the core's env file still reach it.
            ModuleChildEnvironment.Apply(startInfo, moduleVariables, discovered.ModuleId);

            // Transitional compatibility: module packages built before the stdin token transport
            // (store catalogue 0.7.6 and earlier, and sideloaded third-party hosts) read
            // DOTNETCLOUD_MODULE_TOKEN from the environment. Supply it only when the module's own
            // SDK cannot read stdin; fully rebuilt modules get the token on stdin alone.
            // Remove once every packaged module ships the new SDK.
            if (!ModuleLaunchEnvironment.SupportsStdinTokenTransport(discovered.ModuleDirectory))
            {
                startInfo.Environment[ModuleIdentityMetadata.ModuleTokenEnvironmentVariable] = moduleToken;
            }

            if (launchEnvironment.Layout is { } layout)
            {
                // Sandboxed modules never see the core config directory or data directory: those
                // carry the core connection string, TLS material and the WOPI signing key. They get
                // a private directory tree containing only non-secret topology.
                layout.EnsureCreated();
                layout.WriteModuleJson(
                    manifest.Version,
                    manifest.EffectiveDataStoreMode,
                    _database.Provider.ToString(),
                    sandboxSchema,
                    ForceHttpForInternalGrpc(BuildCoreEndpoint()),
                    ForceHttpForInternalGrpc(grpcEndpoint));
            }
            else if (launchEnvironment.LegacyDirectoriesRefused)
            {
                // Transition only: product-shipped v1 modules still load the shared config.json and
                // data directory while they are migrated to the sandboxed model (Track C). With the
                // override disabled they run without either directory rather than with core secrets.
                _logger.LogError(
                    "Module {ModuleId} is not sandboxed and legacy access is disabled; refusing to forward the core config/data directories",
                    SanitizeForLog(discovered.ModuleId));
            }

            startInfo.WorkingDirectory = moduleDirectory;

            // A restart starts a new tail: what matters is what the running process said, not the
            // output of the one it replaced.
            _outputTail.Clear(discovered.ModuleId);

            // Tells the host which core process owns it so it can detect reparenting after its
            // real parent dies, not only the PID 1 case.
            startInfo.Environment[ModuleHostEnvironment.CoreProcessId] =
                Environment.ProcessId.ToString(CultureInfo.InvariantCulture);

            // Spawn from the dedicated long-lived thread: on Linux PR_SET_PDEATHSIG follows the
            // creating thread, so a retiring thread-pool thread would signal every module it launched.
            var process = ModuleProcessSpawner.Start(startInfo);

            // Hand over the credential on the private pipe, then close it. The module reads the
            // first line during startup (ModuleIdentityMetadata.ReadTokenFromStandardInputIfNeeded).
            try
            {
                await process.StandardInput.WriteLineAsync(moduleToken);
                await process.StandardInput.FlushAsync();
                process.StandardInput.Close();
            }
            catch (IOException ex)
            {
                _logger.LogError(ex,
                    "Could not deliver the credential to module {ModuleId}", SanitizeForLog(discovered.ModuleId));
                try { process.Kill(entireProcessTree: true); } catch { /* best effort */ }
                return null;
            }

            process.OutputDataReceived += (_, args) =>
            {
                if (args.Data is not null)
                {
                    _outputTail.Add(discovered.ModuleId, args.Data, isError: false);
                    _logger.LogInformation("[{ModuleId}] {Line}", SanitizeForLog(discovered.ModuleId), SanitizeForLog(args.Data));
                }
            };
            process.ErrorDataReceived += (_, args) =>
            {
                if (args.Data is not null)
                {
                    _outputTail.Add(discovered.ModuleId, args.Data, isError: true);
                    _logger.LogError("[{ModuleId}] STDERR: {Line}", SanitizeForLog(discovered.ModuleId), SanitizeForLog(args.Data));
                }
            };
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();

            _logger.LogInformation("Spawned module {ModuleId} as PID {Pid}", SanitizeForLog(discovered.ModuleId), process.Id);
            return process;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to spawn process for module {ModuleId}", SanitizeForLog(discovered.ModuleId));
            return null;
        }
    }

    private static string SanitizeForLog(string value)
    {
        return LogSanitizer.Sanitize(value);
    }

    // ---- Health Monitoring ----

    private async Task RunHealthMonitorLoopAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation(
            "Health monitor started (interval: {Interval}s)",
            _options.HealthCheckInterval.TotalSeconds);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(_options.HealthCheckInterval, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            try
            {
                foreach (var (moduleId, handle) in _modules)
                {
                    if (stoppingToken.IsCancellationRequested)
                        break;

                    if (handle.Status is ModuleProcessStatus.Stopped
                        or ModuleProcessStatus.Stopping
                        or ModuleProcessStatus.Failed)
                    {
                        continue;
                    }

                    // Run the probe off the loop. CheckModuleHealthAsync can await a restart backoff of
                    // up to five minutes; awaiting it here stopped every other module from being probed.
                    if (!_healthChecksInFlight.TryAdd(moduleId, 0))
                        continue;

                    _ = Task.Run(async () =>
                    {
                        try
                        {
                            await CheckModuleHealthAsync(moduleId, handle, stoppingToken);
                        }
                        catch (OperationCanceledException)
                        {
                            // Shutdown.
                        }
                        catch (Exception ex)
                        {
                            _logger.LogError(
                                ex,
                                "Health check for module {ModuleId} failed",
                                SanitizeForLog(moduleId));
                        }
                        finally
                        {
                            _healthChecksInFlight.TryRemove(moduleId, out _);
                        }
                    }, CancellationToken.None);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // A faulted pass must not end the loop: the next interval probes again, and a module
                // that is actually down still gets restarted by the probe's own failure threshold.
                _logger.LogError(ex, "Health monitor pass failed; retrying on the next interval");
            }
        }

        _logger.LogInformation("Health monitor stopped");
    }

    /// <summary>
    /// Applies database-requested lifecycle changes on their own interval, independent of health
    /// probing: shortening a <c>module stop</c> must not mean probing every module every second.
    /// </summary>
    /// <param name="stoppingToken">The token that ends the loop.</param>
    private async Task RunStatusReconcileLoopAsync(CancellationToken stoppingToken)
    {
        var interval = _options.EffectiveStatusReconcileInterval;

        _logger.LogInformation("Status reconcile loop started (interval: {Interval})", interval);

        using var timer = new PeriodicTimer(interval);

        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try
                {
                    await ReconcileRequestedOperationsAsync(stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    // A transient database error inside one pass used to escape the loop and end the
                    // supervisor's reconcile work for good. The next tick retries; nothing is lost,
                    // because the requested operation is still persisted in the database.
                    _logger.LogError(ex, "Status reconcile pass failed; retrying on the next interval");
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Host shutdown.
        }

        _logger.LogInformation("Status reconcile loop stopped");
    }

    /// <summary>
    /// Applies lifecycle changes requested through the database (CLI <c>module start|stop|restart</c>)
    /// to the live processes.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The loop schedules one pass per configured interval, so this guard covers the remaining case:
    /// a pass that is still running when the next tick arrives. Such a tick is skipped and the one
    /// after it retries, so two passes can never apply the same change concurrently.
    /// </para>
    /// <para>
    /// It is deliberately not a rate limiter. Comparing wall-clock deltas against the interval skips
    /// any tick that lands a fraction of a millisecond early, which happened on roughly every second
    /// tick and doubled the latency the interval exists to bound.
    /// </para>
    /// </remarks>
    private async Task ReconcileRequestedOperationsAsync(CancellationToken cancellationToken)
    {
        if (Interlocked.Exchange(ref _statusReconcileRunning, 1) == 1)
        {
            _logger.LogDebug(
                "Skipping a status reconcile pass: the pass started at {StartedUtc:O} has not finished",
                _lastStatusReconcileUtc);
            return;
        }

        _lastStatusReconcileUtc = DateTime.UtcNow;

        try
        {
            await ApplyRequestedOperationsAsync(cancellationToken);
        }
        finally
        {
            Volatile.Write(ref _statusReconcileRunning, 0);
        }
    }

    /// <summary>
    /// Reads the persisted module statuses and starts, restarts or stops each module accordingly.
    /// </summary>
    /// <param name="cancellationToken">The token that abandons the pass.</param>
    private async Task ApplyRequestedOperationsAsync(CancellationToken cancellationToken)
    {
        var statuses = await GetInstalledModuleStatusesAsync(cancellationToken);
        if (statuses.Count == 0)
        {
            return;
        }

        foreach (var (moduleId, status) in statuses)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return;
            }

            var running = _modules.TryGetValue(moduleId, out var handle) && handle.IsRunning;

            if (string.Equals(status, ModuleInstallStatus.RestartPending, StringComparison.OrdinalIgnoreCase))
            {
                await SetInstalledModuleStatusAsync(moduleId, ModuleInstallStatus.Enabled, cancellationToken);
                _logger.LogInformation(
                    "Applying a requested restart for module {ModuleId}", SanitizeForLog(moduleId));
                await RestartModuleAsync(moduleId, cancellationToken);
                continue;
            }

            if (string.Equals(status, ModuleInstallStatus.Disabled, StringComparison.OrdinalIgnoreCase))
            {
                if (running && !RequiredModules.IsRequired(moduleId))
                {
                    _logger.LogInformation(
                        "Stopping module {ModuleId} because its database status is Disabled",
                        SanitizeForLog(moduleId));
                    await StopModuleCoreAsync(moduleId, cancellationToken);
                }

                continue;
            }

            // Only an explicitly Enabled module is started, and never one the supervisor gave up on
            // (Failed) — that would fight the alert-only terminal state and restart forever.
            if (string.Equals(status, ModuleInstallStatus.Enabled, StringComparison.OrdinalIgnoreCase)
                && !running
                && (!_modules.TryGetValue(moduleId, out var existing)
                    || existing.Status is ModuleProcessStatus.Stopped or ModuleProcessStatus.Stopping))
            {
                // Already known to have no binaries here: it was reported once, and probing it on every
                // pass only fills the log. Starting it (an install, a dev deploy) clears the marker.
                if (_missingModuleDirectories.ContainsKey(moduleId))
                {
                    continue;
                }

                var discovered = _discoveryService.DiscoverModule(moduleId);
                if (discovered is not null)
                {
                    _missingModuleDirectories.TryRemove(moduleId, out _);
                    _logger.LogInformation(
                        "Starting module {ModuleId} because its database status is Enabled",
                        SanitizeForLog(moduleId));
                    await StartModuleCoreAsync(discovered, cancellationToken);
                }
                else if (_missingModuleDirectories.TryAdd(moduleId, 0))
                {
                    await ReportMissingModuleDirectoryAsync(moduleId, cancellationToken);
                }
            }
        }
    }

    /// <summary>
    /// Reports a module that is Enabled with no binaries under the modules directory.
    /// </summary>
    /// <remarks>
    /// Two very different situations end up here, and they deserve different levels. A module the
    /// catalogue seeded but that was never installed on this host has nothing to start and nothing is
    /// wrong with it: information, not a warning. A module that <em>was</em> installed here and whose
    /// directory has since gone is a real fault, because nothing will ever start it again, so that one
    /// warns. The discriminator is the publisher the package installer records - catalogue seeding
    /// records none - and it is a database round trip only on the first pass that finds the module
    /// missing, because the caller remembers the answer.
    /// </remarks>
    /// <param name="moduleId">The module that has no directory.</param>
    /// <param name="cancellationToken">The token that abandons the report.</param>
    private async Task ReportMissingModuleDirectoryAsync(string moduleId, CancellationToken cancellationToken)
    {
        if (await HasStoreInstallRecordAsync(moduleId, cancellationToken))
        {
            _logger.LogWarning(
                "Module {ModuleId} was installed from a store package, but its binaries are no longer in the " +
                "modules directory. Reinstall it, or disable it.",
                SanitizeForLog(moduleId));
            return;
        }

        _logger.LogInformation(
            "Module {ModuleId} is enabled but is not installed on this host, so there is nothing to start.",
            SanitizeForLog(moduleId));
    }

    /// <summary>
    /// Determines whether a module was installed from a store package on this host.
    /// </summary>
    /// <param name="moduleId">The module to look up.</param>
    /// <param name="cancellationToken">The token that abandons the lookup.</param>
    /// <returns>True when the row carries a publisher, which only the package installer writes.</returns>
    private async Task<bool> HasStoreInstallRecordAsync(string moduleId, CancellationToken cancellationToken)
    {
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var dbContext = scope.ServiceProvider.GetRequiredService<CoreDbContext>();

            return await dbContext.InstalledModules
                .AsNoTracking()
                .AnyAsync(m => m.ModuleId == moduleId && m.PublisherId != null, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Unknown provenance is not a reason to cry wolf: fall back to the information level.
            _logger.LogDebug(
                ex, "Could not read the install record for module {ModuleId}", SanitizeForLog(moduleId));
            return false;
        }
    }

    private async Task CheckModuleHealthAsync(
        string moduleId, ModuleProcessHandle handle, CancellationToken cancellationToken)
    {
        if (!handle.IsRunning)
        {
            // A module the supervisor gave up on is terminal until an operator starts it again.
            // Re-running the crash handler on it every health tick only floods the log.
            if (handle.Status == ModuleProcessStatus.Failed)
            {
                return;
            }

            _logger.LogWarning(
                "Module {ModuleId} process has exited unexpectedly", SanitizeForLog(moduleId));
            handle.SetStatus(ModuleProcessStatus.Crashed, "Process exited unexpectedly");
            await HandleCrashedModuleAsync(moduleId, handle, cancellationToken);
            return;
        }

        // Suppress health checks during the startup grace period to avoid
        // false unhealthy reports while the gRPC endpoint is still initializing.
        if (handle.StartedAt.HasValue &&
            DateTime.UtcNow - handle.StartedAt.Value < _options.StartupGracePeriod)
        {
            _logger.LogDebug(
                "Module {ModuleId} within startup grace period ({Elapsed}s / {Grace}s); skipping health check",
                moduleId,
                (DateTime.UtcNow - handle.StartedAt.Value).TotalSeconds.ToString("F1"),
                _options.StartupGracePeriod.TotalSeconds);
            return;
        }

        var probe = await ProbeHealthAsync(moduleId, handle.GrpcEndpoint, cancellationToken);

        if (probe == ProbeOutcome.Healthy)
        {
            handle.RecordHealthCheck();
            ResetRestartBudgetIfStable(moduleId, handle);
            return;
        }

        if (probe == ProbeOutcome.TimedOut)
        {
            // The process is alive but answered after HealthCheckTimeout. A slow probe is not
            // proof of a dead host: a module whose own dependency probe hangs (Ollama) is
            // cancelled by the deadline just before it can answer Degraded. Counting that race
            // as Unhealthy restarted a healthy host every three ticks, burned the restart budget
            // and left the module parked in Failed (2026-12-25). Treat it like a degraded answer
            // (keeps the process running and clears the failure counter); a real Unhealthy answer
            // or an exited process still restarts the module.
            var wasDegraded = handle.Status == ModuleProcessStatus.Degraded;
            handle.RecordDegradedCheck("Health probe timed out");
            ResetRestartBudgetIfStable(moduleId, handle);

            if (!wasDegraded)
            {
                _logger.LogWarning(
                    "Module {ModuleId} did not answer the health probe within {Timeout}s; keeping the process running",
                    SanitizeForLog(moduleId), _options.HealthCheckTimeout.TotalSeconds);
            }

            return;
        }

        if (probe == ProbeOutcome.Degraded)
        {
            // The module is alive and answering; it only reports a degraded dependency (for
            // example Ollama is unreachable). Restarting cannot fix that and repeated restarts
            // burned the restart budget until the module was parked in Failed.
            var wasDegraded = handle.Status == ModuleProcessStatus.Degraded;
            handle.RecordDegradedCheck("Module reported degraded health");
            ResetRestartBudgetIfStable(moduleId, handle);

            if (wasDegraded)
            {
                _logger.LogDebug(
                    "Module {ModuleId} is still degraded; process is alive and not restarted",
                    SanitizeForLog(moduleId));
            }
            else
            {
                _logger.LogWarning(
                    "Module {ModuleId} reported degraded health; keeping the process running",
                    SanitizeForLog(moduleId));
            }

            return;
        }

        // Unhealthy (or a probe that failed to reach the module at all).
        // A database outage makes every module's health probe fail. Restarting the whole fleet
        // on a database blip (the documented rule is to restart only on process exit) left
        // nothing running and flooded the log; keep the process up and reap it later.
        if (_dbState is not null && !_dbState.IsAvailable)
        {
            handle.ResetHealthFailures();
            if (handle.Status != ModuleProcessStatus.Degraded)
            {
                handle.SetStatus(ModuleProcessStatus.Degraded, "Database unavailable");
            }

            _logger.LogDebug(
                "Skipping restart of module {ModuleId}: the database is unavailable",
                SanitizeForLog(moduleId));
            return;
        }

        var failures = handle.RecordHealthFailure();
        _logger.LogWarning(
            "Health check failed for module {ModuleId} ({Failures}/{Threshold})",
            moduleId, failures, _options.UnhealthyThreshold);

        // Without this, a module that fails every probe is marked Degraded and never restarted.
        if (_options.UnhealthyThreshold > 0
            && failures >= _options.UnhealthyThreshold
            && handle.IsRunning)
        {
            _logger.LogError(
                "Module {ModuleId} failed {Failures} consecutive health checks; restarting it",
                moduleId, failures);

            ForceKillProcess(handle);
            await HandleCrashedModuleAsync(moduleId, handle, cancellationToken);
            return;
        }

        if (handle.Status != ModuleProcessStatus.Degraded)
        {
            handle.SetStatus(ModuleProcessStatus.Degraded, "Health check failed");
        }
    }

    private void ResetRestartBudgetIfStable(string moduleId, ModuleProcessHandle handle)
    {
        if (handle.StartedAt.HasValue &&
            DateTime.UtcNow - handle.StartedAt.Value >= _options.RestartCounterResetPeriod)
        {
            handle.ResetRestartCount();
            _restartAttempts.TryRemove(moduleId, out _);
        }
    }

    private async Task<ProbeOutcome> ProbeHealthAsync(
        string moduleId, string endpoint, CancellationToken cancellationToken)
    {
        try
        {
            var channel = _channelManager.GetOrCreateChannel(moduleId, endpoint);
            var client = new ModuleLifecycle.ModuleLifecycleClient(channel);
            var callOptions = _channelManager.GetCallOptions(_options.HealthCheckTimeout, cancellationToken);

            var response = await client.HealthCheckAsync(new HealthCheckRequest(), callOptions);
            return response.Status switch
            {
                HealthStatus.Healthy => ProbeOutcome.Healthy,
                HealthStatus.Degraded => ProbeOutcome.Degraded,
                _ => ProbeOutcome.Unhealthy,
            };
        }
        catch (RpcException ex) when (IsProbeTimeout(ex.StatusCode, cancellationToken))
        {
            _logger.LogDebug(
                ex, "Health probe for module {ModuleId} timed out", SanitizeForLog(moduleId));
            return ProbeOutcome.TimedOut;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogDebug(
                "Health probe for module {ModuleId} timed out", SanitizeForLog(moduleId));
            return ProbeOutcome.TimedOut;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Health probe failed for module {ModuleId}", SanitizeForLog(moduleId));
            return ProbeOutcome.Unhealthy;
        }
    }

    /// <summary>
    /// A probe whose deadline expired (or whose call was cancelled by that deadline) is not the
    /// same as a module that answered <c>Unhealthy</c>; host shutdown cancellation is excluded.
    /// </summary>
    private static bool IsProbeTimeout(StatusCode statusCode, CancellationToken cancellationToken) =>
        !cancellationToken.IsCancellationRequested
        && statusCode is StatusCode.DeadlineExceeded or StatusCode.Cancelled;

    /// <summary>
    /// Outcome of one health probe. <see cref="TimedOut"/> is kept apart from
    /// <see cref="Unhealthy"/>: a probe cancelled by
    /// <see cref="ProcessSupervisorOptions.HealthCheckTimeout"/> means "no answer in time", not
    /// "the module reported itself unhealthy".
    /// </summary>
    private enum ProbeOutcome
    {
        Healthy,
        Degraded,
        Unhealthy,
        TimedOut,
    }

    private async Task<HealthStatus> WaitForModuleHealthyAsync(
        string moduleId, string endpoint, CancellationToken cancellationToken)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(_options.StartupTimeout);

        var delay = TimeSpan.FromSeconds(1);
        while (!timeoutCts.Token.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(delay, timeoutCts.Token);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            // Degraded means the host is initialized and serving; an optional dependency is just
            // unavailable. Waiting the full startup timeout for it only delays every module start.
            // A timed-out probe keeps polling (it is not an answer at all).
            var probe = await ProbeHealthAsync(moduleId, endpoint, timeoutCts.Token);
            if (probe == ProbeOutcome.Healthy)
                return HealthStatus.Healthy;
            if (probe == ProbeOutcome.Degraded)
                return HealthStatus.Degraded;

            delay = TimeSpan.FromMilliseconds(Math.Min(delay.TotalMilliseconds * 1.5, 5000));
        }

        return HealthStatus.Unhealthy;
    }

    /// <summary>
    /// Waits until the module host answers a health probe at all, regardless of the reported status.
    /// </summary>
    /// <remarks>
    /// A freshly spawned host reports <c>Degraded</c> ("module is not initialized") until
    /// <c>Initialize</c> has run, so <see cref="WaitForModuleHealthyAsync"/> cannot be used as the
    /// readiness gate before the lifecycle handshake.
    /// </remarks>
    private async Task<bool> WaitForModuleResponsiveAsync(
        string moduleId, string endpoint, CancellationToken cancellationToken)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(_options.StartupTimeout);

        var delay = TimeSpan.FromSeconds(1);
        while (!timeoutCts.Token.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(delay, timeoutCts.Token);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            if (await ProbeResponsiveAsync(moduleId, endpoint, timeoutCts.Token))
                return true;

            delay = TimeSpan.FromMilliseconds(Math.Min(delay.TotalMilliseconds * 1.5, 5000));
        }

        return false;
    }

    private async Task<bool> ProbeResponsiveAsync(
        string moduleId, string endpoint, CancellationToken cancellationToken)
    {
        try
        {
            var channel = _channelManager.GetOrCreateChannel(moduleId, endpoint);
            var client = new ModuleLifecycle.ModuleLifecycleClient(channel);
            var callOptions = _channelManager.GetCallOptions(_options.HealthCheckTimeout, cancellationToken);

            await client.HealthCheckAsync(new HealthCheckRequest(), callOptions);
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Module {ModuleId} is not yet responding to health probes", SanitizeForLog(moduleId));
            return false;
        }
    }

    /// <summary>
    /// Sends the contract's Initialize → Start calls to a spawned module host.
    /// </summary>
    private async Task<ModuleLifecycleHandshakeResult> InitializeAndStartModuleAsync(
        string moduleId,
        ModuleManifestData manifest,
        DiscoveredModule discovered,
        string endpoint,
        CancellationToken cancellationToken)
    {
        var moduleDirectory = Path.GetDirectoryName(discovered.ExecutablePath);
        var configuration = await LoadModuleConfigurationAsync(moduleId, moduleDirectory, cancellationToken);

        try
        {
            var channel = _channelManager.GetOrCreateChannel(moduleId, endpoint);
            var client = new ModuleLifecycle.ModuleLifecycleClient(channel);
            var callOptions = _channelManager.GetCallOptions(_options.StartupTimeout, cancellationToken);

            return await ModuleLifecycleHandshake.InitializeAndStartAsync(
                client,
                moduleId,
                configuration,
                manifest.EffectiveCapabilities,
                ForceHttpForInternalGrpc(BuildCoreEndpoint()),
                callOptions,
                cancellationToken);
        }
        catch (Exception ex)
        {
            return ModuleLifecycleHandshakeResult.Failed(ex.Message);
        }
    }

    private async Task<IReadOnlyDictionary<string, string>> LoadModuleConfigurationAsync(
        string moduleId, string? moduleDirectory, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(moduleDirectory))
        {
            return new Dictionary<string, string>();
        }

        try
        {
            using var scope = _scopeFactory.CreateScope();
            var loader = scope.ServiceProvider.GetService<ModuleConfigurationLoader>();
            if (loader is null)
            {
                return new Dictionary<string, string>();
            }

            return await loader.LoadConfigurationAsync(moduleId, moduleDirectory, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(
                ex,
                "Could not load configuration for module {ModuleId}; initializing with an empty configuration",
                SanitizeForLog(moduleId));
            return new Dictionary<string, string>();
        }
    }

    // ---- Restart Handling ----

    private async Task HandleCrashedModuleAsync(
        string moduleId, ModuleProcessHandle handle, CancellationToken cancellationToken)
    {
        var pid = handle.ProcessId;
        if (pid.HasValue)
        {
            _resourceLimiter.RemoveLimits(moduleId, pid.Value);
        }

        await _channelManager.RemoveChannelAsync(moduleId);
        _credentials.Revoke(moduleId);

        // The handle is replaced on the next start, so the attempt count must live outside it.
        var attempts = _restartAttempts.AddOrUpdate(moduleId, 1, static (_, current) => current + 1);
        handle.RecordRestartAttempt(attempts);

        await NotifyModuleCrashedAsync(moduleId, handle, attempts, cancellationToken).ConfigureAwait(false);

        // The crashed host may have left its socket behind; a stale file blocks the re-bind.
        if (ModuleEndpoint.TryParse(handle.GrpcEndpoint, out var crashedEndpoint))
        {
            ModuleRuntimeArtifacts.Remove(crashedEndpoint);
        }

        if (handle.RestartPolicy == RestartPolicy.AlertOnly)
        {
            _logger.LogWarning(
                "Module {ModuleId} crashed. Restart policy is AlertOnly - not restarting.",
                moduleId);
            handle.SetStatus(ModuleProcessStatus.Failed, "Crashed. RestartPolicy=AlertOnly.");
            return;
        }

        if (attempts >= handle.MaxRestartAttempts)
        {
            _logger.LogError(
                "Module {ModuleId} exceeded max restart attempts ({Max}). Entering failed state.",
                moduleId, handle.MaxRestartAttempts);
            handle.SetStatus(ModuleProcessStatus.Failed,
                $"Exceeded {handle.MaxRestartAttempts} restart attempts");
            return;
        }

        var delay = ComputeRestartDelay(handle.RestartPolicy, attempts);
        _logger.LogInformation(
            "Restarting module {ModuleId} in {Delay}s (attempt {Attempt}/{Max})",
            moduleId, delay.TotalSeconds, handle.ConsecutiveRestarts, handle.MaxRestartAttempts);

        handle.SetStatus(ModuleProcessStatus.WaitingForRestart);

        try
        {
            await Task.Delay(delay, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        var discovered = _discoveryService.DiscoverModule(moduleId);
        if (discovered is not null)
        {
            await StartModuleCoreAsync(discovered, cancellationToken);
        }
        else
        {
            handle.SetStatus(ModuleProcessStatus.Failed, "Module binary no longer found after crash");
        }
    }

    private async Task NotifyModuleCrashedAsync(
        string moduleId, ModuleProcessHandle handle, int attempts, CancellationToken cancellationToken)
    {
        if (_adminEmail is null)
        {
            return;
        }

        try
        {
            // Bursty: a crash loop must produce one email, not one per restart attempt.
            await _adminEmail.EnqueueAsync(new AdminEmailEvent
            {
                EventKey = AdminEmailEventKeys.ModuleCrashed,
                Group = AdminEmailGroup.Modules,
                Title = "Module process crashed",
                Summary = $"The module '{moduleId}' process exited unexpectedly (restart attempt {attempts}).",
                DetailRows =
                [
                    new AdminEmailDetailRow("Module", moduleId),
                    new AdminEmailDetailRow("Restart attempt", attempts.ToString(CultureInfo.InvariantCulture)),
                    new AdminEmailDetailRow("Restart policy", handle.RestartPolicy.ToString()),
                    new AdminEmailDetailRow("Max restart attempts", handle.MaxRestartAttempts.ToString(CultureInfo.InvariantCulture)),
                ],
                ActionUrl = "/admin/modules",
                IsBursty = true,
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogDebug(ex, "Could not enqueue the module crash administrator email for {ModuleId}.", moduleId);
        }
    }

    private TimeSpan ComputeRestartDelay(RestartPolicy policy, int consecutiveRestarts)
    {
        if (policy == RestartPolicy.Immediate)
            return TimeSpan.Zero;

        // Exponential backoff: initialDelay * 2^(attempt-1), capped at max
        var exponent = Math.Max(0, consecutiveRestarts - 1);
        var delayMs = _options.InitialRestartDelay.TotalMilliseconds * Math.Pow(2, exponent);
        return TimeSpan.FromMilliseconds(Math.Min(delayMs, _options.MaxRestartDelay.TotalMilliseconds));
    }

    // ---- gRPC Stop (graceful drain) ----

    private async Task<bool> SendGrpcStopAsync(
        string moduleId, string endpoint, CancellationToken cancellationToken)
    {
        try
        {
            var channel = _channelManager.GetOrCreateChannel(moduleId, endpoint);
            var client = new ModuleLifecycle.ModuleLifecycleClient(channel);
            var callOptions = _channelManager.GetCallOptions(
                _options.GracefulShutdownTimeout, cancellationToken);

            var response = await client.StopAsync(
                new StopRequest { TimeoutSeconds = (int)_options.GracefulShutdownTimeout.TotalSeconds },
                callOptions);

            return response.Success;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(
                ex,
                "gRPC Stop call failed for module {ModuleId} (may already be exiting)",
                SanitizeForLog(moduleId));
            return false;
        }
    }

    // ---- Helpers ----

    /// <summary>
    /// Whether a module runs in the sandboxed model: a version 2 manifest on a non-required module.
    /// </summary>
    /// <summary>
    /// Maps a manifest's resource requests onto a quota request. Values are requests only; the
    /// resolver applies the admin override and policy ceiling with <c>min()</c>.
    /// </summary>
    private static Quotas.ModuleQuotaRequest BuildQuotaRequest(ModuleManifestData manifest) =>
        new(
            MemoryLimitMb: manifest.EffectiveMemoryLimitMb,
            CpuPercent: manifest.Resources?.CpuPercent,
            DataDirMb: manifest.Resources?.DataDirMb,
            DatabaseMb: manifest.Resources?.DatabaseMb,
            ConnectionLimit: manifest.Resources?.ConnectionLimit);

    /// <summary>
    /// Records a module that was refused before a process was spawned, so the admin surface can
    /// show why it is not running.
    /// </summary>
    private void RecordRejectedStart(DiscoveredModule discovered, ModuleManifestData manifest, string reason)
    {
        var rejected = new ModuleProcessHandle
        {
            ModuleId = discovered.ModuleId,
            ModuleName = manifest.Name,
            Version = manifest.Version,
            ExecutablePath = discovered.ExecutablePath,
            GrpcEndpoint = _endpoints.Resolve(discovered.ModuleId, GetActiveEndpoints(discovered.ModuleId)).ToEndpointString(),
            RestartPolicy = ParseRestartPolicy(manifest.RestartPolicy),
            MaxRestartAttempts = _options.MaxRestartAttempts
        };

        rejected.SetStatus(ModuleProcessStatus.Failed, reason);
        _modules[discovered.ModuleId] = rejected;
    }

    /// <summary>
    /// Persists the sandbox state shown to operators. Best effort: a database hiccup must not stop
    /// a module from starting.
    /// </summary>
    /// <summary>
    /// Applies the transitional legacy-access override (§9.5) when a sandboxed module cannot be
    /// provisioned. Only bundled (non-required, non-store-tier) modules qualify, the override must
    /// be enabled by the operator, and every use is audit-logged. Returns false when the module
    /// must be refused instead.
    /// </summary>
    private async Task<bool> TryEnterLegacyOverrideAsync(
        string moduleId, string reason, CancellationToken cancellationToken)
    {
        if (!_options.AllowLegacyAccess)
        {
            return false;
        }

        try
        {
            using var scope = _scopeFactory.CreateScope();
            var dbContext = scope.ServiceProvider.GetRequiredService<CoreDbContext>();

            var row = await dbContext.InstalledModules
                .AsTracking()
                .FirstOrDefaultAsync(m => m.ModuleId == moduleId, cancellationToken);

            if (row is null || row.IsRequired || row.TrustTier == ModuleTrustTier.Store)
            {
                return false;
            }

            row.SandboxStatus = ModuleSandboxStatus.LegacyOverride;
            row.UpdatedAt = DateTime.UtcNow;
            await dbContext.SaveChangesAsync(cancellationToken);

            _logger.LogWarning(
                "Module {ModuleId} is using the transitional legacy-access override because its data store could not be provisioned: {Reason}. " +
                "Fix the prerequisite and restart; this override is removed in 1.0.",
                SanitizeForLog(moduleId), reason);

            try
            {
                var auditLogger = scope.ServiceProvider.GetRequiredService<DotNetCloud.Core.Capabilities.IAuditLogger>();
                await auditLogger.LogAsync(
                    new DotNetCloud.Core.Capabilities.AuditEntry
                    {
                        Caller = DotNetCloud.Core.Authorization.CallerContext.CreateSystemContext(),
                        ModuleId = "dotnetcloud.core",
                        Action = DotNetCloud.Core.Capabilities.AuditAction.ModuleLegacyAccessUsed,
                        EntityType = "Module",
                        EntityId = Guid.CreateVersion7(),
                        Description = $"module-legacy-access-used:{moduleId}",
                    },
                    cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "Could not audit legacy access for module {ModuleId}", SanitizeForLog(moduleId));
            }

            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Could not apply the legacy-access override for module {ModuleId}", SanitizeForLog(moduleId));
            return false;
        }
    }

    private async Task SetSandboxStatusAsync(
        string moduleId, ModuleSandboxStatus status, CancellationToken cancellationToken)
    {
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var dbContext = scope.ServiceProvider.GetRequiredService<CoreDbContext>();

            var row = await dbContext.InstalledModules
                .AsTracking()
                .FirstOrDefaultAsync(m => m.ModuleId == moduleId, cancellationToken);

            if (row is null || row.SandboxStatus == status)
            {
                return;
            }

            row.SandboxStatus = status;
            row.UpdatedAt = DateTime.UtcNow;
            await dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Could not persist sandbox status for module {ModuleId}", SanitizeForLog(moduleId));
        }
    }

    /// <summary>
    /// Resolves the server data directory used for per-module sandbox directories.
    /// </summary>
    private static string GetDataRootDirectory() => ModuleSandboxLayout.GetDataRoot();

    /// <summary>
    /// Reads the persisted sandbox state for a module so starts can be refused while it is
    /// suspended for exceeding a measured quota.
    /// </summary>
    private async Task<ModuleSandboxStatus?> GetSandboxStatusAsync(
        string moduleId, CancellationToken cancellationToken)
    {
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var dbContext = scope.ServiceProvider.GetRequiredService<CoreDbContext>();

            var row = await dbContext.InstalledModules
                .AsNoTracking()
                .FirstOrDefaultAsync(m => m.ModuleId == moduleId, cancellationToken);

            return row?.SandboxStatus;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(
                ex, "Could not read the sandbox status for module {ModuleId}", SanitizeForLog(moduleId));
            return null;
        }
    }

    /// <summary>
    /// Returns the ids of installed modules whose persisted status says they must not run.
    /// </summary>
    private async Task<IReadOnlyCollection<string>> GetDisabledModuleIdsAsync(CancellationToken cancellationToken)
    {
        var statuses = await GetInstalledModuleStatusesAsync(cancellationToken);
        return statuses
            .Where(pair => string.Equals(pair.Value, ModuleInstallStatus.Disabled, StringComparison.OrdinalIgnoreCase))
            .Select(pair => pair.Key)
            .ToList();
    }

    /// <summary>
    /// Reads every installed module's persisted status. Failures degrade to an empty set: a database
    /// hiccup must not stop the supervisor, and the next reconcile pass retries.
    /// </summary>
    private async Task<IReadOnlyDictionary<string, string>> GetInstalledModuleStatusesAsync(
        CancellationToken cancellationToken)
    {
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var dbContext = scope.ServiceProvider.GetRequiredService<CoreDbContext>();

            return await dbContext.InstalledModules
                .AsNoTracking()
                .Select(m => new { m.ModuleId, m.Status })
                .ToDictionaryAsync(m => m.ModuleId, m => m.Status, StringComparer.OrdinalIgnoreCase, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogDebug(ex, "Could not read installed module statuses");
            return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }
    }

    /// <summary>
    /// Persists a module's lifecycle status (e.g. clearing <c>RestartPending</c> after honouring it).
    /// </summary>
    private async Task SetInstalledModuleStatusAsync(
        string moduleId, string status, CancellationToken cancellationToken)
    {
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var dbContext = scope.ServiceProvider.GetRequiredService<CoreDbContext>();

            var row = await dbContext.InstalledModules
                .AsTracking()
                .FirstOrDefaultAsync(m => m.ModuleId == moduleId, cancellationToken);

            if (row is null || string.Equals(row.Status, status, StringComparison.Ordinal))
            {
                return;
            }

            row.Status = status;
            row.UpdatedAt = DateTime.UtcNow;
            await dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(
                ex, "Could not persist status {Status} for module {ModuleId}",
                status, SanitizeForLog(moduleId));
        }
    }

    private ModuleManifestData LoadManifest(DiscoveredModule discovered)
    {
        if (discovered.ManifestPath is not null)
        {
            var result = _manifestLoader.LoadAndValidate(discovered.ManifestPath, discovered.ModuleId);
            if (result.IsValid && result.Manifest is not null)
            {
                // Every discovery/start path funnels through here, so this is the one place that
                // needs to publish what the module declared it publishes.
                _manifestRegistry.Record(discovered.ModuleId, result.Manifest);
                return result.Manifest;
            }

            _logger.LogWarning(
                "Manifest invalid for {ModuleId}: {Errors}. Using defaults.",
                SanitizeForLog(discovered.ModuleId), SanitizeForLog(string.Join("; ", result.Errors)));
        }

        var fallback = _manifestLoader.CreateDefaultManifest(discovered.ModuleId);
        _manifestRegistry.Record(discovered.ModuleId, fallback);
        return fallback;
    }

    private RestartPolicy ParseRestartPolicy(string? policyString)
    {
        if (!string.IsNullOrEmpty(policyString) &&
            Enum.TryParse<RestartPolicy>(policyString, ignoreCase: true, out var parsed))
        {
            return parsed;
        }

        return _options.DefaultRestartPolicy;
    }

    private string GetModulesDirectory()
    {
        var path = _options.ModulesDirectory;

        // If relative, resolve against application base directory
        if (!Path.IsPathRooted(path))
        {
            path = Path.Combine(AppContext.BaseDirectory, path);
        }

        return path;
    }

    /// <summary>
    /// Normalizes an internal module↔core gRPC endpoint to cleartext HTTP.
    /// All internal gRPC is plaintext HTTP/2 (h2c) — never TLS.
    /// </summary>
    private string ForceHttpForInternalGrpc(string endpoint)
    {
        if (string.IsNullOrWhiteSpace(endpoint))
        {
            return endpoint;
        }

        if (endpoint.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            var coerced = "http://" + endpoint["https://".Length..];
            _logger.LogWarning(
                "Internal gRPC endpoint '{Original}' used an https scheme; coercing to cleartext '{Coerced}' " +
                "(module↔core gRPC is plaintext HTTP/2 and never uses TLS).",
                SanitizeForLog(endpoint), SanitizeForLog(coerced));
            return coerced;
        }

        return endpoint;
    }

    private string BuildCoreEndpoint()
    {
        return $"http://localhost:{_options.TcpPortRangeStart}";
    }

    /// <summary>
    /// Gets the endpoints already handed to other module handles, so TCP port probing skips them.
    /// The module being (re)started is excluded: its own previous handle would otherwise push it
    /// to the next port on every restart.
    /// </summary>
    private IEnumerable<string> GetActiveEndpoints(string excludedModuleId) =>
        _modules
            .Where(pair => !string.Equals(pair.Key, excludedModuleId, StringComparison.OrdinalIgnoreCase))
            .Select(pair => pair.Value.GrpcEndpoint)
            .OfType<string>()
            .Where(endpoint => endpoint.Length > 0);

    private static async Task<bool> WaitForProcessExitAsync(
        ModuleProcessHandle handle, TimeSpan timeout, CancellationToken cancellationToken)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(timeout);

        while (!timeoutCts.Token.IsCancellationRequested && handle.IsRunning)
        {
            try
            {
                await Task.Delay(250, timeoutCts.Token);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }

        return !handle.IsRunning;
    }

    private void ForceKillProcess(ModuleProcessHandle handle)
    {
        try
        {
            handle.Dispose();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Error force-killing module {ModuleId}", handle.ModuleId);
        }
    }

    // ---- Database Sync ----

    /// <summary>
    /// Ensures all discovered modules have corresponding <see cref="InstalledModule"/> records in
    /// the database, reconciling version, status, required flag and sandbox metadata on restart.
    /// </summary>
    /// <remarks>
    /// This used to be insert-only, so an upgraded module kept its original version and status in
    /// the admin UI forever. The upsert persists the trust tier from <em>provenance</em> and never
    /// upgrades an existing store-tier row: a package that claims a bundled module id must not
    /// inherit the bundled tier.
    /// </remarks>
    private async Task SyncDiscoveredModulesToDatabaseAsync(
        IReadOnlyList<DiscoveredModule> discovered, CancellationToken cancellationToken)
    {
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var dbContext = scope.ServiceProvider.GetRequiredService<CoreDbContext>();

            List<ModuleRegistryEntry> entries = [];
            foreach (var module in discovered)
            {
                entries.Add(new ModuleRegistryEntry(
                    module.ModuleId,
                    LoadManifest(module),
                    RequiredModules.IsRequired(module.ModuleId)));
            }

            // Reconciliation lives in its own type because the rows must be loaded with tracking:
            // CoreDbContext is NoTracking by default, and a detached read silently dropped every
            // update (version, trust tier, data-store mode) on SaveChanges.
            var (added, updated) = await ModuleRegistryReconciler.ReconcileAsync(
                dbContext, entries, cancellationToken, _enabledModuleSelection);

            if (added > 0 || updated > 0)
            {
                _logger.LogInformation(
                    "Reconciled module registry: {Added} added, {Updated} reconciled", added, updated);
            }

            await EnsureManifestGrantsAsync(dbContext, discovered, cancellationToken);
            await SeedModuleSettingDefaultsAsync(dbContext, discovered, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to sync discovered modules to database. Admin UI may not show all modules.");
        }
    }

    /// <summary>
    /// Persists a <c>ModuleCapabilityGrants</c> decision row for every restricted or privileged
    /// capability a module's manifest declares.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The row is the operator's answer to the module's request, not merely a record of a past
    /// grant: <c>Granted</c> allows the capability, <c>Pending</c> and <c>Rejected</c> deny it. A row
    /// that already exists is never changed here, so an administrator's rejection survives every
    /// restart instead of being quietly re-approved by the next reconciliation.
    /// </para>
    /// <para>
    /// For product-shipped modules (required and bundled) the manifest is the module's install-time
    /// request, so accepting it here is the equivalent of an operator installing the module.
    /// </para>
    /// <para>
    /// <strong>Store-tier modules are never auto-granted.</strong> Their capabilities must be
    /// approved explicitly by an administrator, otherwise a publisher would self-authorize through
    /// its own manifest. Grants whose tier is public or unknown are skipped because they are not
    /// governed by the grant table.
    /// </para>
    /// </remarks>
    private async Task EnsureManifestGrantsAsync(
        CoreDbContext dbContext,
        IReadOnlyList<DiscoveredModule> discovered,
        CancellationToken cancellationToken)
    {
        var trustTiers = await dbContext.InstalledModules
            .Select(m => new { m.ModuleId, m.TrustTier })
            .ToDictionaryAsync(m => m.ModuleId, m => m.TrustTier, StringComparer.OrdinalIgnoreCase, cancellationToken);

        var addedGrants = 0;
        var addedRequests = 0;

        foreach (var module in discovered)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var isStoreTier = trustTiers.TryGetValue(module.ModuleId, out var trustTier)
                && trustTier == ModuleTrustTier.Store;

            // Only IDs compiled into this product may be auto-granted. A directory that appeared in
            // modules/ without an installer record is not "bundled" just because it exists: its
            // requests stay Pending until an administrator approves them.
            var mayAutoGrant = BundledModules.IsBundled(module.ModuleId) && !isStoreTier;

            // The installer writes the same rows on install/upgrade; this pass covers modules that
            // were already on disk before the grant table existed, or added without the installer.
            var seeded = await Sandbox.ModuleGrantSeeder.EnsureGrantsAsync(
                dbContext,
                module.ModuleId,
                LoadManifest(module).EffectiveCapabilities,
                isStoreTier: !mayAutoGrant,
                _logger,
                cancellationToken);

            addedGrants += seeded.Granted;
            addedRequests += seeded.Pending;
        }

        if (addedGrants > 0 || addedRequests > 0)
        {
            _logger.LogInformation(
                "Provisioned {Granted} manifest capability grant(s) and {Pending} pending request(s)",
                addedGrants, addedRequests);
        }
    }

    /// <summary>
    /// Writes the default settings a module declares in its manifest into the module settings plane.
    /// </summary>
    /// <remarks>
    /// Additive only: a key that already has a value is never rewritten, so an administrator's edit
    /// and an upgrade both win over the packaged default. A module that is not registered yet is
    /// skipped — its defaults are seeded on the next start, after reconciliation has created the row.
    /// </remarks>
    private async Task SeedModuleSettingDefaultsAsync(
        CoreDbContext dbContext,
        IReadOnlyList<DiscoveredModule> discovered,
        CancellationToken cancellationToken)
    {
        foreach (var module in discovered)
        {
            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                await Core.Server.Sandbox.ModuleSettingDefaultsSeeder.SeedFromModuleDirectoryAsync(
                    dbContext, module.ModuleId, module.ModuleDirectory, _logger, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // A manifest that fails to seed must not stop the module from being reconciled.
                _logger.LogWarning(
                    ex, "Failed to seed manifest setting defaults for module {ModuleId}", module.ModuleId);
            }
        }
    }

    /// <summary>
    /// Creates the database schema for every discovered module before its host process
    /// starts. Core-managed (first-party) modules have their EF migrations applied here;
    /// self-managed (third-party) modules are skipped and create their own schema.
    /// A per-module failure is logged and does not block the remaining modules — the
    /// supervisor's restart policy still lets an individual host recover.
    /// </summary>
    private async Task EnsureModuleSchemasAsync(
        IReadOnlyList<DiscoveredModule> discovered, CancellationToken cancellationToken)
    {
        foreach (var module in discovered)
        {
            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                _logger.LogInformation("Ensuring database schema for module {ModuleId}", SanitizeForLog(module.ModuleId));
                await _moduleSchemaService.EnsureModuleSchemaAsync(module.ModuleId, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to ensure database schema for module {ModuleId}", SanitizeForLog(module.ModuleId));
            }
        }
    }
}
