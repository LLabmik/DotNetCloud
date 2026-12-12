using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using DotNetCloud.Client.Core.Auth;

namespace DotNetCloud.Client.Core.Tests.Auth;

/// <summary>
/// Tests for self-signed certificate pinning (trust on first use, then require the same key).
/// </summary>
[TestClass]
public class CertificatePinStoreTests
{
    [TestMethod]
    public void IsTrusted_FirstUseThenSameCertificate_ReturnsTrue()
    {
        var host = $"pin-same-{Guid.CreateVersion7():N}.local";
        using var certificate = CreateSelfSignedCertificate();

        Assert.IsTrue(CertificatePinStore.IsTrusted(host, certificate));
        Assert.IsTrue(CertificatePinStore.IsTrusted(host, certificate));
    }

    [TestMethod]
    public void IsTrusted_DifferentCertificateAfterPin_ReturnsFalse()
    {
        var host = $"pin-diff-{Guid.CreateVersion7():N}.local";
        using var trusted = CreateSelfSignedCertificate();
        using var attacker = CreateSelfSignedCertificate();

        Assert.IsTrue(CertificatePinStore.IsTrusted(host, trusted), "the first accepted key is pinned");
        Assert.IsFalse(
            CertificatePinStore.IsTrusted(host, attacker),
            "a different key for an already-pinned host must be refused");
    }

    [TestMethod]
    public void IsTrusted_NullCertificate_ReturnsFalse()
    {
        Assert.IsFalse(CertificatePinStore.IsTrusted("pin-null.local", null));
    }

    private static X509Certificate2 CreateSelfSignedCertificate()
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest(
            "CN=dotnetcloud-pin-test",
            rsa,
            HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1);

        return request.CreateSelfSigned(
            DateTimeOffset.UtcNow.AddDays(-1),
            DateTimeOffset.UtcNow.AddDays(1));
    }
}
