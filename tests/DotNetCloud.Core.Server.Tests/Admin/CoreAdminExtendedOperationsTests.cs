using DotNetCloud.Core.Authorization;
using DotNetCloud.Core.Capabilities;
using DotNetCloud.Core.Data.Context;
using DotNetCloud.Core.Data.Entities.Modules;
using DotNetCloud.Core.Data.Naming;
using DotNetCloud.Core.DTOs;
using DotNetCloud.Core.Modules;
using DotNetCloud.Core.Server.Services;
using DotNetCloud.Core.Services;
using DotNetCloud.Modules.Files.Data;
using DotNetCloud.Modules.Files.Data.Services;
using DotNetCloud.Modules.Files.Models;
using DotNetCloud.Modules.Files.Options;
using DotNetCloud.Modules.Files.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace DotNetCloud.Core.Server.Tests.Admin;

/// <summary>
/// Tests for the core-host extended administration operations: module data stores, the Files
/// default-content template and backups. Everything runs in-process against the resolved
/// services; no shell, no process spawn and no path arguments.
/// </summary>
[TestClass]
public class CoreAdminExtendedOperationsTests
{
    private static readonly CallerContext AdminCaller =
        new(Guid.CreateVersion7(), [SystemRoleNames.Administrator], CallerType.User);

    private string _templateRoot = null!;

    [TestInitialize]
    public void Setup()
    {
        _templateRoot = Path.Combine(
            Path.GetTempPath(),
            "dnc-default-content-" + Guid.CreateVersion7().ToString("N"));
        Directory.CreateDirectory(_templateRoot);
    }

    [TestCleanup]
    public void Cleanup()
    {
        if (Directory.Exists(_templateRoot))
        {
            Directory.Delete(_templateRoot, recursive: true);
        }
    }

    [TestMethod]
    public void Handles_MatchesTheCoreExtendedOperations()
    {
        Assert.IsTrue(CoreAdminExtendedOperations.Handles(AdminOperationNames.DatastoreStatus));
        Assert.IsTrue(CoreAdminExtendedOperations.Handles(AdminOperationNames.DatastoreProvision));
        Assert.IsTrue(CoreAdminExtendedOperations.Handles(AdminOperationNames.DatastoreRotate));
        Assert.IsTrue(CoreAdminExtendedOperations.Handles(AdminOperationNames.DefaultContentStatus));
        Assert.IsTrue(CoreAdminExtendedOperations.Handles(AdminOperationNames.DefaultContentValidate));
        Assert.IsTrue(CoreAdminExtendedOperations.Handles(AdminOperationNames.DefaultContentReconcile));
        Assert.IsTrue(CoreAdminExtendedOperations.Handles(AdminOperationNames.DefaultContentSeedDefaults));
        Assert.IsTrue(CoreAdminExtendedOperations.Handles(AdminOperationNames.DefaultContentSyncSeed));
        Assert.IsTrue(CoreAdminExtendedOperations.Handles(AdminOperationNames.BackupManifest));
        Assert.IsTrue(CoreAdminExtendedOperations.Handles(AdminOperationNames.BackupCreate));

        Assert.IsFalse(CoreAdminExtendedOperations.Handles(AdminOperationNames.ModuleList));
        Assert.IsFalse(CoreAdminExtendedOperations.Handles(AdminOperationNames.Version));
        Assert.IsFalse(CoreAdminExtendedOperations.Handles(AdminOperationNames.ComponentStatus));
        Assert.IsFalse(CoreAdminExtendedOperations.Handles("shell.exec"));
    }

    [TestMethod]
    public async Task ExecuteAsync_OperationOutsideTheExtendedSet_IsRefused()
    {
        using var harness = Harness.Create(_templateRoot);

        var result = await CoreAdminExtendedOperations.ExecuteAsync(
            harness.Provider,
            AdminCaller,
            new AdminOperationRequest { Operation = AdminOperationNames.ModuleList },
            CancellationToken.None);

        Assert.AreEqual(AdminOperationStatus.Refused, result.Status);
    }

    // ── data stores ─────────────────────────────────────────

    [TestMethod]
    public async Task DataStoreStatus_NoStores_ReportsNoneProvisioned()
    {
        using var harness = Harness.Create(_templateRoot);

        var result = await CoreAdminExtendedOperations.ExecuteAsync(
            harness.Provider,
            AdminCaller,
            new AdminOperationRequest { Operation = AdminOperationNames.DatastoreStatus },
            CancellationToken.None);

        Assert.IsTrue(result.Succeeded);
        StringAssert.Contains(result.Output, "No isolated module data stores");
    }

