using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace DotNetCloud.Core.Grpc;

/// <summary>
/// Records who asked a module host to stop, so an unexplained graceful shutdown can be told apart
/// from the supervisor's own <c>ModuleLifecycle/Stop</c> call.
/// </summary>
/// <remarks>
/// <para>
/// A module host that stops for a reason nobody asked for logs the same
/// <c>Application is shutting down...</c> banner as a supervisor restart and exits with code 0, so
/// the supervisor's log cannot attribute it: the module simply stops being alive between two health
/// probes and is restarted until it runs out of attempts. This marker closes that gap — see
/// <see cref="ModuleShutdownTraceHostedService"/>.
/// </para>
/// <para>
/// Registered as a singleton in the host's container, so the lifecycle service that acknowledges a
/// supervisor stop and the hosted service that reports an unrequested one share one instance.
/// </para>
/// </remarks>
public sealed class ModuleShutdownDiagnostics
{
    private int _stopRequested;

    /// <summary>
    /// Gets a value indicating whether the supervisor asked this host to stop through the lifecycle
    /// contract.
    /// </summary>
    public bool WasStopRequestedBySupervisor => Volatile.Read(ref _stopRequested) != 0;

    /// <summary>
    /// Marks that the supervisor asked this host to stop, so the shutdown is not reported as
    /// unrequested.
    /// </summary>
    public void MarkStopRequestedBySupervisor() => Interlocked.Exchange(ref _stopRequested, 1);
}

/// <summary>
/// Reports the initiator's stack when a module host begins stopping without a supervisor
/// <c>ModuleLifecycle/Stop</c> call.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="IHostApplicationLifetime.ApplicationStopping"/> callbacks run synchronously inside
/// <see cref="IHostApplicationLifetime.StopApplication"/>, so <see cref="Environment.StackTrace"/>
/// captured here names the code that stopped the host — a background-service fault under
/// <c>BackgroundServiceExceptionBehavior.StopHost</c>, a console-lifetime signal handler, or
/// anything else that reaches the lifetime.
/// </para>
/// <para>
/// The report is a warning rather than an error: a module the platform itself stopped (a deploy, an
/// over-quota suspension, an erasure) sets the marker first and stays quiet.
/// </para>
/// </remarks>
internal sealed class ModuleShutdownTraceHostedService : IHostedService
{
    private const string ModuleIdVariable = "DOTNETCLOUD_MODULE_ID";

    private readonly IHostApplicationLifetime _lifetime;
    private readonly ModuleShutdownDiagnostics _diagnostics;
    private readonly ILogger<ModuleShutdownTraceHostedService> _logger;
    private readonly DateTimeOffset _startedAt = DateTimeOffset.UtcNow;

    private CancellationTokenRegistration _registration;

    /// <summary>Initializes a new instance of the <see cref="ModuleShutdownTraceHostedService"/> class.</summary>
    /// <param name="lifetime">The host lifetime whose stopping event is reported.</param>
    /// <param name="diagnostics">The shared marker the lifecycle service sets on a supervisor stop.</param>
    /// <param name="logger">The logger for the report.</param>
    public ModuleShutdownTraceHostedService(
        IHostApplicationLifetime lifetime,
        ModuleShutdownDiagnostics diagnostics,
        ILogger<ModuleShutdownTraceHostedService> logger)
    {
        ArgumentNullException.ThrowIfNull(lifetime);
        ArgumentNullException.ThrowIfNull(diagnostics);
        ArgumentNullException.ThrowIfNull(logger);

        _lifetime = lifetime;
        _diagnostics = diagnostics;
        _logger = logger;
    }

    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken)
    {
        _registration = _lifetime.ApplicationStopping.Register(ReportUnrequestedStop);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken)
    {
        _registration.Dispose();
        return Task.CompletedTask;
    }

    private void ReportUnrequestedStop()
    {
        if (_diagnostics.WasStopRequestedBySupervisor)
        {
            return;
        }

        _logger.LogWarning(
            "Module host {ModuleId} (PID {ProcessId}, up {Uptime}) is shutting down without a supervisor " +
            "Stop request. Initiator stack: {InitiatorStack}",
            LogSanitizer.Sanitize(Environment.GetEnvironmentVariable(ModuleIdVariable) ?? "unknown"),
            Environment.ProcessId,
            (DateTimeOffset.UtcNow - _startedAt).ToString(@"hh\:mm\:ss"),
            Environment.StackTrace);
    }
}
