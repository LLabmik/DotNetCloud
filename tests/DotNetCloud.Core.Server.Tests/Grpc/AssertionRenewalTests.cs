using Api = DotNetCloud.Core.Grpc.ModuleApi.V1;
using DotNetCloud.Core.Authorization;
using DotNetCloud.Core.Grpc;
using DotNetCloud.Core.Modules;
using DotNetCloud.Core.Server.Grpc.Services;
using DotNetCloud.Core.Server.ModuleLoading;
using DotNetCloud.Core.Server.Services;
using DotNetCloud.Core.Server.Supervisor;
using DotNetCloud.Core.Server.Tests.Consent;
using DotNetCloud.Core.Server.Tests.Services;
using DotNetCloud.Core.Services.ModuleApis;
using Grpc.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace DotNetCloud.Core.Server.Tests.Grpc;

/// <summary>
/// Tests for user-assertion renewal: the key ring mint/renew rules (issued-at chain cap, expiry),
/// the <c>RenewUserAssertion</c> RPC gate, and the mutable assertion holder.
/// </summary>
[TestClass]
public class AssertionRenewalTests
{
    private const string ModuleId = "dotnetcloud.ai";
    private static readonly Guid UserId = Guid.CreateVersion7();

    [TestMethod]
    public void KeyRing_Mint_RecordsIssuedAtAndOperation()
    {
        using var ring = new ModuleAssertionKeyRing();
        var issuedAt = DateTimeOffset.UtcNow.AddMinutes(-5);

        var token = ring.Mint(UserId, ModuleId, "ui", issuedAt: issuedAt);

        Assert.IsTrue(ring.TryValidate(token, ModuleId, out var assertion));
        Assert.IsNotNull(assertion);
        Assert.AreEqual(UserId, assertion!.UserId);
        Assert.AreEqual(ModuleId, assertion.Audience);
        Assert.AreEqual("ui", assertion.Operation);
        Assert.AreEqual(issuedAt.ToUnixTimeSeconds(), assertion.IssuedAtUnixSeconds);
    }

    [TestMethod]
    public void KeyRing_Renew_KeepsIdentityAndChainStartWithNewExpiry()
    {
        using var ring = new ModuleAssertionKeyRing();
        var chainStart = DateTimeOffset.UtcNow.AddMinutes(-10);
        var token = ring.Mint(UserId, ModuleId, "ui", issuedAt: chainStart);
        Assert.IsTrue(ring.TryValidate(token, ModuleId, out var original));
        Assert.IsNotNull(original);

        var renewedToken = ring.Renew(original!);

        Assert.IsNotNull(renewedToken);
        Assert.IsTrue(ring.TryValidate(renewedToken!, ModuleId, out var renewed));
        Assert.IsNotNull(renewed);
        Assert.AreEqual(original.UserId, renewed!.UserId);
        Assert.AreEqual(original.Audience, renewed.Audience);
        Assert.AreEqual(original.Operation, renewed.Operation);
        Assert.AreEqual(original.IssuedAtUnixSeconds, renewed.IssuedAtUnixSeconds, "The chain start must be copied unchanged.");
        Assert.IsTrue(renewed.ExpiresAtUnixSeconds >= original.ExpiresAtUnixSeconds);
        Assert.AreNotEqual(original.Id, renewed.Id, "A renewal is a fresh assertion.");
    }

    [TestMethod]
    public void KeyRing_Renew_ExpiredAssertion_ReturnsNull()
    {
        using var ring = new ModuleAssertionKeyRing();
        var token = ring.Mint(UserId, ModuleId, lifetime: TimeSpan.FromSeconds(-1));
        Assert.IsFalse(ring.TryValidate(token, ModuleId, out _));
        Assert.IsTrue(ModuleUserAssertions.TryReadPayload(token, out var assertion));
        Assert.IsNotNull(assertion);

        Assert.IsNull(ring.Renew(assertion!));
    }

    [TestMethod]
    public void KeyRing_Renew_PastDefaultChainCap_ReturnsNull()
    {
        using var ring = new ModuleAssertionKeyRing();
        var chainStart = DateTimeOffset.UtcNow.AddMinutes(-61);
        var token = ring.Mint(UserId, ModuleId, "act", issuedAt: chainStart);
        Assert.IsTrue(ring.TryValidate(token, ModuleId, out var assertion));

        var renewed = ring.Renew(assertion!, now: DateTimeOffset.UtcNow);

        Assert.IsNull(renewed, "non-UI operations are capped at one hour of renewal chain");
    }

    [TestMethod]
    public void KeyRing_Renew_UiOperation_AllowsTwelveHourChainAndRefusesPastIt()
    {
        using var ring = new ModuleAssertionKeyRing();
        var chainStart = DateTimeOffset.UtcNow.AddHours(-11);
        var token = ring.Mint(UserId, ModuleId, "ui", issuedAt: chainStart);
        Assert.IsTrue(ring.TryValidate(token, ModuleId, out var assertion));
        Assert.IsNotNull(ring.Renew(assertion!, now: DateTimeOffset.UtcNow));

        var oldToken = ring.Mint(UserId, ModuleId, "ui", issuedAt: DateTimeOffset.UtcNow.AddHours(-13));
        Assert.IsTrue(ring.TryValidate(oldToken, ModuleId, out var oldAssertion));
        Assert.IsNull(ring.Renew(oldAssertion!, now: DateTimeOffset.UtcNow));
    }

