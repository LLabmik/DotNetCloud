using System.Text.Json;
using DotNetCloud.Core.Auth.Services;
using DotNetCloud.Core.Auth.Tests.Helpers;
using DotNetCloud.Core.Constants;
using DotNetCloud.Core.Data.Context;
using DotNetCloud.Core.Data.Naming;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace DotNetCloud.Core.Auth.Tests.Services;

/// <summary>
/// Tests for the rolling 24-hour SMTP relay counter (<see cref="AdminEmailRelayCounter"/>).
/// </summary>
[TestClass]
public class AdminEmailRelayCounterTests
{
    private static readonly DateTimeOffset Start = new(2027, 1, 1, 12, 0, 0, TimeSpan.Zero);

    private string _databaseName = null!;
    private InMemoryCoreDbContextFactory _factory = null!;
    private MutableTimeProvider _time = null!;
    private AdminEmailRelayCounter _counter = null!;

    [TestInitialize]
    public void Setup()
    {
        _databaseName = $"RelayCounterTests_{Guid.CreateVersion7()}";
        _factory = new InMemoryCoreDbContextFactory(_databaseName);
        _time = new MutableTimeProvider(Start);
        _counter = new AdminEmailRelayCounter(_factory, _time, NullLogger<AdminEmailRelayCounter>.Instance);
    }

    [TestMethod]
    public async Task TryReserveAsync_UnderLimit_ReservesAndCountsUsage()
    {
        var reservation = await _counter.TryReserveAsync(500);

        Assert.IsNotNull(reservation);
        var usage = await _counter.GetUsageAsync(500);
        Assert.AreEqual(1, usage.UsedLast24Hours);
        Assert.IsNull(usage.NextFreeAt);
    }

    [TestMethod]
    public async Task TryReserveAsync_WhenLimitReached_ReturnsNull_AndReportsNextFreeAt()
    {
        Assert.IsNotNull(await _counter.TryReserveAsync(2));
        Assert.IsNotNull(await _counter.TryReserveAsync(2));

        var blocked = await _counter.TryReserveAsync(2);
        var usage = await _counter.GetUsageAsync(2);

        Assert.IsNull(blocked);
        Assert.AreEqual(2, usage.UsedLast24Hours);
        Assert.AreEqual(Start + TimeSpan.FromHours(24), usage.NextFreeAt);
    }

    [TestMethod]
    public async Task TryReserveAsync_RollingWindow_FreesTheOldestRelayAfterTwentyFourHours()
    {
        Assert.IsNotNull(await _counter.TryReserveAsync(1));
        Assert.IsNull(await _counter.TryReserveAsync(1));

        // 23 hours later the relay is still inside the rolling window.
        _time.Now = Start.AddHours(23);
        Assert.IsNull(await _counter.TryReserveAsync(1));

        // Just past 24 hours the oldest relay leaves the window; unused relays did not carry over.
        _time.Now = Start.AddHours(24).AddSeconds(1);
        var reservation = await _counter.TryReserveAsync(1);

        Assert.IsNotNull(reservation);
        var usage = await _counter.GetUsageAsync(1);
        Assert.AreEqual(1, usage.UsedLast24Hours);
    }

    [TestMethod]
    public async Task Release_FreesTheReservedSlot()
    {
        var first = await _counter.TryReserveAsync(1);
        Assert.IsNotNull(first);
        Assert.IsNull(await _counter.TryReserveAsync(1));

        await first!.ReleaseAsync();

        Assert.IsNotNull(await _counter.TryReserveAsync(1));
        Assert.AreEqual(1, (await _counter.GetUsageAsync(1)).UsedLast24Hours);
    }

    [TestMethod]
    public async Task Commit_IsIdempotent_AndRecordsUsage()
    {
        var reservation = await _counter.TryReserveAsync(1);
        Assert.IsNotNull(reservation);

        await reservation!.CommitAsync();
        await reservation.CommitAsync();

        Assert.AreEqual(1, (await _counter.GetUsageAsync(1)).UsedLast24Hours);
    }

    [TestMethod]
    public async Task TryReserveAsync_WithZeroLimit_IsUnlimited()
    {
        for (var i = 0; i < 10; i++)
        {
            Assert.IsNotNull(await _counter.TryReserveAsync(0));
        }

        var usage = await _counter.GetUsageAsync(0);
        Assert.AreEqual(10, usage.UsedLast24Hours);
        Assert.IsNull(usage.NextFreeAt);
    }

