using DotNetCloud.Core.Auth.Configuration;
using DotNetCloud.Core.Auth.Services;
using DotNetCloud.Core.Capabilities;
using DotNetCloud.Core.DTOs;
using DotNetCloud.Core.Server.Services;
using DotNetCloud.Core.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace DotNetCloud.Core.Server.Tests.Services;

/// <summary>
/// End-to-end tests of the administrator email dispatcher worker with a fake SMTP transport,
/// deterministic time and a mocked audit/notification plane.
/// </summary>
[TestClass]
public sealed class AdminEmailDispatcherHostedServiceTests
{
    private static readonly DateTimeOffset Start = new(2027, 1, 1, 12, 0, 0, TimeSpan.Zero);

    private ManualTimeProvider _time = null!;
    private FakeTransport _transport = null!;
    private TestSettings _settings = null!;
    private Mock<IAuditLogger> _audit = null!;
    private Mock<INotificationService> _notifications = null!;
    private ServiceProvider _scopes = null!;
    private AdminEmailDispatcher _dispatcher = null!;
    private AdminEmailDispatcherHostedService _worker = null!;
    private FakeRecipientResolver _recipients = null!;
    private AdminEmailRelayCounter _relays = null!;

    [TestInitialize]
    public async Task Setup()
    {
        _time = new ManualTimeProvider(Start);
        _transport = new FakeTransport();
        _settings = new TestSettings { Runtime = EnabledRuntime() };

        _audit = new Mock<IAuditLogger>();
        _audit
            .Setup(a => a.LogAsync(It.IsAny<AuditEntry>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        _notifications = new Mock<INotificationService>();
        _notifications
            .Setup(n => n.SendToManyAsync(It.IsAny<IEnumerable<Guid>>(), It.IsAny<NotificationDto>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var services = new ServiceCollection();
        services.AddSingleton(_audit.Object);
        services.AddSingleton(_notifications.Object);
        _scopes = services.BuildServiceProvider();

        var scopeFactory = _scopes.GetRequiredService<IServiceScopeFactory>();

        _recipients = new FakeRecipientResolver(
        [
            new AdminEmailRecipient(Guid.CreateVersion7(), "admin1@example.com"),
            new AdminEmailRecipient(Guid.CreateVersion7(), "admin2@example.com"),
        ]);

        _dispatcher = new AdminEmailDispatcher(scopeFactory, _time, NullLogger<AdminEmailDispatcher>.Instance);
        _relays = new AdminEmailRelayCounter(null, _time, NullLogger<AdminEmailRelayCounter>.Instance);
        _worker = new AdminEmailDispatcherHostedService(
            _dispatcher,
            _settings,
            _settings,
            _recipients,
            _transport,
            new AdminEmailTemplateRenderer(),
            scopeFactory,
            new BackgroundServiceTracker(),
            _time,
            configuration: null,
            NullLogger<AdminEmailDispatcherHostedService>.Instance,
            _relays);

        await _worker.StartAsync(CancellationToken.None);
    }

    [TestCleanup]
    public async Task Cleanup()
    {
        await _worker.StopAsync(CancellationToken.None);
        _worker.Dispose();
        _scopes.Dispose();
    }

    private static AdminEmailRuntimeSettings EnabledRuntime(bool notifyUsers = true, int dailyRelayLimit = 500) => new()
    {
        Enabled = true,
        Host = "smtp.example.com",
        Port = 587,
        Security = "StartTls",
        FromAddress = "cloud@example.com",
        IsConfigured = true,
        NotifyUsers = notifyUsers,
        NotifySystem = true,
        NotifySecurity = true,
        NotifyModules = true,
        DailyRelayLimit = dailyRelayLimit,
    };

    private static AdminEmailEvent NewEvent(
        string key = "user.created",
        AdminEmailGroup group = AdminEmailGroup.Users,
        bool bursty = false,
        string title = "Test event") => new()
    {
        EventKey = key,
        Group = group,
        Title = title,
        Summary = "Something happened.",
        IsBursty = bursty,
    };

    [TestMethod]
    public async Task MasterSwitchOff_SendsNothing()
    {
        _settings.Runtime = new AdminEmailRuntimeSettings { IsConfigured = true, Enabled = false };

        await _dispatcher.EnqueueAsync(NewEvent());
        await Task.Delay(200);

        Assert.AreEqual(0, _transport.Attempts.Count);
    }

    [TestMethod]
    public async Task GroupToggleOff_SendsNothing()
    {
        _settings.Runtime = EnabledRuntime(notifyUsers: false);

        await _dispatcher.EnqueueAsync(NewEvent());
        await Task.Delay(200);

        Assert.AreEqual(0, _transport.Attempts.Count);
    }

    [TestMethod]
    public async Task NotConfigured_SendsNothing()
    {
        _settings.Runtime = new AdminEmailRuntimeSettings { Enabled = true, IsConfigured = false };

        await _dispatcher.EnqueueAsync(NewEvent());
        await Task.Delay(200);

        Assert.AreEqual(0, _transport.Attempts.Count);
    }

    [TestMethod]
    public async Task EnabledEvent_ProducesExactlyOneEmailPerAdmin()
    {
        await _dispatcher.EnqueueAsync(NewEvent());

        await WaitUntilAsync(() => _transport.Successes.Count == 2);

        CollectionAssert.AreEquivalent(
            new[] { "admin1@example.com", "admin2@example.com" },
            _transport.Successes.Select(s => s.ToEmail).ToList());
    }

    [TestMethod]
    public async Task BurstyEvent_IsDedupedWithinFifteenMinutes_AndAllowedAfter()
    {
        await _dispatcher.EnqueueAsync(NewEvent(key: "system.database_unavailable", group: AdminEmailGroup.System, bursty: true));
        await WaitUntilAsync(() => _transport.Successes.Count == 2);

        await _dispatcher.EnqueueAsync(NewEvent(key: "system.database_unavailable", group: AdminEmailGroup.System, bursty: true));
        await Task.Delay(200);
        Assert.AreEqual(2, _transport.Successes.Count, "second bursty event inside the window must be deduped");

        _time.Advance(TimeSpan.FromMinutes(16));
        await _dispatcher.EnqueueAsync(NewEvent(key: "system.database_unavailable", group: AdminEmailGroup.System, bursty: true));
        await WaitUntilAsync(() => _transport.Successes.Count == 4);
    }

    [TestMethod]
    public async Task OneOffEvent_BypassesTheDedupeWindow()
    {
        await _dispatcher.EnqueueAsync(NewEvent());
        await WaitUntilAsync(() => _transport.Successes.Count == 2);

        await _dispatcher.EnqueueAsync(NewEvent());
        await WaitUntilAsync(() => _transport.Successes.Count == 4);
    }

    [TestMethod]
    public async Task FloodCap_SendsTenThenCollapsesExtrasIntoOneSummaryMail()
    {
        for (var i = 0; i < 12; i++)
        {
            await _dispatcher.EnqueueAsync(NewEvent(title: "Floody"));
        }

        // 10 emails x 2 admins = 20 transport calls; the 11th and 12th collapse.
        await WaitUntilAsync(() => _transport.Successes.Count == 20);
        await Task.Delay(150);
        Assert.AreEqual(20, _transport.Successes.Count);

        // The summary mail is due when the one-hour window ends.
        _time.Advance(TimeSpan.FromHours(1));
        await WaitUntilAsync(() => _transport.Successes.Count == 22);

        Assert.IsTrue(
            _transport.Subjects.Any(s => s.Contains("additional occurrences", StringComparison.Ordinal)),
            "expected one collapsed summary mail");
        Assert.IsTrue(
            _transport.HtmlBodies.Any(b => b.Contains("2 more occurrences", StringComparison.Ordinal)),
            "summary mail must report the collapsed occurrence count");
    }

    [TestMethod]
    public async Task FailingEvent_RetriesOnDueTimeWithoutBlockingOtherEvents()
    {
        _transport.FailingSubjects.Add("Flaky");

        await _dispatcher.EnqueueAsync(NewEvent(key: "system.backup_failed", group: AdminEmailGroup.System, title: "Flaky"));
        await WaitUntilAsync(() => _transport.Attempts.Count(a => a.Subject.Contains("Flaky", StringComparison.Ordinal)) == 2);

        // A new event is delivered while the failing delivery waits for its retry.
        await _dispatcher.EnqueueAsync(NewEvent(key: "user.deleted", title: "Healthy"));
        await WaitUntilAsync(() => _transport.Successes.Any(s => s.Subject.Contains("Healthy", StringComparison.Ordinal)));

        var flakyAttemptsBefore = _transport.Attempts.Count(a => a.Subject.Contains("Flaky", StringComparison.Ordinal));
        Assert.AreEqual(2, flakyAttemptsBefore, "the failing event must not retry before the 5s due time");

        _time.Advance(TimeSpan.FromSeconds(5));
        await WaitUntilAsync(() => _transport.Attempts.Count(a => a.Subject.Contains("Flaky", StringComparison.Ordinal)) == 4);
    }

    [TestMethod]
    public async Task FinalFailure_RecordsLastSendError_Audits_AndSendsSystemAlert()
    {
        _transport.FailingSubjects.Add("Broken");

        await _dispatcher.EnqueueAsync(NewEvent(title: "Broken"));

        await WaitUntilAsync(() => _transport.Attempts.Count == 2);
        _time.Advance(TimeSpan.FromSeconds(5));
        await WaitUntilAsync(() => _transport.Attempts.Count == 4);
        _time.Advance(TimeSpan.FromSeconds(30));
        await WaitUntilAsync(() => _transport.Attempts.Count == 6);
        _time.Advance(TimeSpan.FromMinutes(2));
        await WaitUntilAsync(() => _transport.Attempts.Count == 8);

        await WaitUntilAsync(() => _settings.LastSendError is not null);

        Assert.AreEqual("user.created", _settings.LastSendError!.EventKey);
        Assert.AreEqual(nameof(InvalidOperationException), _settings.LastSendError.ErrorType);

        _audit.Verify(
            a => a.LogAsync(
                It.Is<AuditEntry>(e =>
                    e.EntityType == "AdminEmail"
                    && e.Description == "admin-email-failed:user.created:InvalidOperationException"),
                It.IsAny<CancellationToken>()),
            Times.Once);

        _notifications.Verify(
            n => n.SendToManyAsync(
                It.Is<IEnumerable<Guid>>(ids => ids.Count() == 2),
                It.Is<NotificationDto>(d => d.Type == NotificationType.SystemAlert),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [TestMethod]
    public async Task DailyRelayLimitReached_DefersSendsUntilARelayFreesUp_WithoutRecordingAFailure()
    {
        _settings.Runtime = EnabledRuntime(dailyRelayLimit: 2);

        await _dispatcher.EnqueueAsync(NewEvent(title: "First"));
        await WaitUntilAsync(() => _transport.Successes.Count == 2);

        // The rolling 24-hour window is full: the next event must wait for a free relay.
        await _dispatcher.EnqueueAsync(NewEvent(key: "user.deleted", title: "Second"));
        await Task.Delay(200);
        Assert.AreEqual(2, _transport.Successes.Count, "the second event must wait for a free relay");
        Assert.IsNull(_settings.LastSendError, "waiting for a relay is not a delivery failure");

        // 24 hours later the first two relays leave the rolling window.
        _time.Advance(TimeSpan.FromHours(24));
        await WaitUntilAsync(() => _transport.Successes.Count == 4);
        Assert.IsTrue(
            _transport.Successes.Any(s => s.Subject.Contains("Second", StringComparison.Ordinal)),
            "the deferred event must be delivered once a relay frees up");
    }

    [TestMethod]
    public async Task GroupToggleTurnedOffWhileQueued_DropsThePendingDelivery()
    {
        _transport.FailingSubjects.Add("GroupOff");

        await _dispatcher.EnqueueAsync(NewEvent(title: "GroupOff"));
        await WaitUntilAsync(() => _transport.Attempts.Count == 2);
        await Task.Delay(100);

        // The administrator switches the Users group off while the delivery waits for its retry.
        _settings.Runtime = EnabledRuntime(notifyUsers: false);
        _time.Advance(TimeSpan.FromSeconds(5));
        await Task.Delay(200);

        Assert.AreEqual(
            2,
            _transport.Attempts.Count,
            "a queued delivery must be dropped when its group toggle is turned off");
        Assert.IsNull(_settings.LastSendError, "dropping a queued delivery because the group was turned off is not a failure");
    }

    private static async Task WaitUntilAsync(Func<bool> condition, int timeoutMs = 3000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (!condition())
        {
            if (DateTime.UtcNow >= deadline)
            {
                Assert.Fail("Timed out waiting for the dispatcher worker.");
            }

            await Task.Delay(10);
        }
    }

    private sealed class FakeTransport : IAdminEmailTransport
    {
        private readonly object _gate = new();
        private readonly List<Attempt> _attempts = [];
        private readonly List<(string ToEmail, string Subject)> _successes = [];
        private readonly List<string> _subjects = [];
        private readonly List<string> _htmlBodies = [];

        public IReadOnlyList<Attempt> Attempts
        {
            get
            {
                lock (_gate)
                {
                    return _attempts.ToList();
                }
            }
        }

        public IReadOnlyList<(string ToEmail, string Subject)> Successes
        {
            get
            {
                lock (_gate)
                {
                    return _successes.ToList();
                }
            }
        }

        public IReadOnlyList<string> Subjects
        {
            get
            {
                lock (_gate)
                {
                    return _subjects.ToList();
                }
            }
        }

        public IReadOnlyList<string> HtmlBodies
        {
            get
            {
                lock (_gate)
                {
                    return _htmlBodies.ToList();
                }
            }
        }

        public HashSet<string> FailingSubjects { get; } = [];

        public Task SendAsync(
            AdminEmailRuntimeSettings settings,
            string toEmail,
            string toName,
            string subject,
            string htmlBody,
            CancellationToken cancellationToken = default)
        {
            lock (_gate)
            {
                var fail = FailingSubjects.Any(f => subject.Contains(f, StringComparison.Ordinal));
                _attempts.Add(new Attempt(toEmail, subject, !fail));
                if (fail)
                {
                    throw new InvalidOperationException("smtp failure");
                }

                _successes.Add((toEmail, subject));
                _subjects.Add(subject);
                _htmlBodies.Add(htmlBody);
            }

            return Task.CompletedTask;
        }
    }

    private sealed record Attempt(string ToEmail, string Subject, bool Succeeded);

    private sealed class FakeRecipientResolver : IAdminEmailRecipientResolver
    {
        private readonly IReadOnlyList<AdminEmailRecipient> _recipients;

        public FakeRecipientResolver(IReadOnlyList<AdminEmailRecipient> recipients) => _recipients = recipients;

        public Task<IReadOnlyList<AdminEmailRecipient>> ResolveAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(_recipients);
    }

    /// <summary>Settings stub implementing both the DTO-facing and runtime-facing provider contracts.</summary>
    private sealed class TestSettings : IAdminEmailSettingsProvider, IAdminEmailRuntimeSettingsProvider
    {
        public AdminEmailRuntimeSettings Runtime { get; set; } = new();

        public AdminEmailSendErrorDto? LastSendError { get; private set; }

        public AdminEmailSettingsDto? LastKnown => null;

        public AdminEmailTestResultDto? LastTest => null;

        public Task<AdminEmailRuntimeSettings> GetRuntimeAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(Runtime);

        public Task<AdminEmailSettingsDto> GetSettingsAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<string>> SaveAsync(AdminEmailSettingsUpdateDto dto, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<string> GetEffectiveBaseUrlAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(Runtime.EffectiveBaseUrl);

        public void Invalidate()
        {
        }

        public void RecordTestResult(AdminEmailTestResultDto result)
        {
        }

        public void RecordSendError(string eventKey, string errorType)
        {
            LastSendError = new AdminEmailSendErrorDto
            {
                AtUtc = DateTime.UtcNow,
                EventKey = eventKey,
                ErrorType = errorType,
            };
        }
    }
}
