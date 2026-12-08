using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using DotNetCloud.Core.Modules.Store;
using DotNetCloud.ModulePackaging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace DotNetCloud.Core.Server.Tests.Packaging;

/// <summary>
/// Tests for the remote store client: a signed index fetched over HTTPS, cached, replayed-protected,
/// and used to download and verify packages.
/// </summary>
[TestClass]
public class RemoteModuleIndexStoreServiceTests
{
    private const string ModuleId = "org.example.receipts";
    private const string IndexUrl = "https://store.test/index/v1/index.json";
    private const string PackageUrl =
        "packages/org.example.receipts/1.0.0/org.example.receipts-1.0.0.dncpkg";

    private RemoteIndexFixture _fixture = null!;

    [TestInitialize]
    public void Setup() => _fixture = new RemoteIndexFixture();

    [TestCleanup]
    public void Cleanup() => _fixture.Dispose();

    private RemoteModuleIndexStoreService CreateService(
        StubHttpHandler handler, ModuleStoreOptions? options = null) =>
        new(
            new HttpClient(handler),
            Options.Create(options ?? _fixture.CreateOptions()),
            _fixture.Time,
            NullLogger<RemoteModuleIndexStoreService>.Instance);

    [TestMethod]
    public async Task ListPackagesAsync_SignedIndex_MapsEveryVersion()
    {
        var handler = new StubHttpHandler();
        _fixture.PublishIndex(handler);

        var packages = await CreateService(handler).ListPackagesAsync();

        Assert.AreEqual(1, packages.Count);
        var listed = packages[0];
        Assert.AreEqual(ModuleId, listed.ModuleId);
        Assert.AreEqual("1.0.0", listed.Version);
        Assert.AreEqual(RemoteIndexFixture.PackageBytes.Length, listed.SizeBytes);
        Assert.AreEqual(RemoteIndexFixture.PackageSha256, listed.Sha256);
        Assert.AreEqual("example-org", listed.PublisherId);
        Assert.AreEqual(_fixture.PublisherKey.KeyId, listed.KeyId);
        Assert.AreEqual(ModuleStoreTrustTier.Official, listed.TrustTier);
        CollectionAssert.Contains(listed.Capabilities.ToArray(), "IStorageProvider");
        Assert.IsFalse(listed.Yanked);
    }

    [TestMethod]
    public async Task ListPackagesAsync_UnknownTier_IsReportedAsUnknown()
    {
        var handler = new StubHttpHandler();
        _fixture.PublishIndex(handler, trustTier: "gold");

        var packages = await CreateService(handler).ListPackagesAsync();

        Assert.AreEqual(ModuleStoreTrustTier.Unknown, packages[0].TrustTier);
    }

    [TestMethod]
    public async Task ListPackagesAsync_OfficialTierWithoutOfficialPublisher_Throws()
    {
        var handler = new StubHttpHandler();
        _fixture.PublishIndex(handler, publisherOfficial: false);

        var error = await Assert.ThrowsExactlyAsync<ModulePackageException>(
            () => CreateService(handler).ListPackagesAsync());

        StringAssert.Contains(error.Message, "official");
    }

    [TestMethod]
    public async Task ListPackagesAsync_IndexSignedWithPreviousKey_IsAccepted()
    {
        // Rotation overlap: both the current and the previous store key are pinned, so an index
        // signed with either verifies. This is what lets a store rotate without a flag day.
        var previousKey = Ed25519Signature.GenerateKeyPair("store-previous-key");
        var handler = new StubHttpHandler();
        _fixture.PublishIndex(handler, indexKey: previousKey);

        var options = _fixture.CreateOptions();
        options.TrustedKeys[previousKey.KeyId] = previousKey.PublicKey;

        var packages = await CreateService(handler, options).ListPackagesAsync();

        Assert.AreEqual(ModuleId, packages[0].ModuleId);
    }

    [TestMethod]
    public async Task ListPackagesAsync_RevokedIndexKey_IsRejected()
    {
        var handler = new StubHttpHandler();
        _fixture.PublishIndex(handler);

        var options = _fixture.CreateOptions();
        options.RevokedKeyIds = [_fixture.StoreKey.KeyId];

        var error = await Assert.ThrowsExactlyAsync<ModulePackageException>(
            () => CreateService(handler, options).ListPackagesAsync());

        StringAssert.Contains(error.Message, "does not trust");
    }

    [TestMethod]
    public async Task ListPackagesAsync_YankedVersion_CarriesThePublishedSeverity()
    {
        var handler = new StubHttpHandler();
        _fixture.PublishIndex(handler, yanked: true, yankReason: "Credential leak", yankedSeverity: "security");

        var packages = await CreateService(handler).ListPackagesAsync();

        Assert.IsTrue(packages[0].Yanked);
        Assert.AreEqual("security", packages[0].YankSeverity);
        Assert.AreEqual("Credential leak", packages[0].YankReason);
    }

    [TestMethod]
    public async Task ListPackagesAsync_UnknownYankSeverity_IsRejected()
    {
        var handler = new StubHttpHandler();
        _fixture.PublishIndex(handler, yanked: true, yankReason: "Unknown", yankedSeverity: "catastrophe");

        var error = await Assert.ThrowsExactlyAsync<ModulePackageException>(
            () => CreateService(handler).ListPackagesAsync());

        StringAssert.Contains(error.Message, "withdrawal severity");
    }

