using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using DotNetCloud.Core.Data.Context;
using DotNetCloud.Core.Data.Naming;
using DotNetCloud.Core.Data.Services;
using DotNetCloud.Core.Grpc;
using DotNetCloud.Core.Grpc.Lifecycle;
using DotNetCloud.Core.Modules;
using DotNetCloud.Core.Modules.Supervisor;
using DotNetCloud.Core.Server.ModuleLoading;
using DotNetCloud.Core.Server.Quotas;
using DotNetCloud.Core.Server.Sandbox;
using DotNetCloud.Core.Server.Supervisor;
using Grpc.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;

namespace DotNetCloud.Core.Server.Tests.Supervisor;

/// <summary>
/// Guards how the supervisor turns a module's health answer into a restart decision.
/// </summary>
/// <remarks>
/// Production incident 2026-12-18: the AI module reported <c>Degraded</c> because Ollama was
/// unreachable for a few minutes. <see cref="ProcessSupervisor"/> treated that as a failed probe,
/// force-killed a healthy host every three probes, burned the five-restart budget and left the
/// module permanently <c>Failed</c> — even after Ollama recovered. A <c>Degraded</c> answer means
/// the process is alive; only an unreachable host or an <c>Unhealthy</c> answer is a failure.
/// </remarks>
[TestClass]
public class ProcessSupervisorHealthTests
{
    private const string ModuleId = "dotnetcloud.ai";

    private string _modulesDirectory = null!;
    private readonly List<IDisposable> _disposables = [];

    [TestInitialize]
    public void Setup()
    {
        _modulesDirectory = Path.Combine(
            Path.GetTempPath(), "dnc-supervisor-health-tests", Guid.NewGuid().ToString("N"), "modules");
    }

