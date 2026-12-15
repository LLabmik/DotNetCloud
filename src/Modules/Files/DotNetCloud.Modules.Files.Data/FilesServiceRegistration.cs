using DotNetCloud.Core.Capabilities;
using DotNetCloud.Core.Events;
using DotNetCloud.Core.Services;
using DotNetCloud.Modules.Files.Data.Services;
using DotNetCloud.Modules.Files.Data.Security;
using DotNetCloud.Modules.Files.Data.Services.Background;
using DotNetCloud.Modules.Files.Events;
using DotNetCloud.Modules.Files.Options;
using DotNetCloud.Modules.Files.Services;
using System.Net.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace DotNetCloud.Modules.Files.Data;

/// <summary>
/// Extension methods for registering Files module services in the DI container.
/// </summary>
public static class FilesServiceRegistration
{
    /// <summary>
    /// Registers all Files module service implementations in the DI container.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <param name="configuration">Optional configuration.</param>
    /// <param name="includeBackgroundServices">
    /// Whether to register the Files-owned background workers and event handlers. Modules that only
    /// consume Files data (Music, Video) pass <see langword="false"/> so cleanup does not run in
    /// three processes against the same rows.
    /// </param>
    public static IServiceCollection AddFilesServices(
        this IServiceCollection services,
        IConfiguration? configuration = null,
        bool includeBackgroundServices = true)
    {
        services.TryAddSingleton<IBackgroundServiceTracker, BackgroundServiceTracker>();

        // Bind options from configuration or use defaults
        if (configuration is not null)
        {
            services.Configure<VersionRetentionOptions>(configuration.GetSection(VersionRetentionOptions.SectionName));
            services.Configure<TrashRetentionOptions>(configuration.GetSection(TrashRetentionOptions.SectionName));
            services.Configure<QuotaOptions>(configuration.GetSection(QuotaOptions.SectionName));
            services.Configure<CollaboraOptions>(configuration.GetSection(CollaboraOptions.SectionName));
            services.Configure<FileUploadOptions>(configuration.GetSection(FileUploadOptions.SectionName));
            services.Configure<FileSystemOptions>(configuration.GetSection(FileSystemOptions.SectionName));
            services.Configure<AdminSharedFolderOptions>(configuration.GetSection(AdminSharedFolderOptions.SectionName));
            services.Configure<DefaultUserContentOptions>(configuration.GetSection(DefaultUserContentOptions.SectionName));
        }
        else
        {
            services.Configure<VersionRetentionOptions>(_ => { }); // use defaults
            services.Configure<TrashRetentionOptions>(_ => { }); // use defaults
            services.Configure<QuotaOptions>(_ => { }); // use defaults
            services.Configure<CollaboraOptions>(_ => { }); // use defaults
            services.Configure<FileUploadOptions>(_ => { }); // use defaults
            services.Configure<FileSystemOptions>(_ => { }); // use defaults
            services.Configure<AdminSharedFolderOptions>(_ => { }); // use defaults
            services.Configure<DefaultUserContentOptions>(_ => { }); // use defaults
        }

        // File scanner (NoOp until a real scanner such as ClamAV is integrated)
        services.AddSingleton<IFileScanner, NoOpFileScanner>();

        // Database-backed services (Scoped)
        services.AddScoped<IShareAccessMembershipResolver, CapabilityShareAccessMembershipResolver>();
        services.AddScoped<IAdminSharedFolderPathValidator, AdminSharedFolderPathValidator>();
        services.AddScoped<IAdminSharedFolderService, AdminSharedFolderService>();
        services.AddScoped<IPermissionService, PermissionService>();
        services.AddScoped<IFileService, FileService>();
        services.AddScoped<DotNetCloud.Core.Modules.FileHandlers.IModuleOwnedFileStore, ModuleOwnedFileStore>();
        services.AddScoped<IChunkedUploadService, ChunkedUploadService>();
        services.AddScoped<IDownloadService, DownloadService>();
        services.AddScoped<IWholeFileStorageService, WholeFileStorageService>();
        services.AddScoped<IFileDirectory, FileDirectoryService>();
        services.AddScoped<IVersionService, VersionService>();
        services.AddScoped<IShareService, ShareService>();
        services.AddScoped<ITrashService, TrashService>();
        services.AddScoped<IQuotaService, QuotaService>();
        services.AddScoped<ITagService, TagService>();
        services.AddScoped<ICommentService, CommentService>();
        services.AddScoped<ISyncService, SyncService>();
        services.AddScoped<ISyncDeviceResolver, SyncDeviceResolver>();
        services.AddScoped<ISyncFolderRegistrationService, SyncFolderRegistrationService>();
        services.AddScoped<IDeviceContext, DeviceContext>();
        services.AddSingleton<ISyncChangeNotifier, SyncChangeNotifier>();
        services.AddScoped<IStorageMetricsService, StorageMetricsService>();
        services.AddSingleton<IVideoFrameExtractor, FfmpegVideoFrameExtractor>();
        services.AddSingleton<IPdfPageRenderer, PdftoppmPdfPageRenderer>();
        services.AddSingleton<IThumbnailService, ThumbnailService>();
        services.AddScoped<IMediaCaptureTimeService, MediaCaptureTimeService>();

        if (includeBackgroundServices)
        {
            // Event-driven thumbnail generation for uploaded images
            services.AddSingleton<FileUploadedThumbnailHandler>();
            services.AddSingleton<IEventHandler<FileUploadedEvent>>(sp =>
                sp.GetRequiredService<FileUploadedThumbnailHandler>());

            // User deletion cleanup — removes all files data when a user is deleted
            services.AddSingleton<Events.UserDeletedEventSubscriber>();
            services.AddSingleton<IEventHandler<UserDeletedEvent>>(sp =>
                sp.GetRequiredService<Events.UserDeletedEventSubscriber>());
        }

        // WOPI / Collabora services (Scoped for DB access)
        services.AddScoped<IWopiService, WopiService>();
        services.AddScoped<IWopiTokenService, WopiTokenService>();
        services.AddScoped<IWopiProofKeyValidator, WopiProofKeyValidator>();

        // Collabora discovery service (Singleton — caches discovery results)
        services.AddSingleton<ICollaboraDiscoveryService, CollaboraDiscoveryService>();

        // Effective Collabora options: administrator edits (SystemSettings, module
        // dotnetcloud.files) layered over the configuration-bound values. Every Collabora consumer
        // resolves its options through this provider — that is what makes /admin/collabora
        // authoritative instead of writing to a store nothing reads.
        services.AddSingleton<ICollaboraSettingsProvider, CollaboraSettingsProvider>();

        // Effective file versioning policy: /admin/files settings (module dotnetcloud.files, keys
        // VersionRetention:*) layered over Files:VersionRetention configuration. Version creation and
        // the retention pass both resolve the policy here, so the admin page is authoritative.
        services.AddSingleton<IFileVersioningSettingsProvider, FileVersioningSettingsProvider>();
        services.AddScoped<IVersionRetentionService, VersionRetentionService>();

        // Default user content: template reader, importer, convergence state machine and queue.
        // The settings provider layers the /admin/files toggle over the configuration baseline.
        services.AddSingleton<IDefaultUserContentSettingsProvider, DefaultUserContentSettingsProvider>();
        services.AddSingleton<DefaultUserContentStore>();
        services.AddScoped<FileImportService>();
        services.AddScoped<DefaultUserContentProvisioner>();
        services.AddScoped<DefaultUserContentQueue>();
        services.AddScoped<DefaultUserContentAdminService>();

        // Session tracker (Singleton — in-memory concurrent session enforcement)
        services.AddSingleton<IWopiSessionTracker, WopiSessionTracker>();

        // HTTP client for Collabora discovery
        services.AddHttpClient("Collabora")
            .ConfigurePrimaryHttpMessageHandler(sp =>
            {
                var options = sp.GetRequiredService<ICollaboraSettingsProvider>().Current;
                var handler = new HttpClientHandler();

                if (options.AllowInsecureTls)
                {
                    handler.ServerCertificateCustomValidationCallback = LoopbackTlsCertificateValidator.Validate;
                }

                return handler;
            });

        // Health check for Collabora
        services.AddHealthChecks()
            .AddCheck<CollaboraHealthCheck>("collabora_online");

        // Collabora process manager (singleton BackgroundService — manages built-in CODE process)
        services.AddSingleton<CollaboraProcessManager>();
        services.AddSingleton<ICollaboraProcessManager>(sp => sp.GetRequiredService<CollaboraProcessManager>());
        services.AddHostedService(sp => sp.GetRequiredService<CollaboraProcessManager>());

        services.AddSingleton<ICoreCapabilitiesClient, CoreCapabilitiesClient>();
        services.AddSingleton<IGroupDirectory, GrpcGroupDirectory>();
        // User directory capability over gRPC — lets the WOPI CheckFileInfo response report the
        // editor's display name (Collabora shows UserFriendlyName for co-editors), instead of
        // falling back to the raw user GUID.
        services.AddSingleton<IUserDirectory, GrpcUserDirectory>();

        services.AddSingleton<AdminSharedFolderMaintenanceService>();
        services.AddSingleton<IAdminSharedFolderMaintenanceScheduler>(sp => sp.GetRequiredService<AdminSharedFolderMaintenanceService>());
        services.AddHostedService(sp => sp.GetRequiredService<AdminSharedFolderMaintenanceService>());

        // Background services. Registered once, by the Files host only: Music and Video call this
        // method for data access and must not start a second copy of every cleanup loop.
        services.AddScoped<IWholeFileBlobIntegrityService, WholeFileBlobIntegrityService>();

        if (includeBackgroundServices)
        {
            services.AddHostedService<UploadSessionCleanupService>();
            services.AddHostedService<TrashCleanupService>();
            services.AddHostedService<QuotaRecalculationService>();
            services.AddHostedService<VersionCleanupService>();
            services.AddHostedService<TempFileCleanupService>();
            // ShareExpiryNotificationService is registered by the Files host alone — see
            // AddShareExpiryNotifications below.
            services.AddHostedService<ExpiredShareCleanupService>();
            services.AddHostedService<WholeFileBlobSweepService>();

            // One-shot backfill of EXIF capture times for image nodes that lack one (photos uploaded
            // before the capture hook, or through a path that did not capture it).
            services.AddHostedService<MediaCaptureBackfillService>();

            // Drains the default-content provisioning queue (start-up sweep, daily pass, admin enqueue).
            services.AddHostedService<DefaultUserContentRetryService>();

            // The sweep above reclaims orphaned blobs; the audit below reports the mirror-image failure —
            // a whole-file media version whose blob is missing entirely, which is silent data loss.
            services.AddHostedService<WholeFileBlobIntegrityAuditService>();
        }

        return services;
    }