    [TestMethod]
    public async Task ListPackagesAsync_UntrustedIndexKey_Throws()
    {
        var handler = new StubHttpHandler();
        _fixture.PublishIndex(handler, indexKey: Ed25519Signature.GenerateKeyPair("not-pinned"));

        var error = await Assert.ThrowsExactlyAsync<ModulePackageException>(
            () => CreateService(handler).ListPackagesAsync());

        StringAssert.Contains(error.Message, "does not trust");
    }

    [TestMethod]
    public async Task ListPackagesAsync_TamperedIndex_Throws()
    {
        var handler = new StubHttpHandler();
        var indexBytes = _fixture.PublishIndex(handler);

        // Change the served bytes after they were signed: the hash in the signature no longer matches.
        indexBytes[^3] ^= 0x20;

        var error = await Assert.ThrowsExactlyAsync<ModulePackageException>(
            () => CreateService(handler).ListPackagesAsync());

        StringAssert.Contains(error.Message, "SHA-256 of the served bytes");
    }

    [TestMethod]
    public async Task ListPackagesAsync_WithinTtl_UsesCache()
    {
        var handler = new StubHttpHandler();
        _fixture.PublishIndex(handler);
        var service = CreateService(handler);

        await service.ListPackagesAsync();
        var requestsAfterFirst = handler.Requests.Count;
        await service.ListPackagesAsync();

        // index + signature, plus the registry pair consulted for store-key revocation.
        Assert.IsGreaterThanOrEqualTo(2, requestsAfterFirst);
        Assert.AreEqual(requestsAfterFirst, handler.Requests.Count);
    }

    [TestMethod]
    public async Task ListPackagesAsync_AfterTtl_Refetches()
    {
        var handler = new StubHttpHandler();
        _fixture.PublishIndex(handler);
        var service = CreateService(handler);

        await service.ListPackagesAsync();
        var requestsAfterFirst = handler.Requests.Count;

        _fixture.Time.Advance(TimeSpan.FromMinutes(61));
        await service.ListPackagesAsync();

        Assert.AreEqual(requestsAfterFirst * 2, handler.Requests.Count);
    }

    [TestMethod]
    public async Task ListPackagesAsync_RefreshFailure_ServesCachedIndexWithoutRetrying()
    {
        var handler = new StubHttpHandler();
        _fixture.PublishIndex(handler);
        var service = CreateService(handler);

        await service.ListPackagesAsync();

        handler.Clear();
        _fixture.Time.Advance(TimeSpan.FromMinutes(61));

        var packages = await service.ListPackagesAsync();
        var requestsAfterFailure = handler.Requests.Count;
        await service.ListPackagesAsync();

        Assert.AreEqual(1, packages.Count);
        Assert.IsGreaterThan(0, requestsAfterFailure, "the refresh must be attempted once");
        Assert.AreEqual(
            requestsAfterFailure,
            handler.Requests.Count,
            "a dead store must not be retried on every call within the TTL");
    }

    [TestMethod]
    public async Task ListPackagesAsync_OlderGeneratedAt_Refused()
    {
        var handler = new StubHttpHandler();
        _fixture.PublishIndex(handler, generatedAt: _fixture.Now);
        var service = CreateService(handler);

        await service.ListPackagesAsync();
        _fixture.Time.Advance(TimeSpan.FromMinutes(61));

        // A replay of an older catalogue must not silently roll the store back.
        _fixture.PublishIndex(
            handler,
            generatedAt: _fixture.Now.AddHours(-5),
            sha256Override: RemoteIndexFixture.OtherSha256,
            sizeOverride: 999);

        var packages = await service.ListPackagesAsync();

        Assert.AreEqual(1, packages.Count);
        Assert.AreEqual(
            RemoteIndexFixture.PackageSha256,
            packages[0].Sha256,
            "the cached (newer) index keeps being served");
    }

    [TestMethod]
    public async Task ListPackagesAsync_AllowIndexRollback_AcceptsOlderIndex()
    {
        var handler = new StubHttpHandler();
        _fixture.PublishIndex(handler, generatedAt: _fixture.Now);
        var service = CreateService(
            handler, _fixture.CreateOptions(allowIndexRollback: true));

        await service.ListPackagesAsync();
        _fixture.Time.Advance(TimeSpan.FromMinutes(61));

        _fixture.PublishIndex(
            handler,
            generatedAt: _fixture.Now.AddHours(-5),
            sha256Override: RemoteIndexFixture.OtherSha256,
            sizeOverride: 999);

        var packages = await service.ListPackagesAsync();

        Assert.AreEqual(1, packages.Count);
        Assert.AreEqual(999, packages[0].SizeBytes, "the deliberately restored index is used");
    }

