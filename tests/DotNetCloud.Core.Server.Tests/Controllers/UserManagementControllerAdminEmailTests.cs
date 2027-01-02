using System.Security.Claims;
using DotNetCloud.Core.Capabilities;
using DotNetCloud.Core.Data.Entities.Identity;
using DotNetCloud.Core.DTOs;
using DotNetCloud.Core.Security;
using DotNetCloud.Core.Server.Controllers;
using DotNetCloud.Core.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using Moq;

namespace DotNetCloud.Core.Server.Tests.Controllers;

/// <summary>
/// Tests for the administrator email hooks and role-change audit added to
/// <see cref="UserManagementController"/>.
/// </summary>
[TestClass]
public sealed class UserManagementControllerAdminEmailTests
{
    private Mock<IUserManagementService> _serviceMock = null!;
    private Mock<UserManager<ApplicationUser>> _userManagerMock = null!;
    private Mock<IAuditLogger> _auditMock = null!;
    private Mock<IAdminEmailDispatcher> _dispatcherMock = null!;
    private UserManagementController _controller = null!;

    [TestInitialize]
    public void Setup()
    {
        _serviceMock = new Mock<IUserManagementService>();
        _userManagerMock = new Mock<UserManager<ApplicationUser>>(
            Mock.Of<IUserStore<ApplicationUser>>(),
            null!, null!, null!, null!, null!, null!, null!, null!);
        _auditMock = new Mock<IAuditLogger>();
        _auditMock
            .Setup(a => a.LogAsync(It.IsAny<AuditEntry>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        _dispatcherMock = new Mock<IAdminEmailDispatcher>();
        _dispatcherMock
            .Setup(d => d.EnqueueAsync(It.IsAny<AdminEmailEvent>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var fileValidation = new Mock<IFileValidationService>();
        _controller = new UserManagementController(
            _serviceMock.Object,
            fileValidation.Object,
            _userManagerMock.Object,
            _auditMock.Object,
            Mock.Of<ILogger<UserManagementController>>(),
            cache: null,
            credentialInvalidator: null,
            adminEmail: _dispatcherMock.Object)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext(),
            },
        };
    }

    private ApplicationUser SetupUser(Guid userId, string userName = "bob")
    {
        var user = new ApplicationUser
        {
            Id = userId,
            UserName = userName,
            DisplayName = "Bob",
            Email = $"{userName}@example.com",
        };
        _userManagerMock
            .Setup(m => m.FindByIdAsync(userId.ToString()))
            .ReturnsAsync(user);
        return user;
    }

    [TestMethod]
    public async Task DisableUserAsync_EnqueuesUsersGroupEmailNamingTheUser()
    {
        var userId = Guid.CreateVersion7();
        SetupUser(userId, "bob");
        _serviceMock.Setup(s => s.DisableUserAsync(userId)).ReturnsAsync(true);

        var result = await _controller.DisableUserAsync(userId);

        Assert.IsInstanceOfType<OkObjectResult>(result);
        _dispatcherMock.Verify(
            d => d.EnqueueAsync(
                It.Is<AdminEmailEvent>(e =>
                    e.EventKey == AdminEmailEventKeys.UserDisabled
                    && e.Group == AdminEmailGroup.Users
                    && e.Summary.Contains("bob", StringComparison.Ordinal)),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [TestMethod]
    public async Task EnableUserAsync_EnqueuesUsersGroupEmail()
    {
        var userId = Guid.CreateVersion7();
        SetupUser(userId, "bob");
        _serviceMock.Setup(s => s.EnableUserAsync(userId)).ReturnsAsync(true);

        var result = await _controller.EnableUserAsync(userId);

        Assert.IsInstanceOfType<OkObjectResult>(result);
        _dispatcherMock.Verify(
            d => d.EnqueueAsync(
                It.Is<AdminEmailEvent>(e => e.EventKey == AdminEmailEventKeys.UserEnabled),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [TestMethod]
    public async Task AdminResetPasswordAsync_EnqueuesPasswordResetEmail()
    {
        var userId = Guid.CreateVersion7();
        SetupUser(userId, "bob");
        _serviceMock
            .Setup(s => s.AdminResetPasswordAsync(userId, It.IsAny<AdminResetPasswordRequest>()))
            .ReturnsAsync(true);

        var result = await _controller.AdminResetPasswordAsync(
            userId, new AdminResetPasswordRequest { NewPassword = "N3w-Password!2027" });

        Assert.IsInstanceOfType<OkObjectResult>(result);
        _dispatcherMock.Verify(
            d => d.EnqueueAsync(
                It.Is<AdminEmailEvent>(e =>
                    e.EventKey == AdminEmailEventKeys.UserPasswordReset
                    && e.Group == AdminEmailGroup.Users),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [TestMethod]
    public async Task SetUserRolesAsync_GrantingAdministrator_AuditsAndEnqueuesRoleChangeEmail()
    {
        var userId = Guid.CreateVersion7();
        var user = SetupUser(userId, "bob");
        _userManagerMock
            .Setup(m => m.GetRolesAsync(user))
            .ReturnsAsync(new List<string>());
        _userManagerMock
            .Setup(m => m.AddToRolesAsync(user, It.IsAny<IEnumerable<string>>()))
            .ReturnsAsync(IdentityResult.Success);
        _userManagerMock
            .Setup(m => m.RemoveFromRolesAsync(user, It.IsAny<IEnumerable<string>>()))
            .ReturnsAsync(IdentityResult.Success);

        var result = await _controller.SetUserRolesAsync(
            userId, new SetUserRolesDto { Roles = ["Administrator"] });

        Assert.IsInstanceOfType<OkObjectResult>(result);
        _auditMock.Verify(
            a => a.LogAsync(
                It.Is<AuditEntry>(e =>
                    e.EntityType == "User"
                    && (e.Description ?? string.Empty).Contains("user-roles-changed", StringComparison.Ordinal)
                    && (e.Description ?? string.Empty).Contains("added=[Administrator]", StringComparison.Ordinal)),
                It.IsAny<CancellationToken>()),
            Times.Once);
        _dispatcherMock.Verify(
            d => d.EnqueueAsync(
                It.Is<AdminEmailEvent>(e =>
                    e.EventKey == AdminEmailEventKeys.UserRolesChanged
                    && e.Group == AdminEmailGroup.Users
                    && e.Summary.Contains("granted: Administrator", StringComparison.Ordinal)),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [TestMethod]
    public async Task RemoveUserRoleAsync_RevokingAdministrator_AuditsAndEnqueuesRoleChangeEmail()
    {
        var userId = Guid.CreateVersion7();
        var user = SetupUser(userId, "bob");
        _userManagerMock
            .Setup(m => m.RemoveFromRoleAsync(user, "Administrator"))
            .ReturnsAsync(IdentityResult.Success);
        _userManagerMock
            .Setup(m => m.GetRolesAsync(user))
            .ReturnsAsync(new List<string>());

        var result = await _controller.RemoveUserRoleAsync(userId, "Administrator");

        Assert.IsInstanceOfType<OkObjectResult>(result);
        _auditMock.Verify(
            a => a.LogAsync(
                It.Is<AuditEntry>(e =>
                    (e.Description ?? string.Empty).Contains("user-roles-changed", StringComparison.Ordinal)
                    && (e.Description ?? string.Empty).Contains("removed=[Administrator]", StringComparison.Ordinal)),
                It.IsAny<CancellationToken>()),
            Times.Once);
        _dispatcherMock.Verify(
            d => d.EnqueueAsync(
                It.Is<AdminEmailEvent>(e =>
                    e.EventKey == AdminEmailEventKeys.UserRolesChanged
                    && e.Summary.Contains("revoked: Administrator", StringComparison.Ordinal)),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [TestMethod]
    public async Task SetUserRolesAsync_NoActualChange_DoesNotAuditOrEnqueue()
    {
        var userId = Guid.CreateVersion7();
        var user = SetupUser(userId, "bob");
        _userManagerMock
            .Setup(m => m.GetRolesAsync(user))
            .ReturnsAsync(new List<string> { "Administrator" });

        var result = await _controller.SetUserRolesAsync(
            userId, new SetUserRolesDto { Roles = ["Administrator"] });

        Assert.IsInstanceOfType<OkObjectResult>(result);
        _auditMock.Verify(
            a => a.LogAsync(It.IsAny<AuditEntry>(), It.IsAny<CancellationToken>()),
            Times.Never);
        _dispatcherMock.Verify(
            d => d.EnqueueAsync(It.IsAny<AdminEmailEvent>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }
}
