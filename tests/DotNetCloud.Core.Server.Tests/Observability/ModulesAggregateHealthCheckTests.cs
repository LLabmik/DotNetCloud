using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using DotNetCloud.Core.Modules.Supervisor;
using DotNetCloud.Core.Server.HealthChecks;
using DotNetCloud.Core.Server.Services;
using DotNetCloud.Core.Server.Supervisor;
using Grpc.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace DotNetCloud.Core.Server.Tests.Observability;

/// <summary>
/// Tests for <see cref="ModulesAggregateHealthCheck"/> and <see cref="ModuleStartupHealth"/>:
/// a module that has just started must read as "still starting" instead of a raw socket error.
/// </summary>
[TestClass]
public class ModulesAggregateHealthCheckTests
{
    private const string ModuleId = "dotnetcloud.calendar";

    [TestMethod]
    public async Task CheckHealthAsync_RecentStartAndUnreachableEndpoint_ReportsStillStarting()
    {
        using var port = new ReservedPort();
        var module = CreateModule(
            ModuleProcessStatus.Running,
            startedAt: DateTime.UtcNow.AddSeconds(-2),
            endpoint: port.Endpoint);

        using var harness = new CheckHarness(module);
        var result = await harness.Check.CheckHealthAsync(new HealthCheckContext(), CancellationToken.None);

        Assert.AreEqual(HealthStatus.Degraded, result.Status);
        Assert.Contains($"still starting: {ModuleId}", result.Description ?? string.Empty);
        Assert.DoesNotContain("gRPC health check failed", result.Description ?? string.Empty);

        var entry = JsonSerializer.Serialize(result.Data[ModuleId]);
        Assert.Contains("\"starting\":true", entry);
        Assert.Contains("still starting", entry);
    }

    [TestMethod]
    public async Task CheckHealthAsync_ProcessStillInStartingState_ReportsStillStarting()
    {
        using var port = new ReservedPort();
        var module = CreateModule(
            ModuleProcessStatus.Starting,
            startedAt: DateTime.UtcNow,
            endpoint: port.Endpoint);

        using var harness = new CheckHarness(module);
        var result = await harness.Check.CheckHealthAsync(new HealthCheckContext(), CancellationToken.None);

        Assert.AreEqual(HealthStatus.Degraded, result.Status);
        Assert.Contains($"still starting: {ModuleId}", result.Description ?? string.Empty);
    }

    [TestMethod]
    public async Task CheckHealthAsync_StartingAndUnhealthyModules_ListsBothCategories()
    {
        using var port = new ReservedPort();
        var starting = CreateModule(
            ModuleProcessStatus.Running,
            startedAt: DateTime.UtcNow.AddSeconds(-2),
            endpoint: port.Endpoint,
            moduleId: "dotnetcloud.calendar");
        var unhealthy = CreateModule(
            ModuleProcessStatus.Running,
            startedAt: DateTime.UtcNow.AddMinutes(-5),
            endpoint: port.Endpoint,
            moduleId: "dotnetcloud.photos");

        using var harness = new CheckHarness(starting, unhealthy);
        var result = await harness.Check.CheckHealthAsync(new HealthCheckContext(), CancellationToken.None);

        var description = result.Description ?? string.Empty;
        Assert.AreEqual(HealthStatus.Unhealthy, result.Status);
        Assert.Contains("one or more unhealthy", description);
        Assert.Contains("dotnetcloud.photos", description);
        Assert.Contains("still starting: dotnetcloud.calendar", description);
    }

    [TestMethod]
    public async Task CheckHealthAsync_UnreachableAfterStartupWindow_ReportsUnhealthy()
    {
        using var port = new ReservedPort();
        var module = CreateModule(
            ModuleProcessStatus.Running,
            startedAt: DateTime.UtcNow.AddMinutes(-5),
            endpoint: port.Endpoint);

        using var harness = new CheckHarness(module);
        var result = await harness.Check.CheckHealthAsync(new HealthCheckContext(), CancellationToken.None);

        Assert.AreEqual(HealthStatus.Unhealthy, result.Status);
        Assert.Contains("gRPC health check failed", result.Description ?? string.Empty);
        Assert.DoesNotContain("still starting", result.Description ?? string.Empty);
    }

    [TestMethod]
    public async Task CheckHealthAsync_UnreachableAfterAnsweringProbe_ReportsUnhealthy()
    {
        using var port = new ReservedPort();
        var now = DateTime.UtcNow;
        var module = CreateModule(
            ModuleProcessStatus.Running,
            startedAt: now.AddSeconds(-5),
            lastHealthCheckAt: now,
            endpoint: port.Endpoint);

        using var harness = new CheckHarness(module);
        var result = await harness.Check.CheckHealthAsync(new HealthCheckContext(), CancellationToken.None);

        Assert.AreEqual(HealthStatus.Unhealthy, result.Status);
        Assert.DoesNotContain("still starting", result.Description ?? string.Empty);
    }

    [TestMethod]
    public void IsWithinStartupWindow_RecentStart_ReturnsTrue()
    {
        var now = DateTime.UtcNow;
        var module = CreateModule(ModuleProcessStatus.Running, startedAt: now.AddSeconds(-2));

        Assert.IsTrue(ModuleStartupHealth.IsWithinStartupWindow(module, now, TimeSpan.FromSeconds(60)));
    }

