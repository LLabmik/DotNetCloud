using System.Diagnostics;
using DotNetCloud.Core.Modules.Supervisor;
using DotNetCloud.Modules.AI.Data;
using DotNetCloud.Modules.AI.Host.Services;
using DotNetCloud.Modules.AI.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Moq;

namespace DotNetCloud.Modules.AI.Tests;

/// <summary>
/// Tests for <see cref="AiHealthCheck"/>.
/// </summary>
/// <remarks>
/// Production incident 2026-12-25: Ollama became unreachable, the AI health check waited on it for
/// the supervisor's full 5-second probe deadline, the probe timed out, and the supervisor counted
/// the timeout as Unhealthy until the module was parked in Failed. The Ollama probe must answer
/// <c>Degraded</c> inside the supervisor's deadline.
/// </remarks>
[TestClass]
public class AiHealthCheckTests
{
    private AiDbContext _db = null!;

    [TestInitialize]
    public void Setup()
    {
        var options = new DbContextOptionsBuilder<AiDbContext>()
            .UseInMemoryDatabase(Guid.CreateVersion7().ToString())
            .Options;
        _db = new AiDbContext(options);
    }

    [TestCleanup]
    public void Cleanup()
    {
        _db.Dispose();
    }

    [TestMethod]
    public async Task CheckHealthAsync_OllamaReachable_ReturnsHealthy()
    {
        var ollama = new Mock<IOllamaClient>();
        ollama.Setup(c => c.IsHealthyAsync(It.IsAny<CancellationToken>())).ReturnsAsync(true);
        var check = new AiHealthCheck(ollama.Object, _db);

        var result = await check.CheckHealthAsync(new HealthCheckContext());

        Assert.AreEqual(HealthStatus.Healthy, result.Status);
    }

    [TestMethod]
    public async Task CheckHealthAsync_OllamaUnreachable_ReturnsDegraded()
    {
        var ollama = new Mock<IOllamaClient>();
        ollama.Setup(c => c.IsHealthyAsync(It.IsAny<CancellationToken>())).ReturnsAsync(false);
        var check = new AiHealthCheck(ollama.Object, _db);

        var result = await check.CheckHealthAsync(new HealthCheckContext());

        Assert.AreEqual(HealthStatus.Degraded, result.Status);
    }

    [TestMethod]
    public async Task CheckHealthAsync_OllamaProbeHangs_CancelsAtProbeTimeoutAndReturnsDegraded()
    {
        var probeCancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var ollama = new Mock<IOllamaClient>();
        ollama.Setup(c => c.IsHealthyAsync(It.IsAny<CancellationToken>()))
            .Returns<CancellationToken>(async cancellationToken =>
            {
                try
                {
                    await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                    return true;
                }
                catch (OperationCanceledException)
                {
                    probeCancelled.TrySetResult();
                    return false;
                }
            });

        var check = new AiHealthCheck(ollama.Object, _db, TimeSpan.FromMilliseconds(150));
        var stopwatch = Stopwatch.StartNew();

        var result = await check.CheckHealthAsync(new HealthCheckContext());

        stopwatch.Stop();
        Assert.AreEqual(
            HealthStatus.Degraded,
            result.Status,
            "a hanging Ollama probe must answer Degraded instead of letting the supervisor's deadline fire first");
        Assert.IsTrue(
            probeCancelled.Task.IsCompleted,
            "the Ollama probe must receive a token bounded by the health check's own timeout");
        Assert.IsTrue(
            stopwatch.Elapsed < TimeSpan.FromSeconds(3),
            $"the health check must finish well inside the supervisor's 5s probe timeout (took {stopwatch.Elapsed})");
    }

    [TestMethod]
    public void DefaultOllamaProbeTimeout_IsBelowSupervisorHealthCheckTimeout()
    {
        Assert.IsTrue(
            AiHealthCheck.DefaultOllamaProbeTimeout < new ProcessSupervisorOptions().HealthCheckTimeout,
            "the AI probe budget must stay inside the supervisor's health probe deadline");
    }
}
