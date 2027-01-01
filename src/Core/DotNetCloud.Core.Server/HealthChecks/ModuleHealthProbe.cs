using DotNetCloud.Core.Grpc.Lifecycle;
using DotNetCloud.Core.Server.Supervisor;
using Grpc.Core;
using HealthStatusCore = Microsoft.Extensions.Diagnostics.HealthChecks.HealthStatus;
using HealthStatusGrpc = DotNetCloud.Core.Grpc.Lifecycle.HealthStatus;

namespace DotNetCloud.Core.Server.HealthChecks;

/// <summary>
/// How a single module gRPC health probe ended.
/// </summary>
internal enum ModuleProbeOutcome
{
    /// <summary>The module answered the health RPC.</summary>
    Answered,

    /// <summary>
    /// The transport could not reach the endpoint — the module's socket is not listening yet, or
    /// the process is gone.
    /// </summary>
    EndpointNotReady,

    /// <summary>The probe deadline expired before the module answered.</summary>
    TimedOut,

    /// <summary>The caller's cancellation token fired (shutdown or an aborted request).</summary>
    Canceled,

    /// <summary>The probe failed for a reason that is not a transport failure.</summary>
    Failed,
}

/// <summary>
/// The result of a single module gRPC health probe.
/// </summary>
/// <param name="Outcome">How the probe ended.</param>
/// <param name="Status">The mapped health status (only meaningful when <paramref name="Outcome"/> is <see cref="ModuleProbeOutcome.Answered"/>).</param>
/// <param name="Description">The module's own description, or the failure text to report.</param>
/// <param name="Exception">The exception when the probe did not answer, otherwise <see langword="null"/>.</param>
internal sealed record ModuleProbeResult(
    ModuleProbeOutcome Outcome,
    HealthStatusCore Status,
    string Description,
    Exception? Exception);

/// <summary>
/// Performs the <c>ModuleLifecycle.HealthCheck</c> RPC that the health endpoints report on, so the
/// aggregate readiness check and the admin health endpoint classify a probe the same way.
/// </summary>
internal static class ModuleHealthProbe
{
    /// <summary>
    /// The per-module probe deadline both health surfaces use.
    /// </summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Probes a module's gRPC health endpoint.
    /// </summary>
    /// <param name="channelProvider">The gRPC channel provider (carries the supervisor-issued module credential).</param>
    /// <param name="moduleId">The module identifier.</param>
    /// <param name="endpoint">The module's gRPC endpoint.</param>
    /// <param name="cancellationToken">Optional cancellation token (request aborted / shutdown).</param>
    /// <returns>The classified probe result.</returns>
    public static async Task<ModuleProbeResult> ProbeAsync(
        IModuleGrpcChannelProvider channelProvider,
        string moduleId,
        string endpoint,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var channel = channelProvider.GetOrCreateChannel(moduleId, endpoint);
            var client = new ModuleLifecycle.ModuleLifecycleClient(channel);
            var callOptions = new CallOptions(
                deadline: DateTime.UtcNow.Add(Timeout),
                cancellationToken: cancellationToken);

            var response = await client.HealthCheckAsync(new HealthCheckRequest(), callOptions).ConfigureAwait(false);

            var status = response.Status switch
            {
                HealthStatusGrpc.Healthy => HealthStatusCore.Healthy,
                HealthStatusGrpc.Degraded => HealthStatusCore.Degraded,
                _ => HealthStatusCore.Unhealthy,
            };

            var description = string.IsNullOrEmpty(response.Description)
                ? $"gRPC health check returned {response.Status}"
                : response.Description;

            return new ModuleProbeResult(ModuleProbeOutcome.Answered, status, description, null);
        }
        catch (OperationCanceledException ex) when (cancellationToken.IsCancellationRequested)
        {
            return new ModuleProbeResult(
                ModuleProbeOutcome.Canceled,
                HealthStatusCore.Unhealthy,
                "gRPC health check was cancelled.",
                ex);
        }
        catch (OperationCanceledException ex)
        {
            return new ModuleProbeResult(
                ModuleProbeOutcome.TimedOut,
                HealthStatusCore.Unhealthy,
                "gRPC health check timed out.",
                ex);
        }
        catch (Exception ex) when (ModuleStartupHealth.LooksLikeEndpointNotReady(ex))
        {
            return new ModuleProbeResult(
                ModuleProbeOutcome.EndpointNotReady,
                HealthStatusCore.Unhealthy,
                $"gRPC health check failed: {ex.Message}",
                ex);
        }
        catch (Exception ex)
        {
            return new ModuleProbeResult(
                ModuleProbeOutcome.Failed,
                HealthStatusCore.Unhealthy,
                $"gRPC health check failed: {ex.Message}",
                ex);
        }
    }
}
