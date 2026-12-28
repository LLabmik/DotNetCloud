using System.Text.Json;
using DotNetCloud.Client.Core.Auth;
using DotNetCloud.Client.Core;
using DotNetCloud.Client.Core.LocalState;
using DotNetCloud.Client.Core.SelectiveSync;
using DotNetCloud.Client.Core.Sync;
using DotNetCloud.Client.Core.SyncIgnore;
using DotNetCloud.Client.Core.VirtualFiles;
using DotNetCloud.Client.SyncTray.Notifications;
using DotNetCloud.Client.SyncTray.Startup;
using DotNetCloud.Client.SyncTray.ViewModels;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace DotNetCloud.Client.SyncTray.Tests.ViewModels;

[TestClass]
public sealed class SettingsViewModelTests
{
    // ── AddAccount validation ─────────────────────────────────────────────

    [TestMethod]
    public async Task AddAccountAsync_EmptyServerUrl_SetsError()
    {
        var (vm, _, _, _) = BuildVm();

        await vm.AddAccountAsync(string.Empty, "/sync");

        Assert.IsFalse(string.IsNullOrEmpty(vm.AddAccountError));
    }

    [TestMethod]
    public void AddAccountServerUrl_DefaultsToEmptyString()
    {
        var (vm, _, _, _) = BuildVm();

        Assert.AreEqual(string.Empty, vm.AddAccountServerUrl);
    }

    [TestMethod]
    public async Task AddAccountAsync_InvalidServerUrl_SetsError()
    {
        var (vm, _, _, _) = BuildVm();

        await vm.AddAccountAsync("not-a-url", "/sync");

        Assert.IsFalse(string.IsNullOrEmpty(vm.AddAccountError));
    }

    [TestMethod]
    public async Task AddAccountAsync_EmptyFolder_SetsError()
    {
        var (vm, _, _, _) = BuildVm();

        await vm.AddAccountAsync("https://cloud.example.com", string.Empty);

        Assert.IsFalse(string.IsNullOrEmpty(vm.AddAccountError));
    }