    /// <summary>
    /// Adds only the Files services needed by Blazor UI components rendered in Core.Server.
    /// Excludes background services, event handlers, and health checks that should only
    /// run in the module host process.
    /// </summary>
    public static IServiceCollection AddFilesUiServices(this IServiceCollection services, IConfiguration? configuration = null)
    {
        services.TryAddSingleton<IBackgroundServiceTracker, BackgroundServiceTracker>();

        // Bind options
        if (configuration is not null)
        {
            services.Configure<VersionRetentionOptions>(configuration.GetSection(VersionRetentionOptions.SectionName));
            services.Configure<TrashRetentionOptions>(configuration.GetSection(TrashRetentionOptions.SectionName));
            services.Configure<QuotaOptions>(configuration.GetSection(QuotaOptions.SectionName));
            services.Configure<CollaboraOptions>(configuration.GetSection(CollaboraOptions.SectionName));
            services.Configure<FileUploadOptions>(configuration.GetSection(FileUploadOptions.SectionName));
            services.Configure<FileSystemOptions>(configuration.GetSection(FileSystemOptions.SectionName));
            services.Configure<AdminSharedFolderOptions>(configuration.GetSection(AdminSharedFolderOptions.SectionName));
            services.Configure<DefaultUserContentOptions>(configuration.GetSection(DefaultUserContentOptions.SectionName));
        }

        // File scanner
        services.AddSingleton<IFileScanner, NoOpFileScanner>();

        // Database-backed services (Scoped)
        services.AddScoped<IShareAccessMembershipResolver, CapabilityShareAccessMembershipResolver>();
        services.AddScoped<IAdminSharedFolderPathValidator, AdminSharedFolderPathValidator>();
        services.AddScoped<IAdminSharedFolderService, AdminSharedFolderService>();
        services.AddScoped<IPermissionService, PermissionService>();
        services.AddScoped<IFileService, FileService>();
        services.AddScoped<DotNetCloud.Core.Modules.FileHandlers.IModuleOwnedFileStore, ModuleOwnedFileStore>();
        services.AddScoped<IChunkedUploadService, ChunkedUploadService>();
        services.AddScoped<IDownloadService, DownloadService>();
        services.AddScoped<IWholeFileStorageService, WholeFileStorageService>();
        services.AddScoped<IFileDirectory, FileDirectoryService>();
        services.AddScoped<IVersionService, VersionService>();
        services.AddScoped<IShareService, ShareService>();
        services.AddScoped<ITrashService, TrashService>();
        services.AddScoped<IQuotaService, QuotaService>();
        services.AddScoped<ITagService, TagService>();
        services.AddScoped<ICommentService, CommentService>();
        services.AddScoped<ISyncService, SyncService>();
        services.AddScoped<ISyncDeviceResolver, SyncDeviceResolver>();
        services.AddScoped<ISyncFolderRegistrationService, SyncFolderRegistrationService>();
        services.AddScoped<IDeviceContext, DeviceContext>();
        services.AddSingleton<ISyncChangeNotifier, SyncChangeNotifier>();
        services.AddScoped<IStorageMetricsService, StorageMetricsService>();
        services.AddSingleton<IVideoFrameExtractor, FfmpegVideoFrameExtractor>();
        services.AddSingleton<IPdfPageRenderer, PdftoppmPdfPageRenderer>();
        services.AddSingleton<IThumbnailService, ThumbnailService>();
        services.AddScoped<IMediaCaptureTimeService, MediaCaptureTimeService>();

        // WOPI / Collabora services
        services.AddScoped<IWopiService, WopiService>();
        services.AddScoped<IWopiTokenService, WopiTokenService>();
        services.AddScoped<IWopiProofKeyValidator, WopiProofKeyValidator>();
        services.AddSingleton<ICollaboraDiscoveryService, CollaboraDiscoveryService>();
        services.AddSingleton<IWopiSessionTracker, WopiSessionTracker>();

        // Settings providers are registered here too: the Files UI components rendered in-process by
        // Core.Server (FileBrowser) and the httpx client factories above resolve them.
        services.AddSingleton<ICollaboraSettingsProvider, CollaboraSettingsProvider>();
        services.AddSingleton<IFileVersioningSettingsProvider, FileVersioningSettingsProvider>();

        // Default-content settings are read by the in-process Files UI (quota bar, browser badges).
        services.AddSingleton<IDefaultUserContentSettingsProvider, DefaultUserContentSettingsProvider>();
        services.AddSingleton<DefaultUserContentStore>();

        // HTTP client for Collabora discovery
        services.AddHttpClient("Collabora")
            .ConfigurePrimaryHttpMessageHandler(sp =>
            {
                var options = sp.GetRequiredService<ICollaboraSettingsProvider>().Current;
                var handler = new HttpClientHandler();
                if (options.AllowInsecureTls)
                    handler.ServerCertificateCustomValidationCallback = LoopbackTlsCertificateValidator.Validate;
                return handler;
            });

        // NOTE: Background services (UploadSessionCleanupService, TrashCleanupService,
        // QuotaRecalculationService, VersionCleanupService, TempFileCleanupService,
        // ShareExpiryNotificationService, ExpiredShareCleanupService,
        // CollaboraProcessManager, AdminSharedFolderMaintenanceService),
        // event handlers (FileUploadedThumbnailHandler, UserDeletedEventSubscriber),
        // health checks, and admin reindex dispatchers are NOT registered here —
        // they run only in the module host process.

        return services;
    }

    /// <summary>
    /// Registers the share-expiry notification sweep, which raises a platform event for each share
    /// that is about to expire.
    /// </summary>
    /// <remarks>
    /// Deliberately not part of <see cref="AddFilesServices"/>: the media hosts (Photos, Music,
    /// Video) reuse the Files services to browse the same library, so the sweep would otherwise run
    /// in four processes and raise four deliveries for one expiring share. It belongs to the host
    /// that owns the shares.
    /// </remarks>
    /// <param name="services">The service collection.</param>
    /// <returns>The service collection for chaining.</returns>
    public static IServiceCollection AddShareExpiryNotifications(this IServiceCollection services)
    {
        services.AddHostedService<ShareExpiryNotificationService>();
        return services;
    }
}
