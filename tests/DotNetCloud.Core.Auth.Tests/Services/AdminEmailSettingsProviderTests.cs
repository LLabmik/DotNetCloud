using System.Security.Cryptography;
using DotNetCloud.Core.Auth.Configuration;
using DotNetCloud.Core.Auth.Services;
using DotNetCloud.Core.Auth.Tests.Helpers;
using DotNetCloud.Core.Constants;
using DotNetCloud.Core.Data.Context;
using DotNetCloud.Core.Data.Entities.Settings;
using DotNetCloud.Core.Data.Naming;
using DotNetCloud.Core.DTOs;
using DotNetCloud.Core.Modules;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace DotNetCloud.Core.Auth.Tests.Services;

/// <summary>
/// Tests for <see cref="AdminEmailSettingsProvider"/>.
/// </summary>
[TestClass]
public class AdminEmailSettingsProviderTests
{
    private string _databaseName = null!;
    private FlakyDbContextFactory _factory = null!;
    private TestCipher _cipher = null!;
    private MemoryCache _cache = null!;
    private AdminEmailSettingsProvider _provider = null!;

    [TestInitialize]
    public void Setup()
    {
        _databaseName = $"AdminEmailSettingsTests_{Guid.CreateVersion7()}";
        _factory = new FlakyDbContextFactory(_databaseName);
        _cipher = new TestCipher();
        _cache = new MemoryCache(new MemoryCacheOptions());
        _provider = CreateProvider();
    }

    private AdminEmailSettingsProvider CreateProvider(string configBaseUrl = "https://config.example.com") =>
        new(
            _factory,
            _cipher,
            Options.Create(new SmtpOptions { BaseUrl = configBaseUrl }),
            _cache,
            TimeProvider.System,
            NullLogger<AdminEmailSettingsProvider>.Instance);

    private void Seed(params (string Key, string Value)[] rows)
    {
        using var db = _factory.CreateDbContext();
        foreach (var (key, value) in rows)
        {
            db.SystemSettings.Add(new SystemSetting
            {
                Module = SystemSettingKeys.CoreModule,
                Key = key,
                Value = value,
                Description = "test",
            });
        }

        db.SaveChanges();
    }

    [TestMethod]
    public async Task GetSettingsAsync_NoRows_ReturnsDefaults()
    {
        var settings = await _provider.GetSettingsAsync();

        Assert.IsFalse(settings.Enabled);
        Assert.AreEqual(587, settings.Port);
        Assert.AreEqual("StartTls", settings.Security);
        Assert.AreEqual("DotNetCloud", settings.FromName);
        Assert.IsTrue(settings.NotifySecurity);
        Assert.IsTrue(settings.NotifyUsers);
        Assert.IsTrue(settings.NotifyModules);
        Assert.IsTrue(settings.NotifySystem);
        Assert.IsFalse(settings.IsConfigured);
        Assert.IsFalse(settings.HasPassword);
    }

    [TestMethod]
    public async Task GetSettingsAsync_WithStoredRows_ComputesConfiguredAndDecryptsPassword()
    {
        Seed(
            (SystemSettingKeys.AdminEmailEnabled, "true"),
            (SystemSettingKeys.AdminEmailHost, "smtp.example.com"),
            (SystemSettingKeys.AdminEmailPort, "465"),
            (SystemSettingKeys.AdminEmailSecurity, "SslOnConnect"),
            (SystemSettingKeys.AdminEmailUsername, "mailer"),
            (SystemSettingKeys.AdminEmailPassword, _cipher.Protect(SystemSettingKeys.CoreModule, "s3cret")),
            (SystemSettingKeys.AdminEmailFromAddress, "cloud@example.com"),
            (SystemSettingKeys.AdminEmailExtraRecipients, "help@example.com, oncall@example.com"));

        var settings = await _provider.GetSettingsAsync();
        var runtime = await _provider.GetRuntimeAsync();

        Assert.IsTrue(settings.Enabled);
        Assert.AreEqual("smtp.example.com", settings.Host);
        Assert.AreEqual(465, settings.Port);
        Assert.AreEqual("SslOnConnect", settings.Security);
        Assert.AreEqual("mailer", settings.Username);
        Assert.IsTrue(settings.HasPassword);
        Assert.IsTrue(settings.IsConfigured);
        Assert.AreEqual("help@example.com, oncall@example.com", settings.ExtraRecipients);
        Assert.AreEqual("s3cret", runtime.Password);
    }