    [TestMethod]
    public async Task ListPackagesAsync_PrimaryFails_UsesMirror()
    {
        var handler = new StubHttpHandler();
        _fixture.PublishIndex(handler, indexUrl: RemoteIndexFixture.MirrorUrl);

        var service = CreateService(
            handler, _fixture.CreateOptions(publishPrimary: false));

        var packages = await service.ListPackagesAsync();

        Assert.AreEqual(1, packages.Count);
        Assert.IsTrue(handler.Requests.Any(request => request.StartsWith(RemoteIndexFixture.MirrorUrl, StringComparison.Ordinal)));
    }

    [TestMethod]
    public async Task ListPackagesAsync_ChangedIndexUrl_IgnoresCacheFromThePreviousSource()
    {
        // An administrator can change the store URL at runtime. The cache directory is shared, so
        // the previous store's catalogue must not be served as if it were the new one.
        var handler = new StubHttpHandler();
        _fixture.PublishIndex(handler);

        var first = await CreateService(handler).ListPackagesAsync();
        Assert.AreEqual(RemoteIndexFixture.PackageSha256, first[0].Sha256);

        var secondOptions = _fixture.CreateOptions();
        secondOptions.IndexUrl = RemoteIndexFixture.SecondIndexUrl;
        secondOptions.Mirrors = [];
        _fixture.PublishIndex(
            handler,
            indexUrl: RemoteIndexFixture.SecondIndexUrl,
            sha256Override: RemoteIndexFixture.OtherSha256);

        handler.Requests.Clear();
        var second = await CreateService(handler, secondOptions).ListPackagesAsync();

        Assert.AreEqual(RemoteIndexFixture.OtherSha256, second[0].Sha256);
        Assert.IsTrue(
            handler.Requests.Any(request => request.StartsWith(RemoteIndexFixture.SecondIndexUrl, StringComparison.Ordinal)),
            "the new store URL must be fetched instead of serving the previous source's cached index");
    }

    [TestMethod]
    public async Task ResolveAsync_DownloadsPackageAndWritesSignature()
    {
        var handler = new StubHttpHandler();
        _fixture.PublishIndex(handler);
        var service = CreateService(handler);

        var resolution = await service.ResolveAsync(ModuleId);

        Assert.IsNotNull(resolution);
        Assert.IsTrue(File.Exists(resolution.PackagePath));
        CollectionAssert.AreEqual(
            RemoteIndexFixture.PackageBytes,
            await File.ReadAllBytesAsync(resolution.PackagePath));

        Assert.IsNotNull(resolution.SignaturePath);
        var signature = ModulePackageSigner.Read(resolution.SignaturePath);
        Assert.AreEqual(_fixture.PublisherKey.KeyId, signature.KeyId);
        Assert.AreEqual(RemoteIndexFixture.PackageSha256, signature.Sha256);
        Assert.AreEqual(Path.GetFileName(resolution.PackagePath), signature.File);

        // The written signature must verify against the publisher key the index advertised.
        Assert.IsTrue(Ed25519Signature.Verify(
            Convert.FromHexString(signature.Sha256),
            _fixture.PublisherKey.PublicKey,
            signature.Signature));
    }

    [TestMethod]
    public async Task ResolveAsync_SecondCall_ReusesCachedPackage()
    {
        var handler = new StubHttpHandler();
        _fixture.PublishIndex(handler);
        var service = CreateService(handler);

        var first = await service.ResolveAsync(ModuleId);
        var downloadsAfterFirst = handler.Requests.Count;
        var second = await service.ResolveAsync(ModuleId);

        Assert.IsNotNull(first);
        Assert.IsNotNull(second);
        Assert.AreEqual(downloadsAfterFirst, handler.Requests.Count);
        Assert.AreEqual(first.PackagePath, second.PackagePath);
    }

    [TestMethod]
    public async Task ResolveAsync_HashMismatch_ThrowsAndLeavesNoPackage()
    {
        var handler = new StubHttpHandler();

        // Same length, different bytes: the size check passes and the hash check must reject it.
        var tampered = Enumerable.Repeat((byte)'x', RemoteIndexFixture.PackageBytes.Length).ToArray();
        _fixture.PublishIndex(handler, servedPackageOverride: tampered);

        var error = await Assert.ThrowsExactlyAsync<ModulePackageException>(
            () => CreateService(handler).ResolveAsync(ModuleId));

        StringAssert.Contains(error.Message, "does not match the signed index");

        var packageDirectory = Path.Combine(_fixture.CachePath, "packages", ModuleId, "1.0.0");

        Assert.IsFalse(
            Directory.Exists(packageDirectory)
            && Directory.EnumerateFiles(packageDirectory, "*" + ModulePackageFormat.Extension).Any(),
            "a package that fails its hash check must never be left in the cache");
    }

    [TestMethod]
    public async Task ResolveAsync_AbsoluteDownloadUrlOnAnotherHost_Throws()
    {
        var handler = new StubHttpHandler();
        _fixture.PublishIndex(handler, downloadUrl: "https://evil.test/org.example.receipts-1.0.0.dncpkg");

        var error = await Assert.ThrowsExactlyAsync<ModulePackageException>(
            () => CreateService(handler).ResolveAsync(ModuleId));

        StringAssert.Contains(error.Message, "DownloadOrigins");
    }

