using System.Security.Cryptography;
using DotNetCloud.Core.Grpc;
using DotNetCloud.Modules.Sdk.Security;

namespace DotNetCloud.Modules.Sdk.Tests;

[TestClass]
public class AnonymousShareValidatorTests
{
    private const string ModuleId = "net.llabmik.whiteboard";

    private sealed class FixedClock : TimeProvider
    {
        private readonly DateTimeOffset _now;

        public FixedClock(DateTimeOffset now) => _now = now;

        public override DateTimeOffset GetUtcNow() => _now;
    }

    private static string Sign(
        ECDsa key,
        string audience,
        String? resourceId = "board-1",
        long? expiresAt = null,
        DateTimeOffset? issuedAt = null)
    {
        var now = issuedAt ?? DateTimeOffset.UnixEpoch.AddYears(56);
        var assertion = new ModuleAnonymousShareAssertion
        {
            ShareId = Guid.CreateVersion7(),
            ModuleId = audience,
            ResourceId = resourceId!,
            Scope = "viewer",
            IssuedAtUnixSeconds = now.ToUnixTimeSeconds(),
            ExpiresAtUnixSeconds = (expiresAt ?? now.AddMinutes(1).ToUnixTimeSeconds()),
            Id = Guid.CreateVersion7(),
        };

        return ModuleAnonymousShareAssertions.Sign(assertion, key);
    }

    [TestMethod]
    public void Validate_ValidAssertion_ReturnsViewerGrant()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var now = DateTimeOffset.UnixEpoch.AddYears(56);
        using var validator = new AnonymousShareValidator(
            ModuleId,
            Convert.ToBase64String(key.ExportSubjectPublicKeyInfo()),
            new FixedClock(now));

        var authorization = validator.Validate(Sign(key, ModuleId, issuedAt: now));

        Assert.IsNotNull(authorization);
        Assert.AreEqual(ModuleId, authorization.ModuleId);
        Assert.AreEqual("board-1", authorization.ResourceId);
        Assert.AreEqual("viewer", authorization.Scope);
    }

    [TestMethod]
    public void Validate_WrongAudience_IsRejected()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var now = DateTimeOffset.UnixEpoch.AddYears(56);
        using var validator = new AnonymousShareValidator(
            ModuleId,
            Convert.ToBase64String(key.ExportSubjectPublicKeyInfo()),
            new FixedClock(now));

        Assert.IsNull(validator.Validate(Sign(key, "org.example.other", issuedAt: now)));
    }

    [TestMethod]
    public void Validate_ExpiredAssertion_IsRejected()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var now = DateTimeOffset.UnixEpoch.AddYears(56);
        using var validator = new AnonymousShareValidator(
            ModuleId,
            Convert.ToBase64String(key.ExportSubjectPublicKeyInfo()),
            new FixedClock(now));

        var token = Sign(key, ModuleId, expiresAt: now.AddSeconds(-1).ToUnixTimeSeconds(), issuedAt: now);

        Assert.IsNull(validator.Validate(token));
    }

    [TestMethod]
    public void Validate_TamperedAssertion_IsRejected()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var now = DateTimeOffset.UnixEpoch.AddYears(56);
        using var validator = new AnonymousShareValidator(
            ModuleId,
            Convert.ToBase64String(key.ExportSubjectPublicKeyInfo()),
            new FixedClock(now));

        var token = Sign(key, ModuleId, issuedAt: now);
        var tampered = token[..^2] + (token[^1] == 'A' ? "BB" : "AA");

        Assert.IsNull(validator.Validate(tampered));
    }
}
