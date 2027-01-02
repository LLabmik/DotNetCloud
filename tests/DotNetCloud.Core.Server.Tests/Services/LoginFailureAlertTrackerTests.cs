using DotNetCloud.Core.DTOs;
using DotNetCloud.Core.Server.Services;
using DotNetCloud.Core.Services;
using Moq;

namespace DotNetCloud.Core.Server.Tests.Services;

/// <summary>
/// Tests for <see cref="LoginFailureAlertTracker"/>.
/// </summary>
[TestClass]
public sealed class LoginFailureAlertTrackerTests
{
    private static readonly DateTimeOffset Start = new(2027, 1, 1, 12, 0, 0, TimeSpan.Zero);

    private ManualTimeProvider _time = null!;
    private Mock<IAdminEmailDispatcher> _dispatcher = null!;
    private LoginFailureAlertTracker _tracker = null!;

    [TestInitialize]
    public void Setup()
    {
        _time = new ManualTimeProvider(Start);
        _dispatcher = new Mock<IAdminEmailDispatcher>();
        _dispatcher
            .Setup(d => d.EnqueueAsync(It.IsAny<AdminEmailEvent>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        _tracker = new LoginFailureAlertTracker(_dispatcher.Object, _time);
    }

    [TestMethod]
    public void BelowThreshold_DoesNotAlert()
    {
        for (var i = 0; i < LoginFailureAlertTracker.FailureThreshold - 1; i++)
        {
            _tracker.RecordFailure("alice");
        }

        _dispatcher.Verify(
            d => d.EnqueueAsync(It.IsAny<AdminEmailEvent>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [TestMethod]
    public void ThresholdReached_EnqueuesOneBurstySecurityEvent()
    {
        for (var i = 0; i < LoginFailureAlertTracker.FailureThreshold; i++)
        {
            _tracker.RecordFailure("alice");
        }

        _dispatcher.Verify(
            d => d.EnqueueAsync(
                It.Is<AdminEmailEvent>(e =>
                    e.EventKey == AdminEmailEventKeys.LoginFailures
                    && e.Group == AdminEmailGroup.Security
                    && e.IsBursty
                    && e.Summary.Contains(LoginFailureAlertTracker.FailureThreshold.ToString(), StringComparison.Ordinal)),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [TestMethod]
    public void FailuresOutsideTheWindow_AreNotCounted()
    {
        for (var i = 0; i < LoginFailureAlertTracker.FailureThreshold - 1; i++)
        {
            _tracker.RecordFailure("alice");
        }

        _time.Advance(LoginFailureAlertTracker.FailureWindow.Add(TimeSpan.FromMinutes(1)));
        _tracker.RecordFailure("alice");

        _dispatcher.Verify(
            d => d.EnqueueAsync(It.IsAny<AdminEmailEvent>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [TestMethod]
    public async Task SecondBurst_WithinCooldown_DoesNotAlertAgain()
    {
        for (var i = 0; i < LoginFailureAlertTracker.FailureThreshold; i++)
        {
            _tracker.RecordFailure("alice");
        }

        // Another full burst immediately afterwards must be suppressed by the cooldown.
        for (var i = 0; i < LoginFailureAlertTracker.FailureThreshold; i++)
        {
            _tracker.RecordFailure("alice");
        }

        await Task.Delay(50);

        _dispatcher.Verify(
            d => d.EnqueueAsync(It.IsAny<AdminEmailEvent>(), It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [TestMethod]
    public void LongAttackerSuppliedUsername_IsTruncatedInTheEmail()
    {
        var username = new string('x', 200);
        for (var i = 0; i < LoginFailureAlertTracker.FailureThreshold; i++)
        {
            _tracker.RecordFailure(username);
        }

        _dispatcher.Verify(
            d => d.EnqueueAsync(
                It.Is<AdminEmailEvent>(e =>
                    e.DetailRows != null
                    && e.DetailRows.Any(r => r.Label == "Last attempted username" && r.Value.Length <= 65)),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }
}
