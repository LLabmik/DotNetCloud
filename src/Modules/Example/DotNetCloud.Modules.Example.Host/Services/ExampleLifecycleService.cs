using DotNetCloud.Core.Grpc;
using DotNetCloud.Core.Grpc.Lifecycle;
using DotNetCloud.Core.Modules;
using Grpc.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using HealthCheckService = Microsoft.Extensions.Diagnostics.HealthChecks.HealthCheckService;
using HealthReport = Microsoft.Extensions.Diagnostics.HealthChecks.HealthReport;
using HostHealthStatus = Microsoft.Extensions.Diagnostics.HealthChecks.HealthStatus;

namespace DotNetCloud.Modules.Example.Host.Services;

/// <summary>
/// Implements the <see cref="ModuleLifecycle.ModuleLifecycleBase"/> gRPC service
/// so the core supervisor can control this module's lifecycle and check health.
/// </summary>
public sealed class ExampleLifecycleService : TrackedModuleLifecycleBase
{
    private readonly ExampleModule _module;
    private readonly ILogger<ExampleLifecycleService> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="ExampleLifecycleService"/> class.
    /// </summary>
    public ExampleLifecycleService(ExampleModule module, ILogger<ExampleLifecycleService> logger)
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
            _logger.LogInformation("Initializing example module via gRPC: {ModuleId}", request.ModuleId);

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
            _logger.LogError(ex, "Failed to initialize example module");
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
            _logger.LogError(ex, "Failed to start example module");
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
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to stop example module");
            return new StopResponse
            {
                Success = false,
                ErrorMessage = ex.Message
            };
        }

        // Acknowledging the stop is not enough: the supervisor waits for this process to exit and
        // force-kills it once GracefulShutdownTimeout expires. Ending the host once the response has
        // been written turns a 10 s force kill into a clean millisecond exit.
        var lifetime = GetServiceProvider(context).GetRequiredService<IHostApplicationLifetime>();
        context.GetHttpContext().Response.OnCompleted(() =>
        {
            lifetime.StopApplication();
            return Task.CompletedTask;
        });

        return new StopResponse { Success = true };
    }

    /// <inheritdoc />
    public override async Task<HealthCheckResponse> HealthCheck(
        HealthCheckRequest request, ServerCallContext context)
    {
        // Report what this host's own health checks say. Answering a constant "healthy" made the
        // supervisor's aggregate blind: /health/ready said all healthy while the module's database
        // was unreachable.
        var healthChecks = GetServiceProvider(context).GetRequiredService<HealthCheckService>();
        var report = await healthChecks.CheckHealthAsync(context.CancellationToken).ConfigureAwait(false);

        return ToHealthCheckResponse(report, _module.Manifest.Id, _module.Manifest.Version, "Example module");
    }

    /// <summary>
    /// Maps the host's health report onto the lifecycle contract.
    /// </summary>
    /// <param name="report">The report from the host's registered health checks.</param>
    /// <param name="moduleId">The module id reported in the metadata.</param>
    /// <param name="moduleVersion">The module version reported in the metadata.</param>
    /// <param name="moduleName">The module name used in the description.</param>
    /// <returns>The response the supervisor and <c>module dev</c> act on.</returns>
    public static HealthCheckResponse ToHealthCheckResponse(
        HealthReport report, string moduleId, string moduleVersion, string moduleName)
    {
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
                ? $"{moduleName} is healthy ({report.Entries.Count} check(s))"
                : string.Join("; ", failing),
        };
        response.Metadata.Add("module_id", moduleId);
        response.Metadata.Add("version", moduleVersion);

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
        // In a real module host, the IServiceProvider comes from the hosting DI container.
        // The ServerCallContext provides access to the host's HttpContext.
        var httpContext = context.GetHttpContext();
        return httpContext.RequestServices;
    }
}
