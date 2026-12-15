using System.Net;
using DotNetCloud.Core.Capabilities;
using DotNetCloud.Core.Data.Context;
using DotNetCloud.Core.Data.Entities.Modules;
using DotNetCloud.Core.Data.Naming;
using DotNetCloud.Core.Errors;
using DotNetCloud.Core.Modules;
using DotNetCloud.Core.Modules.ShareLinks;
using DotNetCloud.Core.Server.Configuration;
using DotNetCloud.Core.Server.ModuleLoading;
using DotNetCloud.Core.Server.Proxy;
using DotNetCloud.Core.Server.Services;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace DotNetCloud.Core.Server.Tests.Services;

[TestClass]
public class ModuleShareLinkServiceTests
{
    private const string ModuleId = "net.llabmik.whiteboard";

    private sealed class FixedClock : TimeProvider
    {
        private DateTimeOffset _now;

        public FixedClock(DateTimeOffset now) => _now = now;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now = _now.Add(by);
    }

    private string _dbName = null!;
    private ServiceProvider _provider = null!;
    private FixedClock _clock = null!;
    private ModuleManifestRegistry _manifests = null!;
    private ModuleShareLinkService _service = null!;
    private CapturingAuditLogger _audit = null!;

    [TestInitialize]
    public void Setup()
    {
        _dbName = Guid.CreateVersion7().ToString();
        _clock = new FixedClock(new DateTimeOffset(2026, 12, 15, 12, 0, 0, TimeSpan.Zero));
        _manifests = new ModuleManifestRegistry();
        _manifests.Record(ModuleId, CreateManifest());

        _audit = new CapturingAuditLogger();
        var services = new ServiceCollection();
        services.AddScoped(_ => new CoreDbContext(
            new DbContextOptionsBuilder<CoreDbContext>()
                .UseInMemoryDatabase(_dbName)
                .Options,
            new PostgreSqlNamingStrategy()));
        services.AddSingleton<IAuditLogger>(_audit);
        _provider = services.BuildServiceProvider();

        var frameTickets = new ModuleFrameTicketService(new EphemeralDataProtectionProvider(), _clock);
        var rateLimiter = new ModuleShareLinkRateLimiter(
            new RateLimitingOptions { PublicSharePermitLimit = 1000, PublicShareWindowSeconds = 60 },
            _clock);

        _service = new ModuleShareLinkService(
            _provider.GetRequiredService<IServiceScopeFactory>(),
            _manifests,
            frameTickets,
            rateLimiter,
            _clock,
            NullLogger<ModuleShareLinkService>.Instance);
    }

    [TestCleanup]
    public void Cleanup() => _provider.Dispose();

    private static ModuleManifestData CreateManifest() => new()
    {
        ManifestVersion = 2,
        Id = ModuleId,
        Name = "Whiteboard",
        Version = "0.4.0",
        Ui = new ManifestUi { Type = "iframe", EntryPath = "/" },
        FileHandlers =
        [
            new ManifestFileHandler
            {
                MimeType = "application/vnd.dotnetcloud.whiteboard+json",
                Extensions = [".whiteboard.json"],
                ModuleId = ModuleId,
                OpenPath = "boards/{externalId}",
                AcceptsFileNodeId = true,
            },
        ],
        Embeds =
        [
            new ManifestEmbed
            {
                Id = "board",
                Match = ["whiteboard", "board"],
                Path = "embed/{id}",
                DefaultHeight = 480,
                ReadOnly = true,
            },
        ],
    };

    private void SeedModule(string status, string moduleId = ModuleId)
    {
        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CoreDbContext>();
        db.InstalledModules.Add(new InstalledModule
        {
            ModuleId = moduleId,
            Version = "0.4.0",
            Status = status,
            InstalledAt = _clock.GetUtcNow().UtcDateTime,
            UpdatedAt = _clock.GetUtcNow().UtcDateTime,
        });
        db.SaveChanges();
    }

    private ModuleShareLinkService CreateServiceWithLimit(int permitLimit, IHttpContextAccessor? accessor = null)
    {
        var frameTickets = new ModuleFrameTicketService(new EphemeralDataProtectionProvider(), _clock);
        var rateLimiter = new ModuleShareLinkRateLimiter(
            new RateLimitingOptions { PublicSharePermitLimit = permitLimit, PublicShareWindowSeconds = 60 },
            _clock);
        return new ModuleShareLinkService(
            _provider.GetRequiredService<IServiceScopeFactory>(),
            _manifests,
            frameTickets,
            rateLimiter,
            _clock,
            NullLogger<ModuleShareLinkService>.Instance,
            accessor);
    }

    private CoreDbContext CreateContext() =>
        new(
            new DbContextOptionsBuilder<CoreDbContext>().UseInMemoryDatabase(_dbName).Options,
            new PostgreSqlNamingStrategy());

