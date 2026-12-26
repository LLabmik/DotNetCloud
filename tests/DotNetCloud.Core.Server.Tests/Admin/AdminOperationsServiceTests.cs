using DotNetCloud.Admin.Operations;
using DotNetCloud.Core.Capabilities;
using DotNetCloud.Core.Data.Context;
using DotNetCloud.Core.Data.Naming;
using Microsoft.EntityFrameworkCore;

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

    private AdminOperationsService CreateService()
    {
        var options = new DbContextOptionsBuilder<CoreDbContext>()
            .UseInMemoryDatabase(Guid.CreateVersion7().ToString())
            .Options;
        return new AdminOperationsService(
            new CoreDbContext(options, new PostgreSqlNamingStrategy()),
            new AdminOperationsOptions { LogDirectory = _logDirectory });
    }
}
