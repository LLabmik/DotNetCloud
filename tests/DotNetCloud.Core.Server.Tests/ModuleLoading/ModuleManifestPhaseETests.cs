using DotNetCloud.Core.Server.ModuleLoading;
using Microsoft.Extensions.Logging.Abstractions;

namespace DotNetCloud.Core.Server.Tests.ModuleLoading;

[TestClass]
public class ModuleManifestPhaseETests
{
    private const string ModuleId = "net.llabmik.whiteboard";

    private readonly ModuleManifestLoader _loader = new(NullLogger<ModuleManifestLoader>.Instance);

    private static string ValidManifest(string extraFields = "")
    {
        var fields = string.IsNullOrEmpty(extraFields) ? string.Empty : ", " + extraFields;

        // Raw string literals keep the checkout's line endings (CRLF on Windows); the tests'
        // multi-line Replace patterns use "\n", so normalise the line endings.
        return $$"""
            {
              "manifestVersion": 2,
              "id": "{{ModuleId}}",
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
                  "moduleId": "{{ModuleId}}",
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
              ]{{fields}}
            }
            """.ReplaceLineEndings("\n");
    }

    private ManifestValidationResult Load(string json)
    {
        var tempDir = Path.Combine(Path.GetTempPath(), Guid.CreateVersion7().ToString());
        Directory.CreateDirectory(tempDir);
        var manifestPath = Path.Combine(tempDir, "manifest.json");
        File.WriteAllText(manifestPath, json);
        return _loader.LoadAndValidate(manifestPath, ModuleId);
    }

    [TestMethod]
    public void LoadAndValidate_FileHandlersAndEmbeds_ParsesAndValidates()
    {
        var result = Load(ValidManifest());

        Assert.IsTrue(result.IsValid, string.Join("; ", result.Errors));
        var handler = result.Manifest!.FileHandlers.Single();
        Assert.AreEqual("application/vnd.dotnetcloud.whiteboard+json", handler.MimeType);
        Assert.AreEqual("boards/{externalId}", handler.OpenPath);
        Assert.IsTrue(handler.AcceptsFileNodeId);
        var embed = result.Manifest!.Embeds.Single();
        Assert.AreEqual("board", embed.Id);
        Assert.AreEqual("embed/{id}", embed.Path);
        Assert.AreEqual(480, embed.DefaultHeight);
    }

    [TestMethod]
    public void Validate_FileHandlerOpenPathWithScheme_IsRejected()
    {
        var json = ValidManifest().Replace("boards/{externalId}", "https://evil.example/{externalId}");

        var result = Load(json);

        Assert.IsFalse(result.IsValid);
        Assert.IsTrue(result.Errors.Any(e => e.Contains("openPath")));
    }

    [TestMethod]
    public void Validate_FileHandlerWithoutResourceToken_IsRejected()
    {
        var json = ValidManifest().Replace("boards/{externalId}", "boards/fixed");

        var result = Load(json);

        Assert.IsFalse(result.IsValid);
        Assert.IsTrue(result.Errors.Any(e => e.Contains("openPath")));
    }

    [TestMethod]
    public void Validate_FileHandlerModuleIdMismatch_IsRejected()
    {
        var json = ValidManifest().Replace(
            "\"moduleId\": \"net.llabmik.whiteboard\"",
            "\"moduleId\": \"org.example.other\"");

        var result = Load(json);

        Assert.IsFalse(result.IsValid);
        Assert.IsTrue(result.Errors.Any(e => e.Contains("must match the manifest id")));
    }

    [TestMethod]
    public void Validate_DuplicateEmbedId_IsRejected()
    {
        var json = ValidManifest().Replace(
            "\"embeds\": [\n    {\n      \"id\": \"board\",\n      \"match\": [\"whiteboard\", \"board\"],\n      \"path\": \"embed/{id}\",\n      \"defaultHeight\": 480,\n      \"readOnly\": true\n    }\n  ]",
            "\"embeds\": [\n    {\n      \"id\": \"board\",\n      \"match\": [\"whiteboard\"],\n      \"path\": \"embed/{id}\"\n    },\n    {\n      \"id\": \"board\",\n      \"match\": [\"other\"],\n      \"path\": \"embed/{id}\"\n    }\n  ]");

        var result = Load(json);

        Assert.IsFalse(result.IsValid);
        Assert.IsTrue(result.Errors.Any(e => e.Contains("Duplicate embed id")));
    }

    [TestMethod]
    public void Validate_EmbedPathWithTraversal_IsRejected()
    {
        var json = ValidManifest().Replace("embed/{id}", "embed/../{id}");

        var result = Load(json);

        Assert.IsFalse(result.IsValid);
        Assert.IsTrue(result.Errors.Any(e => e.Contains("embeds")));
    }

    [TestMethod]
    public void Validate_FileHandlersOnManifestVersion1_AreIgnoredByLegacyValidation()
    {
        var json = ValidManifest().Replace("\"manifestVersion\": 2", "\"manifestVersion\": 1");

        var result = Load(json);

        Assert.IsTrue(result.IsValid, "v1 manifests are lenient; fileHandlers are a v2-only contract");
        Assert.AreEqual(1, result.Manifest!.ManifestVersion);
    }
}
