using System.Security.Cryptography;
using System.Text.Json;
using DotNetCloud.Core.Modules.Store;
using DotNetCloud.ModulePackaging;

namespace DotNetCloud.Core.Server.Tests.Packaging;

/// <summary>
/// End-to-end verification of the <b>published</b> module store artefacts with the client verifiers.
/// </summary>
/// <remarks>
/// <para>
/// This is the only test that exercises the real signed catalogue, registry and a real package. It is
/// excluded from the normal suite (it needs network access and a pinned public key) and is run by the
/// scheduled <c>store-catalogue-compat</c> workflow, or locally:
/// </para>
/// <code>
/// DOTNETCLOUD_LIVE_STORE_KEY_ID=store-2027 \
/// DOTNETCLOUD_LIVE_STORE_PUBLIC_KEY=... \
/// dotnet test tests/DotNetCloud.Core.Server.Tests --filter 'TestCategory=LiveCatalogue'
/// </code>
/// <para>
/// A red run means the published artefacts no longer verify with the pinned key — a store-side
/// signing mistake becomes a build failure instead of a support ticket (WS-J).
/// </para>
/// </remarks>
[TestClass]
[TestCategory("LiveCatalogue")]
public class LiveCatalogueCompatibilityTests
{
    private const string DefaultIndexUrl = "https://modules.dotnetcloud.net/index/v1/index.json";

    private const string KeyIdVariable = "DOTNETCLOUD_LIVE_STORE_KEY_ID";
    private const string PublicKeyVariable = "DOTNETCLOUD_LIVE_STORE_PUBLIC_KEY";
    private const string IndexUrlVariable = "DOTNETCLOUD_LIVE_STORE_INDEX_URL";

    [TestMethod]
    public async Task PublishedIndexAndRegistry_VerifyWithThePinnedStoreKey()
    {
        var keyId = Environment.GetEnvironmentVariable(KeyIdVariable);
        var publicKey = Environment.GetEnvironmentVariable(PublicKeyVariable);

        if (string.IsNullOrWhiteSpace(keyId) || string.IsNullOrWhiteSpace(publicKey))
        {
            Assert.Inconclusive(
                $"Set {KeyIdVariable} and {PublicKeyVariable} to run the live catalogue compatibility test.");
        }

        var trustedKeys = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [keyId!] = publicKey!,
        };

        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(2) };
        var indexUrl = new Uri(
            Environment.GetEnvironmentVariable(IndexUrlVariable) is { Length: > 0 } configured
                ? configured
                : DefaultIndexUrl);

        var indexBytes = await http.GetByteArrayAsync(indexUrl);
        var indexSignatureBytes = await http.GetByteArrayAsync(new Uri(indexUrl.AbsoluteUri + ".sig"));
        var indexSignature = ReadSignature(indexSignatureBytes);

        ModuleStoreIndexReader.VerifySignature(indexBytes, indexSignature, trustedKeys);
        var index = ModuleStoreIndexReader.Parse(indexBytes);

        Assert.IsGreaterThan(0, index.Packages.Count, "the published catalogue must not be empty");

        var registryUrl = new Uri(indexUrl.GetLeftPart(UriPartial.Authority) + "/publishers.json");
        var registryBytes = await http.GetByteArrayAsync(registryUrl);
        var registrySignatureBytes = await http.GetByteArrayAsync(new Uri(registryUrl.AbsoluteUri + ".sig"));

        ModuleStorePublisherRegistryReader.VerifySignature(
            registryBytes, ReadSignature(registrySignatureBytes), trustedKeys);
        var registry = ModuleStorePublisherRegistryReader.Parse(registryBytes);

        // The mandatory-verified rule is published, so a keyed unverified publisher is a failure.
        foreach (var publisher in registry.Publishers)
        {
            Assert.IsTrue(
                publisher.Keys.Count == 0 || publisher.Verified,
                $"publisher '{publisher.Id}' lists keys but is not verified");
        }

        var (package, version) = FindInstallableVersion(index);
        await VerifyPublishedPackageAsync(http, indexUrl, registry, package, version);
    }

    private static (ModuleStoreIndexPackage Package, ModuleStoreIndexVersion Version) FindInstallableVersion(
        ModuleStoreIndex index)
    {
        foreach (var package in index.Packages)
        {
            foreach (var version in package.Versions)
            {
                if (!version.Yanked && version.Signature is not null)
                {
                    return (package, version);
                }
            }
        }

        Assert.Fail("the published catalogue lists no signed, non-withdrawn version");
        throw new InvalidOperationException();
    }

    private static async Task VerifyPublishedPackageAsync(
        HttpClient http,
        Uri indexUrl,
        ModuleStorePublisherRegistry registry,
        ModuleStoreIndexPackage package,
        ModuleStoreIndexVersion version)
    {
        var keyId = version.Signature!.KeyId!;
        var approved = registry.FindApprovedKey(keyId, DateTimeOffset.UtcNow);

        Assert.IsNotNull(approved, $"the registry does not approve the key '{keyId}' the catalogue names");
        Assert.AreEqual(
            package.Publisher?.Id,
            approved!.PublisherId,
            "the catalogue publisher and the key owner must agree");

        var downloadUri = new Uri(new Uri(indexUrl.GetLeftPart(UriPartial.Authority) + "/"), version.DownloadUrl);
        var bytes = await http.GetByteArrayAsync(downloadUri);

        Assert.AreEqual(version.Size, bytes.Length);
        Assert.AreEqual(
            version.Sha256,
            Convert.ToHexStringLower(SHA256.HashData(bytes)),
            "the published package must match the catalogue's hash");

        var directory = Path.Combine(
            Path.GetTempPath(), "dnc-live-store-" + Guid.CreateVersion7().ToString("N"));
        Directory.CreateDirectory(directory);

        try
        {
            var packagePath = Path.Combine(directory, Path.GetFileName(downloadUri.LocalPath));
            var signaturePath = ModulePackageFormat.GetSignaturePath(packagePath);

            await File.WriteAllBytesAsync(packagePath, bytes);
            await File.WriteAllTextAsync(
                signaturePath,
                ModulePackageSigner.Serialize(new ModulePackageSignatureFile
                {
                    KeyId = keyId,
                    File = Path.GetFileName(packagePath),
                    Sha256 = version.Sha256,
                    Signature = version.Signature.Value!,
                }));

            var verification = await ModulePackageVerifier.VerifyAsync(
                packagePath,
                signaturePath,
                new ModulePackageVerificationOptions
                {
                    TrustedKeys = new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        [approved!.KeyId] = approved.PublicKey,
                    },
                });

            Assert.AreEqual(
                0,
                verification.Issues.Count,
                string.Join("; ", verification.Issues.Select(issue => issue.Message)));
        }
        finally
        {
            try
            {
                Directory.Delete(directory, recursive: true);
            }
            catch (IOException)
            {
                // A leftover temp directory is harmless.
            }
        }
    }

    private static ModulePackageSignatureFile ReadSignature(byte[] bytes)
    {
        var signature = JsonSerializer.Deserialize<ModulePackageSignatureFile>(
            bytes, ModulePackageSigner.SignatureSerializerOptions);

        Assert.IsNotNull(signature, "the published signature document is empty");
        return signature!;
    }
}
