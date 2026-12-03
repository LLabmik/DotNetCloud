using DotNetCloud.Core.Data.Context;
using DotNetCloud.Core.Data.Entities.Identity;
using DotNetCloud.Core.Data.Entities.Organizations;
using DotNetCloud.Core.Data.Naming;
using DotNetCloud.Core.Server.Controllers;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Moq;

namespace DotNetCloud.Core.Server.Tests.Controllers;

/// <summary>
/// Tests for <see cref="OrganizationsController"/>.
/// </summary>
/// <remarks>
/// <see cref="OrganizationsController.ListMembersAsync"/> used to join
/// <c>_db.OrganizationMembers</c> against <c>UserManager.Users</c>. CoreDbContext is registered
/// transient, so UserManager holds a different context instance and EF throws
/// "Cannot use multiple context instances within a single query execution" → HTTP 500 on the
/// admin organization members panel. The test pins that the join stays inside one context.
/// </remarks>
[TestClass]
public sealed class OrganizationsControllerTests
{
    private CoreDbContext _dbContext = null!;
    private CoreDbContext _userManagerContext = null!;
    private Mock<UserManager<ApplicationUser>> _userManagerMock = null!;
    private Mock<ILogger<OrganizationsController>> _loggerMock = null!;
    private OrganizationsController _controller = null!;

    [TestInitialize]
    public void Setup()
    {
        _dbContext = CreateContext();
        _userManagerContext = CreateContext();

        var storeMock = new Mock<IUserStore<ApplicationUser>>();
        _userManagerMock = new Mock<UserManager<ApplicationUser>>(
            storeMock.Object, null, null, null, null, null, null, null, null);

        // Simulate the real DI graph: UserManager resolves its own CoreDbContext instance.
        _userManagerMock.SetupGet(m => m.Users).Returns(_userManagerContext.Users);

        _loggerMock = new Mock<ILogger<OrganizationsController>>();

        _controller = new OrganizationsController(_dbContext, _userManagerMock.Object, _loggerMock.Object)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext(),
            },
        };
    }

    [TestCleanup]
    public void Cleanup()
    {
        _dbContext.Dispose();
        _userManagerContext.Dispose();
    }

    [TestMethod]
    public async Task ListMembersAsync_WhenMemberExists_ReturnsMemberFromSingleContext()
    {
        // Arrange
        var organization = new Organization
        {
            Id = Guid.CreateVersion7(),
            Name = "Acme",
            CreatedAt = DateTime.UtcNow,
        };

        var user = new ApplicationUser
        {
            Id = Guid.CreateVersion7(),
            UserName = "alice",
            DisplayName = "Alice",
            Email = "alice@example.com",
            IsActive = true,
        };

        _dbContext.Organizations.Add(organization);
        _dbContext.Users.Add(user);
        _dbContext.OrganizationMembers.Add(new OrganizationMember
        {
            OrganizationId = organization.Id,
            UserId = user.Id,
            JoinedAt = DateTime.UtcNow,
            IsActive = true,
        });
        await _dbContext.SaveChangesAsync();

        // Act
        var result = await _controller.ListMembersAsync(organization.Id, CancellationToken.None);

        // Assert
        var ok = result as OkObjectResult;
        Assert.IsNotNull(ok, $"Expected 200 OK but got {result?.GetType().Name}.");

        var payload = System.Text.Json.JsonSerializer.SerializeToElement(ok.Value);
        var data = payload.GetProperty("data");
        Assert.AreEqual(1, data.GetArrayLength());
        Assert.AreEqual("Alice", data[0].GetProperty("DisplayName").GetString());
    }

    [TestMethod]
    public async Task ListMembersAsync_WhenOrganizationMissing_ReturnsNotFound()
    {
        // Act
        var result = await _controller.ListMembersAsync(Guid.CreateVersion7(), CancellationToken.None);

        // Assert
        Assert.IsInstanceOfType<NotFoundObjectResult>(result);
    }

    private static CoreDbContext CreateContext()
    {
        var options = new DbContextOptionsBuilder<CoreDbContext>()
            .UseInMemoryDatabase(databaseName: Guid.CreateVersion7().ToString())
            .Options;

        return new CoreDbContext(options, new PostgreSqlNamingStrategy());
    }
}
