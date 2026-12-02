using DotNetCloud.Core.Data.Context;
using DotNetCloud.Core.Data.Extensions;
using DotNetCloud.Core.Data.Naming;
using DotNetCloud.Core.Modules;
using DotNetCloud.Core.Modules.Store;
using DotNetCloud.Core.Modules.Supervisor;
using DotNetCloud.Core.Server.Quotas;
using DotNetCloud.Core.Server.Sandbox;
using DotNetCloud.Core.Server.Services;
using DotNetCloud.ModulePackaging;
using DotNetCloud.Modules.Calendar.Data;
using DotNetCloud.Modules.Chat.Data;
using DotNetCloud.Modules.Contacts.Data;
using DotNetCloud.Modules.Files.Data;
using DotNetCloud.Modules.Music.Data;
using DotNetCloud.Modules.Notes.Data;
using DotNetCloud.Modules.Video.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.AspNetCore.DataProtection;

namespace DotNetCloud.CLI.Infrastructure;

/// <summary>
/// Builds a minimal <see cref="IServiceProvider"/> for CLI commands that need
/// database access or core services without starting the full web host.
/// </summary>
internal static class ServiceProviderFactory
{
    /// <summary>
    /// Creates a service provider configured with the database context
    /// loaded from the CLI configuration file.
    /// </summary>
    /// <returns>
    /// A configured <see cref="ServiceProvider"/>, or <see langword="null"/>
    /// if no configuration exists.
    /// </returns>
    public static ServiceProvider? CreateFromConfig()
    {
        if (!CliConfiguration.ConfigExists())
        {
            ConsoleOutput.WriteError("DotNetCloud is not configured. Run 'dotnetcloud setup' first.");
            return null;
        }

        var config = CliConfiguration.Load();
        if (string.IsNullOrWhiteSpace(config.ConnectionString))
        {
            ConsoleOutput.WriteError("No database connection string configured. Run 'dotnetcloud setup' first.");
            return null;
        }

        if (!CliConfiguration.TryResolveDatabaseProvider(config.Database.Provider, out var provider) &&
            !CliConfiguration.TryResolveDatabaseProvider(config.DatabaseProvider, out provider))
        {
            ConsoleOutput.WriteError(
                "No valid database provider configured. Run 'dotnetcloud setup' to set Database:Provider.");
            return null;
        }

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDotNetCloudDbContext(config.ConnectionString, provider);
        services.AddModuleDbContexts(provider, config.ConnectionString);
        services.AddSingleton<IModuleSchemaProvider, DbContextSchemaProvider>();

        return services.BuildServiceProvider();
    }

    /// <summary>
    /// Creates a service provider for the <c>files default-content</c> commands: database contexts
    /// plus the Files default-content services (template store, importer, reconciler, archive).
    /// </summary>
    public static ServiceProvider? CreateForFilesDefaultContent()
    {
        if (!CliConfiguration.ConfigExists())
        {
            ConsoleOutput.WriteError("DotNetCloud is not configured. Run 'dotnetcloud setup' first.");
            return null;
        }

        var config = CliConfiguration.Load();
        if (string.IsNullOrWhiteSpace(config.ConnectionString))
        {
            ConsoleOutput.WriteError("No database connection string configured. Run 'dotnetcloud setup' first.");
            return null;
        }

        if (!CliConfiguration.TryResolveDatabaseProvider(config.Database.Provider, out var provider) &&
            !CliConfiguration.TryResolveDatabaseProvider(config.DatabaseProvider, out provider))
        {
            ConsoleOutput.WriteError(
                "No valid database provider configured. Run 'dotnetcloud setup' to set Database:Provider.");
            return null;
        }

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDotNetCloudDbContext(config.ConnectionString, provider);
        services.AddModuleDbContexts(provider, config.ConnectionString);
        services.AddSingleton<IModuleSchemaProvider, DbContextSchemaProvider>();

        var dataDirectory = Environment.GetEnvironmentVariable("DOTNETCLOUD_DATA_DIR");
        if (string.IsNullOrWhiteSpace(dataDirectory))
            dataDirectory = config.DataDirectory;

        // The Files default-content store resolves its template root from DOTNETCLOUD_DATA_DIR.
        // CLI invocations are not launched by the systemd unit, so seed the variable from the
        // configured data directory; otherwise the store would fall back to the current directory.
        Environment.SetEnvironmentVariable("DOTNETCLOUD_DATA_DIR", dataDirectory);

        services.AddDefaultContentCliServices(dataDirectory);

        return services.BuildServiceProvider();
    }

