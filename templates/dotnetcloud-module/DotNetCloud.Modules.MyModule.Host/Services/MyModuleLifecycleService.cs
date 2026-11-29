using DotNetCloud.Core.Authorization;
using DotNetCloud.Core.Grpc;
using DotNetCloud.Core.Grpc.Lifecycle;
using DotNetCloud.Core.Modules;
using Grpc.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using HealthCheckService = Microsoft.Extensions.Diagnostics.HealthChecks.HealthCheckService;
using HostHealthStatus = Microsoft.Extensions.Diagnostics.HealthChecks.HealthStatus;

namespace DotNetCloud.Modules.MyModule.Host.Services;

/// <summary>
/// The lifecycle service the supervisor calls. Every module host must answer these five calls:
/// without them the core cannot initialise, start, stop or health-check the process.
/// </summary>
public sealed class MyModuleLifecycleService : TrackedModuleLifecycleBase
{
    private readonly MyModule _module;
    private readonly ILogger<MyModuleLifecycleService> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="MyModuleLifecycleService"/> class.
    /// </summary>
    public MyModuleLifecycleService(MyModule module, ILogger<MyModuleLifecycleService> logger)
    {
        _module = module;
        _logger = logger;
    }

    /// <inheritdoc />
    public override async Task<InitializeResponse> Initialize(
        InitializeRequest request,
        ServerCallContext context)
    {
        try
        {
            var configuration = request.Configuration
                .ToDictionary(pair => pair.Key, pair => (object)pair.Value);

            var initContext = new ModuleInitializationContext
            {
                ModuleId = request.ModuleId,
                Services = GetServiceProvider(context),
                Configuration = configuration,
                SystemCaller = CallerContext.CreateSystemContext(),
            };

            await _module.InitializeAsync(initContext, context.CancellationToken);
            return new InitializeResponse { Success = true };
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to initialize {ModuleId}", _module.Manifest.Id);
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
            _logger.LogError(ex, "Failed to start {ModuleId}", _module.Manifest.Id);
            return new StartResponse { Success = false, ErrorMessage = ex.Message };
        }
    }

    // Stop and HealthCheck live in TrackedModuleLifecycleBase so every host behaves the same way.
    // The base stops the module and ends the host process, and reports this host's registered
    // health checks. Override them only if your host genuinely needs different behaviour; the
    // two hooks below are the whole contract.
    //
    // HealthCheck only reports what you register: add your own checks in Program.cs with
    // builder.Services.AddHealthChecks().AddCheck<MyCheck>("my-check"). A host with no checks
    // reports healthy, and a failing check fails the deploy's health gate - as it should.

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
        GetManifestRequest request,
        ServerCallContext context)
    {
        var manifest = _module.Manifest;
        var response = new GetManifestResponse
        {
            ModuleId = manifest.Id,
            Name = manifest.Name,
            Version = manifest.Version,
        };
        response.RequiredCapabilities.AddRange(manifest.RequiredCapabilities);
        response.PublishedEvents.AddRange(manifest.PublishedEvents);
        response.SubscribedEvents.AddRange(manifest.SubscribedEvents);

        return Task.FromResult(response);
    }

    private static IServiceProvider GetServiceProvider(ServerCallContext context) =>
        context.GetHttpContext().RequestServices;
}
