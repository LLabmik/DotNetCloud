using DotNetCloud.Core.Auth.Services;
using DotNetCloud.Core.Auth.Tests.Helpers;
using DotNetCloud.Core.Constants;
using DotNetCloud.Core.Data.Context;
using DotNetCloud.Core.Data.Entities.Settings;
using DotNetCloud.Core.Data.Naming;
using DotNetCloud.Core.DTOs;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Moq;

namespace DotNetCloud.Core.Auth.Tests.Services;

/// <summary>
/// Tests for <see cref="AdminSettingsService"/>.
/// </summary>
[TestClass]
public class AdminSettingsServiceTests
{
    private string _databaseName = null!;
    private CoreDbContext _dbContext = null!;
    private InMemoryCoreDbContextFactory _factory = null!;
    private Mock<ILogger<AdminSettingsService>> _loggerMock = null!;
    private AdminSettingsService _service = null!;

    [TestInitialize]
    public void Setup()
    {
        _databaseName = $"SettingsTests_{Guid.CreateVersion7()}";
        _dbContext = CreateDbContext();

        _loggerMock = new Mock<ILogger<AdminSettingsService>>();

        _factory = new InMemoryCoreDbContextFactory(_databaseName);
        _service = new AdminSettingsService(_factory, _loggerMock.Object);
    }

    [TestCleanup]
    public void Cleanup()
    {
        _dbContext.Dispose();
    }

    [TestMethod]
    public async Task ListSettingsAsync_TwoCalls_EachUseTheirOwnContext()
    {
        // The admin settings page and the layout interleave on this scoped instance, so no context
        // may be shared between operations.
        var first = await _service.ListSettingsAsync();
        var second = await _service.ListSettingsAsync();

        Assert.AreEqual(0, first.Count);
        Assert.AreEqual(0, second.Count);
        Assert.AreEqual(2, _factory.CreatedContexts.Count);
        Assert.AreEqual(2, _factory.CreatedContexts.Distinct().Count());
        Assert.ThrowsExactly<ObjectDisposedException>(() => _factory.CreatedContexts[0].SystemSettings.ToList());
    }

    // ---------------------------------------------------------------------------
    // ListSettingsAsync
    // ---------------------------------------------------------------------------

    [TestMethod]
    public async Task WhenNoSettingsExistThenListSettingsReturnsEmptyList()
    {
        // Act
        var result = await _service.ListSettingsAsync();

        // Assert
        Assert.AreEqual(0, result.Count);
    }

    [TestMethod]
    public async Task WhenSettingsExistThenListSettingsReturnsAll()
    {
        // Arrange
        _dbContext.SystemSettings.AddRange(
            new SystemSetting { Module = "core", Key = "MaxUpload", Value = "5GB" },
            new SystemSetting { Module = "files", Key = "QuotaDefault", Value = "10GB" });
        await _dbContext.SaveChangesAsync();

        // Act
        var result = await _service.ListSettingsAsync();

        // Assert
        Assert.AreEqual(2, result.Count);
    }

    [TestMethod]
    public async Task WhenModuleFilterProvidedThenListSettingsFiltersCorrectly()
    {
        // Arrange
        _dbContext.SystemSettings.AddRange(
            new SystemSetting { Module = "core", Key = "Setting1", Value = "A" },
            new SystemSetting { Module = "core", Key = "Setting2", Value = "B" },
            new SystemSetting { Module = "files", Key = "Setting3", Value = "C" });
        await _dbContext.SaveChangesAsync();

        // Act
        var result = await _service.ListSettingsAsync("core");

        // Assert
        Assert.AreEqual(2, result.Count);
        Assert.IsTrue(result.All(s => s.Module == "core"));
    }

    // ---------------------------------------------------------------------------
    // GetSettingAsync
    // ---------------------------------------------------------------------------

    [TestMethod]
    public async Task WhenSettingExistsThenGetSettingReturnsDto()
    {
        // Arrange
        _dbContext.SystemSettings.Add(
            new SystemSetting { Module = "core", Key = "MaxUpload", Value = "5GB", Description = "Max upload" });
        await _dbContext.SaveChangesAsync();

        // Act
        var result = await _service.GetSettingAsync("core", "MaxUpload");

        // Assert
        Assert.IsNotNull(result);
        Assert.AreEqual("core", result.Module);
        Assert.AreEqual("MaxUpload", result.Key);
        Assert.AreEqual("5GB", result.Value);
        Assert.AreEqual("Max upload", result.Description);
    }