    [TestMethod]
    public async Task Commit_PersistsUsage_AndANewInstanceReloadsItAfterRestart()
    {
        var reservation = await _counter.TryReserveAsync(1);
        await reservation!.CommitAsync();

        using (var db = _factory.CreateDbContext())
        {
            var row = db.SystemSettings.Single(s =>
                s.Module == SystemSettingKeys.CoreModule && s.Key == SystemSettingKeys.AdminEmailRelayUsage);
            Assert.IsFalse(string.IsNullOrWhiteSpace(row.Value));
        }

        var restarted = new AdminEmailRelayCounter(_factory, _time, NullLogger<AdminEmailRelayCounter>.Instance);

        var usage = await restarted.GetUsageAsync(1);
        Assert.AreEqual(1, usage.UsedLast24Hours);
        Assert.IsNull(await restarted.TryReserveAsync(1));
    }

    [TestMethod]
    public async Task PersistedTimestamps_OlderThanTheWindow_AreNotLoadedIntoTheCount()
    {
        using (var db = _factory.CreateDbContext())
        {
            db.SystemSettings.Add(new DotNetCloud.Core.Data.Entities.Settings.SystemSetting
            {
                Module = SystemSettingKeys.CoreModule,
                Key = SystemSettingKeys.AdminEmailRelayUsage,
                Value = $"[{Start.AddHours(-25).ToUnixTimeSeconds()}]",
                Description = "test",
            });
            await db.SaveChangesAsync();
        }

        var restarted = new AdminEmailRelayCounter(_factory, _time, NullLogger<AdminEmailRelayCounter>.Instance);

        var usage = await restarted.GetUsageAsync(1);
        Assert.AreEqual(0, usage.UsedLast24Hours);
        Assert.IsNotNull(await restarted.TryReserveAsync(1));
    }

    [TestMethod]
    public async Task FailedLoad_IsRetriedAndMerged_AndNeverOverwritesTheStoredWindow()
    {
        // A previous run persisted two relays.
        await (await _counter.TryReserveAsync(500))!.CommitAsync();
        _time.Now = Start.AddMinutes(10);
        await (await _counter.TryReserveAsync(500))!.CommitAsync();

        var flaky = new FlakyDbContextFactory(_factory) { FailReads = 1 };
        var restarted = new AdminEmailRelayCounter(flaky, _time, NullLogger<AdminEmailRelayCounter>.Instance);

        // The first read fails: the in-memory window is empty and enforces the limit only.
        Assert.AreEqual(0, (await restarted.GetUsageAsync(500)).UsedLast24Hours);

        // A relay reserved inside the retry cooldown must not overwrite the stored count.
        _time.Now = Start.AddMinutes(10).AddSeconds(30);
        var reservation = await restarted.TryReserveAsync(500);
        Assert.IsNotNull(reservation);
        await reservation!.CommitAsync();

        using (var db = _factory.CreateDbContext())
        {
            var row = db.SystemSettings.Single(s =>
                s.Module == SystemSettingKeys.CoreModule && s.Key == SystemSettingKeys.AdminEmailRelayUsage);
            Assert.AreEqual(2, JsonSerializer.Deserialize<List<long>>(row.Value)!.Count, "the stored window must survive a failed load");
        }

        // After the retry delay the stored window is loaded and merged with the in-memory relay.
        _time.Now = Start.AddMinutes(10).AddSeconds(30) + AdminEmailRelayCounter.LoadRetryDelay;
        Assert.AreEqual(3, (await restarted.GetUsageAsync(500)).UsedLast24Hours);
    }

    private sealed class MutableTimeProvider : TimeProvider
    {
        public MutableTimeProvider(DateTimeOffset now) => Now = now;

        public DateTimeOffset Now { get; set; }

        public override DateTimeOffset GetUtcNow() => Now;
    }

    /// <summary>In-memory factory whose next <see cref="FailReads"/> context creations throw (database outage).</summary>
    private sealed class FlakyDbContextFactory : IDbContextFactory
    {
        private readonly InMemoryCoreDbContextFactory _inner;

        public FlakyDbContextFactory(InMemoryCoreDbContextFactory inner) => _inner = inner;

        public int FailReads { get; set; }

        public DatabaseProvider Provider => _inner.Provider;

        public ITableNamingStrategy NamingStrategy => _inner.NamingStrategy;

        public CoreDbContext CreateDbContext()
        {
            if (FailReads > 0)
            {
                FailReads--;
                throw new InvalidOperationException("database unavailable");
            }

            return _inner.CreateDbContext();
        }
    }
}
