using System.Net.Sockets;
using DotNetCloud.Core.Modules.Supervisor;
using Grpc.Core;

namespace DotNetCloud.Core.Server.HealthChecks;

/// <summary>
/// Tells a module that is still starting apart from a module that has failed.
/// </summary>
/// <remarks>
/// <para>
/// The supervisor marks a process <see cref="ModuleProcessStatus.Running"/> the moment it is spawned,
/// but the host needs a few seconds before Kestrel binds its gRPC socket. A health probe issued in that
/// window fails at the transport level ("connection refused", "cannot assign requested address", …),
/// which is expected during startup — not a fault.
/// </para>
/// <para>
/// Reporting that transient window as <c>Unhealthy</c> painted a red module into <c>/health/ready</c>
/// and the admin health page for a moment on every deploy, so it is reported as
/// <see cref="StillStartingDescription"/> instead. Readiness still answers 503 (the overall status is
/// <c>Degraded</c>) until the module answers its first probe.
/// </para>
/// </remarks>
internal static class ModuleStartupHealth
{
    /// <summary>
    /// The description shown while a module's gRPC endpoint is not accepting connections yet.
    /// </summary>
    public const string StillStartingDescription =
        "Module is still starting — its gRPC endpoint is not accepting connections yet.";

    /// <summary>
    /// Whether the module's process started so recently that an unreachable endpoint is still expected.
    /// </summary>
    /// <param name="moduleInfo">The supervised module's process snapshot.</param>
    /// <param name="utcNow">The current UTC time.</param>
    /// <param name="startupTimeout">How long a module process may take to start and answer probes.</param>
    /// <returns>
    /// <see langword="true"/> while the process is inside its startup window and has not answered a
    /// health probe since it started.
    /// </returns>
    public static bool IsWithinStartupWindow(
        ModuleProcessInfo moduleInfo,
        DateTime utcNow,
        TimeSpan startupTimeout)
    {
        ArgumentNullException.ThrowIfNull(moduleInfo);

        if (moduleInfo.StartedAt is not { } startedAt || utcNow - startedAt >= startupTimeout)
        {
            return false;
        }

        // A module that already answered a health probe in this process lifetime is running; a later
        // failure is a real fault, not a slow start.
        return moduleInfo.LastHealthCheckAt is not { } lastChecked || lastChecked < startedAt;
    }

    /// <summary>
    /// Whether a failed probe should be reported as "still starting" rather than as a fault.
    /// </summary>
    /// <param name="moduleInfo">The module whose probe failed.</param>
    /// <param name="utcNow">The current UTC time.</param>
    /// <param name="startupTimeout">How long a module process may take to start and answer probes.</param>
    /// <param name="answeredSinceStart">
    /// Whether the caller has already observed this process answer a probe. The supervisor records
    /// its own probes in <see cref="ModuleProcessInfo.LastHealthCheckAt"/>, but that cadence
    /// (<c>HealthCheckInterval</c>, after <c>StartupGracePeriod</c>) lags the health endpoints, so
    /// a caller that probes directly passes what it has seen itself.
    /// </param>
    /// <returns>
    /// <see langword="true"/> while the process is inside its startup window and has not answered
    /// a probe since it started.
    /// </returns>
    public static bool IsStillStarting(
        ModuleProcessInfo moduleInfo,
        DateTime utcNow,
        TimeSpan startupTimeout,
        bool answeredSinceStart = false)
    {
        ArgumentNullException.ThrowIfNull(moduleInfo);

        return !answeredSinceStart && IsWithinStartupWindow(moduleInfo, utcNow, startupTimeout);
    }

    /// <summary>
    /// Whether the exception means the module's endpoint is not listening yet rather than that the
    /// module answered with an error.
    /// </summary>
    /// <param name="exception">The exception a health probe failed with.</param>
    /// <returns><see langword="true"/> for transport-level failures (unavailable, refused, socket).</returns>
    public static bool LooksLikeEndpointNotReady(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);

        for (var current = exception; current is not null; current = current.InnerException)
        {
            switch (current)
            {
                case RpcException { StatusCode: StatusCode.Unavailable or StatusCode.DeadlineExceeded }:
                case HttpRequestException:
                case SocketException:
                case IOException:
                    return true;
            }
        }

        return false;
    }
}