    [TestMethod]
    public async Task CreateAsync_StoresOnlyTheHash()
    {
        var userId = Guid.CreateVersion7();

        var created = await _service.CreateAsync(ModuleId, "board-1", userId);

        Assert.AreEqual("/s/" + created.Token, created.RelativeUrl);
        Assert.AreEqual(ModuleShareScopes.Viewer, created.Scope);
        Assert.IsTrue(created.Token.Length >= 40);

        await using var db = CreateContext();
        var row = db.ModuleShareLinks.Single();
        Assert.AreNotEqual(created.Token, row.TokenHash);
        Assert.AreEqual(ModuleShareLinkService.HashToken(created.Token), row.TokenHash);
        Assert.AreEqual(userId, row.CreatedByUserId);
    }

    [TestMethod]
    public async Task ValidateAsync_MalformedToken_ReturnsInvalid()
    {
        var result = await _service.ValidateAsync("not-a-share-token");

        Assert.AreEqual(ModuleShareLinkValidationStatus.Invalid, result.Status);
        Assert.IsFalse(result.IsValid);
    }

    [TestMethod]
    public async Task CreateAsync_ExpiredLink_ValidatesAsExpired()
    {
        var created = await _service.CreateAsync(
            ModuleId,
            "board-1",
            Guid.CreateVersion7(),
            expiresAt: _clock.GetUtcNow().AddMinutes(5));

        Assert.AreEqual(ModuleShareLinkValidationStatus.Valid, (await _service.ValidateAsync(created.Token)).Status);
        _clock.Advance(TimeSpan.FromMinutes(6));

        var result = await _service.ValidateAsync(created.Token);
        Assert.AreEqual(ModuleShareLinkValidationStatus.Expired, result.Status);
    }

    [TestMethod]
    public async Task RevokeAsync_ThenValidate_ReturnsRevoked()
    {
        var userId = Guid.CreateVersion7();
        var created = await _service.CreateAsync(ModuleId, "board-1", userId);

        Assert.IsTrue(await _service.RevokeAsync(created.ShareId, ModuleId, userId));
        Assert.AreEqual(
            ModuleShareLinkValidationStatus.Revoked,
            (await _service.ValidateAsync(created.Token)).Status);
    }

    [TestMethod]
    public async Task RevokeAsync_OtherUserOrModule_ReturnsFalse()
    {
        var created = await _service.CreateAsync(ModuleId, "board-1", Guid.CreateVersion7());

        Assert.IsFalse(await _service.RevokeAsync(created.ShareId, ModuleId, Guid.CreateVersion7()));
        Assert.IsFalse(await _service.RevokeAsync(created.ShareId, "org.example.other", Guid.CreateVersion7()));
        Assert.IsTrue((await _service.ValidateAsync(created.Token)).IsValid);
    }

    [TestMethod]
    public async Task RotateAsync_InvalidatesTheOldTokenAndReturnsANewOne()
    {
        var userId = Guid.CreateVersion7();
        var created = await _service.CreateAsync(ModuleId, "board-1", userId);

        var rotated = await _service.RotateAsync(created.ShareId, ModuleId, userId);

        Assert.IsNotNull(rotated);
        Assert.AreEqual(created.ShareId, rotated.ShareId);
        Assert.AreNotEqual(created.Token, rotated.Token);
        Assert.AreEqual(ModuleShareLinkValidationStatus.Invalid, (await _service.ValidateAsync(created.Token)).Status);
        Assert.IsTrue((await _service.ValidateAsync(rotated.Token)).IsValid);
    }

    [TestMethod]
    public async Task RevokeAllForUserAsync_RevokesEveryActiveLinkForThatUser()
    {
        var userId = Guid.CreateVersion7();
        var first = await _service.CreateAsync(ModuleId, "board-1", userId);
        var second = await _service.CreateAsync(ModuleId, "board-2", userId);
        var other = await _service.CreateAsync(ModuleId, "board-3", Guid.CreateVersion7());

        var revoked = await _service.RevokeAllForUserAsync(userId);

        Assert.AreEqual(2, revoked);
        Assert.AreEqual(ModuleShareLinkValidationStatus.Revoked, (await _service.ValidateAsync(first.Token)).Status);
        Assert.AreEqual(ModuleShareLinkValidationStatus.Revoked, (await _service.ValidateAsync(second.Token)).Status);
        Assert.IsTrue((await _service.ValidateAsync(other.Token)).IsValid);
    }

    [TestMethod]
    public async Task RevokeAllForModuleAsync_RevokesEveryActiveLinkForThatModule()
    {
        var created = await _service.CreateAsync(ModuleId, "board-1", Guid.CreateVersion7());

        var revoked = await _service.RevokeAllForModuleAsync(ModuleId);

        Assert.AreEqual(1, revoked);
        Assert.AreEqual(ModuleShareLinkValidationStatus.Revoked, (await _service.ValidateAsync(created.Token)).Status);
    }

