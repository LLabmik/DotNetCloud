using System.Collections.Concurrent;
using DotNetCloud.Core.Data.Context;
using DotNetCloud.Core.Modules.Supervisor;
using DotNetCloud.Core.Server.Services;
using DotNetCloud.Core.Server.Supervisor;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging;
using HealthStatusCore = Microsoft.Extensions.Diagnostics.HealthChecks.HealthStatus;

namespace DotNetCloud.Core.Server.HealthChecks;

/// <summary>
/// Aggregate health check that queries every process-isolated module via gRPC
/// <c>ModuleLifecycle.HealthCheck()</c> and reports per-module status.
/// Registered in the Core Server's health check pipeline so that
/// <c>GET /api/v1/core/admin/health</c> shows health for all modules.
/// </summary>
/// <remarks>
/// Each module's health is reported as a sub-entry in the <c>Data</c> dictionary.
/// The overall status is the worst status across all modules
/// (Healthy → Degraded → Unhealthy).
/// Modules that are not running or have no endpoint are reported as Unhealthy.
/// gRPC calls are made in parallel with a per-module timeout.
/// </remarks>
internal sealed class ModulesAggregateHealthCheck : IHealthCheck
{
    /// <summary>
    /// How long a module's answer may be reused.
    /// </summary>
    /// <remarks>
    /// <c>/health/ready</c> is polled twice a second by <c>module dev</c>, and every module health
    /// check runs the module's own registered checks — a database round trip, typically. Without a
    /// cache a poll becomes load on every module; two seconds keeps a deploy's feedback loop sharp
    /// while making repeated polls nearly free. An answer is never reused across a process-state
    /// change, so "the module just stopped" is still immediate.
    /// </remarks>
    private static readonly TimeSpan HealthCacheDuration = TimeSpan.FromSeconds(2);

    private readonly IProcessSupervisor _supervisor;
    private readonly GrpcChannelManager _channelManager;
    private readonly DatabaseConnectivityState _dbState;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<ModulesAggregateHealthCheck> _logger;
    private readonly TimeSpan _startupTimeout;
    private readonly ConcurrentDictionary<string, CachedModuleHealth> _cache = new(StringComparer.Ordinal);

    /// <summary>
    /// The <c>StartedAt</c> each module had the last time it answered a health probe. A restarted
    /// process answers again, so a failure that follows is a fault rather than a slow start.
    /// </summary>
    private readonly ConcurrentDictionary<string, DateTime?> _answeredStartedAt = new(StringComparer.Ordinal);

    /// <summary>
    /// Initializes a new instance of the <see cref="ModulesAggregateHealthCheck"/> class.
    /// </summary>
    /// <param name="supervisor">The process supervisor providing module process information.</param>
    /// <param name="channelManager">The gRPC channel manager for module communication.</param>
    /// <param name="dbState">Cached database availability (drives the 503 gate and database health entry).</param>
    /// <param name="scopeFactory">Creates the scope used to read sandbox state from the database.</param>
    /// <param name="logger">Logger instance.</param>
    /// <param name="supervisorOptions">Supervisor options supplying the module startup window.</param>
    internal ModulesAggregateHealthCheck(
        IProcessSupervisor supervisor,
        GrpcChannelManager channelManager,
        DatabaseConnectivityState dbState,
        IServiceScopeFactory scopeFactory,
        ILogger<ModulesAggregateHealthCheck> logger,
        ProcessSupervisorOptions? supervisorOptions = null)
    {
        _supervisor = supervisor ?? throw new ArgumentNullException(nameof(supervisor));
        _channelManager = channelManager ?? throw new ArgumentNullException(nameof(channelManager));
        _dbState = dbState ?? throw new ArgumentNullException(nameof(dbState));
        _scopeFactory = scopeFactory ?? throw new ArgumentNullException(nameof(scopeFactory));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _startupTimeout = (supervisorOptions ?? new ProcessSupervisorOptions()).StartupTimeout;
    }

