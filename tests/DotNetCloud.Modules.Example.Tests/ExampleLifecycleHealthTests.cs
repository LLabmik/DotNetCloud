using DotNetCloud.Core.Grpc.Lifecycle;
using DotNetCloud.Modules.Example.Host.Services;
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
    public void ToHealthCheckResponse_HealthyReport_ReportsHealthyWithTheCheckCount()
    {
        var response = ExampleLifecycleService.ToHealthCheckResponse(
            Report(("example_module", HostHealthStatus.Healthy, "Example module is running")),
            "dotnetcloud.example",
            "1.1.0",
            "Example module");

        Assert.AreEqual(HealthStatus.Healthy, response.Status);
        StringAssert.Contains(response.Description, "1 check(s)");
        Assert.AreEqual("dotnetcloud.example", response.Metadata["module_id"]);
        Assert.AreEqual("1.1.0", response.Metadata["version"]);
    }

    [TestMethod]
    public void ToHealthCheckResponse_UnhealthyCheck_ReportsUnhealthyAndNamesIt()
    {
        var response = ExampleLifecycleService.ToHealthCheckResponse(
            Report(
                ("example_module", HostHealthStatus.Unhealthy, "Example module database is unreachable."),
                ("other", HostHealthStatus.Healthy, "fine")),
            "dotnetcloud.example",
            "1.1.0",
            "Example module");

        Assert.AreEqual(HealthStatus.Unhealthy, response.Status);
        StringAssert.Contains(response.Description, "example_module");
        StringAssert.Contains(response.Description, "unreachable");
        Assert.IsFalse(
            response.Description.Contains("other", StringComparison.Ordinal),
            "a healthy check must not be reported as the reason");
    }

    [TestMethod]
    public void ToHealthCheckResponse_DegradedCheck_ReportsDegraded()
    {
        var response = ExampleLifecycleService.ToHealthCheckResponse(
            Report(("example_module", HostHealthStatus.Degraded, "slow")),
            "dotnetcloud.example",
            "1.1.0",
            "Example module");

        Assert.AreEqual(HealthStatus.Degraded, response.Status);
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
