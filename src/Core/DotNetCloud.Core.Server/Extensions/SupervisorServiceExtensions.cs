using DotNetCloud.Core.Data.Context;
using DotNetCloud.Core.Modules;
using DotNetCloud.Core.Modules.Store;
using DotNetCloud.Core.Modules.Supervisor;
using DotNetCloud.Core.Server.Grpc.Configuration;
using DotNetCloud.Core.Server.Grpc.Interceptors;
using DotNetCloud.Core.Server.Grpc.ModuleAccess;
using DotNetCloud.Core.Server.Grpc.Services;
using DotNetCloud.Core.Server.ModuleLoading;
using DotNetCloud.Core.Server.Proxy;
using DotNetCloud.Core.Server.Quotas;
using DotNetCloud.Core.Server.Sandbox;
using DotNetCloud.Core.Server.Services;
using DotNetCloud.Core.Server.Supervisor;
using DotNetCloud.Core.Services;
using DotNetCloud.ModulePackaging;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace DotNetCloud.Core.Server.Extensions;

/// <summary>
/// Extension methods for registering the process supervisor and related services.
/// </summary>
internal static class SupervisorServiceExtensions
{
    /// <summary>
    /// Adds the process supervisor and module management services to the service collection.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <param name="configureOptions">Optional action to configure supervisor options.</param>
    /// <param name="enableDetailedErrors">
    /// Whether the module-facing gRPC server should include exception details in status messages.
    /// Only valid in a development environment; production callers pass <see langword="false"/>.
    /// </param>
    /// <returns>The service collection for chaining.</returns>
    public static IServiceCollection AddProcessSupervisor(
        this IServiceCollection services,
        Action<ProcessSupervisorOptions>? configureOptions = null,
        bool enableDetailedErrors = false)
    {
        // Register options
        if (configureOptions is not null)
        {
            services.Configure(configureOptions);
        }
        else
        {
            services.AddOptions<ProcessSupervisorOptions>()
                .BindConfiguration(ProcessSupervisorOptions.SectionName);
        }

        // The reconcile interval is clamped and reported from a post-configure rather than in the
        // branch above: a post-configure runs after every Configure call, so the configureOptions
        // overload cannot bypass the floor. It runs once, on the first resolution, which is host
        // startup for the singleton supervisor.
        services.AddOptions<ProcessSupervisorOptions>()
            .PostConfigure<IHostEnvironment, ILoggerFactory>((options, environment, loggerFactory) =>
            {
                var requested = options.StatusReconcileInterval;
                var effective = options.EffectiveStatusReconcileInterval;
                options.StatusReconcileInterval = effective;

                var logger = loggerFactory.CreateLogger("DotNetCloud.Core.Server.Supervisor");

                if (effective != requested)
                {
                    logger.LogWarning(
                        "ProcessSupervisor:{Option} {Requested} is below the supported floor; using {Effective}",
                        nameof(ProcessSupervisorOptions.StatusReconcileInterval),
                        requested,
                        effective);
                }

                // A fast reconcile outside a development host is almost always a configuration
                // mistake, and it is the setting that multiplies the status query's cost.
                if (effective < TimeSpan.FromSeconds(1) && !environment.IsDevelopment())
                {
                    logger.LogWarning(
                        "ProcessSupervisor:{Option} {Effective} is below one second outside Development; " +
                        "the status query then runs on every tick, so keep Microsoft.EntityFrameworkCore at Warning or above",
                        nameof(ProcessSupervisorOptions.StatusReconcileInterval),
                        effective);
                }

                logger.LogInformation(
                    "ProcessSupervisor status reconcile interval: {Effective} (requested {Requested})",
                    effective,
                    requested);
            });

        // Register module loading services
        services.AddSingleton<ModuleDiscoveryService>();
        services.AddSingleton<ModuleManifestLoader>();
        services.AddScoped<ModuleConfigurationLoader>();

        // What each manifest declares it publishes — consulted by PublishEvent so a module can
        // only raise the events it declared (identity is the verified module on the transport).
        services.AddSingleton<IModuleManifestRegistry, ModuleManifestRegistry>();
        services.AddSingleton<IConsentScopeRegistry>(sp =>
            (IConsentScopeRegistry)sp.GetRequiredService<IModuleManifestRegistry>());

        // The manifest decides the schema mode: a v2 `dataStore: "isolated"` module self-migrates,
        // so the core's schema pass must skip it instead of running the same migrations twice.
        services.AddSingleton<IModuleDataStoreModeSource>(sp =>
            (IModuleDataStoreModeSource)sp.GetRequiredService<IModuleManifestRegistry>());

        // Register supervisor infrastructure
        services.AddSingleton<GrpcChannelManager>();
        services.AddSingleton<IModuleGrpcChannelProvider>(sp => sp.GetRequiredService<GrpcChannelManager>());
        services.AddSingleton<ResourceLimiter>();

        // Core↔module transport (Modules:Transport). Resolved exactly once so the supervisor, the
        // gRPC channel manager, the REST proxy and the endpoint provider can never disagree.
        services.AddOptions<ModuleTransportOptions>().BindConfiguration(ModuleTransportOptions.SectionName);
        services.AddSingleton(sp => ModuleTransportSelection.Resolve(
            sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<ModuleTransportOptions>>().Value,
            sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<ProcessSupervisorOptions>>().Value));
        services.AddSingleton(sp => ModuleEndpointAllocator.FromSelection(
            sp.GetRequiredService<ModuleTransportSelection>(),
            sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<ProcessSupervisorOptions>>().Value,
            DotNetCloud.Core.Server.Sandbox.ModuleSandboxLayout.GetDataRoot()));
        services.AddSingleton<ModuleHttpInvokerCache>();

        // Per-module resource quota policy (Modules:Quotas) and the single resolver used by the
        // supervisor, the provisioning service and the admin surface.
        services.AddOptions<ModuleQuotasOptions>().BindConfiguration(ModuleQuotasOptions.SectionName);
        services.AddSingleton<ModuleQuotaResolver>();

        // Per-module API rate limits: quotas are cached (the hot path never hits the database) and
        // consumed through fixed one-minute windows keyed by module id and category.
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<ModuleQuotaCache>();
        services.AddSingleton<ModuleRateLimiter>();
        services.AddSingleton<ModuleRateLimitInterceptor>();

        // Anonymous module share links: per-share rate limiter plus the core-owned token service.
        services.AddSingleton(sp => new ModuleShareLinkRateLimiter(
            sp.GetService<Configuration.RateLimitingOptions>() ?? new Configuration.RateLimitingOptions(),
            sp.GetService<TimeProvider>() ?? TimeProvider.System));
        services.AddSingleton<DotNetCloud.Core.Modules.ShareLinks.IModuleShareLinkService, ModuleShareLinkService>();
        services.AddScoped<DotNetCloud.Core.Modules.Ui.IDirectEditingLinkResolver, DirectEditingLinkResolver>();

        // Measured data-store/data-directory usage with QuotaExceeded suspension (F10).
        services.AddSingleton<ModuleUsageMeasurer>();
        services.AddHostedService<ModuleUsageMonitor>();

        // Per-module credentials minted by the supervisor at launch and required on every
        // capability call (binds module-id to a secret only the core hands out).
        services.AddSingleton<ModuleCredentialStore>();

        // Signing key for end-user assertions. Modules get only the public half.
        services.AddSingleton<ModuleAssertionKeyRing>();

        // Short-lived per-frame ticket: a sandboxed (opaque-origin) module UI can never send the
        // SameSite session cookie, so the frame carries its own credential instead.
        services.AddSingleton<ModuleFrameTicketService>();
        services.AddSingleton<IModuleFrameTickets>(sp => sp.GetRequiredService<ModuleFrameTicketService>());

        // Sandboxed module data stores (scoped schema + principal, encrypted connection string).
        services.AddSingleton<IModuleDataStoreProvisioningService, ModuleDataStoreProvisioningService>();

        // Secret module settings (an API key, a provider token) are encrypted before they are stored
        // and never returned by a listing. Registered here because the core DataProtection key ring
        // is configured by the server host, not by the data project.
        services.AddSingleton<IModuleSettingCipher, ModuleSettingCipher>();

        // Module store client + package installer (B3). A local feed directory or an explicit
        // .dncpkg file by default; setting Modules:Store:IndexUrl switches the client to the remote
        // signed index (module store) without changing the installer or the admin API. The provider
        // fixes the effective store index URL to the official module store; the SystemSettings row
        // is read-only and previously stored values never take effect.
        services.AddOptions<ModuleStoreOptions>()
            .BindConfiguration(ModuleStoreOptions.SectionName)
            // Run the pin check once at startup: a mistyped pin otherwise only shows up as a
            // generic "signature does not verify" on the first store operation (S-10).
            .ValidateOnStart();
        // Validate the pinned keys once at startup: a truncated or mistyped base64 pin otherwise
        // fails closed with a generic "signature does not verify" message (S-10).
        services.AddSingleton<IValidateOptions<ModuleStoreOptions>, ModuleStoreOptionsValidator>();
        services.AddHttpClient();
        services.AddSingleton<ModuleStoreSettingsProvider>();
        services.AddSingleton<IModuleStoreService>(ModuleStoreServiceFactory.Create);
        services.AddSingleton<IModuleInstallRunner, SupervisorModuleInstallRunner>();
        services.AddScoped<IModulePackageInstaller, ModulePackageInstaller>();

        // Upgrade path (§9): adopt already-installed modules' core-managed schemas before the
        // supervisor spawns anything. Registered before the supervisor so StartAsync completes first.
        services.AddSingleton<ModuleAdoptionService>();
        services.AddHostedService<ModuleSandboxMigrationHostedService>();

        // Upgrade path for converted modules' administrator settings: copy them from SystemSettings
        // into the module settings plane the sandboxed module actually reads, then drop the stale
        // rows so there is one source of truth. Runs after adoption, before the supervisor.
        services.AddHostedService<ModuleSettingsPlaneMigrationHostedService>();

        // Register gRPC interceptors
        services.AddSingleton<ICallerIdentityResolver, CallerIdentityResolver>();
        services.AddSingleton<AuthenticationInterceptor>();
        services.AddSingleton<CallerContextInterceptor>();

        // Access evaluation owns the grant/capability decision; the interceptor is a thin adapter
        // so the internal REST facade can reuse the same policy.
        services.AddSingleton<IModuleAccessEvaluator, ModuleAccessEvaluator>();
        services.AddSingleton<ModuleAccessInterceptor>();
        services.AddSingleton<TracingInterceptor>();
        services.AddSingleton<ErrorHandlingInterceptor>();
        services.AddSingleton<LoggingInterceptor>();

        // Register gRPC services
        services.AddSingleton<CoreCapabilitiesServiceImpl>();

        // Canonical module API: adapts every RPC onto the legacy capability handlers so both
        // surfaces share one code path and one grant check.
        services.AddSingleton<ModuleHealthRegistry>();
        services.AddSingleton<ModuleApiV1Service>();
        services.AddSingleton<TokenIntrospectionServiceImpl>();

        // IAdminOperations: the allowlisted administration operations the AI module runs on behalf
        // of an administrator. Registered beside the module API because the RPC handler is the gate
        // (capability grant + Administrator role + audit); this service only executes.
        // The log directory comes from the same Serilog file path the core writes, resolved the
        // same way (relative to the process working directory) — not from AppContext.BaseDirectory,
        // which can differ when the service manager picks another working directory.
        services.AddSingleton<DotNetCloud.Admin.Operations.IAdminOperationsService>(provider =>
        {
            var serilogOptions = new DotNetCloud.Core.ServiceDefaults.Logging.SerilogOptions();
            provider.GetService<IConfiguration>()?.GetSection("Serilog").Bind(serilogOptions);

            var options = new DotNetCloud.Admin.Operations.AdminOperationsOptions
            {
                LogDirectory = Path.GetDirectoryName(Path.GetFullPath(serilogOptions.FilePath)),
            };

            return new DotNetCloud.Admin.Operations.AdminOperationsService(
                provider.GetRequiredService<IServiceScopeFactory>(),
                provider.GetRequiredService<ILogger<DotNetCloud.Admin.Operations.AdminOperationsService>>(),
                options);
        });

        // IFileDirectory / IFileWriter: the core brokers a module's file request to the Files module
        // on the acting user's behalf. Registered beside the API because both the gRPC service and
        // the REST facade call it.
        services.AddSingleton<Services.ModuleFileAccessService>();

        // IMediaLibrary: per-user source settings plus core-side scans, so a sandboxed media module
        // can keep its Library Settings page without touching Files or the settings store directly.
        services.AddSingleton<Services.MediaLibraryScanCoordinator>();
        services.AddSingleton<Services.ModuleMediaLibraryService>();

        // Internal JSON facade for module backends without a gRPC client. It reuses the same
        // interceptors (credential, caller context, rate limit, capability) as the gRPC listener.
        services.AddSingleton<Rest.ModuleRestApiService>();

        // Register process supervisor as both IProcessSupervisor and IHostedService
        services.AddSingleton<ProcessSupervisor>();
        services.AddSingleton<IProcessSupervisor>(sp => sp.GetRequiredService<ProcessSupervisor>());
        services.AddHostedService(sp => sp.GetRequiredService<ProcessSupervisor>());

        // Register admin module management service
        services.AddScoped<IAdminModuleService, AdminModuleService>();

        // Register gRPC server
        services.AddGrpc(options =>
        {
            options.MaxReceiveMessageSize = 16 * 1024 * 1024; // 16 MB
            options.MaxSendMessageSize = 16 * 1024 * 1024; // 16 MB

            // Exception details leak stack traces and internal paths to module processes. Only a
            // development host may return them; production relies on ErrorHandlingInterceptor.
            options.EnableDetailedErrors = enableDetailedErrors;

            // Add interceptors in order
            options.Interceptors.Add<LoggingInterceptor>();
            options.Interceptors.Add<AuthenticationInterceptor>();
            options.Interceptors.Add<CallerContextInterceptor>();
            options.Interceptors.Add<ModuleRateLimitInterceptor>();
            options.Interceptors.Add<ModuleAccessInterceptor>();
            options.Interceptors.Add<TracingInterceptor>();
            options.Interceptors.Add<ErrorHandlingInterceptor>();
        });

        return services;
    }

    /// <summary>
    /// Configures the gRPC server endpoint for module communication.
    /// </summary>
    /// <param name="builder">The web application builder.</param>
    public static void ConfigureGrpcForModules(this WebApplicationBuilder builder)
    {
        var options = builder.Configuration
            .GetSection(ProcessSupervisorOptions.SectionName)
            .Get<ProcessSupervisorOptions>() ?? new ProcessSupervisorOptions();

        // The module transport is selected once from Modules:Transport (see ModuleTransportSelection).
        // Do not hard-code PreferTcpTransport here — that is what made sockets impossible to use.
        GrpcServerConfiguration.ConfigureCoreGrpcEndpoint(builder, options);
    }

    /// <summary>
    /// Maps gRPC services for module communication.
    /// </summary>
    /// <param name="app">The web application.</param>
    /// <returns>The web application for chaining.</returns>
    public static WebApplication MapModuleGrpcServices(this WebApplication app)
    {
        app.MapGrpcService<CoreCapabilitiesServiceImpl>();
        app.MapGrpcService<ModuleApiV1Service>();
        app.MapGrpcService<TokenIntrospectionServiceImpl>();
        return app;
    }
}
