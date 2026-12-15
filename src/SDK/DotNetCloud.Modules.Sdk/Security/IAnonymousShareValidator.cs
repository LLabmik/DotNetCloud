using System.Security.Cryptography;
using DotNetCloud.Core.Grpc;

namespace DotNetCloud.Modules.Sdk.Security;

/// <summary>
/// The verified read-only anonymous share view a module may allow for one of its resources.
/// </summary>
/// <param name="ShareId">The core share id.</param>
/// <param name="ModuleId">The owning module id (assertion audience).</param>
/// <param name="ResourceId">The module resource id the share grants.</param>
/// <param name="Scope">Granted scope; always <c>viewer</c>.</param>
/// <param name="IssuedAtUtc">When the core minted the assertion.</param>
/// <param name="ExpiresAtUtc">When the assertion expires.</param>
public sealed record DncAnonymousShareAuthorization(
    Guid ShareId,
    string ModuleId,
    string ResourceId,
    string Scope,
    DateTimeOffset IssuedAtUtc,
    DateTimeOffset ExpiresAtUtc);

/// <summary>
/// Validates the core-signed <c>X-Dnc-Anonymous-Share</c> assertion on requests proxied by the
/// core for an anonymous public share link.
/// </summary>
/// <remarks>
/// The assertion is <b>not</b> a user identity and grants no capability: it only proves the core
/// authorized a read-only viewer for one resource. Modules must check that the referenced resource
/// exists and belongs to the module, must not treat the request as any user, and must reject writes
/// and hub subscriptions that would allow changes.
/// </remarks>
public interface IAnonymousShareValidator
{
    /// <summary>Validates an assertion token for this module.</summary>
    /// <param name="assertionToken">The value of the <c>X-Dnc-Anonymous-Share</c> header.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The verified grant, or <see langword="null"/> when the assertion is missing, invalid, expired or for another module.</returns>
    Task<DncAnonymousShareAuthorization?> ValidateAsync(
        string? assertionToken,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Default <see cref="IAnonymousShareValidator"/>: verifies the core's ECDSA signature with the
/// public key handed to the module at launch.
/// </summary>
public sealed class AnonymousShareValidator : IAnonymousShareValidator, IDisposable
{
    private readonly string _moduleId;
    private readonly ECDsa _publicKey;
    private readonly TimeProvider _timeProvider;
    private bool _disposed;

    /// <summary>Initializes a new instance of the <see cref="AnonymousShareValidator"/> class.</summary>
    /// <param name="moduleId">This module's id (the assertion audience).</param>
    /// <param name="publicKeyBase64">The core's public assertion key (SubjectPublicKeyInfo, base64).</param>
    /// <param name="timeProvider">Optional clock for tests.</param>
    public AnonymousShareValidator(
        string moduleId,
        string publicKeyBase64,
        TimeProvider? timeProvider = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(moduleId);
        ArgumentException.ThrowIfNullOrWhiteSpace(publicKeyBase64);

        _moduleId = moduleId;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _publicKey = ECDsa.Create();
        _publicKey.ImportSubjectPublicKeyInfo(Convert.FromBase64String(publicKeyBase64), out _);
    }

    /// <summary>
    /// Creates a validator from the supervisor-provided environment variables
    /// (<c>DOTNETCLOUD_MODULE_ID</c> and <c>DOTNETCLOUD_ASSERTION_PUBLIC_KEY</c>).
    /// </summary>
    /// <param name="moduleId">Optional explicit module id; defaults to <c>DOTNETCLOUD_MODULE_ID</c>.</param>
    /// <param name="publicKeyBase64">Optional explicit public key; defaults to <c>DOTNETCLOUD_ASSERTION_PUBLIC_KEY</c>.</param>
    /// <param name="timeProvider">Optional clock for tests.</param>
    /// <returns>The validator, or <see langword="null"/> when the environment is incomplete.</returns>
    public static AnonymousShareValidator? TryCreateFromEnvironment(
        string? moduleId = null,
        string? publicKeyBase64 = null,
        TimeProvider? timeProvider = null)
    {
        var resolvedModuleId = moduleId ?? Environment.GetEnvironmentVariable("DOTNETCLOUD_MODULE_ID");
        var resolvedKey = publicKeyBase64
            ?? Environment.GetEnvironmentVariable(ModuleIdentityMetadata.AssertionPublicKeyEnvironmentVariable);

        if (string.IsNullOrWhiteSpace(resolvedModuleId) || string.IsNullOrWhiteSpace(resolvedKey))
        {
            return null;
        }

        return new AnonymousShareValidator(resolvedModuleId, resolvedKey, timeProvider);
    }

    /// <summary>Synchronously validates an assertion token.</summary>
    /// <param name="assertionToken">The value of the <c>X-Dnc-Anonymous-Share</c> header.</param>
    /// <returns>The verified grant, or <see langword="null"/>.</returns>
    public DncAnonymousShareAuthorization? Validate(string? assertionToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (!ModuleAnonymousShareAssertions.TryVerify(
                assertionToken,
                _publicKey,
                _moduleId,
                _timeProvider.GetUtcNow(),
                out var assertion)
            || assertion is null)
        {
            return null;
        }

        return new DncAnonymousShareAuthorization(
            assertion.ShareId,
            assertion.ModuleId,
            assertion.ResourceId,
            assertion.Scope,
            DateTimeOffset.FromUnixTimeSeconds(assertion.IssuedAtUnixSeconds),
            DateTimeOffset.FromUnixTimeSeconds(assertion.ExpiresAtUnixSeconds));
    }

    /// <inheritdoc />
    public Task<DncAnonymousShareAuthorization?> ValidateAsync(
        string? assertionToken,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(Validate(assertionToken));
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _publicKey.Dispose();
        _disposed = true;
    }
}
