using System.Security.Cryptography;
using DotNetCloud.Core.Grpc;

namespace DotNetCloud.Core.Server.Supervisor;

/// <summary>
/// Holds the core's assertion-signing key and mints end-user assertions for module calls.
/// </summary>
/// <remarks>
/// <para>
/// Only the core has the private half. Modules receive the public half at launch (through
/// <see cref="ModuleIdentityMetadata.AssertionPublicKeyEnvironmentVariable"/>) and can therefore
/// verify an assertion but never produce one — which is what makes "the module says it is acting
/// for user X" a claim the core can actually trust.
/// </para>
/// <para>
/// The key pair lives for the lifetime of the core process. Assertions are short-lived, so a core
/// restart simply invalidates the outstanding ones and every module picks up the new public key
/// when it is relaunched.
/// </para>
/// <para>
/// Public so the core-to-module API clients (<c>FilesGrpcApiClient</c> and any future sibling) can
/// take it as a constructor dependency; <c>DotNetCloud.Core.Server</c> is not shipped to modules, so
/// this does not widen what a module can reach.
/// </para>
/// </remarks>
public sealed class ModuleAssertionKeyRing : IDisposable
{
    /// <summary>How long a freshly minted assertion stays valid.</summary>
    public static readonly TimeSpan DefaultLifetime = TimeSpan.FromSeconds(60);

    /// <summary>Maximum lifetime of a renewal chain for browser UI operations.</summary>
    public static readonly TimeSpan MaxUiRenewalChain = TimeSpan.FromHours(12);

    /// <summary>Maximum lifetime of a renewal chain for any other operation.</summary>
    public static readonly TimeSpan MaxRenewalChain = TimeSpan.FromHours(1);

    /// <summary>The operations that may renew for the longer chain.</summary>
    private static readonly HashSet<string> UiOperations = new(StringComparer.OrdinalIgnoreCase)
    {
        "ui",
        "ui-read"
    };

    /// <summary>The operation value used when a call is not further narrowed.</summary>
    public const string DefaultOperation = "act";

    private readonly ECDsa _key;
    private bool _disposed;

    public ModuleAssertionKeyRing()
    {
        _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        PublicKeyBase64 = Convert.ToBase64String(_key.ExportSubjectPublicKeyInfo());
    }

    /// <summary>
    /// Gets the public key, in SubjectPublicKeyInfo form, base64 encoded.
    /// </summary>
    public string PublicKeyBase64 { get; }

    /// <summary>
    /// Mints a signed assertion for <paramref name="userId"/> scoped to <paramref name="audience"/>.
    /// </summary>
    /// <param name="userId">The end-user identifier.</param>
    /// <param name="audience">The module the assertion is valid for.</param>
    /// <param name="operation">Optional coarse operation scope.</param>
    /// <param name="lifetime">Optional lifetime override.</param>
    /// <param name="issuedAt">Optional chain start; defaults to now.</param>
    /// <returns>The signed compact token.</returns>
    public string Mint(
        Guid userId,
        string audience,
        string operation = DefaultOperation,
        TimeSpan? lifetime = null,
        DateTimeOffset? issuedAt = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(audience);

        if (userId == Guid.Empty)
        {
            throw new ArgumentException("An assertion cannot name an empty user id.", nameof(userId));
        }

        var now = DateTimeOffset.UtcNow;
        var chainStart = issuedAt ?? now;
        var assertion = new ModuleUserAssertion
        {
            UserId = userId,
            Audience = audience,
            Operation = operation,
            IssuedAtUnixSeconds = chainStart.ToUnixTimeSeconds(),
            ExpiresAtUnixSeconds = now
                .Add(lifetime ?? DefaultLifetime)
                .ToUnixTimeSeconds(),
            Id = Guid.CreateVersion7(),
        };

        return ModuleUserAssertions.Sign(assertion, _key);
    }