    [TestMethod]
    public async Task DataStoreStatus_ListsStoresAndFlagsUndecryptableCredentials()
    {
        using var harness = Harness.Create(_templateRoot);
        await harness.SeedDataStoreAsync(new ModuleDataStore
        {
            ModuleId = "dotnetcloud.ai",
            Provider = "PostgreSQL",
            SchemaName = "mod_ai",
            PrincipalName = "mod_ai_user",
            EncryptedConnectionString = "encrypted-blob",
            Status = ModuleDataStoreStatus.Active,
            UpdatedAtUtc = new DateTime(2026, 12, 26, 10, 0, 0, DateTimeKind.Utc)
        });
        harness.Provisioning
            .Setup(p => p.GetConnectionStringAsync("dotnetcloud.ai", It.IsAny<CancellationToken>()))
            .ReturnsAsync((string?)null);

        var result = await CoreAdminExtendedOperations.ExecuteAsync(
            harness.Provider,
            AdminCaller,
            new AdminOperationRequest { Operation = AdminOperationNames.DatastoreStatus },
            CancellationToken.None);

        Assert.IsTrue(result.Succeeded);
        StringAssert.Contains(result.Output, "dotnetcloud.ai");
        StringAssert.Contains(result.Output, "schema=mod_ai");
        StringAssert.Contains(result.Output, "cannot be decrypted");
        StringAssert.Contains(result.Output, "Total: 1 data store(s)");
    }

