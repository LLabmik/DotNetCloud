using System.Text.Json;
using DotNetCloud.Core;
using DotNetCloud.Core.Modules.Store;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace DotNetCloud.ModulePackaging;

/// <summary>
/// The remote module store client: fetches, verifies and caches the published signed index, then
/// downloads and verifies packages on demand.
/// </summary>
/// <remarks>
/// <para>
/// Trust comes from <see cref="ModuleStoreOptions.TrustedKeys"/> and nowhere else. The index is only
/// accepted when the detached <c>&lt;IndexUrl&gt;.sig</c> verifies against a pinned key, and a
/// package is only accepted when its bytes hash to the signed index entry and its own Ed25519
/// signature verifies against the same pinned key set — the second check is the installer's, so a
/// compromised index cannot inject bytes.
/// </para>
/// <para>
/// The index is cached on disk (<c>Modules:Store:CachePath</c>) for
/// <see cref="ModuleStoreOptions.IndexCacheTtl"/> so a restart does not refetch, and a failed
/// refresh falls back to the cached copy rather than breaking the admin page. An index whose
/// <c>generatedAt</c> is older than the cached one is refused (replay protection) unless
/// <see cref="ModuleStoreOptions.AllowIndexRollback"/> is set.
/// </para>
/// <para>
/// Downloaded packages and their signatures are cached beside the index, so installing the same
/// version twice costs no network traffic. Every path is derived through
/// <see cref="ModuleStorePaths"/>, which rejects path traversal from index-supplied ids and
/// versions.
/// </para>
/// </remarks>
public sealed class RemoteModuleIndexStoreService : IModuleStoreService
{
    /// <summary>The named <see cref="HttpClient"/> used by this client (for handlers and diagnostics).</summary>
    public const string HttpClientName = "ModuleStore";

    /// <summary>
    /// Folder created under <c>DOTNETCLOUD_DATA_DIR</c> for the index and package cache when
    /// <see cref="ModuleStoreOptions.CachePath"/> is not configured.
    /// </summary>
    public const string DefaultCacheFolderName = "store-cache";

    private const string DataDirEnvironmentVariable = "DOTNETCLOUD_DATA_DIR";
    private const string IndexFileName = "index.json";
    private const string CacheStateFileName = "state.json";
    private const string PublisherRegistryFileName = "publishers.json";
    private const string PublisherRegistryStateFileName = "publishers-state.json";
    private const int MaxIndexBytes = 16 * 1024 * 1024;
    private const int MaxPublisherRegistryBytes = 4 * 1024 * 1024;

    /// <summary>
    /// The on-disk cache format. Version 2 stores the exact signed byte pairs (document + detached
    /// signature) and the verifying key id, so every cache read can re-run the same verification as
    /// the network path; a cache written by an older build is discarded.
    /// </summary>
    private const int CacheFormatVersion = 2;

    /// <summary>
    /// How long a failed refresh waits before retrying, so a dead store is not hit on every call.
    /// The cached document keeps being served while its own age keeps growing (freshness floor).
    /// </summary>
    private static readonly TimeSpan FailedRefreshRetryInterval = TimeSpan.FromMinutes(1);

