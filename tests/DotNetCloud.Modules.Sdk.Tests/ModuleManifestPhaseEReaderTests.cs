using DotNetCloud.Modules.Sdk.Manifest;

namespace DotNetCloud.Modules.Sdk.Tests;

[TestClass]
public class ModuleManifestPhaseEReaderTests
{
    private const string ValidManifest = """
        {
          "manifestVersion": 2,
          "id": "net.llabmik.whiteboard",
          "name": "Whiteboard",
          "version": "0.4.0",
          "description": "Boards",
          "publisher": { "id": "llabmik", "name": "LLabmik", "url": "https://example.org" },
          "moduleApiVersion": 1,
          "minCoreVersion": "0.7.6",
          "dataStore": "isolated",
          "handlesUserErasure": true,
          "ui": { "type": "iframe", "entryPath": "/", "navItems": [] },
          "fileHandlers": [
            {
              "mimeType": "application/vnd.dotnetcloud.whiteboard+json",
              "extensions": [".whiteboard.json"],
              "moduleId": "net.llabmik.whiteboard",
              "openPath": "boards/{externalId}",
              "acceptsFileNodeId": true
            }
          ],
          "embeds": [
            {
              "id": "board",
              "match": ["whiteboard", "board"],
              "path": "embed/{id}",
              "defaultHeight": 480,
              "readOnly": true
            }
          ]
        }
        """;

    [TestMethod]
    public void Read_FileHandlersAndEmbeds_ParsesThem()
    {
        var result = ModuleManifestReader.Read(ValidManifest);

        Assert.IsTrue(result.IsValid, string.Join("; ", result.Errors));
        var handler = result.Manifest!.FileHandlers.Single();
        Assert.AreEqual("boards/{externalId}", handler.OpenPath);
        Assert.IsTrue(handler.AcceptsFileNodeId);
        var embed = result.Manifest!.Embeds.Single();
        Assert.AreEqual("embed/{id}", embed.Path);
        Assert.AreEqual(480, embed.DefaultHeight);
    }

    [TestMethod]
    public void Read_FileHandlerPathWithTraversal_IsRejected()
    {
        var json = ValidManifest.Replace("boards/{externalId}", "boards/../{externalId}");

        var result = ModuleManifestReader.Read(json);

        Assert.IsFalse(result.IsValid);
        Assert.IsTrue(result.Errors.Any(e => e.Contains("openPath")));
    }

    [TestMethod]
    public void Read_EmbedPathWithoutPlaceholder_IsRejected()
    {
        var json = ValidManifest.Replace("embed/{id}", "embed/board");

        var result = ModuleManifestReader.Read(json);

        Assert.IsFalse(result.IsValid);
        Assert.IsTrue(result.Errors.Any(e => e.Contains("embeds")));
    }
}