    /// <summary>
    /// Creates a service provider for the <c>datastore</c> commands: the core database context plus
    /// the module data-store provisioning service.
    /// </summary>
    /// <remarks>
    /// Module connection strings are encrypted with the server's DataProtection key ring, so this
    /// factory reuses the same application name and the persisted key directory. Using a private key
    /// ring here would make every stored credential unreadable and strand the running server.
    /// </remarks>
    /// <returns>A configured <see cref="ServiceProvider"/>, or <see langword="null"/> if no configuration exists.</returns>
    public static ServiceProvider? CreateForDataStore() => CreateForModuleDataStores(configure: null);

    /// <summary>
    /// Creates a service provider for the <c>module install|rollback</c> commands: the core database
    /// context, the data-store provisioning service (so an upgrade can provision an isolated
    /// schema), the module store client and the package installer.
    /// </summary>
    /// <remarks>
    /// The CLI never spawns module processes: <see cref="OfflineModuleInstallRunner"/> records the
    /// install and lets the running server's status reconcile (<c>ProcessSupervisor:StatusReconcileInterval</c>)
    /// start the module.
    /// </remarks>
    /// <returns>A configured <see cref="ServiceProvider"/>, or <see langword="null"/> if no configuration exists.</returns>
    public static ServiceProvider? CreateForPackageInstall()
    {
        var configuration = BuildCliConfiguration();

        return CreateForModuleDataStores(services =>
        {
            services.AddOptions<ModuleStoreOptions>().Bind(configuration.GetSection(ModuleStoreOptions.SectionName));
            services.AddOptions<ProcessSupervisorOptions>().Bind(configuration.GetSection(ProcessSupervisorOptions.SectionName));
            // The CLI reads the same effective store source as the server: the admin-editable URL
            // (SystemSettings) layered over Modules:Store:IndexUrl.
            services.AddSingleton(sp => new ModuleStoreSettingsProvider(
                sp.GetRequiredService<IDbContextFactory>(),
                TimeProvider.System,
                sp.GetRequiredService<ILogger<ModuleStoreSettingsProvider>>()));
            services.AddSingleton<IModuleStoreService>(ModuleStoreServiceFactory.Create);
            services.AddSingleton<IModuleInstallRunner>(OfflineModuleInstallRunner.Instance);
            services.AddScoped<IModulePackageInstaller, ModulePackageInstaller>();
        });
    }

    /// <summary>
    /// Creates a service provider for <c>module dev</c>: the core database context plus the local
    /// dev-deploy service.
    /// </summary>
    /// <remarks>
    /// The process control is the one host-specific piece: the CLI cannot spawn a module, so it polls
    /// the running server's readiness report after writing the lifecycle state.
    /// </remarks>
    /// <param name="serverBaseUrl">The running server, for example <c>http://localhost:5080</c>.</param>
    /// <returns>A configured <see cref="ServiceProvider"/>, or <see langword="null"/> if no configuration exists.</returns>
    public static ServiceProvider? CreateForModuleDev(string serverBaseUrl)
    {
        var configuration = BuildCliConfiguration();
        var supervisor = configuration.GetSection(ProcessSupervisorOptions.SectionName)
            .Get<ProcessSupervisorOptions>() ?? new ProcessSupervisorOptions();

        // A stop waits for one reconcile pass and then for the graceful shutdown; a start waits for the
        // supervisor's startup timeout. Both get a little slack for the event loop.
        var stopTimeout = supervisor.EffectiveStatusReconcileInterval
                          + supervisor.GracefulShutdownTimeout
                          + TimeSpan.FromSeconds(15);
        var startTimeout = supervisor.StartupTimeout + TimeSpan.FromSeconds(15);

        return CreateForModuleDataStores(services =>
        {
            services.AddOptions<ProcessSupervisorOptions>()
                .Bind(configuration.GetSection(ProcessSupervisorOptions.SectionName));
            services.AddScoped<DotNetCloud.Core.Capabilities.IAuditLogger, AuditLogService>();
            services.AddSingleton<IModuleDevProcessControl>(
                new ReadinessModuleDevProcessControl(serverBaseUrl, stopTimeout, startTimeout));
            services.AddScoped<IModuleDevDeployService, ModuleDevDeployService>();
        });
    }

