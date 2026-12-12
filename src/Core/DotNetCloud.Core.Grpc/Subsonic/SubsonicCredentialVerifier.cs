using DotNetCloud.Core.Grpc.SubsonicAuth;
using Grpc.Core;
using Grpc.Net.Client;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace DotNetCloud.Core.Grpc.Subsonic;

/// <summary>
/// Verifies a Subsonic client credential against the core's per-user app password.
/// </summary>
/// <remarks>
/// Module hosts cannot read the core identity store, so the secret and the verification live in
/// the core and are reached over the internal gRPC channel.
/// </remarks>
public interface ISubsonicCredentialVerifier
{
    /// <summary>
    /// Verifies a Subsonic username plus either a plaintext app password or an MD5 token.
    /// </summary>
    /// <param name="username">Subsonic <c>u=</c> value.</param>
    /// <param name="password">Subsonic <c>p=</c> value (decoded), or <see langword="null"/>.</param>
    /// <param name="token">Subsonic <c>t=</c> value, or <see langword="null"/>.</param>
    /// <param name="salt">Subsonic <c>s=</c> value, or <see langword="null"/>.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The verified user id, or a failure reason.</returns>
    Task<SubsonicCredentialVerification> VerifyAsync(
        string username,
        string? password,
        string? token,
        string? salt,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Outcome of a Subsonic credential verification.
/// </summary>
/// <param name="Success">Whether the credential is valid.</param>
/// <param name="UserId">The authenticated user id when <paramref name="Success"/> is true.</param>
/// <param name="ErrorReason">A generic failure reason when <paramref name="Success"/> is false.</param>
public sealed record SubsonicCredentialVerification(bool Success, Guid UserId, string? ErrorReason)
{
    /// <summary>Creates a failed verification.</summary>
    /// <param name="reason">A generic, non-enumerating failure reason.</param>
    /// <returns>A failed verification.</returns>
    public static SubsonicCredentialVerification Failed(string reason) =>
        new(false, Guid.Empty, reason);
}

/// <summary>
/// gRPC client for the core's SubsonicAuth service.
/// </summary>
internal sealed class SubsonicAuthGrpcClient : ISubsonicCredentialVerifier, IDisposable
{
    private readonly string _moduleId;
    private readonly ILogger<SubsonicAuthGrpcClient> _logger;
    private readonly GrpcChannel? _channel;
    private readonly global::DotNetCloud.Core.Grpc.SubsonicAuth.SubsonicAuth.SubsonicAuthClient? _client;
    private bool _disposed;

    public SubsonicAuthGrpcClient(string moduleId, ILogger<SubsonicAuthGrpcClient> logger)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(moduleId);
        ArgumentNullException.ThrowIfNull(logger);

        _moduleId = moduleId;
        _logger = logger;

        var coreEndpoint = Environment.GetEnvironmentVariable("DOTNETCLOUD_CORE_ENDPOINT");
        if (string.IsNullOrWhiteSpace(coreEndpoint))
        {
            // A host started outside the supervisor (or a unit test) has no core to ask. Fail
            // closed at call time instead of blocking startup.
            _logger.LogWarning(
                "DOTNETCLOUD_CORE_ENDPOINT is not set; Subsonic credential verification will fail.");
            return;
        }

        var address = coreEndpoint.Replace("unix://", "http://").Replace("net.pipe://", "http://");

        _channel = GrpcChannel.ForAddress(address, new GrpcChannelOptions
        {
            HttpHandler = new SocketsHttpHandler
            {
                UseProxy = false,
                AllowAutoRedirect = false,
                UseCookies = false,
            },
            ThrowOperationCanceledOnCancellation = true,
        });

        _client = new global::DotNetCloud.Core.Grpc.SubsonicAuth.SubsonicAuth.SubsonicAuthClient(_channel);
    }

    /// <inheritdoc />
    public async Task<SubsonicCredentialVerification> VerifyAsync(
        string username,
        string? password,
        string? token,
        string? salt,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (string.IsNullOrWhiteSpace(username))
        {
            return SubsonicCredentialVerification.Failed("Invalid username or password.");
        }

        if (_client is null)
        {
            return SubsonicCredentialVerification.Failed("Authentication service is not configured.");
        }

        var request = new VerifySubsonicCredentialRequest
        {
            Username = username,
            Password = password ?? string.Empty,
            Token = token ?? string.Empty,
            Salt = salt ?? string.Empty,
            CallerModuleId = _moduleId,
        };

        try
        {
            var response = await _client.VerifyAsync(
                request,
                ModuleIdentityMetadata.Create(_moduleId),
                cancellationToken: cancellationToken);

            if (response.Success && Guid.TryParse(response.UserId, out var userId) && userId != Guid.Empty)
            {
                return new SubsonicCredentialVerification(true, userId, null);
            }

            return SubsonicCredentialVerification.Failed(
                string.IsNullOrWhiteSpace(response.ErrorDescription)
                    ? "Invalid username or password."
                    : response.ErrorDescription);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (RpcException ex)
        {
            _logger.LogError(
                ex,
                "Subsonic credential verification failed for module {ModuleId}: {Status}",
                LogSanitizer.Sanitize(_moduleId),
                ex.StatusCode);
            return SubsonicCredentialVerification.Failed("Authentication service unavailable.");
        }
        catch (Exception ex)
        {
            _logger.LogError(
                ex,
                "Subsonic credential verification failed for module {ModuleId}",
                LogSanitizer.Sanitize(_moduleId));
            return SubsonicCredentialVerification.Failed("Authentication service unavailable.");
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _channel?.Dispose();
    }
}

/// <summary>
/// DI registration for the Subsonic credential verifier.
/// </summary>
public static class SubsonicAuthServiceCollectionExtensions
{
    /// <summary>
    /// Registers the gRPC client that verifies Subsonic credentials with the core.
    /// </summary>
    /// <param name="services">Service collection.</param>
    /// <param name="moduleId">The calling module's id (the core checks it).</param>
    /// <returns>The service collection.</returns>
    public static IServiceCollection AddSubsonicAuthClient(this IServiceCollection services, string moduleId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(moduleId);

        services.TryAddSingleton<ISubsonicCredentialVerifier>(
            sp => new SubsonicAuthGrpcClient(
                moduleId,
                sp.GetRequiredService<ILogger<SubsonicAuthGrpcClient>>()));

        return services;
    }
}
