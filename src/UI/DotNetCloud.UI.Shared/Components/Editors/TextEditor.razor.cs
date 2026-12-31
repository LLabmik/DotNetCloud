using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;

namespace DotNetCloud.UI.Shared.Components.Editors;

/// <summary>
/// Code-behind for the <see cref="TextEditor"/> component: a plain-text, monospaced editor with a
/// line-number gutter and text-only editing helpers (undo/redo, find, indent/outdent, word wrap).
/// </summary>
public partial class TextEditor : ComponentBase, IAsyncDisposable
{
    private readonly TextEditorHistory _history = new();
    private ElementReference _textareaRef;
    private ElementReference _gutterRef;
    private ElementReference _findInputRef;
    private DotNetObjectReference<TextEditor>? _selfRef;
    private string? _attachedElementId;
    private string? _lastContent;
    private bool _initialized;
    private bool _wrapLines;
    private bool _findOpen;
    private bool _pendingFindFocus;
    private string _findQuery = string.Empty;
    private bool _findCaseSensitive;
    private string _findStatus = string.Empty;

    /// <summary>
    /// The raw text being edited.
    /// </summary>
    [Parameter]
    public string Content { get; set; } = string.Empty;

    /// <summary>
    /// Callback fired when the content changes (typing or an editing helper).
    /// </summary>
    [Parameter]
    public EventCallback<string> ContentChanged { get; set; }

    /// <summary>
    /// Custom placeholder text for the editor textarea.
    /// </summary>
    [Parameter]
    public string? Placeholder { get; set; }

    /// <summary>
    /// Number of visible rows in the editor textarea. Defaults to 0 (auto/flex).
    /// </summary>
    [Parameter]
    public int Rows { get; set; }

    /// <summary>
    /// When true, the editor fills the height its parent gives it and scrolls internally, so the
    /// toolbar and status bar stay on screen and the page behind it does not grow.
    /// </summary>
    [Parameter]
    public bool FillHeight { get; set; }

    /// <summary>
    /// When true, the textarea is read-only and the editing helpers are disabled.
    /// </summary>
    [Parameter]
    public bool ReadOnly { get; set; }

    /// <summary>
    /// When true, the browser's spell checker is enabled for the textarea.
    /// </summary>
    [Parameter]
    public bool SpellCheck { get; set; }

    /// <summary>
    /// When true, long lines wrap instead of scrolling horizontally.
    /// </summary>
    [Parameter]
    public bool DefaultWrapLines { get; set; }

    /// <summary>
    /// Accessible label for the textarea.
    /// </summary>
    [Parameter]
    public string? AriaLabel { get; set; }

    /// <summary>
    /// Raised when the user presses Ctrl+S / Cmd+S inside the editor.
    /// </summary>
    [Parameter]
    public EventCallback OnSaveRequested { get; set; }

    /// <summary>Gets the number of lines in the current content (at least 1).</summary>
    protected int LineCount => TextEditorEditing.CountLines(Content);

    /// <summary>Gets the number of characters in the current content.</summary>
    protected int CharacterCount => Content?.Length ?? 0;

    /// <summary>Gets a value indicating whether an undo step is available.</summary>
    protected bool CanUndo => !ReadOnly && _history.CanUndo;

    /// <summary>Gets a value indicating whether a redo step is available.</summary>
    protected bool CanRedo => !ReadOnly && _history.CanRedo;

    /// <summary>Gets a value indicating whether word wrap is on.</summary>
    protected bool WrapLines => _wrapLines;

    /// <inheritdoc />
    protected override void OnParametersSet()
    {
        Content ??= string.Empty;

        if (!_initialized)
        {
            _initialized = true;
            _wrapLines = DefaultWrapLines;
            _history.Reset(Content);
            _lastContent = Content;
            return;
        }

        if (!string.Equals(Content, _lastContent, StringComparison.Ordinal))
        {
            // An external content change (for example a newly loaded file) is a fresh baseline:
            // the previous document's undo history must not apply to it.
            _history.Reset(Content);
            _lastContent = Content;
        }
    }

