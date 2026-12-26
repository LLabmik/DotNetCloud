using DotNetCloud.Core.Grpc.ModuleApi.V1;
using Grpc.Core;
using Grpc.Net.Client;
using Microsoft.Extensions.Logging;
using ModuleApiClient = DotNetCloud.Core.Grpc.ModuleApi.V1.ModuleApi.ModuleApiClient;

namespace DotNetCloud.Core.Grpc;

/// <summary>
/// Renews the module-scoped user assertion through the <c>RenewUserAssertion</c> RPC before it
/// expires. Single-flight per holder: concurrent callers all observe the same renewed token.
/// </summary>
/// <remarks>
/// Renewal never bypasses the identity model: the core only accepts a renewal for a currently valid
/// assertion scoped to the calling module, and refuses once the chain exceeds its maximum lifetime.
/// A failed renewal leaves the holder unchanged and the caller keeps today's behaviour
/// (<c>Unauthenticated</c>); nothing degrades to module scope.
/// </remarks>
public sealed class ModuleAssertionRefresher : IDisposable
{
    /// <summary>How long before expiry a token is renewed.</summary>
    public static readonly TimeSpan RenewalMargin = TimeSpan.FromSeconds(20);

    /// <summary>How often a keep-alive refresher checks an open request's token.</summary>
    public static readonly TimeSpan KeepAliveInterval = TimeSpan.FromSeconds(45);

    private readonly string _moduleId;
    private readonly ModuleApiClient _client;
    private readonly GrpcChannel? _ownedChannel;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger? _logger;
    private bool _disposed;

    /// <summary>Initializes a new <see cref="ModuleAssertionRefresher"/> over an existing channel.</summary>
    /// <param name="channel">The module→core gRPC channel.</param>
    /// <param name="moduleId">The calling module id.</param>
    /// <param name="timeProvider">Optional clock (tests).</param>
    /// <param name="logger">Optional logger.</param>
    /// <param name="ownsChannel">Whether disposing the refresher also disposes the channel.</param>
    public ModuleAssertionRefresher(
        GrpcChannel channel,
        string moduleId,
        TimeProvider? timeProvider = null,
        ILogger? logger = null,
        bool ownsChannel = false)
    {
        ArgumentNullException.ThrowIfNull(channel);
        ArgumentException.ThrowIfNullOrWhiteSpace(moduleId);

        _moduleId = moduleId;
        _client = new ModuleApiClient(channel);
        _ownedChannel = ownsChannel ? channel : null;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _logger = logger;
    }

    /// <summary>
    /// Creates a refresher from the environment the supervisor provides, or returns
    /// <see langword="null"/> when the host has no module identity/core endpoint (developer runs).
    /// </summary>
    /// <param name="timeProvider">Optional clock (tests).</param>
    /// <param name="logger">Optional logger.</param>
    /// <returns>The refresher, or <see langword="null"/>.</returns>
    public static ModuleAssertionRefresher? TryCreateFromEnvironment(
        TimeProvider? timeProvider = null,
        ILogger? logger = null)
    {
        var moduleId = Environment.GetEnvironmentVariable(ModuleIdentityMetadata.ModuleIdEnvironmentVariable);
        var coreEndpoint = Environment.GetEnvironmentVariable(ModuleIdentityMetadata.CoreEndpointEnvironmentVariable);
        if (string.IsNullOrWhiteSpace(moduleId) || string.IsNullOrWhiteSpace(coreEndpoint))
        {
            return null;
        }

        return new ModuleAssertionRefresher(
            GrpcChannel.ForAddress(coreEndpoint),
            moduleId,
            timeProvider,
            logger,
            ownsChannel: true);
    }

