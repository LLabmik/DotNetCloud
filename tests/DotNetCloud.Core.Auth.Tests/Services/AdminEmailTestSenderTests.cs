using DotNetCloud.Core.Auth.Configuration;
using DotNetCloud.Core.Auth.Services;
using DotNetCloud.Core.DTOs;
using DotNetCloud.Core.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace DotNetCloud.Core.Auth.Tests.Services;

/// <summary>
/// Tests for <see cref="AdminEmailTestSender"/>.
/// </summary>
[TestClass]
public class AdminEmailTestSenderTests
{
    private StubRuntimeSettingsProvider _runtime = null!;
    private Mock<IAdminEmailSettingsProvider> _status = null!;
    private FakeTransport _transport = null!;
    private MutableTimeProvider _time = null!;
    private AdminEmailTestSender _sender = null!;

    [TestInitialize]
    public void Setup()
    {
        _runtime = new StubRuntimeSettingsProvider();
        _status = new Mock<IAdminEmailSettingsProvider>();
        _transport = new FakeTransport();
        _time = new MutableTimeProvider(new DateTimeOffset(2027, 1, 1, 12, 0, 0, TimeSpan.Zero));

        _sender = new AdminEmailTestSender(
            _runtime,
            _status.Object,
            _transport,
            new AdminEmailTemplateRenderer(),
            configuration: null,
            _time,
            NullLogger<AdminEmailTestSender>.Instance);
    }

    [TestMethod]
    public async Task SendTestAsync_WhenConfigured_SendsOnceAndRecordsResult()
    {
        var adminId = Guid.CreateVersion7();
        AdminEmailTestResultDto? recorded = null;
        _status
            .Setup(s => s.RecordTestResult(It.IsAny<AdminEmailTestResultDto>()))
            .Callback<AdminEmailTestResultDto>(r => recorded = r);

        var result = await _sender.SendTestAsync(adminId, "admin@example.com");

        Assert.IsTrue(result.Success);
        Assert.AreEqual(1, _transport.Calls.Count);
        Assert.AreEqual("admin@example.com", _transport.Calls[0].ToEmail);
        Assert.IsNotNull(recorded);
        Assert.IsTrue(recorded!.Success);
    }

    [TestMethod]
    public async Task SendTestAsync_SecondCallWithinOneMinute_IsRateLimited()
    {
        var adminId = Guid.CreateVersion7();

        await _sender.SendTestAsync(adminId, "admin@example.com");
        var second = await _sender.SendTestAsync(adminId, "admin@example.com");

        Assert.IsTrue(second.RateLimited);
        Assert.IsFalse(second.Success);
        Assert.AreEqual(1, _transport.Calls.Count);
    }

    [TestMethod]
    public async Task SendTestAsync_AfterOneMinute_IsAllowedAgain()
    {
        var adminId = Guid.CreateVersion7();

        await _sender.SendTestAsync(adminId, "admin@example.com");
        _time.Now = _time.Now.AddMinutes(1);
        var second = await _sender.SendTestAsync(adminId, "admin@example.com");

        Assert.IsFalse(second.RateLimited);
        Assert.IsTrue(second.Success);
        Assert.AreEqual(2, _transport.Calls.Count);
    }

    [TestMethod]
    public async Task SendTestAsync_RateLimitIsPerAdministrator()
    {
        await _sender.SendTestAsync(Guid.CreateVersion7(), "a@example.com");
        var other = await _sender.SendTestAsync(Guid.CreateVersion7(), "b@example.com");

        Assert.IsFalse(other.RateLimited);
        Assert.AreEqual(2, _transport.Calls.Count);
    }

    [TestMethod]
    public async Task SendTestAsync_WhenTransportFails_ReturnsFailureResult()
    {
        _transport.Throw = new InvalidOperationException("smtp down");

        var result = await _sender.SendTestAsync(Guid.CreateVersion7(), "admin@example.com");

        Assert.IsFalse(result.Success);
        StringAssert.Contains(result.Message, "InvalidOperationException");
    }

    [TestMethod]
    public async Task SendTestAsync_WhenTransportTimesOut_ReturnsTimeoutMessageWithoutErrorPrefix()
    {
        _transport.Throw = new TimeoutException("The SMTP server did not respond within 10 seconds.");

        var result = await _sender.SendTestAsync(Guid.CreateVersion7(), "admin@example.com");

        Assert.IsFalse(result.Success);
        Assert.AreEqual("The SMTP server did not respond within 10 seconds.", result.Message);
    }

    [TestMethod]
    public async Task SendTestAsync_WhenNotConfigured_DoesNotCallTransport()
    {
        _runtime.Current = new AdminEmailRuntimeSettings(); // IsConfigured = false

        var result = await _sender.SendTestAsync(Guid.CreateVersion7(), "admin@example.com");

        Assert.IsFalse(result.Success);
        Assert.AreEqual(0, _transport.Calls.Count);
    }

