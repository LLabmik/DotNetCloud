using DotNetCloud.Core.Auth.Services;
using DotNetCloud.Core.Authorization;
using DotNetCloud.Core.Data.Context;
using DotNetCloud.Core.Data.Entities.Identity;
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

            var store = new UserStore<ApplicationUser, ApplicationRole, CoreDbContext, Guid,
                IdentityUserClaim<Guid>, IdentityUserRole<Guid>, IdentityUserLogin<Guid>,
                IdentityUserToken<Guid>, IdentityRoleClaim<Guid>>(context);
            using var services = new ServiceCollection().BuildServiceProvider();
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

            var tokenManager = new Mock<IOpenIddictTokenManager>();
            tokenManager
                .Setup(m => m.FindBySubjectAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .Returns(NoTokens());

            var invalidator = new AccountCredentialInvalidator(
                tokenManager.Object,
                userManager,
                NullLogger<AccountCredentialInvalidator>.Instance);

            var eventBus = new Mock<IEventBus>();
            var service = new UserManagementService(
                userManager,
                eventBus.Object,
                invalidator,
                NullLogger<UserManagementService>.Instance);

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

    private static async IAsyncEnumerable<object> NoTokens()
    {
        await Task.Yield();
        yield break;
    }
}
