using DotNetCloud.Core.Data.Context;
using DotNetCloud.Core.Data.Entities.Modules;
using DotNetCloud.Core.Data.Naming;
using DotNetCloud.Core.Modules;
using DotNetCloud.Core.Modules.FileHandlers;
using DotNetCloud.Core.Server.ModuleLoading;
using DotNetCloud.Core.Server.Services;
using Microsoft.EntityFrameworkCore;

namespace DotNetCloud.Core.Server.Tests.Services;

[TestClass]
public class ModuleFileAvailabilityResolverTests
{
    private const string ModuleId = "net.llabmik.whiteboard";
    private const string BoardMime = "application/vnd.dotnetcloud.whiteboard+json";

    private string _dbName = null!;
    private CoreDbContext _db = null!;
    private ModuleManifestRegistry _manifests = null!;
    private ModuleFileAvailabilityResolver _resolver = null!;

    [TestInitialize]
    public void Setup()
    {
        _dbName = Guid.CreateVersion7().ToString();
        _db = new CoreDbContext(
            new DbContextOptionsBuilder<CoreDbContext>().UseInMemoryDatabase(_dbName).Options,
            new PostgreSqlNamingStrategy());
        _manifests = new ModuleManifestRegistry();
        _resolver = new ModuleFileAvailabilityResolver(_db, _manifests);
    }

    [TestCleanup]
    public void Cleanup() => _db.Dispose();

    private void SeedModule(string status)
    {
        _db.InstalledModules.Add(new InstalledModule
        {
            ModuleId = ModuleId,
            Version = "0.4.0",
            Status = status,
            InstalledAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow,
        });
        _db.SaveChanges();
    }

    private void RecordManifest(bool acceptsFileNodeId = true) =>
        _manifests.Record(ModuleId, new ModuleManifestData
        {
            ManifestVersion = 2,
            Id = ModuleId,
            Name = "Whiteboard",
            Version = "0.4.0",
            FileHandlers =
            [
                new ManifestFileHandler
                {
                    MimeType = BoardMime,
                    Extensions = [".whiteboard.json"],
                    ModuleId = ModuleId,
                    OpenPath = "boards/{externalId}",
                    AcceptsFileNodeId = acceptsFileNodeId,
                },
            ],
        });

    [TestMethod]
    public async Task ResolveAsync_MissingModule_ReturnsInstallHintAndNoOpenUrl()
    {
        RecordManifest();

        var result = await _resolver.ResolveAsync(ModuleId, BoardMime, "board-1");

        Assert.AreEqual(ModuleFileAvailabilityState.ModuleNotInstalled, result.State);
        Assert.IsNull(result.OpenUrl);
        Assert.IsFalse(result.IsOpenable);
        StringAssert.Contains(result.Message, "Install Whiteboard");
    }

    [TestMethod]
    public async Task ResolveAsync_DisabledModule_ReturnsEnableHintAndNoOpenUrl()
    {
        SeedModule("Disabled");
        RecordManifest();

        var result = await _resolver.ResolveAsync(ModuleId, BoardMime, "board-1");

        Assert.AreEqual(ModuleFileAvailabilityState.ModuleDisabled, result.State);
        Assert.IsNull(result.OpenUrl);
        StringAssert.Contains(result.Message, "Enable Whiteboard");
    }

    [TestMethod]
    public async Task ResolveAsync_ActiveModule_ReturnsOpenUrl()
    {
        SeedModule("Enabled");
        RecordManifest();

        var result = await _resolver.ResolveAsync(ModuleId, BoardMime, "board-1");

        Assert.AreEqual(ModuleFileAvailabilityState.Available, result.State);
        Assert.IsTrue(result.IsOpenable);
        Assert.IsNotNull(result.OpenUrl);
        StringAssert.Contains(result.OpenUrl, "/modules/net.llabmik.whiteboard/boards/board-1");
    }

    [TestMethod]
    public async Task ResolveAsync_ActiveModuleWithoutMatchingHandler_ReturnsHandlerUnavailable()
    {
        SeedModule("Enabled");
        _manifests.Record(ModuleId, new ModuleManifestData
        {
            ManifestVersion = 2,
            Id = ModuleId,
            Name = "Whiteboard",
            Version = "0.4.0",
        });

        var result = await _resolver.ResolveAsync(ModuleId, BoardMime, "board-1");

        Assert.AreEqual(ModuleFileAvailabilityState.HandlerUnavailable, result.State);
        Assert.IsNull(result.OpenUrl);
    }

