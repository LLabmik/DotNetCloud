using DotNetCloud.Core.Grpc;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace DotNetCloud.Core.Server.Tests.Supervisor;

/// <summary>
/// Covers the shutdown diagnostics that tell an unexplained module-host stop apart from the
/// supervisor's own <c>ModuleLifecycle/Stop</c> call.
/// </summary>
[TestClass]
public class ModuleShutdownDiagnosticsTests
{
    [TestMethod]
    public async Task AHostThatStopsWithoutASupervisorStopLogsWhoDidIt()
    {
        // Arrange
        var logger = new CapturingLogger<ModuleShutdownTraceHostedService>();
        using var lifetime = new FakeLifetime();
        var service = new ModuleShutdownTraceHostedService(lifetime, new ModuleShutdownDiagnostics(), logger);

        // Act
        await service.StartAsync(CancellationToken.None);
        lifetime.StopApplication();

        // Assert
        Assert.AreEqual(1, logger.Entries.Count);
        var entry = logger.Entries[0];
        Assert.AreEqual(LogLevel.Warning, entry.Level);
        StringAssert.Contains(entry.Message, "without a supervisor Stop request");
        StringAssert.Contains(entry.Message, nameof(FakeLifetime.StopApplication));
    }

    [TestMethod]
    public async Task AHostTheSupervisorAskedToStopStaysQuiet()
    {
        // Arrange
        var logger = new CapturingLogger<ModuleShutdownTraceHostedService>();
        using var lifetime = new FakeLifetime();
        var diagnostics = new ModuleShutdownDiagnostics();
        var service = new ModuleShutdownTraceHostedService(lifetime, diagnostics, logger);

        // Act
        await service.StartAsync(CancellationToken.None);
        diagnostics.MarkStopRequestedBySupervisor();
        lifetime.StopApplication();

        // Assert
        Assert.IsTrue(diagnostics.WasStopRequestedBySupervisor);
        Assert.AreEqual(0, logger.Entries.Count);
    }

    /// <summary>A lifetime a test can stop, whose stopping callbacks run synchronously.</summary>
    private sealed class FakeLifetime : IHostApplicationLifetime, IDisposable
    {
        private readonly CancellationTokenSource _stopping = new();

        public CancellationToken ApplicationStarted => CancellationToken.None;

        public CancellationToken ApplicationStopping => _stopping.Token;

        public CancellationToken ApplicationStopped => CancellationToken.None;

        public void StopApplication() => _stopping.Cancel();

        public void Dispose() => _stopping.Dispose();
    }

    /// <summary>Captures every entry a hosted service writes.</summary>
    private sealed class CapturingLogger<T> : ILogger<T>
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = [];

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
            Entries.Add((logLevel, formatter(state, exception)));
        }
    }
}