    [TestCleanup]
    public void Cleanup()
    {
        foreach (var disposable in _disposables)
        {
            disposable.Dispose();
        }

        _disposables.Clear();

        var root = Directory.GetParent(_modulesDirectory)?.FullName;
        if (root is not null && Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [TestMethod]
    public async Task DegradedHealthResponse_KeepsTheProcessRunningAndNeverRestarts()
    {
        var (app, endpoint) = await StartProbeHostAsync(DotNetCloud.Core.Grpc.Lifecycle.HealthStatus.Degraded);
        var process = StartDummyProcess();
        var handle = CreateRunningHandle(endpoint, process);
        var log = new SupervisorLogCapture();
        var supervisor = CreateSupervisor(log);

        try
        {
            AddModule(supervisor, handle);

            // More calls than UnhealthyThreshold (3): a degraded module must never trip the restart.
            for (var i = 0; i < 4; i++)
            {
                await CheckModuleHealthAsync(supervisor, handle);
            }

            Assert.AreEqual(
                ModuleProcessStatus.Degraded,
                handle.Status,
                "a module reporting Degraded must stay alive in the Degraded state");
            Assert.AreEqual(
                0,
                handle.ConsecutiveHealthFailures,
                "Degraded responses must not count as failed health probes");
            Assert.IsTrue(handle.IsRunning, "the degraded module process must not be force-killed");
            Assert.AreEqual(0L, handle.TotalRestarts, "no restart should be attempted for a Degraded module");
            Assert.AreEqual(
                0,
                log.CountContaining("Health check failed for module"),
                "Degraded must not be logged as a failed health check");
            Assert.AreEqual(
                0,
                log.CountContaining("consecutive health checks; restarting it"),
                "Degraded must not trigger the health-check restart path");
        }
        finally
        {
            handle.Dispose();
            supervisor.Dispose();
            await app.StopAsync();
            await app.DisposeAsync();
        }
    }

    [TestMethod]
    public async Task UnhealthyHealthResponse_StillCountsFailuresAndRestartsAtThreshold()
    {
        var (app, endpoint) = await StartProbeHostAsync(DotNetCloud.Core.Grpc.Lifecycle.HealthStatus.Unhealthy);
        var process = StartDummyProcess();
        var handle = CreateRunningHandle(endpoint, process, RestartPolicy.AlertOnly);
        var log = new SupervisorLogCapture();
        var supervisor = CreateSupervisor(log);

        try
        {
            AddModule(supervisor, handle);

            for (var i = 0; i < 3; i++)
            {
                await CheckModuleHealthAsync(supervisor, handle);
            }

            Assert.AreEqual(3, handle.ConsecutiveHealthFailures);
            Assert.AreEqual(ModuleProcessStatus.Failed, handle.Status);
            Assert.AreEqual(
                1,
                log.CountContaining("failed 3 consecutive health checks; restarting it"),
                "an Unhealthy module must still be restarted at the configured threshold");
            Assert.AreEqual(
                1,
                log.CountContaining("Restart policy is AlertOnly"),
                "the crash path should hand the module to its restart policy");
        }
        finally
        {
            handle.Dispose();
            supervisor.Dispose();
            await app.StopAsync();
            await app.DisposeAsync();
        }
    }

    [TestMethod]
    public async Task TimedOutHealthProbe_DoesNotCountAsFailureOrRestart()
    {
        // The module answers later than the probe deadline: this is the 2026-12-25 AI incident —
        // the module's Ollama probe ran ~5.01s, the 5s supervisor deadline fired first, and the
        // degraded dependency check was counted as Unhealthy until the module was parked in Failed.
        var (app, endpoint) = await StartProbeHostAsync(
            DotNetCloud.Core.Grpc.Lifecycle.HealthStatus.Degraded, TimeSpan.FromSeconds(30));
        var process = StartDummyProcess();
        var handle = CreateRunningHandle(endpoint, process);
        var log = new SupervisorLogCapture();
        var supervisor = CreateSupervisor(log, healthCheckTimeout: TimeSpan.FromMilliseconds(200));

        try
        {
            AddModule(supervisor, handle);

            // More calls than UnhealthyThreshold (3): a timeout must never trip the restart.
            for (var i = 0; i < 4; i++)
            {
                await CheckModuleHealthAsync(supervisor, handle);
            }

            Assert.AreEqual(
                ModuleProcessStatus.Degraded,
                handle.Status,
                "a probe that timed out must keep the process alive instead of restarting it");
            Assert.AreEqual(
                0,
                handle.ConsecutiveHealthFailures,
                "a probe timeout is not a module-reported Unhealthy answer");
            Assert.IsTrue(handle.IsRunning, "a timed-out probe must not force-kill the process");
            Assert.AreEqual(0L, handle.TotalRestarts, "no restart should be attempted for a timed-out probe");
            Assert.AreEqual(
                0,
                log.CountContaining("consecutive health checks; restarting it"),
                "a timed-out probe must not trigger the health-check restart path");
        }
        finally
        {
            handle.Dispose();
            supervisor.Dispose();
            await app.StopAsync();
            await app.DisposeAsync();
        }
    }

    [TestMethod]
    public async Task FailedModule_IsNotProbedAgainOnEveryHealthTick()
    {
        var log = new SupervisorLogCapture();
        var supervisor = CreateSupervisor(log);
        var handle = CreateHandle("http://localhost:1", RestartPolicy.AlertOnly);
        handle.SetStatus(ModuleProcessStatus.Failed, "Exceeded 5 restart attempts");

        try
        {
            AddModule(supervisor, handle);

            await CheckModuleHealthAsync(supervisor, handle);

            Assert.AreEqual(0, log.CountContaining("process has exited unexpectedly"));
            Assert.AreEqual(0, log.CountContaining("exceeded max restart attempts"));
            Assert.AreEqual(ModuleProcessStatus.Failed, handle.Status);
        }
        finally
        {
            handle.Dispose();
            supervisor.Dispose();
        }
    }

    private ModuleProcessHandle CreateRunningHandle(
        string endpoint, Process process, RestartPolicy policy = RestartPolicy.ExponentialBackoff)
    {
        var handle = CreateHandle(endpoint, policy);
        handle.SetProcess(process);
        return handle;
    }

    private static ModuleProcessHandle CreateHandle(string endpoint, RestartPolicy policy) =>
        new()
        {
            ModuleId = ModuleId,
            ModuleName = "AI Assistant",
            Version = "2.0.4",
            ExecutablePath = "/unused/dotnetcloud.ai.dll",
            GrpcEndpoint = endpoint,
            RestartPolicy = policy,
            MaxRestartAttempts = 5,
        };

    private static Process StartDummyProcess()
    {
        var startInfo = OperatingSystem.IsWindows()
            ? new ProcessStartInfo("cmd.exe", "/c ping -n 60 127.0.0.1 > nul")
            {
                CreateNoWindow = true,
                UseShellExecute = false,
            }
            : new ProcessStartInfo("sleep", "60");

        var process = Process.Start(startInfo);
        Assert.IsNotNull(process, "could not start a dummy child process for the health test");
        return process;
    }

    private static async Task<(WebApplication App, string Endpoint)> StartProbeHostAsync(
        DotNetCloud.Core.Grpc.Lifecycle.HealthStatus status,
        TimeSpan? responseDelay = null)
    {
        var port = FindFreeLoopbackPort();
        var endpoint = ModuleEndpoint.Tcp(port);

        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(kestrel => ModuleGrpcEndpointBinding.Bind(kestrel, endpoint));
        builder.Services.AddGrpc();
        builder.Services.AddSingleton(new StubLifecycleService(status, responseDelay ?? TimeSpan.Zero));

        var app = builder.Build();
        app.MapGrpcService<StubLifecycleService>();
        await app.StartAsync();

        return (app, endpoint.ToEndpointString());
    }

    private static int FindFreeLoopbackPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private static void AddModule(ProcessSupervisor supervisor, ModuleProcessHandle handle)
    {
        var field = typeof(ProcessSupervisor).GetField(
            "_modules", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.IsNotNull(field, "_modules is the supervisor's process table under test.");

        var modules = (ConcurrentDictionary<string, ModuleProcessHandle>)field.GetValue(supervisor)!;
        modules[handle.ModuleId] = handle;
    }

    private static async Task CheckModuleHealthAsync(ProcessSupervisor supervisor, ModuleProcessHandle handle)
    {
        var method = typeof(ProcessSupervisor).GetMethod(
            "CheckModuleHealthAsync", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.IsNotNull(method, "CheckModuleHealthAsync is the supervisor health probe under test.");

        var task = (Task)method.Invoke(supervisor, [handle.ModuleId, handle, CancellationToken.None])!;
        await task;
    }

    private ProcessSupervisor CreateSupervisor(SupervisorLogCapture log, TimeSpan? healthCheckTimeout = null)
    {
        var options = new ProcessSupervisorOptions
        {
            ModulesDirectory = _modulesDirectory,
            // No startup grace so a single probe exercises the health decision.
            StartupGracePeriod = TimeSpan.Zero,
            UnhealthyThreshold = 3,
            HealthCheckTimeout = healthCheckTimeout ?? TimeSpan.FromSeconds(5),
        };

        var optionsAccessor = Options.Create(options);
        var credentials = new ModuleCredentialStore();
        var assertions = new ModuleAssertionKeyRing();
        _disposables.Add(assertions);
        var scopeFactory = CreateScopeFactory();
        var provisioning = new Mock<IModuleDataStoreProvisioningService>();

        return new ProcessSupervisor(
            log,
            optionsAccessor,
            new ModuleDiscoveryService(NullLogger<ModuleDiscoveryService>.Instance, optionsAccessor),
            new ModuleManifestLoader(NullLogger<ModuleManifestLoader>.Instance),
            new ModuleManifestRegistry(),
            new GrpcChannelManager(NullLogger<GrpcChannelManager>.Instance, credentials),
            new ResourceLimiter(NullLogger<ResourceLimiter>.Instance),
            scopeFactory,
            new ModuleSchemaService([], NullLogger<ModuleSchemaService>.Instance),
            credentials,
            assertions,
            provisioning.Object,
            new CoreDatabaseOptions("Server=unused;Database=unused", DatabaseProvider.SqlServer),
            new ModuleQuotaResolver(scopeFactory, Options.Create(new ModuleQuotasOptions()), optionsAccessor),
            new ModuleEndpointAllocator(
                ModuleTransportKind.Tcp, unixSocketDirectory: null, "dotnetcloud", options, Path.GetTempPath()));
    }

    private IServiceScopeFactory CreateScopeFactory()
    {
        var services = new ServiceCollection();
        var databaseName = $"ProcessSupervisorHealthTests_{Guid.NewGuid():N}";
        var root = new InMemoryDatabaseRoot();
        services.AddDbContext<CoreDbContext>(options =>
            options.UseInMemoryDatabase(databaseName, root));
        services.AddSingleton<ITableNamingStrategy>(new PostgreSqlNamingStrategy());

        var provider = services.BuildServiceProvider();
        _disposables.Add(provider);
        return provider.GetRequiredService<IServiceScopeFactory>();
    }

    private sealed class StubLifecycleService(
        DotNetCloud.Core.Grpc.Lifecycle.HealthStatus status,
        TimeSpan responseDelay) : ModuleLifecycle.ModuleLifecycleBase
    {
        public override async Task<HealthCheckResponse> HealthCheck(
            HealthCheckRequest request, ServerCallContext context)
        {
            if (responseDelay > TimeSpan.Zero)
            {
                try
                {
                    await Task.Delay(responseDelay, context.CancellationToken);
                }
                catch (OperationCanceledException)
                {
                    // The client's deadline cancelled the call; the response is never delivered.
                }
            }

            return new HealthCheckResponse { Status = status };
        }
    }

    /// <summary>Captures the supervisor's own log lines.</summary>
    private sealed class SupervisorLogCapture : ILogger<ProcessSupervisor>
    {
        private readonly ConcurrentQueue<string> _messages = new();

        public int CountContaining(string text) =>
            _messages.Count(message => message.Contains(text, StringComparison.Ordinal));

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            ArgumentNullException.ThrowIfNull(formatter);
            _messages.Enqueue(formatter(state, exception));
        }
    }
}