    [TestMethod]
    public async Task SendTestAsync_WhenRelayLimitReached_ReturnsFailureWithoutCallingTransport()
    {
        var relays = new FakeRelayCounter { Allow = false, NextFreeAt = _time.Now.AddHours(3) };
        var sender = CreateSender(relays);

        var result = await sender.SendTestAsync(Guid.CreateVersion7(), "admin@example.com");

        Assert.IsFalse(result.Success);
        StringAssert.Contains(result.Message, "relay limit");
        Assert.AreEqual(0, _transport.Calls.Count);
        Assert.AreEqual(0, relays.Reserved);
    }

    [TestMethod]
    public async Task SendTestAsync_WhenTransportFails_ReleasesTheRelayReservation()
    {
        var relays = new FakeRelayCounter();
        var sender = CreateSender(relays);
        _transport.Throw = new InvalidOperationException("smtp down");

        var result = await sender.SendTestAsync(Guid.CreateVersion7(), "admin@example.com");

        Assert.IsFalse(result.Success);
        Assert.AreEqual(1, relays.Reserved);
        Assert.AreEqual(1, relays.Released);
    }

    [TestMethod]
    public async Task SendTestAsync_WhenCancelled_ReleasesTheRelayReservation()
    {
        var relays = new FakeRelayCounter();
        var sender = CreateSender(relays);
        _transport.Throw = new OperationCanceledException();

        try
        {
            await sender.SendTestAsync(Guid.CreateVersion7(), "admin@example.com");
            Assert.Fail("Expected OperationCanceledException");
        }
        catch (OperationCanceledException)
        {
            // expected
        }

        Assert.AreEqual(1, relays.Reserved);
        Assert.AreEqual(1, relays.Released);
        Assert.AreEqual(0, relays.Committed);
    }

    [TestMethod]
    public async Task SendTestAsync_WhenSuccessful_CommitsTheRelayReservation()
    {
        var relays = new FakeRelayCounter();
        var sender = CreateSender(relays);

        var result = await sender.SendTestAsync(Guid.CreateVersion7(), "admin@example.com");

        Assert.IsTrue(result.Success);
        Assert.AreEqual(1, relays.Reserved);
        Assert.AreEqual(1, relays.Committed);
        Assert.AreEqual(0, relays.Released);
    }

    private AdminEmailTestSender CreateSender(IAdminEmailRelayCounter relays) =>
        new(
            _runtime,
            _status.Object,
            _transport,
            new AdminEmailTemplateRenderer(),
            configuration: null,
            _time,
            NullLogger<AdminEmailTestSender>.Instance,
            relays);

    private sealed class FakeRelayCounter : IAdminEmailRelayCounter
    {
        public bool Allow { get; set; } = true;

        public DateTimeOffset? NextFreeAt { get; set; }

        public int Reserved { get; private set; }

        public int Committed { get; private set; }

        public int Released { get; private set; }

        public Task<AdminEmailRelayUsage> GetUsageAsync(int dailyLimit, CancellationToken cancellationToken = default) =>
            Task.FromResult(new AdminEmailRelayUsage(Reserved - Released, NextFreeAt));

        public Task<IAdminEmailRelayReservation?> TryReserveAsync(int dailyLimit, CancellationToken cancellationToken = default)
        {
            if (!Allow)
            {
                return Task.FromResult<IAdminEmailRelayReservation?>(null);
            }

            Reserved++;
            return Task.FromResult<IAdminEmailRelayReservation?>(new Reservation(this));
        }

        private sealed class Reservation : IAdminEmailRelayReservation
        {
            private readonly FakeRelayCounter _owner;
            private bool _resolved;

            public Reservation(FakeRelayCounter owner) => _owner = owner;

            public DateTimeOffset ReservedAt => DateTimeOffset.UtcNow;

            public Task CommitAsync(CancellationToken cancellationToken = default)
            {
                if (!_resolved)
                {
                    _resolved = true;
                    _owner.Committed++;
                }

                return Task.CompletedTask;
            }

            public Task ReleaseAsync(CancellationToken cancellationToken = default)
            {
                if (!_resolved)
                {
                    _resolved = true;
                    _owner.Released++;
                }

                return Task.CompletedTask;
            }
        }
    }

    private sealed class StubRuntimeSettingsProvider : IAdminEmailRuntimeSettingsProvider
    {
        public AdminEmailRuntimeSettings Current { get; set; } = new()
        {
            Host = "smtp.example.com",
            Port = 587,
            Security = "StartTls",
            FromAddress = "cloud@example.com",
            IsConfigured = true,
        };

        public Task<AdminEmailRuntimeSettings> GetRuntimeAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(Current);
    }

    private sealed class FakeTransport : IAdminEmailTransport
    {
        public List<(string ToEmail, string Subject)> Calls { get; } = [];

        public Exception? Throw { get; set; }

        public Task SendAsync(
            AdminEmailRuntimeSettings settings,
            string toEmail,
            string toName,
            string subject,
            string htmlBody,
            CancellationToken cancellationToken = default)
        {
            if (Throw is not null)
            {
                throw Throw;
            }

            Calls.Add((toEmail, subject));
            return Task.CompletedTask;
        }
    }

    private sealed class MutableTimeProvider : TimeProvider
    {
        public MutableTimeProvider(DateTimeOffset now) => Now = now;

        public DateTimeOffset Now { get; set; }

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
