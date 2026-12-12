using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using DotNetCloud.Core.Auth.Services;
using DotNetCloud.Core.Data.Context;
using DotNetCloud.Core.Data.Entities.Auth;
using DotNetCloud.Core.Data.Entities.Identity;
using DotNetCloud.Core.Data.Naming;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Moq;

namespace DotNetCloud.Core.Auth.Tests.Services;

/// <summary>
/// Tests for <see cref="MfaService"/>.
/// </summary>
[TestClass]
public class MfaServiceTests
{
    private Mock<UserManager<ApplicationUser>> _userManagerMock = null!;
    private CoreDbContext _dbContext = null!;
    private Mock<ILogger<MfaService>> _loggerMock = null!;
    private MfaService _service = null!;

    [TestInitialize]
    public void Setup()
    {
        var storeMock = new Mock<IUserStore<ApplicationUser>>();
        _userManagerMock = new Mock<UserManager<ApplicationUser>>(
            storeMock.Object, null, null, null, null, null, null, null, null);

        var options = new DbContextOptionsBuilder<CoreDbContext>()
            .UseInMemoryDatabase($"MfaTests_{Guid.CreateVersion7()}")
            .Options;
        _dbContext = new CoreDbContext(options, new PostgreSqlNamingStrategy());

        _loggerMock = new Mock<ILogger<MfaService>>();

        _service = new MfaService(_userManagerMock.Object, _dbContext, _loggerMock.Object);
    }

    [TestCleanup]
    public void Cleanup()
    {
        _dbContext.Dispose();
    }

    [TestMethod]
    public async Task GenerateBackupCodes_Returns10Codes()
    {
        // Arrange
        var userId = Guid.CreateVersion7();

        // Act
        var response = await _service.GenerateBackupCodesAsync(userId);

        // Assert
        Assert.AreEqual(10, response.Codes.Count);
        Assert.IsTrue(response.Codes.All(c => c.Length == 10));
    }

    [TestMethod]
    public async Task GenerateBackupCodes_AllCodesAreUnique()
    {
        // Arrange
        var userId = Guid.CreateVersion7();

        // Act
        var response = await _service.GenerateBackupCodesAsync(userId);

        // Assert
        var distinct = response.Codes.Distinct().Count();
        Assert.AreEqual(10, distinct);
    }

    [TestMethod]
    public async Task GenerateBackupCodes_StoresHashedCodes()
    {
        // Arrange
        var userId = Guid.CreateVersion7();

        // Act
        await _service.GenerateBackupCodesAsync(userId);

        // Assert
        var stored = await _dbContext.UserBackupCodes
            .Where(c => c.UserId == userId)
            .ToListAsync();
        Assert.AreEqual(10, stored.Count);
        Assert.IsTrue(stored.All(c => !c.IsUsed));
        Assert.IsTrue(stored.All(c => c.CodeHash.Length > 0));
    }

    [TestMethod]
    public async Task GenerateBackupCodes_RegeneratingInvalidatesOldCodes()
    {
        // Arrange
        var userId = Guid.CreateVersion7();
        await _service.GenerateBackupCodesAsync(userId);

        // Act — regenerate
        await _service.GenerateBackupCodesAsync(userId);

        // Assert — only 10 codes exist (old ones replaced)
        var count = await _dbContext.UserBackupCodes
            .CountAsync(c => c.UserId == userId);
        Assert.AreEqual(10, count);
    }

    [TestMethod]
    public async Task UseBackupCode_ValidCode_ReturnsTrue()
    {
        // Arrange
        var userId = Guid.CreateVersion7();
        var response = await _service.GenerateBackupCodesAsync(userId);
        var validCode = response.Codes[0];

        // Act
        var result = await _service.UseBackupCodeAsync(userId, validCode);

        // Assert
        Assert.IsTrue(result);
    }

    [TestMethod]
    public async Task UseBackupCode_ValidCode_MarksCodeAsUsed()
    {
        // Arrange
        var userId = Guid.CreateVersion7();
        var response = await _service.GenerateBackupCodesAsync(userId);
        var validCode = response.Codes[0];

        // Act
        await _service.UseBackupCodeAsync(userId, validCode);

        // Assert — code is marked used with a timestamp
        var usedCodes = await _dbContext.UserBackupCodes
            .Where(c => c.UserId == userId && c.IsUsed)
            .ToListAsync();
        Assert.AreEqual(1, usedCodes.Count);
        Assert.IsNotNull(usedCodes[0].UsedAt);
    }

