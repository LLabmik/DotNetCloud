namespace DotNetCloud.UI.Shared.Components.Editors;

/// <summary>
/// The JS entry points (and the wire shape they exchange) used by <see cref="TextEditor"/> to
/// read and write the textarea. Keeping the names here means a rename in
/// <c>wwwroot/js/text-editor.js</c> cannot silently break the editing helpers.
/// </summary>
public static class TextEditorInterop
{
    /// <summary>The global JS helper object exposing the text editor's browser helpers.</summary>
    public const string JsObject = "dotnetcloudTextEditor";

    /// <summary>Method returning the textarea's text plus its current selection.</summary>
    public const string ReadStateMethod = "readState";

    /// <summary>Method writing text back into the textarea and restoring the selection.</summary>
    public const string WriteStateMethod = "writeState";

    /// <summary>Method selecting a range (used to reveal a search match).</summary>
    public const string SelectRangeMethod = "selectRange";

    /// <summary>Method wiring the textarea's key handling (Tab, undo/redo, find) and gutter scroll sync.</summary>
    public const string AttachMethod = "attach";

    /// <summary>Method removing the key handlers and scroll sync again.</summary>
    public const string DetachMethod = "detach";

    /// <summary>Method fetching a file's text content with the browser's credentials.</summary>
    public const string FetchTextMethod = "fetchText";

    /// <summary>Method saving text content back to the server with the browser's credentials.</summary>
    public const string SaveTextMethod = "saveText";

    /// <summary>Fully qualified identifier of <see cref="ReadStateMethod"/>.</summary>
    public const string ReadState = $"{JsObject}.{ReadStateMethod}";

    /// <summary>Fully qualified identifier of <see cref="WriteStateMethod"/>.</summary>
    public const string WriteState = $"{JsObject}.{WriteStateMethod}";

    /// <summary>Fully qualified identifier of <see cref="SelectRangeMethod"/>.</summary>
    public const string SelectRange = $"{JsObject}.{SelectRangeMethod}";

    /// <summary>Fully qualified identifier of <see cref="AttachMethod"/>.</summary>
    public const string Attach = $"{JsObject}.{AttachMethod}";

    /// <summary>Fully qualified identifier of <see cref="DetachMethod"/>.</summary>
    public const string Detach = $"{JsObject}.{DetachMethod}";

    /// <summary>Fully qualified identifier of <see cref="FetchTextMethod"/>.</summary>
    public const string FetchText = $"{JsObject}.{FetchTextMethod}";

    /// <summary>Fully qualified identifier of <see cref="SaveTextMethod"/>.</summary>
    public const string SaveText = $"{JsObject}.{SaveTextMethod}";
}

/// <summary>
/// A snapshot of the text editor textarea: the current text and the selected range. Produced by
/// <see cref="TextEditorInterop.ReadState"/>.
/// </summary>
public sealed record TextEditorState
{
    /// <summary>The textarea's current text.</summary>
    public string Value { get; init; } = string.Empty;

    /// <summary>Start of the selection, in UTF-16 code units.</summary>
    public int SelectionStart { get; init; }

    /// <summary>End of the selection, in UTF-16 code units.</summary>
    public int SelectionEnd { get; init; }

    /// <summary>The selected range.</summary>
    public TextEditorRange Selection => new(SelectionStart, SelectionEnd);
}
