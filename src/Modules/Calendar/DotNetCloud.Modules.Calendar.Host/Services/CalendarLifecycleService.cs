using DotNetCloud.Core.Grpc;
using DotNetCloud.Core.Grpc.Lifecycle;
using DotNetCloud.Core.Services;
using DotNetCloud.Core.Modules;
using Grpc.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using HealthCheckService = Microsoft.Extensions.Diagnostics.HealthChecks.HealthCheckService;
using HostHealthStatus = Microsoft.Extensions.Diagnostics.HealthChecks.HealthStatus;

namespace DotNetCloud.Modules.Calendar.Host.Services;

/// <summary>
/// Implements the <see cref="ModuleLifecycle.ModuleLifecycleBase"/> gRPC service
/// so the core supervisor can control the Calendar module's lifecycle and check health.
/// </summary>
public sealed class CalendarLifecycleService : TrackedModuleLifecycleBase
{
    private readonly CalendarModule _module;
    private readonly IBackgroundServiceTracker? _tracker;
    private readonly ILogger<CalendarLifecycleService> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="CalendarLifecycleService"/> class.
    /// </summary>
    public CalendarLifecycleService(CalendarModule module, ILogger<CalendarLifecycleService> logger,
        IBackgroundServiceTracker? tracker = null)
    {
        _module = module;
        _logger = logger;
        _tracker = tracker;
    }

    /// <inheritdoc />
    protected override IBackgroundServiceTracker? BackgroundServiceTracker => _tracker;

    /// <inheritdoc />
    public override async Task<InitializeResponse> Initialize(
        InitializeRequest request, ServerCallContext context)
    {
        try
        {
            _logger.LogInformation("Initializing Calendar module via gRPC: {ModuleId}", request.ModuleId);

            var config = request.Configuration
                .ToDictionary(kv => kv.Key, kv => (object)kv.Value);

            var initContext = new ModuleInitializationContext
            {
                ModuleId = request.ModuleId,
                Services = GetServiceProvider(context),
                Configuration = config,
                SystemCaller = Core.Authorization.CallerContext.CreateSystemContext()
            };

            await _module.InitializeAsync(initContext, context.CancellationToken);

            return new InitializeResponse { Success = true };
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to initialize Calendar module");
            return new InitializeResponse
            {
                Success = false,
                ErrorMessage = ex.Message
            };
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
            _logger.LogError(ex, "Failed to start Calendar module");
            return new StartResponse
            {
                Success = false,
                ErrorMessage = ex.Message
            };
        }
    }

    /// <inheritdoc />
    public override async Task<StopResponse> Stop(
        StopRequest request, ServerCallContext context)
    {
        try
        {
            await _module.StopAsync(context.CancellationToken);

            // Acknowledging the stop is not enough: the supervisor waits for this process to exit
            // and force-kills it once GracefulShutdownTimeout expires. Ending the host after the
            // response has been written turns a 10 s force kill into a clean millisecond exit.
            var lifetime = context.GetHttpContext().RequestServices
                .GetRequiredService<IHostApplicationLifetime>();
            context.GetHttpContext().Response.OnCompleted(() =>
            {
                lifetime.StopApplication();
                return Task.CompletedTask;
            });

            return new StopResponse { Success = true };
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to stop Calendar module");
            return new StopResponse
            {
                Success = false,
                ErrorMessage = ex.Message
            };
        }
    }

    /// <inheritdoc />
    public override async Task<HealthCheckResponse> HealthCheck(
        HealthCheckRequest request, ServerCallContext context)
    {
        // Report what this host's own health checks say: a constant "healthy" hid every failure
        // from the supervisor's aggregate and made a dev deploy's health gate meaningless.
        var healthChecks = context.GetHttpContext().RequestServices
            .GetRequiredService<HealthCheckService>();
        var report = await healthChecks.CheckHealthAsync(context.CancellationToken).ConfigureAwait(false);

        var failing = report.Entries
            .Where(entry => entry.Value.Status != HostHealthStatus.Healthy)
            .Select(entry => $"{entry.Key}: {entry.Value.Description ?? entry.Value.Status.ToString()}")
            .ToList();

        var response = new HealthCheckResponse
        {
            Status = report.Status switch
            {
                HostHealthStatus.Unhealthy => HealthStatus.Unhealthy,
                HostHealthStatus.Degraded => HealthStatus.Degraded,
                _ => HealthStatus.Healthy,
            },
            Description = failing.Count == 0
                ? $"Calendar module is healthy ({report.Entries.Count} check(s))"
                : string.Join("; ", failing),
        };
        response.Metadata.Add("module_id", _module.Manifest.Id);
        response.Metadata.Add("version", _module.Manifest.Version);

        return response;
    }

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

    private static IServiceProvider GetServiceProvider(ServerCallContext context)
    {
        var httpContext = context.GetHttpContext();
        return httpContext.RequestServices;
    }
}
