using System.Security.Claims;
using DotNetCloud.Core.Modules;
using DotNetCloud.Core.Modules.Ui;
using DotNetCloud.UI.Shared.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.JSInterop;

namespace DotNetCloud.UI.Shared.Components.Modules;

/// <summary>
/// Core-owned read-only embed component for rich content (Text, Collectives, Notes, …).
/// </summary>
/// <remarks>
/// Resolves a module's <c>manifest.embeds</c> entry against the active modules, requests a scoped
/// read frame ticket, and mounts the module frame at the declared <c>embed/…</c> path inside the
/// same sandbox and postMessage contract as a module app. The host frame receives the current
/// theme through the handshake (the SDK bridge sets <c>data-theme</c> on the frame document) and
/// applies height reports from the frame through the existing resize bridge.
/// </remarks>
public partial class ModuleEmbed : ComponentBase, IAsyncDisposable
{
    private const string TicketQuery = "dncTicket";

    private ElementReference _frame;
    private DotNetObjectReference<ModuleEmbed>? _selfRef;
    private IJSObjectReference? _handle;
    private ResolvedModuleEmbed? _resolved;
    private string? _frameTicket;
    private string _theme = "light";
    private string? _unavailableMessage;
    private int _height = 480;
    private bool _mounting;

    /// <summary>Gets or sets the owning module id, when the caller knows it.</summary>
    [Parameter]
    public string? ModuleId { get; set; }

    /// <summary>Gets or sets the manifest embed id (for example <c>board</c>).</summary>
    [Parameter]
    public string? EmbedId { get; set; }

    /// <summary>Gets or sets a match token from rich content (for example <c>whiteboard</c>).</summary>
    [Parameter]
    public string? Match { get; set; }

    /// <summary>Gets or sets the resource id substituted into the embed path.</summary>
    [Parameter, EditorRequired]
    public string ResourceId { get; set; } = string.Empty;

    /// <summary>Gets or sets the accessible iframe title.</summary>
    [Parameter]
    public string Title { get; set; } = "Embedded view";

    /// <summary>Gets or sets an explicit height override in CSS pixels.</summary>
    [Parameter]
    public int? Height { get; set; }

    private string Source
    {
        get
        {
            if (_resolved is null)
            {
                return string.Empty;
            }

            var url = ModuleAppUrls.EntryUrl(_resolved.ModuleId, _resolved.Path);
            if (url.Length == 0)
            {
                return string.Empty;
            }

            if (string.IsNullOrEmpty(_frameTicket))
            {
                return url;
            }

            var separator = url.Contains('?', StringComparison.Ordinal) ? '&' : '?';
            return $"{url}{separator}{TicketQuery}={Uri.EscapeDataString(_frameTicket)}";
        }
    }

    [Inject]
    private IModuleEmbedResolver EmbedResolver { get; set; } = default!;

    [Inject]
    private IModuleFrameTickets FrameTickets { get; set; } = default!;

    [Inject]
    private AuthenticationStateProvider AuthenticationState { get; set; } = default!;

    [Inject]
    private IJSRuntime JSRuntime { get; set; } = default!;

    [Inject]
    private BrowserTimeProvider TimeProvider { get; set; } = default!;

    /// <inheritdoc />
    protected override async Task OnParametersSetAsync()
    {
        var cancellationToken = CancellationToken.None;
        _resolved = null;
        _frameTicket = null;
        _unavailableMessage = null;

        if (string.IsNullOrWhiteSpace(ResourceId))
        {
            _unavailableMessage = "This embedded view is unavailable.";
            return;
        }

        if (!string.IsNullOrWhiteSpace(ModuleId) && !string.IsNullOrWhiteSpace(EmbedId))
        {
            _resolved = await EmbedResolver.ResolveAsync(ModuleId, EmbedId, ResourceId, cancellationToken);
        }
        else if (!string.IsNullOrWhiteSpace(Match))
        {
            _resolved = await EmbedResolver.FindByMatchAsync(Match, ResourceId, cancellationToken);
        }

        if (_resolved is null)
        {
            _unavailableMessage = "This embedded view is unavailable or you do not have access.";
            return;
        }

        _height = ModuleAppProtocol.ClampHeight(Height ?? _resolved.DefaultHeight);
        _frameTicket = await IssueTicketAsync(_resolved);
    }

    private async Task<string?> IssueTicketAsync(ResolvedModuleEmbed embed)
    {
        var state = await AuthenticationState.GetAuthenticationStateAsync();
        var value = state.User.FindFirst(ClaimTypes.NameIdentifier)?.Value
            ?? state.User.FindFirst("sub")?.Value;

        if (!Guid.TryParse(value, out var userId) || userId == Guid.Empty)
        {
            return null;
        }

        return embed.ReadOnly
            ? FrameTickets.IssueScoped(userId, embed.ModuleId, ModuleFrameScopes.Read)
            : FrameTickets.Issue(userId, embed.ModuleId);
    }

