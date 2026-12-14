using System.Diagnostics;
using DotNetCloud.Core.Server.Supervisor;

namespace DotNetCloud.Core.Server.Tests.Supervisor;

/// <summary>
/// Tests for the dedicated module-host process spawner.
/// </summary>
[TestClass]
public class ModuleProcessSpawnerTests
{
    [TestMethod]
    public void Start_ShellProcessExits_ReturnsZeroExitCode()
    {
        if (!OperatingSystem.IsLinux())
        {
            Assert.Inconclusive("The spawner is verified with a POSIX shell process on Linux.");
        }

        var startInfo = new ProcessStartInfo
        {
            FileName = "/bin/sh",
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        startInfo.ArgumentList.Add("-c");
        startInfo.ArgumentList.Add("exit 0");

        using var process = ModuleProcessSpawner.Start(startInfo);

        Assert.IsTrue(process.WaitForExit(10_000));
        Assert.AreEqual(0, process.ExitCode);
    }

    [TestMethod]
    public void Start_NullStartInfo_ThrowsArgumentNullException()
    {
        Assert.ThrowsExactly<ArgumentNullException>(() => ModuleProcessSpawner.Start(null!));
    }
}