    [TestMethod]
    public void IsWithinStartupWindow_PastStartupTimeout_ReturnsFalse()
    {
        var now = DateTime.UtcNow;
        var module = CreateModule(ModuleProcessStatus.Running, startedAt: now.AddMinutes(-2));

        Assert.IsFalse(ModuleStartupHealth.IsWithinStartupWindow(module, now, TimeSpan.FromSeconds(60)));
    }

    [TestMethod]
    public void IsWithinStartupWindow_AnsweredSinceStart_ReturnsFalse()
    {
        var now = DateTime.UtcNow;
        var module = CreateModule(
            ModuleProcessStatus.Running,
            startedAt: now.AddSeconds(-5),
            lastHealthCheckAt: now);

        Assert.IsFalse(ModuleStartupHealth.IsWithinStartupWindow(module, now, TimeSpan.FromSeconds(60)));
    }

    [TestMethod]
    public void IsStillStarting_AnsweredSinceStart_ReturnsFalse()
    {
        var now = DateTime.UtcNow;
        var module = CreateModule(ModuleProcessStatus.Running, startedAt: now.AddSeconds(-2));

        Assert.IsTrue(ModuleStartupHealth.IsStillStarting(module, now, TimeSpan.FromSeconds(60)));
        Assert.IsFalse(ModuleStartupHealth.IsStillStarting(
            module,
            now,
            TimeSpan.FromSeconds(60),
            answeredSinceStart: true));
    }

    [TestMethod]
    public void LooksLikeEndpointNotReady_UnavailableRpc_ReturnsTrue()
    {
        var exception = new RpcException(new Status(StatusCode.Unavailable, "unavailable"));

        Assert.IsTrue(ModuleStartupHealth.LooksLikeEndpointNotReady(exception));
    }

    [TestMethod]
    public void LooksLikeEndpointNotReady_HttpRequestException_ReturnsTrue()
    {
        var exception = new HttpRequestException("Cannot assign requested address (localhost:80)");

        Assert.IsTrue(ModuleStartupHealth.LooksLikeEndpointNotReady(exception));
    }

    [TestMethod]
    public void LooksLikeEndpointNotReady_InternalRpc_ReturnsFalse()
    {
        var exception = new RpcException(new Status(StatusCode.Internal, "boom"));

        Assert.IsFalse(ModuleStartupHealth.LooksLikeEndpointNotReady(exception));
    }

    [TestMethod]
    public void LooksLikeEndpointNotReady_UnrelatedException_ReturnsFalse()
    {
        Assert.IsFalse(ModuleStartupHealth.LooksLikeEndpointNotReady(new InvalidOperationException("nope")));
    }

    private static ModuleProcessInfo CreateModule(
        ModuleProcessStatus status,
        DateTime? startedAt = null,
        DateTime? lastHealthCheckAt = null,
        string endpoint = "",
        string moduleId = ModuleId)
    {
        return new ModuleProcessInfo
        {
            ModuleId = moduleId,
            ModuleName = "Calendar",
            Version = "1.0.0",
            Status = status,
            GrpcEndpoint = endpoint,
            RestartPolicy = RestartPolicy.ExponentialBackoff,
            StartedAt = startedAt,
            LastHealthCheckAt = lastHealthCheckAt,
        };
    }

    /// <summary>
    /// Wires the aggregate health check to the given modules and owns the gRPC channel manager so a
    /// test disposes it when it finishes.
    /// </summary>
    private sealed class CheckHarness : IDisposable
    {
        private readonly GrpcChannelManager _channels;

        public CheckHarness(params ModuleProcessInfo[] modules)
        {
            var supervisor = new Mock<IProcessSupervisor>();
            supervisor.Setup(s => s.GetAllModuleInfo()).Returns(modules);

            var scopeFactory = new Mock<IServiceScopeFactory>();
            scopeFactory.Setup(f => f.CreateScope()).Throws(new InvalidOperationException("no database in this test"));

            _channels = new GrpcChannelManager(NullLogger<GrpcChannelManager>.Instance, new ModuleCredentialStore());

            Check = new ModulesAggregateHealthCheck(
                supervisor.Object,
                _channels,
                new DatabaseConnectivityState(),
                scopeFactory.Object,
                NullLogger<ModulesAggregateHealthCheck>.Instance,
                new ProcessSupervisorOptions { StartupTimeout = TimeSpan.FromSeconds(60) });
        }

        public ModulesAggregateHealthCheck Check { get; }

        public void Dispose() => _channels.Dispose();
    }

    /// <summary>
    /// A loopback TCP endpoint whose port is reserved but has no listener: connects are refused
    /// immediately and no other process can claim the port while the test runs, so the probe fails
    /// exactly like a module whose socket is not bound yet.
    /// </summary>
    private sealed class ReservedPort : IDisposable
    {
        private readonly Socket _socket;

        public ReservedPort()
        {
            _socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            _socket.Bind(new IPEndPoint(IPAddress.Loopback, 0));
            var bound = (IPEndPoint)_socket.LocalEndPoint!;
            Endpoint = $"http://127.0.0.1:{bound.Port}";
        }

        public string Endpoint { get; }

        public void Dispose() => _socket.Dispose();
    }
}