    [TestMethod]
    public async Task ResolveAsync_ParentTraversal_Throws()
    {
        var handler = new StubHttpHandler();
        _fixture.PublishIndex(handler, downloadUrl: "../../org.example.receipts-1.0.0.dncpkg");

        var error = await Assert.ThrowsExactlyAsync<ModulePackageException>(
            () => CreateService(handler).ResolveAsync(ModuleId));

        StringAssert.Contains(error.Message, "escapes the store root");
    }

    [TestMethod]
    public async Task ResolveAsync_UnknownModule_ReturnsNull()
    {
        var handler = new StubHttpHandler();
        _fixture.PublishIndex(handler);

        Assert.IsNull(await CreateService(handler).ResolveAsync("org.example.absent"));
    }

    [TestMethod]
    public async Task ResolveAsync_YankedVersion_IsReported()
    {
        var handler = new StubHttpHandler();
        _fixture.PublishIndex(handler, yanked: true, yankReason: "credential leak");
        var service = CreateService(handler);

        var resolution = await service.ResolveAsync(ModuleId);

        Assert.IsNotNull(resolution);
        Assert.IsTrue(resolution.Package.Yanked);
        Assert.AreEqual("credential leak", resolution.Package.YankReason);
    }

    [TestMethod]
    public async Task ResolveAsync_NoCachePathConfigured_UsesDataDirectory()
    {
        // The hardened systemd unit mounts the application directory read-only, so the default cache
        // has to live under DOTNETCLOUD_DATA_DIR — otherwise Review fails with an unhandled 500.
        var handler = new StubHttpHandler();
        _fixture.PublishIndex(handler);

        var dataDirectory = Path.Combine(_fixture.RootPath, "data");
        var options = _fixture.CreateOptions();
        options.CachePath = null;

        var previous = Environment.GetEnvironmentVariable("DOTNETCLOUD_DATA_DIR");
        try
        {
            Environment.SetEnvironmentVariable("DOTNETCLOUD_DATA_DIR", dataDirectory);

            var resolution = await CreateService(handler, options).ResolveAsync(ModuleId);

            Assert.IsNotNull(resolution);
            StringAssert.StartsWith(
                resolution.PackagePath,
                Path.Combine(dataDirectory, RemoteModuleIndexStoreService.DefaultCacheFolderName));
        }
        finally
        {
            Environment.SetEnvironmentVariable("DOTNETCLOUD_DATA_DIR", previous);
        }
    }

    [TestMethod]
    public async Task ResolveAsync_CachePathIsAFile_ThrowsActionableError()
    {
        var handler = new StubHttpHandler();
        _fixture.PublishIndex(handler);

        var options = _fixture.CreateOptions();
        options.CachePath = Path.Combine(_fixture.RootPath, "cache-is-a-file");
        await File.WriteAllTextAsync(options.CachePath, "not a directory");

        var error = await Assert.ThrowsExactlyAsync<ModulePackageException>(
            () => CreateService(handler, options).ResolveAsync(ModuleId));

        StringAssert.Contains(error.Message, "not writable");
        StringAssert.Contains(error.Message, "Modules:Store:CachePath");
    }

    // ---------------------------------------------------------------------
    // Fixtures
    // ---------------------------------------------------------------------

    /// <summary>Serves canned responses and records every request URL.</summary>
    [TestMethod]
    public async Task GetPublisherRegistryAsync_SignedRegistry_ReturnsApprovedKeys()
    {
        var handler = new StubHttpHandler();
        _fixture.PublishRegistry(handler);

        var registry = await CreateService(handler).GetPublisherRegistryAsync();

        Assert.IsNotNull(registry);
        var approved = registry.FindApprovedKey(_fixture.PublisherKey.KeyId, _fixture.Now);
        Assert.IsNotNull(approved);
        Assert.AreEqual("example-org", approved.PublisherId);
        Assert.IsTrue(approved.PublisherVerified);
        Assert.IsFalse(approved.PublisherOfficial);
    }

    [TestMethod]
    public async Task GetPublisherRegistryAsync_RegistrySignedByUntrustedKey_ReturnsNull()
    {
        var handler = new StubHttpHandler();
        _fixture.PublishRegistry(handler, signingKey: Ed25519Signature.GenerateKeyPair("not-pinned"));

        Assert.IsNull(await CreateService(handler).GetPublisherRegistryAsync());
    }

    [TestMethod]
    public async Task GetPublisherRegistryAsync_NoRegistryPublished_ReturnsNull()
    {
        var handler = new StubHttpHandler();

        Assert.IsNull(await CreateService(handler).GetPublisherRegistryAsync());
    }

    [TestMethod]
    public async Task GetPublisherRegistryAsync_TamperedRegistry_KeepsTheCachedCopy()
    {
        var handler = new StubHttpHandler();
        var original = _fixture.PublishRegistry(handler);
        var service = CreateService(handler);
        var first = await service.GetPublisherRegistryAsync();
        Assert.IsNotNull(first);

        // Same signature, different bytes: verification must fail and the cache must survive.
        handler.Map(
            RemoteIndexFixture.RegistryUrl,
            original.Concat(" "u8.ToArray()).ToArray());
        _fixture.Time.Advance(TimeSpan.FromHours(2));

        var second = await service.GetPublisherRegistryAsync();

        Assert.IsNotNull(second);
        Assert.AreEqual(first.GeneratedAt, second.GeneratedAt);
    }

