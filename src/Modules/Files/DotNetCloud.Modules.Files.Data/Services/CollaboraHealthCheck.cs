using DotNetCloud.Modules.Files.Services;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace DotNetCloud.Modules.Files.Data.Services;

/// <summary>
/// Health check that verifies Collabora Online is reachable and responding to WOPI discovery.
/// </summary>
internal sealed class CollaboraHealthCheck : IHealthCheck
{
    private readonly ICollaboraDiscoveryService _discoveryService;
    private readonly ICollaboraSettingsProvider _settings;

    public CollaboraHealthCheck(
        ICollaboraDiscoveryService discoveryService,
        ICollaboraSettingsProvider settings)
    {
        _discoveryService = discoveryService;
        _settings = settings;
    }

    /// <inheritdoc />
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            // Collabora is an optional integration and several modules reuse the Files service
            // registration without configuring it. "Not configured" is not a failure — only a
            // configured server that cannot be reached is.
            var options = _settings.Current;
            if (!options.Enabled && string.IsNullOrWhiteSpace(options.ServerUrl))
            {
                return HealthCheckResult.Healthy("Collabora Online is not configured.");
            }

            var isAvailable = await _discoveryService.IsAvailableAsync(cancellationToken);

            return isAvailable
                ? HealthCheckResult.Healthy("Collabora Online is available and responding.")
                : HealthCheckResult.Degraded("Collabora Online is not available. Document editing is disabled.");
        }
        catch (Exception ex)
        {
            return HealthCheckResult.Unhealthy("Failed to check Collabora Online health.", ex);
        }
    }
}
