using DotNetCloud.Core.Auth.Services;
using DotNetCloud.Core.Auth.Tests.Helpers;
using DotNetCloud.Core.Authorization;
using DotNetCloud.Core.Data.Context;
using DotNetCloud.Core.Data.Entities.Identity;
using DotNetCloud.Core.Data.Entities.Organizations;
using DotNetCloud.Core.Data.Naming;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Moq;

namespace DotNetCloud.Core.Auth.Tests.Services;

/// <summary>
/// Tests for <see cref="OrganizationMembershipProvisioner"/>.
/// </summary>
/// <remarks>
/// These pin the fix for accounts that exist in the identity store but have no
/// <see cref="OrganizationMember"/> row. Without that row the built-in "All Users" group does not
/// resolve, admin shared-folder grants are denied, and Video/Music stream and download requests 404.
/// </remarks>
[TestClass]
public class OrganizationMembershipProvisionerTests
{
    private CoreDbContext _seedContext = null!;
    private OrganizationMembershipProvisioner _service = null!;
    private Organization _organization = null!;
    private ApplicationUser _member = null!;
    private ApplicationUser _orphan = null!;
    private string _databaseName = null!;

    [TestInitialize]
    public async Task SetupAsync()
    {
        _databaseName = Guid.CreateVersion7().ToString();
        var options = new DbContextOptionsBuilder<CoreDbContext>()
            .UseInMemoryDatabase(databaseName: _databaseName)
            .Options;

        var factory = new InMemoryCoreDbContextFactory(_databaseName);
        _service = new OrganizationMembershipProvisioner(factory, Mock.Of<ILogger<OrganizationMembershipProvisioner>>());

        _seedContext = new CoreDbContext(options, new PostgreSqlNamingStrategy());

        _organization = new Organization
        {
            Id = Guid.CreateVersion7(),
            Name = "Acme",
            CreatedAt = DateTime.UtcNow.AddDays(-10),
        };

        _member = new ApplicationUser
        {
            Id = Guid.CreateVersion7(),
            UserName = "member",
            DisplayName = "Member",
            IsActive = true,
        };

        _orphan = new ApplicationUser
        {
            Id = Guid.CreateVersion7(),
            UserName = "orphan",
            DisplayName = "Orphan",
            IsActive = true,
        };

        _seedContext.Organizations.Add(_organization);
        _seedContext.Users.AddRange(_member, _orphan);
        _seedContext.OrganizationMembers.Add(new OrganizationMember
        {
            OrganizationId = _organization.Id,
            UserId = _member.Id,
            JoinedAt = DateTime.UtcNow.AddDays(-9),
            IsActive = true,
        });

        await _seedContext.SaveChangesAsync();
    }

    [TestCleanup]
    public async Task CleanupAsync()
    {
        await _seedContext.DisposeAsync();
    }

    [TestMethod]
    public async Task EnsureDefaultOrganizationMembershipAsync_WhenUserIsNotAMember_CreatesActiveMembership()
    {
        // Act
        var created = await _service.EnsureDefaultOrganizationMembershipAsync(_orphan.Id);

        // Assert
        Assert.IsTrue(created);

        await using var verify = BuildVerifyContext();
        var membership = await verify.OrganizationMembers
            .SingleAsync(m => m.OrganizationId == _organization.Id && m.UserId == _orphan.Id);

        Assert.IsTrue(membership.IsActive);
        CollectionAssert.Contains(membership.RoleIds.ToList(), OrgRoleIds.OrgMember);
    }

    [TestMethod]
    public async Task EnsureDefaultOrganizationMembershipAsync_WhenUserIsAlreadyAMember_ReturnsFalse()
    {
        // Act
        var created = await _service.EnsureDefaultOrganizationMembershipAsync(_member.Id);

        // Assert
        Assert.IsFalse(created);

        await using var verify = BuildVerifyContext();
        var count = await verify.OrganizationMembers
            .CountAsync(m => m.OrganizationId == _organization.Id && m.UserId == _member.Id);

        Assert.AreEqual(1, count);
    }

    [TestMethod]
    public async Task EnsureDefaultOrganizationMembershipAsync_WhenMembershipIsInactive_DoesNotReactivateIt()
    {
        // Arrange
        var suspended = new ApplicationUser
        {
            Id = Guid.CreateVersion7(),
            UserName = "suspended",
            DisplayName = "Suspended",
            IsActive = true,
        };

        _seedContext.Users.Add(suspended);
        _seedContext.OrganizationMembers.Add(new OrganizationMember
        {
            OrganizationId = _organization.Id,
            UserId = suspended.Id,
            JoinedAt = DateTime.UtcNow.AddDays(-5),
            IsActive = false,
        });
        await _seedContext.SaveChangesAsync();

        // Act
        var created = await _service.EnsureDefaultOrganizationMembershipAsync(suspended.Id);

        // Assert — an administrator's deliberate deactivation must survive the convergence step.
        Assert.IsFalse(created);

        await using var verify = BuildVerifyContext();
        var membership = await verify.OrganizationMembers
            .SingleAsync(m => m.OrganizationId == _organization.Id && m.UserId == suspended.Id);

        Assert.IsFalse(membership.IsActive);
    }

    [TestMethod]
    public async Task EnsureDefaultOrganizationMembershipAsync_WhenNoOrganizationExists_ReturnsFalse()
    {
        // Arrange — replace the seed database with one that has no organizations.
        var emptyDatabase = Guid.CreateVersion7().ToString();
        var factory = new InMemoryCoreDbContextFactory(emptyDatabase);
        var service = new OrganizationMembershipProvisioner(
            factory, Mock.Of<ILogger<OrganizationMembershipProvisioner>>());

        await using (var emptyContext = factory.CreateDbContext())
        {
            emptyContext.Users.Add(new ApplicationUser
            {
                Id = Guid.CreateVersion7(),
                UserName = "nobody",
                DisplayName = "Nobody",
                IsActive = true,
            });
            await emptyContext.SaveChangesAsync();
        }

        // Act
        var created = await service.EnsureDefaultOrganizationMembershipAsync(Guid.CreateVersion7());

        // Assert
        Assert.IsFalse(created);
    }

    [TestMethod]
    public async Task BackfillActiveUsersAsync_AddsOnlyActiveUsersThatAreNotAlreadyMembers()
    {
        // Arrange
        var inactiveUser = new ApplicationUser
        {
            Id = Guid.CreateVersion7(),
            UserName = "inactive",
            DisplayName = "Inactive",
            IsActive = false,
        };

        _seedContext.Users.Add(inactiveUser);
        await _seedContext.SaveChangesAsync();

        // Act
        var added = await _service.BackfillActiveUsersAsync();

        // Assert
        Assert.AreEqual(1, added, "Only the active orphan should be added.");

        await using var verify = BuildVerifyContext();
        Assert.IsTrue(await verify.OrganizationMembers
            .AnyAsync(m => m.OrganizationId == _organization.Id && m.UserId == _orphan.Id));
        Assert.IsFalse(await verify.OrganizationMembers
            .AnyAsync(m => m.OrganizationId == _organization.Id && m.UserId == inactiveUser.Id));

        // Idempotent: a second sweep adds nothing.
        Assert.AreEqual(0, await _service.BackfillActiveUsersAsync());
    }

    private CoreDbContext BuildVerifyContext()
    {
        var options = new DbContextOptionsBuilder<CoreDbContext>()
            .UseInMemoryDatabase(databaseName: _databaseName)
            .Options;

        return new CoreDbContext(options, new PostgreSqlNamingStrategy());
    }
}
