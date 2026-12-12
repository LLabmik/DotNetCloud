using System.Diagnostics;
using DotNetCloud.Core.Server.Supervisor;

namespace DotNetCloud.Core.Server.Tests.Supervisor;

/// <summary>
/// Tests for the child-process environment allow-list (the core's secrets must not reach a module).
/// </summary>
[TestClass]
public class ModuleChildEnvironmentTests
{
    [TestMethod]
    public void Apply_CoreSecretsInParentEnvironment_AreNotForwarded()
    {
        var secrets = new Dictionary<string, string>
        {
            ["ConnectionStrings__DefaultConnection"] = "Host=db;Username=core;Password=secret",
            ["DOTNETCLOUD_CONFIG_DIR"] = "/opt/dotnetcloud/config",
            ["DOTNETCLOUD_DATA_DIR"] = "/opt/dotnetcloud/data",
        };

        var previous = secrets.Keys.ToDictionary(key => key, Environment.GetEnvironmentVariable);
        try
        {
            foreach (var (name, value) in secrets)
            {
                Environment.SetEnvironmentVariable(name, value);
            }

            var startInfo = new ProcessStartInfo();
            startInfo.Environment["ConnectionStrings__DefaultConnection"] = "inherited";

            ModuleChildEnvironment.Apply(startInfo, new Dictionary<string, string>
            {
                ["DOTNETCLOUD_MODULE_ID"] = "org.example.mod",
            });

            foreach (var name in secrets.Keys)
            {
                Assert.IsFalse(
                    startInfo.Environment.ContainsKey(name),
                    $"Core secret '{name}' must not be inherited by a module host.");
            }

            Assert.AreEqual("org.example.mod", startInfo.Environment["DOTNETCLOUD_MODULE_ID"]);
        }
        finally
        {
            foreach (var (name, value) in previous)
            {
                Environment.SetEnvironmentVariable(name, value);
            }
        }
    }

    [TestMethod]
    public void Apply_ParentHasNoPath_ChildStillHasNoInheritedJunk()
    {
        var startInfo = new ProcessStartInfo();
        startInfo.Environment["SOMETHING_RANDOM"] = "inherited";

        ModuleChildEnvironment.Apply(startInfo, new Dictionary<string, string>());

        Assert.IsFalse(startInfo.Environment.ContainsKey("SOMETHING_RANDOM"));
        Assert.IsFalse(startInfo.Environment.ContainsKey("ConnectionStrings__DefaultConnection"));
    }

    [TestMethod]
    public void Apply_ModuleVariablesAlwaysWin()
    {
        var startInfo = new ProcessStartInfo();
        startInfo.Environment["DOTNETCLOUD_MODULE_ID"] = "inherited";

        ModuleChildEnvironment.Apply(startInfo, new Dictionary<string, string>
        {
            ["DOTNETCLOUD_MODULE_ID"] = "explicit",
        });

        Assert.AreEqual("explicit", startInfo.Environment["DOTNETCLOUD_MODULE_ID"]);
    }

    [TestMethod]
    public void Apply_ModuleSectionVariables_AreForwardedOnlyToThatModule()
    {
        // The Files host needs Files__Collabora__* (it only exists in /etc/dotnetcloud/env);
        // no other module may see it.
        const string name = "Files__Collabora__ServerUrl";
        var previous = Environment.GetEnvironmentVariable(name);
        try
        {
            Environment.SetEnvironmentVariable(name, "https://collabora.example");

            var files = new ProcessStartInfo();
            ModuleChildEnvironment.Apply(
                files, new Dictionary<string, string>(), "dotnetcloud.files");
            Assert.AreEqual("https://collabora.example", files.Environment[name]);

            var chat = new ProcessStartInfo();
            ModuleChildEnvironment.Apply(
                chat, new Dictionary<string, string>(), "dotnetcloud.chat");
            Assert.IsFalse(
                chat.Environment.ContainsKey(name),
                "Another module must not inherit the Files configuration section.");
        }
        finally
        {
            Environment.SetEnvironmentVariable(name, previous);
        }
    }

    [TestMethod]
    [DataRow("dotnetcloud.files", "Files__")]
    [DataRow("net.llabmik.whiteboard", "Whiteboard__")]
    public void GetModuleConfigPrefix_UsesTheLastIdSegment(string moduleId, string expected)
    {
        Assert.AreEqual(expected, ModuleChildEnvironment.GetModuleConfigPrefix(moduleId));
    }
}
