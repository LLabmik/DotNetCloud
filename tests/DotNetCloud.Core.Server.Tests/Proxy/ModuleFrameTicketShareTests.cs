using DotNetCloud.Core.Data.Context;
using DotNetCloud.Core.Data.Entities.Modules;
using DotNetCloud.Core.Data.Naming;
using DotNetCloud.Core.Modules.ShareLinks;
using DotNetCloud.Core.Modules.Ui;
using DotNetCloud.Core.Server.Proxy;
using DotNetCloud.Core.Server.Supervisor;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace DotNetCloud.Core.Server.Tests.Proxy;

[TestClass]
public class ModuleFrameTicketShareTests
{
    private const string ModuleId = "net.llabmik.whiteboard";

    private sealed class FixedClock : TimeProvider
    {
        private DateTimeOffset _now;

        public FixedClock(DateTimeOffset now) => _now = now;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now = _now.Add(by);
    }

    private static ModuleFrameTicketService CreateService(TimeProvider clock) =>
        new(new EphemeralDataProtectionProvider(), clock);

    [TestMethod]
    public void IssueScoped_ReadScope_RoundTripsScope()
    {
        var clock = new FixedClock(DateTimeOffset.UnixEpoch.AddYears(56));
        var service = CreateService(clock);
        var userId = Guid.CreateVersion7();

        var ticket = service.IssueScoped(userId, ModuleId, ModuleFrameScopes.Read);

        Assert.IsTrue(service.TryValidate(ticket, ModuleId, out var validatedUser, out var scope));
        Assert.AreEqual(userId, validatedUser);
        Assert.AreEqual(ModuleFrameScopes.Read, scope);
    }

    [TestMethod]
    public void IssueShare_ThenValidateShare_ReturnsResourceScopedTicket()
    {
        var clock = new FixedClock(DateTimeOffset.UnixEpoch.AddYears(56));
        var service = CreateService(clock);
        var shareId = Guid.CreateVersion7();

        var ticket = service.IssueShare(shareId, ModuleId, "board-1", "viewer");

        Assert.IsTrue(service.TryValidateShare(ticket, ModuleId, out var share));
        Assert.IsNotNull(share);
        Assert.AreEqual(shareId, share.ShareId);
        Assert.AreEqual("board-1", share.ResourceId);
        Assert.AreEqual("viewer", share.Scope);
        Assert.AreEqual(0, share.Rotation);
        Assert.IsFalse(service.TryValidateShare(ticket, "dotnetcloud.email", out _));
        Assert.IsFalse(service.TryValidate(ticket, ModuleId, out _), "a share ticket is not a user ticket");
    }

    [TestMethod]
    public void TryValidateShare_NonViewerScope_IsRejected()
    {
        var clock = new FixedClock(DateTimeOffset.UnixEpoch.AddYears(56));
        var service = CreateService(clock);

        var ticket = service.IssueShare(Guid.CreateVersion7(), ModuleId, "board-1", "editor");

        Assert.IsFalse(service.TryValidateShare(ticket, ModuleId, out _));
    }

    [TestMethod]
    public async Task TryAdoptFrameTicket_ActiveShare_IsAdopted()
    {
        var clock = new FixedClock(new DateTimeOffset(2026, 12, 15, 12, 0, 0, TimeSpan.Zero));
        var service = CreateService(clock);
        var shareId = Guid.CreateVersion7();
        var ticket = service.IssueShare(shareId, ModuleId, "board-1", ModuleShareScopes.Viewer, rotation: 0);
        using var provider = CreateShareProvider(shareId, rotation: 0, clock: clock);
        var context = CreateShareContext(provider, ticket);

        var adopted = await ModuleAppProxy.TryAdoptFrameTicketAsync(context, ModuleId, service);

        Assert.IsTrue(adopted);
        Assert.AreEqual(ModuleAppProxy.ShareTicketAuthType, context.User.Identity?.AuthenticationType);
        Assert.AreEqual(shareId.ToString(), context.User.FindFirst(ModuleAppProxy.ShareIdClaim)?.Value);
    }

    [TestMethod]
    public async Task TryAdoptFrameTicket_RevokedShare_IsRejected()
    {
        var clock = new FixedClock(new DateTimeOffset(2026, 12, 15, 12, 0, 0, TimeSpan.Zero));
        var service = CreateService(clock);
        var shareId = Guid.CreateVersion7();
        var ticket = service.IssueShare(shareId, ModuleId, "board-1", ModuleShareScopes.Viewer, rotation: 0);
        using var provider = CreateShareProvider(
            shareId,
            rotation: 0,
            clock: clock,
            revokedAtUtc: clock.GetUtcNow().UtcDateTime);
        var context = CreateShareContext(provider, ticket);

        var adopted = await ModuleAppProxy.TryAdoptFrameTicketAsync(context, ModuleId, service);

        Assert.IsFalse(adopted);
        Assert.IsFalse(context.User?.Identity?.IsAuthenticated == true);
    }

    [TestMethod]
    public async Task TryAdoptFrameTicket_RotatedShare_IsRejected()
    {
        var clock = new FixedClock(new DateTimeOffset(2026, 12, 15, 12, 0, 0, TimeSpan.Zero));
        var service = CreateService(clock);
        var shareId = Guid.CreateVersion7();
        var ticket = service.IssueShare(shareId, ModuleId, "board-1", ModuleShareScopes.Viewer, rotation: 0);
        using var provider = CreateShareProvider(shareId, rotation: 1, clock: clock);
        var context = CreateShareContext(provider, ticket);

        var adopted = await ModuleAppProxy.TryAdoptFrameTicketAsync(context, ModuleId, service);

        Assert.IsFalse(adopted);
    }

