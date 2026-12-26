namespace DotNetCloud.Core.Modules.Supervisor;

/// <summary>
/// Configuration options for the process supervisor.
/// </summary>
/// <remarks>
/// These options control how the supervisor manages module processes, including
/// health check intervals, shutdown timeouts, and default restart policies.
/// Bind from <c>appsettings.json</c> section <c>"ProcessSupervisor"</c>.
/// </remarks>
public sealed class ProcessSupervisorOptions
{
    /// <summary>
    /// The configuration section name in appsettings.json.
    /// </summary>
    public const string SectionName = "ProcessSupervisor";

    /// <summary>
    /// The directory where module binaries are discovered.
    /// Defaults to <c>"modules"</c> relative to the application root.
    /// </summary>
    public string ModulesDirectory { get; set; } = "modules";

    /// <summary>
    /// Interval between health check probes for each module.
    /// Default: 15 seconds.
    /// </summary>
    public TimeSpan HealthCheckInterval { get; set; } = TimeSpan.FromSeconds(15);

    /// <summary>
    /// The lowest accepted <see cref="StatusReconcileInterval"/>. Lower values are raised to it.
    /// </summary>
    public static TimeSpan MinimumStatusReconcileInterval { get; } = TimeSpan.FromMilliseconds(250);

    /// <summary>
    /// How often the supervisor applies lifecycle changes requested through the database
    /// (<c>dotnetcloud module start|stop|restart</c> only write a status row) to the live
    /// processes. This interval is the latency an operator sees between such a command and the
    /// module process leaving or entering the running state.
    /// Default: 30 seconds.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A dedicated loop consumes this value: it is independent of
    /// <see cref="HealthCheckInterval"/>, so lowering it makes lifecycle changes apply sooner
    /// without probing every module more often.
    /// </para>
    /// <para>
    /// Values below <see cref="MinimumStatusReconcileInterval"/> are raised to that floor, so a
    /// bad value cannot turn the status query into a busy loop.
    /// </para>
    /// <para>
    /// A sub-five-second interval only makes sense while <c>Microsoft.EntityFrameworkCore</c> logs
    /// at <c>Warning</c> or above. <c>SerilogConfiguration</c> applies that override, so a
    /// one-second reconcile is silent by default; a developer who raises that category to
    /// <c>Information</c> gets one <c>Database.Command</c> line per tick instead.
    /// </para>
    /// </remarks>
    public TimeSpan StatusReconcileInterval { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Gets <see cref="StatusReconcileInterval"/> with
    /// <see cref="MinimumStatusReconcileInterval"/> applied, which is the interval the supervisor
    /// and the CLI report.
    /// </summary>
    public TimeSpan EffectiveStatusReconcileInterval =>
        StatusReconcileInterval < MinimumStatusReconcileInterval
            ? MinimumStatusReconcileInterval
            : StatusReconcileInterval;

    /// <summary>
    /// Maximum time to wait for a health check response before treating the probe as timed out.
    /// A timed-out probe leaves the process running and does not count toward
    /// <see cref="UnhealthyThreshold"/>; only an <c>Unhealthy</c> answer or an unreachable host
    /// does. Health checks that probe slow dependencies must therefore answer inside this budget
    /// (for example the AI module's Ollama probe is capped below it).
    /// Default: 5 seconds.
    /// </summary>
    public TimeSpan HealthCheckTimeout { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Number of consecutive failed health probes (unreachable or reported <c>Unhealthy</c>)
    /// before restarting a module. A module that reports <c>Degraded</c> or whose probe times out
    /// is alive and never counts toward this threshold.
    /// Default: 3.
    /// </summary>
    public int UnhealthyThreshold { get; set; } = 3;

    /// <summary>
    /// Maximum time to wait for a module to shut down gracefully before force-killing.
    /// Default: 10 seconds.
    /// </summary>
    /// <remarks>
    /// A module that acknowledges the Stop RPC but never exits used to hold the supervisor for the
    /// full 30-second default, which made an install or <c>module restart</c> look hung and left the
    /// old binaries running if the service was restarted in that window. Ten seconds is still ample
    /// for in-flight requests to drain and bounds the worst case deterministically.
    /// </remarks>
    public TimeSpan GracefulShutdownTimeout { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Maximum time to wait for a module process to start and respond to health checks.
    /// Default: 60 seconds.
    /// </summary>
    public TimeSpan StartupTimeout { get; set; } = TimeSpan.FromSeconds(60);

    /// <summary>
    /// Grace period after a module process starts during which health check failures
    /// are suppressed. This prevents false unhealthy reports while the module's gRPC
    /// endpoint is still initializing.
    /// Default: 10 seconds.
    /// </summary>
    public TimeSpan StartupGracePeriod { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Default restart policy for modules that don't specify one.
    /// Default: <see cref="RestartPolicy.ExponentialBackoff"/>.
    /// </summary>
    public RestartPolicy DefaultRestartPolicy { get; set; } = RestartPolicy.ExponentialBackoff;

    /// <summary>
    /// Maximum number of restart attempts before switching to alert-only mode.
    /// Default: 5.
    /// </summary>
    public int MaxRestartAttempts { get; set; } = 5;

    /// <summary>
    /// Initial delay before the first restart attempt (for exponential backoff).
    /// Default: 1 second.
    /// </summary>
    public TimeSpan InitialRestartDelay { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>
    /// Maximum delay between restart attempts (cap for exponential backoff).
    /// Default: 5 minutes.
    /// </summary>
    public TimeSpan MaxRestartDelay { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>
    /// Duration a module must run successfully before its restart counter resets.
    /// Default: 5 minutes.
    /// </summary>
    public TimeSpan RestartCounterResetPeriod { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>
    /// Whether to enable resource limiting (cgroups on Linux, Job Objects on Windows).
    /// Default: true.
    /// </summary>
    public bool EnableResourceLimits { get; set; } = true;

    /// <summary>
    /// Default memory limit per module in megabytes. 0 means no limit.
    /// Default: 512 MB.
    /// </summary>
    public int DefaultMemoryLimitMb { get; set; } = 512;

    /// <summary>
    /// The base directory for Unix domain sockets (Linux only).
    /// Default: <c>/run/dotnetcloud</c>.
    /// </summary>
    /// <remarks>
    /// Superseded by <see cref="ModuleTransportOptions.UnixSocketDirectory"/>: module sockets now
    /// live in each module's own runtime directory
    /// (<c>&lt;dataDir&gt;/modules/&lt;moduleId&gt;/run/module.sock</c>). This value is kept for
    /// configuration compatibility.
    /// </remarks>
    public string UnixSocketDirectory { get; set; } = "/run/dotnetcloud";

    /// <summary>
    /// The named pipe prefix for Windows IPC.
    /// Default: <c>dotnetcloud</c> (results in pipes like <c>\\.\pipe\dotnetcloud-files</c>).
    /// </summary>
    /// <remarks>
    /// Superseded by <see cref="ModuleTransportOptions.NamedPipePrefix"/>.
    /// </remarks>
    public string NamedPipePrefix { get; set; } = "dotnetcloud";

    /// <summary>
    /// TCP port range start for fallback transport (Docker/Kubernetes).
    /// Default: 50100 (reserved for core gRPC server).
    /// </summary>
    public int TcpPortRangeStart { get; set; } = 50100;

    /// <summary>
    /// TCP port range end for fallback transport (Docker/Kubernetes).
    /// Default: 50500 (400 ports for module hosts).
    /// </summary>
    public int TcpPortRangeEnd { get; set; } = 50500;

    /// <summary>
    /// Forces loopback TCP for module endpoints, overriding <see cref="ModuleTransportOptions.Transport"/>
    /// when it is left at <see cref="ModuleTransportMode.Auto"/>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Retained as the legacy opt-in for deployments that cannot share a socket path between the
    /// core and its module processes. Prefer <c>Modules:Transport=Tcp</c>, which is the documented
    /// switch; this flag exists so existing configuration keeps working and so a regression test
    /// can prove that setting it to <see langword="false"/> is actually honoured.
    /// </para>
    /// <para>Default: <see langword="false"/> — sockets/pipes are used where available.</para>
    /// </remarks>
    public bool PreferTcpTransport { get; set; }

    /// <summary>
    /// Allows product-shipped non-required modules that still use a version 1 manifest to keep
    /// receiving the shared <c>config.json</c> and data directory while they are migrated to the
    /// sandboxed model.
    /// </summary>
    /// <remarks>
    /// <para>
    /// This is a transition control only. It never applies to store-tier or unverified packages,
    /// it is audit-logged by the caller, and it is removed as a 1.0 release criterion. Sandboxed
    /// (version 2) modules never use it.
    /// </para>
    /// <para>Default: <see langword="true"/> for the 0.7.x transition releases.</para>
    /// </remarks>
    public bool AllowLegacyAccess { get; set; } = true;
}