    [TestMethod]
    public async Task DataStoreProvision_DelegatesToTheProvisioningService()
    {
        using var harness = Harness.Create(_templateRoot);
        harness.Provisioning
            .Setup(p => p.EnsureProvisionedAsync("dotnetcloud.ai", null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ModuleDataStoreProvisioningResult(true, "mod_ai", "mod_ai_user", null));

        var result = await CoreAdminExtendedOperations.ExecuteAsync(
            harness.Provider,
            AdminCaller,
            new AdminOperationRequest
            {
                Operation = AdminOperationNames.DatastoreProvision,
                ModuleId = "dotnetcloud.ai"
            },
            CancellationToken.None);

        Assert.IsTrue(result.Succeeded);
        StringAssert.Contains(result.Output, "schema=mod_ai");
        StringAssert.Contains(result.Output, "principal=mod_ai_user");
    }

    [TestMethod]
    public async Task DataStoreProvision_ServiceRefusal_IsReportedAsFailure()
    {
        using var harness = Harness.Create(_templateRoot);
        harness.Provisioning
            .Setup(p => p.EnsureProvisionedAsync("dotnetcloud.ai", null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(ModuleDataStoreProvisioningResult.Failed("Module is not installed."));

        var result = await CoreAdminExtendedOperations.ExecuteAsync(
            harness.Provider,
            AdminCaller,
            new AdminOperationRequest
            {
                Operation = AdminOperationNames.DatastoreProvision,
                ModuleId = "dotnetcloud.ai"
            },
            CancellationToken.None);

        Assert.AreEqual(AdminOperationStatus.Failed, result.Status);
        StringAssert.Contains(result.ErrorMessage, "not installed");
    }

    [TestMethod]
    public async Task DataStoreProvision_WithoutModuleId_IsRefused()
    {
        using var harness = Harness.Create(_templateRoot);

        var result = await CoreAdminExtendedOperations.ExecuteAsync(
            harness.Provider,
            AdminCaller,
            new AdminOperationRequest { Operation = AdminOperationNames.DatastoreProvision },
            CancellationToken.None);

        Assert.AreEqual(AdminOperationStatus.Refused, result.Status);
        StringAssert.Contains(result.ErrorMessage, "module id");
    }

    [TestMethod]
    public async Task DataStoreRotate_DelegatesToTheProvisioningService()
    {
        using var harness = Harness.Create(_templateRoot);
        harness.Provisioning
            .Setup(p => p.RotateCredentialsAsync("dotnetcloud.ai", null, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ModuleDataStoreProvisioningResult(true, "mod_ai", "mod_ai_user", null));

        var result = await CoreAdminExtendedOperations.ExecuteAsync(
            harness.Provider,
            AdminCaller,
            new AdminOperationRequest
            {
                Operation = AdminOperationNames.DatastoreRotate,
                ModuleId = "dotnetcloud.ai"
            },
            CancellationToken.None);

        Assert.IsTrue(result.Succeeded);
        StringAssert.Contains(result.Output, "Rotated credentials for dotnetcloud.ai");
    }

    // ── default content ─────────────────────────────────────

    [TestMethod]
    public async Task DefaultContentStatus_ReportsTemplateStateAndQueue()
    {
        using var harness = Harness.Create(_templateRoot);
        await File.WriteAllTextAsync(Path.Combine(_templateRoot, "welcome.txt"), "hello");
        await harness.SeedProvisioningAsync(new UserContentProvisioning
        {
            UserId = Guid.CreateVersion7(),
            Status = UserContentProvisioningStatus.Completed,
            PendingUpdates = 2,
            PendingDeletions = 1
        });

        var result = await CoreAdminExtendedOperations.ExecuteAsync(
            harness.Provider,
            AdminCaller,
            new AdminOperationRequest { Operation = AdminOperationNames.DefaultContentStatus },
            CancellationToken.None);

        Assert.IsTrue(result.Succeeded);
        StringAssert.Contains(result.Output, "Enabled: yes");
        StringAssert.Contains(result.Output, "Template:");
        StringAssert.Contains(result.Output, "Users tracked: 1 (1 completed, 0 failed)");
        StringAssert.Contains(result.Output, "Pending: 2 update(s), 1 deletion(s)");
    }

    [TestMethod]
    public async Task DefaultContentValidate_ReportsTemplateAndIssues()
    {
        using var harness = Harness.Create(_templateRoot);
        await File.WriteAllTextAsync(Path.Combine(_templateRoot, "welcome.txt"), "hello");

        var result = await CoreAdminExtendedOperations.ExecuteAsync(
            harness.Provider,
            AdminCaller,
            new AdminOperationRequest { Operation = AdminOperationNames.DefaultContentValidate },
            CancellationToken.None);

        Assert.IsTrue(result.Succeeded);
        StringAssert.Contains(result.Output, "Template:");
        StringAssert.Contains(result.Output, "Valid:");
    }

    [TestMethod]
    public async Task DefaultContentSeedDefaults_CreatesStockFolders()
    {
        using var harness = Harness.Create(_templateRoot);

        var result = await CoreAdminExtendedOperations.ExecuteAsync(
            harness.Provider,
            AdminCaller,
            new AdminOperationRequest { Operation = AdminOperationNames.DefaultContentSeedDefaults },
            CancellationToken.None);

        Assert.IsTrue(result.Succeeded);
        StringAssert.Contains(result.Output, "stock folder(s)");
        foreach (var folder in DefaultUserContentStore.StockFolders)
        {
            Assert.IsTrue(
                Directory.Exists(Path.Combine(_templateRoot, folder)),
                $"Expected stock folder '{folder}' to be created.");
        }
    }

    [TestMethod]
    public async Task DefaultContentReconcile_WithoutAdminService_Fails()
    {
        using var harness = Harness.Create(_templateRoot);

        var result = await CoreAdminExtendedOperations.ExecuteAsync(
            harness.Provider,
            AdminCaller,
            new AdminOperationRequest { Operation = AdminOperationNames.DefaultContentReconcile },
            CancellationToken.None);

        Assert.AreEqual(AdminOperationStatus.Failed, result.Status);
        StringAssert.Contains(result.ErrorMessage, "unavailable");
    }

    // ── backups ─────────────────────────────────────────────

    [TestMethod]
    public async Task BackupManifest_ReportsLastBackupFromTheBackupService()
    {
        using var harness = Harness.Create(_templateRoot);
        harness.Backup
            .Setup(b => b.GetStatusAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new BackupStatusInfo
            {
                IsRunning = false,
                LastBackupTime = new DateTime(2026, 12, 25, 22, 0, 0, DateTimeKind.Utc),
                LastBackupSuccess = true,
                LastBackupPath = "/var/lib/dotnetcloud/backups/backup.zip",
                LastBackupSizeBytes = 2048,
                LastBackupFileCount = 12
            });

        var result = await CoreAdminExtendedOperations.ExecuteAsync(
            harness.Provider,
            AdminCaller,
            new AdminOperationRequest { Operation = AdminOperationNames.BackupManifest },
            CancellationToken.None);

        Assert.IsTrue(result.Succeeded);
        StringAssert.Contains(result.Output, "Running: no");
        StringAssert.Contains(result.Output, "succeeded");
        StringAssert.Contains(result.Output, "Files: 12");
    }

    [TestMethod]
    public async Task BackupManifest_NoStatusSource_Fails()
    {
        using var harness = Harness.Create(_templateRoot, includeBackupService: false);

        var result = await CoreAdminExtendedOperations.ExecuteAsync(
            harness.Provider,
            AdminCaller,
            new AdminOperationRequest { Operation = AdminOperationNames.BackupManifest },
            CancellationToken.None);

        Assert.AreEqual(AdminOperationStatus.Failed, result.Status);
        StringAssert.Contains(result.ErrorMessage, "unavailable");
    }

    [TestMethod]
    public async Task BackupCreate_WithoutJobRunner_Fails()
    {
        using var harness = Harness.Create(_templateRoot);

        var result = await CoreAdminExtendedOperations.ExecuteAsync(
            harness.Provider,
            AdminCaller,
            new AdminOperationRequest { Operation = AdminOperationNames.BackupCreate },
            CancellationToken.None);

        Assert.AreEqual(AdminOperationStatus.Failed, result.Status);
        StringAssert.Contains(result.ErrorMessage, "runner");
    }

    // ── harness ─────────────────────────────────────────────

    private sealed class Harness : IDisposable
    {
        private readonly ServiceProvider _rootProvider;

        private Harness(ServiceProvider rootProvider, Mock<IModuleDataStoreProvisioningService> provisioning,
            Mock<IBackupService> backup)
        {
            _rootProvider = rootProvider;
            Provisioning = provisioning;
            Backup = backup;
        }

        public Mock<IModuleDataStoreProvisioningService> Provisioning { get; }

        public Mock<IBackupService> Backup { get; }

        public IServiceProvider Provider => _rootProvider;

        public static Harness Create(string templateRoot, bool includeBackupService = true)
        {
            var services = new ServiceCollection();

            services.AddSingleton<DotNetCloud.Core.Data.Naming.ITableNamingStrategy>(
                new DotNetCloud.Core.Data.Naming.PostgreSqlNamingStrategy());
            var coreDatabase = Guid.CreateVersion7().ToString();
            var filesDatabase = Guid.CreateVersion7().ToString();
            services.AddDbContext<CoreDbContext>(options =>
                options.UseInMemoryDatabase(coreDatabase));
            services.AddDbContext<FilesDbContext>(options =>
                options.UseInMemoryDatabase(filesDatabase));

            var provisioning = new Mock<IModuleDataStoreProvisioningService>();
            services.AddSingleton(provisioning.Object);

            var settings = new Mock<IDefaultUserContentSettingsProvider>();
            var options = new DefaultUserContentOptions
            {
                Enabled = true,
                RootPath = templateRoot
            };
            settings.SetupGet(s => s.Current).Returns(options);
            settings
                .Setup(s => s.GetAsync(It.IsAny<CancellationToken>()))
                .ReturnsAsync(options);
            services.AddSingleton(settings.Object);
            services.AddSingleton(sp => new DefaultUserContentStore(
                NullLogger<DefaultUserContentStore>.Instance,
                sp.GetRequiredService<IDefaultUserContentSettingsProvider>()));

            var backup = new Mock<IBackupService>();
            if (includeBackupService)
            {
                services.AddSingleton(backup.Object);
            }

            var settingsService = new Mock<IAdminSettingsService>();
            settingsService
                .Setup(s => s.ListSettingsAsync(It.IsAny<string?>()))
                .ReturnsAsync(Array.Empty<SystemSettingDto>());
            services.AddSingleton(settingsService.Object);

            return new Harness(
                services.BuildServiceProvider(),
                provisioning,
                backup);
        }

        public async Task SeedDataStoreAsync(ModuleDataStore store)
        {
            using var scope = _rootProvider.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<CoreDbContext>();
            db.ModuleDataStores.Add(store);
            await db.SaveChangesAsync();
        }

        public async Task SeedProvisioningAsync(UserContentProvisioning row)
        {
            using var scope = _rootProvider.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<FilesDbContext>();
            db.UserContentProvisioning.Add(row);
            await db.SaveChangesAsync();
        }

        public void Dispose() => _rootProvider.Dispose();
    }
}