    /// <inheritdoc />
    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        var modules = _supervisor.GetAllModuleInfo()
            // A stopped handle is not a fault: it may be a module the operator disabled, or one that
            // was uninstalled (the supervisor has no remove operation). Counting it as unhealthy
            // made /health/ready return 503 until the core itself restarted.
            .Where(m => m.Status != ModuleProcessStatus.Stopped)
            .ToList();

        if (modules.Count == 0)
        {
            return HealthCheckResult.Healthy("No modules discovered or supervised yet.");
        }

        // Query each module's gRPC health endpoint in parallel, reusing an answer that is recent
        // enough and was taken while the module was in the state it is in now.
        var tasks = modules.Select(m => GetModuleHealthAsync(m, cancellationToken));
        var results = await Task.WhenAll(tasks);

        var entries = new Dictionary<string, object>();
        var overallStatus = HealthStatusCore.Healthy;
        var unhealthyDescriptions = new List<string>();
        var degradedDescriptions = new List<string>();
        var startingModules = new List<string>();
        var sandbox = await GetSandboxStatesAsync(cancellationToken);

        foreach (var result in results)
        {
            sandbox.TryGetValue(result.ModuleId, out var state);

            entries[result.ModuleId] = new
            {
                status = result.Status.ToString(),
                description = result.Description,
                moduleName = result.ModuleName,
                version = result.Version,
                processStatus = result.ProcessStatus.ToString(),
                starting = result.IsStarting,
                sandboxStatus = state?.SandboxStatus,
                trustTier = state?.TrustTier,
                dataStoreMode = state?.DataStoreMode,
            };

            if (result.IsStarting)
            {
                // A module whose endpoint is not listening yet is starting, not failing: say so
                // instead of leaking a raw socket error. Readiness stays 503 (Degraded) until the
                // module answers its first probe.
                startingModules.Add(result.ModuleId);
                if (overallStatus == HealthStatusCore.Healthy)
                {
                    overallStatus = HealthStatusCore.Degraded;
                }

                continue;
            }

            if (result.Status == HealthStatusCore.Unhealthy)
            {
                overallStatus = HealthStatusCore.Unhealthy;
                unhealthyDescriptions.Add($"Module '{result.ModuleId}' is unhealthy: {result.Description}");
            }
            else if (result.Status == HealthStatusCore.Degraded)
            {
                degradedDescriptions.Add($"Module '{result.ModuleId}' is degraded: {result.Description}");
                if (overallStatus != HealthStatusCore.Unhealthy)
                {
                    overallStatus = HealthStatusCore.Degraded;
                }
            }
        }

        // Every category is listed, worst first, so a degraded module is no longer hidden by an
        // unhealthy one simply because it happened to be evaluated later.
        var summaryParts = new List<string>();
        if (unhealthyDescriptions.Count > 0)
        {
            summaryParts.Add($"one or more unhealthy: {string.Join("; ", unhealthyDescriptions)}");
        }

        if (degradedDescriptions.Count > 0)
        {
            summaryParts.Add($"one or more degraded: {string.Join("; ", degradedDescriptions)}");
        }

        if (startingModules.Count > 0)
        {
            summaryParts.Add($"{startingModules.Count} still starting: {string.Join(", ", startingModules)}");
        }

        var overallDescription = summaryParts.Count == 0
            ? $"{results.Length} module(s) — all healthy."
            : $"{results.Length} module(s) — {string.Join("; ", summaryParts)}";

