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

namespace DotNetCloud.Integration.Tests.Api;

/// <summary>
/// Verifies the counterpart of <c>MfaRequiredForAllUsers</c>: when the administrator has
/// **not** required TOTP, new users sign in normally and are never pushed into enrollment.
/// </summary>
/// <remarks>
/// A dedicated factory keeps the policy at its default (<c>"false"</c>) for this class, so it
/// documents that forcing TOTP enrollment on first login is opt-in — the legacy
/// <c>AdminMfaRequired</c> setting does not apply to regular (non-administrator) accounts.
/// </remarks>
[TestClass]
[TestCategory("Integration")]
public class MfaPolicyDisabledIntegrationTests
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

        await SetSettingAsync(SystemSettingKeys.MfaRequiredForAllUsers, "false");
        await SetSettingAsync(SystemSettingKeys.AdminMfaRequired, "false");
    }

    [ClassCleanup]
    public static void ClassCleanup()
    {
        _anonClient?.Dispose();
        _browserClient?.Dispose();
        _factory?.Dispose();
    }

    private static async Task SetSettingAsync(string key, string value)
    {
        using var scope = _factory.Services.CreateScope();
        var adminSettings = scope.ServiceProvider.GetRequiredService<IAdminSettingsService>();
        await adminSettings.UpsertSettingAsync(
            SystemSettingKeys.CoreModule,
            key,
            new UpsertSystemSettingDto
            {
                Value = value,
                Description = $"Integration test setting {key}",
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
            .WithDisplayName("TOTP Policy Disabled Test User")
            .Build();
        user.PasswordChangeRequired = passwordChangeRequired;
        await userManager.CreateAsync(user, password);
        return (username, password, user.Id);
    }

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
    public async Task NewlyRegisteredUser_FirstLogin_PolicyNotRequired_SignsInWithoutTotpSetup()
    {
        // Arrange — registration is open and the administrator has not required TOTP.
        var registration = new RegisterRequestBuilder().Build();
        using var registerResponse = await _anonClient.PostAsJsonAsync(
            "/api/v1/core/auth/register", registration);
        Assert.AreEqual(HttpStatusCode.OK, registerResponse.StatusCode);

        // Act
        using var login = await FormLoginAsync(
            _browserClient, registration.Username, registration.Password, returnUrl: "/");

        // Assert — normal post-login redirect, no enrollment detour.
        Assert.AreEqual(HttpStatusCode.Redirect, login.StatusCode);
        var location = login.Headers.Location?.ToString() ?? string.Empty;
        Assert.AreEqual("/", location,
            $"Without the policy a new account's first login must land on its target, got '{location}'.");

        using var home = await _browserClient.GetAsync("/");
        Assert.AreEqual(HttpStatusCode.OK, home.StatusCode,
            "An unenrolled account must not be redirected to TOTP setup while the policy is off.");
    }

    [TestMethod]
    public async Task RegularUser_AdminMfaRequiredOnly_IsNotSentToTotpSetup()
    {
        // Arrange — the legacy admin-only setting is on, but the all-users policy is off.
        await SetSettingAsync(SystemSettingKeys.AdminMfaRequired, "true");

        try
        {
            var (username, password, _) = await SeedUserAsync("mfa-disabled-regular");

            // Act
            using var login = await FormLoginAsync(_browserClient, username, password, returnUrl: "/");

            // Assert
            Assert.AreEqual(HttpStatusCode.Redirect, login.StatusCode);
            var location = login.Headers.Location?.ToString() ?? string.Empty;
            Assert.AreEqual("/", location,
                $"AdminMfaRequired must not force TOTP enrollment on a non-administrator, got '{location}'.");
        }
        finally
        {
            await SetSettingAsync(SystemSettingKeys.AdminMfaRequired, "false");
        }
    }

    [TestMethod]
    public async Task PageRequest_PolicyNotRequired_IsNotRedirectedToTotpSetup()
    {
        // Arrange — a normal user signs in while the policy is off.
        var (username, password, _) = await SeedUserAsync("mfa-disabled-page");
        using (var login = await FormLoginAsync(_browserClient, username, password, returnUrl: "/"))
        {
            Assert.AreEqual(HttpStatusCode.Redirect, login.StatusCode);
        }

        // Act
        using var home = await _browserClient.GetAsync("/");

        // Assert
        Assert.AreEqual(HttpStatusCode.OK, home.StatusCode);
        var location = home.Headers.Location?.ToString() ?? string.Empty;
        Assert.IsFalse(location.StartsWith("/auth/mfa-setup", StringComparison.Ordinal),
            "The enrollment gate must stay inert while the policy is off.");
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
