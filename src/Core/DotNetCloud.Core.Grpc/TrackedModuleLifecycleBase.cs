using DotNetCloud.Core.Grpc.Lifecycle;
using DotNetCloud.Core.Modules;
using DotNetCloud.Core.Services;
using Grpc.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using HealthCheckService = Microsoft.Extensions.Diagnostics.HealthChecks.HealthCheckService;
using HealthReport = Microsoft.Extensions.Diagnostics.HealthChecks.HealthReport;
using HostHealthStatus = Microsoft.Extensions.Diagnostics.HealthChecks.HealthStatus;

namespace DotNetCloud.Core.Grpc;

/// <summary>
/// Base class for module lifecycle gRPC services that additionally reports the
/// module host's background service run status to the core's admin System page.
/// </summary>
/// <remarks>
/// <para>
/// Hosts that run background services override <see cref="BackgroundServiceTracker"/>
/// with the host's tracker singleton. Hosts without one return an empty list rather
/// than failing the call.
/// </para>
/// <para>
/// <see cref="EraseUserData"/> is implemented here so every module answers the account-erasure
/// contract (F12) the same way. A host that stores per-user data registers an
/// <see cref="IModuleUserErasureHandler"/> with <c>AddModuleUserErasureHandler&lt;T&gt;()</c>;
/// a host that does not answers <c>not_applicable</c> instead of failing, because "I hold nothing"
/// and "I could not erase" must not look the same to the orchestrator.
/// </para>
/// </remarks>
public abstract class TrackedModuleLifecycleBase : ModuleLifecycle.ModuleLifecycleBase
{
    private readonly IServiceProvider? _services;
    private readonly IModuleLifecycle? _module;