    [TestMethod]
    public async Task ResolveAsync_ReinstalledModuleWithMatchingHandler_ReturnsOpenUrl()
    {
        SeedModule("Enabled");
        RecordManifest();
        var before = await _resolver.ResolveAsync(ModuleId, BoardMime, "board-1");
        Assert.AreEqual(ModuleFileAvailabilityState.Available, before.State);

        // Uninstalled while data is retained: the node is still there, but unavailable.
        var module = await _db.InstalledModules.SingleAsync(m => m.ModuleId == ModuleId);
        _db.InstalledModules.Remove(module);
        await _db.SaveChangesAsync();
        var whileUninstalled = await _resolver.ResolveAsync(ModuleId, BoardMime, "board-1");
        Assert.AreEqual(ModuleFileAvailabilityState.ModuleNotInstalled, whileUninstalled.State);

        // Reinstalled (same or retained data): enabled module with matching handler resolves again.
        SeedModule("Enabled");
        RecordManifest();
        var reinstalled = await _resolver.ResolveAsync(ModuleId, BoardMime, "board-1");

        Assert.AreEqual(ModuleFileAvailabilityState.Available, reinstalled.State);
        Assert.IsTrue(reinstalled.IsOpenable);
        Assert.IsNotNull(reinstalled.OpenUrl);
        StringAssert.Contains(reinstalled.OpenUrl, "/modules/net.llabmik.whiteboard/boards/board-1");
    }

    [TestMethod]
    public async Task ResolveAsync_ReinstalledModuleWithoutMatchingHandler_ReturnsHandlerUnavailable()
    {
        SeedModule("Enabled");
        RecordManifest();

        // Reinstalled version drops the handler that created the node's external id.
        _manifests.Record(ModuleId, new ModuleManifestData
        {
            ManifestVersion = 2,
            Id = ModuleId,
            Name = "Whiteboard",
            Version = "0.5.0",
        });

        var result = await _resolver.ResolveAsync(ModuleId, BoardMime, "board-1");

        Assert.AreEqual(ModuleFileAvailabilityState.HandlerUnavailable, result.State);
        Assert.IsNull(result.OpenUrl);
    }

    [TestMethod]
    public async Task FindHandlerAsync_PlainFileWithActiveAcceptingHandler_ReturnsOpenWith()
    {
        SeedModule("Enabled");
        RecordManifest(acceptsFileNodeId: true);
        var fileNodeId = Guid.CreateVersion7().ToString();

        var match = await _resolver.FindHandlerAsync(BoardMime, "scene.whiteboard.json", fileNodeId);

        Assert.IsNotNull(match);
        Assert.AreEqual(ModuleId, match.ModuleId);
        StringAssert.Contains(match.OpenUrl, $"/modules/net.llabmik.whiteboard/boards/{fileNodeId}");
        Assert.AreEqual("Whiteboard", match.ModuleName);
    }

    [TestMethod]
    public async Task FindHandlerAsync_HandlerRejectsFileNodeId_ReturnsNull()
    {
        SeedModule("Enabled");
        RecordManifest(acceptsFileNodeId: false);

        var match = await _resolver.FindHandlerAsync(BoardMime, "scene.whiteboard.json", Guid.CreateVersion7().ToString());

        Assert.IsNull(match);
    }

    [TestMethod]
    public async Task FindHandlerAsync_ModuleNotInstalled_ReturnsNull()
    {
        RecordManifest(acceptsFileNodeId: true);

        var match = await _resolver.FindHandlerAsync(BoardMime, "scene.whiteboard.json", Guid.CreateVersion7().ToString());

        Assert.IsNull(match);
    }

    [TestMethod]
    public async Task FindHandlerAsync_OrdinaryFile_ReturnsNull()
    {
        SeedModule("Enabled");
        RecordManifest(acceptsFileNodeId: true);

        var match = await _resolver.FindHandlerAsync("application/json", "scene.json", Guid.CreateVersion7().ToString());

        Assert.IsNull(match);
    }
}
