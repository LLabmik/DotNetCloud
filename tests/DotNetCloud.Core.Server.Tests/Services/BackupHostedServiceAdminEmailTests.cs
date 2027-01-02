using DotNetCloud.Core.DTOs;
using DotNetCloud.Core.Server.Services;
using DotNetCloud.Core.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace DotNetCloud.Core.Server.Tests.Services;

/// <summary>
/// Verifies that scheduled backup failures and exceptions dispatch administrator notification
/// emails through <see cref="IAdminEmailDispatcher"/>.
/// </summary>
[TestClass]
public sealed class BackupHostedServiceAdminEmailTests
{
    private Mock<IAdminSettingsService> _settingsService = null!;
    private Mock<IBackupService> _backupService = null!;
    private Mock<IAdminEmailDispatcher> _dispatcher = null!;

    [TestInitialize]
    public void Setup()
    {
        _settingsService = new Mock<IAdminSettingsService>();
        _backupService = new Mock<IBackupService>();
        _dispatcher = new Mock<IAdminEmailDispatcher>();
        _dispatcher
            .Setup(d => d.EnqueueAsync(It.IsAny<AdminEmailEvent>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        _settingsService
            .Setup(s => s.ListSettingsAsync("dotnetcloud.core"))
            .ReturnsAsync(new List<SystemSettingDto>
            {
                new() { Module = "dotnetcloud.core", Key = "Backup:Enabled", Value = "true" },
                new() { Module = "dotnetcloud.core", Key = "Backup:Schedule", Value = "daily" },
                new() { Module = "dotnetcloud.core", Key = "Backup:TimeUtc", Value = "00:00" },
                new() { Module = "dotnetcloud.core", Key = "Backup:NotifyOnSuccess", Value = "true" },
                new() { Module = "dotnetcloud.core", Key = "Backup:NotifyOnFailure", Value = "true" },
            });
    }

    [TestMethod]
    public async Task ScheduledBackupFailure_DispatchesBackupFailedEmail()
    {
        _backupService
            .Setup(b => b.CreateBackupAsync(It.IsAny<string?>(), It.IsAny<BackupOptions?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new BackupResult { Success = false, ErrorMessage = "no space left on device" });

        await RunOneSchedulingPassAsync();

        _dispatcher.Verify(
            d => d.EnqueueAsync(
                It.Is<AdminEmailEvent>(e =>
                    e.EventKey == AdminEmailEventKeys.BackupFailed
                    && e.Group == AdminEmailGroup.System
                    && e.Summary.Contains("no space left on device", StringComparison.Ordinal)),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [TestMethod]
    public async Task ScheduledBackupException_DispatchesBackupFailedEmail()
    {
        _backupService
            .Setup(b => b.CreateBackupAsync(It.IsAny<string?>(), It.IsAny<BackupOptions?>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new IOException("disk exploded"));

        await RunOneSchedulingPassAsync();

        _dispatcher.Verify(
            d => d.EnqueueAsync(
                It.Is<AdminEmailEvent>(e =>
                    e.EventKey == AdminEmailEventKeys.BackupFailed
                    && e.Group == AdminEmailGroup.System
                    && e.DetailRows != null
                    && e.DetailRows.Any(r => r.Value == nameof(IOException))),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [TestMethod]
    public async Task ScheduledBackupSuccess_DispatchesBackupSucceededEmail()
    {
        _backupService
            .Setup(b => b.CreateBackupAsync(It.IsAny<string?>(), It.IsAny<BackupOptions?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new BackupResult
            {
                Success = true,
                FilePath = "/backups/backup.tar.gz",
                FileCount = 12,
                SizeBytes = 2048,
            });

        await RunOneSchedulingPassAsync();

        _dispatcher.Verify(
            d => d.EnqueueAsync(
                It.Is<AdminEmailEvent>(e => e.EventKey == AdminEmailEventKeys.BackupSucceeded && e.Group == AdminEmailGroup.System),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    private async Task RunOneSchedulingPassAsync()
    {
        var services = new ServiceCollection();
        services.AddSingleton(_settingsService.Object);
        services.AddSingleton(_backupService.Object);
        await using var provider = services.BuildServiceProvider();

        var service = new BackupHostedService(
            provider.GetRequiredService<IServiceScopeFactory>(),
            new BackgroundServiceTracker(),
            NullLogger<BackupHostedService>.Instance,
            _dispatcher.Object);

        await service.StartAsync(CancellationToken.None);

        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (_dispatcher.Invocations.Count == 0)
        {
            if (DateTime.UtcNow >= deadline)
            {
                break;
            }

            await Task.Delay(10);
        }

        await service.StopAsync(CancellationToken.None);
        service.Dispose();
    }
}
