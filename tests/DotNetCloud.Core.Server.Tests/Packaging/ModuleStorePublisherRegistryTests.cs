using System.Security.Cryptography;
using System.Text.Json;
using DotNetCloud.Core.Modules.Store;
using DotNetCloud.ModulePackaging;

namespace DotNetCloud.Core.Server.Tests.Packaging;

/// <summary>
/// Tests for the signed store publisher registry: parsing, signature verification, revocation and
/// the validity window (the store-delegation trust chain).
/// </summary>
[TestClass]
public class ModuleStorePublisherRegistryTests
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    [TestMethod]
    public void Parse_ValidRegistry_ReportsPublisherKeys()
    {
        var key = Ed25519Signature.GenerateKeyPair("publisher-key");
        var bytes = Serialize(CreateRegistry(key));

        var registry = ModuleStorePublisherRegistryReader.Parse(bytes);

        Assert.AreEqual(ModuleStorePublisherRegistry.SupportedSchemaVersion, registry.SchemaVersion);
        Assert.AreEqual(1, registry.Publishers.Count);
        Assert.AreEqual("example-org", registry.Publishers[0].Id);
        Assert.AreEqual("publisher-key", registry.Publishers[0].Keys[0].KeyId);
        Assert.AreEqual(key.PublicKey, registry.Publishers[0].Keys[0].PublicKey);
    }

    [TestMethod]
    public void VerifySignature_PinnedStoreKey_ReturnsSigningKeyId()
    {
        var storeKey = Ed25519Signature.GenerateKeyPair("store-key");
        var bytes = Serialize(CreateRegistry(Ed25519Signature.GenerateKeyPair("publisher-key")));

        var keyId = ModuleStorePublisherRegistryReader.VerifySignature(
            bytes,
            Sign(bytes, storeKey),
            new Dictionary<string, string>(StringComparer.Ordinal) { [storeKey.KeyId] = storeKey.PublicKey });

        Assert.AreEqual("store-key", keyId);
    }

    [TestMethod]
    public void VerifySignature_UntrustedStoreKey_Throws()
    {
        var storeKey = Ed25519Signature.GenerateKeyPair("store-key");
        var otherKey = Ed25519Signature.GenerateKeyPair("other-key");
        var bytes = Serialize(CreateRegistry(Ed25519Signature.GenerateKeyPair("publisher-key")));

        var ex = Assert.ThrowsExactly<ModulePackageException>(() =>
            ModuleStorePublisherRegistryReader.VerifySignature(
                bytes,
                Sign(bytes, storeKey),
                new Dictionary<string, string>(StringComparer.Ordinal) { [otherKey.KeyId] = otherKey.PublicKey }));

        StringAssert.Contains(ex.Message, "does not trust");
    }

    [TestMethod]
    public void VerifySignature_WrongFileName_Throws()
    {
        var storeKey = Ed25519Signature.GenerateKeyPair("store-key");
        var bytes = Serialize(CreateRegistry(Ed25519Signature.GenerateKeyPair("publisher-key")));

        var ex = Assert.ThrowsExactly<ModulePackageException>(() =>
            ModuleStorePublisherRegistryReader.VerifySignature(
                bytes,
                Sign(bytes, storeKey, fileName: "index.json"),
                new Dictionary<string, string>(StringComparer.Ordinal) { [storeKey.KeyId] = storeKey.PublicKey }));

        StringAssert.Contains(ex.Message, "index.json");
    }

    [TestMethod]
    public void VerifySignature_TamperedDocument_Throws()
    {
        var storeKey = Ed25519Signature.GenerateKeyPair("store-key");
        var bytes = Serialize(CreateRegistry(Ed25519Signature.GenerateKeyPair("publisher-key")));
        var signature = Sign(bytes, storeKey);

        var tampered = bytes.Concat(" "u8.ToArray()).ToArray();

        var ex = Assert.ThrowsExactly<ModulePackageException>(() =>
            ModuleStorePublisherRegistryReader.VerifySignature(
                tampered,
                signature,
                new Dictionary<string, string>(StringComparer.Ordinal) { [storeKey.KeyId] = storeKey.PublicKey }));

        StringAssert.Contains(ex.Message, "differs from the signed hash");
    }

    [TestMethod]
    public void Parse_DuplicateKeyId_Throws()
    {
        var key = Ed25519Signature.GenerateKeyPair("publisher-key");
        var bytes = Serialize(new ModuleStorePublisherRegistry
        {
            GeneratedAt = DateTimeOffset.UtcNow,
            Publishers =
            [
                new ModuleStorePublisherEntry { Id = "example-org", Verified = true, Keys = [ToKey(key)] },
                new ModuleStorePublisherEntry { Id = "other-org", Verified = true, Keys = [ToKey(key)] },
            ],
        });

        var ex = Assert.ThrowsExactly<ModulePackageException>(() =>
            ModuleStorePublisherRegistryReader.Parse(bytes));

        StringAssert.Contains(ex.Message, "more than once");
    }

    [TestMethod]
    public void Parse_KeyedUnverifiedPublisher_Throws()
    {
        // S-13: an unverified publisher may never contribute an approved key.
        var key = Ed25519Signature.GenerateKeyPair("publisher-key");
        var bytes = Serialize(new ModuleStorePublisherRegistry
        {
            GeneratedAt = DateTimeOffset.UtcNow,
            Publishers =
            [
                new ModuleStorePublisherEntry { Id = "example-org", Verified = false, Keys = [ToKey(key)] },
            ],
        });

        var ex = Assert.ThrowsExactly<ModulePackageException>(() =>
            ModuleStorePublisherRegistryReader.Parse(bytes));

        StringAssert.Contains(ex.Message, "unverified publisher");
    }

    [TestMethod]
    public void Parse_OfficialButNotVerified_Throws()
    {
        var key = Ed25519Signature.GenerateKeyPair("publisher-key");
        var bytes = Serialize(new ModuleStorePublisherRegistry
        {
            GeneratedAt = DateTimeOffset.UtcNow,
            Publishers =
            [
                new ModuleStorePublisherEntry { Id = "example-org", Official = true, Verified = false },
            ],
        });

        var ex = Assert.ThrowsExactly<ModulePackageException>(() =>
            ModuleStorePublisherRegistryReader.Parse(bytes));

        StringAssert.Contains(ex.Message, "official");
    }

    [TestMethod]
    public void FindApprovedKey_WithinClockSkewOfValidityStart_IsApproved()
    {
        // S-12: instance clocks are not authoritative; a publish at the edge of a window must not be
        // refused by a host that is a few minutes behind.
        var key = Ed25519Signature.GenerateKeyPair("publisher-key");
        var registry = ModuleStorePublisherRegistryReader.Parse(Serialize(new ModuleStorePublisherRegistry
        {
            GeneratedAt = DateTimeOffset.UtcNow,
            Publishers =
            [
                new ModuleStorePublisherEntry
                {
                    Id = "example-org",
                    Verified = true,
                    Keys =
                    [
                        new ModuleStorePublisherKey
                        {
                            KeyId = key.KeyId,
                            PublicKey = key.PublicKey,
                            ValidFrom = DateTimeOffset.UtcNow.AddMinutes(2),
                        },
                    ],
                },
            ],
        }));

        Assert.IsNotNull(registry.FindApprovedKey(key.KeyId, DateTimeOffset.UtcNow));
    }

    [TestMethod]
    public void Parse_InvalidPublicKey_Throws()
    {
        var bytes = Serialize(new ModuleStorePublisherRegistry
        {
            GeneratedAt = DateTimeOffset.UtcNow,
            Publishers =
            [
                new ModuleStorePublisherEntry
                {
                    Id = "example-org",
                    Keys = [new ModuleStorePublisherKey { KeyId = "short", PublicKey = "AAAA" }],
                },
            ],
        });

        Assert.ThrowsExactly<ModulePackageException>(() =>
            ModuleStorePublisherRegistryReader.Parse(bytes));
    }

    [TestMethod]
    public void FindApprovedKey_RevokedKey_ReturnsNull()
    {
        var key = Ed25519Signature.GenerateKeyPair("publisher-key");
        var registry = ModuleStorePublisherRegistryReader.Parse(
            Serialize(CreateRegistry(key, revoked: true, reason: "key compromise")));

        Assert.IsTrue(registry.IsKeyRevoked(key.KeyId));
        Assert.AreEqual("key compromise", registry.GetRevocationReason(key.KeyId));
        Assert.IsNull(registry.FindApprovedKey(key.KeyId, DateTimeOffset.UtcNow));
        Assert.AreEqual(0, registry.GetApprovedKeys(DateTimeOffset.UtcNow).Count);
    }

    [TestMethod]
    public void FindApprovedKey_OutsideValidityWindow_ReturnsNull()
    {
        var key = Ed25519Signature.GenerateKeyPair("publisher-key");
        var registry = ModuleStorePublisherRegistryReader.Parse(Serialize(new ModuleStorePublisherRegistry
        {
            GeneratedAt = DateTimeOffset.UtcNow,
            Publishers =
            [
                new ModuleStorePublisherEntry
                {
                    Id = "example-org",
                    Verified = true,
                    Keys =
                    [
                        new ModuleStorePublisherKey
                        {
                            KeyId = key.KeyId,
                            PublicKey = key.PublicKey,
                            ValidFrom = DateTimeOffset.UtcNow.AddDays(1),
                        },
                    ],
                },
            ],
        }));

        Assert.IsTrue(registry.IsKeyListed(key.KeyId), "the key is listed, just not yet valid");
        Assert.IsNull(registry.FindApprovedKey(key.KeyId, DateTimeOffset.UtcNow));
        Assert.IsNotNull(registry.FindApprovedKey(key.KeyId, DateTimeOffset.UtcNow.AddDays(2)));
    }

    [TestMethod]
    public void ApprovedKey_ExposesPublisherAndFingerprint()
    {
        var key = Ed25519Signature.GenerateKeyPair("publisher-key");
        var registry = ModuleStorePublisherRegistryReader.Parse(Serialize(CreateRegistry(key)));

        var approved = registry.FindApprovedKey(key.KeyId, DateTimeOffset.UtcNow);

        Assert.IsNotNull(approved);
        Assert.AreEqual("example-org", approved.PublisherId);
        Assert.AreEqual(
            Convert.ToHexStringLower(SHA256.HashData(Convert.FromBase64String(key.PublicKey))),
            approved.Fingerprint);
    }

    private static ModuleStorePublisherRegistry CreateRegistry(
        ModuleSigningKeyPair key, bool revoked = false, string? reason = null) => new()
        {
            GeneratedAt = DateTimeOffset.UtcNow,
            Publishers =
            [
                new ModuleStorePublisherEntry
                {
                    Id = "example-org",
                    Name = "Example Org",
                    Verified = true,
                    Official = false,
                    Keys = [ToKey(key)],
                },
            ],
            RevokedKeys = revoked
                ? [new ModuleStoreRevokedKey { KeyId = key.KeyId, RevokedAt = DateTimeOffset.UtcNow, Reason = reason }]
                : [],
        };

    private static ModuleStorePublisherKey ToKey(ModuleSigningKeyPair key) => new()
    {
        KeyId = key.KeyId,
        PublicKey = key.PublicKey,
        ValidFrom = DateTimeOffset.UtcNow.AddDays(-1),
    };

    private static byte[] Serialize(ModuleStorePublisherRegistry registry) =>
        JsonSerializer.SerializeToUtf8Bytes(registry, JsonOptions);

    private static ModulePackageSignatureFile Sign(byte[] bytes, ModuleSigningKeyPair key, string fileName = "publishers.json")
    {
        var digest = SHA256.HashData(bytes);

        return new ModulePackageSignatureFile
        {
            KeyId = key.KeyId,
            File = fileName,
            Sha256 = Convert.ToHexStringLower(digest),
            Signature = Ed25519Signature.Sign(digest, key.PrivateKey),
        };
    }
}
