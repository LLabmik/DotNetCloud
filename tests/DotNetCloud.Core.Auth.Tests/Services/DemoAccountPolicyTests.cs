using DotNetCloud.Core.Auth.Services;
using DotNetCloud.Core.Data.Context;
using DotNetCloud.Core.Data.Entities.Identity;
using DotNetCloud.Core.Data.Naming;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace DotNetCloud.Core.Auth.Tests.Services;

/// <summary>
/// Tests for <see cref="DemoAccountPolicy"/>: the admin-configurable cap on enabled,
/// unexpired demo accounts.
/// </summary>
[TestClass]
public class DemoAccountPolicyTests
{
    // ---------------------------------------------------------------------------
    // ResolveMaxActiveAccounts
    // ---------------------------------------------------------------------------

    [TestMethod]
    public void ResolveMaxActiveAccounts_WhenMissingOrInvalid_ReturnsDefault()
    {
        Assert.AreEqual(DemoAccountPolicy.DefaultMaxActiveAccounts, DemoAccountPolicy.ResolveMaxActiveAccounts(null));
        Assert.AreEqual(DemoAccountPolicy.DefaultMaxActiveAccounts, DemoAccountPolicy.ResolveMaxActiveAccounts(""));
        Assert.AreEqual(DemoAccountPolicy.DefaultMaxActiveAccounts, DemoAccountPolicy.ResolveMaxActiveAccounts("abc"));
    }

    [TestMethod]
    public void ResolveMaxActiveAccounts_WhenValid_ReturnsConfiguredValue()
    {
        Assert.AreEqual(7, DemoAccountPolicy.ResolveMaxActiveAccounts("7"));
    }

    [TestMethod]
    public void ResolveMaxActiveAccounts_WhenOutOfRange_Clamps()
    {
        Assert.AreEqual(DemoAccountPolicy.MinMaxActiveAccounts, DemoAccountPolicy.ResolveMaxActiveAccounts("0"));
        Assert.AreEqual(DemoAccountPolicy.MinMaxActiveAccounts, DemoAccountPolicy.ResolveMaxActiveAccounts("-5"));
        Assert.AreEqual(DemoAccountPolicy.MaxMaxActiveAccounts, DemoAccountPolicy.ResolveMaxActiveAccounts("999999"));
    }

    // ---------------------------------------------------------------------------
    // CheckCapacityAsync
    // ---------------------------------------------------------------------------

    [TestMethod]
    public async Task CheckCapacityAsync_CountsOnlyEnabledUnexpiredDemoAccounts()
    {
        var now = new DateTime(2026, 12, 30, 12, 0, 0, DateTimeKind.Utc);
        await using var db = CreateContext();

        // 3 enabled unexpired demo accounts
        AddUsers(db, 3, u => u.IsDemoUser = true);
        // disabled demo accounts do not occupy a slot
        AddUsers(db, 2, u => { u.IsDemoUser = true; u.IsActive = false; });
        // expired demo accounts (older than 5 days) do not occupy a slot
        AddUsers(db, 2, u => { u.IsDemoUser = true; u.CreatedAt = now.AddDays(-6); });
        // regular (non-demo) accounts do not occupy a slot
        AddUsers(db, 4, u => u.IsDemoUser = false);
        await db.SaveChangesAsync();

        var capacity = await DemoAccountPolicy.CheckCapacityAsync(db.Users, 50, now);

        Assert.IsTrue(capacity.CanCreate);
        Assert.AreEqual(3, capacity.ActiveAccounts);
        Assert.IsNull(capacity.NextSlotAvailableAtUtc);
    }

    [TestMethod]
    public async Task CheckCapacityAsync_WhenAtLimit_ReturnsNextSlotFromOldestDemoAccount()
    {
        var now = new DateTime(2026, 12, 30, 12, 0, 0, DateTimeKind.Utc);
        var oldestCreatedAt = now.AddDays(-4);
        await using var db = CreateContext();

        AddUsers(db, 49, u => { u.IsDemoUser = true; u.CreatedAt = now.AddHours(-1); });
        db.Users.Add(NewUser(99, u =>
        {
            u.IsDemoUser = true;
            u.CreatedAt = oldestCreatedAt;
        }));
        await db.SaveChangesAsync();

        var capacity = await DemoAccountPolicy.CheckCapacityAsync(db.Users, 50, now);

        Assert.IsFalse(capacity.CanCreate);
        Assert.AreEqual(50, capacity.ActiveAccounts);
        Assert.AreEqual(oldestCreatedAt.Add(DemoAccountPolicy.AccountLifetime), capacity.NextSlotAvailableAtUtc);
    }

    // ---------------------------------------------------------------------------
    // CreateAccountAsync
    // ---------------------------------------------------------------------------

