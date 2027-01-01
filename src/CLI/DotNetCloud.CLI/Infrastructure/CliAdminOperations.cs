using System.Reflection;
using DotNetCloud.Admin.Operations;
using DotNetCloud.Core.Data.Context;
using DotNetCloud.Core.Modules.Store;
using Microsoft.Extensions.DependencyInjection;

namespace DotNetCloud.CLI.Infrastructure;

/// <summary>
/// Builds the shared <see cref="AdminOperationsService"/> for CLI commands from the CLI's
/// configuration and service provider.
/// </summary>
internal static class CliAdminOperations
{
    /// <summary>Creates operation options from a loaded CLI configuration.</summary>
    /// <param name="config">The loaded CLI configuration.</param>
    /// <returns>The options.</returns>
    public static AdminOperationsOptions CreateOptions(CliConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);

        var version = typeof(CliAdminOperations).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? typeof(CliAdminOperations).Assembly.GetName().Version?.ToString(3)
            ?? "unknown";
        var plusIndex = version.IndexOf('+');
        if (plusIndex > 0)
        {
            version = version[..plusIndex];
        }

        return new AdminOperationsOptions
        {
            ModulesDirectory = AdminOperationsOptions.ResolveModulesDirectory(),
            LogDirectory = config.LogDirectory,
            HttpPort = config.HttpPort,
            HttpsPort = config.HttpsPort,
            HttpsEnabled = config.EnableHttps,
            DatabaseProvider = config.DatabaseProvider,
            EnabledModules = config.EnabledModules,
            Version = version
        };
    }

    /// <summary>
    /// Creates the shared administration service for a scoped CLI provider.
    /// </summary>
    /// <param name="services">The scoped service provider.</param>
    /// <param name="config">The loaded CLI configuration.</param>
    /// <returns>The service.</returns>
    public static AdminOperationsService Create(IServiceProvider services, CliConfig config)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(config);

        return new AdminOperationsService(
            services.GetRequiredService<CoreDbContext>(),
            CreateOptions(config),
            supervisor: null,
            services.GetService<IModulePackageInstaller>(),
            services.GetService<IModuleStoreService>());
    }
}
