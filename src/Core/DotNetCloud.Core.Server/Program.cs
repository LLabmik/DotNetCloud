using System.Security.Claims;
using DotNetCloud.Core.Auth.Extensions;
using DotNetCloud.Core.Auth.Services;
using DotNetCloud.Core.Data.Context;
using DotNetCloud.Core.Data.Services;
using DotNetCloud.Core.Data.Extensions;
using DotNetCloud.Core.Data.Naming;
using DotNetCloud.Core.Data.Initialization;
using DotNetCloud.Core.Localization;
using DotNetCloud.Core.Modules;
using DotNetCloud.Core.Modules.Supervisor;
using DotNetCloud.Core.Search;
using DotNetCloud.Core.Security;
using DotNetCloud.Core.Server.AdminCli;
using DotNetCloud.Core.Server.Configuration;
using DotNetCloud.Core.Server.Extensions;
using DotNetCloud.Core.Server.Grpc.Services;
using DotNetCloud.Core.Server.HealthChecks;
using DotNetCloud.Core.Server.Initialization;
using DotNetCloud.Core.Server.Middleware;
using DotNetCloud.Core.Server.RealTime;
using DotNetCloud.Core.Server.Services;
using DotNetCloud.Core.ServiceDefaults.Extensions;
using DotNetCloud.Core.ServiceDefaults.HealthChecks;
using DotNetCloud.Core.ServiceDefaults.Middleware;
using DotNetCloud.Core.ServiceDefaults.Telemetry;
using DotNetCloud.Core.Events;
using DotNetCloud.Core.Services;
using DotNetCloud.Modules.Files.Services;
using DotNetCloud.Modules.Notes.Data;
using DotNetCloud.Modules.Music.Data;
using DotNetCloud.Modules.Video.Data;
using DotNetCloud.Modules.Chat.Data;
using DotNetCloud.Modules.Chat.Data.Services;
using DotNetCloud.Modules.Chat.Services;
using DotNetCloud.Modules.Calendar.Data;
using DotNetCloud.Modules.Contacts.Data;
using DotNetCloud.Modules.Files.Data;
using DotNetCloud.UI.Web.Client.Services;
using DotNetCloud.UI.Web.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.ResponseCompression;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting.WindowsServices;
using Microsoft.Extensions.Options;
using System.Net.Http;
using System.Net.Security;
using System.Reflection;
using Yarp.ReverseProxy.Forwarder;

namespace DotNetCloud.Core.Server;

