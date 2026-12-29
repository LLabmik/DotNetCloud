using DotNetCloud.Admin.Operations;
using DotNetCloud.Core.Capabilities;
using DotNetCloud.Core.Data.Context;
using DotNetCloud.Core.Data.Naming;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace DotNetCloud.Core.Server.Tests.Admin;

/// <summary>
/// Tests for the shared <see cref="AdminOperationsService"/> log tail behaviour.
/// </summary>
[TestClass]
public class AdminOperationsServiceTests
{
    private string _logDirectory = null!;

    [TestInitialize]
    public void Setup()
    {
        _logDirectory = Path.Combine(
            Path.GetTempPath(),
            "dnc-admin-logs-" + Guid.CreateVersion7().ToString("N"));
        Directory.CreateDirectory(_logDirectory);
    }

    [TestCleanup]
    public void Cleanup()
    {
        if (Directory.Exists(_logDirectory))
        {
            Directory.Delete(_logDirectory, recursive: true);
        }
    }

    [TestMethod]
    public async Task LogsTail_LevelFilter_MatchesSerilogTemplateLevelToken()
    {
        await File.WriteAllLinesAsync(
            Path.Combine(_logDirectory, "dotnetcloud-20261226.log"),
            [
                "[2026-12-26 10:00:00.000 +00:00 INF] info line",
                "[2026-12-26 10:00:01.000 +00:00 WRN] warn line",
                "[2026-12-26 10:00:02.000 +00:00 ERR] error line"
            ]);
        var service = CreateService();

        var result = await service.ExecuteAsync(new AdminOperationRequest
        {
            Operation = AdminOperationNames.LogsTail,
            Lines = 10,
            Level = "Error"
        });

        Assert.IsTrue(result.Succeeded);
        StringAssert.Contains(result.Output, "error line");
        Assert.IsFalse(result.Output.Contains("info line", StringComparison.Ordinal));
        Assert.IsFalse(result.Output.Contains("warn line", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task LogsTail_ReturnsOnlyLastRequestedLines()
    {
        var lines = Enumerable.Range(0, 20)
            .Select(i => $"[2026-12-26 10:00:{i:00}.000 +00:00 INF] line {i}")
            .ToArray();
        await File.WriteAllLinesAsync(Path.Combine(_logDirectory, "dotnetcloud-20261226.log"), lines);
        var service = CreateService();

        var result = await service.ExecuteAsync(new AdminOperationRequest
        {
            Operation = AdminOperationNames.LogsTail,
            Lines = 3
        });

        Assert.IsTrue(result.Succeeded);
        StringAssert.Contains(result.Output, "line 19");
        StringAssert.Contains(result.Output, "line 17");
        Assert.IsFalse(result.Output.Contains("line 16", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task Status_IncludesServiceAndModulesSections()
    {
        var service = CreateService();

        var result = await service.ExecuteAsync(new AdminOperationRequest { Operation = AdminOperationNames.Status });

        Assert.IsTrue(result.Succeeded);
        StringAssert.Contains(result.Output, "[service]");
        StringAssert.Contains(result.Output, "[modules]");
    }

    [TestMethod]
    public async Task ComponentStatus_Database_ReportsHealth()
    {
        var service = CreateService();

        var result = await service.ExecuteAsync(new AdminOperationRequest
        {
            Operation = AdminOperationNames.ComponentStatus,
            Component = "database"
        });

        Assert.IsTrue(result.Succeeded);
        StringAssert.Contains(result.Output, "Database: Healthy");
    }

    [TestMethod]
    public async Task ComponentStatus_Modules_ReportsInstalledCounts()
    {
        var service = CreateService();

        var result = await service.ExecuteAsync(new AdminOperationRequest
        {
            Operation = AdminOperationNames.ComponentStatus,
            Component = "modules"
        });

        Assert.IsTrue(result.Succeeded);
        StringAssert.Contains(result.Output, "Installed: 0");
    }

    [TestMethod]
    public async Task ComponentStatus_SignalR_ReportsServerProcess()
    {
        var service = CreateService();

        var result = await service.ExecuteAsync(new AdminOperationRequest
        {
            Operation = AdminOperationNames.ComponentStatus,
            Component = "signalr"
        });

        Assert.IsTrue(result.Succeeded);
        StringAssert.Contains(result.Output, "server process");
    }

    [TestMethod]
    public async Task ComponentStatus_UnknownComponent_IsRefused()
    {
        var service = CreateService();

        var result = await service.ExecuteAsync(new AdminOperationRequest
        {
            Operation = AdminOperationNames.ComponentStatus,
            Component = "files"
        });

        Assert.AreEqual(AdminOperationStatus.Refused, result.Status);
        StringAssert.Contains(result.ErrorMessage, "component");
    }

    [TestMethod]
    public async Task ComponentStatus_MissingComponent_IsRefused()
    {
        var service = CreateService();

        var result = await service.ExecuteAsync(new AdminOperationRequest
        {
            Operation = AdminOperationNames.ComponentStatus
        });

        Assert.AreEqual(AdminOperationStatus.Refused, result.Status);
        StringAssert.Contains(result.ErrorMessage, "component");
    }

    [TestMethod]
    public async Task ComponentRestart_IsInformationalSuccess()
    {
        var service = CreateService();

        var result = await service.ExecuteAsync(new AdminOperationRequest
        {
            Operation = AdminOperationNames.ComponentRestart,
            Component = "database"
        });

        Assert.IsTrue(result.Succeeded);
        StringAssert.Contains(result.Output, "server process");
    }

    [TestMethod]
    public async Task ExecuteAsync_CoreExtendedOperation_IsRefusedByTheSharedEngine()
    {
        var service = CreateService();

        var result = await service.ExecuteAsync(new AdminOperationRequest
        {
            Operation = AdminOperationNames.DatastoreStatus
        });

        Assert.AreEqual(AdminOperationStatus.Refused, result.Status);
    }

    private AdminOperationsService CreateService()
    {
        var options = new DbContextOptionsBuilder<CoreDbContext>()
            .UseInMemoryDatabase(Guid.CreateVersion7().ToString())
            .Options;
        return new AdminOperationsService(
            new CoreDbContext(options, new PostgreSqlNamingStrategy()),
            new AdminOperationsOptions { LogDirectory = _logDirectory });
    }

    [TestMethod]
    public async Task ExecuteAsync_OperationThrows_LogsOperationWithoutLineBreaks()
    {
        var logger = new CapturingLogger<AdminOperationsService>();
        var options = new DbContextOptionsBuilder<CoreDbContext>()
            .UseInMemoryDatabase(Guid.CreateVersion7().ToString())
            .Options;
        var disposedDb = new CoreDbContext(options, new PostgreSqlNamingStrategy());
        disposedDb.Dispose();
        var service = new AdminOperationsService(
            disposedDb,
            new AdminOperationsOptions { LogDirectory = _logDirectory },
            logger: logger);

        var result = await service.ExecuteAsync(new AdminOperationRequest
        {
            Operation = AdminOperationNames.ModuleList
        });

        Assert.AreEqual(AdminOperationStatus.Failed, result.Status);
        Assert.IsTrue(
            logger.Messages.Any(m => m.Contains("Administration operation module.list failed", StringComparison.Ordinal)),
            "the operation name should be logged: " + string.Join(" | ", logger.Messages));
        Assert.IsFalse(logger.Messages.Any(m => m.Contains('\r') || m.Contains('\n')));
    }

    [TestMethod]
    public async Task ExecuteAsync_UnlistedOperationWithLineBreak_IsRefusedAndLogsNoLineBreaks()
    {
        var logger = new CapturingLogger<AdminOperationsService>();
        var options = new DbContextOptionsBuilder<CoreDbContext>()
            .UseInMemoryDatabase(Guid.CreateVersion7().ToString())
            .Options;
        var service = new AdminOperationsService(
            new CoreDbContext(options, new PostgreSqlNamingStrategy()),
            new AdminOperationsOptions { LogDirectory = _logDirectory },
            logger: logger);

        var result = await service.ExecuteAsync(new AdminOperationRequest
        {
            Operation = "evil\r\nforged line"
        });

        Assert.AreEqual(AdminOperationStatus.Refused, result.Status);
        Assert.IsFalse(logger.Messages.Any(m => m.Contains('\r') || m.Contains('\n')));
    }

    private sealed class CapturingLogger<T> : ILogger<T>
    {
        public List<string> Messages { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
            => Messages.Add(formatter(state, exception));
    }
}