    [TestMethod]
    public async Task GetSettingsAsync_UsernameWithoutPassword_IsNotConfigured()
    {
        Seed(
            (SystemSettingKeys.AdminEmailHost, "smtp.example.com"),
            (SystemSettingKeys.AdminEmailUsername, "mailer"),
            (SystemSettingKeys.AdminEmailFromAddress, "cloud@example.com"));

        var settings = await _provider.GetSettingsAsync();

        Assert.IsFalse(settings.IsConfigured);
    }

    [TestMethod]
    public async Task GetRuntimeAsync_WhenCipherFails_TreatsPasswordAsUnset()
    {
        Seed(
            (SystemSettingKeys.AdminEmailHost, "smtp.example.com"),
            (SystemSettingKeys.AdminEmailUsername, "mailer"),
            (SystemSettingKeys.AdminEmailPassword, "enc:dotnetcloud.core:s3cret"),
            (SystemSettingKeys.AdminEmailFromAddress, "cloud@example.com"));
        _cipher.FailDecrypt = true;

        var settings = await _provider.GetSettingsAsync();

        Assert.IsFalse(settings.HasPassword);
        Assert.IsFalse(settings.IsConfigured);
    }

    [TestMethod]
    public async Task GetRuntimeAsync_CalledTwiceWithinCacheWindow_ReadsDatabaseOnce()
    {
        Seed((SystemSettingKeys.AdminEmailHost, "smtp.example.com"));

        _factory.ReadCount = 0;
        await _provider.GetRuntimeAsync();
        await _provider.GetRuntimeAsync();

        Assert.AreEqual(1, _factory.ReadCount);
    }

    [TestMethod]
    public async Task Invalidate_ForcesDatabaseReload()
    {
        Seed((SystemSettingKeys.AdminEmailHost, "smtp.example.com"));

        _factory.ReadCount = 0;
        await _provider.GetRuntimeAsync();
        _provider.Invalidate();
        await _provider.GetRuntimeAsync();

        Assert.AreEqual(2, _factory.ReadCount);
    }

    [TestMethod]
    public async Task GetRuntimeAsync_WhenDatabaseReadThrows_ReturnsLastGoodSnapshot()
    {
        Seed(
            (SystemSettingKeys.AdminEmailEnabled, "true"),
            (SystemSettingKeys.AdminEmailHost, "smtp.example.com"),
            (SystemSettingKeys.AdminEmailFromAddress, "cloud@example.com"));

        var first = await _provider.GetRuntimeAsync();
        Assert.IsTrue(first.IsConfigured);

        _provider.Invalidate();
        _factory.Throw = true;

        var second = await _provider.GetRuntimeAsync();

        Assert.IsTrue(second.IsConfigured);
        Assert.AreEqual("smtp.example.com", second.Host);
        Assert.IsTrue(second.Enabled);
    }

    [TestMethod]
    public async Task GetRuntimeAsync_WhenDatabaseReadThrowsWithoutSnapshot_ReturnsDisabledDefaults()
    {
        _factory.Throw = true;

        var runtime = await _provider.GetRuntimeAsync();

        Assert.IsFalse(runtime.Enabled);
        Assert.IsFalse(runtime.IsConfigured);
    }

    [TestMethod]
    public async Task SaveAsync_EncryptsPasswordAndReportsChangedKeys()
    {
        var changed = await _provider.SaveAsync(new AdminEmailSettingsUpdateDto
        {
            Enabled = true,
            Host = "smtp.example.com",
            Port = 587,
            Security = "StartTls",
            Username = "mailer",
            Password = "s3cret",
            FromAddress = "cloud@example.com",
            FromName = "DotNetCloud",
            NotifySecurity = true,
            NotifyUsers = true,
            NotifyModules = true,
            NotifySystem = true,
        });

        CollectionAssert.Contains(changed.ToList(), SystemSettingKeys.AdminEmailPassword);
        CollectionAssert.Contains(changed.ToList(), SystemSettingKeys.AdminEmailHost);

        using var db = _factory.CreateDbContext();
        var stored = db.SystemSettings.Single(s => s.Key == SystemSettingKeys.AdminEmailPassword);
        Assert.AreEqual(_cipher.Protect(SystemSettingKeys.CoreModule, "s3cret"), stored.Value);
        Assert.AreNotEqual("s3cret", stored.Value);

        var settings = await _provider.GetSettingsAsync();
        Assert.IsTrue(settings.HasPassword);
        Assert.AreEqual("s3cret", (await _provider.GetRuntimeAsync()).Password);
    }

