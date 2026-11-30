using DotNetCloud.Core.Events;
using Microsoft.Extensions.DependencyInjection;

namespace DotNetCloud.Modules.Example.Host.Services;

/// <summary>
/// Host registrations for the Example module process.
/// </summary>
public static class HostServiceCollectionExtensions
{
    /// <summary>
    /// Registers the in-process event bus the module resolves in <c>InitializeAsync</c>.
    /// </summary>
    /// <param name="services">The host's service collection.</param>
    /// <returns>The same collection, for chaining.</returns>
    /// <remarks>
    /// The supervisor's lifecycle handshake calls <c>Initialize</c> on every host it spawns. A host
    /// that does not register <see cref="IEventBus"/> fails that call and never becomes Healthy.
    /// </remarks>
    public static IServiceCollection AddInProcessEventBus(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddSingleton<IEventBus, InProcessEventBus>();
        return services;
    }
}