    [TestMethod]
    public async Task UseBackupCode_AlreadyUsedCode_ReturnsFalse()
    {
        // Arrange
        var userId = Guid.CreateVersion7();
        var response = await _service.GenerateBackupCodesAsync(userId);
        var validCode = response.Codes[0];
        await _service.UseBackupCodeAsync(userId, validCode);

        // Act — try to reuse the same code
        var result = await _service.UseBackupCodeAsync(userId, validCode);

        // Assert
        Assert.IsFalse(result);
    }

    [TestMethod]
    public async Task UseBackupCode_InvalidCode_ReturnsFalse()
    {
        // Arrange
        var userId = Guid.CreateVersion7();
        await _service.GenerateBackupCodesAsync(userId);

        // Act
        var result = await _service.UseBackupCodeAsync(userId, "INVALID1");

        // Assert
        Assert.IsFalse(result);
    }

    [TestMethod]
    public async Task UseBackupCode_WrongUserId_ReturnsFalse()
    {
        // Arrange
        var userId = Guid.CreateVersion7();
        var response = await _service.GenerateBackupCodesAsync(userId);
        var validCode = response.Codes[0];
        var differentUserId = Guid.CreateVersion7();

        // Act
        var result = await _service.UseBackupCodeAsync(differentUserId, validCode);

        // Assert
        Assert.IsFalse(result);
    }

    [TestMethod]
    public async Task VerifyTotp_ValidCode_ReturnsTrue()
    {
        // Arrange
        var userId = Guid.CreateVersion7();
        var user = new ApplicationUser { Id = userId, DisplayName = "Test User" };
        _userManagerMock
            .Setup(m => m.FindByIdAsync(userId.ToString()))
            .ReturnsAsync(user);
        _userManagerMock
            .Setup(m => m.VerifyTwoFactorTokenAsync(
                user,
                It.IsAny<string>(),
                "123456"))
            .ReturnsAsync(true);

        // Act
        var result = await _service.VerifyTotpAsync(userId, "123456");

        // Assert
        Assert.IsTrue(result);
    }

    [TestMethod]
    public async Task VerifyTotp_InvalidCode_ReturnsFalse()
    {
        // Arrange
        var userId = Guid.CreateVersion7();
        var user = new ApplicationUser { Id = userId, DisplayName = "Test User" };
        _userManagerMock
            .Setup(m => m.FindByIdAsync(userId.ToString()))
            .ReturnsAsync(user);
        _userManagerMock
            .Setup(m => m.VerifyTwoFactorTokenAsync(
                user,
                It.IsAny<string>(),
                It.IsAny<string>()))
            .ReturnsAsync(false);

        // Act
        var result = await _service.VerifyTotpAsync(userId, "wrong");

        // Assert
        Assert.IsFalse(result);
    }

    [TestMethod]
    public async Task UseBackupCode_PersistsUsedStateAcrossContexts()
    {
        var dbName = $"MfaBackupPersistenceTests_{Guid.NewGuid():N}";
        Guid userId;

        using (var seed = CreateNoTrackingContext(dbName))
        {
            var userManager = new Mock<UserManager<ApplicationUser>>(
                new Mock<IUserStore<ApplicationUser>>().Object, null, null, null, null, null, null, null, null);
            var service = new MfaService(userManager.Object, seed, new Mock<ILogger<MfaService>>().Object);

            userId = Guid.CreateVersion7();
            var response = await service.GenerateBackupCodesAsync(userId);
            var validCode = response.Codes[0];

            var result = await service.UseBackupCodeAsync(userId, validCode);
            Assert.IsTrue(result);
        }

        using var verify = CreateNoTrackingContext(dbName);
        // Salting makes the stored hash different from a recomputed one; the used row is found
        // by owner and state instead.
        var used = await verify.UserBackupCodes.AsNoTracking()
            .FirstOrDefaultAsync(c => c.UserId == userId && c.IsUsed);
        Assert.IsNotNull(used);
        Assert.IsTrue(used!.IsUsed);
        Assert.IsNotNull(used.UsedAt);
    }

    // ---------------------------------------------------------------------------
    // Status, self-service disable and regenerating the authenticator key
    // ---------------------------------------------------------------------------