    /// <inheritdoc />
    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (_textareaRef.Id is { } textareaId && textareaId != _attachedElementId)
        {
            _selfRef ??= DotNetObjectReference.Create(this);

            try
            {
                await JS.InvokeVoidAsync(TextEditorInterop.Attach, _textareaRef, _gutterRef, _selfRef);
                _attachedElementId = textareaId;
            }
            catch (JSDisconnectedException)
            {
                // Circuit gone — the editor still works without the key/scroll helpers.
            }
            catch (JSException)
            {
                // Interop failed; keep the component usable.
            }
        }

        if (_pendingFindFocus)
        {
            _pendingFindFocus = false;
            try
            {
                await _findInputRef.FocusAsync();
            }
            catch (JSDisconnectedException)
            {
                // Circuit gone.
            }
        }
    }

    /// <summary>
    /// Records the edit in the undo history after the bound textarea value changes.
    /// </summary>
    protected async Task OnContentChangedAsync()
    {
        var state = await ReadStateAsync();
        var selection = state?.Selection
            ?? new TextEditorRange(Content.Length, Content.Length);

        if (!ReadOnly)
        {
            _history.Record(Content, selection, DateTimeOffset.UtcNow);
        }

        _lastContent = Content;
        await ContentChanged.InvokeAsync(Content);
    }

    /// <summary>Undoes the last edit.</summary>
    protected async Task UndoAsync()
    {
        if (ReadOnly)
            return;

        var state = await ReadStateAsync();
        if (state is null)
            return;

        var snapshot = _history.Undo(state.Value, state.Selection);
        if (snapshot is null)
            return;

        await RestoreSnapshotAsync(snapshot.Value);
    }

    /// <summary>Redoes the last undone edit.</summary>
    protected async Task RedoAsync()
    {
        if (ReadOnly)
            return;

        var state = await ReadStateAsync();
        if (state is null)
            return;

        var snapshot = _history.Redo(state.Value, state.Selection);
        if (snapshot is null)
            return;

        await RestoreSnapshotAsync(snapshot.Value);
    }

    /// <summary>Indents the current line or every line touched by the selection.</summary>
    protected Task IndentAsync()
    {
        if (ReadOnly)
            return Task.CompletedTask;

        return ApplyEditAsync(state => TextEditorEditing.Indent(state.Value, state.Selection));
    }

    /// <summary>Outdents the current line or every line touched by the selection.</summary>
    protected Task OutdentAsync()
    {
        if (ReadOnly)
            return Task.CompletedTask;

        return ApplyEditAsync(state => TextEditorEditing.Outdent(state.Value, state.Selection));
    }

    /// <summary>Toggles word wrapping.</summary>
    protected void ToggleWrapLines() => _wrapLines = !_wrapLines;

    /// <summary>Opens the find bar and focuses it.</summary>
    protected async Task OpenFindAsync()
    {
        _findOpen = true;
        _pendingFindFocus = true;
        await InvokeAsync(StateHasChanged);
    }

    /// <summary>Closes the find bar and returns focus to the textarea.</summary>
    protected void CloseFind()
    {
        _findOpen = false;
        _findStatus = string.Empty;
        _ = FocusTextareaAsync();
    }

    /// <summary>Finds the next match after the current selection.</summary>
    protected Task FindNextAsync() => SearchAsync(backwards: false);

    /// <summary>Finds the previous match before the current selection.</summary>
    protected Task FindPreviousAsync() => SearchAsync(backwards: true);

    /// <summary>Toggles case-sensitive search and re-runs the current query.</summary>
    protected async Task ToggleFindCaseSensitiveAsync()
    {
        _findCaseSensitive = !_findCaseSensitive;
        await SearchAsync(backwards: false);
    }

    /// <summary>Handles Enter / Shift+Enter / Escape inside the find input.</summary>
    protected async Task HandleFindKeyDown(KeyboardEventArgs e)
    {
        switch (e.Key)
        {
            case "Enter":
                if (e.ShiftKey)
                    await FindPreviousAsync();
                else
                    await FindNextAsync();
                break;
            case "Escape":
                CloseFind();
                break;
        }
    }

    /// <summary>
    /// Handles the Tab key reported by the browser: Tab indents, Shift+Tab outdents.
    /// </summary>
    [JSInvokable]
    public Task OnTabKeyAsync(bool shiftKey) => shiftKey ? OutdentAsync() : IndentAsync();

    /// <summary>Handles Ctrl/Cmd+Z reported by the browser.</summary>
    [JSInvokable]
    public Task OnUndoKeyAsync() => UndoAsync();

    /// <summary>Handles Ctrl/Cmd+Y and Ctrl/Cmd+Shift+Z reported by the browser.</summary>
    [JSInvokable]
    public Task OnRedoKeyAsync() => RedoAsync();

    /// <summary>Handles Ctrl/Cmd+F reported by the browser.</summary>
    [JSInvokable]
    public Task OnFindKeyAsync() => OpenFindAsync();

    /// <summary>Handles Ctrl/Cmd+S reported by the browser.</summary>
    [JSInvokable]
    public Task OnSaveKeyAsync() => OnSaveRequested.InvokeAsync();

    private async Task SearchAsync(bool backwards)
    {
        if (string.IsNullOrEmpty(_findQuery))
        {
            _findStatus = string.Empty;
            return;
        }

        var state = await ReadStateAsync();
        if (state is null)
            return;

        var fromIndex = backwards ? state.SelectionStart : state.SelectionEnd;
        var result = TextEditorEditing.Find(state.Value, _findQuery, fromIndex, backwards, _findCaseSensitive);

        if (result is null)
        {
            _findStatus = "No matches";
            return;
        }

        _findStatus = $"{result.Value.MatchNumber} of {result.Value.MatchCount}";
        await SelectRangeAsync(result.Value.Range);
    }

    private async Task ApplyEditAsync(Func<TextEditorState, TextEditorEdit> edit)
    {
        var state = await ReadStateAsync();
        if (state is null)
            return;

        var result = edit(state);
        if (string.Equals(result.Value, state.Value, StringComparison.Ordinal))
        {
            // Nothing changed (for example Outdent on a line with no indent): just restore the caret.
            await SelectRangeAsync(result.Selection);
            return;
        }

        await WriteStateAsync(result.Value, result.Selection);

        Content = result.Value;
        _lastContent = result.Value;
        _history.Record(result.Value, result.Selection, DateTimeOffset.UtcNow);

        await ContentChanged.InvokeAsync(Content);
        StateHasChanged();
    }

    private async Task RestoreSnapshotAsync(TextEditorSnapshot snapshot)
    {
        await WriteStateAsync(snapshot.Value, snapshot.Selection);

        Content = snapshot.Value;
        _lastContent = snapshot.Value;

        await ContentChanged.InvokeAsync(Content);
        StateHasChanged();
    }

    private async Task<TextEditorState?> ReadStateAsync()
    {
        try
        {
            return await JS.InvokeAsync<TextEditorState?>(TextEditorInterop.ReadState, _textareaRef);
        }
        catch (JSDisconnectedException)
        {
            return null;
        }
        catch (JSException)
        {
            return null;
        }
    }

    private async Task WriteStateAsync(string value, TextEditorRange selection)
    {
        try
        {
            await JS.InvokeVoidAsync(TextEditorInterop.WriteState, _textareaRef,
                value, selection.Start, selection.End);
        }
        catch (JSDisconnectedException)
        {
            // Circuit gone — the text still has to reach the parent below.
        }
        catch (JSException)
        {
            // Interop failed; keep the text edit rather than losing it.
        }
    }

    private async Task SelectRangeAsync(TextEditorRange range)
    {
        try
        {
            await JS.InvokeVoidAsync(TextEditorInterop.SelectRange, _textareaRef, range.Start, range.End);
        }
        catch (JSDisconnectedException)
        {
            // Circuit gone.
        }
        catch (JSException)
        {
            // Interop failed; the search status still shows.
        }
    }

    private async Task FocusTextareaAsync()
    {
        try
        {
            await _textareaRef.FocusAsync();
        }
        catch (JSDisconnectedException)
        {
            // Circuit gone.
        }
        catch (InvalidOperationException)
        {
            // Element no longer rendered.
        }
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (_attachedElementId is not null)
        {
            _attachedElementId = null;
            try
            {
                await JS.InvokeVoidAsync(TextEditorInterop.Detach, _textareaRef);
            }
            catch (Exception ex) when (ex is JSDisconnectedException or InvalidOperationException or ObjectDisposedException)
            {
                // Best effort: the circuit or the script may already be gone.
            }
        }

        _selfRef?.Dispose();
        _selfRef = null;
    }
}
