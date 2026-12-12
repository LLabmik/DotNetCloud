using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using DotNetCloud.Core.Data.Context;
using DotNetCloud.Core.Data.Entities.Modules;
using DotNetCloud.Core.Data.Naming;
using DotNetCloud.Core.DTOs;
using DotNetCloud.Core.Modules;
using DotNetCloud.Core.Modules.Store;
using DotNetCloud.Core.Modules.Supervisor;
using DotNetCloud.Core.Server.Services;
using DotNetCloud.ModulePackaging;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;

namespace DotNetCloud.Core.Server.Tests.Services;

/// <summary>
/// A restored backup is an unverified install path (S-15): store-tier modules are held back and only
/// promoted to <c>RestartPending</c> when their receipt and retained package still verify.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class BackupRestoreVerificationTests
{
    private const string ModuleId = "org.example.receipts";
    private const string Version = "1.0.0";
    private const string KeyId = "test-store-key";
    private static readonly string Sha256 = new('a', 64);

    private string _root = null!;

    [TestInitialize]
    public void Setup()
    {
        _root = Path.Combine(Path.GetTempPath(), "dnc-restore-verify-" + Guid.CreateVersion7().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    [TestCleanup]
    public void Cleanup()
    {
        if (Directory.Exists(_root))
        {
            try
            {
                Directory.Delete(_root, recursive: true);
            }
            catch (IOException)
            {
                // Best effort.
            }
        }
    }

    [TestMethod]
    public async Task VerifiedRestoredModule_IsPromotedToRestartPending()
    {
        var dataDirectory = Path.Combine(_root, "live-data");
        var backup = CreateBackup(dataDirectory);
        var provider = CreateProvider(dataDirectory, trusted: true);

        var result = await CreateBackupService(provider, dataDirectory).RestoreBackupAsync(
            backup,
            new RestoreOptions { DataDirectory = dataDirectory, RestoreDatabase = true });

        Assert.IsTrue(result.Success, result.ErrorMessage);

        using var scope = provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CoreDbContext>();
        var row = await db.InstalledModules.SingleAsync(module => module.ModuleId == ModuleId);

        Assert.AreEqual(ModuleInstallStatus.RestartPending, row.Status);
    }

    [TestMethod]
    public async Task UnverifiableRestoredModule_StaysStopped()
    {
        var dataDirectory = Path.Combine(_root, "live-data");
        var backup = CreateBackup(dataDirectory);
        var provider = CreateProvider(dataDirectory, trusted: false);

        await CreateBackupService(provider, dataDirectory).RestoreBackupAsync(
            backup,
            new RestoreOptions { DataDirectory = dataDirectory, RestoreDatabase = true });

        using var scope = provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CoreDbContext>();
        var row = await db.InstalledModules.SingleAsync(module => module.ModuleId == ModuleId);

        Assert.AreEqual(ModuleInstallStatus.Disabled, row.Status);
        Assert.AreEqual(ModuleSandboxStatus.Error, row.SandboxStatus);
    }

    [TestMethod]
    public async Task RestoreBackupAsync_ChecksumMismatch_RefusesToRestore()
    {
        var dataDirectory = Path.Combine(_root, "live-data");
        var backup = CreateBackup(dataDirectory);

        // A truncated or tampered archive must never be extracted over the live tree.
        await File.WriteAllTextAsync(
            backup + ".sha256",
            $"{new string('b', 64)}  {Path.GetFileName(backup)}{Environment.NewLine}");

        var provider = CreateProvider(dataDirectory, trusted: true);

        var result = await CreateBackupService(provider, dataDirectory).RestoreBackupAsync(
            backup,
            new RestoreOptions { DataDirectory = dataDirectory, RestoreDatabase = true });

        Assert.IsFalse(result.Success);
        StringAssert.Contains(result.ErrorMessage ?? string.Empty, "checksum");
    }

    [TestMethod]
    public async Task RestoreBackupAsync_MissingChecksumSidecar_RefusesToRestore()
    {
        var dataDirectory = Path.Combine(_root, "live-data");
        var backup = CreateBackup(dataDirectory);
        File.Delete(backup + ".sha256");

        var provider = CreateProvider(dataDirectory, trusted: true);

        var result = await CreateBackupService(provider, dataDirectory).RestoreBackupAsync(
            backup,
            new RestoreOptions { DataDirectory = dataDirectory, RestoreDatabase = true });

        Assert.IsFalse(result.Success);
        StringAssert.Contains(result.ErrorMessage ?? string.Empty, "checksum");
    }

    private BackupService CreateBackupService(ServiceProvider provider, string dataDirectory)
    {
        var tool = new Mock<IDatabaseBackupTool>();
        tool.Setup(candidate => candidate.RestoreDumpAsync(
                It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        return new BackupService(
            NullLogger<BackupService>.Instance,
            new ConfigurationBuilder().Build(),
            tool.Object,
            provider.GetRequiredService<IServiceScopeFactory>(),
            Options.Create(new ProcessSupervisorOptions { ModulesDirectory = Path.Combine(dataDirectory, "modules") }));
    }

    private ServiceProvider CreateProvider(string dataDirectory, bool trusted)
    {
        var installer = new Mock<IModulePackageInstaller>();
        installer
            .Setup(candidate => candidate.InspectAsync(
                It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ModulePackageReviewDto
            {
                IsValid = trusted,
                IsSignedByTrustedKey = trusted,
                KeyId = KeyId,
                Sha256 = Sha256,
                ModuleId = ModuleId,
                Version = Version,
            });

        var databaseName = "restore-verify-" + Guid.NewGuid().ToString("N");
        var databaseRoot = new Microsoft.EntityFrameworkCore.Storage.InMemoryDatabaseRoot();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<CoreDbContext>(options =>
            options.UseInMemoryDatabase(databaseName, databaseRoot));
        services.AddSingleton(installer.Object);
        services.AddSingleton<ITableNamingStrategy>(new PostgreSqlNamingStrategy());
        services.AddOptions();

        var provider = services.BuildServiceProvider();

        using (var scope = provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CoreDbContext>();
            db.InstalledModules.Add(new InstalledModule
            {
                ModuleId = ModuleId,
                Version = Version,
                TrustTier = ModuleTrustTier.Store,
                SignedByKeyId = KeyId,
                Status = ModuleInstallStatus.Enabled,
                SandboxStatus = ModuleSandboxStatus.Active,
                InstalledAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow,
            });
            db.SaveChanges();
        }

        return provider;
    }

    /// <summary>
    /// Builds a backup archive with the restored module tree, its receipt and the retained package.
    /// </summary>
    private string CreateBackup(string dataDirectory)
    {
        var staging = Path.Combine(_root, "backup-" + Guid.CreateVersion7().ToString("N"));
        var moduleDirectory = Path.Combine(staging, "data", "modules", ModuleId);
        var packageDirectory = Path.Combine(staging, "data", "modules", ".packages", ModuleId, Version);
        Directory.CreateDirectory(moduleDirectory);
        Directory.CreateDirectory(packageDirectory);

        File.WriteAllText(
            Path.Combine(moduleDirectory, ModulePackageInstaller.ReceiptFileName),
            $$"""
            {"moduleId":"{{ModuleId}}","version":"{{Version}}","packageFile":"{{ModuleId}}-{{Version}}.dncpkg","sha256":"{{Sha256}}","keyId":"{{KeyId}}","unverified":false,"entryPoint":"{{ModuleId}}.dll","installedAtUtc":"{{DateTime.UtcNow:O}}"}
            """);

        var packagePath = Path.Combine(packageDirectory, $"{ModuleId}-{Version}.dncpkg");
        File.WriteAllBytes(packagePath, Encoding.UTF8.GetBytes("package bytes"));
        File.WriteAllText(ModulePackageFormat.GetSignaturePath(packagePath), "{}");
        File.WriteAllText(Path.Combine(staging, "database.sql"), "-- dump");

        var archive = Path.Combine(_root, "backup-" + Guid.CreateVersion7().ToString("N") + ".zip");
        ZipFile.CreateFromDirectory(staging, archive);

        // Production archives always carry a .sha256 sidecar; restore now refuses an archive
        // without one, so the fixture must look like a real backup.
        var checksum = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(archive)));
        File.WriteAllText(
            archive + ".sha256",
            $"{checksum}  {Path.GetFileName(archive)}{Environment.NewLine}");

        return archive;
    }
}