    [TestMethod]
    public async Task CreateViewerSessionAsync_ActiveModule_ReturnsFramedViewerUrl()
    {
        SeedModule("Enabled");
        var created = await _service.CreateAsync(ModuleId, "board-1", Guid.CreateVersion7());

        var session = await _service.CreateViewerSessionAsync(created.Token);

        Assert.IsNotNull(session);
        Assert.AreEqual("Whiteboard", session.ModuleName);
        StringAssert.Contains(session.FrameUrl, "/apps/net.llabmik.whiteboard/");
        StringAssert.Contains(session.FrameUrl, "embed/board-1");
        StringAssert.Contains(session.FrameUrl, "dncTicket=");
    }

    [TestMethod]
    public async Task CreateViewerSessionAsync_DisabledModule_ReturnsNull()
    {
        SeedModule("Disabled");
        var created = await _service.CreateAsync(ModuleId, "board-1", Guid.CreateVersion7());

        Assert.IsNull(await _service.CreateViewerSessionAsync(created.Token));
    }

    [TestMethod]
    public async Task CreateAsync_ExpiryBeyondBoundedMaximum_ThrowsValidationException()
    {
        await Assert.ThrowsExactlyAsync<ValidationException>(
            () => _service.CreateAsync(
                ModuleId,
                "board-1",
                Guid.CreateVersion7(),
                expiresAt: _clock.GetUtcNow().AddDays(400)));
    }

    [TestMethod]
    public async Task CreateAsync_AuditRowIsWrittenForTheActingUser()
    {
        var userId = Guid.CreateVersion7();

        var created = await _service.CreateAsync(ModuleId, "board-1", userId);

        Assert.IsTrue(_audit.Entries.Any(entry =>
            entry.Action == AuditAction.Share
            && entry.EntityId == created.ShareId
            && entry.Caller.UserId == userId));
    }

    [TestMethod]
    public async Task CreateViewerSessionAsync_RequiredModule_ReturnsNull()
    {
        const string requiredModuleId = "dotnetcloud.files";
        _manifests.Record(requiredModuleId, new ModuleManifestData
        {
            ManifestVersion = 2,
            Id = requiredModuleId,
            Name = "Files",
            Version = "1.0.0",
            Ui = new ManifestUi { Type = "iframe", EntryPath = "/" },
        });
        SeedModule("Enabled", requiredModuleId);
        var created = await _service.CreateAsync(requiredModuleId, "file-1", Guid.CreateVersion7());

        Assert.IsNull(await _service.CreateViewerSessionAsync(created.Token));
    }

    [TestMethod]
    public async Task CreateViewerSessionAsync_FloodedTokenResolution_IsRateLimitedBeforeLookup()
    {
        SeedModule("Enabled");
        var created = await _service.CreateAsync(ModuleId, "board-1", Guid.CreateVersion7());
        var limited = CreateServiceWithLimit(permitLimit: 2);

        Assert.IsNull(await limited.CreateViewerSessionAsync("not-a-valid-token-aaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"));
        Assert.IsNull(await limited.CreateViewerSessionAsync("not-a-valid-token-bbbbbbbbbbbbbbbbbbbbbbbbbbbbbb"));
        Assert.IsNull(
            await limited.CreateViewerSessionAsync(created.Token),
            "the resolution bucket is exhausted, so even a valid token is answered with the generic unavailable state");
    }

    [TestMethod]
    public async Task CreateViewerSessionAsync_OneClientFlooding_DoesNotStarveAnotherViewer()
    {
        SeedModule("Enabled");
        var created = await _service.CreateAsync(ModuleId, "board-1", Guid.CreateVersion7());
        var accessor = new HttpContextAccessor();
        var limited = CreateServiceWithLimit(permitLimit: 1, accessor);

        accessor.HttpContext = new DefaultHttpContext();
        accessor.HttpContext.Connection.RemoteIpAddress = IPAddress.Parse("198.51.100.1");
        Assert.IsNotNull(await limited.CreateViewerSessionAsync(created.Token));
        Assert.IsNull(await limited.CreateViewerSessionAsync(created.Token));

        accessor.HttpContext = new DefaultHttpContext();
        accessor.HttpContext.Connection.RemoteIpAddress = IPAddress.Parse("198.51.100.2");
        Assert.IsNotNull(
            await limited.CreateViewerSessionAsync(created.Token),
            "a flooding client must not exhaust the share's allowance for other viewers");
    }

    private sealed class CapturingAuditLogger : IAuditLogger
    {
        public List<AuditEntry> Entries { get; } = [];

        public Task LogAsync(AuditEntry entry, CancellationToken cancellationToken = default)
        {
            Entries.Add(entry);
            return Task.CompletedTask;
        }
    }
}
