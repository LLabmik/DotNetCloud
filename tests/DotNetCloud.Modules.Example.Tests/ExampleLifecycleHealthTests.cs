using DotNetCloud.Core.Grpc;
using DotNetCloud.Core.Grpc.Lifecycle;
using HealthReport = Microsoft.Extensions.Diagnostics.HealthChecks.HealthReport;
using HealthReportEntry = Microsoft.Extensions.Diagnostics.HealthChecks.HealthReportEntry;
using HostHealthStatus = Microsoft.Extensions.Diagnostics.HealthChecks.HealthStatus;

namespace DotNetCloud.Modules.Example.Tests;

/// <summary>
/// Covers the health answer the module host gives the supervisor and <c>module dev</c>.
/// </summary>
/// <remarks>
/// The host used to answer a constant <c>Healthy</c> here, which made the supervisor's aggregate
/// blind: <c>/health/ready</c> reported every module healthy while a module's database was
/// unreachable, and a dev deploy could never fail its health gate. The response is now derived from
/// the host's own registered health checks.
/// </remarks>
[TestClass]
public class ExampleLifecycleHealthTests
{
    [TestMethod]
    public void MapHealthStatus_HealthyReport_ReportsHealthy()
    {
        var report = Report(("example_module", HostHealthStatus.Healthy, "Example module is running"));

        Assert.AreEqual(HealthStatus.Healthy, TrackedModuleLifecycleBase.MapHealthStatus(report));
        StringAssert.Contains(TrackedModuleLifecycleBase.DescribeHealth(report, "dotnetcloud.example"), "1 check(s)");
    }

    [TestMethod]
    public void DescribeHealth_UnhealthyCheck_NamesItAndNotTheHealthyOnes()
    {
        var report = Report(
            ("example_module", HostHealthStatus.Unhealthy, "Example module database is unreachable."),
            ("other", HostHealthStatus.Healthy, "fine"));

        Assert.AreEqual(HealthStatus.Unhealthy, TrackedModuleLifecycleBase.MapHealthStatus(report));
        var description = TrackedModuleLifecycleBase.DescribeHealth(report, "dotnetcloud.example");
        StringAssert.Contains(description, "example_module");
        StringAssert.Contains(description, "unreachable");
        Assert.IsFalse(
            description.Contains("other", StringComparison.Ordinal),
            "a healthy check must not be reported as the reason");
    }

    [TestMethod]
    public void MapHealthStatus_DegradedCheck_ReportsDegraded()
    {
        var report = Report(("example_module", HostHealthStatus.Degraded, "slow"));

        Assert.AreEqual(HealthStatus.Degraded, TrackedModuleLifecycleBase.MapHealthStatus(report));
    }

    private static HealthReport Report(params (string Name, HostHealthStatus Status, string? Description)[] entries)
    {
        var reportEntries = entries.ToDictionary(
            entry => entry.Name,
            entry => new HealthReportEntry(entry.Status, entry.Description, TimeSpan.Zero, exception: null, data: null));

        var status = reportEntries.Values.Any(entry => entry.Status == HostHealthStatus.Unhealthy)
            ? HostHealthStatus.Unhealthy
            : reportEntries.Values.Any(entry => entry.Status == HostHealthStatus.Degraded)
                ? HostHealthStatus.Degraded
                : HostHealthStatus.Healthy;

        return new HealthReport(reportEntries, status, TimeSpan.Zero);
    }
}
