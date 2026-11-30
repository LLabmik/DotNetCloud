using DotNetCloud.Core.Data.Context;
using DotNetCloud.Core.Data.Entities.Modules;
using DotNetCloud.Core.Data.Naming;
using DotNetCloud.Core.Modules;
using DotNetCloud.Core.Server.Sandbox;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace DotNetCloud.Core.Server.Tests.Sandbox;

/// <summary>
/// Tests for <see cref="ModuleGrantSeeder"/>: the capability decision rows are what the access
/// evaluator reads, so a store module's request must exist as <c>Pending</c> the moment it is
/// installed — and an administrator's decision must never be overwritten by a later pass.
/// </summary>
[TestClass]
public class ModuleGrantSeederTests
{
    private const string ModuleId = "dotnetcloud.photos";

    private string _dbName = null!;

    [TestInitialize]
    public void Setup() => _dbName = $"ModuleGrantSeederTests_{Guid.NewGuid():N}";

    [TestMethod]
    public async Task EnsureGrantsAsync_StoreTier_WritesPendingRequestsOnly()
    {
        using var db = CreateDb();
        SeedModule(db);

        var result = await ModuleGrantSeeder.EnsureGrantsAsync(
            db,
            ModuleId,
            ["IMediaLibrary", "IFileDirectory", "INotificationService"],
            isStoreTier: true,
            logger: null);

        Assert.AreEqual(0, result.Granted);
        Assert.AreEqual(2, result.Pending);

        var rows = db.ModuleCapabilityGrants.OrderBy(grant => grant.CapabilityName).ToList();
        Assert.AreEqual(2, rows.Count);
        Assert.IsTrue(rows.All(row => row.Status == ModuleCapabilityGrantStatus.Pending));
        // INotificationService is public tier: it is not governed by the grant table.
        Assert.IsFalse(rows.Any(row => row.CapabilityName == "INotificationService"));
    }

    [TestMethod]
    public async Task EnsureGrantsAsync_BundledTier_GrantsWithoutAsking()
    {
        using var db = CreateDb();
        SeedModule(db);

        var result = await ModuleGrantSeeder.EnsureGrantsAsync(
            db,
            ModuleId,
            ["IFileDirectory"],
            isStoreTier: false,
            logger: null);

        Assert.AreEqual(1, result.Granted);
        Assert.AreEqual(0, result.Pending);
        Assert.AreEqual(ModuleCapabilityGrantStatus.Granted, db.ModuleCapabilityGrants.Single().Status);
    }

    [TestMethod]
    public async Task EnsureGrantsAsync_ExistingDecision_IsNeverRewritten()
    {
        using var db = CreateDb();
        SeedModule(db);
        db.ModuleCapabilityGrants.Add(new ModuleCapabilityGrant
        {
            ModuleId = ModuleId,
            CapabilityName = "IMediaLibrary",
            GrantedAt = DateTime.UtcNow,
            Status = ModuleCapabilityGrantStatus.Rejected,
        });
        db.SaveChanges();

        var result = await ModuleGrantSeeder.EnsureGrantsAsync(
            db,
            ModuleId,
            ["IMediaLibrary"],
            isStoreTier: true,
            logger: null);

        Assert.AreEqual(0, result.Granted);
        Assert.AreEqual(0, result.Pending);
        Assert.AreEqual(1, db.ModuleCapabilityGrants.Count());
        Assert.AreEqual(ModuleCapabilityGrantStatus.Rejected, db.ModuleCapabilityGrants.Single().Status);
    }

    [TestMethod]
    public async Task EnsureGrantsAsync_RunTwice_IsIdempotent()
    {
        using var db = CreateDb();
        SeedModule(db);

        await ModuleGrantSeeder.EnsureGrantsAsync(db, ModuleId, ["IMediaLibrary"], true, logger: null);
        var second = await ModuleGrantSeeder.EnsureGrantsAsync(db, ModuleId, ["IMediaLibrary"], true, logger: null);

        Assert.AreEqual(0, second.Pending);
        Assert.AreEqual(1, db.ModuleCapabilityGrants.Count());
    }

    private CoreDbContext CreateDb()
    {
        var options = new DbContextOptionsBuilder<CoreDbContext>()
            .UseInMemoryDatabase(_dbName)
            .Options;

        return new CoreDbContext(options, new PostgreSqlNamingStrategy());
    }

    private static void SeedModule(CoreDbContext db)
    {
        db.InstalledModules.Add(new InstalledModule
        {
            ModuleId = ModuleId,
            Version = "2.1.0",
            Status = "Enabled",
            InstalledAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow,
        });
        db.SaveChanges();
    }
}
