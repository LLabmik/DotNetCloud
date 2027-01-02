using DotNetCloud.Core.Auth.Configuration;
using DotNetCloud.Core.Auth.Services;
using DotNetCloud.Core.Services;
using MailKit.Security;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace DotNetCloud.Core.Auth.Tests.Services;

/// <summary>
/// Tests for <see cref="SmtpEmailSender"/> SMTP source resolution and
/// <see cref="SmtpAdminEmailTransport"/> security mapping.
/// </summary>
[TestClass]
public class SmtpEmailSenderTests
{
    private static readonly SmtpOptions ConfiguredOptions = new()
    {
        Host = "config.example.com",
        Port = 2525,
        UseStartTls = false,
        Username = "config-user",
        Password = "config-password",
        FromEmail = "config@example.com",
        FromName = "Config Sender",
    };

    [TestMethod]
    public async Task ResolveSmtpSettingsAsync_AdminEmailHostSet_PrefersAdminSettings()
    {
        var runtime = new AdminEmailRuntimeSettings
        {
            Host = "admin.example.com",
            Port = 465,
            Security = "SslOnConnect",
            Username = "admin-user",
            Password = "admin-password",
            FromAddress = "admin@example.com",
            FromName = "Admin Sender",
            IsConfigured = true,
        };
        var sender = CreateSender(ConfiguredOptions, runtime);

        var resolved = await sender.ResolveSmtpSettingsAsync();

        Assert.IsNotNull(resolved);
        Assert.AreEqual("admin.example.com", resolved!.Host);
        Assert.AreEqual(465, resolved.Port);
        Assert.AreEqual(SecureSocketOptions.SslOnConnect, resolved.Security);
        Assert.AreEqual("admin-user", resolved.Username);
        Assert.AreEqual("admin@example.com", resolved.FromAddress);
        Assert.AreEqual("Admin Sender", resolved.FromName);
    }

