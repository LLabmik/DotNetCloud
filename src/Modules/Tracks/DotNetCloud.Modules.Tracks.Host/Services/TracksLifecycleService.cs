using DotNetCloud.Core.Authorization;
using DotNetCloud.Core.Grpc;
using DotNetCloud.Core.Grpc.Lifecycle;
using DotNetCloud.Core.Services;
using DotNetCloud.Core.Modules;
using Grpc.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using HealthCheckService = Microsoft.Extensions.Diagnostics.HealthChecks.HealthCheckService;
using HostHealthStatus = Microsoft.Extensions.Diagnostics.HealthChecks.HealthStatus;

namespace DotNetCloud.Modules.Tracks.Host.Services;

/// <summary>
/// gRPC lifecycle service for the Tracks module.
/// Receives lifecycle commands (initialize, start, stop, health check) from the core supervisor.
/// </summary>
public sealed class TracksLifecycleService : TrackedModuleLifecycleBase
{
    private readonly TracksModule _module;
    private readonly IBackgroundServiceTracker? _tracker;
    private readonly ILogger<TracksLifecycleService> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="TracksLifecycleService"/> class.
    /// </summary>
    public TracksLifecycleService(TracksModule module, ILogger<TracksLifecycleService> logger,
        IBackgroundServiceTracker? tracker = null)
    {
        _module = module;
        _logger = logger;
        _tracker = tracker;
    }

    /// <inheritdoc />
    protected override IBackgroundServiceTracker? BackgroundServiceTracker => _tracker;

    /// <inheritdoc />
    public override async Task<InitializeResponse> Initialize(InitializeRequest request, ServerCallContext context)
    {
        try
        {
            var config = request.Configuration.ToDictionary(kv => kv.Key, kv => (object)kv.Value);
            var initContext = new ModuleInitializationContext
            {
                ModuleId = request.ModuleId,
                Services = context.GetHttpContext().RequestServices,
                Configuration = config,
                SystemCaller = CallerContext.CreateSystemContext()
            };
            await _module.InitializeAsync(initContext, context.CancellationToken);
            return new InitializeResponse { Success = true };
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to initialize Tracks module");
            return new InitializeResponse { Success = false, ErrorMessage = ex.Message };
        }
    }

    /// <inheritdoc />
    public override async Task<StartResponse> Start(StartRequest request, ServerCallContext context)
    {
        try
        {
            await _module.StartAsync(context.CancellationToken);
            return new StartResponse { Success = true };
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to start Tracks module");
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
    public override Task<GetManifestResponse> GetManifest(GetManifestRequest request, ServerCallContext context)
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
