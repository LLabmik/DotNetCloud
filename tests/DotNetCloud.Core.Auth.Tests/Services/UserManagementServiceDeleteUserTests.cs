using DotNetCloud.Core.Auth.Services;
using DotNetCloud.Core.Authorization;
using DotNetCloud.Core.Data.Context;
using DotNetCloud.Core.Data.Entities.Identity;
using DotNetCloud.Core.Data.Entities.Modules;
using DotNetCloud.Core.Data.Entities.Organizations;
using DotNetCloud.Core.Data.Naming;
using DotNetCloud.Core.Events;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using OpenIddict.Abstractions;

namespace DotNetCloud.Core.Auth.Tests.Services;

/// <summary>
/// Regression tests for <see cref="UserManagementService.DeleteUserAsync"/> against a real
/// Identity stack whose <see cref="CoreDbContext"/> keeps the production
/// <see cref="QueryTrackingBehavior.NoTracking"/> default.
/// </summary>
[TestClass]
public class UserManagementServiceDeleteUserTests
{
    [TestMethod]
    public async Task DeleteUserAsync_WithNoTrackingContext_DeletesTrackedUserRow()
    {
        // Arrange — production-shaped context: CoreDbContext defaults every query to NoTracking.
        var options = new DbContextOptionsBuilder<CoreDbContext>()
            .UseInMemoryDatabase($"DeleteUser_{Guid.CreateVersion7():N}")
            .UseQueryTrackingBehavior(QueryTrackingBehavior.NoTracking)
            .Options;
        var context = new CoreDbContext(options, new PostgreSqlNamingStrategy());

        var user = new ApplicationUser
        {
            Id = Guid.CreateVersion7(),
            UserName = "expired-demo",
            NormalizedUserName = "EXPIRED-DEMO",
            Email = "expired@example.com",
            NormalizedEmail = "EXPIRED@EXAMPLE.COM",
            DisplayName = "Expired Demo",
            IsDemoUser = true,
            CreatedAt = DateTime.UtcNow.AddDays(-6),
        };

        await using (context)
        {
            context.Users.Add(user);
            await context.SaveChangesAsync();
            context.ChangeTracker.Clear(); // simulate a fresh request/scope

            using var services = new ServiceCollection().BuildServiceProvider();
            var (userManager, userStore) = CreateUserManager(context, services);
            var service = CreateService(userManager, userStore, context, out var eventBus);

            // Act — before the fix this threw "another instance with the same key value for
            // {'Id'} is already being tracked" (the invalidator's security-stamp update tracked
            // an ApplicationUser instance, and the detached read was passed to DeleteAsync).
            var deleted = await service.DeleteUserAsync(user.Id);

            // Assert
            Assert.IsTrue(deleted, "Deleting a user must succeed against the NoTracking context.");
            Assert.AreEqual(0, await context.Users.CountAsync(), "The user row must be gone.");
            eventBus.Verify(
                bus => bus.PublishAsync(
                    It.Is<UserDeletedEvent>(ev => ev.UserId == user.Id),
                    It.IsAny<CallerContext>(),
                    It.IsAny<CancellationToken>()),
                Times.Once);
        }
    }

