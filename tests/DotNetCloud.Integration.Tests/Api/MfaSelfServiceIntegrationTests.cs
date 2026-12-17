using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using DotNetCloud.Core.Constants;
using DotNetCloud.Core.DTOs;
using DotNetCloud.Core.Services;
using DotNetCloud.Integration.Tests.Builders;
using DotNetCloud.Integration.Tests.Infrastructure;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using OtpNet;

namespace DotNetCloud.Integration.Tests.Api;

/// <summary>
/// Integration tests for the user-facing TOTP controls: status reporting, self-service disable,
/// and the reuse-versus-start-fresh choice when a user re-enables MFA after disabling it.
/// </summary>
/// <remarks>
/// Runs with the administrator policy off (the default), which is the only state in which the
/// profile page offers these controls.
/// </remarks>
[TestClass]
[TestCategory("Integration")]
public class MfaSelfServiceIntegrationTests
{
    private static DotNetCloudWebApplicationFactory _factory = null!;

    [ClassInitialize]
    public static async Task ClassInit(TestContext _)
    {
        _factory = new DotNetCloudWebApplicationFactory();

        using var scope = _factory.Services.CreateScope();
        var adminSettings = scope.ServiceProvider.GetRequiredService<IAdminSettingsService>();
        await adminSettings.UpsertSettingAsync(
            SystemSettingKeys.CoreModule,
            SystemSettingKeys.MfaRequiredForAllUsers,
            new UpsertSystemSettingDto
            {
                Value = "false",
                Description = "Self-service MFA tests run with the administrator policy off",
            });
    }

    [ClassCleanup]
    public static void ClassCleanup() => _factory?.Dispose();

    private static async Task<(string Username, string Password, Guid UserId)> CreateUserAsync(string prefix)
    {
        var username = $"{prefix}-{Guid.CreateVersion7():N}";
        const string password = "TestP@ssw0rd!";

        using var scope = _factory.Services.CreateScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<DotNetCloud.Core.Data.Entities.Identity.ApplicationUser>>();
        var user = new ApplicationUserBuilder()
            .WithUsername(username)
            .WithEmail($"{username}@test.local")
            .WithDisplayName("Self-Service MFA Test User")
            .Build();
        await userManager.CreateAsync(user, password);
        return (username, password, user.Id);
    }

    private static async Task EnableTwoFactorAsync(Guid userId)
    {
        using var scope = _factory.Services.CreateScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<DotNetCloud.Core.Data.Entities.Identity.ApplicationUser>>();
        var user = await userManager.FindByIdAsync(userId.ToString());
        Assert.IsNotNull(user, "The test user must exist before MFA can be enabled.");
        var result = await userManager.SetTwoFactorEnabledAsync(user, true);
        Assert.IsTrue(result.Succeeded, "Enabling two-factor authentication must succeed.");
    }

    private static async Task<(bool IsMfaEnabled, bool HasPrevious, bool PolicyRequired)> GetStatusAsync(HttpClient client)
    {
        using var response = await client.GetAsync("/api/v1/core/auth/mfa/status");
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var data = document.RootElement.GetProperty("data");
        return (
            data.GetProperty("isMfaEnabled").GetBoolean(),
            data.GetProperty("hasPreviousAuthenticator").GetBoolean(),
            data.GetProperty("isMfaRequiredForAllUsers").GetBoolean());
    }