        return new HealthCheckResult(overallStatus, overallDescription, data: entries);
    }

    private async Task<ModuleHealthEntry> GetModuleHealthAsync(
        ModuleProcessInfo moduleInfo,
        CancellationToken cancellationToken)
    {
        var now = Environment.TickCount64;

        if (_cache.TryGetValue(moduleInfo.ModuleId, out var cached)
            && cached.ProcessStatus == moduleInfo.Status
            && now - cached.TakenAtMilliseconds < HealthCacheDuration.TotalMilliseconds)
        {
            return cached.Entry;
        }

        var entry = await CheckModuleHealthAsync(moduleInfo, cancellationToken).ConfigureAwait(false);
        _cache[moduleInfo.ModuleId] = new CachedModuleHealth(entry, moduleInfo.Status, now);
        return entry;
    }

    /// <summary>A module health answer and when it was taken, for <see cref="HealthCacheDuration"/>.</summary>
    /// <param name="Entry">The answer.</param>
    /// <param name="ProcessStatus">The process state the answer was taken in.</param>
    /// <param name="TakenAtMilliseconds">Monotonic timestamp from <see cref="Environment.TickCount64"/>.</param>
    private sealed record CachedModuleHealth(
        ModuleHealthEntry Entry,
        ModuleProcessStatus ProcessStatus,
        long TakenAtMilliseconds);

    private async Task<ModuleHealthEntry> CheckModuleHealthAsync(
        ModuleProcessInfo moduleInfo,
        CancellationToken cancellationToken)
    {
        // Defensive: the supervisor publishes a handle only after its process has been spawned
        // (status Running), so a Starting handle cannot be observed today. Handling it keeps the
        // message friendly should a handle ever be reported while it is being spawned.
        if (moduleInfo.Status == ModuleProcessStatus.Starting)
        {
            return CreateStartingEntry(moduleInfo);
        }

        // If the module process isn't in a running state, report unhealthy.
        if (moduleInfo.Status != ModuleProcessStatus.Running &&
            moduleInfo.Status != ModuleProcessStatus.Degraded)
        {
            return CreateUnhealthyEntry(
                moduleInfo,
                $"Process status is '{moduleInfo.Status}' — not available for health check.");
        }

        var endpoint = moduleInfo.GrpcEndpoint;
        if (string.IsNullOrEmpty(endpoint))
        {
            return CreateUnhealthyEntry(moduleInfo, "No gRPC endpoint available.");
        }

        var probe = await ModuleHealthProbe
            .ProbeAsync(_channelManager, moduleInfo.ModuleId, endpoint, cancellationToken)
            .ConfigureAwait(false);

        switch (probe.Outcome)
        {
            case ModuleProbeOutcome.Answered:
                // The module answered: any later failure is a fault, not a slow start.
                RecordAnswered(moduleInfo);
                return CreateAnsweredEntry(moduleInfo, probe);

            case ModuleProbeOutcome.TimedOut:
            case ModuleProbeOutcome.EndpointNotReady:
                // An endpoint that is not listening yet inside the startup window means the module
                // is still starting, not that it failed.
                if (IsStillStarting(moduleInfo))
                {
                    _logger.LogDebug(
                        probe.Exception,
                        "gRPC endpoint for module {ModuleId} is not ready yet (still starting)",
                        moduleInfo.ModuleId);
                    return CreateStartingEntry(moduleInfo);
                }

                _logger.LogDebug(
                    probe.Exception,
                    "gRPC health check failed for module {ModuleId}",
                    moduleInfo.ModuleId);
                return CreateUnhealthyEntry(moduleInfo, probe.Description);

            default:
                // Canceled by the caller (shutdown / aborted request), or a non-transport failure.
                _logger.LogDebug(
                    probe.Exception,
                    "gRPC health check failed for module {ModuleId}",
                    moduleInfo.ModuleId);
                return CreateUnhealthyEntry(moduleInfo, probe.Description);
        }
    }

    private ModuleHealthEntry CreateAnsweredEntry(ModuleProcessInfo moduleInfo, ModuleProbeResult probe)
    {
        var mappedStatus = probe.Status;

        // Module hosts share the single platform database. During a database outage the
        // module's process-level gRPC health would otherwise keep reporting Healthy, so
        // reflect the outage here — the supervisor aggregate then reports modules as
        // Degraded/Unhealthy until the DB recovers (matching plan §11.3).
        var databaseUnavailable = !_dbState.IsAvailable;
        if (databaseUnavailable && mappedStatus != HealthStatusCore.Unhealthy)
        {
            mappedStatus = HealthStatusCore.Degraded;
        }

        return new ModuleHealthEntry
        {
            ModuleId = moduleInfo.ModuleId,
            ModuleName = moduleInfo.ModuleName,
            Version = moduleInfo.Version,
            Status = mappedStatus,
            Description = databaseUnavailable
                ? "Database unavailable — module is degraded."
                : probe.Description,
            ProcessStatus = moduleInfo.Status
        };
    }

    /// <summary>
    /// Whether a failed probe is still inside the module's startup window, so the endpoint simply
    /// is not listening yet.
    /// </summary>
    /// <param name="moduleInfo">The module whose probe failed.</param>
    /// <returns><see langword="true"/> while the module has not answered since it started.</returns>
    private bool IsStillStarting(ModuleProcessInfo moduleInfo)
    {
        var answeredSinceStart = _answeredStartedAt.TryGetValue(moduleInfo.ModuleId, out var answeredStartedAt)
            && answeredStartedAt == moduleInfo.StartedAt;

        return ModuleStartupHealth.IsStillStarting(
            moduleInfo,
            DateTime.UtcNow,
            _startupTimeout,
            answeredSinceStart);
    }

    private void RecordAnswered(ModuleProcessInfo moduleInfo) =>
        _answeredStartedAt[moduleInfo.ModuleId] = moduleInfo.StartedAt;

    private static ModuleHealthEntry CreateUnhealthyEntry(ModuleProcessInfo moduleInfo, string description) => new()
    {
        ModuleId = moduleInfo.ModuleId,
        ModuleName = moduleInfo.ModuleName,
        Version = moduleInfo.Version,
        Status = HealthStatusCore.Unhealthy,
        Description = description,
        ProcessStatus = moduleInfo.Status
    };

    private static ModuleHealthEntry CreateStartingEntry(ModuleProcessInfo moduleInfo) => new()
    {
        ModuleId = moduleInfo.ModuleId,
        ModuleName = moduleInfo.ModuleName,
        Version = moduleInfo.Version,
        Status = HealthStatusCore.Degraded,
        IsStarting = true,
        Description = ModuleStartupHealth.StillStartingDescription,
        ProcessStatus = moduleInfo.Status
    };

    /// <summary>
    /// Reads each installed module's sandbox state so <c>/health/ready</c> explains why a module is
    /// not running (pending provisioning, provisioning error, quota suspension or legacy override).
    /// </summary>
    private async Task<IReadOnlyDictionary<string, SandboxState>> GetSandboxStatesAsync(
        CancellationToken cancellationToken)
    {
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<CoreDbContext>();

            var rows = await db.InstalledModules
                .AsNoTracking()
                .Select(m => new
                {
                    m.ModuleId,
                    SandboxStatus = m.SandboxStatus.ToString(),
                    TrustTier = m.TrustTier.ToString(),
                    DataStoreMode = m.DataStoreMode.ToString(),
                })
                .ToListAsync(cancellationToken);

            return rows.ToDictionary(
                row => row.ModuleId,
                row => new SandboxState(row.SandboxStatus, row.TrustTier, row.DataStoreMode),
                StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The sandbox columns are informational; never fail the probe because they are missing.
            _logger.LogDebug(ex, "Could not read module sandbox state for the health payload");
            return new Dictionary<string, SandboxState>(StringComparer.OrdinalIgnoreCase);
        }
    }

    private sealed record SandboxState(string SandboxStatus, string TrustTier, string DataStoreMode);

    /// <summary>
    /// Internal result record for a single module's health check.
    /// </summary>
    private sealed class ModuleHealthEntry
    {
        public required string ModuleId { get; init; }
        public required string ModuleName { get; init; }
        public required string Version { get; init; }
        public required HealthStatusCore Status { get; init; }
        public required string Description { get; init; }
        public required ModuleProcessStatus ProcessStatus { get; init; }

        /// <summary>
        /// Whether the module is inside its startup window and has not answered a probe yet.
        /// </summary>
        public bool IsStarting { get; init; }
    }
}
