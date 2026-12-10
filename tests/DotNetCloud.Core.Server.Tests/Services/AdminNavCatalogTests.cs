using DotNetCloud.UI.Web.Services;

namespace DotNetCloud.Core.Server.Tests.Services;

/// <summary>
/// Guards the admin sidebar ordering: entries read A→Z and Dashboard stays pinned separately.
/// </summary>
[TestClass]
public class AdminNavCatalogTests
{
    /// <summary>
    /// The admin section must be alphabetical by label, independent of the module list below it.
    /// </summary>
    [TestMethod]
    public void Items_AreOrderedAlphabeticallyByLabel()
    {
        var labels = AdminNavCatalog.Items.Select(entry => entry.Label).ToList();

        CollectionAssert.AreEqual(
            labels.OrderBy(label => label, StringComparer.OrdinalIgnoreCase).ToList(),
            labels);
    }

    /// <summary>
    /// Dashboard is rendered at the top of the admin section by the shell, so the catalog must not
    /// repeat it (otherwise the sidebar would show two Dashboard links).
    /// </summary>
    [TestMethod]
    public void Items_DoNotContainDashboard()
    {
        Assert.IsFalse(
            AdminNavCatalog.Items.Any(entry => string.Equals(entry.Href, "/admin", StringComparison.OrdinalIgnoreCase)),
            "Dashboard is pinned above the alphabetical list and must not be part of the catalog.");
    }

    /// <summary>
    /// Every admin page is reachable exactly once from the sidebar.
    /// </summary>
    [TestMethod]
    public void Items_HaveUniqueHrefsAndLabels()
    {
        var hrefs = AdminNavCatalog.Items.Select(entry => entry.Href).ToList();
        var labels = AdminNavCatalog.Items.Select(entry => entry.Label).ToList();

        Assert.AreEqual(hrefs.Count, hrefs.Distinct(StringComparer.OrdinalIgnoreCase).Count(), "duplicate href");
        Assert.AreEqual(labels.Count, labels.Distinct(StringComparer.OrdinalIgnoreCase).Count(), "duplicate label");
    }
}