    [TestMethod]
    public async Task WhenSettingDoesNotExistThenGetSettingReturnsNull()
    {
        // Act
        var result = await _service.GetSettingAsync("core", "Nonexistent");

        // Assert
        Assert.IsNull(result);
    }

    // ---------------------------------------------------------------------------
    // UpsertSettingAsync
    // ---------------------------------------------------------------------------

    [TestMethod]
    public async Task WhenSettingDoesNotExistThenUpsertCreatesNewSetting()
    {
        // Arrange
        var dto = new UpsertSystemSettingDto { Value = "100MB", Description = "Upload limit" };

        // Act
        var result = await _service.UpsertSettingAsync("core", "UploadLimit", dto);

        // Assert
        Assert.AreEqual("core", result.Module);
        Assert.AreEqual("UploadLimit", result.Key);
        Assert.AreEqual("100MB", result.Value);

        var dbSetting = await _dbContext.SystemSettings.FirstOrDefaultAsync(
            s => s.Module == "core" && s.Key == "UploadLimit");
        Assert.IsNotNull(dbSetting);
    }

    [TestMethod]
    public async Task WhenSettingExistsThenUpsertUpdatesExistingSetting()
    {
        // Arrange
        _dbContext.SystemSettings.Add(
            new SystemSetting { Module = "core", Key = "Timeout", Value = "30", Description = "Old desc" });
        await _dbContext.SaveChangesAsync();

        var dto = new UpsertSystemSettingDto { Value = "60", Description = "New timeout" };

        // Act
        var result = await _service.UpsertSettingAsync("core", "Timeout", dto);

        // Assert
        Assert.AreEqual("60", result.Value);
        Assert.AreEqual("New timeout", result.Description);

        await using var verifyContext = CreateDbContext();
        var dbSetting = await verifyContext.SystemSettings
            .FirstOrDefaultAsync(s => s.Module == "core" && s.Key == "Timeout");

        Assert.IsNotNull(dbSetting);
        Assert.AreEqual("60", dbSetting.Value);
        Assert.AreEqual("New timeout", dbSetting.Description);

        var count = await verifyContext.SystemSettings
            .CountAsync(s => s.Module == "core" && s.Key == "Timeout");
        Assert.AreEqual(1, count);
    }

    // ---------------------------------------------------------------------------
    // DeleteSettingAsync
    // ---------------------------------------------------------------------------

    [TestMethod]
    public async Task WhenSettingExistsThenDeleteSettingReturnsTrue()
    {
        // Arrange
        _dbContext.SystemSettings.Add(
            new SystemSetting { Module = "core", Key = "ToDelete", Value = "val" });
        await _dbContext.SaveChangesAsync();

        // Act
        var result = await _service.DeleteSettingAsync("core", "ToDelete");

        // Assert
        Assert.IsTrue(result);

        var exists = await _dbContext.SystemSettings
            .AnyAsync(s => s.Module == "core" && s.Key == "ToDelete");
        Assert.IsFalse(exists);
    }

    [TestMethod]
    public async Task WhenSettingDoesNotExistThenDeleteSettingReturnsFalse()
    {
        // Act
        var result = await _service.DeleteSettingAsync("core", "Nonexistent");

        // Assert
        Assert.IsFalse(result);
    }