    private static async Task<string> RequestSetupKeyAsync(HttpClient client, bool regenerate = false)
    {
        var uri = regenerate
            ? "/api/v1/core/auth/mfa/totp/setup?regenerate=true"
            : "/api/v1/core/auth/mfa/totp/setup";

        using var response = await client.PostAsync(uri, null);
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode,
            $"TOTP setup should succeed. Body: {await response.Content.ReadAsStringAsync()}");

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return document.RootElement.GetProperty("data").GetProperty("sharedKey").GetString()!;
    }

    private static string ComputeCode(string formattedSharedKey)
    {
        var key = formattedSharedKey.Replace(" ", string.Empty, StringComparison.Ordinal).ToUpperInvariant();
        return new Totp(Base32Encoding.ToBytes(key)).ComputeTotp();
    }

    [TestMethod]
    public async Task Status_NewUser_ReportsDisabledWithoutPreviousAuthenticator()
    {
        // Arrange
        var (_, _, userId) = await CreateUserAsync("mfa-self-status");
        using var client = _factory.CreateAuthenticatedApiClient(userId);

        // Act
        var (isMfaEnabled, hasPrevious, policyRequired) = await GetStatusAsync(client);

        // Assert
        Assert.IsFalse(isMfaEnabled, "A new account has MFA disabled.");
        Assert.IsFalse(hasPrevious, "A new account has no authenticator to reuse.");
        Assert.IsFalse(policyRequired, "This test factory runs with the administrator policy off.");
    }

    [TestMethod]
    public async Task DisableThenReEnable_OffersPreviousAuthenticator_ReusesKey_OrRegenerates()
    {
        // Arrange — enroll the account the same way the setup page does.
        var (_, _, userId) = await CreateUserAsync("mfa-self-reenable");
        using var client = _factory.CreateAuthenticatedApiClient(userId);

        var originalKey = await RequestSetupKeyAsync(client);

        using (var verify = await client.PostAsJsonAsync(
                   "/api/v1/core/auth/mfa/totp/verify",
                   new TotpVerifyRequest { Code = ComputeCode(originalKey) }))
        {
            Assert.AreEqual(HttpStatusCode.OK, verify.StatusCode,
                "The first generated code must verify to complete enrollment.");
        }

        await EnableTwoFactorAsync(userId);

        var enrolled = await GetStatusAsync(client);
        Assert.IsTrue(enrolled.IsMfaEnabled);
        Assert.IsTrue(enrolled.HasPrevious, "An enrolled account has an authenticator key.");

        // Act — disable, then re-enable the way the profile page does. Disabling requires
        // proof of identity: an authenticator code, a recovery code, or the account password.
        using (var disable = await client.PostAsJsonAsync(
                   "/api/v1/core/auth/mfa/totp/disable",
                   new { code = ComputeCode(originalKey) }))
        {
            Assert.AreEqual(HttpStatusCode.OK, disable.StatusCode,
                $"Disabling MFA with a valid authenticator code must succeed. Body: {await disable.Content.ReadAsStringAsync()}");
        }

        var afterDisable = await GetStatusAsync(client);
        Assert.IsFalse(afterDisable.IsMfaEnabled, "Disabling MFA must switch the second factor off.");
        Assert.IsTrue(afterDisable.HasPrevious,
            "The authenticator key must survive a disable so the user can reuse their entry.");

        var reusedKey = await RequestSetupKeyAsync(client);
        var freshKey = await RequestSetupKeyAsync(client, regenerate: true);

        // Assert
        Assert.AreEqual(originalKey, reusedKey,
            "Choosing \"use existing\" must return the previously configured key.");
        Assert.AreNotEqual(originalKey, freshKey,
            "\"Start fresh\" must discard the previous key and return a new one.");
        Assert.IsFalse((await GetStatusAsync(client)).IsMfaEnabled,
            "Choosing either path must not silently re-enable MFA.");
    }

    [TestMethod]
    public async Task SetupRegenerate_WhileEnabled_ReturnsBadRequest()
    {
        // Arrange — an account with MFA already active.
        var (_, _, userId) = await CreateUserAsync("mfa-self-active");
        await EnableTwoFactorAsync(userId);
        using var client = _factory.CreateAuthenticatedApiClient(userId);

        // Act
        using var response = await client.PostAsync(
            "/api/v1/core/auth/mfa/totp/setup?regenerate=true", null);

        // Assert
        Assert.AreEqual(HttpStatusCode.BadRequest, response.StatusCode,
            "An active authenticator must not be invalidated by a regeneration request.");

        var body = await response.Content.ReadAsStringAsync();
        Assert.IsTrue(body.Contains("MFA_ALREADY_ENABLED", StringComparison.OrdinalIgnoreCase),
            $"Response should contain MFA_ALREADY_ENABLED. Body: {body}");
    }
}
