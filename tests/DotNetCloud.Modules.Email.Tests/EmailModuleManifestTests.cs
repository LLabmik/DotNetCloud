using System.Text.Json;
using DotNetCloud.Modules.Email;

namespace DotNetCloud.Modules.Email.Tests;

/// <summary>
/// Pins the runtime <see cref="EmailModuleManifest"/> to the shipping <c>manifest.json</c> so the
/// two cannot drift apart again.
/// </summary>
[TestClass]
public class EmailModuleManifestTests
{
    [TestMethod]
    public void RuntimeManifest_MatchesTheShippingManifest()
    {
        var manifestPath = Path.Combine(AppContext.BaseDirectory, "manifest.json");
        using var document = JsonDocument.Parse(File.ReadAllText(manifestPath));
        var root = document.RootElement;
        var manifest = new EmailModuleManifest();

        Assert.AreEqual(root.GetProperty("id").GetString(), manifest.Id);
        Assert.AreEqual(root.GetProperty("version").GetString(), manifest.Version);

        CollectionAssert.AreEquivalent(
            root.GetProperty("capabilities").EnumerateArray().Select(element => element.GetString()!).ToList(),
            manifest.RequiredCapabilities.ToList());

        CollectionAssert.AreEquivalent(
            root.GetProperty("userConsentScopes").EnumerateArray().Select(element => element.GetString()!).ToList(),
            manifest.UserConsentScopes.ToList());

        CollectionAssert.AreEquivalent(
            root.GetProperty("events").GetProperty("publishes").EnumerateArray().Select(element => element.GetString()!).ToList(),
            manifest.PublishedEvents.ToList());
    }
}
