using DotNetCloud.Core.DTOs;
using DotNetCloud.Core.Server.Services;
using DotNetCloud.Core.Services;
using Moq;

namespace DotNetCloud.Core.Server.Tests.Services;

/// <summary>
/// Tests for <see cref="ModuleRevocationAlertTracker"/>.
/// </summary>
[TestClass]
public sealed class ModuleRevocationAlertTrackerTests
{
    private static readonly DateTimeOffset Start = new(2027, 1, 1, 12, 0, 0, TimeSpan.Zero);

    private ManualTimeProvider _time = null!;
    private Mock<IAdminEmailDispatcher> _dispatcher = null!;
    private ModuleRevocationAlertTracker _tracker = null!;

    [TestInitialize]
    public void Setup()
    {
        _time = new ManualTimeProvider(Start);
        _dispatcher = new Mock<IAdminEmailDispatcher>();
        _dispatcher
            .Setup(d => d.EnqueueAsync(It.IsAny<AdminEmailEvent>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        _tracker = new ModuleRevocationAlertTracker(_dispatcher.Object, _time);
    }

    private static ModuleRevocationWarningDto Warning(string moduleId = "dotnetcloud.email", string severity = "security") => new()
    {
        ModuleId = moduleId,
        InstalledVersion = "1.2.3",
        Severity = severity,
        Reason = "withdrawn",
        AvailableVersion = "1.2.4",
    };

    [TestMethod]
    public void Observe_EmptyList_DoesNotAlert()
    {
        _tracker.Observe([]);

        _dispatcher.Verify(
            d => d.EnqueueAsync(It.IsAny<AdminEmailEvent>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [TestMethod]
    public void Observe_NewWarning_EnqueuesOneModulesEvent()
    {
        _tracker.Observe([Warning()]);

        _dispatcher.Verify(
            d => d.EnqueueAsync(
                It.Is<AdminEmailEvent>(e =>
                    e.EventKey == AdminEmailEventKeys.ModuleRevocationWarning
                    && e.Group == AdminEmailGroup.Modules
                    && e.DetailRows != null
                    && e.DetailRows.Any(r => r.Label == "dotnetcloud.email")),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [TestMethod]
    public void Observe_SameWarningAgainWithinTheWindow_DoesNotAlertAgain()
    {
        _tracker.Observe([Warning()]);
        _tracker.Observe([Warning()]);

        _dispatcher.Verify(
            d => d.EnqueueAsync(It.IsAny<AdminEmailEvent>(), It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [TestMethod]
    public void Observe_AfterTheRepeatWindow_AlertsAgain()
    {
        _tracker.Observe([Warning()]);
        _time.Advance(ModuleRevocationAlertTracker.RepeatWindow.Add(TimeSpan.FromMinutes(1)));
        _tracker.Observe([Warning()]);

        _dispatcher.Verify(
            d => d.EnqueueAsync(It.IsAny<AdminEmailEvent>(), It.IsAny<CancellationToken>()),
            Times.Exactly(2));
    }

    [TestMethod]
    public void Observe_ExpiredSignatures_ArePruned_SoTheMapDoesNotGrow()
    {
        _tracker.Observe([Warning(moduleId: "mod.a")]);
        Assert.AreEqual(1, _tracker.TrackedSignatureCount);

        _time.Advance(ModuleRevocationAlertTracker.RepeatWindow.Add(TimeSpan.FromMinutes(1)));
        _tracker.Observe([Warning(moduleId: "mod.b")]);

        Assert.AreEqual(1, _tracker.TrackedSignatureCount);
    }

    [TestMethod]
    public void Observe_NewSignatureForSameModule_Alerts()
    {
        _tracker.Observe([Warning(severity: "deprecation")]);
        _tracker.Observe([Warning(severity: "security")]);

        _dispatcher.Verify(
            d => d.EnqueueAsync(It.IsAny<AdminEmailEvent>(), It.IsAny<CancellationToken>()),
            Times.Exactly(2));
    }
}