    [TestMethod]
    public async Task UpsertSettingAsync_FixedModuleStoreIndexUrl_ThrowsInvalidOperationException()
    {
        var dto = new UpsertSystemSettingDto
        {
            Value = "https://evil.test/index/v1/index.json",
            Description = "Attempted override",
        };

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _service.UpsertSettingAsync(
            SystemSettingKeys.CoreModule,
            SystemSettingKeys.ModuleStoreIndexUrl,
            dto));
    }

    [TestMethod]
    public async Task DeleteSettingAsync_FixedModuleStoreIndexUrl_ThrowsInvalidOperationException()
    {
        _dbContext.SystemSettings.Add(new SystemSetting
        {
            Module = SystemSettingKeys.CoreModule,
            Key = SystemSettingKeys.ModuleStoreIndexUrl,
            Value = SystemSettingKeys.ModuleStoreIndexUrlDefault,
            Description = SystemSettingKeys.ModuleStoreIndexUrlDescription,
        });
        await _dbContext.SaveChangesAsync();

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _service.DeleteSettingAsync(
            SystemSettingKeys.CoreModule,
            SystemSettingKeys.ModuleStoreIndexUrl));

        var exists = await _dbContext.SystemSettings.AnyAsync(
            s => s.Module == SystemSettingKeys.CoreModule && s.Key == SystemSettingKeys.ModuleStoreIndexUrl);
        Assert.IsTrue(exists, "The fixed module store setting row must not be deleted.");
    }

    [TestMethod]
    public async Task ListSettingsAsync_AdminEmailPasswordRow_IsOmitted()
    {
        _dbContext.SystemSettings.AddRange(
            new SystemSetting
            {
                Module = SystemSettingKeys.CoreModule,
                Key = SystemSettingKeys.AdminEmailPassword,
                Value = "ciphertext",
                Description = "secret",
            },
            new SystemSetting
            {
                Module = SystemSettingKeys.CoreModule,
                Key = SystemSettingKeys.AdminEmailHost,
                Value = "smtp.example.com",
                Description = "host",
            });
        await _dbContext.SaveChangesAsync();

        var result = await _service.ListSettingsAsync(SystemSettingKeys.CoreModule);

        Assert.AreEqual(1, result.Count);
        Assert.AreEqual(SystemSettingKeys.AdminEmailHost, result[0].Key);
        Assert.IsFalse(result.Any(s => s.Key == SystemSettingKeys.AdminEmailPassword));
    }

    [TestMethod]
    public async Task GetSettingAsync_AdminEmailPassword_ReturnsNull()
    {
        _dbContext.SystemSettings.Add(new SystemSetting
        {
            Module = SystemSettingKeys.CoreModule,
            Key = SystemSettingKeys.AdminEmailPassword,
            Value = "ciphertext",
            Description = "secret",
        });
        await _dbContext.SaveChangesAsync();

        var result = await _service.GetSettingAsync(
            SystemSettingKeys.CoreModule, SystemSettingKeys.AdminEmailPassword);

        Assert.IsNull(result);
    }

    [TestMethod]
    public async Task UpsertSettingAsync_AdminEmailPassword_ThrowsInvalidOperationException()
    {
        var dto = new UpsertSystemSettingDto { Value = "plaintext", IsSensitive = true };

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _service.UpsertSettingAsync(
            SystemSettingKeys.CoreModule,
            SystemSettingKeys.AdminEmailPassword,
            dto));
    }

    [TestMethod]
    public async Task DeleteSettingAsync_AdminEmailPassword_ThrowsInvalidOperationException()
    {
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => _service.DeleteSettingAsync(
            SystemSettingKeys.CoreModule,
            SystemSettingKeys.AdminEmailPassword));
    }

    [TestMethod]
    public void SystemSettingKeys_AdminEmailPassword_IsFixedAndSecret()
    {
        Assert.IsTrue(SystemSettingKeys.IsFixedSetting(
            SystemSettingKeys.CoreModule, SystemSettingKeys.AdminEmailPassword));
        Assert.IsTrue(SystemSettingKeys.IsSecretSetting(
            SystemSettingKeys.CoreModule, SystemSettingKeys.AdminEmailPassword));
        Assert.IsFalse(SystemSettingKeys.IsSecretSetting(
            SystemSettingKeys.CoreModule, SystemSettingKeys.AdminEmailHost));
        Assert.IsFalse(SystemSettingKeys.IsFixedSetting(
            SystemSettingKeys.CoreModule, SystemSettingKeys.AdminEmailHost));
    }

    [TestMethod]
    public async Task UpsertSettingAsync_CrlfInRouteValues_SanitizesLogEntry()
    {
        // module/key come from the request route (user controlled); a CRLF must not be able to
        // forge a new log line — guards CodeQL cs/log-forging against regressions.
        var logger = new CapturingLogger<AdminSettingsService>();
        var service = new AdminSettingsService(_factory, logger);
        var dto = new UpsertSystemSettingDto { Value = "v", Description = "d" };

        await service.UpsertSettingAsync("core\r\nFAKE", "key\nFAKE", dto);

        Assert.IsTrue(logger.Messages.Count > 0, "Expected at least one log entry.");
        Assert.IsFalse(
            logger.Messages.Any(m => m.Contains('\n') || m.Contains('\r')),
            "Log entries must not contain raw CR/LF from user input.");
    }

    private sealed class CapturingLogger<T> : ILogger<T>
    {
        public List<string> Messages { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
            => Messages.Add(formatter(state, exception));
    }

    private CoreDbContext CreateDbContext()
    {
        var options = new DbContextOptionsBuilder<CoreDbContext>()
            .UseInMemoryDatabase(_databaseName)
            .UseQueryTrackingBehavior(QueryTrackingBehavior.NoTracking)
            .Options;

        return new CoreDbContext(options, new PostgreSqlNamingStrategy());
    }
}
