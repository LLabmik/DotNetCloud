using DotNetCloud.CLI.Infrastructure;

namespace DotNetCloud.CLI.Tests.Infrastructure;

/// <summary>
/// Covers how one readiness observation is classified during a dev deploy's start wait.
/// </summary>
[TestClass]
public class ReadinessModuleDevProcessControlTests
{
    [TestMethod]
    public void Observe_Healthy_ReportsSuccess()
    {
        Assert.AreEqual(
            ReadinessModuleDevProcessControl.ModuleObservation.Healthy,
            ReadinessModuleDevProcessControl.Observe("Healthy", "Running"));
    }

    [TestMethod]
    public void Observe_Stopped_KeepsWaitingForTheSupervisorToReconcile()
    {
        // The deploy writes 'Enabled' and the supervisor applies it on its reconcile interval, so the
        // first observation of a freshly enabled module is routinely Stopped. Failing on it made
        // every deploy that actually changed the build report a failure the module recovered from.
        Assert.AreEqual(
            ReadinessModuleDevProcessControl.ModuleObservation.KeepWaiting,
            ReadinessModuleDevProcessControl.Observe("Unhealthy", "Stopped"));
    }

    [TestMethod]
    public void Observe_Starting_KeepsWaiting()
    {
        Assert.AreEqual(
            ReadinessModuleDevProcessControl.ModuleObservation.KeepWaiting,
            ReadinessModuleDevProcessControl.Observe("Degraded", "Starting"));
    }

    [TestMethod]
    public void Observe_UnhealthyButRunning_KeepsWaitingForTheHealthCheckToSettle()
    {
        Assert.AreEqual(
            ReadinessModuleDevProcessControl.ModuleObservation.KeepWaiting,
            ReadinessModuleDevProcessControl.Observe("Unhealthy", "Running"));
    }

    [TestMethod]
    public void Observe_Crashed_ReportsFailure()
    {
        Assert.AreEqual(
            ReadinessModuleDevProcessControl.ModuleObservation.Failed,
            ReadinessModuleDevProcessControl.Observe("Unhealthy", "Crashed"));
    }

    [TestMethod]
    public void Observe_Failed_ReportsFailure()
    {
        Assert.AreEqual(
            ReadinessModuleDevProcessControl.ModuleObservation.Failed,
            ReadinessModuleDevProcessControl.Observe("Unhealthy", "Failed"));
    }
}
