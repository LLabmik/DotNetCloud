using DotNetCloud.Core.Grpc.Lifecycle;
using Grpc.Core;

namespace DotNetCloud.Core.Server.Supervisor;

/// <summary>
/// The outcome of the initialize → start handshake with a freshly spawned module host.
/// </summary>
internal readonly record struct ModuleLifecycleHandshakeResult(bool Success, string? Error)
{
    /// <summary>A successful handshake result.</summary>
    public static ModuleLifecycleHandshakeResult Ok() => new(true, null);

    /// <summary>A failed handshake result carrying the reason.</summary>
    /// <param name="error">Why the handshake failed.</param>
    public static ModuleLifecycleHandshakeResult Failed(string error) => new(false, error);
}

/// <summary>
/// Drives the contract's <c>Initialize</c> → <c>Start</c> sequence against a module host.
/// </summary>
/// <remarks>
/// The module lifecycle contract (<c>module_lifecycle.proto</c>) states that the core supervisor
/// initializes a module with its configuration and granted capabilities and then starts it. Module
/// hosts report <c>Degraded</c> ("module is not initialized") until both calls have succeeded, so a
/// host that is spawned without them runs but never subscribes its events or starts its work.
/// This helper keeps the two calls in one place so the order and the failure handling are testable.
/// </remarks>
internal static class ModuleLifecycleHandshake
{
    /// <summary>
    /// Sends <c>Initialize</c> and then <c>Start</c> to a module host.
    /// </summary>
    /// <param name="client">The lifecycle client bound to the module's endpoint.</param>
    /// <param name="moduleId">The module identifier the host registered as.</param>
    /// <param name="configuration">Module configuration as key-value pairs (may be empty).</param>
    /// <param name="grantedCapabilities">Capability names granted to the module (may be empty).</param>
    /// <param name="coreEndpoint">The core's gRPC endpoint for capability calls (may be empty).</param>
    /// <param name="callOptions">Deadline and cancellation for the two calls.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns><see cref="ModuleLifecycleHandshakeResult.Ok"/> when both calls succeeded.</returns>
    public static async Task<ModuleLifecycleHandshakeResult> InitializeAndStartAsync(
        ModuleLifecycle.ModuleLifecycleClient client,
        string moduleId,
        IReadOnlyDictionary<string, string>? configuration,
        IEnumerable<string>? grantedCapabilities,
        string? coreEndpoint,
        CallOptions callOptions,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentException.ThrowIfNullOrWhiteSpace(moduleId);

        var initializeRequest = new InitializeRequest
        {
            ModuleId = moduleId,
            CoreEndpoint = coreEndpoint ?? string.Empty
        };

        if (configuration is not null)
        {
            foreach (var (key, value) in configuration)
            {
                initializeRequest.Configuration[key] = value;
            }
        }

        if (grantedCapabilities is not null)
        {
            initializeRequest.GrantedCapabilities.AddRange(grantedCapabilities);
        }

        InitializeResponse initializeResponse;
        try
        {
            initializeResponse = await client
                .InitializeAsync(initializeRequest, callOptions)
                .ConfigureAwait(false);
        }
        catch (RpcException ex)
        {
            return ModuleLifecycleHandshakeResult.Failed($"Initialize call failed: {ex.Status.Detail}");
        }

        if (!initializeResponse.Success)
        {
            return ModuleLifecycleHandshakeResult.Failed(
                string.IsNullOrWhiteSpace(initializeResponse.ErrorMessage)
                    ? "Module rejected initialization."
                    : initializeResponse.ErrorMessage);
        }

        StartResponse startResponse;
        try
        {
            startResponse = await client
                .StartAsync(new StartRequest(), callOptions)
                .ConfigureAwait(false);
        }
        catch (RpcException ex)
        {
            return ModuleLifecycleHandshakeResult.Failed($"Start call failed: {ex.Status.Detail}");
        }

        if (!startResponse.Success)
        {
            return ModuleLifecycleHandshakeResult.Failed(
                string.IsNullOrWhiteSpace(startResponse.ErrorMessage)
                    ? "Module rejected start."
                    : startResponse.ErrorMessage);
        }

        return ModuleLifecycleHandshakeResult.Ok();
    }
}
