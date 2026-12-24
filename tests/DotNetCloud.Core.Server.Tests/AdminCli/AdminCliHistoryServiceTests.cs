using DotNetCloud.Core.Data.Context;
using DotNetCloud.Core.Data.Naming;
using DotNetCloud.Core.Server.AdminCli;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace DotNetCloud.Core.Server.Tests.AdminCli;

[TestClass]
public sealed class AdminCliHistoryServiceTests
{
    private static CoreDbContext CreateContext(string name)
    {
        var options = new DbContextOptionsBuilder<CoreDbContext>()
            .UseInMemoryDatabase(name)
            // Mirror production CoreDbContext registration, which uses global NoTracking.
            .UseQueryTrackingBehavior(QueryTrackingBehavior.NoTracking)
            .Options;
        return new CoreDbContext(options, new PostgreSqlNamingStrategy());
    }

    [TestMethod]
    public async Task RecordStartAndFinish_PopulatesEntry()
    {
        var dbName = "dncc-history-" + Guid.NewGuid().ToString("N");
        await using var db = CreateContext(dbName);
        var service = new AdminCliHistoryService(db, NullLogger<AdminCliHistoryService>.Instance);
        var userId = Guid.NewGuid();

        var id = await service.RecordStartAsync(userId, "module list", "ReadOnly");
        Assert.IsNotNull(id);
        await service.RecordFinishAsync(id.Value, "Completed", 0, 42);

        var entries = await service.ListAsync(userId, 10);
        Assert.AreEqual(1, entries.Count);
        var entry = entries[0];
        Assert.AreEqual("module list", entry.CommandLine);
        Assert.AreEqual("Completed", entry.Status);
        Assert.AreEqual(0, entry.ExitCode);
        Assert.AreEqual(42, entry.DurationMs);
        Assert.IsNotNull(entry.FinishedAtUtc);
    }

    [TestMethod]
    public async Task ListAsync_IsScopedToOwnUser()
    {
        var dbName = "dncc-history-" + Guid.NewGuid().ToString("N");
        await using var db = CreateContext(dbName);
        var service = new AdminCliHistoryService(db, NullLogger<AdminCliHistoryService>.Instance);
        var mine = Guid.NewGuid();
        var theirs = Guid.NewGuid();

        await service.RecordStartAsync(mine, "version", "ReadOnly");
        await service.RecordStartAsync(theirs, "status", "ReadOnly");

        var entries = await service.ListAsync(mine, 10);
        Assert.AreEqual(1, entries.Count);
        Assert.AreEqual("version", entries[0].CommandLine);
    }

    [TestMethod]
    public async Task PruneAsync_RemovesOldestBeyondCap()
    {
        var dbName = "dncc-history-" + Guid.NewGuid().ToString("N");
        await using var db = CreateContext(dbName);
        var service = new AdminCliHistoryService(db, NullLogger<AdminCliHistoryService>.Instance);
        var userId = Guid.NewGuid();

        for (var i = 0; i < 5; i++)
        {
            await service.RecordStartAsync(userId, $"version {i}", "ReadOnly");
        }

        await service.PruneAsync(userId, 2);

        var entries = await service.ListAsync(userId, 10);
        Assert.AreEqual(2, entries.Count);
    }

    [TestMethod]
    public async Task ClearAsync_RemovesOnlyOwnEntries()
    {
        var dbName = "dncc-history-" + Guid.NewGuid().ToString("N");
        await using var db = CreateContext(dbName);
        var service = new AdminCliHistoryService(db, NullLogger<AdminCliHistoryService>.Instance);
        var mine = Guid.NewGuid();
        var theirs = Guid.NewGuid();

        await service.RecordStartAsync(mine, "version", "ReadOnly");
        await service.RecordStartAsync(theirs, "status", "ReadOnly");

        await service.ClearAsync(mine);

        Assert.AreEqual(0, (await service.ListAsync(mine, 10)).Count);
        Assert.AreEqual(1, (await service.ListAsync(theirs, 10)).Count);
    }

    [TestMethod]
    public async Task MarkInterruptedAsync_UpdatesOnlyRunningRows()
    {
        var dbName = "dncc-history-" + Guid.NewGuid().ToString("N");
        await using var db = CreateContext(dbName);
        var service = new AdminCliHistoryService(db, NullLogger<AdminCliHistoryService>.Instance);
        var userId = Guid.NewGuid();

        var runningId = await service.RecordStartAsync(userId, "logs --follow", "ReadOnly");
        var doneId = await service.RecordStartAsync(userId, "version", "ReadOnly");
        await service.RecordFinishAsync(doneId!.Value, "Completed", 0, 10);

        await service.MarkInterruptedAsync();

        var entries = await service.ListAsync(userId, 10);
        var running = entries.Single(e => e.Id == runningId);
        var done = entries.Single(e => e.Id == doneId);
        Assert.AreEqual("Interrupted", running.Status);
        Assert.IsNotNull(running.FinishedAtUtc);
        Assert.AreEqual("Completed", done.Status);
    }
}