    private static readonly JsonSerializerOptions StateJsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
    };

    private readonly HttpClient _http;
    private readonly ModuleStoreOptions _options;
    private readonly TimeProvider _time;
    private readonly ILogger<RemoteModuleIndexStoreService> _logger;

    private readonly SemaphoreSlim _refreshGate = new(1, 1);
    private readonly SemaphoreSlim _downloadGate = new(1, 1);
    private readonly SemaphoreSlim _registryGate = new(1, 1);

    private ModuleStoreIndex? _index;
    private Uri? _downloadBaseUri;
    private DateTimeOffset _indexCachedAtUtc;
    private string? _indexKeyId;

    private ModuleStorePublisherRegistry? _publisherRegistry;
    private DateTimeOffset _publisherRegistryCachedAtUtc;
    private string? _publisherRegistryKeyId;

    private DateTimeOffset _indexRetryAfterUtc;
    private DateTimeOffset _registryRetryAfterUtc;
    private bool _staleRegistryWarningLogged;
    private bool _selfRevocationLogged;
    private readonly HashSet<string> _pinDriftWarned = new(StringComparer.Ordinal);

    /// <summary>Initializes a new instance of the <see cref="RemoteModuleIndexStoreService"/> class.</summary>
    /// <param name="http">The HTTP client used for index and package downloads.</param>
    /// <param name="options">The <c>Modules:Store</c> options.</param>
    /// <param name="timeProvider">Clock used for cache expiry and replay comparison.</param>
    /// <param name="logger">Logger.</param>
    public RemoteModuleIndexStoreService(
        HttpClient http,
        IOptions<ModuleStoreOptions> options,
        TimeProvider timeProvider,
        ILogger<RemoteModuleIndexStoreService> logger)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(options);

        _http = http;
        _options = options.Value;
        _time = timeProvider ?? TimeProvider.System;
        _logger = logger;
    }

    /// <inheritdoc/>
    public ModuleStoreSourceKind SourceKind => ModuleStoreSourceKind.RemoteIndex;

    /// <inheritdoc/>
    public string SourceId => !string.IsNullOrWhiteSpace(_options.IndexUrl)
        ? _options.IndexUrl.Trim()
        : (_options.Mirrors ?? []).FirstOrDefault(mirror => !string.IsNullOrWhiteSpace(mirror))
          ?? "remote-index";

    /// <inheritdoc/>
    public async Task<IReadOnlyList<ModuleStorePackage>> ListPackagesAsync(
        CancellationToken cancellationToken = default)
    {
        var index = await GetIndexAsync(cancellationToken);

        return index.Packages
            .SelectMany(package => (package.Versions ?? []).Select(version => Map(package, version)))
            .OrderBy(package => package.ModuleId, StringComparer.Ordinal)
            .ThenBy(package => package.Version, ModuleStoreVersionComparer.Instance)
            .ToList()
            .AsReadOnly();
    }

    /// <inheritdoc/>
    public async Task<ModuleStoreResolution?> ResolveAsync(
        string moduleId,
        string? version = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(moduleId);

        if (!ModuleStorePaths.IsSafeSegment(moduleId))
        {
            throw new ModulePackageException($"'{moduleId}' is not a valid module id.");
        }

        var index = await GetIndexAsync(cancellationToken);

        var package = index.Packages.FirstOrDefault(candidate =>
            string.Equals(candidate.Id, moduleId, StringComparison.Ordinal));

        if (package is null)
        {
            return null;
        }

        var candidates = package.Versions ?? [];

        var selected = string.IsNullOrWhiteSpace(version)
            ? candidates.OrderByDescending(candidate => candidate.Version, ModuleStoreVersionComparer.Instance)
                .FirstOrDefault()
            : candidates.FirstOrDefault(candidate =>
                string.Equals(candidate.Version, version, StringComparison.Ordinal));

        if (selected is null)
        {
            return null;
        }

        var downloadUri = ResolveDownloadUri(_downloadBaseUri!, selected.DownloadUrl);
        var fileName = Uri.UnescapeDataString(downloadUri.Segments[^1]);

        // The published file name must identify this exact module and version; anything else is a
        // catalogue that cannot be installed and is refused before a byte is downloaded.
        if (!ModulePackageFormat.TryParseFileName(fileName, out var fileNameId, out var fileNameVersion)
            || !string.Equals(fileNameId, package.Id, StringComparison.Ordinal)
            || !string.Equals(fileNameVersion, selected.Version, StringComparison.Ordinal))
        {
            throw new ModulePackageException(
                $"The store lists '{selected.DownloadUrl}' for {package.Id} {selected.Version}, "
                + "which is not a '<id>-<version>.dncpkg' file name.");
        }

        var packagePath = ModuleStorePaths.CombineUnder(
            GetPackageCacheRoot(), package.Id, selected.Version, fileName);

        // The id, version and file name all come from a remote document: re-check containment on the
        // final, fully-resolved path before anything touches the filesystem.
        var cacheRoot = GetPackageCacheRoot();
        if (!ModuleStorePaths.IsInside(cacheRoot, packagePath))
        {
            throw new ModulePackageException(
                $"The store entry for {package.Id} {selected.Version} resolves outside the package cache.");
        }

        var signaturePath = ModulePackageFormat.GetSignaturePath(packagePath);

        await _downloadGate.WaitAsync(cancellationToken);
        try
        {
            EnsureCacheDirectory(cacheRoot, Path.GetDirectoryName(packagePath)!);

            if (!await IsCachedPackageValidAsync(packagePath, selected, cancellationToken))
            {
                _logger.LogInformation(
                    "Downloading {ModuleId} {Version} from the module store ({SizeBytes} bytes)",
                    LogSanitizer.Sanitize(package.Id), LogSanitizer.Sanitize(selected.Version), selected.Size);

                await DownloadPackageAsync(downloadUri, packagePath, selected, cancellationToken);
            }

            await WriteSignatureAsync(signaturePath, package, selected, fileName, cancellationToken);
        }
        finally
        {
            _downloadGate.Release();
        }

        return new ModuleStoreResolution(
            Map(package, selected),
            packagePath,
            File.Exists(signaturePath) ? signaturePath : null);
    }

    /// <inheritdoc/>
    public async Task<ModuleStorePublisherRegistry?> GetPublisherRegistryAsync(
        CancellationToken cancellationToken = default)
    {
        if (_publisherRegistry is not null && !IsPublisherRegistryExpired())
        {
            return _publisherRegistry;
        }

        await _registryGate.WaitAsync(cancellationToken);
        try
        {
            if (_publisherRegistry is not null && !IsPublisherRegistryExpired())
            {
                return _publisherRegistry;
            }

            // A failed refresh keeps the cached copy, but a dead host must not be hit on every call.
            if (_publisherRegistry is not null && _time.GetUtcNow() < _registryRetryAfterUtc)
            {
                return DropStoreApprovalWhenTooStale();
            }

            if (_publisherRegistry is null
                && await TryReadPublisherRegistryCacheAsync(cancellationToken) is { } cached)
            {
                ApplyRegistryTrust(cached.Registry, cached.KeyId, cached.FetchedAtUtc);
                ApplyIndexKeyRevocationOnRegistryChange();

                if (!IsPublisherRegistryExpired())
                {
                    return DropStoreApprovalWhenTooStale();
                }
            }

            try
            {
                var fetched = await FetchPublisherRegistryAsync(cancellationToken);
                ApplyRegistryTrust(fetched.Registry, fetched.KeyId, _time.GetUtcNow());
                _registryRetryAfterUtc = default;

                await WritePublisherRegistryCacheAsync(fetched, cancellationToken);
                ApplyIndexKeyRevocationOnRegistryChange();
                WarnOnPinDrift(fetched.Registry);

                return _publisherRegistry;
            }
            catch (Exception ex) when (IsTransportFailure(ex) && _publisherRegistry is not null)
            {
                // Do NOT renew the timestamp: an unreachable store must not keep a stale trust
                // decision alive forever (S-4). The age keeps growing and the store-approval
                // ceiling below eventually applies.
                _logger.LogWarning(
                    "Refreshing the store publisher registry failed; serving the cached copy generated "
                    + "{GeneratedAt:u}: {Error}",
                    _publisherRegistry.GeneratedAt, LogSanitizer.Sanitize(ex.Message));

                _registryRetryAfterUtc = _time.GetUtcNow() + FailedRefreshRetryInterval;
                return DropStoreApprovalWhenTooStale();
            }
            catch (Exception ex) when (IsTransportFailure(ex))
            {
                // Fail closed: no registry means no store approval, so only locally pinned keys can
                // verify a package until the store answers again.
                _logger.LogWarning(
                    "The store publisher registry is unavailable; only locally pinned keys can verify "
                    + "package signatures: {Error}",
                    LogSanitizer.Sanitize(ex.Message));

                return null;
            }
        }
        finally
        {
            _registryGate.Release();
        }
    }

    /// <summary>
    /// Stops granting store-approved trust once the cached registry is older than
    /// <see cref="ModuleStoreOptions.MaxRegistryStaleAge"/>, keeping local pins working.
    /// </summary>
    private ModuleStorePublisherRegistry? DropStoreApprovalWhenTooStale()
    {
        var maxAge = _options.MaxRegistryStaleAge;

        if (_publisherRegistry is null || maxAge <= TimeSpan.Zero)
        {
            return _publisherRegistry;
        }

        var age = _time.GetUtcNow() - _publisherRegistryCachedAtUtc;
        if (age <= maxAge)
        {
            return _publisherRegistry;
        }

        if (!_staleRegistryWarningLogged)
        {
            _staleRegistryWarningLogged = true;
            _logger.LogWarning(
                "The store publisher registry has not been refreshed for {Age} (limit {MaxAge}); "
                + "store-approved keys are no longer trusted until the store answers again. Locally "
                + "pinned keys are unaffected.",
                age, maxAge);
        }

        _publisherRegistry = null;
        _publisherRegistryKeyId = null;
        return null;
    }

    private void ApplyRegistryTrust(
        ModuleStorePublisherRegistry registry, string keyId, DateTimeOffset fetchedAtUtc)
    {
        _publisherRegistry = registry;
        _publisherRegistryKeyId = keyId;
        _publisherRegistryCachedAtUtc = fetchedAtUtc;
        _staleRegistryWarningLogged = false;
    }

    /// <summary>
    /// Enforces the store-key revocation rule (S-2): a registry signed by a <b>different</b> pinned
    /// key may revoke the key that signed the index. A key cannot prove its own revocation.
    /// </summary>
    /// <param name="indexKeyId">The key id that signed the index.</param>
    /// <param name="sourceUrl">The index source, named in the refusal.</param>
    /// <param name="cancellationToken">The token that abandons the check.</param>
    /// <exception cref="ModulePackageException">The verified registry revokes the index key.</exception>
    private async Task EnsureIndexKeyNotRevokedAsync(
        string indexKeyId, string sourceUrl, CancellationToken cancellationToken)
    {
        // Ordering: the index has already verified; the registry URL comes from configuration, not
        // from the index, so fetching it here cannot recurse through index parsing.
        var registry = await GetPublisherRegistryAsync(cancellationToken);

        if (registry is null || _publisherRegistryKeyId is null)
        {
            // Registry unavailable or unverifiable: behaviour is exactly the pinned-keys-only rule.
            return;
        }

        if (string.Equals(_publisherRegistryKeyId, indexKeyId, StringComparison.Ordinal))
        {
            if (!_selfRevocationLogged)
            {
                _selfRevocationLogged = true;
                _logger.LogInformation(
                    "The store publisher registry is signed by '{KeyId}' and was not checked for a "
                    + "revocation of that same key; a key cannot prove its own revocation.",
                    LogSanitizer.Sanitize(indexKeyId));
            }

            return;
        }

        if (!registry.IsKeyRevoked(indexKeyId))
        {
            return;
        }

        var reason = registry.GetRevocationReason(indexKeyId);

        throw new ModulePackageException(
            $"The store index from {sourceUrl} is signed by '{indexKeyId}', which the store has revoked "
            + $"(registry signed by '{_publisherRegistryKeyId}'"
            + (string.IsNullOrWhiteSpace(reason) ? ")." : $": {reason}).")
            + " Pin the new store key in Modules:Store:TrustedKeys and remove the revoked key.");
    }

    /// <summary>
    /// Re-evaluates the in-memory index when the registry changes, so a revocation published
    /// mid-run takes effect within one registry refresh instead of waiting for the index TTL.
    /// </summary>
    private void ApplyIndexKeyRevocationOnRegistryChange()
    {
        if (_index is null
            || _indexKeyId is null
            || _publisherRegistry is null
            || _publisherRegistryKeyId is null
            || string.Equals(_publisherRegistryKeyId, _indexKeyId, StringComparison.Ordinal))
        {
            return;
        }

        if (!_publisherRegistry.IsKeyRevoked(_indexKeyId))
        {
            return;
        }

        _logger.LogWarning(
            "The store has revoked the key that signed the cached index ('{IndexKeyId}', registry "
            + "signed by '{RegistryKeyId}'); the catalogue is dropped and will be refused until a "
            + "valid index arrives.",
            LogSanitizer.Sanitize(_indexKeyId), LogSanitizer.Sanitize(_publisherRegistryKeyId));

        _index = null;
        _downloadBaseUri = null;
        _indexKeyId = null;
        _indexCachedAtUtc = default;
        DeleteIndexCacheFiles();
    }

    /// <summary>
    /// Logs once per key id when a locally pinned public key differs from the registry entry the
    /// store publishes for that id (S-10): a truncated pin otherwise fails with a generic message.
    /// </summary>
    private void WarnOnPinDrift(ModuleStorePublisherRegistry registry)
    {
        foreach (var (keyId, pinnedKey) in _options.GetEffectiveTrustedKeys())
        {
            if (_pinDriftWarned.Contains(keyId))
            {
                continue;
            }

            foreach (var publisher in registry.Publishers ?? [])
            {
                foreach (var key in publisher.Keys ?? [])
                {
                    if (!string.Equals(key.KeyId, keyId, StringComparison.Ordinal)
                        || string.Equals(key.PublicKey?.Trim(), pinnedKey, StringComparison.Ordinal))
                    {
                        continue;
                    }

                    _pinDriftWarned.Add(keyId);
                    _logger.LogWarning(
                        "The pinned public key for '{KeyId}' differs from the key the store publishes "
                        + "for that id. Verification fails closed; re-copy the key from the store if the "
                        + "pin is stale.",
                        LogSanitizer.Sanitize(keyId));
                }
            }
        }
    }

    private static ModuleStorePackage Map(
        ModuleStoreIndexPackage package, ModuleStoreIndexVersion version) =>
        new(
            package.Id,
            string.IsNullOrWhiteSpace(package.Name) ? package.Id : package.Name,
            version.Version,
            GetDisplayFileName(version.DownloadUrl),
            version.Size,
            version.Sha256,
            package.Publisher?.Id,
            version.Capabilities ?? [],
            version.UserConsentScopes ?? [],
            version.Signature?.KeyId,
            ModuleStoreTrustTiers.Parse(version.TrustTier),
            version.Yanked,
            version.Yanked ? version.YankReason ?? "Withdrawn by the store." : null,
            version.Yanked ? version.YankedSeverity ?? "deprecation" : null);

    private static string GetDisplayFileName(string downloadUrl)
    {
        var segment = downloadUrl.Split(['/', '\\', '?', '#'])[^1];
        return string.IsNullOrWhiteSpace(segment) ? downloadUrl : segment;
    }

    // ---------------------------------------------------------------------
    // Index acquisition
    // ---------------------------------------------------------------------

    private async Task<ModuleStoreIndex> GetIndexAsync(CancellationToken cancellationToken)
    {
        if (_index is not null && !IsIndexExpired())
        {
            return _index;
        }

        await _refreshGate.WaitAsync(cancellationToken);
        try
        {
            if (_index is not null && !IsIndexExpired())
            {
                return _index;
            }

            // A failed refresh keeps the cached copy, but a dead host must not be hit on every call.
            if (_index is not null && _time.GetUtcNow() < _indexRetryAfterUtc)
            {
                return _index;
            }

            if (_index is null && await TryReadCacheAsync(cancellationToken) is { } cached)
            {
                _index = cached.Index;
                _downloadBaseUri = cached.DownloadBaseUri;
                _indexCachedAtUtc = cached.FetchedAtUtc;
                _indexKeyId = cached.KeyId;

                if (!IsIndexExpired())
                {
                    return _index;
                }
            }

            var fetched = await FetchAsync(cancellationToken);

            // The index verified; before it is used, apply the store-key revocation rule against the
            // verified registry (S-2). An unavailable registry means the pinned-keys-only rule.
            await EnsureIndexKeyNotRevokedAsync(fetched.KeyId, fetched.SourceUrl, cancellationToken);

            _index = fetched.Index;
            _downloadBaseUri = fetched.DownloadBaseUri;
            _indexKeyId = fetched.KeyId;
            _indexCachedAtUtc = _time.GetUtcNow();
            _indexRetryAfterUtc = default;

            await WriteCacheAsync(fetched, cancellationToken);
            return _index;
        }
        catch (Exception ex) when (IsTransportFailure(ex) && _index is not null)
        {
            // A refresh failure never breaks the store page: the last verified index keeps being
            // served, but its timestamp is NOT renewed, so staleness keeps growing (S-4).
            _logger.LogWarning(
                "Refreshing the module store index failed; serving the cached copy generated {GeneratedAt:u}: {Error}",
                _index.GeneratedAt, LogSanitizer.Sanitize(ex.Message));

            _indexRetryAfterUtc = _time.GetUtcNow() + FailedRefreshRetryInterval;
            return _index;
        }
        finally
        {
            _refreshGate.Release();
        }
    }

    private async Task<FetchedIndex> FetchAsync(CancellationToken cancellationToken)
    {
        var candidates = GetIndexUrls();
        var errors = new List<string>();

        foreach (var candidate in candidates)
        {
            try
            {
                var indexBytes = await GetBytesAsync(candidate, MaxIndexBytes, cancellationToken);
                var signatureBytes = await GetBytesAsync(BuildSignatureUri(candidate), MaxIndexBytes, cancellationToken);

                var signature = ParseSignature(signatureBytes, "store index");
                var keyId = ModuleStoreIndexReader.VerifySignature(
                    indexBytes, signature, _options.GetEffectiveTrustedKeys());

                var index = ModuleStoreIndexReader.Parse(indexBytes);
                EnsureNoReplay(index, candidate);

                _logger.LogInformation(
                    "Module store index verified with key {KeyId}: {PackageCount} package(s), generated {GeneratedAt:u}",
                    LogSanitizer.Sanitize(keyId), index.Packages.Count, index.GeneratedAt);

                return new FetchedIndex(
                    index,
                    indexBytes,
                    signatureBytes,
                    GetDownloadBaseUri(candidate),
                    candidate.AbsoluteUri,
                    keyId);
            }
            catch (Exception ex) when (IsTransportFailure(ex))
            {
                errors.Add($"{candidate}: {ex.Message}");
                _logger.LogWarning(
                    "Module store index source {IndexUrl} failed: {Error}",
                    candidate, LogSanitizer.Sanitize(ex.Message));
            }
        }

        throw new ModulePackageException(
            "The module store index could not be fetched or verified. " + string.Join(" | ", errors));
    }

    private IReadOnlyList<Uri> GetIndexUrls()
    {
        var configured = new List<string>();

        if (!string.IsNullOrWhiteSpace(_options.IndexUrl))
        {
            configured.Add(_options.IndexUrl.Trim());
        }

        configured.AddRange((_options.Mirrors ?? [])
            .Where(mirror => !string.IsNullOrWhiteSpace(mirror))
            .Select(mirror => mirror.Trim()));

        var urls = new List<Uri>();

        foreach (var candidate in configured.Distinct(StringComparer.Ordinal))
        {
            if (!TryCreateHttpsUri(candidate, out var uri))
            {
                throw new ModulePackageException(
                    $"'{candidate}' is not a usable store index URL; an https URL is required.");
            }

            urls.Add(uri);
        }

        if (urls.Count == 0)
        {
            throw new ModulePackageException("No module store index URL is configured.");
        }

        return urls;
    }

    private void EnsureNoReplay(ModuleStoreIndex index, Uri source)
    {
        if (_options.AllowIndexRollback)
        {
            return;
        }

        // The floor is max(cached high-water mark, configured floor). On a cold cache only the
        // configured floor applies, which closes the "validly signed old document" window (S-4).
        var floor = _index?.GeneratedAt;

        if (_options.MinCatalogueGeneratedAt is { } configured
            && (floor is null || configured > floor))
        {
            floor = configured;
        }

        if (floor is { } minimum && index.GeneratedAt < minimum)
        {
            throw new ModulePackageException(
                $"The index at {source} reports generatedAt {index.GeneratedAt:u}, older than {minimum:u} "
                + "(the cached high-water mark or Modules:Store:MinCatalogueGeneratedAt). Refusing a "
                + "possible replay; a legitimate publish is always newer.");
        }
    }

    private async Task<FetchedRegistry> FetchPublisherRegistryAsync(CancellationToken cancellationToken)
    {
        var candidates = GetPublisherRegistryUrls();
        var errors = new List<string>();

        foreach (var candidate in candidates)
        {
            try
            {
                var registryBytes = await GetBytesAsync(
                    candidate, MaxPublisherRegistryBytes, cancellationToken);
                var signatureBytes = await GetBytesAsync(
                    BuildSignatureUri(candidate), MaxPublisherRegistryBytes, cancellationToken);

                var signature = ParseSignature(signatureBytes, "publisher registry");
                var keyId = ModuleStorePublisherRegistryReader.VerifySignature(
                    registryBytes, signature, _options.GetEffectiveTrustedKeys());

                var registry = ModuleStorePublisherRegistryReader.Parse(registryBytes);
                EnsureNoPublisherRegistryReplay(registry, candidate);

                _logger.LogInformation(
                    "Store publisher registry verified with key {KeyId}: {PublisherCount} publisher(s), "
                    + "{RevokedCount} revoked key(s), generated {GeneratedAt:u}",
                    LogSanitizer.Sanitize(keyId),
                    registry.Publishers.Count,
                    registry.RevokedKeys.Count,
                    registry.GeneratedAt);

                return new FetchedRegistry(
                    registry,
                    registryBytes,
                    signatureBytes,
                    candidate.AbsoluteUri,
                    keyId);
            }
            catch (Exception ex) when (IsTransportFailure(ex))
            {
                errors.Add($"{candidate}: {ex.Message}");
                _logger.LogWarning(
                    "Store publisher registry source {PublisherRegistryUrl} failed: {Error}",
                    candidate, LogSanitizer.Sanitize(ex.Message));
            }
        }

        throw new ModulePackageException(
            "The store publisher registry could not be fetched or verified. " + string.Join(" | ", errors));
    }

    private IReadOnlyList<Uri> GetPublisherRegistryUrls()
    {
        if (!string.IsNullOrWhiteSpace(_options.PublishersUrl))
        {
            if (!TryCreateHttpsUri(_options.PublishersUrl.Trim(), out var configured))
            {
                throw new ModulePackageException(
                    $"'{_options.PublishersUrl}' is not a usable Modules:Store:PublishersUrl; "
                    + "an https URL is required.");
            }

            return [configured];
        }

        // The published registry sits at the store site root, not beside the index document.
        return GetIndexUrls()
            .Select(index => new Uri(index.GetLeftPart(UriPartial.Authority) + "/" + PublisherRegistryFileName))
            .GroupBy(uri => uri.AbsoluteUri, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.First())
            .ToList();
    }

    private void EnsureNoPublisherRegistryReplay(ModuleStorePublisherRegistry registry, Uri source)
    {
        if (_options.AllowIndexRollback)
        {
            return;
        }

        var floor = _publisherRegistry?.GeneratedAt;

        if (_options.MinCatalogueGeneratedAt is { } configured
            && (floor is null || configured > floor))
        {
            floor = configured;
        }

        if (floor is { } minimum && registry.GeneratedAt < minimum)
        {
            throw new ModulePackageException(
                $"The publisher registry at {source} reports generatedAt {registry.GeneratedAt:u}, older "
                + $"than {minimum:u} (the cached high-water mark or "
                + "Modules:Store:MinCatalogueGeneratedAt). Refusing a possible replay; a legitimate "
                + "publish is always newer.");
        }
    }

    private Uri GetDownloadBaseUri(Uri indexUri)
    {
        if (!string.IsNullOrWhiteSpace(_options.DownloadBaseUrl))
        {
            if (!TryCreateHttpsUri(EnsureTrailingSlash(_options.DownloadBaseUrl.Trim()), out var configured))
            {
                throw new ModulePackageException(
                    $"'{_options.DownloadBaseUrl}' is not a usable Modules:Store:DownloadBaseUrl; an https URL is required.");
            }

            return configured;
        }

        return new Uri(indexUri.GetLeftPart(UriPartial.Authority) + "/");
    }

    private Uri ResolveDownloadUri(Uri baseUri, string downloadUrl)
    {
        if (!Uri.TryCreate(downloadUrl, UriKind.RelativeOrAbsolute, out var parsed))
        {
            throw new ModulePackageException($"The store lists an unusable download URL '{downloadUrl}'.");
        }

        Uri resolved;

        if (parsed.IsAbsoluteUri)
        {
            if (!IsAllowedScheme(parsed))
            {
                throw new ModulePackageException(
                    $"The store lists a download URL with an unsupported scheme: '{downloadUrl}'.");
            }

            resolved = parsed;
        }
        else
        {
            // A relative URL may not climb out of the store root before it is resolved.
            var segments = downloadUrl.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
            if (segments.Any(segment => string.Equals(segment, "..", StringComparison.Ordinal)
                                        || string.Equals(segment, ".", StringComparison.Ordinal)))
            {
                throw new ModulePackageException(
                    $"The store lists a download URL that escapes the store root: '{downloadUrl}'.");
            }

            resolved = new Uri(baseUri, downloadUrl);
        }

        if (!IsAllowedDownloadOrigin(resolved, baseUri))
        {
            throw new ModulePackageException(
                $"The store lists a download URL on a host this server does not accept "
                + $"({resolved.GetLeftPart(UriPartial.Authority)}); add it to Modules:Store:DownloadOrigins.");
        }

        return resolved;
    }

    private bool IsAllowedDownloadOrigin(Uri candidate, Uri baseUri)
    {
        if (SameOrigin(candidate, baseUri))
        {
            return true;
        }

        foreach (var origin in _options.DownloadOrigins ?? [])
        {
            if (Uri.TryCreate(origin?.Trim(), UriKind.Absolute, out var allowed)
                && SameOrigin(candidate, allowed))
            {
                return true;
            }
        }

        return false;
    }

    private static bool SameOrigin(Uri left, Uri right) =>
        Uri.Compare(
            left,
            right,
            UriComponents.SchemeAndServer,
            UriFormat.Unescaped,
            StringComparison.OrdinalIgnoreCase) == 0;

    private static bool SameIndexSource(Uri left, Uri right) =>
        Uri.Compare(
            left,
            right,
            UriComponents.HttpRequestUrl,
            UriFormat.Unescaped,
            StringComparison.OrdinalIgnoreCase) == 0;

    private static bool IsAllowedScheme(Uri uri) =>
        string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.Ordinal)
        || (string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.Ordinal) && uri.IsLoopback);

    private static bool TryCreateHttpsUri(string value, out Uri uri)
    {
        if (Uri.TryCreate(value, UriKind.Absolute, out var parsed) && IsAllowedScheme(parsed))
        {
            uri = parsed;
            return true;
        }

        uri = null!;
        return false;
    }

    private static string EnsureTrailingSlash(string value) =>
        value.EndsWith('/') ? value : value + "/";

    private static Uri BuildSignatureUri(Uri indexUri)
    {
        var builder = new UriBuilder(indexUri)
        {
            Path = indexUri.AbsolutePath + ModulePackageFormat.SignatureExtension,
        };

        return builder.Uri;
    }

    private static ModulePackageSignatureFile ParseSignature(byte[] signatureBytes, string documentLabel)
    {
        try
        {
            return JsonSerializer.Deserialize<ModulePackageSignatureFile>(
                       signatureBytes, ModulePackageSigner.SignatureSerializerOptions)
                   ?? throw new ModulePackageException($"The {documentLabel} signature document is empty.");
        }
        catch (JsonException ex)
        {
            throw new ModulePackageException(
                $"The {documentLabel} signature is not valid JSON: {ex.Message}");
        }
    }

    private bool IsIndexExpired() =>
        _time.GetUtcNow() - _indexCachedAtUtc >= _options.IndexCacheTtl;

    private bool IsPublisherRegistryExpired() =>
        _time.GetUtcNow() - _publisherRegistryCachedAtUtc >= _options.IndexCacheTtl;

    private static bool IsTransportFailure(Exception ex) =>
        ex is ModulePackageException
            or HttpRequestException
            or TaskCanceledException
            or IOException
            or UnauthorizedAccessException
            or JsonException;

    // ---------------------------------------------------------------------
    // Packages
    // ---------------------------------------------------------------------

    private static async Task<bool> IsCachedPackageValidAsync(
        string packagePath, ModuleStoreIndexVersion version, CancellationToken cancellationToken)
    {
        if (!File.Exists(packagePath))
        {
            return false;
        }

        var length = new FileInfo(packagePath).Length;
        if (length != version.Size)
        {
            return false;
        }

        var digest = await DeterministicPackageWriter.ComputeSha256Async(packagePath, cancellationToken);
        return string.Equals(digest, version.Sha256, StringComparison.OrdinalIgnoreCase);
    }

    private async Task DownloadPackageAsync(
        Uri downloadUri,
        string packagePath,
        ModuleStoreIndexVersion version,
        CancellationToken cancellationToken)
    {
        var temporaryPath = packagePath + ".part";

        try
        {
            await DownloadToFileAsync(downloadUri, temporaryPath, version.Size, cancellationToken);

            var length = new FileInfo(temporaryPath).Length;
            if (length != version.Size)
            {
                throw new ModulePackageException(
                    $"The store published {version.Size} bytes for {version.Version} but "
                    + $"{length} bytes were downloaded.");
            }

            var digest = await DeterministicPackageWriter.ComputeSha256Async(temporaryPath, cancellationToken);
            if (!string.Equals(digest, version.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                throw new ModulePackageException(
                    $"The download does not match the signed index: expected SHA-256 "
                    + $"{version.Sha256}, got {digest}.");
            }

            File.Move(temporaryPath, packagePath, overwrite: true);
        }
        finally
        {
            TryDelete(temporaryPath);
        }
    }

    private async Task WriteSignatureAsync(
        string signaturePath,
        ModuleStoreIndexPackage package,
        ModuleStoreIndexVersion version,
        string fileName,
        CancellationToken cancellationToken)
    {
        if (version.Signature is not { } signature
            || string.IsNullOrWhiteSpace(signature.KeyId)
            || string.IsNullOrWhiteSpace(signature.Value))
        {
            // No signature in the signed index: an unverified install is the only option, so a
            // signature left over from an earlier download must not be reused.
            TryDelete(signaturePath);
            return;
        }

        var document = new ModulePackageSignatureFile
        {
            KeyId = signature.KeyId,
            File = fileName,
            Sha256 = version.Sha256,
            Signature = signature.Value,
        };

        var temporaryPath = signaturePath + ".part";
        await File.WriteAllTextAsync(
            temporaryPath, ModulePackageSigner.Serialize(document) + Environment.NewLine, cancellationToken);
        File.Move(temporaryPath, signaturePath, overwrite: true);

        _logger.LogDebug(
            "Wrote the store signature for {ModuleId} {Version} (key {KeyId})",
            LogSanitizer.Sanitize(package.Id), LogSanitizer.Sanitize(version.Version),
            LogSanitizer.Sanitize(signature.KeyId));
    }

    // ---------------------------------------------------------------------
    // Disk cache
    // ---------------------------------------------------------------------

    /// <summary>
    /// Reads the cached index and re-runs the full network verification (signature, pin, key id,
    /// source binding, freshness and store-key revocation) on the cached bytes (S-1, S-2).
    /// </summary>
    private async Task<(ModuleStoreIndex Index, Uri DownloadBaseUri, DateTimeOffset FetchedAtUtc, string KeyId)?>
        TryReadCacheAsync(CancellationToken cancellationToken)
    {
        var indexPath = GetCachedIndexPath();
        var signaturePath = GetCachedIndexSignaturePath();
        var statePath = Path.Combine(Path.GetDirectoryName(indexPath)!, CacheStateFileName);

        if (!File.Exists(indexPath) || !File.Exists(signaturePath) || !File.Exists(statePath))
        {
            return null;
        }

        try
        {
            var state = JsonSerializer.Deserialize<CacheState>(
                await File.ReadAllTextAsync(statePath, cancellationToken), StateJsonOptions);

            if (state is null || state.FormatVersion != CacheFormatVersion || string.IsNullOrWhiteSpace(state.KeyId))
            {
                // A cache written by an older build (or a hand-made one) is discarded, not trusted.
                DeleteIndexCacheFiles();
                return null;
            }

            var indexBytes = await File.ReadAllBytesAsync(indexPath, cancellationToken);
            var signatureBytes = await File.ReadAllBytesAsync(signaturePath, cancellationToken);

            var signature = ParseSignature(signatureBytes, "cached store index");
            var keyId = ModuleStoreIndexReader.VerifySignature(
                indexBytes, signature, _options.GetEffectiveTrustedKeys());

            if (!string.Equals(keyId, state.KeyId, StringComparison.Ordinal))
            {
                _logger.LogWarning(
                    "The cached store index at {Path} was not signed by the key its state records; "
                    + "it will be refetched.",
                    indexPath);
                DeleteIndexCacheFiles();
                return null;
            }

            var index = ModuleStoreIndexReader.Parse(indexBytes);

            var sourceUri = Uri.TryCreate(state.SourceUrl, UriKind.Absolute, out var parsed)
                ? parsed
                : GetIndexUrls()[0];

            // The cache belongs to the source that produced it. An administrator can change the
            // store URL at runtime, and serving another store's catalogue from this directory
            // would make the new URL look like it did nothing until IndexCacheTtl expired.
            if (!GetIndexUrls().Any(configured => SameIndexSource(configured, sourceUri)))
            {
                _logger.LogInformation(
                    "The cached module store index at {Path} belongs to a different store source; it will be refetched.",
                    indexPath);
                return null;
            }

            EnsureNoReplay(index, sourceUri);

            // Same rule as the network path: a verified registry may revoke the cached index key.
            try
            {
                await EnsureIndexKeyNotRevokedAsync(keyId, state.SourceUrl ?? sourceUri.AbsoluteUri, cancellationToken);
            }
            catch (ModulePackageException)
            {
                DeleteIndexCacheFiles();
                return null;
            }

            return (index, GetDownloadBaseUri(sourceUri), state.FetchedAtUtc, keyId);
        }
        catch (Exception ex) when (ex is JsonException or IOException or ModulePackageException
                                       or UnauthorizedAccessException)
        {
            _logger.LogWarning(
                "The cached module store index at {Path} is unusable and will be refetched: {Error}",
                indexPath, LogSanitizer.Sanitize(ex.Message));

            DeleteIndexCacheFiles();
            return null;
        }
    }

    private async Task WriteCacheAsync(FetchedIndex fetched, CancellationToken cancellationToken)
    {
        try
        {
            var indexPath = GetCachedIndexPath();
            var signaturePath = GetCachedIndexSignaturePath();
            var directory = Path.GetDirectoryName(indexPath)!;
            Directory.CreateDirectory(directory);

            var state = new CacheState
            {
                FormatVersion = CacheFormatVersion,
                FetchedAtUtc = _time.GetUtcNow(),
                GeneratedAtUtc = fetched.Index.GeneratedAt,
                SourceUrl = fetched.SourceUrl,
                KeyId = fetched.KeyId,
            };

            var temporaryIndexPath = indexPath + ".part";
            var temporarySignaturePath = signaturePath + ".part";
            var temporaryStatePath = Path.Combine(directory, CacheStateFileName) + ".part";

            // The cache holds the exact bytes that were verified plus the detached signature, so a
            // later read can prove they are still the store's bytes rather than trusting this
            // directory's contents (S-1).
            await File.WriteAllBytesAsync(temporaryIndexPath, fetched.IndexBytes, cancellationToken);
            await File.WriteAllBytesAsync(temporarySignaturePath, fetched.SignatureBytes, cancellationToken);

            await File.WriteAllTextAsync(
                temporaryStatePath,
                JsonSerializer.Serialize(state, StateJsonOptions) + Environment.NewLine,
                cancellationToken);

            File.Move(temporaryIndexPath, indexPath, overwrite: true);
            File.Move(temporarySignaturePath, signaturePath, overwrite: true);
            File.Move(temporaryStatePath, Path.Combine(directory, CacheStateFileName), overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // A cache that cannot be written costs a refetch next start; it must not fail the request.
            _logger.LogWarning(
                "Could not cache the module store index: {Error}", LogSanitizer.Sanitize(ex.Message));
        }
    }

    /// <summary>
    /// Reads the cached publisher registry and re-verifies its signature before it can grant key
    /// trust (S-1). An unverifiable cache is deleted, never served.
    /// </summary>
    private async Task<(ModuleStorePublisherRegistry Registry, DateTimeOffset FetchedAtUtc, string KeyId)?>
        TryReadPublisherRegistryCacheAsync(CancellationToken cancellationToken)
    {
        var registryPath = GetCachedPublisherRegistryPath();
        var signaturePath = GetCachedPublisherRegistrySignaturePath();
        var statePath = Path.Combine(Path.GetDirectoryName(registryPath)!, PublisherRegistryStateFileName);

        if (!File.Exists(registryPath) || !File.Exists(signaturePath) || !File.Exists(statePath))
        {
            return null;
        }

        try
        {
            var state = JsonSerializer.Deserialize<CacheState>(
                await File.ReadAllTextAsync(statePath, cancellationToken), StateJsonOptions);

            if (state is null || state.FormatVersion != CacheFormatVersion || string.IsNullOrWhiteSpace(state.KeyId))
            {
                DeletePublisherRegistryCacheFiles();
                return null;
            }

            var registryBytes = await File.ReadAllBytesAsync(registryPath, cancellationToken);
            var signatureBytes = await File.ReadAllBytesAsync(signaturePath, cancellationToken);

            var signature = ParseSignature(signatureBytes, "cached publisher registry");
            var keyId = ModuleStorePublisherRegistryReader.VerifySignature(
                registryBytes, signature, _options.GetEffectiveTrustedKeys());

            if (!string.Equals(keyId, state.KeyId, StringComparison.Ordinal))
            {
                _logger.LogWarning(
                    "The cached publisher registry at {Path} was not signed by the key its state records; "
                    + "it will be refetched.",
                    registryPath);
                DeletePublisherRegistryCacheFiles();
                return null;
            }

            var registry = ModuleStorePublisherRegistryReader.Parse(registryBytes);

            var sourceUri = Uri.TryCreate(state.SourceUrl, UriKind.Absolute, out var parsed) ? parsed : null;

            // Same rule as the index cache: a registry cached from another store source must not be
            // served after the administrator changes the URL.
            if (sourceUri is null
                || !GetPublisherRegistryUrls().Any(configured => SameIndexSource(configured, sourceUri)))
            {
                _logger.LogInformation(
                    "The cached publisher registry at {Path} belongs to a different store source; it will be refetched.",
                    registryPath);
                return null;
            }

            EnsureNoPublisherRegistryReplay(registry, sourceUri);

            return (registry, state.FetchedAtUtc, keyId);
        }
        catch (Exception ex) when (ex is JsonException or IOException or ModulePackageException
                                       or UnauthorizedAccessException)
        {
            _logger.LogWarning(
                "The cached publisher registry at {Path} is unusable and will be refetched: {Error}",
                registryPath, LogSanitizer.Sanitize(ex.Message));

            DeletePublisherRegistryCacheFiles();
            return null;
        }
    }

    private async Task WritePublisherRegistryCacheAsync(
        FetchedRegistry fetched, CancellationToken cancellationToken)
    {
        try
        {
            var registryPath = GetCachedPublisherRegistryPath();
            var signaturePath = GetCachedPublisherRegistrySignaturePath();
            var directory = Path.GetDirectoryName(registryPath)!;
            Directory.CreateDirectory(directory);

            var state = new CacheState
            {
                FormatVersion = CacheFormatVersion,
                FetchedAtUtc = _time.GetUtcNow(),
                GeneratedAtUtc = fetched.Registry.GeneratedAt,
                SourceUrl = fetched.SourceUrl,
                KeyId = fetched.KeyId,
            };

            var temporaryRegistryPath = registryPath + ".part";
            var temporarySignaturePath = signaturePath + ".part";
            var temporaryStatePath = Path.Combine(directory, PublisherRegistryStateFileName) + ".part";

            await File.WriteAllBytesAsync(temporaryRegistryPath, fetched.RegistryBytes, cancellationToken);
            await File.WriteAllBytesAsync(temporarySignaturePath, fetched.SignatureBytes, cancellationToken);

            await File.WriteAllTextAsync(
                temporaryStatePath,
                JsonSerializer.Serialize(state, StateJsonOptions) + Environment.NewLine,
                cancellationToken);

            File.Move(temporaryRegistryPath, registryPath, overwrite: true);
            File.Move(temporarySignaturePath, signaturePath, overwrite: true);
            File.Move(temporaryStatePath, Path.Combine(directory, PublisherRegistryStateFileName), overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            _logger.LogWarning(
                "Could not cache the store publisher registry: {Error}", LogSanitizer.Sanitize(ex.Message));
        }
    }

    private void DeleteIndexCacheFiles() =>
        DeleteCacheFiles(
            GetCachedIndexPath(),
            GetCachedIndexSignaturePath(),
            Path.Combine(Path.GetDirectoryName(GetCachedIndexPath())!, CacheStateFileName));

    private void DeletePublisherRegistryCacheFiles() =>
        DeleteCacheFiles(
            GetCachedPublisherRegistryPath(),
            GetCachedPublisherRegistrySignaturePath(),
            Path.Combine(Path.GetDirectoryName(GetCachedPublisherRegistryPath())!, PublisherRegistryStateFileName));

    private static void DeleteCacheFiles(params string[] paths)
    {
        foreach (var path in paths)
        {
            TryDelete(path);
        }
    }

    private string GetCachedPublisherRegistryPath() =>
        Path.Combine(GetCacheRoot(), "index", PublisherRegistryFileName);

    private string GetCachedPublisherRegistrySignaturePath() =>
        Path.Combine(GetCacheRoot(), "index", PublisherRegistryFileName + ModulePackageFormat.SignatureExtension);

    private string GetCachedIndexPath() =>
        Path.Combine(GetCacheRoot(), "index", IndexFileName);

    private string GetCachedIndexSignaturePath() =>
        Path.Combine(GetCacheRoot(), "index", IndexFileName + ModulePackageFormat.SignatureExtension);
    private string GetPackageCacheRoot() =>
        Path.Combine(GetCacheRoot(), "packages");

    private string GetCacheRoot()
    {
        var configured = _options.CachePath;

        if (!string.IsNullOrWhiteSpace(configured))
        {
            return Path.IsPathRooted(configured)
                ? Path.GetFullPath(configured)
                : Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, configured));
        }

        // The server runs under a hardened systemd unit (ProtectSystem=strict) that mounts the
        // application directory read-only, so a cache beside the binaries cannot be created — the
        // failure only showed up when an administrator pressed Review, as a generic error. Default to
        // the writable data directory instead, and fall back beside the binaries only for standalone
        // runs (development, Windows) that set neither.
        var dataDirectory = Environment.GetEnvironmentVariable(DataDirEnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(dataDirectory))
        {
            return Path.GetFullPath(Path.Combine(dataDirectory, DefaultCacheFolderName));
        }

        return Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, DefaultCacheFolderName));
    }

    /// <summary>
    /// Creates the cache directory a download needs, turning a read-only or permission failure into
    /// an actionable <see cref="ModulePackageException"/> instead of an unhandled 500.
    /// </summary>
    /// <param name="cacheRoot">The configured cache root, named in the error.</param>
    /// <param name="directory">The directory the package is written to.</param>
    private static void EnsureCacheDirectory(string cacheRoot, string directory)
    {
        try
        {
            Directory.CreateDirectory(directory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ModulePackageException(
                $"The module store cache directory '{cacheRoot}' is not writable: {ex.Message} "
                + "Set Modules:Store:CachePath to a directory the service account can write.");
        }
    }

    // ---------------------------------------------------------------------
    // HTTP
    // ---------------------------------------------------------------------

    private async Task<byte[]> GetBytesAsync(Uri uri, int maxBytes, CancellationToken cancellationToken)
    {
        using var timeout = CreateTimeoutSource(cancellationToken);
        using var response = await _http.GetAsync(
            uri, HttpCompletionOption.ResponseHeadersRead, timeout.Token);

        response.EnsureSuccessStatusCode();

        if (response.Content.Headers.ContentLength is { } declaredLength && declaredLength > maxBytes)
        {
            throw new ModulePackageException(
                $"The response from {uri.GetLeftPart(UriPartial.Path)} is {declaredLength} bytes; the limit is {maxBytes}.");
        }

        await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
        using var buffer = new MemoryStream();

        var chunk = new byte[81920];
        int read;

        while ((read = await stream.ReadAsync(chunk, timeout.Token)) > 0)
        {
            if (buffer.Length + read > maxBytes)
            {
                throw new ModulePackageException(
                    $"The response from {uri.GetLeftPart(UriPartial.Path)} exceeds the {maxBytes}-byte limit.");
            }

            buffer.Write(chunk, 0, read);
        }

        return buffer.ToArray();
    }

    private async Task DownloadToFileAsync(
        Uri uri, string destinationPath, long expectedBytes, CancellationToken cancellationToken)
    {
        using var timeout = CreateTimeoutSource(cancellationToken);
        using var response = await _http.GetAsync(
            uri, HttpCompletionOption.ResponseHeadersRead, timeout.Token);

        response.EnsureSuccessStatusCode();

        if (response.Content.Headers.ContentLength is { } declaredLength && declaredLength > expectedBytes)
        {
            throw new ModulePackageException(
                $"The download reports {declaredLength} bytes but the index published {expectedBytes}.");
        }

        await using var source = await response.Content.ReadAsStreamAsync(timeout.Token);
        await using var destination = new FileStream(
            destinationPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);

        var chunk = new byte[81920];
        long total = 0;
        int read;

        while ((read = await source.ReadAsync(chunk, timeout.Token)) > 0)
        {
            total += read;

            if (total > expectedBytes)
            {
                throw new ModulePackageException(
                    $"The download exceeded the {expectedBytes} bytes the index published.");
            }

            await destination.WriteAsync(chunk.AsMemory(0, read), timeout.Token);
        }
    }

    private CancellationTokenSource CreateTimeoutSource(CancellationToken cancellationToken)
    {
        var source = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        source.CancelAfter(_options.DownloadTimeout);
        return source;
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best-effort cleanup; a leftover .part file is overwritten by the next attempt.
        }
    }

    /// <summary>A verified index plus the exact bytes needed to cache and re-verify it.</summary>
    private sealed record FetchedIndex(
        ModuleStoreIndex Index,
        byte[] IndexBytes,
        byte[] SignatureBytes,
        Uri DownloadBaseUri,
        string SourceUrl,
        string KeyId);

    /// <summary>A verified registry plus the exact bytes needed to cache and re-verify it.</summary>
    private sealed record FetchedRegistry(
        ModuleStorePublisherRegistry Registry,
        byte[] RegistryBytes,
        byte[] SignatureBytes,
        string SourceUrl,
        string KeyId);

    /// <summary>The persisted cache metadata for the last verified index or registry.</summary>
    private sealed class CacheState
    {
        /// <summary>Gets the cache format version; a mismatch discards the cache.</summary>
        public int FormatVersion { get; init; }

        /// <summary>Gets or sets when the document was fetched.</summary>
        public DateTimeOffset FetchedAtUtc { get; init; }

        /// <summary>Gets or sets the document's own <c>generatedAt</c>.</summary>
        public DateTimeOffset GeneratedAtUtc { get; init; }

        /// <summary>Gets or sets the URL the copy came from.</summary>
        public string? SourceUrl { get; init; }

        /// <summary>Gets or sets the id of the pin that verified the cached bytes.</summary>
        public string? KeyId { get; init; }
    }
}
