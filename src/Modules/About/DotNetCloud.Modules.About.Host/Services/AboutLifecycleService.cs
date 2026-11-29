using DotNetCloud.Core.Authorization;
using DotNetCloud.Core.Grpc;
using DotNetCloud.Core.Grpc.Lifecycle;
using DotNetCloud.Core.Modules;
using Grpc.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using HealthCheckService = Microsoft.Extensions.Diagnostics.HealthChecks.HealthCheckService;
using HostHealthStatus = Microsoft.Extensions.Diagnostics.HealthChecks.HealthStatus;
using IAuditLogger = DotNetCloud.Core.Capabilities.IAuditLogger;
using AuditEntry = DotNetCloud.Core.Capabilities.AuditEntry;
using AuditAction = DotNetCloud.Core.Capabilities.AuditAction;

namespace DotNetCloud.Modules.About.Host.Services;

/// <summary>
/// Implements the <see cref="ModuleLifecycle.ModuleLifecycleBase"/> gRPC service
/// so the core supervisor can control this module's lifecycle and check health.
/// </summary>
public sealed class AboutLifecycleService : TrackedModuleLifecycleBase
{
    private readonly AboutModule _module;
    private readonly IAuditLogger _auditLogger;
    private readonly ILogger<AboutLifecycleService> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="AboutLifecycleService"/> class.
    /// </summary>
    public AboutLifecycleService(AboutModule module, IAuditLogger auditLogger, ILogger<AboutLifecycleService> logger)
    {
        _module = module;
        _auditLogger = auditLogger;
        _logger = logger;
    }

    /// <inheritdoc />
    public override async Task<InitializeResponse> Initialize(
        InitializeRequest request, ServerCallContext context)
    {
        try
        {
            _logger.LogInformation("Initializing About module via gRPC: {ModuleId}", request.ModuleId);

            var config = request.Configuration
                .ToDictionary(kv => kv.Key, kv => (object)kv.Value);

            var initContext = new ModuleInitializationContext
            {
                ModuleId = request.ModuleId,
                Services = context.GetHttpContext().RequestServices,
                Configuration = config,
                SystemCaller = Core.Authorization.CallerContext.CreateSystemContext()
            };

            await _module.InitializeAsync(initContext, context.CancellationToken);

            await _auditLogger.LogAsync(new AuditEntry
            {
                Caller = Core.Authorization.CallerContext.CreateSystemContext(),
                ModuleId = "dotnetcloud.about",
                Action = AuditAction.Read,
                EntityType = "Module",
                EntityId = Guid.CreateVersion7(),
                Description = "initialize-module",
            }, context.CancellationToken);

            return new InitializeResponse { Success = true };
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to initialize About module");
            return new InitializeResponse { Success = false, ErrorMessage = ex.Message };
        }
    }

    /// <inheritdoc />
    public override async Task<StartResponse> Start(
        StartRequest request, ServerCallContext context)
    {
        try
        {
            await _module.StartAsync(context.CancellationToken);
            return new StartResponse { Success = true };
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to start About module");
            return new StartResponse { Success = false, ErrorMessage = ex.Message };
        }
    }

    /// <summary>
    /// The module this host runs, so a stop reaches the module's own cleanup.
    /// </summary>
    protected override IModuleLifecycle? Module => _module;

    /// <summary>
    /// The host's container, for the health checks the base runs on this host's behalf.
    /// </summary>
    /// <param name="context">The call context.</param>
    /// <returns>The services of this call.</returns>
    protected override IServiceProvider? ResolveServices(ServerCallContext context) =>
        context.GetHttpContext().RequestServices;

    /// <inheritdoc />
    public override Task<GetManifestResponse> GetManifest(
        GetManifestRequest request, ServerCallContext context)
    {
        var manifest = _module.Manifest;
        var response = new GetManifestResponse
        {
            ModuleId = manifest.Id,
            Name = manifest.Name,
            Version = manifest.Version
        };
        response.RequiredCapabilities.AddRange(manifest.RequiredCapabilities);
        response.PublishedEvents.AddRange(manifest.PublishedEvents);
        response.SubscribedEvents.AddRange(manifest.SubscribedEvents);

        return Task.FromResult(response);
    }
}
