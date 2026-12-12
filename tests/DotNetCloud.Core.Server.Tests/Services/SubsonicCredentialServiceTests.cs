using System.Security.Cryptography;
using System.Text;
using DotNetCloud.Core.Data.Context;
using DotNetCloud.Core.Data.Naming;
using DotNetCloud.Core.Server.Services;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DotNetCloud.Core.Server.Tests.Services;

/// <summary>
/// Tests for the per-user Subsonic app password: creation, encryption, plaintext and token
/// verification, rotation and revocation.
/// </summary>
[TestClass]
public sealed class SubsonicCredentialServiceTests
{
    private string _dataProtectionDirectory = null!;
    private IDataProtectionProvider _dataProtection = null!;
    private IDbContextFactory _dbContextFactory = null!;

    [TestInitialize]
    public void Setup()
    {
        _dataProtectionDirectory = Path.Combine(
            Path.GetTempPath(),
            "dnc-subsonic-dp-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dataProtectionDirectory);
        _dataProtection = DataProtectionProvider.Create(new DirectoryInfo(_dataProtectionDirectory));

        var options = new DbContextOptionsBuilder<CoreDbContext>()
            .UseInMemoryDatabase(Guid.CreateVersion7().ToString("N"))
            .Options;

        _dbContextFactory = new TestDbContextFactory(options);
    }

    [TestCleanup]
    public void Cleanup()
    {
        try
        {
            if (Directory.Exists(_dataProtectionDirectory))
            {
                Directory.Delete(_dataProtectionDirectory, recursive: true);
            }
        }
        catch (IOException)
        {
            // Best effort.
        }
    }

    [TestMethod]
    public async Task RotateAsync_CreatesCredential_AndPlaintextVerifies()
    {
        var service = new SubsonicCredentialService(_dbContextFactory, _dataProtection);
        var userId = Guid.CreateVersion7();

        var created = await service.RotateAsync(userId);

        Assert.IsFalse(string.IsNullOrWhiteSpace(created.Secret));
        Assert.IsTrue(created.Secret.Length >= 32);
        Assert.IsTrue(await service.VerifyAsync(userId, created.Secret, null, null));

        var status = await service.GetStatusAsync(userId);
        Assert.IsTrue(status.HasCredential);
    }

    [TestMethod]
    public async Task VerifyAsync_WrongPlaintext_Fails()
    {
        var service = new SubsonicCredentialService(_dbContextFactory, _dataProtection);
        var userId = Guid.CreateVersion7();
        await service.RotateAsync(userId);

        Assert.IsFalse(await service.VerifyAsync(userId, "not-the-secret", null, null));
    }

    [TestMethod]
    public async Task VerifyAsync_Token_MatchesMd5OfSecretPlusSalt()
    {
        var service = new SubsonicCredentialService(_dbContextFactory, _dataProtection);
        var userId = Guid.CreateVersion7();
        var created = await service.RotateAsync(userId);

        const string salt = "s4lt";
        var token = Convert.ToHexStringLower(
            MD5.HashData(Encoding.UTF8.GetBytes(created.Secret + salt)));

        Assert.IsTrue(await service.VerifyAsync(userId, null, token, salt));
        Assert.IsFalse(await service.VerifyAsync(userId, null, token, "different-salt"));
    }

    [TestMethod]
    public async Task VerifyAsync_MissingCredential_Fails()
    {
        var service = new SubsonicCredentialService(_dbContextFactory, _dataProtection);
        var userId = Guid.CreateVersion7();

        Assert.IsFalse(await service.VerifyAsync(userId, "anything", null, null));
    }

    [TestMethod]
    public async Task RotateAsync_ReplacesPreviousSecret()
    {
        var service = new SubsonicCredentialService(_dbContextFactory, _dataProtection);
        var userId = Guid.CreateVersion7();

        var first = await service.RotateAsync(userId);
        var second = await service.RotateAsync(userId);

        Assert.AreNotEqual(first.Secret, second.Secret);
        Assert.IsFalse(await service.VerifyAsync(userId, first.Secret, null, null));
        Assert.IsTrue(await service.VerifyAsync(userId, second.Secret, null, null));
    }

    [TestMethod]
    public async Task RevokeAsync_RemovesCredential()
    {
        var service = new SubsonicCredentialService(_dbContextFactory, _dataProtection);
        var userId = Guid.CreateVersion7();
        var created = await service.RotateAsync(userId);

        Assert.IsTrue(await service.RevokeAsync(userId));
        Assert.IsFalse(await service.VerifyAsync(userId, created.Secret, null, null));

        var status = await service.GetStatusAsync(userId);
        Assert.IsFalse(status.HasCredential);
        Assert.IsFalse(await service.RevokeAsync(userId));
    }

    private sealed class TestDbContextFactory : IDbContextFactory
    {
        private readonly DbContextOptions<CoreDbContext> _options;
        private readonly PostgreSqlNamingStrategy _namingStrategy = new();

        public TestDbContextFactory(DbContextOptions<CoreDbContext> options) => _options = options;

        public CoreDbContext CreateDbContext() => new(_options, _namingStrategy);

        public DatabaseProvider Provider => DatabaseProvider.PostgreSQL;

        public ITableNamingStrategy NamingStrategy => _namingStrategy;
    }
}
