using System.Runtime.InteropServices;
using DotNetCloud.Core.Grpc;
using Microsoft.AspNetCore.Builder;

namespace DotNetCloud.Core.Server.Tests.Grpc;

/// <summary>
/// Regression tests for <see cref="ModuleGrpcEndpointBinding.ConfigureModuleGrpcEndpoint"/>.
/// </summary>
/// <remarks>
/// In-process hosts (unit/integration tests via <c>WebApplicationFactory</c>, a developer run) share
/// the runner's process. Arming <c>PR_SET_PDEATHSIG</c> there makes the kernel deliver SIGTERM to the
/// whole test host as soon as the thread that spawned it exits, which stopped every module host and
/// cascaded into <c>ObjectDisposedException</c> failures across the suite. Only a supervisor-launched
/// host may arm the watch.
/// </remarks>
[TestClass]
[DoNotParallelize]
public class ModuleGrpcEndpointBindingTests
{
    private const int PrGetPdeathsig = 2;

    [DllImport("libc", SetLastError = true)]
    private static extern int prctl(int option, ref int arg2, nint arg3, nint arg4, nint arg5);

    /// <summary>
    /// A host started without the supervisor-issued endpoint variable must not change the process's
    /// parent-death signal.
    /// </summary>
    [TestMethod]
    public void ConfigureModuleGrpcEndpoint_NoSupervisorEndpoint_DoesNotArmParentDeathSignal()
    {
        if (!OperatingSystem.IsLinux())
        {
            Assert.Inconclusive("PR_SET_PDEATHSIG is Linux-only.");
        }

        var previous = Environment.GetEnvironmentVariable(ModuleGrpcEndpointBinding.GrpcEndpointVariable);
        try
        {
            Environment.SetEnvironmentVariable(ModuleGrpcEndpointBinding.GrpcEndpointVariable, null);

            var builder = WebApplication.CreateSlimBuilder();
            var endpoint = builder.ConfigureModuleGrpcEndpoint();

            Assert.IsNull(endpoint, "An unset endpoint variable means the host was not launched by the supervisor.");
            Assert.AreEqual(0, ReadParentDeathSignal(),
                "PR_SET_PDEATHSIG must stay disarmed outside the supervisor: it would SIGTERM the shared test host.");
        }
        finally
        {
            Environment.SetEnvironmentVariable(ModuleGrpcEndpointBinding.GrpcEndpointVariable, previous);
        }
    }

    private static int ReadParentDeathSignal()
    {
        var signal = -1;
        Assert.AreEqual(0, prctl(PrGetPdeathsig, ref signal, 0, 0, 0),
            "prctl(PR_GET_PDEATHSIG) must succeed.");
        return signal;
    }
}