    /// <summary>
    /// Builds the configuration source the server uses (<c>config.json</c> plus environment
    /// variables), so the CLI and the server read the same <c>Modules:Store</c> trust settings.
    /// </summary>
    /// <returns>The configuration root.</returns>
    public static IConfigurationRoot BuildCliConfiguration()
    {
        var builder = new ConfigurationBuilder();
        var path = CliConfiguration.GetConfigFilePath();

        if (File.Exists(path))
        {
            builder.AddJsonFile(path, optional: true, reloadOnChange: false);
        }

        builder.AddEnvironmentVariables();

        return builder.Build();
    }

    /// <summary>
    /// Creates a service provider for the <c>datastore</c> commands: the core database context plus
    /// the module data-store provisioning service.
    /// </summary>
    /// <remarks>
    /// Module connection strings are encrypted with the server's DataProtection key ring, so this
    /// factory reuses the same application name and the persisted key directory. Using a private key
    /// ring here would make every stored credential unreadable and strand the running server.
    /// </remarks>
    /// <param name="configure">Optional extra registrations.</param>
    /// <returns>A configured <see cref="ServiceProvider"/>, or <see langword="null"/> if no configuration exists.</returns>
    private static ServiceProvider? CreateForModuleDataStores(Action<IServiceCollection>? configure)
    {
        if (!CliConfiguration.ConfigExists())
        {
            ConsoleOutput.WriteError("DotNetCloud is not configured. Run 'dotnetcloud setup' first.");
            return null;
        }

        var config = CliConfiguration.Load();
        if (string.IsNullOrWhiteSpace(config.ConnectionString))
        {
            ConsoleOutput.WriteError("No database connection string configured. Run 'dotnetcloud setup' first.");
            return null;
        }

        if (!CliConfiguration.TryResolveDatabaseProvider(config.Database.Provider, out var provider) &&
            !CliConfiguration.TryResolveDatabaseProvider(config.DatabaseProvider, out provider))
        {
            ConsoleOutput.WriteError(
                "No valid database provider configured. Run 'dotnetcloud setup' to set Database:Provider.");
            return null;
        }

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDotNetCloudDbContext(config.ConnectionString, provider);

        var dataDirectory = Environment.GetEnvironmentVariable("DOTNETCLOUD_DATA_DIR");
        if (string.IsNullOrWhiteSpace(dataDirectory))
            dataDirectory = config.DataDirectory;

        // Options that default under DOTNETCLOUD_DATA_DIR (the module store cache) must resolve the
        // same directory the server uses, so seed the variable the systemd unit would have provided.
        Environment.SetEnvironmentVariable("DOTNETCLOUD_DATA_DIR", dataDirectory);

        var keyRingPath = Path.Combine(dataDirectory, "data-protection-keys");
        Directory.CreateDirectory(keyRingPath);
        services.AddDataProtection()
            .SetApplicationName("DotNetCloud")
            .PersistKeysToFileSystem(new DirectoryInfo(keyRingPath));

        services.AddSingleton(new CoreDatabaseOptions(config.ConnectionString, provider));

        // The effective connection limit is supplied by the quota resolver (admin override, then
        // the Modules:Quotas policy defaults), so the CLI always matches the server.
        services.AddOptions<ModuleQuotasOptions>();
        services.AddOptions<ProcessSupervisorOptions>();
        services.AddSingleton<ModuleQuotaResolver>();

        services.AddScoped<IModuleDataStoreProvisioningService, ModuleDataStoreProvisioningService>();

        configure?.Invoke(services);

        return services.BuildServiceProvider();
    }