    [TestMethod]
    public async Task AddAccountAsync_ValidInputs_CallsOAuth2AndIpc()
    {
        var (vm, syncMock, oauth2Mock, _) = BuildVm();

        var tokenInfo = new TokenInfo
        {
            AccessToken = BuildFakeJwt(Guid.CreateVersion7()),
            RefreshToken = "refresh",
            ExpiresAt = DateTimeOffset.UtcNow.AddHours(1),
        };

        oauth2Mock
            .Setup(o => o.AuthorizeAsync(
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<IEnumerable<string>>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(tokenInfo);

        syncMock
            .Setup(i => i.AddContextAsync(It.IsAny<AddAccountRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SyncContextRegistration
            {
                Id = Guid.CreateVersion7(),
                ServerBaseUrl = "https://cloud.example.com",
                UserId = Guid.CreateVersion7(),
                LocalFolderPath = "/tmp/sync",
                DisplayName = "test",
                AccountKey = "test-key",
                OsUserName = "testuser",
                DataDirectory = "/tmp/data",
            });

        syncMock
            .Setup(i => i.GetContextsAsync())
            .ReturnsAsync([]);

        await vm.AddAccountAsync("https://cloud.example.com", "/tmp/sync");

        Assert.AreEqual(string.Empty, vm.AddAccountError);
        oauth2Mock.Verify(
            o => o.AuthorizeAsync("https://cloud.example.com", It.IsAny<string>(), It.IsAny<IEnumerable<string>>(), It.IsAny<CancellationToken>()),
            Times.Once);
        syncMock.Verify(i => i.AddContextAsync(It.IsAny<AddAccountRequest>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [TestMethod]
    public async Task AddAccountAsync_ExistingAccount_SetsErrorAndSkipsAddFlow()
    {
        var (vm, syncMock, oauth2Mock, _) = BuildVm();

        var existingContextId = Guid.CreateVersion7();
        syncMock
            .Setup(i => i.GetContextsAsync())
            .ReturnsAsync([
                new SyncContextRegistration
                {
                    Id = existingContextId,
                    DisplayName = "test@example.com @ cloud.example.com",
                    ServerBaseUrl = "https://cloud.example.com",
                    LocalFolderPath = "/tmp/existing-sync",
                    UserId = Guid.CreateVersion7(),
                    AccountKey = "existing-key",
                    OsUserName = "testuser",
                    DataDirectory = "/tmp/data",
                }
            ]);

        syncMock
            .Setup(i => i.GetStatusAsync(existingContextId))
            .ReturnsAsync(new SyncStatus { State = SyncState.Idle });

        await vm.TrayVm.RefreshAccountsAsync();
        Assert.IsTrue(vm.HasAccount);

        await vm.AddAccountAsync("https://another.example.com", "/tmp/new-sync");

        StringAssert.Contains(vm.AddAccountError, "Only one account");
        oauth2Mock.Verify(
            o => o.AuthorizeAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<IEnumerable<string>>(), It.IsAny<CancellationToken>()),
            Times.Never);
        syncMock.Verify(
            i => i.AddContextAsync(It.IsAny<AddAccountRequest>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [TestMethod]
    public async Task AddAccountAsync_OAuth2Throws_SetsError()
    {
        var (vm, _, oauth2Mock, _) = BuildVm();

        oauth2Mock
            .Setup(o => o.AuthorizeAsync(
                It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<IEnumerable<string>>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("Auth failed"));

        await vm.AddAccountAsync("https://cloud.example.com", "/tmp/sync");

        Assert.IsFalse(string.IsNullOrEmpty(vm.AddAccountError));
        StringAssert.Contains(vm.AddAccountError, "Auth failed");
    }

    [TestMethod]
    public async Task AddAccountAsync_OAuth2Cancelled_SetsError()
    {
        var (vm, _, oauth2Mock, _) = BuildVm();

        oauth2Mock
            .Setup(o => o.AuthorizeAsync(
                It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<IEnumerable<string>>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new OperationCanceledException());

        await vm.AddAccountAsync("https://cloud.example.com", "/tmp/sync");

        Assert.IsFalse(string.IsNullOrEmpty(vm.AddAccountError));
        StringAssert.Contains(vm.AddAccountError, "cancelled");
    }

    // ── Initial storage-mode picker wiring ────────────────────────────────

    private static TokenInfo CreateTokenInfo() => new()
    {
        AccessToken = BuildFakeJwt(Guid.CreateVersion7()),
        RefreshToken = "refresh",
        ExpiresAt = DateTimeOffset.UtcNow.AddHours(1),
    };

    private static SyncContextRegistration CreateRegistration(string localFolder) => new()
    {
        Id = Guid.CreateVersion7(),
        ServerBaseUrl = "https://cloud.example.com",
        UserId = Guid.CreateVersion7(),
        LocalFolderPath = localFolder,
        DisplayName = "test",
        AccountKey = "test-key",
        OsUserName = "testuser",
        DataDirectory = Path.Combine(Path.GetTempPath(), "dnc-settings-test-data"),
    };

    [TestMethod]
    public async Task AddAccountAsync_WithVirtualMode_SetsStorageModeBeforeAddContext()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"dnc-settings-{Guid.CreateVersion7():N}");
        Directory.CreateDirectory(tempRoot);
        try
        {
            var vfsSettings = new VirtualFileSettings();
            var (vm, syncMock, oauth2Mock, _) = BuildVm(
                vfsSettings: vfsSettings,
                localSettingsPath: Path.Combine(tempRoot, "sync-tray-settings.json"));

            oauth2Mock
                .Setup(o => o.AuthorizeAsync(
                    It.IsAny<string>(), It.IsAny<string>(),
                    It.IsAny<IEnumerable<string>>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(CreateTokenInfo());

            var modeAtAdd = (VirtualFileStorageMode?)null;
            syncMock
                .Setup(i => i.AddContextAsync(It.IsAny<AddAccountRequest>(), It.IsAny<CancellationToken>()))
                .Callback<AddAccountRequest, CancellationToken>((_, _) => modeAtAdd = vfsSettings.StorageMode)
                .ReturnsAsync(CreateRegistration(Path.Combine(tempRoot, "sync")));

            await vm.AddAccountAsync(
                "https://cloud.example.com",
                Path.Combine(tempRoot, "sync"),
                VirtualFileStorageMode.FilesOnDemand);

            Assert.AreEqual(VirtualFileStorageMode.FilesOnDemand, modeAtAdd);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    [TestMethod]
    public async Task AddAccountAsync_WithVirtualMode_PersistsHasChosenStorageMode()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"dnc-settings-{Guid.CreateVersion7():N}");
        Directory.CreateDirectory(tempRoot);
        try
        {
            var settingsPath = Path.Combine(tempRoot, "sync-tray-settings.json");
            var (vm, syncMock, oauth2Mock, _) = BuildVm(
                vfsSettings: new VirtualFileSettings(),
                localSettingsPath: settingsPath);

            oauth2Mock
                .Setup(o => o.AuthorizeAsync(
                    It.IsAny<string>(), It.IsAny<string>(),
                    It.IsAny<IEnumerable<string>>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(CreateTokenInfo());

            syncMock
                .Setup(i => i.AddContextAsync(It.IsAny<AddAccountRequest>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(CreateRegistration(Path.Combine(tempRoot, "sync")));

            await vm.AddAccountAsync(
                "https://cloud.example.com",
                Path.Combine(tempRoot, "sync"),
                VirtualFileStorageMode.FilesOnDemand);

            Assert.IsTrue(vm.HasChosenStorageMode);
            Assert.IsTrue(File.Exists(settingsPath));

            using var doc = JsonDocument.Parse(await File.ReadAllTextAsync(settingsPath));
            Assert.IsTrue(doc.RootElement.GetProperty("HasChosenStorageMode").GetBoolean());
            Assert.AreEqual(
                (int)VirtualFileStorageMode.FilesOnDemand,
                doc.RootElement.GetProperty("StorageMode").GetInt32());
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    [TestMethod]
    public async Task AddAccountAsync_WhenAddContextFails_DoesNotSetHasChosenStorageMode()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"dnc-settings-{Guid.CreateVersion7():N}");
        Directory.CreateDirectory(tempRoot);
        try
        {
            var settingsPath = Path.Combine(tempRoot, "sync-tray-settings.json");
            var vfsSettings = new VirtualFileSettings();
            var (vm, syncMock, oauth2Mock, _) = BuildVm(
                vfsSettings: vfsSettings,
                localSettingsPath: settingsPath);

            oauth2Mock
                .Setup(o => o.AuthorizeAsync(
                    It.IsAny<string>(), It.IsAny<string>(),
                    It.IsAny<IEnumerable<string>>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(CreateTokenInfo());

            syncMock
                .Setup(i => i.AddContextAsync(It.IsAny<AddAccountRequest>(), It.IsAny<CancellationToken>()))
                .ThrowsAsync(new InvalidOperationException("add failed"));

            await vm.AddAccountAsync(
                "https://cloud.example.com",
                Path.Combine(tempRoot, "sync"),
                VirtualFileStorageMode.FilesOnDemand);

            Assert.IsFalse(vm.HasChosenStorageMode);
            Assert.IsFalse(File.Exists(settingsPath));
            StringAssert.Contains(vm.AddAccountError, "add failed");
            Assert.AreEqual(
                VirtualFileStorageMode.DownloadAll,
                vfsSettings.StorageMode,
                "In-memory storage mode must be restored when the add fails.");
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    [TestMethod]
    public async Task AddAccountAsync_WhenStatusReportsError_SetsAddAccountError()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"dnc-settings-{Guid.CreateVersion7():N}");
        Directory.CreateDirectory(tempRoot);
        try
        {
            var settingsPath = Path.Combine(tempRoot, "sync-tray-settings.json");
            var (vm, syncMock, oauth2Mock, notifMock) = BuildVm(
                vfsSettings: new VirtualFileSettings(),
                localSettingsPath: settingsPath);

            oauth2Mock
                .Setup(o => o.AuthorizeAsync(
                    It.IsAny<string>(), It.IsAny<string>(),
                    It.IsAny<IEnumerable<string>>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(CreateTokenInfo());

            var registration = CreateRegistration(Path.Combine(tempRoot, "sync"));
            syncMock
                .Setup(i => i.AddContextAsync(It.IsAny<AddAccountRequest>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(registration);

            syncMock
                .Setup(i => i.GetStatusAsync(registration.Id, It.IsAny<CancellationToken>()))
                .ReturnsAsync(new SyncStatus { State = SyncState.Error, LastError = "FUSE not available" });

            await vm.AddAccountAsync(
                "https://cloud.example.com",
                Path.Combine(tempRoot, "sync"),
                VirtualFileStorageMode.FilesOnDemand);

            Assert.IsTrue(vm.HasChosenStorageMode);
            StringAssert.Contains(vm.AddAccountError, "FUSE not available");
            notifMock.Verify(
                n => n.ShowNotification(
                    It.IsAny<string>(),
                    It.Is<string>(b => b.Contains("FUSE not available")),
                    NotificationType.Warning,
                    It.IsAny<string?>(),
                    It.IsAny<string?>(),
                    It.IsAny<string?>()),
                Times.Once);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }

    [TestMethod]
    public async Task CanAddFolder_WhenFilesOnDemand_RemainsTrue()
    {
        var contextId = Guid.CreateVersion7();
        var syncMock = new Mock<ISyncContextManager>();
        syncMock.Setup(s => s.GetContextsAsync()).ReturnsAsync([
            new SyncContextRegistration
            {
                Id = contextId,
                DisplayName = "test @ cloud.example.com",
                ServerBaseUrl = "https://cloud.example.com",
                LocalFolderPath = "/tmp/sync",
                UserId = Guid.CreateVersion7(),
                AccountKey = "acct",
                OsUserName = "testuser",
                DataDirectory = "/tmp/data",
            }
        ]);
        syncMock
            .Setup(s => s.GetStatusAsync(contextId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SyncStatus { State = SyncState.Idle });

        var chatMock = new Mock<IChatSignalRClient>();
        chatMock.Setup(c => c.ConnectAsync(It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
        var vfsSettings = new VirtualFileSettings { StorageMode = VirtualFileStorageMode.FilesOnDemand };
        var trayVm = new TrayViewModel(
            syncMock.Object, chatMock.Object, new Mock<INotificationService>().Object,
            vfsSettings, new Mock<ILocalStateDb>().Object,
            NullLogger<TrayViewModel>.Instance);

        var startupManager = new Mock<IDesktopStartupManager>();
        startupManager.Setup(m => m.TryApplyStartOnLogin(It.IsAny<bool>())).Returns(true);

        var vm = new SettingsViewModel(
            trayVm, syncMock.Object, new Mock<IOAuth2Service>().Object,
            new Mock<ISyncIgnoreParser>().Object,
            new Mock<ISelectiveSyncConfig>().Object,
            startupManager.Object,
            vfsSettings,
            NullLogger<SettingsViewModel>.Instance);

        await trayVm.RefreshAccountsAsync();

        Assert.IsTrue(vm.CanAddFolder);
    }

    // ── RemoveAccount ─────────────────────────────────────────────────────

    [TestMethod]
    public async Task RemoveAccountAsync_DelegatesToTrayViewModel()
    {
        var (vm, syncMock, _, _) = BuildVm();
        var contextId = Guid.CreateVersion7();

        syncMock
            .Setup(i => i.GetContextsAsync())
            .ReturnsAsync([
                new SyncContextRegistration
                {
                    Id = contextId,
                    DisplayName = "test@example.com @ cloud.example.com",
                    ServerBaseUrl = "https://cloud.example.com",
                    LocalFolderPath = "/tmp/sync",
                    UserId = Guid.CreateVersion7(),
                    AccountKey = "acct",
                    OsUserName = "testuser",
                    DataDirectory = "/tmp/data",
                }
            ]);
        syncMock
            .Setup(i => i.GetStatusAsync(contextId))
            .ReturnsAsync(new SyncStatus { State = SyncState.Idle });
        syncMock
            .Setup(i => i.RemoveContextAsync(contextId, It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        await vm.TrayVm.RefreshAccountsAsync();
        await vm.RemoveAccountAsync();

        syncMock.Verify(i => i.RemoveContextAsync(contextId, It.IsAny<CancellationToken>()), Times.Once);
    }

    [TestMethod]
    public void RemoveFolderCommand_IsWired()
    {
        var (vm, _, _, _) = BuildVm();
        Assert.IsNotNull(vm.RemoveFolderCommand);
    }

    // ── Reconnect ─────────────────────────────────────────────────────────

    [TestMethod]
    public async Task BeginReconnectAccountFlowAsync_NoAccount_SetsError()
    {
        var (vm, syncMock, oauth2Mock, _) = BuildVm();

        await vm.BeginReconnectAccountFlowAsync();

        Assert.IsFalse(string.IsNullOrEmpty(vm.ReconnectError));
        oauth2Mock.Verify(
            o => o.AuthorizeAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<IEnumerable<string>>(), It.IsAny<CancellationToken>()),
            Times.Never);
        syncMock.Verify(
            i => i.ReauthenticateAccountAsync(It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<DateTimeOffset>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [TestMethod]
    public async Task BeginReconnectAccountFlowAsync_WithAccount_ReauthsAndRefreshes()
    {
        var (vm, syncMock, oauth2Mock, _) = BuildVm();

        var contextId = Guid.CreateVersion7();
        syncMock
            .Setup(i => i.GetContextsAsync())
            .ReturnsAsync([
                new SyncContextRegistration
                {
                    Id = contextId,
                    DisplayName = "test@example.com @ cloud.example.com",
                    ServerBaseUrl = "https://cloud.example.com",
                    LocalFolderPath = "/tmp/sync",
                    UserId = Guid.CreateVersion7(),
                    AccountKey = "acct",
                    OsUserName = "testuser",
                    DataDirectory = "/tmp/data",
                }
            ]);
        syncMock
            .Setup(i => i.GetStatusAsync(contextId))
            .ReturnsAsync(new SyncStatus { State = SyncState.Idle });

        var tokenInfo = new TokenInfo
        {
            AccessToken = BuildFakeJwt(Guid.CreateVersion7()),
            RefreshToken = "fresh-refresh",
            ExpiresAt = DateTimeOffset.UtcNow.AddHours(2),
        };
        oauth2Mock
            .Setup(o => o.AuthorizeAsync(
                It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<IEnumerable<string>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(tokenInfo);

        syncMock
            .Setup(i => i.ReauthenticateAccountAsync(
                contextId, tokenInfo.AccessToken, tokenInfo.RefreshToken!, tokenInfo.ExpiresAt, It.IsAny<CancellationToken>()))
            .ReturnsAsync(1);

        await vm.TrayVm.RefreshAccountsAsync();
        Assert.IsTrue(vm.HasAccount);

        await vm.BeginReconnectAccountFlowAsync();

        Assert.AreEqual(string.Empty, vm.ReconnectError);
        oauth2Mock.Verify(
            o => o.AuthorizeAsync("https://cloud.example.com", It.IsAny<string>(), It.IsAny<IEnumerable<string>>(), It.IsAny<CancellationToken>()),
            Times.Once);
        syncMock.Verify(
            i => i.ReauthenticateAccountAsync(
                contextId, tokenInfo.AccessToken, tokenInfo.RefreshToken!, tokenInfo.ExpiresAt, It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [TestMethod]
    public async Task BeginReconnectAccountFlowAsync_OAuth2Throws_SetsError()
    {
        var (vm, syncMock, oauth2Mock, _) = BuildVm();

        var contextId = Guid.CreateVersion7();
        syncMock
            .Setup(i => i.GetContextsAsync())
            .ReturnsAsync([
                new SyncContextRegistration
                {
                    Id = contextId,
                    DisplayName = "test@example.com @ cloud.example.com",
                    ServerBaseUrl = "https://cloud.example.com",
                    LocalFolderPath = "/tmp/sync",
                    UserId = Guid.CreateVersion7(),
                    AccountKey = "acct",
                    OsUserName = "testuser",
                    DataDirectory = "/tmp/data",
                }
            ]);
        syncMock
            .Setup(i => i.GetStatusAsync(contextId))
            .ReturnsAsync(new SyncStatus { State = SyncState.Idle });

        oauth2Mock
            .Setup(o => o.AuthorizeAsync(
                It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<IEnumerable<string>>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("Auth failed"));

        await vm.TrayVm.RefreshAccountsAsync();
        await vm.BeginReconnectAccountFlowAsync();

        Assert.IsFalse(string.IsNullOrEmpty(vm.ReconnectError));
        StringAssert.Contains(vm.ReconnectError, "Auth failed");
        syncMock.Verify(
            i => i.ReauthenticateAccountAsync(It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<DateTimeOffset>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [TestMethod]
    public async Task BeginReconnectAccountFlowAsync_OAuth2Cancelled_SetsError()
    {
        var (vm, syncMock, oauth2Mock, _) = BuildVm();

        var contextId = Guid.CreateVersion7();
        syncMock
            .Setup(i => i.GetContextsAsync())
            .ReturnsAsync([
                new SyncContextRegistration
                {
                    Id = contextId,
                    DisplayName = "test@example.com @ cloud.example.com",
                    ServerBaseUrl = "https://cloud.example.com",
                    LocalFolderPath = "/tmp/sync",
                    UserId = Guid.CreateVersion7(),
                    AccountKey = "acct",
                    OsUserName = "testuser",
                    DataDirectory = "/tmp/data",
                }
            ]);
        syncMock
            .Setup(i => i.GetStatusAsync(contextId))
            .ReturnsAsync(new SyncStatus { State = SyncState.Idle });

        oauth2Mock
            .Setup(o => o.AuthorizeAsync(
                It.IsAny<string>(), It.IsAny<string>(),
                It.IsAny<IEnumerable<string>>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new OperationCanceledException());

        await vm.TrayVm.RefreshAccountsAsync();
        await vm.BeginReconnectAccountFlowAsync();

        Assert.IsFalse(string.IsNullOrEmpty(vm.ReconnectError));
        StringAssert.Contains(vm.ReconnectError, "cancelled");
        syncMock.Verify(
            i => i.ReauthenticateAccountAsync(It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<DateTimeOffset>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [TestMethod]
    public async Task IsMuteChatNotifications_PersistsAndLoadsFromLocalSettingsJson()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"dotnetcloud-sync-tray-tests-{Guid.CreateVersion7():N}");
        Directory.CreateDirectory(tempDir);
        var settingsPath = Path.Combine(tempDir, "sync-tray-settings.json");

        try
        {
            var syncMock = new Mock<ISyncContextManager>();
            syncMock.Setup(s => s.GetContextsAsync()).ReturnsAsync(new List<SyncContextRegistration>());

            var chatMock = new Mock<IChatSignalRClient>();
            chatMock.Setup(c => c.ConnectAsync(It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);

            var notifMock = new Mock<INotificationService>();
            var vfsSettings = new VirtualFileSettings();
            var stateDbMock = new Mock<ILocalStateDb>();
            var trayVm = new TrayViewModel(syncMock.Object, chatMock.Object, notifMock.Object, vfsSettings, stateDbMock.Object, NullLogger<TrayViewModel>.Instance);
            var oauth2Mock = new Mock<IOAuth2Service>();
            var startupManager = new Mock<IDesktopStartupManager>();
            startupManager.Setup(m => m.TryApplyStartOnLogin(It.IsAny<bool>())).Returns(true);

            var vm1 = new SettingsViewModel(
                trayVm,
                syncMock.Object,
                oauth2Mock.Object,
                new Mock<ISyncIgnoreParser>().Object,
                new Mock<ISelectiveSyncConfig>().Object,
                startupManager.Object,
                vfsSettings,
                NullLogger<SettingsViewModel>.Instance,
                settingsPath);

            vm1.IsMuteChatNotifications = true;
            await Task.Delay(100);

            var vm2 = new SettingsViewModel(
                trayVm,
                syncMock.Object,
                oauth2Mock.Object,
                new Mock<ISyncIgnoreParser>().Object,
                new Mock<ISelectiveSyncConfig>().Object,
                startupManager.Object,
                vfsSettings,
                NullLogger<SettingsViewModel>.Instance,
                settingsPath);

            Assert.IsTrue(vm2.IsMuteChatNotifications);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [TestMethod]
    public async Task StartOnLogin_PersistsAndCreatesLinuxAutostartEntry()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"dotnetcloud-sync-startup-tests-{Guid.CreateVersion7():N}");
        var settingsPath = Path.Combine(tempDir, "sync-tray-settings.json");
        var autostartDir = Path.Combine(tempDir, "autostart");
        var trayExecutablePath = Path.Combine(tempDir, "dotnetcloud-sync-tray");

        Directory.CreateDirectory(tempDir);
        await File.WriteAllTextAsync(trayExecutablePath, string.Empty);

        try
        {
            var syncMock = new Mock<ISyncContextManager>();
            syncMock.Setup(s => s.GetContextsAsync()).ReturnsAsync(new List<SyncContextRegistration>());

            var chatMock = new Mock<IChatSignalRClient>();
            chatMock.Setup(c => c.ConnectAsync(It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);

            var notifMock = new Mock<INotificationService>();
            var vfsSettings = new VirtualFileSettings();
            var stateDbMock = new Mock<ILocalStateDb>();
            var trayVm = new TrayViewModel(syncMock.Object, chatMock.Object, notifMock.Object, vfsSettings, stateDbMock.Object, NullLogger<TrayViewModel>.Instance);
            var startupManager = new DesktopStartupManager(
                NullLogger<DesktopStartupManager>.Instance,
                trayExecutablePathProvider: () => trayExecutablePath,
                autostartDirectory: autostartDir,
                isLinux: () => true);

            var vm1 = new SettingsViewModel(
                trayVm,
                syncMock.Object,
                new Mock<IOAuth2Service>().Object,
                new Mock<ISyncIgnoreParser>().Object,
                new Mock<ISelectiveSyncConfig>().Object,
                startupManager,
                vfsSettings,
                NullLogger<SettingsViewModel>.Instance,
                settingsPath);

            vm1.StartOnLogin = true;
            await Task.Delay(100);

            var desktopFilePath = Path.Combine(autostartDir, "dotnetcloud-sync-tray.desktop");
            Assert.IsTrue(File.Exists(desktopFilePath));

            var desktopFileContents = await File.ReadAllTextAsync(desktopFilePath);
            var normalizedDesktopFileContents = desktopFileContents.Replace("\\\\", "\\", StringComparison.Ordinal);
            StringAssert.Contains(normalizedDesktopFileContents, $"Exec=\"{trayExecutablePath}\"");

            var vm2 = new SettingsViewModel(
                trayVm,
                syncMock.Object,
                new Mock<IOAuth2Service>().Object,
                new Mock<ISyncIgnoreParser>().Object,
                new Mock<ISelectiveSyncConfig>().Object,
                startupManager,
                vfsSettings,
                NullLogger<SettingsViewModel>.Instance,
                settingsPath);

            Assert.IsTrue(vm2.StartOnLogin);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [TestMethod]
    public async Task StartOnLogin_DisablingRemovesLinuxAutostartEntry()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"dotnetcloud-sync-startup-tests-{Guid.CreateVersion7():N}");
        var settingsPath = Path.Combine(tempDir, "sync-tray-settings.json");
        var autostartDir = Path.Combine(tempDir, "autostart");
        var trayExecutablePath = Path.Combine(tempDir, "dotnetcloud-sync-tray");

        Directory.CreateDirectory(tempDir);
        await File.WriteAllTextAsync(trayExecutablePath, string.Empty);

        try
        {
            var syncMock = new Mock<ISyncContextManager>();
            syncMock.Setup(s => s.GetContextsAsync()).ReturnsAsync(new List<SyncContextRegistration>());

            var chatMock = new Mock<IChatSignalRClient>();
            chatMock.Setup(c => c.ConnectAsync(It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);

            var notifMock = new Mock<INotificationService>();
            var vfsSettings = new VirtualFileSettings();
            var stateDbMock = new Mock<ILocalStateDb>();
            var trayVm = new TrayViewModel(syncMock.Object, chatMock.Object, notifMock.Object, vfsSettings, stateDbMock.Object, NullLogger<TrayViewModel>.Instance);
            var startupManager = new DesktopStartupManager(
                NullLogger<DesktopStartupManager>.Instance,
                trayExecutablePathProvider: () => trayExecutablePath,
                autostartDirectory: autostartDir,
                isLinux: () => true);

            var vm1 = new SettingsViewModel(
                trayVm,
                syncMock.Object,
                new Mock<IOAuth2Service>().Object,
                new Mock<ISyncIgnoreParser>().Object,
                new Mock<ISelectiveSyncConfig>().Object,
                startupManager,
                vfsSettings,
                NullLogger<SettingsViewModel>.Instance,
                settingsPath);

            vm1.StartOnLogin = true;
            await Task.Delay(100);

            var desktopFilePath = Path.Combine(autostartDir, "dotnetcloud-sync-tray.desktop");
            Assert.IsTrue(File.Exists(desktopFilePath));

            vm1.StartOnLogin = false;
            await Task.Delay(100);

            Assert.IsFalse(File.Exists(desktopFilePath));

            var vm2 = new SettingsViewModel(
                trayVm,
                syncMock.Object,
                new Mock<IOAuth2Service>().Object,
                new Mock<ISyncIgnoreParser>().Object,
                new Mock<ISelectiveSyncConfig>().Object,
                startupManager,
                vfsSettings,
                NullLogger<SettingsViewModel>.Instance,
                settingsPath);

            Assert.IsFalse(vm2.StartOnLogin);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [TestMethod]
    public async Task StartupManager_EnsuresLinuxApplicationLauncherEntry()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"dotnetcloud-sync-launcher-tests-{Guid.CreateVersion7():N}");
        var trayExecutablePath = Path.Combine(tempDir, "dotnetcloud-sync-tray");
        var applicationsDir = Path.Combine(tempDir, "applications");

        Directory.CreateDirectory(tempDir);
        await File.WriteAllTextAsync(trayExecutablePath, string.Empty);

        try
        {
            var startupManager = new DesktopStartupManager(
                NullLogger<DesktopStartupManager>.Instance,
                trayExecutablePathProvider: () => trayExecutablePath,
                applicationsDirectory: applicationsDir,
                systemDesktopDirectory: tempDir, // ensure system-wide check doesn't interfere
                isLinux: () => true);

            var created = startupManager.TryEnsureApplicationLauncher();
            Assert.IsTrue(created);

            var launcherPath = Path.Combine(applicationsDir, "dotnetcloud-sync-tray.desktop");
            Assert.IsTrue(File.Exists(launcherPath));

            var launcherContents = await File.ReadAllTextAsync(launcherPath);
            var normalizedLauncherContents = launcherContents.Replace("\\\\", "\\", StringComparison.Ordinal);
            StringAssert.Contains(launcherContents, "Name=DotNetCloud Sync Client");
            StringAssert.Contains(normalizedLauncherContents, $"Exec=\"{trayExecutablePath}\"");
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    // ── Helpers ───────────────────────────────────────────────────────────

    private static (SettingsViewModel vm, Mock<ISyncContextManager> syncMock, Mock<IOAuth2Service> oauth2Mock, Mock<INotificationService> notifMock)
        BuildVm(
            VirtualFileSettings? vfsSettings = null,
            string? localSettingsPath = null,
            IVirtualFileProviderFactory? vfsFactory = null)
    {
        var syncMock = new Mock<ISyncContextManager>();
        syncMock.Setup(s => s.GetContextsAsync()).ReturnsAsync(new List<SyncContextRegistration>());
        syncMock
            .Setup(s => s.GetStatusAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((SyncStatus?)null);

        var chatMock = new Mock<IChatSignalRClient>();
        chatMock.Setup(c => c.ConnectAsync(It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);

        var notifMock = new Mock<INotificationService>();
        vfsSettings ??= new VirtualFileSettings();
        var stateDbMock = new Mock<ILocalStateDb>();
        var trayVm = new TrayViewModel(
            syncMock.Object, chatMock.Object, notifMock.Object,
            vfsSettings, stateDbMock.Object,
            NullLogger<TrayViewModel>.Instance);

        var oauth2Mock = new Mock<IOAuth2Service>();
        var startupManager = new Mock<IDesktopStartupManager>();
        startupManager.Setup(m => m.TryApplyStartOnLogin(It.IsAny<bool>())).Returns(true);

        var settingsVm = new SettingsViewModel(
            trayVm, syncMock.Object, oauth2Mock.Object,
            new Mock<ISyncIgnoreParser>().Object,
            new Mock<ISelectiveSyncConfig>().Object,
            startupManager.Object,
            vfsSettings,
            NullLogger<SettingsViewModel>.Instance,
            localSettingsPath,
            vfsFactory);

        return (settingsVm, syncMock, oauth2Mock, notifMock);
    }

    /// <summary>
    /// Creates a minimal JWT (header.payload.signature) with the given <c>sub</c> claim
    /// so that <see cref="SettingsViewModel"/> can extract a user ID from it.
    /// </summary>
    private static string BuildFakeJwt(Guid userId)
    {
        var header = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("{\"alg\":\"none\"}")).TrimEnd('=');
        var payload = Convert.ToBase64String(
            System.Text.Encoding.UTF8.GetBytes($"{{\"sub\":\"{userId}\"}}")).TrimEnd('=');
        return $"{header}.{payload}.fake-signature";
    }
}
