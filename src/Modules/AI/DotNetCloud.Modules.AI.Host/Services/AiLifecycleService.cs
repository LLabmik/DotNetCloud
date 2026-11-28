using DotNetCloud.Core.Grpc;
using DotNetCloud.Core.Grpc.Lifecycle;
using DotNetCloud.Core.Modules;
using Grpc.Core;

namespace DotNetCloud.Modules.AI.Host.Services;

/// <summary>
/// Lifecycle gRPC service for the AI module.
/// Allows the core supervisor to initialize, start, stop, health-check, and inspect the AI module.
/// </summary>
public sealed class AiLifecycleService : TrackedModuleLifecycleBase
{
    private readonly AiModule _module;
    private readonly ILogger<AiLifecycleService> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="AiLifecycleService"/> class.
    /// </summary>
    public AiLifecycleService(AiModule module, ILogger<AiLifecycleService> logger)
    {
        _module = module;
        _logger = logger;
    }

    /// <inheritdoc />
    public override async Task<InitializeResponse> Initialize(
        InitializeRequest request, ServerCallContext context)
    {
        try
        {
            _logger.LogInformation("Initializing AI module via gRPC: {ModuleId}", request.ModuleId);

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

            return new InitializeResponse { Success = true };
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to initialize AI module");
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
            _logger.LogError(ex, "Failed to start AI module");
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