    [TestMethod]
    public async Task GetPublisherRegistryAsync_OlderGeneratedAt_IsRejectedAndCacheKept()
    {
        var handler = new StubHttpHandler();
        _fixture.PublishRegistry(handler, generatedAt: _fixture.Now);
        var service = CreateService(handler);
        var first = await service.GetPublisherRegistryAsync();
        Assert.IsNotNull(first);

        _fixture.PublishRegistry(handler, generatedAt: _fixture.Now.AddHours(-2));
        _fixture.Time.Advance(TimeSpan.FromHours(2));

        var second = await service.GetPublisherRegistryAsync();

        Assert.IsNotNull(second);
        Assert.AreEqual(first.GeneratedAt, second.GeneratedAt);
    }

    [TestMethod]
    public async Task GetPublisherRegistryAsync_NewerGeneratedAt_ReplacesTheCache()
    {
        var handler = new StubHttpHandler();
        _fixture.PublishRegistry(handler, generatedAt: _fixture.Now);
        var service = CreateService(handler);
        await service.GetPublisherRegistryAsync();

        var newer = _fixture.Now.AddMinutes(5);
        _fixture.PublishRegistry(handler, generatedAt: newer);
        _fixture.Time.Advance(TimeSpan.FromHours(2));

        var second = await service.GetPublisherRegistryAsync();

        Assert.IsNotNull(second);
        Assert.AreEqual(newer, second.GeneratedAt);
    }

    // ---------------------------------------------------------------------
    // Cache integrity, store-key revocation and freshness (S-1, S-2, S-4)
    // ---------------------------------------------------------------------

    [TestMethod]
    public async Task ListPackagesAsync_TamperedIndexCache_IsRefusedAndDeleted()
    {
        var handler = new StubHttpHandler();
        _fixture.PublishIndex(handler);
        var options = _fixture.CreateOptions();

        await CreateService(handler, options).ListPackagesAsync();

        var indexPath = Path.Combine(_fixture.CachePath, "index", "index.json");
        Assert.IsTrue(File.Exists(indexPath));

        // The cache directory is inside the same-service-account boundary (S-1): a tampered copy
        // must never be served, and there is no network to refetch from.
        await File.WriteAllBytesAsync(indexPath, "tampered"u8.ToArray());
        handler.Clear();

        await Assert.ThrowsExactlyAsync<ModulePackageException>(
            () => CreateService(handler, options).ListPackagesAsync());

        Assert.IsFalse(File.Exists(indexPath), "a cache that fails verification must be deleted");
    }

    [TestMethod]
    public async Task GetPublisherRegistryAsync_TamperedRegistryCache_IsRefusedAndDeleted()
    {
        var handler = new StubHttpHandler();
        _fixture.PublishRegistry(handler);
        var options = _fixture.CreateOptions();

        Assert.IsNotNull(await CreateService(handler, options).GetPublisherRegistryAsync());

        var registryPath = Path.Combine(_fixture.CachePath, "index", "publishers.json");
        Assert.IsTrue(File.Exists(registryPath));

        await File.WriteAllBytesAsync(registryPath, "tampered"u8.ToArray());
        handler.Clear();

        Assert.IsNull(await CreateService(handler, options).GetPublisherRegistryAsync());
        Assert.IsFalse(File.Exists(registryPath), "a registry cache that fails verification must be deleted");
    }

    [TestMethod]
    public async Task ListPackagesAsync_CacheWithoutFormatVersion_IsDiscardedAndRefetched()
    {
        var handler = new StubHttpHandler();
        _fixture.PublishIndex(handler);
        var options = _fixture.CreateOptions();

        await CreateService(handler, options).ListPackagesAsync();

        var statePath = Path.Combine(_fixture.CachePath, "index", "state.json");
        await File.WriteAllTextAsync(
            statePath,
            $$"""{"fetchedAtUtc":"{{_fixture.Now:O}}","generatedAtUtc":"{{_fixture.Now:O}}","sourceUrl":"{{IndexUrl}}"}""");

        // An older build's cache has no signed bytes to re-verify; it is discarded, not trusted.
        var packages = await CreateService(handler, options).ListPackagesAsync();

        Assert.AreEqual(1, packages.Count);
        StringAssert.Contains(await File.ReadAllTextAsync(statePath), "\"formatVersion\": 2");
    }

    [TestMethod]
    public async Task ListPackagesAsync_RegistryRevokesIndexKey_IsRefusedAndNotCached()
    {
        var indexKey = Ed25519Signature.GenerateKeyPair("store-index-key");
        var registryKey = Ed25519Signature.GenerateKeyPair("store-registry-key");
        var handler = new StubHttpHandler();
        _fixture.PublishIndex(handler, indexKey: indexKey);
        _fixture.PublishRegistry(
            handler, revoked: true, revokedKeyId: indexKey.KeyId, signingKey: registryKey);

        var options = _fixture.CreateOptions();
        options.TrustedKeys[indexKey.KeyId] = indexKey.PublicKey;
        options.TrustedKeys[registryKey.KeyId] = registryKey.PublicKey;

        var error = await Assert.ThrowsExactlyAsync<ModulePackageException>(
            () => CreateService(handler, options).ListPackagesAsync());

        StringAssert.Contains(error.Message, "revoked");
        StringAssert.Contains(error.Message, "TrustedKeys");
        Assert.IsFalse(
            File.Exists(Path.Combine(_fixture.CachePath, "index", "index.json")),
            "an index the store revoked must never be cached");
    }