    [TestMethod]
    public async Task SaveAsync_BlankPassword_KeepsStoredPassword()
    {
        var update = new AdminEmailSettingsUpdateDto
        {
            Host = "smtp.example.com",
            Username = "mailer",
            Password = "first",
            FromAddress = "cloud@example.com",
        };
        await _provider.SaveAsync(update);

        update.Password = null;
        await _provider.SaveAsync(update);

        Assert.AreEqual("first", (await _provider.GetRuntimeAsync()).Password);
    }

    [TestMethod]
    public async Task GetRuntimeAsync_NoneSecurityWithUsername_FailsClosedToStartTls()
    {
        // The generic settings API can write raw AdminEmail:* rows; stored credentials must
        // never be used over an unencrypted connection.
        Seed(
            (SystemSettingKeys.AdminEmailHost, "smtp.example.com"),
            (SystemSettingKeys.AdminEmailSecurity, "None"),
            (SystemSettingKeys.AdminEmailUsername, "mailer"),
            (SystemSettingKeys.AdminEmailPassword, _cipher.Protect(SystemSettingKeys.CoreModule, "s3cret")),
            (SystemSettingKeys.AdminEmailFromAddress, "cloud@example.com"));

        var runtime = await _provider.GetRuntimeAsync();

        Assert.IsTrue(runtime.IsConfigured);
        Assert.AreEqual("StartTls", runtime.Security);
    }

    [TestMethod]
    public async Task GetRuntimeAsync_InvalidStoredFromAddressAndExtraRecipients_FailsClosed()
    {
        Seed(
            (SystemSettingKeys.AdminEmailHost, "smtp.example.com"),
            (SystemSettingKeys.AdminEmailFromAddress, "not-an-address"),
            (SystemSettingKeys.AdminEmailExtraRecipients, "help@example.com, not-an-address"));

        var runtime = await _provider.GetRuntimeAsync();

        Assert.IsFalse(runtime.IsConfigured, "an invalid From address must not be used for sending");
        CollectionAssert.AreEqual(new[] { "help@example.com" }, runtime.ExtraRecipients.ToList());
    }

    [TestMethod]
    public async Task SaveAsync_ClearPasswordWithNewPassword_StoresTheNewPassword()
    {
        await _provider.SaveAsync(new AdminEmailSettingsUpdateDto
        {
            Host = "smtp.example.com",
            Username = "mailer",
            Password = "first",
            FromAddress = "cloud@example.com",
        });

        await _provider.SaveAsync(new AdminEmailSettingsUpdateDto
        {
            Host = "smtp.example.com",
            Username = "mailer",
            Password = "second",
            ClearPassword = true,
            FromAddress = "cloud@example.com",
        });

        Assert.IsTrue((await _provider.GetSettingsAsync()).HasPassword);
        Assert.AreEqual("second", (await _provider.GetRuntimeAsync()).Password);
    }

    [TestMethod]
    public async Task SaveAsync_ClearPassword_RemovesStoredPassword()
    {
        var update = new AdminEmailSettingsUpdateDto
        {
            Host = "smtp.example.com",
            Username = "mailer",
            Password = "first",
            FromAddress = "cloud@example.com",
        };
        await _provider.SaveAsync(update);

        // The UI sends a blank password when "Clear stored password" is ticked.
        update.Password = null;
        update.ClearPassword = true;
        var changed = await _provider.SaveAsync(update);

        CollectionAssert.Contains(changed.ToList(), SystemSettingKeys.AdminEmailPassword);
        Assert.IsFalse((await _provider.GetSettingsAsync()).HasPassword);
    }

