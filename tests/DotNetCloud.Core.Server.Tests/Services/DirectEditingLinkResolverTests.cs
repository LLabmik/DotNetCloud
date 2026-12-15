using DotNetCloud.Core.Data.Context;
using DotNetCloud.Core.Data.Entities.Modules;
using DotNetCloud.Core.Data.Naming;
using DotNetCloud.Core.Modules;
using DotNetCloud.Core.Modules.Ui;
using DotNetCloud.Core.Server.ModuleLoading;
using DotNetCloud.Core.Server.Proxy;
using DotNetCloud.Core.Server.Services;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace DotNetCloud.Core.Server.Tests.Services;

[TestClass]
public class DirectEditingLinkResolverTests
{
    private const string ModuleId = "net.llabmik.whiteboard";

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);
    }

    private string _dbName = null!;
    private CoreDbContext _db = null!;
    private ModuleManifestRegistry _manifests = null!;
    private FixedClock _clock = null!;
    private ModuleFrameTicketService _tickets = null!;
    private DirectEditingLinkResolver _resolver = null!;

    [TestInitialize]
    public void Setup()
    {
        _dbName = Guid.CreateVersion7().ToString();
        _db = new CoreDbContext(
            new DbContextOptionsBuilder<CoreDbContext>().UseInMemoryDatabase(_dbName).Options,
            new PostgreSqlNamingStrategy());
        _manifests = new ModuleManifestRegistry();
        _clock = new FixedClock();
        _tickets = new ModuleFrameTicketService(new EphemeralDataProtectionProvider(), _clock);
        _resolver = new DirectEditingLinkResolver(_manifests, _db, _tickets);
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

    private void RecordManifest(string? openPath = "boards/{externalId}") =>
        _manifests.Record(ModuleId, new ModuleManifestData
        {
            ManifestVersion = 2,
            Id = ModuleId,
            Name = "Whiteboard",
            Version = "0.4.0",
            Ui = new ManifestUi { Type = "iframe", EntryPath = "/" },
            FileHandlers = openPath is null
                ? []
                :
                [
                    new ManifestFileHandler
                    {
                        MimeType = "application/vnd.dotnetcloud.whiteboard+json",
                        OpenPath = openPath,
                    },
                ],
        });

    [TestMethod]
    public async Task ResolveAsync_ActiveModule_ReturnsSignedShortLivedUrl()
    {
        SeedModule("Enabled");
        RecordManifest();
        var userId = Guid.CreateVersion7();

        var result = await _resolver.ResolveAsync(userId, ModuleId, "board-1");

        Assert.AreEqual(DirectEditingLinkStatus.Available, result.Status);
        Assert.IsNotNull(result.Link);
        StringAssert.Contains(result.Link.Url, "/apps/net.llabmik.whiteboard/boards/board-1");
        StringAssert.Contains(result.Link.Url, "dncTicket=");
        Assert.AreEqual(_clock.GetUtcNow().Add(ModuleFrameTicketService.DirectEditingLifetime), result.Link.ExpiresAtUtc);
        Assert.AreEqual("Whiteboard", result.Link.ModuleName);
    }

    [TestMethod]
    public async Task ResolveAsync_DisabledModule_ReturnsModuleUnavailable()
    {
        SeedModule("Disabled");
        RecordManifest();

        var result = await _resolver.ResolveAsync(Guid.CreateVersion7(), ModuleId, "board-1");

        Assert.AreEqual(DirectEditingLinkStatus.ModuleUnavailable, result.Status);
        Assert.IsNull(result.Link);
    }

    [TestMethod]
    public async Task ResolveAsync_NoFileHandler_ReturnsNoEditorRoute()
    {
        SeedModule("Enabled");
        RecordManifest(openPath: null);

        var result = await _resolver.ResolveAsync(Guid.CreateVersion7(), ModuleId, "board-1");

        Assert.AreEqual(DirectEditingLinkStatus.NoEditorRoute, result.Status);
    }

    [TestMethod]
    public async Task ResolveAsync_InvalidRouteTemplate_ReturnsInvalidDocument()
    {
        SeedModule("Enabled");
        RecordManifest(openPath: "boards/fixed");

        var result = await _resolver.ResolveAsync(Guid.CreateVersion7(), ModuleId, "board-1");

        Assert.AreEqual(DirectEditingLinkStatus.InvalidDocument, result.Status);
    }
}