    /// <summary>
    /// Initializes a new instance of the <see cref="TrackedModuleLifecycleBase"/> class.
    /// </summary>
    protected TrackedModuleLifecycleBase()
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="TrackedModuleLifecycleBase"/> class.
    /// </summary>
    /// <param name="services">
    /// The host's container. Passing it is what lets this class implement <c>Stop</c> and
    /// <c>HealthCheck</c> for every module: the contract project does not reference
    /// <c>Grpc.AspNetCore.Server</c>, so the call's <c>HttpContext</c> is not reachable from here.
    /// </param>
    /// <param name="module">The module this host runs, so a stop reaches the module's own cleanup.</param>
    protected TrackedModuleLifecycleBase(IServiceProvider services, IModuleLifecycle? module = null)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _module = module;
    }

    /// <summary>
    /// Gets the module this host runs.
    /// </summary>
    /// <remarks>
    /// Hosts that cannot pass it to the constructor override this instead; a null module means the
    /// stop only ends the process.
    /// </remarks>
    protected virtual IModuleLifecycle? Module => _module;

    /// <summary>
    /// Gets the host's container for one call.
    /// </summary>
    /// <remarks>
    /// Overriding this is what a host does instead of threading a provider through its constructor:
    /// <c>context.GetHttpContext().RequestServices</c>. Null means the host passed neither, and health
    /// then reports unhealthy rather than pretending.
    /// </remarks>
    /// <param name="context">The call context.</param>
    /// <returns>The services, or null.</returns>
    protected virtual IServiceProvider? ResolveServices(ServerCallContext context) => _services;

    /// <summary>
    /// Stops the module and ends the host process, so the supervisor does not have to kill it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Acknowledging the stop is not enough: the supervisor waits for the process to exit and
    /// force-kills it once <c>GracefulShutdownTimeout</c> expires. Every module that acknowledged a
    /// stop without exiting cost the full window on every deploy and every <c>module stop</c>.
    /// </para>
    /// <para>
    /// The process is ended only after the response has been written, so the supervisor still sees an
    /// acknowledged stop.
    /// </para>
    /// </remarks>
    /// <param name="request">The stop request.</param>
    /// <param name="context">The call context.</param>
    /// <returns>The stop response.</returns>
    public override async Task<StopResponse> Stop(StopRequest request, ServerCallContext context)
    {
        // Marks the shutdown as requested, so the host's stopping diagnostics do not report the
        // supervisor's own stop as an unexplained one.
        ResolveServices(context)?.GetService<ModuleShutdownDiagnostics>()?.MarkStopRequestedBySupervisor();

        try
        {
            var module = Module;
            if (module is not null)
            {
                await module.StopAsync(context.CancellationToken).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            return new StopResponse { Success = false, ErrorMessage = ex.Message };
        }

        // Synchronous by design: the host begins graceful shutdown, which drains this in-flight call
        // before the process exits, so the supervisor still sees an acknowledged stop and never has to
        // force-kill the module.
        ResolveServices(context)?.GetService<IHostApplicationLifetime>()?.StopApplication();
        return new StopResponse { Success = true };
    }

    /// <summary>
    /// Answers with what the host's own registered health checks say.
    /// </summary>
    /// <remarks>
    /// The alternative — each host answering a constant <c>Healthy</c> — made the supervisor's
    /// aggregate blind: <c>/health/ready</c> said every module was healthy while a module's database
    /// was unreachable, and a dev deploy could never fail its health gate.
    /// </remarks>
    /// <param name="request">The health request.</param>
    /// <param name="context">The call context.</param>
    /// <returns>The mapped health response.</returns>
    public override async Task<HealthCheckResponse> HealthCheck(
        HealthCheckRequest request, ServerCallContext context)
    {
        var response = new HealthCheckResponse();
        var moduleId = Environment.GetEnvironmentVariable("DOTNETCLOUD_MODULE_ID") ?? "unknown";
        var version = Environment.GetEnvironmentVariable("DOTNETCLOUD_MODULE_VERSION") ?? "unknown";

        try
        {
            var services = ResolveServices(context);
            if (services is null)
            {
                response.Status = HealthStatus.Unhealthy;
                response.Description = "The host did not pass its service provider to the lifecycle base.";
            }
            else
            {
                var healthChecks = services.GetService<HealthCheckService>();
                if (healthChecks is null)
                {
                    response.Status = HealthStatus.Unhealthy;
                    response.Description = "The host registers no health checks.";
                }
                else
                {
                    var report = await healthChecks
                        .CheckHealthAsync(context.CancellationToken)
                        .ConfigureAwait(false);
                    response.Status = MapHealthStatus(report);
                    response.Description = DescribeHealth(report, moduleId);
                }
            }
        }
        catch (Exception ex)
        {
            response.Status = HealthStatus.Unhealthy;
            response.Description = $"The health check threw: {ex.Message}";
        }

        response.Metadata.Add("module_id", moduleId);
        response.Metadata.Add("version", version);
        return response;
    }

    /// <summary>
    /// Maps the host's health status onto the lifecycle contract.
    /// </summary>
    /// <param name="report">The report from the host's registered checks.</param>
    /// <returns>The contract status.</returns>
    public static HealthStatus MapHealthStatus(HealthReport report) =>
        report.Status switch
        {
            HostHealthStatus.Unhealthy => HealthStatus.Unhealthy,
            HostHealthStatus.Degraded => HealthStatus.Degraded,
            _ => HealthStatus.Healthy,
        };

    /// <summary>
    /// Describes a health report, naming the checks that are not healthy.
    /// </summary>
    /// <param name="report">The report.</param>
    /// <param name="moduleId">The module id, used when everything is healthy.</param>
    /// <returns>One line.</returns>
    public static string DescribeHealth(HealthReport report, string moduleId)
    {
        var failing = report.Entries
            .Where(entry => entry.Value.Status != HostHealthStatus.Healthy)
            .Select(entry => $"{entry.Key}: {entry.Value.Description ?? entry.Value.Status.ToString()}")
            .ToList();

        return failing.Count == 0
            ? $"{moduleId} is healthy ({report.Entries.Count} check(s))"
            : string.Join("; ", failing);
    }
    /// <summary>
    /// Gets the background service tracker for this host, or <c>null</c> when the host
    /// does not track background services.
    /// </summary>
    protected virtual IBackgroundServiceTracker? BackgroundServiceTracker => null;

    /// <inheritdoc />
    public override Task<GetBackgroundServicesResponse> GetBackgroundServices(
        GetBackgroundServicesRequest request,
        ServerCallContext context) =>
        Task.FromResult(BackgroundServiceTracker?.ToResponse() ?? new GetBackgroundServicesResponse());

    /// <inheritdoc />
    public override async Task<EraseUserDataResponse> EraseUserData(
        EraseUserDataRequest request,
        ServerCallContext context)
    {
        var moduleId = Environment.GetEnvironmentVariable("DOTNETCLOUD_MODULE_ID");
        var handler = ModuleUserErasureHandlers.Resolve(moduleId);

        if (handler is null)
        {
            // No handler means the module holds no per-user data. Reporting success with
            // not_applicable keeps the orchestrator honest without pretending data was erased.
            return new EraseUserDataResponse { Acknowledged = true, NotApplicable = true };
        }

        if (!Guid.TryParse(request.UserId, out var userId) || userId == Guid.Empty)
        {
            return new EraseUserDataResponse
            {
                Acknowledged = false,
                Error = "user_id must be a non-empty GUID.",
            };
        }

        _ = Guid.TryParse(request.RequestId, out var requestId);

        var erasureContext = new ModuleUserErasureContext(
            requestId,
            userId,
            request.Scopes.ToArray());

        ModuleUserErasureResult result;
        try
        {
            result = await handler.EraseAsync(erasureContext, context.CancellationToken);
        }
        catch (Exception ex)
        {
            result = ModuleUserErasureResult.Failed(ex.Message);
        }

        var response = new EraseUserDataResponse
        {
            Acknowledged = result.Acknowledged,
            NotApplicable = result.NotApplicable,
            Error = result.Error ?? string.Empty,
        };

        foreach (var (scope, count) in result.DeletedCounts)
        {
            response.DeletedCounts[scope] = count;
        }

        return response;
    }
}
