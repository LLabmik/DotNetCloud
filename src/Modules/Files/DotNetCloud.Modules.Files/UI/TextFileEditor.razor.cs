using System.Text;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;
using DotNetCloud.UI.Shared.Components.Editors;

namespace DotNetCloud.Modules.Files.UI;

/// <summary>
/// Code-behind for the full-screen plain-text editor modal. Loads the file's text content through
/// the browser (so the auth cookie applies), edits it with the shared <see cref="TextEditor"/>
/// component, and saves it back as a new file version via <c>PUT /api/v1/files/{id}/content</c>.
/// </summary>
public partial class TextFileEditor : ComponentBase
{
    private ElementReference _containerRef;
    private string _content = string.Empty;
    private string _savedContent = string.Empty;
    private Guid _loadedNodeId;
    private bool _focusContainer;

    /// <summary>The file node being edited.</summary>
    [Parameter, EditorRequired]
    public FileNodeViewModel Node { get; set; } = default!;

    /// <summary>
    /// Base URL of the Files API (e.g. <c>https://cloud.example.com</c>). Empty uses relative URLs.
    /// </summary>
    [Parameter]
    public string ApiBaseUrl { get; set; } = string.Empty;

    /// <summary>Invoked when the user closes the editor (after any discard confirmation).</summary>
    [Parameter]
    public EventCallback OnClose { get; set; }

    /// <summary>Invoked with the node id after a successful save.</summary>
    [Parameter]
    public EventCallback<Guid> OnSaved { get; set; }

    [Inject]
    private IJSRuntime Js { get; set; } = default!;

    /// <summary>Gets a value indicating whether the file content is being loaded.</summary>
    protected bool IsLoading { get; private set; }

    /// <summary>Gets a value indicating whether a save is in progress.</summary>
    protected bool IsSaving { get; private set; }

    /// <summary>Gets the load error message, or <see langword="null"/> when the file loaded.</summary>
    protected string? LoadError { get; private set; }

    /// <summary>Gets a short status message shown in the header (for example "Saved").</summary>
    protected string? StatusMessage { get; private set; }

    /// <summary>Gets a value indicating whether the text has unsaved changes.</summary>
    protected bool IsDirty => !string.Equals(_content, _savedContent, StringComparison.Ordinal);

    /// <summary>Gets a value indicating whether the Save button is actionable.</summary>
    protected bool CanSave => !IsLoading && !IsSaving && IsDirty;

    /// <inheritdoc />
    protected override async Task OnParametersSetAsync()
    {
        if (Node is null || Node.Id == Guid.Empty)
            return;

        if (_loadedNodeId != Node.Id)
        {
            _loadedNodeId = Node.Id;
            _focusContainer = true;
            await LoadAsync();
        }
    }

    /// <inheritdoc />
    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (_focusContainer)
        {
            _focusContainer = false;
            try
            {
                await _containerRef.FocusAsync();
            }
            catch (JSDisconnectedException)
            {
                // Circuit gone.
            }
        }
    }

    /// <summary>
    /// Loads (or reloads) the file's text content. Refuses files above
    /// <see cref="TextEditorLimits.MaxEditableBytes"/> — the editor holds the whole text in the
    /// browser, so a large file would stall the circuit and could never be saved back.
    /// </summary>
    protected async Task LoadAsync()
    {
        IsLoading = true;
        LoadError = null;
        StatusMessage = null;
        StateHasChanged();

        try
        {
            if (TextEditorLimits.IsTooLargeToOpen(Node.Size))
            {
                LoadError = TextEditorLimits.TooLargeMessage;
                return;
            }

            var url = BuildContentUrl(includeVersion: true);
            var text = await Js.InvokeAsync<string>(TextEditorInterop.FetchText, url) ?? string.Empty;
            if (TextEditorLimits.IsTooLargeToOpen(text.Length))
            {
                LoadError = TextEditorLimits.TooLargeMessage;
                return;
            }

            _content = text;
            _savedContent = _content;
        }
        catch (Exception ex) when (ex is JSException or JSDisconnectedException or InvalidOperationException)
        {
            LoadError = "The file could not be loaded. Check your connection and try again.";
        }
        finally
        {
            IsLoading = false;
            StateHasChanged();
        }
    }

    /// <summary>
    /// Tracks the editor content so the dirty state and Save button stay current.
    /// </summary>
    protected void OnEditorContentChanged(string value)
    {
        _content = value ?? string.Empty;
        StatusMessage = null;
    }

    /// <summary>
    /// Saves the current text back to the server as a new file version.
    /// </summary>
    protected async Task SaveAsync()
    {
        if (!CanSave)
            return;

        // Capture the text being saved BEFORE the await: anything typed while the PUT is in
        // flight must stay dirty (the server only has the captured text).
        var content = _content;
        if (TextEditorLimits.IsTooLargeToSave(Encoding.UTF8.GetByteCount(content)))
        {
            StatusMessage = TextEditorLimits.TooLargeToSaveMessage;
            return;
        }

        IsSaving = true;
        StatusMessage = null;
        StateHasChanged();

        try
        {
            var url = BuildContentUrl(includeVersion: false);
            var saved = await Js.InvokeAsync<bool>(TextEditorInterop.SaveText, url, content);
            if (!saved)
            {
                StatusMessage = "Save failed — check your access and try again.";
                return;
            }

            _savedContent = content;
            StatusMessage = "Saved";

            if (OnSaved.HasDelegate)
                await OnSaved.InvokeAsync(Node.Id);
        }
        catch (Exception ex) when (ex is JSException or JSDisconnectedException or InvalidOperationException)
        {
            StatusMessage = "Save failed — check your connection and try again.";
        }
        finally
        {
            IsSaving = false;
            StateHasChanged();
        }
    }

    /// <summary>
    /// Closes the editor, confirming first when there are unsaved changes.
    /// </summary>
    protected async Task CloseAsync()
    {
        if (IsSaving)
            return;

        if (IsDirty)
        {
            bool discard;
            try
            {
                discard = await Js.InvokeAsync<bool>("confirm", "Discard unsaved changes?");
            }
            catch (Exception ex) when (ex is JSException or JSDisconnectedException or InvalidOperationException)
            {
                discard = true;
            }

            if (!discard)
                return;
        }

        if (OnClose.HasDelegate)
            await OnClose.InvokeAsync();
    }

    /// <summary>Handles Escape to close the editor.</summary>
    protected async Task HandleKeyDown(KeyboardEventArgs e)
    {
        if (e.Key == "Escape")
            await CloseAsync();
    }

    private string BuildContentUrl(bool includeVersion)
    {
        var baseUrl = string.IsNullOrWhiteSpace(ApiBaseUrl) ? string.Empty : ApiBaseUrl.TrimEnd('/');
        var version = Node.CurrentVersion > 0 ? Node.CurrentVersion : 1;
        return includeVersion
            ? $"{baseUrl}/api/v1/files/{Node.Id}/content?v={version}"
            : $"{baseUrl}/api/v1/files/{Node.Id}/content";
    }
}