    [TestMethod]
    public async Task DeleteUserAsync_WithRestrictedMembershipsAndGrants_ClearsReferencesThenDeletesUser()
    {
        // Arrange — organization, group and team memberships plus the capability-grant audit
        // columns hold Restrict FKs onto the user row, so the Identity delete used to fail with
        // a 23503 foreign-key violation ("FK_OrganizationMembers_AspNetUsers_UserId"), which is
        // why expired demo accounts stayed behind on the hourly cleanup.
        var options = new DbContextOptionsBuilder<CoreDbContext>()
            .UseInMemoryDatabase($"DeleteUserRestricted_{Guid.CreateVersion7():N}")
            .UseQueryTrackingBehavior(QueryTrackingBehavior.NoTracking)
            .Options;
        var context = new CoreDbContext(options, new PostgreSqlNamingStrategy());

        var user = new ApplicationUser
        {
            Id = Guid.CreateVersion7(),
            UserName = "org-member",
            NormalizedUserName = "ORG-MEMBER",
            DisplayName = "Org Member",
            CreatedAt = DateTime.UtcNow.AddDays(-10),
        };
        var organizationId = Guid.CreateVersion7();
        var groupId = Guid.CreateVersion7();
        var teamId = Guid.CreateVersion7();

        await using (context)
        {
            context.Users.Add(user);
            context.Organizations.Add(new Organization
            {
                Id = organizationId,
                Name = $"org-{organizationId:N}",
                CreatedAt = DateTime.UtcNow,
            });
            context.Groups.Add(new Group
            {
                Id = groupId,
                OrganizationId = organizationId,
                Name = $"group-{groupId:N}",
                CreatedAt = DateTime.UtcNow,
            });
            context.Teams.Add(new Team
            {
                Id = teamId,
                OrganizationId = organizationId,
                Name = $"team-{teamId:N}",
                CreatedAt = DateTime.UtcNow,
            });
            context.OrganizationMembers.Add(new OrganizationMember
            {
                OrganizationId = organizationId,
                UserId = user.Id,
                JoinedAt = DateTime.UtcNow,
                IsActive = true,
            });
            context.GroupMembers.Add(new GroupMember
            {
                GroupId = groupId,
                UserId = user.Id,
                AddedAt = DateTime.UtcNow,
            });
            context.TeamMembers.Add(new TeamMember
            {
                TeamId = teamId,
                UserId = user.Id,
                JoinedAt = DateTime.UtcNow,
            });
            context.ModuleCapabilityGrants.Add(new ModuleCapabilityGrant
            {
                Id = Guid.CreateVersion7(),
                ModuleId = "dotnetcloud.example",
                CapabilityName = "IUserDirectory",
                GrantedAt = DateTime.UtcNow,
                GrantedByUserId = user.Id,
            });
            await context.SaveChangesAsync();
            context.ChangeTracker.Clear(); // simulate a fresh request/scope

            using var services = new ServiceCollection().BuildServiceProvider();
            var (userManager, userStore) = CreateUserManager(context, services);
            var service = CreateService(userManager, userStore, context, out _);

            // Act
            var deleted = await service.DeleteUserAsync(user.Id);

            // Assert — the user is gone and none of the restricted references remain.
            Assert.IsTrue(deleted, "Deleting a user with memberships must succeed.");
            Assert.AreEqual(0, await context.Users.CountAsync(), "The user row must be gone.");
            Assert.AreEqual(
                0,
                await context.OrganizationMembers.IgnoreQueryFilters().CountAsync(),
                "The organization membership row must be removed.");
            Assert.AreEqual(
                0,
                await context.GroupMembers.IgnoreQueryFilters().CountAsync(),
                "The group membership row must be removed.");
            Assert.AreEqual(
                0,
                await context.TeamMembers.IgnoreQueryFilters().CountAsync(),
                "The team membership row must be removed.");

            var grant = await context.ModuleCapabilityGrants.AsNoTracking().SingleAsync();
            Assert.IsNull(grant.GrantedByUserId, "The grant must keep its row but drop the deleted user.");
            Assert.AreEqual("dotnetcloud.example", grant.ModuleId);
        }
    }

    private static (UserManager<ApplicationUser> UserManager, IUserStore<ApplicationUser> Store) CreateUserManager(
        CoreDbContext context,
        IServiceProvider services)
    {
        var store = new UserStore<ApplicationUser, ApplicationRole, CoreDbContext, Guid,
            IdentityUserClaim<Guid>, IdentityUserRole<Guid>, IdentityUserLogin<Guid>,
            IdentityUserToken<Guid>, IdentityRoleClaim<Guid>>(context);

        var userManager = new UserManager<ApplicationUser>(
            store,
            Options.Create(new IdentityOptions()),
            new PasswordHasher<ApplicationUser>(),
            [],
            [],
            new UpperInvariantLookupNormalizer(),
            new IdentityErrorDescriber(),
            services,
            NullLogger<UserManager<ApplicationUser>>.Instance);

        return (userManager, store);
    }

    private static UserManagementService CreateService(
        UserManager<ApplicationUser> userManager,
        IUserStore<ApplicationUser> userStore,
        CoreDbContext context,
        out Mock<IEventBus> eventBus)
    {
        var tokenManager = new Mock<IOpenIddictTokenManager>();
        tokenManager
            .Setup(m => m.FindBySubjectAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(NoTokens());

        var invalidator = new AccountCredentialInvalidator(
            tokenManager.Object,
            userManager,
            NullLogger<AccountCredentialInvalidator>.Instance);

        eventBus = new Mock<IEventBus>();
        return new UserManagementService(
            userManager,
            eventBus.Object,
            invalidator,
            NullLogger<UserManagementService>.Instance,
            context,
            userStore);
    }

    private static async IAsyncEnumerable<object> NoTokens()
    {
        await Task.Yield();
        yield break;
    }
}