    /// <summary>Whether the holder's token is expired or within the renewal margin.</summary>
    /// <param name="holder">The assertion holder.</param>
    /// <returns><see langword="true"/> when the token should be renewed.</returns>
    public bool IsDue(ModuleUserAssertionHolder holder)
    {
        ArgumentNullException.ThrowIfNull(holder);

        var token = holder.Token;
        if (string.IsNullOrEmpty(token)
            || !ModuleUserAssertions.TryReadPayload(token, out var assertion)
            || assertion is null)
        {
            return false;
        }

        var remaining = DateTimeOffset.FromUnixTimeSeconds(assertion.ExpiresAtUnixSeconds)
            - _timeProvider.GetUtcNow();
        return remaining <= RenewalMargin;
    }

    /// <summary>
    /// Renews the holder's token when it is due. Returns <see langword="true"/> when this call
    /// replaced the token; a concurrent renewal in flight returns <see langword="false"/>.
    /// </summary>
    /// <param name="holder">The assertion holder.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns><see langword="true"/> when the holder carries a freshly renewed token.</returns>
    public async Task<bool> EnsureFreshAsync(
        ModuleUserAssertionHolder holder,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(holder);

        if (!IsDue(holder))
        {
            return false;
        }

        return await RenewAsync(holder, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Renews the holder's token now (single-flight). The core refuses expired, malformed or
    /// out-of-audience assertions and chains past the cap; a refusal leaves the holder unchanged.
    /// </summary>
    /// <param name="holder">The assertion holder.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns><see langword="true"/> when the holder was updated.</returns>
    public async Task<bool> RenewAsync(
        ModuleUserAssertionHolder holder,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(holder);
        ObjectDisposedException.ThrowIf(_disposed, this);

        var token = holder.Token;
        if (string.IsNullOrEmpty(token))
        {
            return false;
        }

        if (!holder.TryBeginRenewal())
        {
            return false;
        }

        try
        {
            var response = await _client.RenewUserAssertionAsync(
                new RenewUserAssertionRequest { Assertion = token },
                ModuleIdentityMetadata.Create(_moduleId, token),
                cancellationToken: cancellationToken).ResponseAsync.ConfigureAwait(false);

            if (response.Success && !string.IsNullOrWhiteSpace(response.Assertion))
            {
                holder.Update(response.Assertion);
                _logger?.LogDebug("Renewed the user assertion for module {ModuleId}", _moduleId);
                return true;
            }

            _logger?.LogDebug("The core refused the user assertion renewal for module {ModuleId}", _moduleId);
            return false;
        }
        catch (RpcException ex)
        {
            _logger?.LogDebug(
                "User assertion renewal failed for module {ModuleId} with {StatusCode}",
                _moduleId,
                ex.StatusCode);
            return false;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (Exception ex)
        {
            _logger?.LogDebug(
                "User assertion renewal failed for module {ModuleId} ({ExceptionType})",
                _moduleId,
                ex.GetType().Name);
            return false;
        }
        finally
        {
            holder.EndRenewal();
        }
    }

    /// <summary>
    /// Starts a periodic keep-alive refresh while a request is open, so the token cannot expire
    /// while the flow is waiting (for example queued behind another generation).
    /// </summary>
    /// <param name="holder">The assertion holder.</param>
    /// <returns>A scope that stops the refresher when disposed.</returns>
    public IDisposable StartKeepAlive(ModuleUserAssertionHolder holder)
    {
        ArgumentNullException.ThrowIfNull(holder);
        ObjectDisposedException.ThrowIf(_disposed, this);

        var source = new CancellationTokenSource();
        _ = RunKeepAliveAsync(holder, source.Token);
        return new KeepAliveScope(source);
    }

    private async Task RunKeepAliveAsync(ModuleUserAssertionHolder holder, CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(KeepAliveInterval);
        try
        {
            while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
            {
                if (IsDue(holder))
                {
                    await RenewAsync(holder, cancellationToken).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // The request ended.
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
        _ownedChannel?.Dispose();
    }

    private sealed class KeepAliveScope : IDisposable
    {
        private readonly CancellationTokenSource _source;
        private int _disposed;

        public KeepAliveScope(CancellationTokenSource source) => _source = source;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            _source.Cancel();
            _source.Dispose();
        }
    }
}