    /// <summary>
    /// Renews a verified assertion: same user, audience and operation, the original chain start,
    /// and a fresh expiry. Returns <see langword="null"/> once the renewal chain cap is reached
    /// or the assertion is already expired.
    /// </summary>
    /// <param name="assertion">The verified assertion to renew.</param>
    /// <param name="now">Optional clock value for tests.</param>
    /// <param name="lifetime">Optional lifetime override.</param>
    /// <returns>The freshly signed token, or <see langword="null"/> when renewal is refused.</returns>
    public string? Renew(
        ModuleUserAssertion assertion,
        DateTimeOffset? now = null,
        TimeSpan? lifetime = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(assertion);

        var current = now ?? DateTimeOffset.UtcNow;
        if (assertion.UserId == Guid.Empty
            || string.IsNullOrWhiteSpace(assertion.Audience)
            || DateTimeOffset.FromUnixTimeSeconds(assertion.ExpiresAtUnixSeconds) <= current)
        {
            return null;
        }

        var chainStartSeconds = assertion.IssuedAtUnixSeconds > 0
            ? assertion.IssuedAtUnixSeconds
            : assertion.ExpiresAtUnixSeconds - (long)DefaultLifetime.TotalSeconds;
        var chainAge = current.ToUnixTimeSeconds() - chainStartSeconds;
        var maxChain = UiOperations.Contains(assertion.Operation) ? MaxUiRenewalChain : MaxRenewalChain;
        if (chainAge > maxChain.TotalSeconds)
        {
            return null;
        }

        return Mint(
            assertion.UserId,
            assertion.Audience,
            assertion.Operation,
            lifetime,
            DateTimeOffset.FromUnixTimeSeconds(chainStartSeconds));
    }

    /// <summary>
    /// Verifies an assertion token against this key ring's public key.
    /// </summary>
    /// <param name="token">The compact token presented by the module.</param>
    /// <param name="expectedAudience">The module id the assertion must be scoped to.</param>
    /// <param name="assertion">The verified payload when verification succeeds.</param>
    /// <returns><see langword="true"/> when the token is genuine, in scope and unexpired.</returns>
    public bool TryValidate(string? token, string expectedAudience, out ModuleUserAssertion? assertion)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        // The same key object both signs and verifies, so validation never re-imports key material.
        return ModuleUserAssertions.TryVerify(
            token,
            _key,
            expectedAudience,
            DateTimeOffset.UtcNow,
            out assertion);
    }

    /// <summary>
    /// Mints a short-lived signed assertion for a read-only anonymous share viewer.
    /// </summary>
    /// <param name="shareId">The share id.</param>
    /// <param name="moduleId">The owning module (audience).</param>
    /// <param name="resourceId">The module resource id.</param>
    /// <param name="scope">Viewer scope.</param>
    /// <param name="lifetime">Optional lifetime override.</param>
    /// <param name="now">Optional clock value for tests.</param>
    /// <returns>The signed compact token.</returns>
    public string MintAnonymousShare(
        Guid shareId,
        string moduleId,
        string resourceId,
        string scope = "viewer",
        TimeSpan? lifetime = null,
        DateTimeOffset? now = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(moduleId);
        ArgumentException.ThrowIfNullOrWhiteSpace(resourceId);

        if (shareId == Guid.Empty)
        {
            throw new ArgumentException("An anonymous assertion needs a share id.", nameof(shareId));
        }

        var issuedAt = now ?? DateTimeOffset.UtcNow;
        var assertion = new ModuleAnonymousShareAssertion
        {
            ShareId = shareId,
            ModuleId = moduleId,
            ResourceId = resourceId,
            Scope = scope,
            IssuedAtUnixSeconds = issuedAt.ToUnixTimeSeconds(),
            ExpiresAtUnixSeconds = issuedAt.Add(lifetime ?? DefaultLifetime).ToUnixTimeSeconds(),
            Id = Guid.CreateVersion7(),
        };

        return ModuleAnonymousShareAssertions.Sign(assertion, _key);
    }

    /// <summary>Verifies an anonymous-share assertion token.</summary>
    /// <param name="token">The compact token.</param>
    /// <param name="expectedModuleId">The module id the assertion must target.</param>
    /// <param name="assertion">The verified payload.</param>
    /// <returns><see langword="true"/> when the token is genuine, in scope and unexpired.</returns>
    public bool TryValidateAnonymousShare(
        string? token,
        string expectedModuleId,
        out ModuleAnonymousShareAssertion? assertion)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        return ModuleAnonymousShareAssertions.TryVerify(
            token,
            _key,
            expectedModuleId,
            DateTimeOffset.UtcNow,
            out assertion);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _key.Dispose();
        _disposed = true;
    }
}
