using System.Collections.Concurrent;
using DotNetCloud.Core.Data.Context;
using DotNetCloud.Core.Grpc.Lifecycle;
using DotNetCloud.Core.Modules.Supervisor;
using DotNetCloud.Core.Server.Services;
using DotNetCloud.Core.Server.Supervisor;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging;
using HealthStatusGrpc = DotNetCloud.Core.Grpc.Lifecycle.HealthStatus;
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
    private readonly ConcurrentDictionary<string, CachedModuleHealth> _cache = new(StringComparer.Ordinal);

    /// <summary>
    /// Initializes a new instance of the <see cref="ModulesAggregateHealthCheck"/> class.
    /// </summary>
    /// <param name="supervisor">The process supervisor providing module process information.</param>
    /// <param name="channelManager">The gRPC channel manager for module communication.</param>
    /// <param name="dbState">Cached database availability (drives the 503 gate and database health entry).</param>
    /// <param name="scopeFactory">Creates the scope used to read sandbox state from the database.</param>
    /// <param name="logger">Logger instance.</param>
    internal ModulesAggregateHealthCheck(
        IProcessSupervisor supervisor,
        GrpcChannelManager channelManager,
        DatabaseConnectivityState dbState,
        IServiceScopeFactory scopeFactory,
        ILogger<ModulesAggregateHealthCheck> logger)
    {
        _supervisor = supervisor ?? throw new ArgumentNullException(nameof(supervisor));
        _channelManager = channelManager ?? throw new ArgumentNullException(nameof(channelManager));
        _dbState = dbState ?? throw new ArgumentNullException(nameof(dbState));
        _scopeFactory = scopeFactory ?? throw new ArgumentNullException(nameof(scopeFactory));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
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
        var descriptions = new List<string>();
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
                sandboxStatus = state?.SandboxStatus,
                trustTier = state?.TrustTier,
                dataStoreMode = state?.DataStoreMode,
            };

            if (result.Status == HealthStatusCore.Unhealthy)
            {
                overallStatus = HealthStatusCore.Unhealthy;
                descriptions.Add($"Module '{result.ModuleId}' is unhealthy: {result.Description}");
            }
            else if (result.Status == HealthStatusCore.Degraded && overallStatus != HealthStatusCore.Unhealthy)
            {
                overallStatus = HealthStatusCore.Degraded;
                descriptions.Add($"Module '{result.ModuleId}' is degraded: {result.Description}");
            }
        }

        var overallDescription = overallStatus switch
        {
            HealthStatusCore.Healthy => $"{results.Length} module(s) — all healthy.",
            HealthStatusCore.Degraded => $"{results.Length} module(s) — one or more degraded: {string.Join("; ", descriptions)}",
            HealthStatusCore.Unhealthy => $"{results.Length} module(s) — one or more unhealthy: {string.Join("; ", descriptions)}",
            _ => $"{results.Length} module(s) — status unknown."
        };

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
        var moduleId = moduleInfo.ModuleId;
        var moduleName = moduleInfo.ModuleName;

        // If the module process isn't in a running state, report unhealthy.
        if (moduleInfo.Status != ModuleProcessStatus.Running &&
            moduleInfo.Status != ModuleProcessStatus.Degraded)
        {
            return new ModuleHealthEntry
            {
                ModuleId = moduleId,
                ModuleName = moduleName,
                Version = moduleInfo.Version,
                Status = HealthStatusCore.Unhealthy,
                Description = $"Process status is '{moduleInfo.Status}' — not available for health check.",
                ProcessStatus = moduleInfo.Status
            };
        }

        var endpoint = moduleInfo.GrpcEndpoint;
        if (string.IsNullOrEmpty(endpoint))
        {
            return new ModuleHealthEntry
            {
                ModuleId = moduleId,
                ModuleName = moduleName,
                Version = moduleInfo.Version,
                Status = HealthStatusCore.Unhealthy,
                Description = "No gRPC endpoint available.",
                ProcessStatus = moduleInfo.Status
            };
        }

        try
        {
            var channel = _channelManager.GetOrCreateChannel(moduleId, endpoint);
            var client = new ModuleLifecycle.ModuleLifecycleClient(channel);
            var callOptions = _channelManager.GetCallOptions(
                timeout: TimeSpan.FromSeconds(5),
                cancellationToken: cancellationToken);

            var response = await client.HealthCheckAsync(new HealthCheckRequest(), callOptions);

            var mappedStatus = response.Status switch
            {
                HealthStatusGrpc.Healthy => HealthStatusCore.Healthy,
                HealthStatusGrpc.Degraded => HealthStatusCore.Degraded,
                _ => HealthStatusCore.Unhealthy
            };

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
                ModuleId = moduleId,
                ModuleName = moduleName,
                Version = moduleInfo.Version,
                Status = mappedStatus,
                Description = databaseUnavailable
                    ? "Database unavailable — module is degraded."
                    : (string.IsNullOrEmpty(response.Description)
                        ? $"gRPC health check returned {response.Status}"
                        : response.Description),
                ProcessStatus = moduleInfo.Status
            };
        }
        catch (OperationCanceledException)
        {
            return new ModuleHealthEntry
            {
                ModuleId = moduleId,
                ModuleName = moduleName,
                Version = moduleInfo.Version,
                Status = HealthStatusCore.Unhealthy,
                Description = "gRPC health check timed out.",
                ProcessStatus = moduleInfo.Status
            };
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "gRPC health check failed for module {ModuleId}", moduleId);
            return new ModuleHealthEntry
            {
                ModuleId = moduleId,
                ModuleName = moduleName,
                Version = moduleInfo.Version,
                Status = HealthStatusCore.Unhealthy,
                Description = $"gRPC health check failed: {ex.Message}",
                ProcessStatus = moduleInfo.Status
            };
        }
    }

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
    }
}