    [TestMethod]
    public async Task RenewUserAssertion_ValidToken_ReturnsRenewedTokenWithSameIdentity()
    {
        using var ring = new ModuleAssertionKeyRing();
        var token = ring.Mint(UserId, ModuleId, "ui");
        Assert.IsTrue(ring.TryValidate(token, ModuleId, out var original));
        var service = CreateService(ring);
        var context = RenewalContext(token);

        var response = await service.RenewUserAssertion(
            new Api.RenewUserAssertionRequest { Assertion = token },
            context);

        Assert.IsTrue(response.Success);
        Assert.AreNotEqual(token, response.Assertion);
        Assert.IsTrue(ring.TryValidate(response.Assertion, ModuleId, out var renewed));
        Assert.AreEqual(UserId, renewed!.UserId);
        Assert.AreEqual(original!.Operation, renewed.Operation);
        Assert.AreEqual(original.IssuedAtUnixSeconds, renewed.IssuedAtUnixSeconds);
    }

    [TestMethod]
    public async Task RenewUserAssertion_BodyTokenDiffersFromPresented_Refused()
    {
        using var ring = new ModuleAssertionKeyRing();
        var presented = ring.Mint(UserId, ModuleId, "ui");
        var other = ring.Mint(Guid.CreateVersion7(), ModuleId, "ui");
        var service = CreateService(ring);

        var ex = await Assert.ThrowsExactlyAsync<RpcException>(
            () => service.RenewUserAssertion(
                new Api.RenewUserAssertionRequest { Assertion = other },
                RenewalContext(presented)));

        Assert.AreEqual(StatusCode.Unauthenticated, ex.StatusCode);
    }

    [TestMethod]
    public async Task RenewUserAssertion_ExpiredToken_Refused()
    {
        using var ring = new ModuleAssertionKeyRing();
        var expired = ring.Mint(UserId, ModuleId, "ui", lifetime: TimeSpan.FromSeconds(-1));
        var service = CreateService(ring);

        var ex = await Assert.ThrowsExactlyAsync<RpcException>(
            () => service.RenewUserAssertion(
                new Api.RenewUserAssertionRequest { Assertion = expired },
                RenewalContext(expired)));

        Assert.AreEqual(StatusCode.Unauthenticated, ex.StatusCode);
    }

    [TestMethod]
    public async Task RenewUserAssertion_TokenForAnotherModule_Refused()
    {
        using var ring = new ModuleAssertionKeyRing();
        var token = ring.Mint(UserId, "dotnetcloud.files", "ui");
        var service = CreateService(ring);

        var ex = await Assert.ThrowsExactlyAsync<RpcException>(
            () => service.RenewUserAssertion(
                new Api.RenewUserAssertionRequest { Assertion = token },
                RenewalContext(token)));

        Assert.AreEqual(StatusCode.Unauthenticated, ex.StatusCode);
    }

    [TestMethod]
    public async Task RenewUserAssertion_NoKeyRing_Refused()
    {
        using var ring = new ModuleAssertionKeyRing();
        var token = ring.Mint(UserId, ModuleId, "ui");
        var service = CreateService(keyRing: null);

        var ex = await Assert.ThrowsExactlyAsync<RpcException>(
            () => service.RenewUserAssertion(
                new Api.RenewUserAssertionRequest { Assertion = token },
                RenewalContext(token)));

        Assert.AreEqual(StatusCode.Unauthenticated, ex.StatusCode);
    }

    [TestMethod]
    public async Task Holder_Update_IsVisibleToTasksSharingTheHolder()
    {
        var holder = new ModuleUserAssertionHolder("token-1");
        using var outer = ModuleUserAssertionContext.SetHolder(holder);

        Assert.AreEqual("token-1", ModuleUserAssertionContext.Current);

        var observed = await Task.Run(() =>
        {
            using var scope = ModuleUserAssertionContext.SetHolder(holder);
            holder.Update("token-2");
            return ModuleUserAssertionContext.Current;
        });

        Assert.AreEqual("token-2", observed);
        Assert.AreEqual("token-2", ModuleUserAssertionContext.Current);
    }

    [TestMethod]
    public void Holder_TryBeginRenewal_IsSingleFlight()
    {
        var holder = new ModuleUserAssertionHolder("token-1");

        Assert.IsTrue(holder.TryBeginRenewal());
        Assert.IsFalse(holder.TryBeginRenewal());
        holder.EndRenewal();
        Assert.IsTrue(holder.TryBeginRenewal());
    }

    private static TestServerCallContext RenewalContext(string presentedToken)
    {
        var context = new TestServerCallContext(
            "/dotnetcloud.moduleapi.v1.ModuleApi/RenewUserAssertion",
            new Metadata { { ModuleIdentityMetadata.UserAssertionHeader, presentedToken } });
        context.UserState["ModuleId"] = ModuleId;
        context.UserState["CallerContext"] = new CallerContext(UserId, [], CallerType.User);
        return context;
    }

    private static ModuleApiV1Service CreateService(ModuleAssertionKeyRing? keyRing)
    {
        var files = new Mock<IFilesApiClient>();
        var services = new ServiceCollection();
        services.AddScoped(_ => files.Object);
        var provider = services.BuildServiceProvider();

        var manifests = new ModuleManifestRegistry();
        var policy = ConsentTestDoubles.Policy(manifests, new ConsentTestDoubles.FakeConsentService([]));
        var fileAccess = new ModuleFileAccessService(
            provider.GetRequiredService<IServiceScopeFactory>(),
            policy,
            manifests,
            NullLogger<ModuleFileAccessService>.Instance);

        var legacy = new Mock<CoreCapabilitiesServiceImpl>(
            NullLogger<CoreCapabilitiesServiceImpl>.Instance,
            provider,
            null!,
            null!,
            ConsentTestDoubles.NoConsent());

        return new ModuleApiV1Service(
            legacy.Object,
            new ModuleHealthRegistry(TimeProvider.System),
            policy,
            fileAccess,
            NullLogger<ModuleApiV1Service>.Instance,
            assertionKeyRing: keyRing);
    }
}
