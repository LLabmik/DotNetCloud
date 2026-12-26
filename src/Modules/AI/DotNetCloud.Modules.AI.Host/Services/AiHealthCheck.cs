using DotNetCloud.Core.Data.Extensions;
using DotNetCloud.Modules.AI.Data;
using DotNetCloud.Modules.AI.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace DotNetCloud.Modules.AI.Host.Services;

/// <summary>
/// Health check for the AI module.
/// Verifies connectivity to the configured Ollama instance and database reachability.
/// </summary>
public sealed class AiHealthCheck : IHealthCheck
{
    /// <summary>
    /// Upper bound for the Ollama reachability probe. Must stay below the supervisor's health
    /// probe deadline (<c>ProcessSupervisorOptions.HealthCheckTimeout</c>, 5 seconds by default):
    /// when the supervisor's deadline cancels this check first, the module never gets to answer
    /// <c>Degraded</c>, and the supervisor treats the cancelled probe as a failed health check and
    /// restarts a healthy host until the restart budget is exhausted.
    /// </summary>
    public static readonly TimeSpan DefaultOllamaProbeTimeout = TimeSpan.FromSeconds(2);

    private readonly IOllamaClient _ollamaClient;
    private readonly AiDbContext _db;
    private readonly TimeSpan _ollamaProbeTimeout;

    /// <summary>
    /// Initializes a new instance of the <see cref="AiHealthCheck"/> class.
    /// </summary>
    /// <param name="ollamaClient">Client used to probe the configured Ollama instance.</param>
    /// <param name="db">Database context used for the reachability probe.</param>
    /// <param name="ollamaProbeTimeout">
    /// Optional override for the Ollama probe budget. Defaults to
    /// <see cref="DefaultOllamaProbeTimeout"/>; tests pass a short value.
    /// </param>
    public AiHealthCheck(
        IOllamaClient ollamaClient,
        AiDbContext db,
        TimeSpan? ollamaProbeTimeout = null)
    {
        _ollamaClient = ollamaClient;
        _db = db;
        _ollamaProbeTimeout = ollamaProbeTimeout ?? DefaultOllamaProbeTimeout;
    }

    /// <inheritdoc />
    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        // Database reachability probe — a dead DB degrades the module without crashing it.
        if (!await DbHealthProbe.CanConnectAsync(_db, cancellationToken).ConfigureAwait(false))
        {
            return HealthCheckResult.Unhealthy("AI module database is unreachable.");
        }

        try
        {
            // Answer before the supervisor's 5s probe deadline: a hanging Ollama must produce a
            // Degraded answer (alive process, unreachable dependency), never a timed-out probe.
            using var ollamaCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            ollamaCts.CancelAfter(_ollamaProbeTimeout);

            var isHealthy = await _ollamaClient.IsHealthyAsync(ollamaCts.Token).ConfigureAwait(false);

            return isHealthy
                ? HealthCheckResult.Healthy("Ollama instance is reachable")
                : HealthCheckResult.Degraded("Ollama instance is not reachable");
        }
        catch (Exception ex)
        {
            // Never rethrow — a probe failure must not crash the module process.
            return HealthCheckResult.Degraded(
                description: "Ollama health probe failed",
                exception: ex);
        }
    }
}