    /// <summary>
    /// Creates a service provider from an explicit connection string and provider (used during setup).
    /// </summary>
    public static ServiceProvider? CreateFromConnectionString(string connectionString, DatabaseProvider provider)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            return null;
        }

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDotNetCloudDbContext(connectionString, provider);
        services.AddModuleDbContexts(provider, connectionString);
        services.AddSingleton<IModuleSchemaProvider, DbContextSchemaProvider>();

        return services.BuildServiceProvider();
    }

    private static void ConfigureModuleDbContext(DbContextOptionsBuilder options, DatabaseProvider provider,
        string connectionString, string? migrationsAssembly = null)
    {
        DbResiliencePolicy.Configure(options, provider, connectionString, migrationsAssembly);
    }

    private static IServiceCollection AddModuleDbContexts(
        this IServiceCollection services, DatabaseProvider provider, string connectionString)
    {
        // Register naming strategy based on provider
        services.AddSingleton<ITableNamingStrategy>(provider == DatabaseProvider.SqlServer
            ? new SqlServerNamingStrategy()
            : new PostgreSqlNamingStrategy());

        const string CalendarMigrationsAssembly = "DotNetCloud.Modules.Calendar.Data.SqlServer";
        const string ChatMigrationsAssembly = "DotNetCloud.Modules.Chat.Data.SqlServer";
        const string ContactsMigrationsAssembly = "DotNetCloud.Modules.Contacts.Data.SqlServer";
        const string FilesMigrationsAssembly = "DotNetCloud.Modules.Files.Data.SqlServer";
        const string MusicMigrationsAssembly = "DotNetCloud.Modules.Music.Data.SqlServer";
        const string NotesMigrationsAssembly = "DotNetCloud.Modules.Notes.Data.SqlServer";
        const string VideoMigrationsAssembly = "DotNetCloud.Modules.Video.Data.SqlServer";

        services.AddDbContext<CalendarDbContext>(options =>
            ConfigureModuleDbContext(options, provider, connectionString, CalendarMigrationsAssembly));
        services.AddDbContext<ChatDbContext>(options =>
            ConfigureModuleDbContext(options, provider, connectionString, ChatMigrationsAssembly));
        services.AddDbContext<ContactsDbContext>(options =>
            ConfigureModuleDbContext(options, provider, connectionString, ContactsMigrationsAssembly));
        services.AddDbContext<FilesDbContext>(options =>
            ConfigureModuleDbContext(options, provider, connectionString, FilesMigrationsAssembly));
        services.AddDbContextFactory<MusicDbContext>(options =>
            ConfigureModuleDbContext(options, provider, connectionString, MusicMigrationsAssembly));
        services.AddDbContext<MusicDbContext>(options =>
            ConfigureModuleDbContext(options, provider, connectionString, MusicMigrationsAssembly));
        services.AddDbContext<NotesDbContext>(options =>
            ConfigureModuleDbContext(options, provider, connectionString, NotesMigrationsAssembly));
        services.AddDbContext<VideoDbContext>(options =>
            ConfigureModuleDbContext(options, provider, connectionString, VideoMigrationsAssembly));

        return services;
    }

    /// <summary>
    /// Creates a <see cref="CoreDbContext"/> from the CLI configuration.
    /// </summary>
    public static CoreDbContext? CreateDbContext()
    {
        var provider = CreateFromConfig();
        return provider?.GetService<CoreDbContext>();
    }
}
