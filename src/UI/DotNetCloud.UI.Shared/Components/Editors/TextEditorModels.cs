namespace DotNetCloud.UI.Shared.Components.Editors;

/// <summary>
/// A caret or selection range inside the text editor, expressed in UTF-16 code units.
/// </summary>
/// <param name="Start">Start of the range (inclusive).</param>
/// <param name="End">End of the range (exclusive); equal to <paramref name="Start"/> for a plain caret.</param>
public readonly record struct TextEditorRange(int Start, int End)
{
    /// <summary>Gets a value indicating whether the range is a plain caret with nothing highlighted.</summary>
    public bool IsCollapsed => Start == End;

    /// <summary>Gets the number of characters in the range.</summary>
    public int Length => End - Start;

    /// <summary>
    /// Clamps the range into <paramref name="length"/> characters, so a stale range reported by the
    /// browser can never throw or slice outside the text.
    /// </summary>
    /// <param name="length">Length of the text the range refers to.</param>
    /// <returns>The clamped range.</returns>
    public TextEditorRange Clamp(int length)
    {
        var max = Math.Max(0, length);
        var start = Math.Clamp(Start, 0, max);
        var end = Math.Clamp(End, start, max);
        return new TextEditorRange(start, end);
    }
}

/// <summary>
/// The text produced by a text-editor action (indent, outdent, undo, redo), together with the
/// selection the editor should restore once the new text has been written back.
/// </summary>
/// <param name="Value">The full new text of the editor.</param>
/// <param name="Selection">The selection to restore after the edit.</param>
public readonly record struct TextEditorEdit(string Value, TextEditorRange Selection);

/// <summary>A snapshot of the editor text and selection, used as an undo/redo history entry.</summary>
/// <param name="Value">The text at the time the snapshot was taken.</param>
/// <param name="Selection">The selection at the time the snapshot was taken.</param>
public readonly record struct TextEditorSnapshot(string Value, TextEditorRange Selection);

/// <summary>
/// The outcome of a find operation: where the match is, which match of how many it is, and
/// whether the search wrapped around the end (or start) of the text.
/// </summary>
/// <param name="Index">Start index of the match in the text.</param>
/// <param name="Length">Length of the match.</param>
/// <param name="MatchNumber">One-based ordinal of this match among all matches.</param>
/// <param name="MatchCount">Total number of matches in the text.</param>
/// <param name="Wrapped">True when the search wrapped around the end/start of the text.</param>
public readonly record struct TextEditorFindResult(
    int Index,
    int Length,
    int MatchNumber,
    int MatchCount,
    bool Wrapped)
{
    /// <summary>Gets the matched range.</summary>
    public TextEditorRange Range => new(Index, Index + Length);
}