    [TestMethod]
    public async Task ListPackagesAsync_RegistrySignedByIndexKeyRevokingItself_IsIgnored()
    {
        // A key cannot prove its own revocation.
        var handler = new StubHttpHandler();
        _fixture.PublishIndex(handler);
        _fixture.PublishRegistry(
            handler, revoked: true, revokedKeyId: _fixture.StoreKey.KeyId, signingKey: _fixture.StoreKey);

        var packages = await CreateService(handler).ListPackagesAsync();

        Assert.AreEqual(1, packages.Count);
    }

    [TestMethod]
    public async Task GetPublisherRegistryAsync_RevocationOnRefresh_DropsTheCachedIndex()
    {
        var indexKey = Ed25519Signature.GenerateKeyPair("store-index-key");
        var registryKey = Ed25519Signature.GenerateKeyPair("store-registry-key");
        var handler = new StubHttpHandler();
        _fixture.PublishIndex(handler, indexKey: indexKey);
        _fixture.PublishRegistry(handler, signingKey: registryKey);

        var options = _fixture.CreateOptions();
        options.TrustedKeys[indexKey.KeyId] = indexKey.PublicKey;
        options.TrustedKeys[registryKey.KeyId] = registryKey.PublicKey;

        var service = CreateService(handler, options);
        await service.ListPackagesAsync();

        // The store publishes the revocation mid-run; one registry refresh must stop the catalogue.
        _fixture.PublishRegistry(
            handler,
            generatedAt: _fixture.Now.AddMinutes(5),
            revoked: true,
            revokedKeyId: indexKey.KeyId,
            signingKey: registryKey);
        _fixture.Time.Advance(TimeSpan.FromHours(2));

        await service.GetPublisherRegistryAsync();

        await Assert.ThrowsExactlyAsync<ModulePackageException>(() => service.ListPackagesAsync());
    }

    [TestMethod]
    public async Task ListPackagesAsync_CachedIndexKeyRevoked_UsesTheCacheKeyIdAndRefuses()
    {
        var indexKey = Ed25519Signature.GenerateKeyPair("store-index-key");
        var registryKey = Ed25519Signature.GenerateKeyPair("store-registry-key");
        var handler = new StubHttpHandler();
        _fixture.PublishIndex(handler, indexKey: indexKey);
        _fixture.PublishRegistry(handler, signingKey: registryKey);

        var options = _fixture.CreateOptions();
        options.TrustedKeys[indexKey.KeyId] = indexKey.PublicKey;
        options.TrustedKeys[registryKey.KeyId] = registryKey.PublicKey;

        // Prime the cache (registry does not revoke yet).
        await CreateService(handler, options).ListPackagesAsync();

        // A fresh process reads the cached index and must apply the same rule (S-2, cache path).
        // The registry TTL must have expired, otherwise the cached (pre-revocation) registry is what
        // a real instance would still be using.
        _fixture.PublishRegistry(
            handler,
            generatedAt: _fixture.Now.AddMinutes(5),
            revoked: true,
            revokedKeyId: indexKey.KeyId,
            signingKey: registryKey);
        _fixture.Time.Advance(TimeSpan.FromHours(2));

        await Assert.ThrowsExactlyAsync<ModulePackageException>(
            () => CreateService(handler, options).ListPackagesAsync());

        Assert.IsFalse(File.Exists(Path.Combine(_fixture.CachePath, "index", "index.json")));
    }

    [TestMethod]
    public async Task ListPackagesAsync_ColdCacheOlderThanFloor_IsRefused()
    {
        var handler = new StubHttpHandler();
        _fixture.PublishIndex(handler, generatedAt: _fixture.Now.AddDays(-2));

        var options = _fixture.CreateOptions();
        options.MinCatalogueGeneratedAt = _fixture.Now.AddDays(-1);

        var error = await Assert.ThrowsExactlyAsync<ModulePackageException>(
            () => CreateService(handler, options).ListPackagesAsync());

        StringAssert.Contains(error.Message, "MinCatalogueGeneratedAt");
    }

    [TestMethod]
    public async Task GetPublisherRegistryAsync_StalerThanMaxRegistryStaleAge_StopsStoreApproval()
    {
        var handler = new StubHttpHandler();
        _fixture.PublishRegistry(handler);

        var options = _fixture.CreateOptions();
        options.MaxRegistryStaleAge = TimeSpan.FromHours(1);

        var service = CreateService(handler, options);
        Assert.IsNotNull(await service.GetPublisherRegistryAsync());

        handler.Clear();
        _fixture.Time.Advance(TimeSpan.FromHours(2));

        Assert.IsNull(
            await service.GetPublisherRegistryAsync(),
            "an unreachable store must not keep granting store-approved key trust forever");
    }

