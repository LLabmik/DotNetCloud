using System.Reflection;
using System.Security.Claims;
using System.Text.Json;
using DotNetCloud.Core.Auth.Authorization;
using DotNetCloud.Core.Auth.Services;
using DotNetCloud.Core.Capabilities;
using DotNetCloud.Core.Data.Entities.Identity;
using DotNetCloud.Core.DTOs;
using DotNetCloud.Core.Server.Controllers;
using DotNetCloud.Core.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace DotNetCloud.Core.Server.Tests.Controllers;

/// <summary>
/// Tests for <see cref="AdminEmailNotificationsController"/>.
/// </summary>
[TestClass]
public sealed class AdminEmailNotificationsControllerTests
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private Mock<IAdminEmailSettingsProvider> _settings = null!;
    private Mock<IAdminEmailTestSender> _testSender = null!;
    private Mock<IAuditLogger> _audit = null!;
    private Mock<UserManager<ApplicationUser>> _userManager = null!;
    private AdminEmailNotificationsController _controller = null!;

    [TestInitialize]
    public void Setup()
    {
        _settings = new Mock<IAdminEmailSettingsProvider>();
        _testSender = new Mock<IAdminEmailTestSender>();
        _audit = new Mock<IAuditLogger>();
        _audit
            .Setup(a => a.LogAsync(It.IsAny<AuditEntry>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        _userManager = new Mock<UserManager<ApplicationUser>>(
            Mock.Of<IUserStore<ApplicationUser>>(), null, null, null, null, null, null, null, null);

        _controller = new AdminEmailNotificationsController(
            _settings.Object,
            _testSender.Object,
            _audit.Object,
            _userManager.Object,
            NullLogger<AdminEmailNotificationsController>.Instance)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() },
        };
    }

    [TestMethod]
    public void Controller_RequiresAdminPolicy()
    {
        var authorize = typeof(AdminEmailNotificationsController).GetCustomAttribute<AuthorizeAttribute>();

        Assert.IsNotNull(authorize);
        Assert.AreEqual(AuthorizationPolicies.RequireAdmin, authorize!.Policy);
    }

    [TestMethod]
    public async Task GetAsync_ReturnsSettingsWithoutPassword()
    {
        _settings.Setup(s => s.GetSettingsAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new AdminEmailSettingsDto
        {
            Host = "smtp.example.com",
            HasPassword = true,
            IsConfigured = true,
        });

        var result = await _controller.GetAsync(CancellationToken.None);

        var ok = result as OkObjectResult;
        Assert.IsNotNull(ok);

        var json = JsonSerializer.Serialize(ok!.Value, JsonOptions);
        using var document = JsonDocument.Parse(json);
        var data = document.RootElement.GetProperty("data");

        Assert.AreEqual("smtp.example.com", data.GetProperty("host").GetString());
        Assert.IsTrue(data.GetProperty("hasPassword").GetBoolean());
        Assert.IsFalse(data.TryGetProperty("password", out _), "the password must never be part of the response");
    }

    [TestMethod]
    public async Task UpdateAsync_InvalidSettings_ReturnsBadRequestAndDoesNotSave()
    {
        var result = await _controller.UpdateAsync(
            new AdminEmailSettingsUpdateDto
            {
                Enabled = true,
                Host = "smtp.example.com",
                Port = 25,
                Security = "None",
                Username = "mailer",
                FromAddress = "cloud@example.com",
            },
            CancellationToken.None);

        var bad = result as BadRequestObjectResult;
        Assert.IsNotNull(bad);
        _settings.Verify(s => s.SaveAsync(It.IsAny<AdminEmailSettingsUpdateDto>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [TestMethod]
    public async Task UpdateAsync_ValidSettings_SavesAndAuditsEachChangedKeyWithoutValues()
    {
        _settings
            .Setup(s => s.SaveAsync(It.IsAny<AdminEmailSettingsUpdateDto>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(["AdminEmail:Host", "AdminEmail:Password"]);
        _settings
            .Setup(s => s.GetSettingsAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AdminEmailSettingsDto { Host = "smtp.example.com", HasPassword = true, IsConfigured = true });

        var result = await _controller.UpdateAsync(
            new AdminEmailSettingsUpdateDto
            {
                Enabled = true,
                Host = "smtp.example.com",
                Port = 587,
                Security = "StartTls",
                Username = "mailer",
                Password = "s3cret",
                FromAddress = "cloud@example.com",
            },
            CancellationToken.None);

        Assert.IsInstanceOfType<OkObjectResult>(result);
        _audit.Verify(
            a => a.LogAsync(
                It.Is<AuditEntry>(e =>
                    e.EntityType == "AdminEmailSettings"
                    && e.Action == AuditAction.Update
                    && e.Description == "admin-email-setting:AdminEmail:Host"),
                It.IsAny<CancellationToken>()),
            Times.Once);
        _audit.Verify(
            a => a.LogAsync(
                It.Is<AuditEntry>(e => e.Description == "admin-email-setting:AdminEmail:Password"),
                It.IsAny<CancellationToken>()),
            Times.Once);
        _audit.Verify(
            a => a.LogAsync(
                It.Is<AuditEntry>(e => e.Description != null && e.Description.Contains("s3cret", StringComparison.Ordinal)),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [TestMethod]
    public async Task SendTestAsync_WhenUserClaimMissing_ReturnsUnauthorized()
    {
        var result = await _controller.SendTestAsync(CancellationToken.None);

        Assert.IsInstanceOfType<UnauthorizedObjectResult>(result);
        _testSender.Verify(
            s => s.SendTestAsync(It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [TestMethod]
    public async Task SendTestAsync_WhenCallerHasNoEmail_ReturnsBadRequest()
    {
        var adminId = Guid.CreateVersion7();
        SetAdmin(adminId);
        _userManager
            .Setup(m => m.FindByIdAsync(adminId.ToString()))
            .ReturnsAsync(new ApplicationUser { Id = adminId, UserName = "admin", DisplayName = "Admin", Email = null });

        var result = await _controller.SendTestAsync(CancellationToken.None);

        var bad = result as BadRequestObjectResult;
        Assert.IsNotNull(bad);
        StringAssert.Contains(SerializeError(bad!), "ADMIN_EMAIL_NO_ADDRESS");
    }

    [TestMethod]
    public async Task SendTestAsync_WhenNotConfigured_ReturnsBadRequest()
    {
        var adminId = Guid.CreateVersion7();
        SetAdmin(adminId);
        _userManager
            .Setup(m => m.FindByIdAsync(adminId.ToString()))
            .ReturnsAsync(new ApplicationUser { Id = adminId, UserName = "admin", DisplayName = "Admin", Email = "admin@example.com" });
        _settings
            .Setup(s => s.GetSettingsAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AdminEmailSettingsDto { IsConfigured = false });

        var result = await _controller.SendTestAsync(CancellationToken.None);

        var bad = result as BadRequestObjectResult;
        Assert.IsNotNull(bad);
        StringAssert.Contains(SerializeError(bad!), "ADMIN_EMAIL_NOT_CONFIGURED");
    }

    [TestMethod]
    public async Task SendTestAsync_WorksWithMasterSwitchOff_AndReturnsTestResult()
    {
        var adminId = Guid.CreateVersion7();
        SetAdmin(adminId);
        _userManager
            .Setup(m => m.FindByIdAsync(adminId.ToString()))
            .ReturnsAsync(new ApplicationUser { Id = adminId, UserName = "admin", DisplayName = "Admin", Email = "admin@example.com" });
        _settings
            .Setup(s => s.GetSettingsAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AdminEmailSettingsDto { Enabled = false, IsConfigured = true });
        _testSender
            .Setup(s => s.SendTestAsync(adminId, "admin@example.com", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AdminEmailTestResultDto
            {
                AttemptedAtUtc = DateTime.UtcNow,
                Success = true,
                Message = "sent",
            });

        var result = await _controller.SendTestAsync(CancellationToken.None);

        Assert.IsInstanceOfType<OkObjectResult>(result);
        _testSender.Verify(s => s.SendTestAsync(adminId, "admin@example.com", It.IsAny<CancellationToken>()), Times.Once);
    }

    [TestMethod]
    public async Task SendTestAsync_WhenRateLimited_Returns429()
    {
        var adminId = Guid.CreateVersion7();
        SetAdmin(adminId);
        _userManager
            .Setup(m => m.FindByIdAsync(adminId.ToString()))
            .ReturnsAsync(new ApplicationUser { Id = adminId, UserName = "admin", DisplayName = "Admin", Email = "admin@example.com" });
        _settings
            .Setup(s => s.GetSettingsAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AdminEmailSettingsDto { IsConfigured = true });
        _testSender
            .Setup(s => s.SendTestAsync(adminId, It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AdminEmailTestResultDto
            {
                AttemptedAtUtc = DateTime.UtcNow,
                Success = false,
                RateLimited = true,
                Message = "slow down",
            });

        var result = await _controller.SendTestAsync(CancellationToken.None);

        var statusResult = result as ObjectResult;
        Assert.IsNotNull(statusResult);
        Assert.AreEqual(StatusCodes.Status429TooManyRequests, statusResult!.StatusCode);
    }

    private static string SerializeError(BadRequestObjectResult bad) =>
        JsonSerializer.Serialize(bad.Value, JsonOptions);

    private void SetAdmin(Guid userId)
    {
        var claims = new[]
        {
            new Claim("sub", userId.ToString()),
            new Claim(ClaimTypes.Role, "Administrator"),
        };
        _controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity(claims, "test")),
            },
        };
    }
}