    [TestMethod]
    public async Task SaveAsync_PersistsDailyRelayLimit_AndGetSettingsReturnsIt()
    {
        var defaults = await _provider.GetSettingsAsync();
        Assert.AreEqual(500, defaults.DailyRelayLimit);

        await _provider.SaveAsync(new AdminEmailSettingsUpdateDto
        {
            Host = "smtp.example.com",
            FromAddress = "cloud@example.com",
            DailyRelayLimit = 250,
        });

        Assert.AreEqual(250, (await _provider.GetSettingsAsync()).DailyRelayLimit);
        Assert.AreEqual(250, (await _provider.GetRuntimeAsync()).DailyRelayLimit);
    }

    [TestMethod]
    public async Task SaveAsync_InvalidSettings_ThrowsArgumentException()
    {
        await Assert.ThrowsExactlyAsync<ArgumentException>(() => _provider.SaveAsync(
            new AdminEmailSettingsUpdateDto
            {
                Enabled = true,
                Host = "smtp.example.com",
                Port = 25,
                Security = "None",
                Username = "mailer",
                FromAddress = "cloud@example.com",
            }));
    }

    [TestMethod]
    public async Task GetEffectiveBaseUrlAsync_StoredValueWins_OtherwiseSmtpOptionsFallback()
    {
        Assert.AreEqual("https://config.example.com", await _provider.GetEffectiveBaseUrlAsync());

        _provider.Invalidate();
        await _provider.SaveAsync(new AdminEmailSettingsUpdateDto
        {
            Host = "smtp.example.com",
            FromAddress = "cloud@example.com",
            BaseUrl = "https://cloud.example.com",
        });

        Assert.AreEqual("https://cloud.example.com", await _provider.GetEffectiveBaseUrlAsync());
    }

    [TestMethod]
    public async Task RecordSendError_IsExposedOnSettingsAndLastKnownStyleSnapshot()
    {
        Seed((SystemSettingKeys.AdminEmailHost, "smtp.example.com"));
        await _provider.GetRuntimeAsync();

        _provider.RecordSendError("system.backup_failed", "SmtpCommandException");

        var settings = await _provider.GetSettingsAsync();
        Assert.IsNotNull(settings.LastSendError);
        Assert.AreEqual("system.backup_failed", settings.LastSendError!.EventKey);
        Assert.AreEqual("SmtpCommandException", settings.LastSendError.ErrorType);
        Assert.IsNotNull(_provider.LastKnown);
    }

    [TestMethod]
    public async Task RecordTestResult_IsExposedOnSettings()
    {
        var result = new AdminEmailTestResultDto
        {
            AttemptedAtUtc = DateTime.UtcNow,
            Success = true,
            Message = "ok",
        };

        _provider.RecordTestResult(result);

        var settings = await _provider.GetSettingsAsync();
        Assert.IsNotNull(settings.LastTest);
        Assert.IsTrue(settings.LastTest!.Success);
        Assert.AreEqual("ok", settings.LastTest.Message);
    }

    /// <summary>Reversible test cipher with an optional decryption failure switch.</summary>
    private sealed class TestCipher : IModuleSettingCipher
    {
        public bool FailDecrypt { get; set; }

        public string Protect(string moduleId, string plainText) => $"enc:{moduleId}:{plainText}";

        public string Unprotect(string moduleId, string cipherText)
        {
            if (FailDecrypt)
            {
                throw new CryptographicException("decryption failed");
            }

            var prefix = $"enc:{moduleId}:";
            if (!cipherText.StartsWith(prefix, StringComparison.Ordinal))
            {
                throw new CryptographicException("not a ciphertext for this module");
            }

            return cipherText[prefix.Length..];
        }
    }

    /// <summary>In-memory context factory that can be switched to throw (simulated database outage).</summary>
    private sealed class FlakyDbContextFactory : IDbContextFactory
    {
        private readonly InMemoryCoreDbContextFactory _inner;

        public FlakyDbContextFactory(string databaseName)
        {
            _inner = new InMemoryCoreDbContextFactory(databaseName);
        }

        public bool Throw { get; set; }

        public int ReadCount { get; set; }

        public DatabaseProvider Provider => _inner.Provider;

        public DotNetCloud.Core.Data.Naming.ITableNamingStrategy NamingStrategy => _inner.NamingStrategy;

        public CoreDbContext CreateDbContext()
        {
            if (Throw)
            {
                throw new InvalidOperationException("database unavailable");
            }

            ReadCount++;
            return _inner.CreateDbContext();
        }
    }
}
