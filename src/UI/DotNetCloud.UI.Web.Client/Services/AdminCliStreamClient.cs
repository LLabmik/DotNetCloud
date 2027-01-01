using Microsoft.JSInterop;

namespace DotNetCloud.UI.Web.Client.Services;

/// <summary>
/// Drives the Admin CLI Server-Sent-Events stream from the browser.
/// </summary>
/// <remarks>
/// Blazor WebAssembly <c>HttpClient</c> cannot surface a streaming response body, so the fetch pump
/// lives in <c>js/admin-cli-stream.js</c> (same approach as the module stream client). The stream is
/// authenticated by the normal same-origin auth cookie; the server session survives disconnects and
/// replays from the last sequence number.
/// </remarks>
public sealed class AdminCliStreamClient : IAsyncDisposable
{
    private readonly IJSRuntime _js;
    private DotNetObjectReference<AdminCliStreamClient>? _self;

    /// <summary>Initializes a new instance of the <see cref="AdminCliStreamClient"/> class.</summary>
    public AdminCliStreamClient(IJSRuntime js)
    {
        _js = js ?? throw new ArgumentNullException(nameof(js));
    }

    /// <summary>Raised with a batch of <c>data:</c> JSON event payloads.</summary>
    public event Action<IReadOnlyList<string>>? ReceivedBatch;

    /// <summary>Raised when the stream request fails with an HTTP status (0 = network/abort).</summary>
    public event Action<int>? Failed;

    /// <summary>Raised once when the stream ends normally.</summary>
    public event Action? Completed;

    /// <summary>Starts streaming a session from <paramref name="afterSeq"/>.</summary>
    public async Task StartAsync(Guid sessionId, long afterSeq)
    {
        _self ??= DotNetObjectReference.Create(this);
        var url = $"/api/v1/core/admin/cli/sessions/{sessionId}/stream?afterSeq={afterSeq}";
        await _js.InvokeVoidAsync("dncAdminCliStream.start", url, _self);
    }

    /// <summary>Stops the active stream, if any.</summary>
    public async Task StopAsync()
    {
        try
        {
            await _js.InvokeVoidAsync("dncAdminCliStream.stop");
        }
        catch (Exception ex) when (ex is JSDisconnectedException or InvalidOperationException)
        {
            // Circuit gone while navigating away, or component disposed during static SSR.
        }
    }

    /// <summary>Called by the JS pump with a batch of event payloads.</summary>
    [JSInvokable]
    public void OnStreamBatch(string[] payloads)
    {
        if (payloads.Length > 0)
        {
            ReceivedBatch?.Invoke(payloads);
        }
    }

    /// <summary>Called by the JS pump when the request fails.</summary>
    [JSInvokable]
    public void OnStreamFailed(int status) => Failed?.Invoke(status);

    /// <summary>Called by the JS pump when the stream ends normally.</summary>
    [JSInvokable]
    public void OnStreamCompleted() => Completed?.Invoke();

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        await StopAsync();
        _self?.Dispose();
        _self = null;
    }
}