/// <summary>
/// Entry point for the DotNetCloud Core Server application.
/// </summary>
public class Program
{
    /// <summary>
    /// Application entry point.
    /// </summary>
    public static async Task Main(string[] args)
    {
        // Resolve static assets from the deployed server directory even when launched
        // by a service manager with a different working directory.
        var appBasePath = AppContext.BaseDirectory;
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            Args = args,
            ContentRootPath = appBasePath,
            WebRootPath = Path.Combine(appBasePath, "wwwroot")
        });

        // Load CLI config.json from DOTNETCLOUD_CONFIG_DIR as an additional
        // configuration source. This is the single source of truth for the
        // database connection string, shared with the CLI.
        var configDir = Environment.GetEnvironmentVariable("DOTNETCLOUD_CONFIG_DIR");
        if (!string.IsNullOrEmpty(configDir))
        {
            var configJsonPath = Path.Combine(configDir, "config.json");
            if (File.Exists(configJsonPath))
            {
                builder.Configuration.AddJsonFile(configJsonPath, optional: true, reloadOnChange: false);
            }
        }

        // Host filtering reads AllowedHosts from configuration. The shipped
        // appsettings.json list is a generic default (localhost;*.dotnetcloud.net;*.local),
        // so add the hostnames this instance is configured to serve — the public domain
        // behind the reverse proxy (letsEncryptDomain) and the internal self-signed host
        // (selfSignedTlsHost). Without them, reverse-proxy and LAN requests are rejected
        // with HTTP 400 "Bad Request - Invalid Hostname".
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["AllowedHosts"] = AllowedHostsConfiguration.Merge(
                builder.Configuration["AllowedHosts"],
                builder.Configuration["letsEncryptDomain"],
                builder.Configuration["selfSignedTlsHost"])
        });

        ConfigureServices(builder);

        var app = builder.Build();

        ConfigurePipeline(app);

        // Initialize database with retry — waits for PostgreSQL to become available
        await InitializeDatabaseAsync(app);

        // Check if the Let's Encrypt TLS certificate is expiring soon and log a warning.
        // The user should run 'dotnetcloud cert-renew' or set up a systemd timer.
        CheckCertificateExpiry(app);

        app.Run();
    }

    /// <summary>
    /// Checks the configured TLS certificate and logs a warning if it's expiring within 30 days.
    /// Does NOT block startup — the cert was valid enough when the server started.
    /// </summary>
    private static void CheckCertificateExpiry(WebApplication app)
    {
        var logger = app.Services.GetRequiredService<ILogger<Program>>();
        var certPath = app.Configuration["Kestrel:CertificatePath"];

        if (string.IsNullOrEmpty(certPath) || !File.Exists(certPath))
        {
            return;
        }

        try
        {
            using var cert = System.Security.Cryptography.X509Certificates.X509CertificateLoader.LoadCertificate(
                System.IO.File.ReadAllBytes(certPath));
            var daysRemaining = (cert.NotAfter - DateTime.UtcNow).Days;

            if (daysRemaining <= 0)
            {
                logger.LogCritical(
                    "TLS certificate at {CertPath} has expired ({ExpiryDate}). " +
                    "Renew immediately: sudo dotnetcloud cert-renew",
                    certPath, cert.NotAfter.ToString("yyyy-MM-dd"));
            }
            else if (daysRemaining <= 7)
            {
                logger.LogWarning(
                    "TLS certificate at {CertPath} expires in {Days} day(s) ({ExpiryDate}). " +
                    "Renew soon: sudo dotnetcloud cert-renew",
                    certPath, daysRemaining, cert.NotAfter.ToString("yyyy-MM-dd"));
            }
            else if (daysRemaining <= 30)
            {
                logger.LogInformation(
                    "TLS certificate at {CertPath} expires in {Days} day(s) ({ExpiryDate}). " +
                    "Schedule renewal: sudo dotnetcloud cert-renew",
                    certPath, daysRemaining, cert.NotAfter.ToString("yyyy-MM-dd"));
            }
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not read TLS certificate at {CertPath}.", certPath);
        }
    }

    /// <summary>
    /// Initializes the database with exponential backoff retry.
    /// Waits for the database to become available (e.g. when PostgreSQL starts after the app),
    /// then runs migrations and seeds default data.
    /// On permanent failure after all retries, the application is stopped with a clear error.
    /// </summary>
    private static async Task InitializeDatabaseAsync(WebApplication app)
    {
        const int maxAttempts = 5;
        var delay = TimeSpan.FromSeconds(2);
        var logger = app.Services.GetRequiredService<ILogger<Program>>();

        for (var attempt = 1; attempt <= maxAttempts; attempt++)
        {
            using var scope = app.Services.CreateScope();
            try
            {
                var dbInitializer = scope.ServiceProvider.GetRequiredService<DbInitializer>();
                await dbInitializer.InitializeAsync();

                // Backfill legacy usernames (UserName == email) BEFORE the admin seeder runs,
                // so the migrated admin can be found by FindByNameAsync below.
                var usernameMigration = scope.ServiceProvider.GetRequiredService<LegacyUsernameMigration>();
                await usernameMigration.MigrateAsync();

                var adminSeeder = scope.ServiceProvider.GetRequiredService<AdminSeeder>();
                await adminSeeder.SeedAsync();

                var oidcClientSeeder = scope.ServiceProvider.GetRequiredService<OidcClientSeeder>();
                await oidcClientSeeder.SeedAsync();

                // Convergence: every active identity account must belong to the default organization,
                // otherwise the built-in "All Users" group does not resolve and admin shared-folder
                // grants (media libraries, shared folders) are denied — stream/download endpoints then
                // answer 404. Accounts created before auto-join existed are repaired here on each start.
                try
                {
                    var membershipProvisioner =
                        scope.ServiceProvider.GetRequiredService<IOrganizationMembershipProvisioner>();
                    var backfilled = await membershipProvisioner.BackfillActiveUsersAsync();
                    if (backfilled > 0)
                    {
                        logger.LogInformation(
                            "Added {Count} existing user(s) to the default organization.", backfilled);
                    }
                }
                catch (Exception ex)
                {
                    logger.LogWarning(
                        ex,
                        "Organization membership backfill failed; it will run again on the next start.");
                }

                // Only migrate modules that are installed. Module schemas are created
                // lazily — when a module is first installed, its EF migrations are applied.
                var dbContext = scope.ServiceProvider.GetRequiredService<CoreDbContext>();
                var schemaService = scope.ServiceProvider.GetRequiredService<ModuleSchemaService>();
                var installedModuleIds = await dbContext.InstalledModules
                    .Where(m => m.Status == "Enabled" || m.Status == "Installing")
                    .Select(m => m.ModuleId)
                    .ToListAsync();

                foreach (var moduleId in installedModuleIds)
                {
                    try
                    {
                        await schemaService.EnsureModuleSchemaAsync(moduleId, CancellationToken.None);
                    }
                    catch (Exception ex) when (app.Environment.IsDevelopment() || app.Environment.IsEnvironment("Testing"))
                    {
                        logger.LogWarning(ex,
                            "Skipping schema creation for {ModuleId} in {Environment} environment.",
                            moduleId, app.Environment.EnvironmentName);
                    }
                }

                // Mark the application as ready for traffic now that DB is initialized
                var startupCheck = app.Services.GetService<StartupHealthCheck>();
                startupCheck?.MarkReady();

                return; // Success
            }
            catch (Exception ex) when (attempt < maxAttempts)
            {
                logger.LogWarning(
                    ex,
                    "Database initialization attempt {Attempt}/{MaxAttempts} failed. Retrying in {Delay}s...",
                    attempt, maxAttempts, delay.TotalSeconds);

                await Task.Delay(delay);
                delay *= 2; // Exponential backoff: 2s → 4s → 8s → 16s
            }
            catch (Exception ex)
            {
                logger.LogCritical(
                    ex,
                    "Database initialization failed after {MaxAttempts} attempts. " +
                    "Verify the database is running and the connection string is correct. Shutting down.",
                    maxAttempts);

                // Ensure health checks report unhealthy, then stop the application
                await app.StopAsync();
                throw;
            }
        }
    }

    /// <summary>
    /// Registers all services for the DotNetCloud server.
    /// Separated from <see cref="Main"/> so <c>WebApplicationFactory</c> can override services.
    /// </summary>
    public static void ConfigureServices(WebApplicationBuilder builder)
    {
        if (OperatingSystem.IsWindows())
        {
            builder.Host.UseWindowsService();
            builder.Services.AddWindowsService(options =>
            {
                options.ServiceName = "DotNetCloud Core Server";
            });
        }

        // Configure Kestrel (HTTPS/TLS, HTTP/2, listener addresses, limits)
        builder.ConfigureKestrel();

        // Configure and register supervisor + module gRPC infrastructure.
        builder.ConfigureGrpcForModules();
        builder.Services.AddProcessSupervisor(enableDetailedErrors: builder.Environment.IsDevelopment());

        // Add service defaults (logging, telemetry, health checks)
        builder.AddDotNetCloudServiceDefaults();

        // Add authentication and authorization
        builder.Services.AddDotNetCloudAuth(builder.Configuration!);

        // Persist DataProtection keys so auth/antiforgery tokens survive restarts.
        var dataRootDir = Environment.GetEnvironmentVariable("DOTNETCLOUD_DATA_DIR");
        var dataProtectionKeysPath = !string.IsNullOrWhiteSpace(dataRootDir)
            ? Path.Combine(dataRootDir, "data-protection-keys")
            : Path.Combine(builder.Environment.ContentRootPath, "data-protection-keys");
        Directory.CreateDirectory(dataProtectionKeysPath);
        builder.Services.AddDataProtection()
            .SetApplicationName("DotNetCloud")
            .PersistKeysToFileSystem(new DirectoryInfo(dataProtectionKeysPath));

        // Resolve configured database provider (authoritative), then resolve
        // connection string. We support both canonical and legacy provider keys
        // during migration from older config schema.
        var provider = ResolveConfiguredDatabaseProvider(builder.Configuration);

        // The CLI config.json uses the flat key "connectionString"; ASP.NET
        // convention uses "ConnectionStrings:DefaultConnection".
        // Prefer the CLI config so the appsettings.json dev defaults don't
        // override the production config set by dotnetcloud setup.
        var connectionString = builder.Configuration["connectionString"]
            ?? builder.Configuration.GetConnectionString("DefaultConnection");

        if (string.IsNullOrEmpty(connectionString))
        {
            throw new InvalidOperationException(
                "Connection string not found. Set 'ConnectionStrings:DefaultConnection' in appsettings.json " +
                "or 'connectionString' in config.json (DOTNETCLOUD_CONFIG_DIR).");
        }
        builder.Services.AddDotNetCloudDbContext(connectionString, provider);

        // Captured for services that need raw ADO.NET access (module data-store provisioning).
        builder.Services.AddSingleton(new Sandbox.CoreDatabaseOptions(connectionString, provider));

        // DB outage resilience: a transient database failure in a background service must
        // NOT stop the entire host. The default BackgroundServiceExceptionBehavior is
        // StopHost, which would crash the server when e.g. ModuleUiRegistrationHostedService,
        // AuditLogPurgeHostedService, or DemoAccountCleanupService hits the unreachable DB
        // during an outage. Those services run periodically and retry on their next cycle,
        // so Ignore keeps the process alive while DatabaseUnavailableMiddleware returns 503
        // for user-facing requests until the DB recovers.
        builder.Services.Configure<HostOptions>(options =>
        {
            options.BackgroundServiceExceptionBehavior = BackgroundServiceExceptionBehavior.Ignore;
        });

        // Database availability tracking (health check + 503 gate + auto-reconnect).
        builder.Services.AddSingleton<IDbConnectionFactory>(
            new DbConnectionFactory(connectionString, provider));
        builder.Services.AddSingleton<DatabaseConnectivityState>();
        builder.Services.AddHostedService<DatabaseReconnectMonitor>();
        builder.Services.AddHealthChecks()
            .Add(new Microsoft.Extensions.Diagnostics.HealthChecks.HealthCheckRegistration(
                "database",
                sp => new DatabaseAvailabilityHealthCheck(
                    sp.GetRequiredService<DatabaseConnectivityState>()),
                failureStatus: Microsoft.Extensions.Diagnostics.HealthChecks.HealthStatus.Unhealthy,
                tags: ["database"]));

        // Register schema services for lazy module schema creation.
        // SelfManagedSchemaProvider and ModuleSchemaService are registered by AddDotNetCloudDbContext.
        builder.Services.AddSingleton<IFileValidationService, FileValidationService>();
        builder.Services.AddSingleton<IModuleSchemaProvider, DbContextSchemaProvider>();

        // Register the persisted audit trail service (SOC 2 CC4). Scoped because it
        // depends on the scoped CoreDbContext. Used directly by Core.Server controllers
        // and by the CoreCapabilities LogAudit gRPC handler for module-originated events.
        builder.Services.AddScoped<DotNetCloud.Core.Capabilities.IAuditLogger, AuditLogService>();

        // Register in-process module data services for interactive Blazor UI components.
        // Each module's .Data project owns its Add*UiServices registration, including
        // the DbContext configuration.
        builder.Services.AddNotesUiServices(builder.Configuration!, provider, connectionString);
        builder.Services.AddMusicUiServices(builder.Configuration!, provider, connectionString);
        builder.Services.AddVideoUiServices(builder.Configuration!, provider, connectionString);
        // NOTE: Photos is process-isolated — its UI is served by the module host through the
        // /apps/dotnetcloud.photos frame, and its data is reached through the module API.
        // NOTE: AI chat is process-isolated — it goes through the module host gRPC client
        // (IAiApiClient) below. No in-process AI UI services are registered here.

        // Files module UI services (FileBrowser and related Blazor components).
        // Registers FilesDbContext and the scoped services needed for in-process rendering.
        // NOTE: pass the *SqlServer* migrations assembly. MigrationsAssembly is only applied
        // when the provider is SqlServer (see DbResiliencePolicy), and on that provider the
        // PostgreSQL assembly's migrations would otherwise be replayed verbatim — including
        // Npgsql-only column types such as 'timestamp with time zone' — and fail.
        builder.Services.AddDbContext<FilesDbContext>(options =>
            ModuleDbContextConfiguration.Configure(options, provider, connectionString, "DotNetCloud.Modules.Files.Data.SqlServer"),
            ServiceLifetime.Transient);
        builder.Services.AddFilesUiServices(builder.Configuration!);
        // Default-content maintenance services for the core-host administration operations
        // (files.default_content.*): the admin facade, provisioner, queue and importer. Their
        // dependencies (FilesDbContext, DefaultUserContentStore, settings provider, storage
        // engine) are already registered above.
        builder.Services.AddScoped<DotNetCloud.Modules.Files.Data.Services.FileImportService>();
        builder.Services.AddScoped<DotNetCloud.Modules.Files.Data.Services.DefaultUserContentProvisioner>();
        builder.Services.AddScoped<DotNetCloud.Modules.Files.Data.Services.DefaultUserContentQueue>();
        builder.Services.AddScoped<DotNetCloud.Modules.Files.Data.Services.DefaultUserContentAdminService>();
        builder.Services.AddScoped<
            DotNetCloud.Core.Modules.FileHandlers.IModuleFileAvailabilityResolver,
            DotNetCloud.Core.Server.Services.ModuleFileAvailabilityResolver>();
        builder.Services.AddScoped<
            DotNetCloud.Core.Modules.Ui.IModuleEmbedResolver,
            DotNetCloud.Core.Server.Services.ModuleEmbedResolver>();

        // Shared-with-me aggregation for the Files virtual "_DotNetCloud/SharedWithMe" tree.
        // Each module registers an ISharedWithMeProvider; the registry facade feeds the Files
        // module which never references other modules directly (aggregation is a core concern).
        builder.Services.AddSingleton<DotNetCloud.Core.SharedWithMe.ISharedWithMeProvider, DotNetCloud.Core.Server.SharedWithMe.NotesSharedWithMeProvider>();
        builder.Services.AddSingleton<DotNetCloud.Core.SharedWithMe.ISharedWithMeProvider, DotNetCloud.Core.Server.SharedWithMe.PhotosSharedWithMeProvider>();
        builder.Services.AddSingleton<DotNetCloud.Core.SharedWithMe.ISharedWithMeProvider, DotNetCloud.Core.Server.SharedWithMe.ContactsSharedWithMeProvider>();
        builder.Services.AddSingleton<DotNetCloud.Core.SharedWithMe.ISharedWithMeProvider, DotNetCloud.Core.Server.SharedWithMe.CalendarSharedWithMeProvider>();
        builder.Services.AddSingleton<DotNetCloud.Core.SharedWithMe.ISharedWithMeModuleRegistry, DotNetCloud.Core.Server.SharedWithMe.SharedWithMeModuleRegistry>();

        // Chat module UI services (ChatPageLayout and related Blazor components).
        // NOTE: pass the *SqlServer* migrations assembly — see the Files registration above.
        builder.Services.AddDbContext<ChatDbContext>(options =>
            ModuleDbContextConfiguration.Configure(options, provider, connectionString, "DotNetCloud.Modules.Chat.Data.SqlServer"),
            ServiceLifetime.Transient,
            ServiceLifetime.Singleton);
        // Custom factory for the DB-backed notification preference store — persists DND/mute
        // state in the chat schema so it's consistent across processes and machines.
        // (ChatDbContext's two constructors break the built-in AddDbContextFactory activator
        // when ITableNamingStrategy is registered in DI, so we use ChatDbContextFactory.)
        // The factory is a singleton, so the DbContextOptions MUST also be singleton (the
        // AddDbContext optionsLifetime defaults to scoped, which would fail DI validation).
        builder.Services.AddSingleton<IDbContextFactory<ChatDbContext>, ChatDbContextFactory>();
        builder.Services.AddChatServices(builder.Configuration!);

        // Calendar DbContext for schema creation by DbContextSchemaProvider.
        // The Calendar module is process-isolated, but the schema must exist before
        // the module host starts. Only the DbContext is registered — full services
        // live in the module host process.
        builder.Services.AddSingleton<ITableNamingStrategy>(provider == DatabaseProvider.SqlServer
            ? new SqlServerNamingStrategy()
            : new PostgreSqlNamingStrategy());
        builder.Services.AddDbContext<CalendarDbContext>(options =>
            ModuleDbContextConfiguration.Configure(options, provider, connectionString, "DotNetCloud.Modules.Calendar.Data.SqlServer"),
            ServiceLifetime.Transient);

        // AI is deliberately absent: it owns its data store (dataStore: "isolated"), so its own host
        // applies its migrations into the schema the core provisions. Registering its DbContext here
        // would make the core try to create tables in a schema the module principal owns.
        // Contacts DbContext for schema creation by DbContextSchemaProvider.
        // The module is process-isolated — its host queries the shared DB directly, but the
        // schema must exist before the module host starts. Without this registration the schema
        // provider skipped it entirely and no contacts tables were ever created on
        // server-only (Docker/Helm) installs that never run `dotnetcloud migrate`. The .Data.SqlServer
        // migrations assembly string is only used on SQL Server; on PostgreSQL Npgsql discovers the
        // (Postgres) migrations in the DbContext's own .Data assembly.
        //
        // Bookmarks and Email are deliberately absent: they own their data stores
        // (dataStore: "isolated", Track C), so the core neither registers nor migrates their
        // DbContexts — each module self-migrates in the schema the provisioning service created.
        builder.Services.AddDbContext<ContactsDbContext>(options =>
            ModuleDbContextConfiguration.Configure(options, provider, connectionString, "DotNetCloud.Modules.Contacts.Data.SqlServer"),
            ServiceLifetime.Transient);

        // Override Chat services with no-op/stub implementations for the global UI.
        // The Chat module is process-isolated, but the shared layout needs in-process
        // notification state and a no-op video call service so the global overlay renders.
        builder.Services.AddSingleton<IChatMessageNotifier, InProcessChatMessageNotifier>();
        builder.Services.AddScoped<GlobalChatNotificationState>();
        builder.Services.AddScoped<IVideoCallService, NoOpVideoCallService>();

        // NOTE: Module business services (AddXxxServices) are NO LONGER registered here.
        // Modules now run as process-isolated gRPC services. The Core.Server communicates
        // with them exclusively via gRPC clients defined in Grpc/Clients/.
        // Search is a core capability (index + query + REST API) — registered via AddCoreSearchServices.
        builder.Services.AddCoreSearchServices(builder.Configuration);
        // Out-of-process content extraction worker (parser libs never load in this process).
        builder.Services.AddSingleton<DotNetCloud.Core.Search.IExtractionService, DotNetCloud.Core.Server.Grpc.Clients.ExtractionGrpcClient>();
        // Channel-backed real-time indexing queue (started by SearchReindexHostedService).
        builder.Services.AddSingleton<SearchIndexingService>();
        // Register SearchReindexHostedService as a concrete singleton so it can be resolved
        // directly (InProcessAdminSharedFolderReindexDispatcher, SearchController). Registering
        // only via AddHostedService<T> registers it solely as IHostedService, which makes the
        // dispatcher unresolvable and fails DI ValidateOnBuild in Development (integration test
        // host): "Unable to resolve service for type 'SearchReindexHostedService'".
        builder.Services.AddSingleton<SearchReindexHostedService>();
        builder.Services.AddScoped<IAdminSharedFolderReindexDispatcher, InProcessAdminSharedFolderReindexDispatcher>();
        // Register gRPC-based module search document clients (document pull for indexing)
        builder.Services.AddSingleton<IModuleSearchDocumentClient, FilesModuleSearchClient>();
        builder.Services.AddSingleton<IModuleSearchDocumentClient, NotesModuleSearchClient>();
        builder.Services.AddSingleton<IModuleSearchDocumentClient, CalendarModuleSearchClient>();
        builder.Services.AddSingleton<IModuleSearchDocumentClient, BookmarksModuleSearchClient>();
        builder.Services.AddSingleton<IModuleSearchDocumentClient, EmailModuleSearchClient>();
        builder.Services.AddSingleton<IModuleSearchDocumentClient, MusicModuleSearchClient>();
        builder.Services.AddSingleton<IModuleSearchDocumentClient, VideoModuleSearchClient>();
        builder.Services.AddSingleton<IEventBus, InProcessEventBus>();
        // Inbox for platform events raised by module hosts over PublishEvent. The core owns
        // delivery; the inbox only whitelists which event types a module may raise.
        builder.Services.AddSingleton<ModuleEventInbox>();
        // Per-user consent plane (phase A3): stored (module, user, scope) grants, evaluated on every
        // user-scoped module call and by the OIDC consent step.
        builder.Services.AddScoped<DotNetCloud.Core.Modules.IModuleConsentService, ModuleConsentService>();
        builder.Services.AddSingleton<DotNetCloud.Core.Server.Grpc.ModuleAccess.ModuleConsentPolicy>();
        builder.Services.AddSingleton<DotNetCloud.Core.Server.Consent.ConsentRequestStore>();
        // One public, explicitly-consenting OIDC client per consent-aware module (phase A3).
        builder.Services.AddScoped<DotNetCloud.Core.Server.Consent.ModuleOidcClientRegistrar>();
        builder.Services.AddHostedService<DotNetCloud.Core.Server.Consent.ModuleOidcClientProvisioningService>();
        // Account erasure (F12): fan out to every module, retry for 72 hours, never report success early.
        builder.Services.AddScoped<DotNetCloud.Core.Server.Services.IModuleErasureDispatcher, DotNetCloud.Core.Server.Services.GrpcModuleErasureDispatcher>();
        builder.Services.AddScoped<DotNetCloud.Core.Services.IUserErasureService, UserErasureService>();
        builder.Services.AddHostedService<UserDeletedEventSubscriber>();
        builder.Services.AddHostedService<UserErasureRetryHostedService>();
        // LegacyFilesMigrationService moved to Files.Host (runs in that process)
        builder.Services.AddScoped<DotNetCloud.Core.Capabilities.ICrossModuleLinkResolver, CrossModuleLinkResolver>();
        builder.Services.AddSingleton<DotNetCloud.Core.Services.IBackgroundServiceTracker, DotNetCloud.Core.Services.BackgroundServiceTracker>();

        // Admin System page: process-wide traffic counters plus a 1-second metrics
        // sampler shared by every admin polling the page.
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddSingleton<DotNetCloud.Core.Server.Diagnostics.TrafficAccounting>();
        builder.Services.AddSingleton<DotNetCloud.Core.Server.Diagnostics.SystemMetricsSampler>();
        builder.Services.AddHostedService(sp => sp.GetRequiredService<DotNetCloud.Core.Server.Diagnostics.SystemMetricsSampler>());

        // Update service — queries GitHub Releases API with caching
        builder.Services.AddMemoryCache();
        builder.Services.AddHttpClient("GitHubReleases", client =>
        {
            client.DefaultRequestHeaders.UserAgent.ParseAdd("DotNetCloud-UpdateChecker/1.0");
        });
        builder.Services.AddSingleton<DotNetCloud.Core.Services.IUpdateService, DotNetCloud.Core.Server.Services.GitHubUpdateService>();
        builder.Services.AddScoped<DotNetCloud.Core.Capabilities.INotificationService, NotificationService>();

        // Admin broadcasts: dismissible modal messages delivered to all logged-in Blazor users
        // (e.g. a warning about an upcoming server reboot).
        builder.Services.AddScoped<DotNetCloud.Core.Services.IAdminBroadcastService, AdminBroadcastService>();

        // Admin CLI web console (dncc): spawns the dotnetcloud CLI binary with an allowlist,
        // streaming output via SSE; processes are owned by a singleton session manager.
        var adminCliOptions = new AdminCliOptions();
        builder.Configuration.GetSection(AdminCliOptions.SectionName).Bind(adminCliOptions);
        builder.Services.AddSingleton(adminCliOptions);
        builder.Services.AddSingleton<AdminCliConfirmationService>();
        builder.Services.AddSingleton<AdminCliOutputLog>();
        builder.Services.AddSingleton<AdminCliSessionManager>();
        builder.Services.AddScoped<AdminCliHistoryService>();
        builder.Services.AddHostedService<AdminCliHostedService>();

        // Notification fan-out channels
        builder.Services.AddScoped<INotificationChannel, RealtimeNotificationChannel>();
        builder.Services.AddScoped<INotificationChannel, PushNotificationChannel>();
        builder.Services.AddScoped<INotificationChannel, NullEmailChannel>();
        builder.Services.AddScoped<DotNetCloud.Modules.Files.Services.IUserOrganizationResolver, UserOrganizationResolver>();
        builder.Services.AddScoped<DotNetCloud.Core.Server.Services.MediaFolderImportService>();
        builder.Services.AddScoped<DotNetCloud.Core.Services.IMediaLibraryScanner>(sp =>
            sp.GetRequiredService<DotNetCloud.Core.Server.Services.MediaFolderImportService>());

        var filesStoragePath = builder.Configuration.GetValue<string>("Files:StoragePath");
        var dataDirForStorage = Environment.GetEnvironmentVariable("DOTNETCLOUD_DATA_DIR");
        if (string.IsNullOrWhiteSpace(filesStoragePath))
        {
            filesStoragePath = !string.IsNullOrWhiteSpace(dataDirForStorage)
                ? Path.Combine(dataDirForStorage, "storage")
                : Path.Combine(builder.Environment.ContentRootPath, "storage");
        }

        // Propagate the resolved storage path so all services reading
        // "Files:Storage:RootPath" use the persistent location instead of
        // falling back to Path.GetTempPath() (which is ephemeral under
        // systemd PrivateTmp=true).
        builder.Configuration["Files:Storage:RootPath"] = filesStoragePath;

        // Create the server-owned temp directory with restricted permissions (700).
        var tmpDir = !string.IsNullOrWhiteSpace(dataDirForStorage)
            ? Path.Combine(dataDirForStorage, "tmp")
            : Path.Combine(builder.Environment.ContentRootPath, "tmp");
        Directory.CreateDirectory(tmpDir);
        if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
        {
            File.SetUnixFileMode(tmpDir,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        builder.Services.PostConfigure<DotNetCloud.Modules.Files.Options.FileUploadOptions>(o => o.TmpPath = tmpDir);

        builder.Services.AddSingleton<IFileStorageEngine>(sp =>
            new LocalFileStorageEngine(filesStoragePath, sp.GetRequiredService<ILogger<LocalFileStorageEngine>>()));

        // Add controllers
        builder.Services.AddControllers(options =>
        {
            options.Filters.Add<DotNetCloud.Modules.Files.Filters.DeviceIdentityFilter>();
        });

        // Add reverse proxy forwarding for Collabora paths (single-origin deployment on core HTTPS port).
        builder.Services.AddHttpForwarder();

        // Add localization services for i18n support
        builder.Services.AddLocalization();

        // Add Blazor (InteractiveAuto = Server + WebAssembly)
        builder.Services.AddRazorComponents()
            .AddInteractiveServerComponents(options =>
            {
                options.DetailedErrors = true;

                // The Files upload dialog drives an entire upload through a single JS interop
                // call (dotnetcloudUpload.uploadFile only returns once the file has been hashed
                // and every 4 MB chunk PUT has completed). The framework default abandons such a
                // call after one minute, which stranded the dialog in its "uploading" state (the
                // close button is disabled while uploading) for files larger than ~1 GB even
                // though the upload itself completed in the background. Allow long calls; the
                // per-file JS callbacks, not this await, settle the dialog's completion state.
                options.JSInteropDefaultCallTimeout = TimeSpan.FromHours(1);
            })
            .AddInteractiveWebAssemblyComponents()
            .AddAuthenticationStateSerialization();

        // Antiforgery cookie hardening. The framework default (SameAsRequest) can emit the
        // antiforgery cookie without the Secure flag when the request scheme is ambiguous
        // behind a proxy; the app is HTTPS-only (HSTS), so force Secure + HttpOnly + Strict.
        // Development escape hatch: the Blazor <AntiforgeryToken> component throws when
        // SecurePolicy is Always and the request is plain HTTP, so a local http:// dev
        // instance can opt into SameAsRequest with Security:AllowInsecureCookies=true.
        var allowInsecureCookies = builder.Configuration.GetValue("Security:AllowInsecureCookies", false);
        builder.Services.AddAntiforgery(options =>
        {
            options.Cookie.HttpOnly = true;
            options.Cookie.SameSite = SameSiteMode.Strict;
            options.Cookie.SecurePolicy = allowInsecureCookies
                ? CookieSecurePolicy.SameAsRequest
                : CookieSecurePolicy.Always;
        });

        builder.Services.AddCascadingAuthenticationState();

        // Blazor UI services (server-side prerendering needs these too)
        builder.Services.AddHttpContextAccessor();
        builder.Services.AddSingleton<ModuleUiRegistry>();
        builder.Services.AddSingleton<WidgetUiRegistry>();

        // Route constraint for the module UI plane: /apps/{moduleId} only matches reverse-DNS module
        // ids, so the shell's first-party pages (/apps/files, /apps/chat, ...) are never captured.
        builder.Services.Configure<Microsoft.AspNetCore.Routing.RouteOptions>(options =>
            options.ConstraintMap[Proxy.ModuleAppProxy.ModuleIdConstraint] = typeof(Proxy.ModuleIdRouteConstraint));
        builder.Services.AddScoped<DotNetCloud.UI.Web.Services.HomeWidgetLayoutService>();
        builder.Services.AddScoped<DotNetCloud.UI.Shared.Services.BrowserTimeProvider>();
        builder.Services.AddScoped<ToastService>();
        // Shared share-recipient search (users + the caller's teams) used by the
        // unified DncShareDialog across every module UI.
        DotNetCloud.UI.Shared.Services.ShareRecipientSearchServiceCollectionExtensions
            .AddShareRecipientSearch(builder.Services);
        builder.Services.AddScoped<DotNetCloud.Core.Server.Middleware.CookieCaptureStore>();
        builder.Services.AddScoped<Microsoft.AspNetCore.Components.Server.Circuits.CircuitHandler, DotNetCloud.Core.Server.Middleware.CookieCaptureCircuitHandler>();
        builder.Services.AddTransient<DotNetCloud.Core.Server.Middleware.CookieForwardingHandler>();

        // Scoped HttpClient with BaseAddress for Blazor components. During SSR,
        // NavigationManager.BaseUri may not be available; fall back to the
        // configured Kestrel HTTP port.
        var httpPort = builder.Configuration.GetValue("Kestrel:HttpPort", 5080);
        builder.Services.AddScoped(sp =>
        {
            Uri baseUri;
            try
            {
                var nav = sp.GetRequiredService<NavigationManager>();
                baseUri = new Uri(nav.BaseUri);
            }
            catch
            {
                baseUri = new Uri($"http://localhost:{httpPort}");
            }

            var cookieHandler = sp.GetRequiredService<DotNetCloud.Core.Server.Middleware.CookieForwardingHandler>();
            var configuration = sp.GetRequiredService<IConfiguration>();
            var allowInsecureTls = configuration.GetValue<bool>("Files:Collabora:AllowInsecureTls");

            if (baseUri.Scheme == Uri.UriSchemeHttps &&
                (baseUri.IsLoopback || allowInsecureTls || IsPrivateOrLocalHost(baseUri.Host)))
            {
                cookieHandler.InnerHandler = new HttpClientHandler
                {
                    ServerCertificateCustomValidationCallback = AcceptLoopbackCertificate
                };
            }
            else
            {
                cookieHandler.InnerHandler = new HttpClientHandler();
            }

            return new HttpClient(cookieHandler) { BaseAddress = baseUri };
        });
        // gRPC client options for all process-isolated modules
        builder.Services.Configure<DotNetCloud.Core.Server.Grpc.Clients.ContactsGrpcClientOptions>(
            builder.Configuration.GetSection(DotNetCloud.Core.Server.Grpc.Clients.ContactsGrpcClientOptions.SectionName));
        builder.Services.Configure<DotNetCloud.Core.Server.Grpc.Clients.CalendarGrpcClientOptions>(
            builder.Configuration.GetSection(DotNetCloud.Core.Server.Grpc.Clients.CalendarGrpcClientOptions.SectionName));
        builder.Services.Configure<DotNetCloud.Core.Server.Grpc.Clients.ChatGrpcClientOptions>(
            builder.Configuration.GetSection(DotNetCloud.Core.Server.Grpc.Clients.ChatGrpcClientOptions.SectionName));
        builder.Services.Configure<DotNetCloud.Core.Server.Grpc.Clients.FilesGrpcClientOptions>(
            builder.Configuration.GetSection(DotNetCloud.Core.Server.Grpc.Clients.FilesGrpcClientOptions.SectionName));
        builder.Services.Configure<DotNetCloud.Core.Server.Grpc.Clients.NotesGrpcClientOptions>(
            builder.Configuration.GetSection(DotNetCloud.Core.Server.Grpc.Clients.NotesGrpcClientOptions.SectionName));
        builder.Services.Configure<DotNetCloud.Core.Server.Grpc.Clients.TracksGrpcClientOptions>(
            builder.Configuration.GetSection(DotNetCloud.Core.Server.Grpc.Clients.TracksGrpcClientOptions.SectionName));
        builder.Services.Configure<DotNetCloud.Core.Server.Grpc.Clients.MusicGrpcClientOptions>(
            builder.Configuration.GetSection(DotNetCloud.Core.Server.Grpc.Clients.MusicGrpcClientOptions.SectionName));
        builder.Services.Configure<DotNetCloud.Core.Server.Grpc.Clients.PhotosGrpcClientOptions>(
            builder.Configuration.GetSection(DotNetCloud.Core.Server.Grpc.Clients.PhotosGrpcClientOptions.SectionName));
        builder.Services.Configure<DotNetCloud.Core.Server.Grpc.Clients.VideoGrpcClientOptions>(
            builder.Configuration.GetSection(DotNetCloud.Core.Server.Grpc.Clients.VideoGrpcClientOptions.SectionName));
        builder.Services.Configure<DotNetCloud.Core.Server.Grpc.Clients.BookmarksGrpcClientOptions>(
            builder.Configuration.GetSection(DotNetCloud.Core.Server.Grpc.Clients.BookmarksGrpcClientOptions.SectionName));
        builder.Services.Configure<DotNetCloud.Core.Server.Grpc.Clients.AboutGrpcClientOptions>(
            builder.Configuration.GetSection(DotNetCloud.Core.Server.Grpc.Clients.AboutGrpcClientOptions.SectionName));
        builder.Services.Configure<DotNetCloud.Core.Server.Grpc.Clients.AiGrpcClientOptions>(
            builder.Configuration.GetSection(DotNetCloud.Core.Server.Grpc.Clients.AiGrpcClientOptions.SectionName));
        builder.Services.AddSingleton<DotNetCloud.Core.Server.Grpc.Clients.ModuleEndpointProvider>();

        // gRPC API client registrations (process-isolated modules)
        // gRPC client registrations (process-isolated modules)
        // Module UI services (Blazor components) — now registered earlier in this method
        // alongside their DbContext configuration. Files options bindings only:
        if (builder.Configuration is not null)
        {
            builder.Services.Configure<DotNetCloud.Modules.Files.Options.VersionRetentionOptions>(
                builder.Configuration.GetSection(DotNetCloud.Modules.Files.Options.VersionRetentionOptions.SectionName));
            builder.Services.Configure<DotNetCloud.Modules.Files.Options.TrashRetentionOptions>(
                builder.Configuration.GetSection(DotNetCloud.Modules.Files.Options.TrashRetentionOptions.SectionName));
            builder.Services.Configure<DotNetCloud.Modules.Files.Options.QuotaOptions>(
                builder.Configuration.GetSection(DotNetCloud.Modules.Files.Options.QuotaOptions.SectionName));
            builder.Services.Configure<DotNetCloud.Modules.Files.Options.CollaboraOptions>(
                builder.Configuration.GetSection(DotNetCloud.Modules.Files.Options.CollaboraOptions.SectionName));
            builder.Services.Configure<DotNetCloud.Modules.Files.Options.FileUploadOptions>(
                builder.Configuration.GetSection(DotNetCloud.Modules.Files.Options.FileUploadOptions.SectionName));
            builder.Services.Configure<DotNetCloud.Modules.Files.Options.FileSystemOptions>(
                builder.Configuration.GetSection(DotNetCloud.Modules.Files.Options.FileSystemOptions.SectionName));
            builder.Services.Configure<DotNetCloud.Modules.Files.Options.AdminSharedFolderOptions>(
                builder.Configuration.GetSection(DotNetCloud.Modules.Files.Options.AdminSharedFolderOptions.SectionName));
        }

        // gRPC API client registrations (process-isolated modules)
        // ✅ Fully implemented gRPC clients
        builder.Services.AddScoped<DotNetCloud.Core.Services.ModuleApis.IContactsApiClient, DotNetCloud.Core.Server.Grpc.Clients.ContactsGrpcApiClient>();
        builder.Services.AddScoped<DotNetCloud.Core.Services.ModuleApis.ICalendarApiClient, DotNetCloud.Core.Server.Grpc.Clients.CalendarGrpcApiClient>();
        builder.Services.AddScoped<DotNetCloud.Core.Services.ModuleApis.IChatApiClient, DotNetCloud.Core.Server.Grpc.Clients.ChatGrpcApiClient>();
        builder.Services.AddScoped<DotNetCloud.Core.Services.ModuleApis.IFilesApiClient, DotNetCloud.Core.Server.Grpc.Clients.FilesGrpcApiClient>();
        builder.Services.AddScoped<DotNetCloud.Core.Services.ModuleApis.IMusicApiClient, DotNetCloud.Core.Server.Grpc.Clients.MusicGrpcApiClient>();
        builder.Services.AddScoped<DotNetCloud.Core.Services.ModuleApis.IPhotosApiClient, DotNetCloud.Core.Server.Grpc.Clients.PhotosGrpcApiClient>();
        // Media import indexes photos through the module's own RPCs, with a core-signed assertion
        // naming the library owner (a sandboxed module never touches the Files module's tables).
        builder.Services.AddSingleton<DotNetCloud.Core.Server.Services.Media.IPhotoIndexingClient,
            DotNetCloud.Core.Server.Services.Media.PhotosIndexingGrpcClient>();
        builder.Services.AddScoped<DotNetCloud.Core.Services.ModuleApis.IVideoApiClient, DotNetCloud.Core.Server.Grpc.Clients.VideoGrpcApiClient>();
        builder.Services.AddScoped<DotNetCloud.Core.Services.ModuleApis.IAboutApiClient, DotNetCloud.Core.Server.Grpc.Clients.AboutGrpcApiClient>();
        builder.Services.AddScoped<DotNetCloud.Core.Services.ModuleApis.IAiApiClient, DotNetCloud.Core.Server.Grpc.Clients.AiGrpcApiClient>();
        // ✅ gRPC clients (newly implemented)
        builder.Services.AddScoped<DotNetCloud.Core.Services.ModuleApis.INotesApiClient, DotNetCloud.Core.Server.Grpc.Clients.NotesGrpcApiClient>();
        builder.Services.AddScoped<DotNetCloud.Core.Services.ModuleApis.IBookmarksApiClient, DotNetCloud.Core.Server.Grpc.Clients.BookmarksGrpcApiClient>();
        // gRPC clients — Tracks and Email modules are process-isolated with full proto support
        builder.Services.AddScoped<DotNetCloud.Core.Services.ModuleApis.ITracksApiClient, DotNetCloud.Core.Server.Grpc.Clients.TracksGrpcApiClient>();

        // Loopback HttpClients for server-side Blazor components (NotificationBell, admin pages,
        // Contacts/Calendar/Notes pages). During SSR, HttpClient from the .Client project has no
        // BaseAddress, so these call the core's HTTPS loopback listener with cert-name-mismatch
        // tolerance (the cert is for the public host, not localhost).
        //
        // These are registered scoped rather than with AddHttpClient<T>: IHttpClientFactory creates
        // DelegatingHandlers in its own DI scope, so a CookieForwardingHandler built there received
        // a fresh CookieCaptureStore (empty) rather than the Blazor circuit's. The loopback calls
        // then went out without the auth cookie and every API call returned 401. Resolving the
        // handler from the caller's scope keeps it on the circuit's CookieCaptureStore.
        var httpsPort = builder.Configuration!.GetValue<int>("httpsPort", 5443);
        builder.Services.AddScoped<DotNetCloudApiClient>(sp =>
            new DotNetCloudApiClient(CreateLoopbackApiHttpClient(sp, httpsPort)));
        builder.Services.AddScoped<DotNetCloud.UI.Web.Client.Services.AdminCliStreamClient>();

        // Server-circuit SignalR listener for notification.created events. Scoped so it
        // shares the circuit's CookieCaptureStore and forwards the correct user's cookie.
        builder.Services.AddScoped<DotNetCloud.UI.Web.Client.Services.IRealtimeNotificationClient, DotNetCloud.Core.Server.RealTime.RealtimeNotificationClient>();

        // Contacts module HTTP client for the Blazor ContactsPage component.
        // The Contacts module is process-isolated, but the UI page renders in-process
        // and needs an HTTP client to call the module's REST API (proxied by Core.Server).
        builder.Services.AddScoped<DotNetCloud.Modules.Contacts.Services.IContactsApiClient>(sp =>
            new DotNetCloud.Modules.Contacts.Services.ContactsApiClient(
                CreateLoopbackApiHttpClient(sp, httpsPort)));

        // Calendar API client for the Blazor CalendarPage component.
        builder.Services.AddScoped<DotNetCloud.Modules.Calendar.Services.ICalendarApiClient>(sp =>
            new DotNetCloud.Modules.Calendar.Services.CalendarApiClient(
                CreateLoopbackApiHttpClient(sp, httpsPort)));

        // Notes API client for the Blazor NotesPage component.
        builder.Services.AddScoped<DotNetCloud.Modules.Notes.Services.INotesApiClient>(sp =>
            new DotNetCloud.Modules.Notes.Services.NotesApiClient(
                CreateLoopbackApiHttpClient(sp, httpsPort)));

        // Add OpenAPI/Swagger with DotNetCloud configuration
        builder.Services.AddDotNetCloudOpenApi(builder.Configuration!);

        // Add API versioning
        builder.Services.AddDotNetCloudApiVersioning(builder.Configuration!);

        // Add CORS with enhanced configuration
        builder.Services.AddDotNetCloudCors(builder.Configuration!);

        // Add response compression (Brotli preferred, Gzip fallback; applies to chunk/file downloads)
        builder.Services.AddResponseCompression(options =>
        {
            options.EnableForHttps = true;
            options.Providers.Add<BrotliCompressionProvider>();
            options.Providers.Add<GzipCompressionProvider>();
            // Include octet-stream so raw chunk downloads are eligible for compression.
            // Already-compressed formats (JPEG, ZIP, etc.) use their own MIME types
            // (image/jpeg, application/zip) which are not in this list, so they are skipped.
            options.MimeTypes = ResponseCompressionDefaults.MimeTypes.Concat(
                ["application/octet-stream"]);
        });
        builder.Services.Configure<BrotliCompressionProviderOptions>(options =>
            options.Level = System.IO.Compression.CompressionLevel.Fastest);
        builder.Services.Configure<GzipCompressionProviderOptions>(options =>
            options.Level = System.IO.Compression.CompressionLevel.Fastest);

        // Request decompression is handled by individual module hosts (e.g., Files module).
        // Core.Server does NOT decompress — it proxies raw bodies to module hosts via YARP.
        // Decompressing here would break YARP body forwarding (RequestBodyClient error).
        // builder.Services.AddRequestDecompression(); // DISABLED — see above

        // Add rate limiting
        builder.Services.AddDotNetCloudRateLimiting(builder.Configuration!);

        // Linux resource health check (inotify watch limit + inode availability).
        // Runs silently on non-Linux platforms.
        var linuxDataDir = Environment.GetEnvironmentVariable("DOTNETCLOUD_DATA_DIR")
            ?? builder.Environment.ContentRootPath;
        builder.Services.AddSingleton(sp =>
            new ModulesAggregateHealthCheck(
                sp.GetRequiredService<IProcessSupervisor>(),
                sp.GetRequiredService<Supervisor.GrpcChannelManager>(),
                sp.GetRequiredService<DatabaseConnectivityState>(),
                sp.GetRequiredService<IServiceScopeFactory>(),
                sp.GetRequiredService<ILogger<ModulesAggregateHealthCheck>>(),
                sp.GetRequiredService<IOptions<ProcessSupervisorOptions>>().Value));

        // The supervisor resolves this optionally and the development log endpoint resolves it too:
        // one ring, so what `module log` prints is what the supervisor buffered.
        builder.Services.AddSingleton<Supervisor.ModuleOutputTail>();

        builder.Services.AddHealthChecks()
            .Add(new Microsoft.Extensions.Diagnostics.HealthChecks.HealthCheckRegistration(
                "linux-resources",
                sp => new LinuxResourceHealthCheck(
                    linuxDataDir,
                    sp.GetRequiredService<ILogger<LinuxResourceHealthCheck>>()),
                failureStatus: null,
                tags: ["ready"]))
            // Registered as a singleton below: the health check service calls a registration factory
            // for every evaluation, and the module-health cache inside this check only works if the
            // same instance answers consecutive polls.
            .Add(new Microsoft.Extensions.Diagnostics.HealthChecks.HealthCheckRegistration(
                "modules-aggregate",
                sp => sp.GetRequiredService<ModulesAggregateHealthCheck>(),
                failureStatus: Microsoft.Extensions.Diagnostics.HealthChecks.HealthStatus.Unhealthy,
                tags: ["module"]));
        builder.Services.AddSingleton(sp =>
            new LinuxResourceMonitorService(
                linuxDataDir,
                sp.GetRequiredService<ILogger<LinuxResourceMonitorService>>()));
        builder.Services.AddHostedService(sp => sp.GetRequiredService<LinuxResourceMonitorService>());

        // Add SignalR real-time communication
        builder.Services.AddDotNetCloudSignalR(builder.Configuration!);

        // DND → presence bridge: wrap the DB-backed notification preference store so toggling
        // Do-Not-Disturb (Blazor top-bar toggle or PUT /api/v1/notifications/preferences) updates
        // the user's presence (red dot) immediately for peers. The concrete store is registered
        // so the wrapper can compose it; the wrapper becomes the effective INotificationPreferenceStore
        // (last registration wins for single-resolution). Stateless, so instance duplication is safe.
        builder.Services.AddSingleton<DbNotificationPreferenceStore>();
        builder.Services.AddSingleton<INotificationPreferenceStore>(sp =>
            new PresenceAwareNotificationPreferenceStore(
                sp.GetRequiredService<DbNotificationPreferenceStore>(),
                sp.GetRequiredService<PresenceService>()));

        // Per-circuit web presence activity reporter (used by the global UI interaction
        // listener so a user stays green while interacting with any page).
        builder.Services.AddScoped<IPresenceActivityReporter, PresenceActivityReporter>();

        // Register initialization services
        builder.Services.AddScoped<AdminSeeder>();
        builder.Services.AddScoped<OidcClientSeeder>();
        builder.Services.AddScoped<LegacyUsernameMigration>();

        builder.Services.AddHostedService<ModuleUiRegistrationHostedService>();
        builder.Services.AddHostedService<WidgetUiRegistrationHostedService>();
        // Manifest-declared (iframe) module UIs. Required modules keep the static path above.
        builder.Services.AddHostedService<ModuleAppRegistrationHostedService>();
        builder.Services.AddHostedService<NotificationEventSubscriber>();
        builder.Services.AddHostedService<SearchEventSubscriber>();

        // Administrator notification emails: bounded in-memory queue, due-time retry worker and
        // the domain-event subscriber (user created/deleted, database availability).
        builder.Services.AddSingleton<AdminEmailDispatcher>();
        builder.Services.AddSingleton<DotNetCloud.Core.Services.IAdminEmailDispatcher>(
            sp => sp.GetRequiredService<AdminEmailDispatcher>());
        builder.Services.AddHostedService<AdminEmailDispatcherHostedService>();
        builder.Services.AddSingleton<AdminEmailUserEventHandler>();
        builder.Services.AddHostedService<AdminEmailEventSubscriber>();
        builder.Services.AddSingleton<LoginFailureAlertTracker>();
        builder.Services.AddSingleton<ModuleRevocationAlertTracker>();
        // Hosted service backed by the concrete singleton registered above (keeps it resolvable).
        builder.Services.AddHostedService(sp => sp.GetRequiredService<SearchReindexHostedService>());

        // Enforce audit-log retention (SOC 2 C2/P6): daily purge of expired rows.
        builder.Services.AddHostedService<AuditLogPurgeHostedService>();

        // Enforce token retention: daily purge of expired OpenIddict token rows.
        builder.Services.AddHostedService<ExpiredTokenPurgeHostedService>();

        // Deliver scheduled admin broadcasts shortly after their send time (30s poll).
        builder.Services.AddHostedService<AdminBroadcastSchedulerHostedService>();

        // Drives email account syncs: the core names the user (core-signed assertion) and the
        // Email module performs the sync. The module no longer schedules itself. The cadence is
        // configurable (Email:Sync) with the historical five-minute defaults.
        builder.Services.Configure<EmailSyncOptions>(
            builder.Configuration!.GetSection(EmailSyncOptions.SectionName));
        builder.Services.AddHostedService<EmailSyncScheduler>();

        // Register admin shared folder cleanup handler
        builder.Services.AddSingleton<AdminSharedFolderCleanupService>();
        builder.Services.AddHostedService<AdminSharedFolderCleanupSubscriber>();

        // Register backup services
        builder.Services.AddDotNetCloudBackupServices();

        // Per-user Subsonic app password (encrypted at rest). The Music module verifies
        // credentials through the SubsonicAuth gRPC service rather than the core identity store.
        builder.Services.AddScoped<ISubsonicCredentialService, SubsonicCredentialService>();

        // Register demo account cleanup service
        builder.Services.AddHostedService<DemoAccountCleanupService>();

        // Default user content: provision new accounts immediately and converge every existing
        // account at start-up and daily. Both paths are best-effort and never block boot.
        builder.Services.AddSingleton<UserContentProvisioningDispatcher>();
        builder.Services.AddHostedService<UserContentProvisioningDispatcherHostedService>();
        builder.Services.AddHostedService<StartupUserContentSweepService>();

        // Configure forwarded headers for reverse proxy support.
        // SECURITY: Only trust forwarded headers from known proxies to prevent IP spoofing.
        // By default, ASP.NET Core only trusts loopback (127.0.0.1, ::1).
        // Reverse proxies on another host must be listed in ReverseProxy:KnownProxies
        // (for example in /etc/dotnetcloud/config.json or ReverseProxy__KnownProxies__0).
        var configuredKnownProxies = builder.Configuration
            .GetSection("ReverseProxy:KnownProxies")
            .Get<string[]>() ?? [];

        builder.Services.Configure<Microsoft.AspNetCore.Builder.ForwardedHeadersOptions>(options =>
        {
            options.ForwardedHeaders =
                Microsoft.AspNetCore.HttpOverrides.ForwardedHeaders.XForwardedFor |
                Microsoft.AspNetCore.HttpOverrides.ForwardedHeaders.XForwardedProto;
            // XForwardedHost is excluded — allowing attackers to set the Host header
            // can lead to host header injection attacks (password reset link poisoning, etc.).
            // Only enable it if your reverse proxy explicitly sets X-Forwarded-Host.

            // Limit the number of proxy hops to prevent header injection chains.
            options.ForwardLimit = 2;

            ApplyConfiguredKnownProxies(options, configuredKnownProxies);
        });
    }

    /// <summary>
    /// Adds valid IP addresses from <c>ReverseProxy:KnownProxies</c> to the forwarded-headers
    /// trust list. Malformed or blank entries are ignored so a bad config value cannot stop startup.
    /// </summary>
    /// <param name="options">The forwarded-headers options to update.</param>
    /// <param name="configuredProxies">The configured proxy values.</param>
    internal static void ApplyConfiguredKnownProxies(
        Microsoft.AspNetCore.Builder.ForwardedHeadersOptions options,
        IEnumerable<string?>? configuredProxies)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (configuredProxies is null)
        {
            return;
        }

        foreach (var entry in configuredProxies)
        {
            var candidate = entry?.Trim();
            if (string.IsNullOrEmpty(candidate)
                || !System.Net.IPAddress.TryParse(candidate, out var address))
            {
                continue;
            }

            if (!options.KnownProxies.Contains(address))
            {
                options.KnownProxies.Add(address);
            }
        }
    }

    /// <summary>
    /// Configures the Blazor Server endpoint options.
    /// </summary>
    /// <param name="options">The endpoint options to configure.</param>
    internal static void ConfigureInteractiveServerEndpointOptions(
        Microsoft.AspNetCore.Components.Server.ServerComponentsEndpointOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        // .NET 10 negotiates permessage-deflate for the Blazor SignalR WebSocket by default
        // (WebSocketAcceptContext.DangerousEnableCompression). Reverse proxies that pass the
        // negotiation through without handling compressed frames — notably IIS ARR — drop the
        // connection with WebSocket status 1006 right after the SignalR init frame, so every
        // InteractiveServer page stays as inert prerendered HTML (for example the MFA setup QR
        // code is never rendered). Disable WebSocket compression so the circuit uses plain
        // frames and works through such proxies.
        options.DisableWebSocketCompression = true;
    }

    internal static DatabaseProvider ResolveConfiguredDatabaseProvider(IConfiguration configuration)
    {
        // Prefer the CLI's flat config.json key (the user's explicit choice, written
        // by `dotnetcloud setup`) over the appsettings.json "Database:Provider" default.
        // Legacy configs only have the flat key; appsettings.json defaults to SqlServer
        // for development and must not silently override a configured PostgreSQL install.
        var configuredProvider = configuration["databaseProvider"] ?? configuration["Database:Provider"];

        if (string.IsNullOrWhiteSpace(configuredProvider))
        {
            throw new InvalidOperationException(
                "Database provider not configured. Set 'Database:Provider' (recommended) or legacy 'databaseProvider' " +
                "in config.json, or set environment variable 'Database__Provider'.");
        }

        if (!DatabaseProviderConfiguration.TryParseConfiguredProvider(configuredProvider, out var provider))
        {
            throw new InvalidOperationException(
                $"Invalid database provider '{configuredProvider}'. Supported values: PostgreSQL, SqlServer.");
        }

        return provider;
    }

    private static void ConfigureModuleDbContext(
        DbContextOptionsBuilder options,
        DatabaseProvider provider,
        string connectionString)
    {
        DbResiliencePolicy.Configure(options, provider, connectionString);
    }

    /// <summary>
    /// Configures the HTTP pipeline. Called after <see cref="ConfigureServices"/>.
    /// Separated so <c>WebApplicationFactory</c> can inspect or modify the pipeline.
    /// </summary>
    public static void ConfigurePipeline(WebApplication app)
    {
        // Forwarded headers (must be first for reverse proxy support)
        app.UseForwardedHeaders();

        // Response compression — must be before any middleware that writes response bodies.
        // Client advertises support via Accept-Encoding: br, gzip.
        app.UseResponseCompression();

        // Request decompression is handled by individual module hosts (e.g., Files module).
        // Core.Server does NOT decompress — it proxies raw bodies to module hosts via YARP.
        // Decompressing here would break YARP body forwarding (RequestBodyClient error).
        // app.UseRequestDecompression(); // DISABLED — see above

        // Apply middleware (security headers, exception handler, request logging)
        app.UseDotNetCloudMiddleware(headers =>
        {
            var collaboraUrl = app.Configuration["Files:Collabora:ServerUrl"];
            if (string.IsNullOrWhiteSpace(collaboraUrl) ||
                !Uri.TryCreate(collaboraUrl, UriKind.Absolute, out var collaboraUri))
            {
                return;
            }

            var collaboraOrigin = collaboraUri.GetLeftPart(UriPartial.Authority);
            headers.ContentSecurityPolicy = CspPolicy.WithCollabora(collaboraOrigin);
        });

        // Map health checks
        app.MapDotNetCloudHealthChecks();

        // Serve the self-signed root CA for one-click download (private/test installs only).
        MapRootCaDownload(app);

        // Map Prometheus metrics scraping endpoint (/metrics) when enabled
        app.MapDotNetCloudPrometheus();

        // OpenAPI/Swagger UI (development only)
        app.UseDotNetCloudOpenApi();

        // API versioning middleware (deprecation warnings, version negotiation)
        app.UseApiVersioning();

        // Response envelope middleware (wraps API responses in standard format).
        // WOPI file protocol endpoints must remain unwrapped for Collabora compatibility.
        // Video/music stream endpoints return raw binary data that must not be buffered
        // into a MemoryStream (which overflows at 2 GB for large files).
        // /api/v1/files/ serves raw file content (audio, video, images, etc.) and must
        // also be excluded to avoid MemoryStream overflow on large video files.
        app.UseResponseEnvelope(options =>
        {
            options.ExcludePaths =
            [
                .. options.ExcludePaths,
                "/api/v1/wopi/files/",
                "/api/v1/videos/",
                "/api/v1/music/",
                "/api/v1/ai/",
                "/api/v1/files/",
                "/api/v1/photos/",
                "/api/v1/email/",
            ];
        });

        // CORS
        //
        // Note the exception for /apps: the module UI plane (/apps/{moduleId}/**) is its own CORS
        // authority. A sandboxed frame has an opaque origin ("null"), which the platform policy
        // deliberately refuses — the global middleware would answer its preflights with 204 and no
        // CORS headers, so ModuleAppProxy's own preflight handler would never run and every
        // state-changing call from a module UI would fail. The proxy answers those preflights
        // itself, with an origin of exactly "null" plus credentials.
        app.UseWhen(
            ctx => !ctx.Request.Path.StartsWithSegments("/apps", StringComparison.OrdinalIgnoreCase),
            branch => branch.UseCors(CorsConfiguration.PolicyName));

        // Branch internal gRPC requests (module introspection, lifecycle, etc.) into a
        // dedicated pipeline that bypasses HTTP-specific middleware. gRPC uses cleartext
        // HTTP/2 on a dedicated port and must NOT be redirected to HTTPS.
        app.MapWhen(
            ctx => ctx.Request.ContentType?.StartsWith("application/grpc", StringComparison.OrdinalIgnoreCase) == true,
            grpcApp =>
            {
                // A client-streaming upload is one HTTP/2 request whose body is the whole file, so
                // the global Kestrel request-body limit (50 MB) would abort any larger upload
                // mid-stream. Lift it for that one RPC only; per-message gRPC limits still apply.
                grpcApp.Use(async (context, next) =>
                {
                    if (context.Request.Path.Equals(
                            DotNetCloud.Core.Server.Grpc.Services.FilesUploadStreamService.UploadStreamPath,
                            StringComparison.OrdinalIgnoreCase))
                    {
                        var bodySizeFeature = context.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>();
                        if (bodySizeFeature is { IsReadOnly: false })
                        {
                            bodySizeFeature.MaxRequestBodySize = null;
                        }
                    }

                    await next();
                });
                grpcApp.UseRouting();
                // Authentication and authorization middleware MUST run inside the gRPC branch.
                // Without these, the framework never validates the JWT for gRPC requests and
                // HttpContext.User is never populated.
                grpcApp.UseAuthentication();
                grpcApp.UseAuthorization();
                grpcApp.UseEndpoints(endpoints =>
                {
                    endpoints.MapGrpcService<CoreCapabilitiesServiceImpl>();
                    endpoints.MapGrpcService<ModuleApiV1Service>();
                    endpoints.MapGrpcService<TokenIntrospectionServiceImpl>();
                    endpoints.MapGrpcService<SubsonicAuthServiceImpl>();
                    endpoints.MapGrpcService<FilesUploadStreamService>();
                });
            });

        // Redirect HTTP→HTTPS for browser traffic, but NOT for internal gRPC
        // calls (modules use cleartext HTTP/2 on the gRPC port) and NOT for the
        // root-CA download (must stay reachable over plain HTTP so untrusted
        // browsers can fetch it).
        app.UseWhen(
            ctx => ctx.Request.ContentType?.StartsWith("application/grpc", StringComparison.OrdinalIgnoreCase) is not true
                && !ctx.Request.Path.StartsWithSegments("/root-ca.crt"),
            then => then.UseHttpsRedirection());

        // Capture the auth cookie from the initial HTTP request into a scoped store
        // so Blazor Server components can forward it to module API calls later.
        app.UseMiddleware<DotNetCloud.Core.Server.Middleware.CookieCaptureMiddleware>();

        app.UseAuthentication();
        app.UseAuthorization();

        // Count client HTTP payload and WebSocket frame bytes for the admin System page.
        // Must run after authentication so only authenticated user traffic is counted.
        app.UseMiddleware<DotNetCloud.Core.Server.Middleware.TrafficAccountingMiddleware>();

        // Prevent browsers from caching user-specific API responses (stale cross-user data).
        // Media/stream endpoints are excluded by the middleware itself.
        app.UseMiddleware<DotNetCloud.Core.Server.Middleware.ApiNoCacheMiddleware>();

        // Password change enforcement — redirects authenticated users with PasswordChangeRequired=true
        // to the change-password page. Must run after authentication/authorization so the user
        // identity is available, but before endpoint routing so the redirect happens early.
        app.UseMiddleware<PasswordChangeRequiredMiddleware>();

        // Mandatory TOTP enrollment — when an administrator enables "require TOTP for all users",
        // authenticated users without 2FA are redirected to /auth/mfa-setup on every page request
        // (not just after login) so the policy cannot be bypassed by direct navigation.
        app.UseMiddleware<MfaSetupRequiredMiddleware>();

        // Rate limiting — MUST come after UseAuthentication so the GlobalLimiter
        // can distinguish authenticated (200 req/60s per user) from anonymous
        // (20 req/60s per IP) requests.
        app.UseDotNetCloudRateLimiting();

        // Serve static files (Blazor wwwroot, CSS, JS, _framework/blazor.web.js)
        app.MapStaticAssets();
        app.UseAntiforgery();

        // Fail fast (503) when the database is unavailable instead of hanging
        // requests. Health/metrics/static assets were mapped earlier and stay reachable.
        app.UseMiddleware<DatabaseUnavailableMiddleware>();

        // Map OpenIddict endpoints
        app.MapOpenIddictEndpoints();
        // Consent prompt + POST-only decision endpoint (phase A3, F9).
        DotNetCloud.Core.Server.Consent.ConsentEndpoints.MapConsentEndpoints(app);

        // Proxy Collabora through the main DotNetCloud origin so clients only need one public port.
        MapCollaboraReverseProxy(app);

        // Proxy module REST API calls (music, video, notes, wopi) to running module hosts.
        MapModuleApiProxies(app);

        // Module UI plane: reverse-proxy /apps/{moduleId}/** to the module's own host so its UI can
        // be framed by ModuleAppHost. Registered before MapRazorComponents so the shell's catch-all
        // route does not swallow it.
        Proxy.ModuleAppProxy.MapModuleAppProxies(app);

        // Subsonic clients talk to the Music module at /rest/** with their own app-password
        // credential. The proxy is anonymous; the controller verifies every request.
        Proxy.SubsonicProxy.MapSubsonicProxy(app);

        // Internal JSON facade for module backends without a gRPC client. Same credential, caller
        // assertion, rate limits and capability evaluation as the gRPC listener.
        app.MapModuleApiRestEndpoints();

        // Map API controllers
        app.MapControllers();

        // Map SignalR hub endpoints
        app.MapDotNetCloudHubs();

        // Map gRPC services used by process-isolated modules.
        app.MapModuleGrpcServices();

        // Configure request localization (culture from cookie / Accept-Language header)
        var localizationOptions = new RequestLocalizationOptions()
            .SetDefaultCulture(SupportedCultures.DefaultCulture)
            .AddSupportedCultures(SupportedCultures.All)
            .AddSupportedUICultures(SupportedCultures.All);
        app.UseRequestLocalization(localizationOptions);

        // Map Blazor components (InteractiveAuto = Server + WebAssembly)
        app.MapRazorComponents<DotNetCloud.UI.Web.Components.App>()
            .AddInteractiveServerRenderMode(ConfigureInteractiveServerEndpointOptions)
            .AddInteractiveWebAssemblyRenderMode()
            .AddAdditionalAssemblies(
                typeof(DotNetCloud.UI.Web.Client._Imports).Assembly,
                typeof(DotNetCloud.Modules.Video.UI.VideoPage).Assembly,
                typeof(DotNetCloud.Modules.Music.UI.MusicPage).Assembly,
                typeof(DotNetCloud.Modules.Chat.UI.ChatPageLayout).Assembly,
                typeof(DotNetCloud.Modules.Notes.UI.NotesPage).Assembly,
                typeof(DotNetCloud.Modules.Calendar.UI.CalendarPage).Assembly,
                typeof(DotNetCloud.Modules.Contacts.UI.ContactsPage).Assembly,
                typeof(DotNetCloud.Modules.Files.UI.FileBrowser).Assembly,
                typeof(DotNetCloud.Modules.About.UI.AboutPage).Assembly);
    }

    private static void MapRootCaDownload(WebApplication app)
    {
        // Self-signed ("private/test") installs generate a root CA next to the TLS
        // certificate. Serve it over HTTP so clients can download and trust it with
        // a single click. Let's Encrypt and existing-certificate installs do not
        // generate this file, so the endpoint simply returns 404 for them.
        var rootCaPath = GetRootCaPath(app.Configuration["Kestrel:CertificatePath"]);

        app.MapGet("/root-ca.crt", () =>
        {
            if (rootCaPath is null || !File.Exists(rootCaPath))
            {
                return Results.NotFound();
            }

            return Results.File(rootCaPath, "application/x-x509-ca-cert", "dotnetcloud-root-ca.crt");
        });

        // The tail of a module's own stdout/stderr. `module dev` has no channel to the server's log
        // sink, so a failed deploy could only say "the server log has its output". Development only,
        // and unauthenticated for the same reason /health/ready is: it exists for the local dev loop.
        if (app.Environment.IsDevelopment())
        {
            app.MapGet("/dev/modules/{moduleId}/log", (
                string moduleId,
                Supervisor.ModuleOutputTail tail,
                int? lines) =>
            {
                var take = Math.Clamp(lines ?? 50, 1, Supervisor.ModuleOutputTail.LinesPerModule);
                var entries = tail.Read(moduleId)
                    .TakeLast(take)
                    .Select(entry => new
                    {
                        at = entry.At,
                        stream = entry.IsError ? "stderr" : "stdout",
                        text = entry.Text,
                    });

                return Results.Ok(new { moduleId, lines = entries });
            });
        }
    }

    /// <summary>
    /// Derives the root-CA certificate path from the configured TLS certificate
    /// path. The CLI writes the root CA as <c>dotnetcloud-root-ca.crt</c> next to
    /// the PFX for self-signed installs. Returns <c>null</c> when no certificate
    /// path is configured.
    /// </summary>
    internal static string? GetRootCaPath(string? certificatePath)
    {
        if (string.IsNullOrWhiteSpace(certificatePath))
        {
            return null;
        }

        var directory = Path.GetDirectoryName(certificatePath);
        if (string.IsNullOrEmpty(directory))
        {
            directory = ".";
        }

        return Path.Combine(directory, "dotnetcloud-root-ca.crt");
    }

    private static void MapCollaboraReverseProxy(WebApplication app)
    {
        var logger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("CollaboraProxy");
        var collaboraEnabled = app.Configuration.GetValue<bool>("Files:Collabora:Enabled");
        var collaboraUrl = app.Configuration["Files:Collabora:ServerUrl"];
        if (string.IsNullOrWhiteSpace(collaboraUrl) ||
            !Uri.TryCreate(collaboraUrl, UriKind.Absolute, out var collaboraUri))
        {
            if (collaboraEnabled)
            {
                logger.LogWarning(
                    "Collabora is enabled but Files:Collabora:ServerUrl is missing or invalid. " +
                    "Single-origin proxy routes (/hosting, /browser, /cool, /lool) will not be mapped.");
            }

            return;
        }

        // Optional explicit upstream to avoid self-proxy loops when ServerUrl is the public
        // single-origin endpoint (for example https://mint22:15443).
        var proxyUpstreamUrl = app.Configuration["Files:Collabora:ProxyUpstreamUrl"];
        var wopiBaseUrl = app.Configuration["Files:Collabora:WopiBaseUrl"];
        if (string.IsNullOrWhiteSpace(proxyUpstreamUrl) &&
            Uri.TryCreate(wopiBaseUrl, UriKind.Absolute, out var wopiBaseUri) &&
            string.Equals(collaboraUri.GetLeftPart(UriPartial.Authority), wopiBaseUri.GetLeftPart(UriPartial.Authority), StringComparison.OrdinalIgnoreCase))
        {
            logger.LogWarning(
                "Files:Collabora:ServerUrl and Files:Collabora:WopiBaseUrl share the same origin ({Origin}) " +
                "but Files:Collabora:ProxyUpstreamUrl is not set. This commonly causes self-proxy loops/timeouts. " +
                "Set ProxyUpstreamUrl to the internal Collabora endpoint (for example https://localhost:9980).",
                collaboraUri.GetLeftPart(UriPartial.Authority));
        }

        var destinationUri = collaboraUri;
        if (!string.IsNullOrWhiteSpace(proxyUpstreamUrl) &&
            Uri.TryCreate(proxyUpstreamUrl, UriKind.Absolute, out var parsedUpstreamUri))
        {
            destinationUri = parsedUpstreamUri;
        }

        var forwarder = app.Services.GetRequiredService<IHttpForwarder>();
        var allowInsecureTls = app.Configuration.GetValue<bool>("Files:Collabora:AllowInsecureTls");

        var handler = new SocketsHttpHandler
        {
            UseProxy = false,
            AllowAutoRedirect = false,
            UseCookies = false,
            AutomaticDecompression = System.Net.DecompressionMethods.None,
            EnableMultipleHttp2Connections = true,
            SslOptions = new SslClientAuthenticationOptions
            {
                RemoteCertificateValidationCallback = allowInsecureTls
                    ? static (_, _, _, _) => true
                    : null,
            }
        };

        var httpClient = new HttpMessageInvoker(handler);
        app.Lifetime.ApplicationStopping.Register(httpClient.Dispose);

        var destinationPrefix = destinationUri.GetLeftPart(UriPartial.Authority);
        var requestConfig = new ForwarderRequestConfig
        {
            ActivityTimeout = TimeSpan.FromMinutes(15)
        };
        var transformer = new CollaboraProxyTransformer();

        void MapCollaboraPath(string pattern)
        {
            app.Map(pattern, async httpContext =>
            {
                // Collabora responses are rendered inside an iframe in /apps/files.
                // Normalize frame-related headers just before response starts.
                httpContext.Response.OnStarting(() =>
                {
                    NormalizeCollaboraFrameHeaders(httpContext.Response.Headers);
                    return Task.CompletedTask;
                });

                var error = await forwarder.SendAsync(
                    httpContext,
                    destinationPrefix,
                    httpClient,
                    requestConfig,
                    transformer);

                if (error == ForwarderError.None)
                    return;

                var errorFeature = httpContext.GetForwarderErrorFeature();
                logger.LogWarning(
                    errorFeature?.Exception,
                    "Collabora proxy failure for {Path}: {Error}",
                    httpContext.Request.Path,
                    error);

                if (!httpContext.Response.HasStarted)
                {
                    httpContext.Response.StatusCode = StatusCodes.Status502BadGateway;
                }
            });
        }

        // Collabora URL space required for discovery, static assets, and websocket editing session traffic.
        MapCollaboraPath("/hosting/{**catch-all}");
        MapCollaboraPath("/browser/{**catch-all}");
        MapCollaboraPath("/cool/{**catch-all}");
        MapCollaboraPath("/lool/{**catch-all}");

        logger.LogInformation(
            "Collabora reverse proxy enabled: {Destination} for /hosting, /browser, /cool, /lool",
            destinationPrefix);
    }

    /// <summary>
    /// Proxies module REST API paths (e.g. /api/v1/music/*) to the running module host process
    /// via YARP. Module endpoints are resolved from <see cref="IProcessSupervisor"/>.
    /// </summary>
    private static void MapModuleApiProxies(WebApplication app)
    {
        var supervisor = app.Services.GetRequiredService<IProcessSupervisor>();
        var logger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("ModuleApiProxy");
        var forwarder = app.Services.GetRequiredService<IHttpForwarder>();
        var assertionKeyRing = app.Services.GetRequiredService<Supervisor.ModuleAssertionKeyRing>();

        // Module API prefix → supervisor module ID
        var moduleMappings = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["api/v1/files"] = "dotnetcloud.files",
            ["api/v1/ai"] = "dotnetcloud.ai",
            ["api/v1/music"] = "dotnetcloud.music",
            ["api/v1/videos"] = "dotnetcloud.video",
            ["api/v1/series"] = "dotnetcloud.video",
            ["api/v1/notes"] = "dotnetcloud.notes",
            ["api/v1/photos"] = "dotnetcloud.photos",
            ["api/v1/wopi"] = "dotnetcloud.files",
            ["api/v1/contacts"] = "dotnetcloud.contacts",
            ["api/v1/calendars"] = "dotnetcloud.calendar",
            ["api/v1/bookmarks"] = "dotnetcloud.bookmarks",
            ["api/v1/email"] = "dotnetcloud.email",
            ["api/v1/chat"] = "dotnetcloud.chat",
            ["api/v1/tracks"] = "dotnetcloud.tracks",
            ["api/v1/organizations"] = "dotnetcloud.tracks",
            ["api/v1/products"] = "dotnetcloud.tracks",
            ["api/v1/swimlanes"] = "dotnetcloud.tracks",
            ["api/v1/workitems"] = "dotnetcloud.tracks",
            ["api/v1/sprints"] = "dotnetcloud.tracks",
            ["api/v1/teams"] = "dotnetcloud.tracks",
            ["api/v1/reviews"] = "dotnetcloud.tracks",
            ["api/v1/review-sessions"] = "dotnetcloud.tracks",
            ["api/v1/poker"] = "dotnetcloud.tracks",
        };

        // Transport-aware invokers: loopback TCP keeps one shared handler, while socket/pipe
        // endpoints get a per-module handler whose ConnectCallback dials that module's socket.
        var invokerCache = app.Services.GetRequiredService<Supervisor.ModuleHttpInvokerCache>();
        app.Lifetime.ApplicationStopping.Register(invokerCache.Dispose);

        foreach (var (prefix, moduleId) in moduleMappings)
        {
            var pattern = $"/{prefix}/{{**catch-all}}";
            var capturedPrefix = prefix;
            // One transformer per module: it mints the end-user assertion scoped to this module.
            var transformer = new ModuleApiProxyTransformer(moduleId, assertionKeyRing);

            app.Map(pattern, async httpContext =>
            {
                var moduleInfo = supervisor.GetModuleInfo(moduleId);
                if (moduleInfo?.GrpcEndpoint is null || moduleInfo.Status != ModuleProcessStatus.Running)
                {
                    if (!httpContext.Response.HasStarted)
                        httpContext.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
                    return;
                }

                // GrpcEndpoint is "http://localhost:50105", "unix:///…/module.sock" or
                // "net.pipe://dotnetcloud-…". The invoker cache returns the matching handler
                // (socket/dial-redirect or shared TCP) plus the destination prefix YARP needs.
                var (destinationPrefix, httpClient) = invokerCache.Resolve(moduleId, moduleInfo.GrpcEndpoint);

                var error = await forwarder.SendAsync(
                    httpContext,
                    destinationPrefix,
                    httpClient,
                    new ForwarderRequestConfig
                    {
                        ActivityTimeout = TimeSpan.FromMinutes(5),
                        Version = System.Net.HttpVersion.Version20,
                        VersionPolicy = System.Net.Http.HttpVersionPolicy.RequestVersionOrHigher,
                    },
                    transformer);
                if (error != ForwarderError.None && !httpContext.Response.HasStarted)
                {
                    var sanitizedPath = httpContext.Request.Path.ToString()
                        .Replace("\r", " ", StringComparison.Ordinal)
                        .Replace("\n", " ", StringComparison.Ordinal);
                    var errorFeature = httpContext.GetForwarderErrorFeature();
                    logger.LogWarning(
                        errorFeature?.Exception,
                        "Module API proxy failure for {Path} → {Module} ({Destination}): {Error}",
                        sanitizedPath, moduleId, destinationPrefix, error);
                    httpContext.Response.StatusCode = StatusCodes.Status502BadGateway;
                }
            });
        }

        logger.LogInformation("Module API proxies mapped for {Count} prefixes: {Prefixes}",
            moduleMappings.Count, string.Join(", ", moduleMappings.Keys));
    }

    /// <summary>
    /// Transformer applied to every module REST API proxy request. Copies request headers (including
    /// auth cookies) and sets <c>X-Forwarded-Proto: https</c> so module hosts can authenticate the
    /// original user.
    /// </summary>
    /// <remarks>
    /// Internal rather than private so the header-forwarding behavior can be unit-tested: the base
    /// transformer already copies the standard request headers, and re-adding one sends it twice.
    /// </remarks>
    internal sealed class ModuleApiProxyTransformer : HttpTransformer
    {
        public static readonly ModuleApiProxyTransformer Instance = new(null, null);

        private readonly string? _moduleId;
        private readonly Supervisor.ModuleAssertionKeyRing? _assertionKeyRing;

        /// <summary>
        /// Initializes a new instance of the <see cref="ModuleApiProxyTransformer"/> class.
        /// </summary>
        /// <param name="moduleId">
        /// The module the proxy target belongs to, used as the assertion audience. Null for the
        /// shared instance, which mints no assertion.
        /// </param>
        /// <param name="assertionKeyRing">The core's assertion signer, or null to mint nothing.</param>
        public ModuleApiProxyTransformer(
            string? moduleId,
            Supervisor.ModuleAssertionKeyRing? assertionKeyRing)
        {
            _moduleId = moduleId;
            _assertionKeyRing = assertionKeyRing;
        }

        public override async ValueTask TransformRequestAsync(
            HttpContext httpContext,
            HttpRequestMessage proxyRequest,
            string destinationPrefix,
            CancellationToken cancellationToken)
        {
            await base.TransformRequestAsync(httpContext, proxyRequest, destinationPrefix, cancellationToken);

            // Copy only the request headers the base transformer did NOT already copy (it copies every
            // header except the hop-by-hop ones). TryAddWithoutValidation APPENDS instead of replacing,
            // so re-adding a header that is already present sends it twice: a duplicated Authorization
            // breaks JWT parsing, and a duplicated conditional header (If-None-Match) can never match on
            // the module side, which silently turns every 304 Not Modified into a full 200 response.
            foreach (var header in httpContext.Request.Headers)
            {
                if (string.Equals(header.Key, "Host", StringComparison.OrdinalIgnoreCase))
                    continue;

                if (HasRequestHeader(proxyRequest, header.Key))
                    continue; // already copied by the base transformer

                // Content headers (Content-Type, Content-Length, ...) are already on
                // proxyRequest.Content.Headers — the base transformer put them there — and are not valid
                // on HttpRequestMessage.Headers. TryAddWithoutValidation reports that by returning false
                // instead of throwing, which is exactly the "not valid here, skip it" behavior we want.
                proxyRequest.Headers.TryAddWithoutValidation(header.Key, header.Value.ToArray());
            }

            proxyRequest.Headers.TryAddWithoutValidation("X-Forwarded-Proto", "https");

            // Hand the module a core-signed statement of who this request is for. The module
            // verifies it with the core's public key and forwards it on its capability calls, so
            // the user identity never has to be inferred from a forwarded cookie or token.
            if (_assertionKeyRing is not null && _moduleId is not null)
            {
                var userId = httpContext.User?.FindFirstValue(ClaimTypes.NameIdentifier)
                    ?? httpContext.User?.FindFirstValue("sub");

                if (Guid.TryParse(userId, out var parsedUserId) && parsedUserId != Guid.Empty)
                {
                    var assertion = _assertionKeyRing.Mint(parsedUserId, _moduleId);
                    proxyRequest.Headers.TryAddWithoutValidation(
                        DotNetCloud.Core.Grpc.ModuleIdentityMetadata.UserAssertionHeader,
                        assertion);
                }
            }
        }

        /// <summary>
        /// Determines whether the proxy request already carries a request header with the given name.
        /// </summary>
        /// <param name="proxyRequest">The outgoing proxy request.</param>
        /// <param name="name">The header name to look for.</param>
        /// <returns><see langword="true"/> when the header is already present.</returns>
        /// <remarks>
        /// Must not be implemented with <c>HttpRequestHeaders.Contains</c>: that THROWS
        /// <see cref="InvalidOperationException"/> ("Misused header name") for headers that are not valid
        /// on a request message — every <c>Content-Type</c>/<c>Content-Length</c> carrying request — and
        /// YARP turns the throw into <c>ForwarderError.RequestCreation</c>, i.e. a 502 Bad Gateway for
        /// every proxied write (Notes save, WOPI token for Collabora, Files upload/initiate).
        /// Enumerating the collection performs no name validation, so this cannot throw.
        /// </remarks>
        private static bool HasRequestHeader(HttpRequestMessage proxyRequest, string name)
        {
            foreach (var existing in proxyRequest.Headers)
            {
                if (string.Equals(existing.Key, name, StringComparison.OrdinalIgnoreCase))
                    return true;
            }

            return false;
        }
    }

    private static void NormalizeCollaboraFrameHeaders(IHeaderDictionary headers)
    {
        headers.Remove("X-Frame-Options");

        if (!headers.TryGetValue("Content-Security-Policy", out var cspValues) || cspValues.Count == 0)
        {
            headers["Content-Security-Policy"] = "frame-ancestors 'self';";
            return;
        }

        // Keep one effective CSP for proxied Collabora responses. Multiple CSP headers are
        // combined by browsers and can over-restrict editor bootstrap resources.
        var selectedPolicy = cspValues
            .Where(static policy => !string.IsNullOrWhiteSpace(policy))
            .OrderByDescending(static policy => policy?.Length ?? 0)
            .FirstOrDefault();

        if (string.IsNullOrWhiteSpace(selectedPolicy))
        {
            headers["Content-Security-Policy"] = "frame-ancestors 'self';";
            return;
        }

        var segments = selectedPolicy
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(segment => !segment.StartsWith("frame-ancestors", StringComparison.OrdinalIgnoreCase))
            .ToList();

        segments.Add("frame-ancestors 'self'");
        headers["Content-Security-Policy"] = string.Join("; ", segments) + ";";
    }

    private sealed class CollaboraProxyTransformer : HttpTransformer
    {
        public override async ValueTask TransformRequestAsync(
            HttpContext httpContext,
            HttpRequestMessage proxyRequest,
            string destinationPrefix,
            CancellationToken cancellationToken)
        {
            await base.TransformRequestAsync(httpContext, proxyRequest, destinationPrefix, cancellationToken);

            // Preserve the public origin so Collabora emits websocket/embed metadata
            // using the DotNetCloud endpoint instead of localhost upstream values.
            proxyRequest.Headers.Host = httpContext.Request.Host.Value;

            proxyRequest.Headers.Remove("X-Forwarded-Host");
            proxyRequest.Headers.TryAddWithoutValidation("X-Forwarded-Host", httpContext.Request.Host.Value);

            proxyRequest.Headers.Remove("X-Forwarded-Proto");
            proxyRequest.Headers.TryAddWithoutValidation("X-Forwarded-Proto", httpContext.Request.Scheme);

            proxyRequest.Headers.Remove("X-Forwarded-Port");
            if (httpContext.Request.Host.Port.HasValue)
            {
                proxyRequest.Headers.TryAddWithoutValidation(
                    "X-Forwarded-Port",
                    httpContext.Request.Host.Port.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
            }
        }
    }

    /// <summary>
    /// Creates a loopback HttpClient that forwards the current scope's auth cookie to the core's
    /// HTTPS listener. The <see cref="CookieForwardingHandler"/> is resolved from the caller's
    /// scope on purpose: it must share the Blazor circuit's <see cref="CookieCaptureStore"/>,
    /// which an <c>IHttpClientFactory</c>-built handler does not.
    /// </summary>
    /// <param name="services">The caller's service provider (the Blazor circuit scope).</param>
    /// <param name="httpsPort">The core HTTPS listener port.</param>
    /// <returns>A loopback HttpClient with certificate-name-mismatch tolerance.</returns>
    private static HttpClient CreateLoopbackApiHttpClient(IServiceProvider services, int httpsPort)
    {
        var cookieHandler = services.GetRequiredService<CookieForwardingHandler>();
        cookieHandler.InnerHandler = new HttpClientHandler
        {
            ServerCertificateCustomValidationCallback = AcceptLoopbackCertificate,
        };

        return new HttpClient(cookieHandler)
        {
            BaseAddress = new Uri($"https://localhost:{httpsPort}"),
        };
    }

    /// <summary>
    /// Callback that accepts TLS certificate errors only when the sole issue is a
    /// hostname mismatch (e.g. connecting to localhost with a cert for cloud.dotnetcloud.net).
    /// The certificate chain, expiry, and root trust are still fully validated.
    /// </summary>
    private static bool AcceptLoopbackCertificate(object sender, System.Security.Cryptography.X509Certificates.X509Certificate? certificate, System.Security.Cryptography.X509Certificates.X509Chain? chain, System.Net.Security.SslPolicyErrors sslPolicyErrors)
    {
        // Accept if no errors, or if the only error is a name mismatch (loopback hostname
        // doesn't match the SAN on the production cert).
        return sslPolicyErrors == System.Net.Security.SslPolicyErrors.None
            || sslPolicyErrors == System.Net.Security.SslPolicyErrors.RemoteCertificateNameMismatch;
    }

    /// <summary>
    /// Determines whether a hostname is a private or local network host
    /// (e.g. LAN hostnames, .local domains, or RFC 1918 addresses).
    /// Used to auto-accept self-signed TLS certs for self-hosted installs.
    /// </summary>
    private static bool IsPrivateOrLocalHost(string host)
    {
        if (string.IsNullOrWhiteSpace(host))
        {
            return false;
        }

        // Single-label hostnames (no dots) are always local/LAN (e.g. "mint22")
        if (!host.Contains('.'))
        {
            return true;
        }

        // .local mDNS domains
        if (host.EndsWith(".local", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        // Check for RFC 1918 / link-local IP addresses
        if (System.Net.IPAddress.TryParse(host, out var ip))
        {
            var bytes = ip.GetAddressBytes();
            if (bytes.Length == 4)
            {
                return bytes[0] == 10
                    || (bytes[0] == 172 && bytes[1] >= 16 && bytes[1] <= 31)
                    || (bytes[0] == 192 && bytes[1] == 168)
                    || (bytes[0] == 169 && bytes[1] == 254);
            }
        }

        return false;
    }
}
