using DotNetCloud.Core.Modules.Ui;
using DotNetCloud.Core.Server.Proxy;
using DotNetCloud.Core.Server.Supervisor;
using Microsoft.AspNetCore.DataProtection;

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
        Assert.IsFalse(service.TryValidateShare(ticket, "dotnetcloud.email", out _));
        Assert.IsFalse(service.TryValidate(ticket, ModuleId, out _), "a share ticket is not a user ticket");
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
