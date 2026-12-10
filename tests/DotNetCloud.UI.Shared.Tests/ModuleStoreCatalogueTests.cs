using DotNetCloud.Core.DTOs;
using DotNetCloud.UI.Shared.Services;

namespace DotNetCloud.UI.Shared.Tests;

/// <summary>
/// Unit tests for <see cref="ModuleStoreCatalogue"/>, which collapses the flattened store catalogue
/// into one admin store row per module.
/// </summary>
[TestClass]
public class ModuleStoreCatalogueTests
{
    /// <summary>Versions are exposed newest first, using semver order rather than string order.</summary>
    [TestMethod]
    public void GroupByModule_WhenModuleListsSeveralVersions_ExposesNewestFirst()
    {
        var packages = new[]
        {
            Package("files", "Files", "1.9.0"),
            Package("files", "Files", "1.10.0"),
            Package("files", "Files", "1.2.0"),
        };

        var entries = ModuleStoreCatalogue.GroupByModule(packages);

        Assert.AreEqual(1, entries.Count);
        Assert.AreEqual("1.10.0", entries[0].Display.Version);
        CollectionAssert.AreEqual(
            new[] { "1.10.0", "1.9.0", "1.2.0" },
            entries[0].Versions.Select(version => version.Version).ToArray());
        Assert.IsTrue(entries[0].HasOtherVersions);
    }

    /// <summary>The version already shown in the collapsed row must not repeat in the expanded list.</summary>
    [TestMethod]
    public void GroupByModule_WhenVersionListIsExpanded_ExcludesTheDisplayedVersion()
    {
        var packages = new[]
        {
            Package("ai", "AI Assistant", "2.0.4"),
            Package("ai", "AI Assistant", "2.0.3"),
            Package("ai", "AI Assistant", "2.0.0"),
        };

        var entry = ModuleStoreCatalogue.GroupByModule(packages).Single();

        Assert.AreEqual("2.0.4", entry.Display.Version);
        CollectionAssert.AreEqual(
            new[] { "2.0.3", "2.0.0" },
            entry.OtherVersions.Select(version => version.Version).ToArray());
        Assert.AreEqual(2, entry.OtherVersions.Count);
    }

    /// <summary>A module listed once collapses to a single entry with nothing left to expand.</summary>
    [TestMethod]
    public void GroupByModule_WhenModuleListsOneVersion_ReportsNoOtherVersions()
    {
        var entries = ModuleStoreCatalogue.GroupByModule([Package("notes", "Notes", "2.0.1")]);

        Assert.AreEqual(1, entries.Count);
        Assert.AreEqual("2.0.1", entries[0].Display.Version);
        Assert.IsFalse(entries[0].HasOtherVersions);
        Assert.AreEqual(0, entries[0].OtherVersions.Count);
    }

    /// <summary>A withdrawn newest version must not hide the newest version that can be installed.</summary>
    [TestMethod]
    public void GroupByModule_WhenNewestVersionIsWithdrawn_DisplaysNewestPublishedVersion()
    {
        var withdrawn = Package("files", "Files", "2.0.0", yanked: true, yankSeverity: "security");
        var packages = new[]
        {
            Package("files", "Files", "1.8.0"),
            Package("files", "Files", "1.9.0"),
            withdrawn,
        };

        var entry = ModuleStoreCatalogue.GroupByModule(packages).Single();

        Assert.AreEqual("1.9.0", entry.Display.Version);
        Assert.IsFalse(entry.Display.Yanked);
        CollectionAssert.AreEqual(
            new[] { "2.0.0", "1.8.0" },
            entry.OtherVersions.Select(version => version.Version).ToArray());
    }

    /// <summary>When every version is withdrawn the newest is still shown so the module stays visible.</summary>
    [TestMethod]
    public void GroupByModule_WhenEveryVersionIsWithdrawn_DisplaysNewestWithdrawnVersion()
    {
        var packages = new[]
        {
            Package("legacy", "Legacy", "1.0.0", yanked: true),
            Package("legacy", "Legacy", "1.1.0", yanked: true),
        };

        var entry = ModuleStoreCatalogue.GroupByModule(packages).Single();

        Assert.AreEqual("1.1.0", entry.Display.Version);
        Assert.IsTrue(entry.Display.Yanked);
    }

    /// <summary>Modules are grouped by id and ordered by display name.</summary>
    [TestMethod]
    public void GroupByModule_WhenModulesRepeat_ReturnsOneEntryPerModuleOrderedByName()
    {
        var packages = new[]
        {
            Package("notes", "Notes", "1.0.0"),
            Package("files", "Files", "1.0.0"),
            Package("notes", "Notes", "1.1.0"),
            Package("chat", "Chat", "3.0.0"),
        };

        var entries = ModuleStoreCatalogue.GroupByModule(packages);

        CollectionAssert.AreEqual(
            new[] { "chat", "files", "notes" },
            entries.Select(entry => entry.ModuleId).ToArray());
        Assert.AreEqual(2, entries.Single(entry => entry.ModuleId == "notes").Versions.Count);
    }

    /// <summary>Unparseable versions fall back to ordinal order instead of throwing.</summary>
    [TestMethod]
    public void GroupByModule_WhenVersionsAreUnparseable_FallsBackToOrdinalOrder()
    {
        var packages = new[]
        {
            Package("odd", "Odd", "nightly-a"),
            Package("odd", "Odd", "nightly-b"),
        };

        var entry = ModuleStoreCatalogue.GroupByModule(packages).Single();

        Assert.AreEqual("nightly-b", entry.Display.Version);
    }

    /// <summary>An empty catalogue produces no entries.</summary>
    [TestMethod]
    public void GroupByModule_WhenCatalogueIsEmpty_ReturnsNoEntries()
    {
        var entries = ModuleStoreCatalogue.GroupByModule([]);

        Assert.AreEqual(0, entries.Count);
    }

    private static ModuleStorePackageDto Package(
        string moduleId,
        string name,
        string version,
        bool yanked = false,
        string? yankSeverity = null) =>
        new()
        {
            ModuleId = moduleId,
            Name = name,
            Version = version,
            File = $"{moduleId}/{version}/{moduleId}-{version}.dncpkg",
            Sha256 = new string('a', 64),
            Yanked = yanked,
            YankSeverity = yankSeverity,
        };
}