    [TestMethod]
    public async Task CreateAccountAsync_WhenAtLimit_ThrowsFriendlyMessageAndDoesNotCreateUser()
    {
        var now = new DateTime(2026, 12, 30, 12, 0, 0, DateTimeKind.Utc);
        await using var db = CreateContext();
        AddUsers(db, 2, u => { u.IsDemoUser = true; u.CreatedAt = now.AddHours(-3); });
        await db.SaveChangesAsync();

        using var services = new ServiceCollection().BuildServiceProvider();
        var userManager = CreateUserManager(db, services);
        var newUser = new ApplicationUser
        {
            Id = Guid.CreateVersion7(),
            UserName = "blocked-demo",
            NormalizedUserName = "BLOCKED-DEMO",
            DisplayName = "Blocked Demo",
            IsDemoUser = true,
            IsActive = true,
            CreatedAt = now,
        };

        var ex = await Assert.ThrowsExactlyAsync<DemoAccountLimitReachedException>(() =>
            DemoAccountPolicy.CreateAccountAsync(
                db.Users, userManager, newUser, "P@ssw0rd!", maxActiveAccounts: 2, utcNow: now));

        StringAssert.Contains(ex.Message, "2");
        StringAssert.Contains(ex.Message, "UTC");
        StringAssert.Contains(ex.Message, "5 days");
        Assert.IsNull(await db.Users.FirstOrDefaultAsync(u => u.Id == newUser.Id));
        Assert.AreEqual(2, await db.Users.CountAsync());
    }

    [TestMethod]
    public async Task CreateAccountAsync_WhenSlotAvailable_CreatesDemoUser()
    {
        var now = new DateTime(2026, 12, 30, 12, 0, 0, DateTimeKind.Utc);
        await using var db = CreateContext();
        AddUsers(db, 1, u => { u.IsDemoUser = true; u.CreatedAt = now.AddHours(-3); });
        await db.SaveChangesAsync();

        using var services = new ServiceCollection().BuildServiceProvider();
        var userManager = CreateUserManager(db, services);
        var newUser = new ApplicationUser
        {
            Id = Guid.CreateVersion7(),
            UserName = "allowed-demo",
            NormalizedUserName = "ALLOWED-DEMO",
            DisplayName = "Allowed Demo",
            IsDemoUser = true,
            IsActive = true,
            CreatedAt = now,
        };

        var result = await DemoAccountPolicy.CreateAccountAsync(
            db.Users, userManager, newUser, "P@ssw0rd!", maxActiveAccounts: 2, utcNow: now);

        Assert.IsTrue(result.Succeeded);
        Assert.IsNotNull(await db.Users.FirstOrDefaultAsync(u => u.Id == newUser.Id));
    }

    // ---------------------------------------------------------------------------
    // Helpers
    // ---------------------------------------------------------------------------

    private static CoreDbContext CreateContext()
    {
        var options = new DbContextOptionsBuilder<CoreDbContext>()
            .UseInMemoryDatabase($"DemoPolicy_{Guid.CreateVersion7():N}")
            .UseQueryTrackingBehavior(QueryTrackingBehavior.NoTracking)
            .Options;
        return new CoreDbContext(options, new PostgreSqlNamingStrategy());
    }

    private static void AddUsers(CoreDbContext db, int count, Action<ApplicationUser> configure)
    {
        for (var i = 0; i < count; i++)
        {
            db.Users.Add(NewUser(i, configure));
        }
    }

    private static ApplicationUser NewUser(int index, Action<ApplicationUser> configure)
    {
        var id = Guid.CreateVersion7();
        var user = new ApplicationUser
        {
            Id = id,
            UserName = $"user-{id:N}",
            NormalizedUserName = $"USER-{id:N}".ToUpperInvariant(),
            DisplayName = $"User {index} {id:N}",
            IsDemoUser = false,
            IsActive = true,
            CreatedAt = DateTime.UtcNow,
        };
        configure(user);
        return user;
    }

    private static UserManager<ApplicationUser> CreateUserManager(CoreDbContext context, IServiceProvider services)
    {
        var store = new UserStore<ApplicationUser, ApplicationRole, CoreDbContext, Guid,
            IdentityUserClaim<Guid>, IdentityUserRole<Guid>, IdentityUserLogin<Guid>,
            IdentityUserToken<Guid>, IdentityRoleClaim<Guid>>(context);

        return new UserManager<ApplicationUser>(
            store,
            Options.Create(new IdentityOptions()),
            new PasswordHasher<ApplicationUser>(),
            [],
            [],
            new UpperInvariantLookupNormalizer(),
            new IdentityErrorDescriber(),
            services,
            NullLogger<UserManager<ApplicationUser>>.Instance);
    }
}
