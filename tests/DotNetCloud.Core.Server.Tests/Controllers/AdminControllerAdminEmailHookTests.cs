using DotNetCloud.Core.Capabilities;
using DotNetCloud.Core.Constants;
using DotNetCloud.Core.DTOs;
using DotNetCloud.Core.Modules.Supervisor;
using DotNetCloud.Core.Server.Controllers;
using DotNetCloud.Core.Server.Services;
using DotNetCloud.Core.Server.Supervisor;
using DotNetCloud.Core.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;

namespace DotNetCloud.Core.Server.Tests.Controllers;

/// <summary>
/// Tests for the administrator email hooks in <see cref="AdminController"/>
/// (security policy changes, OIDC key rotation, restart, module uninstall/rollback).
/// </summary>
[TestClass]
public sealed class AdminControllerAdminEmailHookTests
{
    private Mock<IAdminSettingsService> _settingsService = null!;
    private Mock<IAdminModuleService> _moduleService = null!;
    private Mock<IAuditLogger> _audit = null!;
    private Mock<IHostApplicationLifetime> _hostLifetime = null!;
    private Mock<IAdminEmailDispatcher> _dispatcher = null!;
    private AdminController _controller = null!;

    [TestInitialize]
    public void Setup()
    {
        _settingsService = new Mock<IAdminSettingsService>();
        _settingsService
            .Setup(s => s.UpsertSettingAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<UpsertSystemSettingDto>()))
            .ReturnsAsync((string module, string key, UpsertSystemSettingDto dto) => new SystemSettingDto
            {
                Module = module,
                Key = key,
                Value = dto.Value,
                Description = dto.Description,
            });
        _moduleService = new Mock<IAdminModuleService>();
        _audit = new Mock<IAuditLogger>();
        _audit
            .Setup(a => a.LogAsync(It.IsAny<AuditEntry>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        _hostLifetime = new Mock<IHostApplicationLifetime>();
        _dispatcher = new Mock<IAdminEmailDispatcher>();
        _dispatcher
            .Setup(d => d.EnqueueAsync(It.IsAny<AdminEmailEvent>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var scopeFactory = new ServiceCollection().BuildServiceProvider().GetRequiredService<IServiceScopeFactory>();
        var backupRunner = new BackupJobRunner(scopeFactory, NullLogger<BackupJobRunner>.Instance);

        _controller = new AdminController(
            _settingsService.Object,
            _moduleService.Object,
            Mock.Of<HealthCheckService>(),
            Mock.Of<IBackgroundServiceTracker>(),
            Mock.Of<IBackupService>(),
            backupRunner,
            Mock.Of<IProcessSupervisor>(),
            _audit.Object,
            _hostLifetime.Object,
            Mock.Of<IModuleGrpcChannelProvider>(),
            Options.Create(new ProcessSupervisorOptions()),
            NullLogger<AdminController>.Instance,
            _dispatcher.Object)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() },
        };
    }

    [TestMethod]
    public async Task UpsertSettingAsync_MfaPolicyChange_EnqueuesSecurityPolicyEmail()
    {
        var result = await _controller.UpsertSettingAsync(
            SystemSettingKeys.CoreModule,
            SystemSettingKeys.MfaRequiredForAllUsers,
            new UpsertSystemSettingDto { Value = "true" });

        Assert.IsInstanceOfType<OkObjectResult>(result);
        _dispatcher.Verify(
            d => d.EnqueueAsync(
                It.Is<AdminEmailEvent>(e =>
                    e.EventKey == AdminEmailEventKeys.SecurityPolicyChanged
                    && e.Group == AdminEmailGroup.Security
                    && e.DetailRows != null
                    && e.DetailRows.Any(r => r.Label == "Setting" && r.Value == SystemSettingKeys.MfaRequiredForAllUsers)),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [TestMethod]
    public async Task UpsertSettingAsync_NonSecuritySetting_DoesNotEnqueueEmail()
    {
        var result = await _controller.UpsertSettingAsync(
            SystemSettingKeys.CoreModule,
            "SomeUnrelatedSetting",
            new UpsertSystemSettingDto { Value = "x" });

        Assert.IsInstanceOfType<OkObjectResult>(result);
        _dispatcher.Verify(
            d => d.EnqueueAsync(It.IsAny<AdminEmailEvent>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [TestMethod]
    public async Task RestartServerAsync_EnqueuesSystemGroupRestartEmail()
    {
        var result = await _controller.RestartServerAsync();

        Assert.IsInstanceOfType<AcceptedResult>(result);
        _dispatcher.Verify(
            d => d.EnqueueAsync(
                It.Is<AdminEmailEvent>(e =>
                    e.EventKey == AdminEmailEventKeys.ServerRestartRequested
                    && e.Group == AdminEmailGroup.System),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }
}