    [TestMethod]
    public async Task GetStatus_NoAuthenticatorKey_ReportsDisabledWithoutPreviousAuthenticator()
    {
        // Arrange
        var userId = Guid.CreateVersion7();
        var user = new ApplicationUser { Id = userId, DisplayName = "No MFA" };
        _userManagerMock.Setup(m => m.FindByIdAsync(userId.ToString())).ReturnsAsync(user);
        _userManagerMock.Setup(m => m.GetTwoFactorEnabledAsync(user)).ReturnsAsync(false);
        _userManagerMock.Setup(m => m.GetAuthenticatorKeyAsync(user)).ReturnsAsync((string?)null);

        // Act
        var status = await _service.GetStatusAsync(userId);

        // Assert
        Assert.IsFalse(status.IsMfaEnabled);
        Assert.IsFalse(status.HasPreviousAuthenticator);
        Assert.AreEqual(0, status.RecoveryCodesRemaining);
    }

    [TestMethod]
    public async Task GetStatus_AuthenticatorKeyPresent_ReportsPreviousAuthenticator()
    {
        // Arrange
        var userId = Guid.CreateVersion7();
        var user = new ApplicationUser { Id = userId, DisplayName = "Previous MFA" };
        _userManagerMock.Setup(m => m.FindByIdAsync(userId.ToString())).ReturnsAsync(user);
        _userManagerMock.Setup(m => m.GetTwoFactorEnabledAsync(user)).ReturnsAsync(false);
        _userManagerMock.Setup(m => m.GetAuthenticatorKeyAsync(user)).ReturnsAsync("ABCDEFGHIJKLMNOP");
        await _service.GenerateBackupCodesAsync(userId);

        // Act
        var status = await _service.GetStatusAsync(userId);

        // Assert
        Assert.IsFalse(status.IsMfaEnabled);
        Assert.IsTrue(status.HasPreviousAuthenticator);
        Assert.AreEqual(10, status.RecoveryCodesRemaining);
    }

    [TestMethod]
    public async Task DisableMfa_RetainsAuthenticatorKeyAndRemovesBackupCodes()
    {
        // Arrange
        var userId = Guid.CreateVersion7();
        var user = new ApplicationUser { Id = userId, DisplayName = "Disable MFA" };
        _userManagerMock.Setup(m => m.FindByIdAsync(userId.ToString())).ReturnsAsync(user);
        _userManagerMock
            .Setup(m => m.SetTwoFactorEnabledAsync(user, false))
            .ReturnsAsync(IdentityResult.Success);
        await _service.GenerateBackupCodesAsync(userId);

        // Act
        await _service.DisableMfaAsync(userId);

        // Assert — the key survives so the user can turn MFA back on with the same entry;
        // recovery codes belong to the configuration being switched off.
        _userManagerMock.Verify(m => m.SetTwoFactorEnabledAsync(user, false), Times.Once);
        _userManagerMock.Verify(
            m => m.ResetAuthenticatorKeyAsync(It.IsAny<ApplicationUser>()),
            Times.Never,
            "The authenticator key must be kept so a previous configuration can be reused.");
        Assert.AreEqual(0, await _dbContext.UserBackupCodes.CountAsync(c => c.UserId == userId));
    }

    [TestMethod]
    public async Task GetTotpSetup_ExistingKey_ReusesKeyWithoutResetting()
    {
        // Arrange
        var userId = Guid.CreateVersion7();
        var user = new ApplicationUser { Id = userId, UserName = "reuse", DisplayName = "Reuse" };
        _userManagerMock.Setup(m => m.FindByIdAsync(userId.ToString())).ReturnsAsync(user);
        _userManagerMock.Setup(m => m.GetAuthenticatorKeyAsync(user)).ReturnsAsync("ABCDEFGHIJKLMNOP");

        // Act
        var setup = await _service.GetTotpSetupAsync(userId);

        // Assert
        Assert.AreEqual("abcd efgh ijkl mnop", setup.SharedKey);
        _userManagerMock.Verify(
            m => m.ResetAuthenticatorKeyAsync(It.IsAny<ApplicationUser>()),
            Times.Never,
            "A normal setup must reuse the existing key.");
    }

