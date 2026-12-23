using DotNetCloud.Core.Modules;
using DotNetCloud.Core.Server.Configuration;
using Microsoft.Extensions.Configuration;

namespace DotNetCloud.Core.Server.Tests.Configuration;

/// <summary>
/// Tests for resolving the configured module selection (<c>enabledModules</c>) into the initial
/// registry status of newly discovered modules.
/// </summary>
[TestClass]
public class ModuleSelectionConfigurationTests
{
    private static IConfiguration Configuration(params string[] enabledModules)
    {
        var values = new Dictionary<string, string?>();
        for (var i = 0; i < enabledModules.Length; i++)
        {
            values[$"enabledModules:{i}"] = enabledModules[i];
        }

        return new ConfigurationBuilder().AddInMemoryCollection(values).Build();
    }

    [TestMethod]
    public void FromConfiguration_ConfiguredArray_ReturnsSelection()
    {
        var selection = ModuleSelectionConfiguration.FromConfiguration(
            Configuration("dotnetcloud.files", "dotnetcloud.tracks"));

        Assert.IsNotNull(selection);
        Assert.AreEqual(2, selection.Count);
        Assert.IsTrue(selection.Contains("DOTNETCLOUD.TRACKS"));
    }

    [TestMethod]
    public void FromConfiguration_NoSelection_ReturnsNull()
    {
        Assert.IsNull(ModuleSelectionConfiguration.FromConfiguration(null));
        Assert.IsNull(ModuleSelectionConfiguration.FromConfiguration(Configuration()));
        Assert.IsNull(ModuleSelectionConfiguration.FromConfiguration(Configuration("  ", "")));
    }

    [TestMethod]
    public void GetInitialStatus_UnselectedOptionalModule_IsDisabled()
    {
        var selection = ModuleSelectionConfiguration.FromIds(["dotnetcloud.files"]);

        var status = ModuleSelectionConfiguration.GetInitialStatus("dotnetcloud.ai", isRequired: false, selection);

        Assert.AreEqual(ModuleInstallStatus.Disabled, status);
    }

    [TestMethod]
    public void GetInitialStatus_SelectedOptionalModule_IsEnabled()
    {
        var selection = ModuleSelectionConfiguration.FromIds(["dotnetcloud.tracks"]);

        var status = ModuleSelectionConfiguration.GetInitialStatus("dotnetcloud.tracks", isRequired: false, selection);

        Assert.AreEqual(ModuleInstallStatus.Enabled, status);
    }

    [TestMethod]
    public void GetInitialStatus_RequiredModuleOutsideSelection_IsEnabled()
    {
        var selection = ModuleSelectionConfiguration.FromIds(["dotnetcloud.tracks"]);

        var status = ModuleSelectionConfiguration.GetInitialStatus("dotnetcloud.files", isRequired: true, selection);

        Assert.AreEqual(ModuleInstallStatus.Enabled, status);
    }

    [TestMethod]
    public void GetInitialStatus_NoSelection_IsEnabled()
    {
        Assert.AreEqual(
            ModuleInstallStatus.Enabled,
            ModuleSelectionConfiguration.GetInitialStatus("dotnetcloud.ai", isRequired: false, selection: null));
    }

    [TestMethod]
    public void GetInitialStatus_BlankModuleId_Throws()
    {
        Assert.ThrowsExactly<ArgumentException>(
            () => ModuleSelectionConfiguration.GetInitialStatus("  ", isRequired: false, selection: null));
    }
}
