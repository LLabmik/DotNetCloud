using System.Net;
using System.Net.Http.Json;
using DotNetCloud.Core.Constants;
using DotNetCloud.Core.Data.Entities.Identity;
using DotNetCloud.Core.DTOs;
using DotNetCloud.Core.Services;
using DotNetCloud.Integration.Tests.Builders;
using DotNetCloud.Integration.Tests.Infrastructure;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using OtpNet;

namespace DotNetCloud.Integration.Tests.Api;

/// <summary>
/// Integration tests for the administrator's "require TOTP for all users" policy
/// (<see cref="SystemSettingKeys.MfaRequiredForAllUsers"/>).
/// </summary>
/// <remarks>
/// Drives the real HTTP pipeline so the login handlers and
/// <c>MfaSetupRequiredMiddleware</c> are exercised: the API login refuses to issue a session,
/// the form login redirects to the enrollment page, a direct page request is redirected, and
/// the MFA-disable endpoint is refused while the policy is in force.
/// </remarks>
[TestClass]
[TestCategory("Integration")]
public class MfaPolicyIntegrationTests
{
    private static DotNetCloudWebApplicationFactory _factory = null!;
    private static HttpClient _anonClient = null!;
    private static HttpClient _browserClient = null!;

    [ClassInitialize]
    public static async Task ClassInit(TestContext _)
    {
        _factory = new DotNetCloudWebApplicationFactory();
        _anonClient = _factory.CreateApiClient();

        // The antiforgery cookie is Secure-always, so the browser-like client must look like HTTPS.
        _browserClient = _factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            BaseAddress = new Uri("https://localhost"),
        });

        await SetPolicyAsync("true");
    }

    [ClassCleanup]
    public static void ClassCleanup()
    {
        _anonClient?.Dispose();
        _browserClient?.Dispose();
        _factory?.Dispose();
    }

    private static async Task SetPolicyAsync(string value)
    {
        using var scope = _factory.Services.CreateScope();
        var adminSettings = scope.ServiceProvider.GetRequiredService<IAdminSettingsService>();
        await adminSettings.UpsertSettingAsync(
            SystemSettingKeys.CoreModule,
            SystemSettingKeys.MfaRequiredForAllUsers,
            new UpsertSystemSettingDto
            {
                Value = value,
                Description = "TOTP required for all users (integration test)",
            });
    }

    private static async Task<(string Username, string Password, Guid UserId)> SeedUserAsync(
        string prefix,
        bool passwordChangeRequired = false)
    {
        var username = $"{prefix}-{Guid.CreateVersion7():N}";
        const string password = "TestP@ssw0rd!";

        using var scope = _factory.Services.CreateScope();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var user = new ApplicationUserBuilder()
            .WithUsername(username)
            .WithEmail($"{username}@test.local")
            .WithDisplayName("TOTP Policy Test User")
            .Build();
        user.PasswordChangeRequired = passwordChangeRequired;
        await userManager.CreateAsync(user, password);
        return (username, password, user.Id);
    }

    /// <summary>
    /// Renders the login page for its antiforgery token and posts the form, exactly as a browser would.
    /// </summary>
    private static async Task<HttpResponseMessage> FormLoginAsync(
        HttpClient client,
        string username,
        string password,
        string? returnUrl = null)
    {
        using var page = await client.GetAsync("/auth/login");
        page.EnsureSuccessStatusCode();
        var token = ExtractAntiforgeryToken(await page.Content.ReadAsStringAsync());
        Assert.IsFalse(string.IsNullOrEmpty(token), "The login form must render an antiforgery token.");

        var fields = new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = token!,
            ["username"] = username,
            ["password"] = password,
        };
        if (returnUrl is not null)
        {
            fields["returnUrl"] = returnUrl;
        }

        using var content = new FormUrlEncodedContent(fields);
        return await client.PostAsync("/auth/session/login", content);
    }

    [TestMethod]
    public async Task ApiLogin_TotpRequiredForAllUsersNotEnrolled_ReturnsForbiddenWithMfaSetupRequired()
    {
        // Arrange
        var (username, password, _) = await SeedUserAsync("mfa-policy-api");

        // Act
        var response = await _anonClient.PostAsJsonAsync(
            "/api/v1/core/auth/login",
            new LoginRequest { Username = username, Password = password });

        // Assert
        Assert.AreEqual(HttpStatusCode.Forbidden, response.StatusCode,
            "An unenrolled account must not receive a session while the policy is enabled.");

        var body = await response.Content.ReadAsStringAsync();
        Assert.IsTrue(body.Contains("MFA_SETUP_REQUIRED", StringComparison.OrdinalIgnoreCase),
            $"Response should contain MFA_SETUP_REQUIRED. Body: {body}");
    }

    [TestMethod]
    public async Task AuthenticatedApiRequest_TotpRequiredButNotEnrolled_ReturnsForbidden()
    {
        // Arrange: sign in through the form, which issues a full cookie before redirecting to
        // the enrollment page. Ignoring that page must not leave the API reachable.
        var (username, password, _) = await SeedUserAsync("mfa-policy-middleware");
        using var login = await FormLoginAsync(_browserClient, username, password);
        Assert.AreEqual(HttpStatusCode.Redirect, login.StatusCode, "Form login must succeed.");

        // Act
        using var response = await _browserClient.GetAsync("/api/v1/core/notifications");

        // Assert
        Assert.AreEqual(HttpStatusCode.Forbidden, response.StatusCode,
            "An un-enrolled session must not be able to call the API.");
        var body = await response.Content.ReadAsStringAsync();
        Assert.IsTrue(body.Contains("MFA_SETUP_REQUIRED", StringComparison.OrdinalIgnoreCase),
            $"Expected MFA_SETUP_REQUIRED, got: {body}");
    }

    [TestMethod]
    public async Task FormLogin_TotpRequiredForAllUsersNotEnrolled_RedirectsToMfaSetup()
    {
        // Arrange
        var (username, password, _) = await SeedUserAsync("mfa-policy-form");

        using var page = await _browserClient.GetAsync("/auth/login");
        page.EnsureSuccessStatusCode();
        var token = ExtractAntiforgeryToken(await page.Content.ReadAsStringAsync());
        Assert.IsFalse(string.IsNullOrEmpty(token), "The login form must render an antiforgery token.");

        using var content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["__RequestVerificationToken"] = token!,
            ["username"] = username,
            ["password"] = password,
            ["returnUrl"] = "/files",
        });

        // Act
        using var response = await _browserClient.PostAsync("/auth/session/login", content);

        // Assert
        Assert.AreEqual(HttpStatusCode.Redirect, response.StatusCode,
            "Form login should redirect after valid credentials.");

        var location = response.Headers.Location?.ToString() ?? string.Empty;
        Assert.IsTrue(location.StartsWith("/auth/mfa-setup", StringComparison.Ordinal),
            $"Expected a redirect to /auth/mfa-setup, got '{location}'.");
        Assert.IsTrue(location.Contains("returnUrl=%2Ffiles", StringComparison.OrdinalIgnoreCase),
            $"Expected the original target to be preserved, got '{location}'.");
    }

    [TestMethod]
    public async Task PageRequest_TotpRequiredForAllUsersNotEnrolled_RedirectsToMfaSetup()
    {
        // Arrange — authenticate through the real form post so the auth cookie is issued, then
        // ask for a normal page the way a user who closed the enrollment tab would.
        var (username, password, _) = await SeedUserAsync("mfa-policy-page");

        using (var page = await _browserClient.GetAsync("/auth/login"))
        {
            page.EnsureSuccessStatusCode();
            var token = ExtractAntiforgeryToken(await page.Content.ReadAsStringAsync());
            using var content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["__RequestVerificationToken"] = token!,
                ["username"] = username,
                ["password"] = password,
            });
            using var login = await _browserClient.PostAsync("/auth/session/login", content);
            Assert.AreEqual(HttpStatusCode.Redirect, login.StatusCode, "Setup login must succeed.");
        }

        // Act
        using var response = await _browserClient.GetAsync("/files");

        // Assert
        Assert.AreEqual(HttpStatusCode.Redirect, response.StatusCode,
            "Direct navigation must not bypass the enrollment requirement.");

        var location = response.Headers.Location?.ToString() ?? string.Empty;
        Assert.IsTrue(location.StartsWith("/auth/mfa-setup", StringComparison.Ordinal),
            $"Expected a redirect to /auth/mfa-setup, got '{location}'.");
    }

    [TestMethod]
    public async Task DisableTotp_TotpRequiredForAllUsers_ReturnsForbidden()
    {
        // Arrange
        var (_, _, userId) = await SeedUserAsync("mfa-policy-disable");
        using var client = _factory.CreateAuthenticatedApiClient(userId);

        // Act
        using var response = await client.PostAsync("/api/v1/core/auth/mfa/totp/disable", null);

        // Assert
        Assert.AreEqual(HttpStatusCode.Forbidden, response.StatusCode,
            "TOTP must not be disableable while the administrator requires it.");

        var body = await response.Content.ReadAsStringAsync();
        Assert.IsTrue(body.Contains("MFA_REQUIRED", StringComparison.OrdinalIgnoreCase),
            $"Response should contain MFA_REQUIRED. Body: {body}");
    }

    // ---------------------------------------------------------------------------
    // New accounts: first login must run through TOTP enrollment
    // ---------------------------------------------------------------------------

    [TestMethod]
    public async Task NewlyRegisteredUser_FirstLogin_IsRedirectedToTotpSetup()
    {
        // Arrange — register through the real endpoint (self-registration is open in the
        // test factory), which creates the account without signing it in.
        var registration = new RegisterRequestBuilder().Build();
        using var registerResponse = await _anonClient.PostAsJsonAsync(
            "/api/v1/core/auth/register", registration);
        Assert.AreEqual(HttpStatusCode.OK, registerResponse.StatusCode,
            "The test precondition is a successfully created brand-new account.");

        // Act — the brand-new user signs in for the first time.
        using var login = await FormLoginAsync(
            _browserClient, registration.Username, registration.Password);

        // Assert
        Assert.AreEqual(HttpStatusCode.Redirect, login.StatusCode);
        var location = login.Headers.Location?.ToString() ?? string.Empty;
        Assert.IsTrue(location.StartsWith("/auth/mfa-setup", StringComparison.Ordinal),
            $"A brand-new account's first login must start TOTP enrollment, got '{location}'.");
    }

    [TestMethod]
    public async Task FirstLogin_EnrollingTotp_CompletesSetupAndSubsequentLoginRequiresCode()
    {
        // Arrange — a new account, first form login lands on the enrollment page.
        var (username, password, userId) = await SeedUserAsync("mfa-policy-enrol");

        using (var firstLogin = await FormLoginAsync(_browserClient, username, password))
        {
            Assert.AreEqual(HttpStatusCode.Redirect, firstLogin.StatusCode);
            Assert.IsTrue(
                (firstLogin.Headers.Location?.ToString() ?? string.Empty).StartsWith("/auth/mfa-setup", StringComparison.Ordinal),
                "First login must start TOTP enrollment.");
        }

        // Act — exactly what /auth/mfa-setup does: read the authenticator key, verify a code,
        // then enable two-factor authentication for the account.
        string sharedKey;
        using (var scope = _factory.Services.CreateScope())
        {
            var mfaService = scope.ServiceProvider.GetRequiredService<IMfaService>();
            var setup = await mfaService.GetTotpSetupAsync(userId);
            sharedKey = setup.SharedKey.Replace(" ", string.Empty, StringComparison.Ordinal);
        }

        var code = new Totp(Base32Encoding.ToBytes(sharedKey)).ComputeTotp();

        using (var apiClient = _factory.CreateAuthenticatedApiClient(userId))
        {
            using var verify = await apiClient.PostAsJsonAsync(
                "/api/v1/core/auth/mfa/totp/verify",
                new TotpVerifyRequest { Code = code });
            Assert.AreEqual(HttpStatusCode.OK, verify.StatusCode,
                "The first code from the enrollment key must verify.");
        }

        using (var scope = _factory.Services.CreateScope())
        {
            var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var user = await userManager.FindByIdAsync(userId.ToString());
            Assert.IsNotNull(user);
            var enabled = await userManager.SetTwoFactorEnabledAsync(user, true);
            Assert.IsTrue(enabled.Succeeded, "Enabling two-factor authentication must succeed.");
        }

        // Assert — the enrolled session is released past the gate…
        using var home = await _browserClient.GetAsync("/");
        Assert.AreEqual(HttpStatusCode.OK, home.StatusCode,
            "An enrolled user must not be redirected away from normal pages.");

        // …and the next sign-in demands the authenticator code instead of enrollment.
        using var anonymousBrowser = _factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            BaseAddress = new Uri("https://localhost"),
        });
        using var secondLogin = await FormLoginAsync(anonymousBrowser, username, password);
        Assert.AreEqual(HttpStatusCode.Redirect, secondLogin.StatusCode);
        var location = secondLogin.Headers.Location?.ToString() ?? string.Empty;
        Assert.IsTrue(location.StartsWith("/auth/mfa-verify", StringComparison.Ordinal),
            $"After enrollment, sign-in must ask for a TOTP code, got '{location}'.");
    }

    [TestMethod]
    public async Task AdminCreatedUser_FirstLogin_ChangesPasswordThenStartsTotpSetup()
    {
        // Arrange — an account created by an administrator with a temporary password.
        var (username, password, _) = await SeedUserAsync("mfa-policy-admin-created", passwordChangeRequired: true);

        // Act 1 — first login forces the password change before anything else.
        using var login = await FormLoginAsync(_browserClient, username, password);
        Assert.AreEqual(HttpStatusCode.Redirect, login.StatusCode);
        var firstLocation = login.Headers.Location?.ToString() ?? string.Empty;
        Assert.IsTrue(firstLocation.StartsWith("/auth/change-password", StringComparison.Ordinal),
            $"The forced password change must come first, got '{firstLocation}'.");

        // Act 2 — submit the change form (the page is a plain form post).
        using (var page = await _browserClient.GetAsync("/auth/change-password"))
        {
            page.EnsureSuccessStatusCode();
            var token = ExtractAntiforgeryToken(await page.Content.ReadAsStringAsync());
            Assert.IsFalse(string.IsNullOrEmpty(token), "The change-password form must render an antiforgery token.");

            using var content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["__RequestVerificationToken"] = token!,
                ["currentPassword"] = password,
                ["newPassword"] = "NewP@ssw0rd!123",
                ["confirmNewPassword"] = "NewP@ssw0rd!123",
                ["returnUrl"] = "/",
            });
            using var change = await _browserClient.PostAsync("/auth/session/change-password", content);
            Assert.AreEqual(HttpStatusCode.Redirect, change.StatusCode,
                "The password change must be accepted.");
        }

        // Assert — the next page request starts TOTP enrollment.
        using var home = await _browserClient.GetAsync("/");
        Assert.AreEqual(HttpStatusCode.Redirect, home.StatusCode);
        var location = home.Headers.Location?.ToString() ?? string.Empty;
        Assert.IsTrue(location.StartsWith("/auth/mfa-setup", StringComparison.Ordinal),
            $"After the password change an admin-created account must start TOTP enrollment, got '{location}'.");
    }

    private static string? ExtractAntiforgeryToken(string html)
    {
        const string marker = "name=\"__RequestVerificationToken\"";
        var markerIndex = html.IndexOf(marker, StringComparison.Ordinal);
        if (markerIndex < 0)
        {
            return null;
        }

        var valueMarker = "value=\"";
        var valueStart = html.IndexOf(valueMarker, markerIndex, StringComparison.Ordinal);
        if (valueStart < 0)
        {
            return null;
        }

        valueStart += valueMarker.Length;
        var valueEnd = html.IndexOf('"', valueStart);
        return valueEnd > valueStart ? html[valueStart..valueEnd] : null;
    }
}