    [TestMethod]
    public async Task TryAdoptFrameTicket_ExpiredShare_IsRejected()
    {
        var clock = new FixedClock(new DateTimeOffset(2026, 12, 15, 12, 0, 0, TimeSpan.Zero));
        var service = CreateService(clock);
        var shareId = Guid.CreateVersion7();
        var ticket = service.IssueShare(shareId, ModuleId, "board-1", ModuleShareScopes.Viewer, rotation: 0);
        using var provider = CreateShareProvider(
            shareId,
            rotation: 0,
            clock: clock,
            expiresAtUtc: clock.GetUtcNow().UtcDateTime.AddMinutes(-1));
        var context = CreateShareContext(provider, ticket);

        var adopted = await ModuleAppProxy.TryAdoptFrameTicketAsync(context, ModuleId, service);

        Assert.IsFalse(adopted);
    }

    private static ServiceProvider CreateShareProvider(
        Guid shareId,
        int rotation,
        TimeProvider? clock = null,
        DateTime? expiresAtUtc = null,
        DateTime? revokedAtUtc = null)
    {
        var dbName = Guid.CreateVersion7().ToString();
        var services = new ServiceCollection();
        services.AddScoped(_ => new CoreDbContext(
            new DbContextOptionsBuilder<CoreDbContext>().UseInMemoryDatabase(dbName).Options,
            new PostgreSqlNamingStrategy()));
        services.AddSingleton(clock ?? TimeProvider.System);
        var provider = services.BuildServiceProvider();

        using var scope = provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CoreDbContext>();
        db.ModuleShareLinks.Add(new ModuleShareLink
        {
            Id = shareId,
            TokenHash = "hash",
            ModuleId = ModuleId,
            ResourceId = "board-1",
            Scope = ModuleShareScopes.Viewer,
            CreatedByUserId = Guid.CreateVersion7(),
            IssuedAtUtc = DateTime.UtcNow,
            ExpiresAtUtc = expiresAtUtc,
            RevokedAtUtc = revokedAtUtc,
            Rotation = rotation,
        });
        db.SaveChanges();

        return provider;
    }

    private static HttpContext CreateShareContext(ServiceProvider provider, string ticket)
    {
        var context = new DefaultHttpContext
        {
            RequestServices = provider.CreateScope().ServiceProvider,
        };
        context.Request.Headers[ModuleAppProxy.FrameTicketHeader] = ticket;
        return context;
    }

    [TestMethod]
    public void TryValidateShare_ExpiredTicket_IsRejected()
    {
        var clock = new FixedClock(DateTimeOffset.UnixEpoch.AddYears(56));
        var service = CreateService(clock);
        var ticket = service.IssueShare(Guid.CreateVersion7(), ModuleId, "board-1", "viewer");

        clock.Advance(ModuleFrameTicketService.ShareTicketLifetime + TimeSpan.FromSeconds(1));

        Assert.IsFalse(service.TryValidateShare(ticket, ModuleId, out _));
    }

    [TestMethod]
    public void TryValidateShare_CappedByShareExpiry()
    {
        var clock = new FixedClock(DateTimeOffset.UnixEpoch.AddYears(56));
        var service = CreateService(clock);
        var ticket = service.IssueShare(
            Guid.CreateVersion7(),
            ModuleId,
            "board-1",
            "viewer",
            shareExpiresAt: clock.GetUtcNow().AddMinutes(2));

        clock.Advance(TimeSpan.FromMinutes(3));

        Assert.IsFalse(service.TryValidateShare(ticket, ModuleId, out _));
    }

    [TestMethod]
    public void IssueDirectEditing_ReturnsShortLivedUserTicket()
    {
        var clock = new FixedClock(DateTimeOffset.UnixEpoch.AddYears(56));
        var service = CreateService(clock);
        var userId = Guid.CreateVersion7();

        var (ticket, expiresAt) = service.IssueDirectEditing(userId, ModuleId);

        Assert.IsTrue(service.TryValidate(ticket, ModuleId, out var validatedUser, out var scope));
        Assert.AreEqual(userId, validatedUser);
        Assert.AreEqual(ModuleFrameScopes.Ui, scope);
        Assert.AreEqual(clock.GetUtcNow().Add(ModuleFrameTicketService.DirectEditingLifetime), expiresAt);

        clock.Advance(ModuleFrameTicketService.DirectEditingLifetime + TimeSpan.FromSeconds(1));
        Assert.IsFalse(service.TryValidate(ticket, ModuleId, out _));
    }

    [TestMethod]
    public void KeyRing_AnonymousShareAssertion_RoundTripsAndRejectsWrongAudience()
    {
        using var ring = new ModuleAssertionKeyRing();
        var shareId = Guid.CreateVersion7();

        var token = ring.MintAnonymousShare(shareId, ModuleId, "board-1");

        Assert.IsTrue(ring.TryValidateAnonymousShare(token, ModuleId, out var assertion));
        Assert.IsNotNull(assertion);
        Assert.AreEqual(shareId, assertion.ShareId);
        Assert.AreEqual("board-1", assertion.ResourceId);
        Assert.AreEqual("viewer", assertion.Scope);
        Assert.IsFalse(ring.TryValidateAnonymousShare(token, "org.example.other", out _));
    }
}