    [TestMethod]
    public async Task ListPackagesAsync_IndexSignatureNamesAnotherFile_IsRefused()
    {
        var handler = new StubHttpHandler();
        _fixture.PublishIndex(handler, signatureFileName: "publishers.json");

        var error = await Assert.ThrowsExactlyAsync<ModulePackageException>(
            () => CreateService(handler).ListPackagesAsync());

        StringAssert.Contains(error.Message, "index.json");
    }

    [TestMethod]
    public async Task GetPublisherRegistryAsync_OfficialButUnverified_IsRefused()
    {
        var handler = new StubHttpHandler();
        _fixture.PublishRegistry(handler, official: true, verified: false);

        Assert.IsNull(await CreateService(handler).GetPublisherRegistryAsync());
    }

    [TestMethod]
    public async Task GetPublisherRegistryAsync_KeyedUnverifiedPublisher_IsRefused()
    {
        var handler = new StubHttpHandler();
        _fixture.PublishRegistry(handler, verified: false);

        Assert.IsNull(await CreateService(handler).GetPublisherRegistryAsync());
    }

    private sealed class StubHttpHandler : HttpMessageHandler
    {
        private readonly Dictionary<string, byte[]> _responses = new(StringComparer.Ordinal);

        public List<string> Requests { get; } = [];

        public void Map(string url, byte[] bytes) => _responses[url] = bytes;

        public void Clear()
        {
            _responses.Clear();
            Requests.Clear();
        }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var url = request.RequestUri!.AbsoluteUri;
            Requests.Add(url);