    [TestMethod]
    public async Task GetTotpSetup_WhileEnabled_Throws()
    {
        // Arrange
        var userId = Guid.CreateVersion7();
        var user = new ApplicationUser { Id = userId, UserName = "enrolled", DisplayName = "Enrolled" };
        _userManagerMock.Setup(m => m.FindByIdAsync(userId.ToString())).ReturnsAsync(user);
        _userManagerMock.Setup(m => m.GetTwoFactorEnabledAsync(user)).ReturnsAsync(true);

        // Act + Assert: a stolen session must not be able to read the live authenticator key.
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => _service.GetTotpSetupAsync(userId));
    }

    [TestMethod]
    public async Task RegenerateTotpSetup_WhileDisabled_ReplacesKeyAndClearsBackupCodes()
    {
        // Arrange
        var userId = Guid.CreateVersion7();
        var user = new ApplicationUser { Id = userId, UserName = "fresh", DisplayName = "Fresh" };
        var key = "AAAAAAAAAAAAAAAA";
        _userManagerMock.Setup(m => m.FindByIdAsync(userId.ToString())).ReturnsAsync(user);
        _userManagerMock.Setup(m => m.GetTwoFactorEnabledAsync(user)).ReturnsAsync(false);
        _userManagerMock.Setup(m => m.GetAuthenticatorKeyAsync(user)).ReturnsAsync(() => key);
        _userManagerMock
            .Setup(m => m.ResetAuthenticatorKeyAsync(user))
            .Callback(() => key = "BBBBBBBBBBBBBBBB")
            .ReturnsAsync(IdentityResult.Success);
        await _service.GenerateBackupCodesAsync(userId);

        // Act
        var setup = await _service.RegenerateTotpSetupAsync(userId);

        // Assert
        Assert.AreEqual("bbbb bbbb bbbb bbbb", setup.SharedKey,
            "A fresh setup must return the newly generated key.");
        _userManagerMock.Verify(m => m.ResetAuthenticatorKeyAsync(user), Times.Once);
        Assert.AreEqual(0, await _dbContext.UserBackupCodes.CountAsync(c => c.UserId == userId),
            "Recovery codes from the old configuration must be discarded.");
    }

    [TestMethod]
    public async Task RegenerateTotpSetup_WhileEnabled_Throws()
    {
        // Arrange
        var userId = Guid.CreateVersion7();
        var user = new ApplicationUser { Id = userId, UserName = "enabled", DisplayName = "Enabled" };
        _userManagerMock.Setup(m => m.FindByIdAsync(userId.ToString())).ReturnsAsync(user);
        _userManagerMock.Setup(m => m.GetTwoFactorEnabledAsync(user)).ReturnsAsync(true);

        // Act & Assert
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            () => _service.RegenerateTotpSetupAsync(userId));

        _userManagerMock.Verify(
            m => m.ResetAuthenticatorKeyAsync(It.IsAny<ApplicationUser>()),
            Times.Never,
            "An active authenticator must never be invalidated by a regeneration request.");
    }

    [TestMethod]
    public async Task VerifyReauthentication_PasswordMatches_ReturnsTrue()
    {
        // Arrange
        var userId = Guid.CreateVersion7();
        var user = new ApplicationUser { Id = userId, UserName = "pw", DisplayName = "Pw" };
        _userManagerMock.Setup(m => m.FindByIdAsync(userId.ToString())).ReturnsAsync(user);
        _userManagerMock.Setup(m => m.CheckPasswordAsync(user, "correct horse")).ReturnsAsync(true);

        // Act
        var verified = await _service.VerifyReauthenticationAsync(userId, "correct horse", null);

        // Assert
        Assert.IsTrue(verified);
    }

    [TestMethod]
    public async Task VerifyReauthentication_PasswordWrong_ReturnsFalse()
    {
        // Arrange
        var userId = Guid.CreateVersion7();
        var user = new ApplicationUser { Id = userId, UserName = "pw", DisplayName = "Pw" };
        _userManagerMock.Setup(m => m.FindByIdAsync(userId.ToString())).ReturnsAsync(user);
        _userManagerMock.Setup(m => m.CheckPasswordAsync(user, "wrong")).ReturnsAsync(false);

        // Act
        var verified = await _service.VerifyReauthenticationAsync(userId, "wrong", null);

        // Assert
        Assert.IsFalse(verified);
    }

    [TestMethod]
    public async Task VerifyReauthentication_NoFactorSupplied_ReturnsFalse()
    {
        // A stolen session that sends neither a code nor a password must never be enough.
        var verified = await _service.VerifyReauthenticationAsync(Guid.CreateVersion7(), null, " ");

        Assert.IsFalse(verified);
    }

    private static CoreDbContext CreateNoTrackingContext(string databaseName) =>
        new(
            new DbContextOptionsBuilder<CoreDbContext>()
                .UseInMemoryDatabase(databaseName)
                .UseQueryTrackingBehavior(QueryTrackingBehavior.NoTracking)
                .Options,
            new PostgreSqlNamingStrategy());
}
