using DotNetCloud.Core.Server.AdminCli;

namespace DotNetCloud.Core.Server.Tests.AdminCli;

[TestClass]
public sealed class AdminCliEnvironmentTests
{
    [TestMethod]
    public void GetAvailability_Disabled_ReturnsDisabledState()
    {
        var options = new AdminCliOptions { Enabled = false };

        var availability = AdminCliEnvironment.GetAvailability(options);

        Assert.IsFalse(availability.Enabled);
        Assert.IsFalse(availability.Available);
        Assert.IsNotNull(availability.Reason);
    }

    [TestMethod]
    public void ResolveCliPath_NonExistentPath_ReturnsNull()
    {
        var options = new AdminCliOptions
        {
            CliPath = Path.Combine(Path.GetTempPath(), "missing-dncc-" + Guid.NewGuid().ToString("N"))
        };

        Assert.IsNull(AdminCliEnvironment.ResolveCliPath(options));
    }

    [TestMethod]
    public void ResolveCliPath_ExecutableFile_ReturnsFullPath()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Inconclusive("POSIX executable permission check is Unix-specific.");
            return;
        }

        var path = Path.Combine(Path.GetTempPath(), "dncc-cli-" + Guid.NewGuid().ToString("N"));
        try
        {
            File.WriteAllText(path, "#!/bin/sh\nexit 0\n");
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

            var resolved = AdminCliEnvironment.ResolveCliPath(new AdminCliOptions { CliPath = path });

            Assert.AreEqual(Path.GetFullPath(path), resolved);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [TestMethod]
    public void CreateStartInfo_PassesArgumentsWithoutShellAndSetsEnv()
    {
        // Absolute paths built for the running OS: Windows normalises '/' to '\' in
        // Path.GetDirectoryName, so POSIX literals would not round-trip there.
        var installDir = Path.Combine(Path.GetTempPath(), "dotnetcloud-install");
        var cliPath = Path.Combine(installDir, OperatingSystem.IsWindows() ? "dotnetcloud.exe" : "dotnetcloud");
        var configDir = Path.Combine(Path.GetTempPath(), "custom-config");
        var options = new AdminCliOptions { ConfigDir = configDir };
        var startInfo = AdminCliEnvironment.CreateStartInfo(
            cliPath,
            ["module", "list"],
            options,
            out var workingDirectory);

        Assert.IsFalse(startInfo.UseShellExecute);
        Assert.IsTrue(startInfo.RedirectStandardInput);
        Assert.IsTrue(startInfo.RedirectStandardOutput);
        Assert.IsTrue(startInfo.RedirectStandardError);
        Assert.AreEqual(installDir, workingDirectory);
        Assert.AreEqual("1", startInfo.Environment["DOTNETCLOUD_NO_SUDO"]);
        Assert.AreEqual("1", startInfo.Environment["DOTNETCLOUD_FORCE_COLOR"]);
        Assert.AreEqual(configDir, startInfo.Environment["DOTNETCLOUD_CONFIG_DIR"]);
        CollectionAssert.AreEqual(
            new[] { "--config-dir", configDir, "module", "list" },
            startInfo.ArgumentList.ToArray());
    }

    [TestMethod]
    public void CreateStartInfo_NoConfigDirConfigured_DoesNotAddConfigDirArgument()
    {
        var options = new AdminCliOptions();
        var startInfo = AdminCliEnvironment.CreateStartInfo(
            "/opt/dotnetcloud/dotnetcloud",
            ["version"],
            options,
            out _);

        CollectionAssert.AreEqual(new[] { "version" }, startInfo.ArgumentList.ToArray());
    }
}