    [TestMethod]
    [DataRow(true, SecureSocketOptions.StartTls)]
    [DataRow(false, SecureSocketOptions.Auto)]
    public async Task ResolveSmtpSettingsAsync_AdminHostBlank_FallsBackToSmtpOptionsAndHonoursUseStartTls(
        bool useStartTls,
        SecureSocketOptions expectedSecurity)
    {
        var options = new SmtpOptions
        {
            Host = "config.example.com",
            Port = 2525,
            UseStartTls = useStartTls,
            FromEmail = "config@example.com",
            FromName = "Config Sender",
        };
        var sender = CreateSender(options, new AdminEmailRuntimeSettings { Host = string.Empty });

        var resolved = await sender.ResolveSmtpSettingsAsync();

        Assert.IsNotNull(resolved);
        Assert.AreEqual("config.example.com", resolved!.Host);
        Assert.AreEqual(2525, resolved.Port);
        Assert.AreEqual(expectedSecurity, resolved.Security);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task ResolveSmtpSettingsAsync_Port465_UsesImplicitTls(bool useStartTls)
    {
        var options = new SmtpOptions
        {
            Host = "config.example.com",
            Port = 465,
            UseStartTls = useStartTls,
            FromEmail = "config@example.com",
        };
        var sender = CreateSender(options, new AdminEmailRuntimeSettings { Host = string.Empty });

        var resolved = await sender.ResolveSmtpSettingsAsync();

        Assert.IsNotNull(resolved);
        Assert.AreEqual(SecureSocketOptions.SslOnConnect, resolved!.Security);
    }

    [TestMethod]
    public async Task ResolveSmtpSettingsAsync_AdminSettingsIncomplete_FallsBackToSmtpOptions()
    {
        // Host saved without a usable From address / password: IsConfigured is false, so the
        // half-finished administration mailbox must not take over transactional mail.
        var runtime = new AdminEmailRuntimeSettings
        {
            Host = "admin.example.com",
            Port = 587,
            Username = "admin-user",
            FromAddress = string.Empty,
            IsConfigured = false,
        };
        var sender = CreateSender(ConfiguredOptions, runtime);

        var resolved = await sender.ResolveSmtpSettingsAsync();

        Assert.IsNotNull(resolved);
        Assert.AreEqual("config.example.com", resolved!.Host);
        Assert.IsFalse(resolved.FromAdminSettings);
    }

    [TestMethod]
    public async Task ResolveSmtpSettingsAsync_AdminSettingsIncompleteAndNoSmtpSection_ReturnsNull()
    {
        var runtime = new AdminEmailRuntimeSettings
        {
            Host = "admin.example.com",
            Port = 587,
            IsConfigured = false,
        };
        var sender = CreateSender(new SmtpOptions(), runtime);

        var resolved = await sender.ResolveSmtpSettingsAsync();

        Assert.IsNull(resolved);
    }

    [TestMethod]
    public async Task ResolveSmtpSettingsAsync_NeitherConfigured_ReturnsNull()
    {
        var sender = CreateSender(new SmtpOptions(), new AdminEmailRuntimeSettings());

        var resolved = await sender.ResolveSmtpSettingsAsync();

        Assert.IsNull(resolved);
    }

    [TestMethod]
    public async Task SendAsync_WhenNeitherConfigured_ReturnsWithoutThrowing()
    {
        var sender = CreateSender(new SmtpOptions(), new AdminEmailRuntimeSettings());

        await sender.SendAsync("user@example.com", "User", "Subject", "<p>Body</p>");
    }

    [TestMethod]
    public async Task ResolveSmtpSettingsAsync_WhenSettingsProviderThrows_FallsBackToSmtpOptions()
    {
        var sender = new SmtpEmailSender(
            Options.Create(ConfiguredOptions),
            NullLogger<SmtpEmailSender>.Instance,
            new ThrowingRuntimeSettingsProvider());

        var resolved = await sender.ResolveSmtpSettingsAsync();

        Assert.IsNotNull(resolved);
        Assert.AreEqual("config.example.com", resolved!.Host);
    }

    [TestMethod]
    [DataRow("StartTls", SecureSocketOptions.StartTls)]
    [DataRow("SslOnConnect", SecureSocketOptions.SslOnConnect)]
    [DataRow("None", SecureSocketOptions.None)]
    [DataRow("", SecureSocketOptions.Auto)]
    public void MapSecurity_MapsStoredMode(string stored, SecureSocketOptions expected)
    {
        Assert.AreEqual(expected, SmtpAdminEmailTransport.MapSecurity(stored));
    }

    [TestMethod]
    public async Task ResolveSmtpSettingsAsync_AdminEmailHostSet_ReportsAdminSourceAndRelayLimit()
    {
        var runtime = new AdminEmailRuntimeSettings
        {
            Host = "admin.example.com",
            Port = 465,
            FromAddress = "admin@example.com",
            IsConfigured = true,
            DailyRelayLimit = 250,
        };
        var sender = CreateSender(ConfiguredOptions, runtime);

        var resolved = await sender.ResolveSmtpSettingsAsync();

        Assert.IsNotNull(resolved);
        Assert.IsTrue(resolved!.FromAdminSettings);
        Assert.AreEqual(250, resolved.DailyRelayLimit);
    }

    [TestMethod]
    public async Task SendAsync_WhenAdminSettingsUseExhaustedRelayQuota_SkipsWithoutConnecting()
    {
        // smtp.invalid does not resolve: a connect attempt would throw. The send must be skipped
        // instead because the rolling 24-hour relay quota is full.
        var runtime = new AdminEmailRuntimeSettings
        {
            Host = "smtp.invalid",
            Port = 25,
            FromAddress = "admin@example.com",
            IsConfigured = true,
            DailyRelayLimit = 1,
        };
        var relays = new ExhaustedRelayCounter();
        var sender = new SmtpEmailSender(
            Options.Create(ConfiguredOptions),
            NullLogger<SmtpEmailSender>.Instance,
            new StubRuntimeSettingsProvider(runtime),
            relays);

        await sender.SendAsync("user@example.com", "User", "Subject", "<p>Body</p>");

        Assert.AreEqual(1, relays.Attempts);
        Assert.AreEqual(0, relays.Committed);
    }

    private static SmtpEmailSender CreateSender(SmtpOptions options, AdminEmailRuntimeSettings runtime) =>
        new(
            Options.Create(options),
            NullLogger<SmtpEmailSender>.Instance,
            new StubRuntimeSettingsProvider(runtime));

    private sealed class StubRuntimeSettingsProvider : IAdminEmailRuntimeSettingsProvider
    {
        private readonly AdminEmailRuntimeSettings _runtime;

        public StubRuntimeSettingsProvider(AdminEmailRuntimeSettings runtime) => _runtime = runtime;

        public Task<AdminEmailRuntimeSettings> GetRuntimeAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(_runtime);
    }

    private sealed class ThrowingRuntimeSettingsProvider : IAdminEmailRuntimeSettingsProvider
    {
        public Task<AdminEmailRuntimeSettings> GetRuntimeAsync(CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("settings unavailable");
    }

    /// <summary>A counter whose rolling 24-hour window is always full.</summary>
    private sealed class ExhaustedRelayCounter : IAdminEmailRelayCounter
    {
        public int Attempts { get; private set; }

        public int Committed { get; private set; }

        public Task<AdminEmailRelayUsage> GetUsageAsync(int dailyLimit, CancellationToken cancellationToken = default) =>
            Task.FromResult(new AdminEmailRelayUsage(dailyLimit, DateTimeOffset.UtcNow.AddHours(1)));

        public Task<IAdminEmailRelayReservation?> TryReserveAsync(int dailyLimit, CancellationToken cancellationToken = default)
        {
            Attempts++;
            return Task.FromResult<IAdminEmailRelayReservation?>(null);
        }
    }
}