    /// <inheritdoc />
    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (!firstRender || _resolved is null || Source.Length == 0 || _handle is not null || _mounting)
        {
            return;
        }

        _mounting = true;

        try
        {
            await TimeProvider.EnsureInitializedAsync();

            try
            {
                var theme = await JSRuntime.InvokeAsync<string>("dotnetcloudModuleApp.currentTheme");
                if (!string.IsNullOrWhiteSpace(theme))
                {
                    _theme = string.Equals(theme, "dark", StringComparison.OrdinalIgnoreCase) ? "dark" : "light";
                }
            }
            catch (JSException)
            {
                // Keep the default attribution; the frame handshake still receives the live theme.
            }

            _selfRef ??= DotNetObjectReference.Create(this);
            _handle = await JSRuntime.InvokeAsync<IJSObjectReference>(
                "dotnetcloudModuleApp.mount",
                _frame,
                _selfRef,
                new
                {
                    moduleId = _resolved.ModuleId,
                    title = Title,
                    role = ModuleAppProtocol.RoleEmbed,
                    readOnly = _resolved.ReadOnly,
                    handshakeTimeoutMs = 30000,
                    timeZone = TimeProvider.IanaTimeZone,
                    hour12 = !TimeProvider.Use24HourClock,
                });

            await InvokeAsync(StateHasChanged);
        }
        finally
        {
            _mounting = false;
        }
    }

    /// <summary>Raised when the embedded frame completed the handshake.</summary>
    /// <returns>A task that completes when the state has been applied.</returns>
    [JSInvokable]
    public Task OnReady() => InvokeAsync(StateHasChanged);

    /// <summary>Raised when the embedded frame reports its document height.</summary>
    /// <param name="height">The reported height in CSS pixels.</param>
    /// <returns>A task that completes when the height has been applied.</returns>
    [JSInvokable]
    public Task OnResize(int height)
    {
        var clamped = ModuleAppProtocol.ClampHeight(height);
        if (clamped == _height)
        {
            return Task.CompletedTask;
        }

        _height = clamped;
        return InvokeAsync(StateHasChanged);
    }

    /// <summary>Raised when the embedded frame did not report readiness.</summary>
    /// <returns>A task that completes when the fallback has been applied.</returns>
    [JSInvokable]
    public Task OnHandshakeTimeout()
    {
        _unavailableMessage = "This embedded view is unavailable right now.";
        return InvokeAsync(StateHasChanged);
    }

    /// <summary>Raised when the embedded frame failed to load.</summary>
    /// <returns>A task that completes when the fallback has been applied.</returns>
    [JSInvokable]
    public Task OnLoadError()
    {
        _unavailableMessage = "This embedded view could not be loaded.";
        return InvokeAsync(StateHasChanged);
    }

    /// <summary>Ignores navigation requests from a read-only embedded frame.</summary>
    /// <param name="path">The requested module-relative path.</param>
    /// <returns>A completed task.</returns>
    [JSInvokable]
    public Task OnNavigate(string path) => Task.CompletedTask;

    /// <summary>Ignores title requests; the host owns the embed title.</summary>
    /// <param name="title">The requested title.</param>
    /// <returns>A completed task.</returns>
    [JSInvokable]
    public Task OnTitle(string title) => Task.CompletedTask;

    /// <summary>Forwards an allowed https external link.</summary>
    /// <param name="url">The requested URL.</param>
    /// <returns>A task that completes when the request has been handled.</returns>
    [JSInvokable]
    public async Task OnOpenExternal(string url)
    {
        if (!ModuleAppUrls.IsAllowedExternalUrl(url) || _handle is null)
        {
            return;
        }

        await _handle.InvokeVoidAsync("openExternal", url);
    }

    /// <summary>Embedded frames have no consent prompt surface.</summary>
    /// <param name="scopes">The requested scopes.</param>
    /// <returns>A completed task.</returns>
    [JSInvokable]
    public Task OnRequestConsent(string[]? scopes) => Task.CompletedTask;

    /// <summary>Embedded frames cannot spam shell toasts; ignore them.</summary>
    /// <param name="message">The message body.</param>
    /// <returns>A completed task.</returns>
    [JSInvokable]
    public Task OnNotify(string message) => Task.CompletedTask;

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        try
        {
            if (_handle is not null)
            {
                await _handle.InvokeVoidAsync("dispose");
                await _handle.DisposeAsync();
            }
        }
        catch (JSDisconnectedException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
        finally
        {
            _selfRef?.Dispose();
        }
    }
}
