using System.Collections.Concurrent;
using DotNetCloud.Core.Grpc;
using DotNetCloud.Core.Modules.Supervisor;
using Grpc.Core;
using Grpc.Net.Client;
using Microsoft.Extensions.Logging;

namespace DotNetCloud.Core.Server.Supervisor;

/// <summary>
/// Manages gRPC channels for communication with module processes.
/// Provides connection pooling, automatic reconnection, and timeout handling.
/// </summary>
internal sealed class GrpcChannelManager : IModuleGrpcChannelProvider, IDisposable
{
    private readonly ILogger<GrpcChannelManager> _logger;
    private readonly ModuleCredentialStore _credentials;
    private readonly ConcurrentDictionary<string, GrpcChannel> _channels = new();
    private readonly TimeSpan _defaultTimeout = TimeSpan.FromSeconds(30);
    private bool _disposed;

    public GrpcChannelManager(ILogger<GrpcChannelManager> logger, ModuleCredentialStore credentials)
    {
        _logger = logger;
        _credentials = credentials;
    }

    /// <summary>
    /// Gets or creates a gRPC channel for a module endpoint.
    /// </summary>
    /// <param name="moduleId">The module identifier.</param>
    /// <param name="endpoint">The gRPC endpoint (e.g., "unix:///run/dotnetcloud/files.sock").</param>
    /// <returns>The gRPC channel.</returns>
    public GrpcChannel GetOrCreateChannel(string moduleId, string endpoint)
    {
        if (_disposed)
            throw new ObjectDisposedException(nameof(GrpcChannelManager));

        return _channels.GetOrAdd(moduleId, _ =>
        {
            var channel = CreateChannel(moduleId, endpoint);
            _logger.LogDebug(
                "Created gRPC channel for module {ModuleId} to {Endpoint}",
                LogSanitizer.Sanitize(moduleId), LogSanitizer.Sanitize(endpoint));
            return channel;
        });
    }

    /// <summary>
    /// Removes and disposes the channel for a module.
    /// </summary>
    /// <param name="moduleId">The module identifier.</param>
    public async Task RemoveChannelAsync(string moduleId)
    {
        if (_channels.TryRemove(moduleId, out var channel))
        {
            await channel.ShutdownAsync();
            channel.Dispose();
            _logger.LogDebug("Removed gRPC channel for module {ModuleId}", LogSanitizer.Sanitize(moduleId));
        }
    }

    /// <summary>
    /// Gets the default call options with timeout.
    /// </summary>
    /// <param name="timeout">Optional custom timeout, or null for default.</param>
    /// <param name="cancellationToken">Optional cancellation token.</param>
    /// <returns>Call options with deadline and cancellation token.</returns>
    public CallOptions GetCallOptions(TimeSpan? timeout = null, CancellationToken cancellationToken = default)
    {
        var deadline = DateTime.UtcNow.Add(timeout ?? _defaultTimeout);
        return new CallOptions(deadline: deadline, cancellationToken: cancellationToken);
    }

    private GrpcChannel CreateChannel(string moduleId, string endpoint)
    {
        // All internal gRPC is cleartext HTTP/2 — never use TLS. The module host still
        // authenticates us: it presents this same supervisor-issued token on every call and
        // rejects anything that does not match, so a stray local process cannot pose as the core.
        var callCredentials = CallCredentials.FromInterceptor((_, metadata) =>
        {
            if (_credentials.TryGetToken(moduleId, out var token))
            {
                metadata.Add(ModuleIdentityMetadata.ModuleTokenHeader, token);
            }

            return Task.CompletedTask;
        });

        // A Unix socket / named pipe endpoint cannot be parsed by SocketsHttpHandler, so the
        // address becomes http://localhost and the connect is redirected to the socket. See
        // ModuleHttpTransport for the rationale.
        var parsed = ModuleEndpoint.TryParse(endpoint, out var moduleEndpoint)
            ? moduleEndpoint
            : ModuleEndpoint.Tcp(1);
        var address = parsed.ToClientBaseAddress();
        var handler = ModuleHttpTransport.CreateHandler(parsed, TimeSpan.FromSeconds(5));

        return GrpcChannel.ForAddress(address, new GrpcChannelOptions
        {
            Credentials = ChannelCredentials.Create(ChannelCredentials.Insecure, callCredentials),
            UnsafeUseInsecureChannelCallCredentials = true,
            MaxReceiveMessageSize = GrpcMessageLimits.MaxMessageSize,
            MaxSendMessageSize = GrpcMessageLimits.MaxMessageSize,
            HttpHandler = handler,
        });
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        foreach (var channel in _channels.Values)
        {
            try
            {
                channel.ShutdownAsync().Wait(TimeSpan.FromSeconds(5));
                channel.Dispose();
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Error disposing gRPC channel");
            }
        }

        _channels.Clear();
        _disposed = true;
    }
}