            if (!_responses.TryGetValue(url, out var bytes))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound)
                {
                    RequestMessage = request,
                });
            }

            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                RequestMessage = request,
                Content = new ByteArrayContent(bytes),
            };

            response.Content.Headers.ContentLength = bytes.Length;
            response.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");

            return Task.FromResult(response);
        }
    }

    /// <summary>A controllable clock.</summary>
    private sealed class TestTimeProvider : TimeProvider
    {
        public DateTimeOffset Now { get; private set; } = new(2026, 11, 7, 12, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;

        public void Advance(TimeSpan by) => Now += by;
    }

    /// <summary>Builds signed indices and maps them onto a <see cref="StubHttpHandler"/>.</summary>
    private sealed class RemoteIndexFixture : IDisposable
    {
        public const string MirrorUrl = "https://mirror.test/index/v1/index.json";

        public const string RegistryUrl = "https://store.test/publishers.json";

        public const string SecondIndexUrl = "https://second.test/index/v1/index.json";

        public static readonly byte[] PackageBytes =
            Encoding.UTF8.GetBytes("pretend this is a deterministic package archive");

        public static readonly string PackageSha256 =
            Convert.ToHexStringLower(SHA256.HashData(PackageBytes));

        /// <summary>A hash no real package has, used to tell two index generations apart.</summary>
        public static readonly string OtherSha256 = new('b', 64);

        private readonly string _root;

        public RemoteIndexFixture()
        {
            _root = Path.Combine(Path.GetTempPath(), "dnc-remote-store-tests-" + Guid.CreateVersion7().ToString("N"));
            Directory.CreateDirectory(_root);
        }

        public ModuleSigningKeyPair StoreKey { get; } = Ed25519Signature.GenerateKeyPair("store-test-key");

        public ModuleSigningKeyPair PublisherKey { get; } = Ed25519Signature.GenerateKeyPair("publisher-test-key");

        public TestTimeProvider Time { get; } = new();

        public DateTimeOffset Now => Time.Now;

        public string RootPath => _root;

        public string CachePath => Path.Combine(_root, "cache");

        public ModuleStoreOptions CreateOptions(
            bool allowIndexRollback = false, bool publishPrimary = true) =>
            new()
            {
                IndexUrl = publishPrimary ? IndexUrl : "https://store.test/absent/index.json",
                Mirrors = [MirrorUrl],
                CachePath = CachePath,
                IndexCacheTtl = TimeSpan.FromHours(1),
                DownloadTimeout = TimeSpan.FromSeconds(10),
                AllowIndexRollback = allowIndexRollback,
                TrustedKeys = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    [StoreKey.KeyId] = StoreKey.PublicKey,
                },
            };

        /// <summary>Publishes the index (and its package) on the stub, returning the index bytes.</summary>
        public byte[] PublishIndex(
            StubHttpHandler handler,
            DateTimeOffset? generatedAt = null,
            string indexUrl = IndexUrl,
            ModuleSigningKeyPair? indexKey = null,
            string downloadUrl = PackageUrl,
            string? sha256Override = null,
            long? sizeOverride = null,
            byte[]? servedPackageOverride = null,
            bool yanked = false,
            string? yankReason = null,
            string trustTier = "official",
            bool publisherOfficial = true,
            string yankedSeverity = "security",
            string signatureFileName = "index.json")
        {
            var sha256 = sha256Override ?? PackageSha256;
            var size = sizeOverride ?? PackageBytes.Length;

            var json = BuildIndexJson(
                generatedAt ?? Now,
                downloadUrl,
                sha256,
                size,
                yanked,
                yankReason,
                trustTier,
                publisherOfficial,
                yankedSeverity,
                Ed25519Signature.Sign(Convert.FromHexString(sha256), PublisherKey.PrivateKey));

            var indexBytes = Encoding.UTF8.GetBytes(json);
            var signature = SignatureFor(indexBytes, indexKey ?? StoreKey, signatureFileName);

            handler.Map(indexUrl, indexBytes);
            handler.Map(indexUrl + ModulePackageFormat.SignatureExtension, Serialize(signature));
            handler.Map("https://store.test/" + downloadUrl, servedPackageOverride ?? PackageBytes);

            if (!string.Equals(indexUrl, MirrorUrl, StringComparison.Ordinal))
            {
                handler.Map(MirrorUrl, indexBytes);
                handler.Map(MirrorUrl + ModulePackageFormat.SignatureExtension, Serialize(signature));
            }

            return indexBytes;
        }

        /// <summary>Publishes the publisher registry (and its signature) on the stub.</summary>
        public byte[] PublishRegistry(
            StubHttpHandler handler,
            DateTimeOffset? generatedAt = null,
            bool revoked = false,
            ModuleSigningKeyPair? signingKey = null,
            string? revokedKeyId = null,
            bool verified = true,
            bool official = false)
        {
            var bytes = Encoding.UTF8.GetBytes(
                BuildRegistryJson(generatedAt ?? Now, revoked, revokedKeyId, verified, official));
            var signature = SignatureFor(bytes, signingKey ?? StoreKey, "publishers.json");

            handler.Map(RegistryUrl, bytes);
            handler.Map(RegistryUrl + ModulePackageFormat.SignatureExtension, Serialize(signature));

            return bytes;
        }

        private string BuildRegistryJson(
            DateTimeOffset generatedAt,
            bool revoked,
            string? revokedKeyId,
            bool verified,
            bool official)
        {
            var keyRevocation = revoked
                ? $@",
                          ""revokedAt"": ""{generatedAt:O}"",
                          ""revokedReason"": ""test revocation"""
                : string.Empty;

            var revokedKeys = revoked
                ? $@",
                  ""revokedKeys"": [
                    {{ ""keyId"": ""{revokedKeyId ?? PublisherKey.KeyId}"", ""revokedAt"": ""{generatedAt:O}"", ""reason"": ""test revocation"" }}
                  ]"
                : string.Empty;

            var verifiedJson = verified ? "true" : "false";
            var officialJson = official ? "true" : "false";

            return $@"{{
                  ""schemaVersion"": 1,
                  ""generatedAt"": ""{generatedAt:O}"",
                  ""publishers"": [
                    {{
                      ""id"": ""example-org"",
                      ""name"": ""Example Org"",
                      ""url"": ""https://example.org"",
                      ""verified"": {verifiedJson},
                      ""official"": {officialJson},
                      ""keys"": [
                        {{
                          ""keyId"": ""{PublisherKey.KeyId}"",
                          ""publicKey"": ""{PublisherKey.PublicKey}"",
                          ""validFrom"": null,
                          ""validTo"": null{keyRevocation}
                        }}
                      ]
                    }}
                  ]{revokedKeys}
                }}";
        }

        private static byte[] Serialize(ModulePackageSignatureFile signature) =>
            Encoding.UTF8.GetBytes(ModulePackageSigner.Serialize(signature));

        private static ModulePackageSignatureFile SignatureFor(
            byte[] bytes, ModuleSigningKeyPair key, string fileName = "index.json")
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

        private string BuildIndexJson(
            DateTimeOffset generatedAt,
            string downloadUrl,
            string sha256,
            long size,
            bool yanked,
            string? yankReason,
            string trustTier,
            bool publisherOfficial,
            string yankedSeverity,
            string packageSignature)
        {
            var yankFields = yanked
                ? $",\n                          \"yanked\": true,\n                          \"yankReason\": \"{yankReason}\",\n                          \"yankedSeverity\": \"{yankedSeverity}\""
                : ",\n                          \"yanked\": false";

            return $$"""
                {
                  "schemaVersion": 1,
                  "generatedAt": "{{generatedAt:O}}",
                  "packages": [
                    {
                      "id": "{{ModuleId}}",
                      "name": "Receipts",
                      "publisher": { "id": "example-org", "name": "Example Org", "verified": true, "official": {{(publisherOfficial ? "true" : "false")}} },
                      "versions": [
                        {
                          "version": "1.0.0",
                          "trustTier": "{{trustTier}}",
                          "moduleApiVersion": 1,
                          "dataStore": "isolated",
                          "capabilities": ["IAuditLogger", "IStorageProvider"],
                          "userConsentScopes": [],
                          "publishedAt": "{{generatedAt:O}}",
                          "downloadUrl": "{{downloadUrl}}",
                          "size": {{size}},
                          "sha256": "{{sha256}}",
                          "signature": {
                            "keyId": "{{PublisherKey.KeyId}}",
                            "value": "{{packageSignature}}"
                          }{{yankFields}}
                        }
                      ]
                    }
                  ]
                }
                """;
        }

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(_root))
                {
                    Directory.Delete(_root, recursive: true);
                }
            }
            catch (IOException)
            {
                // A leftover temp directory is harmless.
            }
        }
    }
}
