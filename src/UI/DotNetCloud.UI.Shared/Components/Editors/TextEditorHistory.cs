namespace DotNetCloud.UI.Shared.Components.Editors;

/// <summary>
/// A bounded undo/redo history for the plain-text editor. Undo entries hold the text and
/// selection as they were <em>before</em> an edit, so <see cref="Undo"/> restores the previous
/// state and moves the current state onto the redo stack.
/// <para>
/// Consecutive single-character edits (typing, backspace) within <see cref="CoalesceWindow"/> of
/// each other are coalesced into one undo step, so Ctrl+Z undoes a burst of typing rather than one
/// character at a time.
/// </para>
/// </summary>
public sealed class TextEditorHistory
{
    /// <summary>Default maximum number of undo entries kept.</summary>
    public const int DefaultCapacity = 100;

    /// <summary>
    /// Single-character edits that arrive within this window of the previous edit are coalesced
    /// into the same undo step.
    /// </summary>
    public static readonly TimeSpan CoalesceWindow = TimeSpan.FromMilliseconds(700);

    private readonly List<TextEditorSnapshot> _undo = [];
    private readonly List<TextEditorSnapshot> _redo = [];
    private readonly int _capacity;

    private string _currentValue = string.Empty;
    private TextEditorRange _currentSelection;
    private DateTimeOffset? _lastRecordTime;

    /// <summary>Initializes a new <see cref="TextEditorHistory"/>.</summary>
    /// <param name="capacity">Maximum number of undo steps to keep.</param>
    public TextEditorHistory(int capacity = DefaultCapacity)
    {
        _capacity = Math.Max(1, capacity);
    }

    /// <summary>Gets a value indicating whether there is a previous state to restore.</summary>
    public bool CanUndo => _undo.Count > 0;

    /// <summary>Gets a value indicating whether there is a redo state to restore.</summary>
    public bool CanRedo => _redo.Count > 0;

    /// <summary>Gets the number of undo steps currently stored.</summary>
    public int UndoCount => _undo.Count;

    /// <summary>
    /// Clears the history and records <paramref name="value"/> as the starting state (for example
    /// after a new document is loaded).
    /// </summary>
    /// <param name="value">The starting text.</param>
    /// <param name="selection">The starting selection.</param>
    public void Reset(string value, TextEditorRange selection = default)
    {
        _undo.Clear();
        _redo.Clear();
        _currentValue = value ?? string.Empty;
        _currentSelection = selection.Clamp(_currentValue.Length);
        _lastRecordTime = null;
    }

    /// <summary>
    /// Records a text change. Call this after every edit with the new text and selection.
    /// </summary>
    /// <param name="value">The text after the change.</param>
    /// <param name="selection">The selection after the change.</param>
    /// <param name="timestamp">When the change happened (used to coalesce typing bursts).</param>
    /// <returns>
    /// <see langword="true"/> when the change was recorded (an undo step exists for it);
    /// <see langword="false"/> when the text did not change.
    /// </returns>
    public bool Record(string value, TextEditorRange selection, DateTimeOffset timestamp)
    {
        value ??= string.Empty;

        if (string.Equals(value, _currentValue, StringComparison.Ordinal))
        {
            _currentSelection = selection.Clamp(value.Length);
            return false;
        }

        var coalesce = _lastRecordTime is { } last
            && timestamp >= last
            && timestamp - last <= CoalesceWindow
            && IsSingleCharacterEdit(_currentValue, value);

        if (!coalesce)
        {
            _undo.Add(new TextEditorSnapshot(_currentValue, _currentSelection));
            if (_undo.Count > _capacity)
                _undo.RemoveAt(0);
        }

        _redo.Clear();
        _currentValue = value;
        _currentSelection = selection.Clamp(value.Length);
        _lastRecordTime = timestamp;
        return true;
    }

    /// <summary>
    /// Pops the most recent undo entry, pushing <paramref name="currentValue"/> onto the redo stack.
    /// </summary>
    /// <param name="currentValue">The text currently in the editor.</param>
    /// <param name="currentSelection">The selection currently in the editor.</param>
    /// <returns>The state to restore, or <see langword="null"/> when there is nothing to undo.</returns>
    public TextEditorSnapshot? Undo(string currentValue, TextEditorRange currentSelection)
    {
        if (_undo.Count == 0)
            return null;

        var snapshot = _undo[^1];
        _undo.RemoveAt(_undo.Count - 1);

        _redo.Add(new TextEditorSnapshot(currentValue ?? string.Empty, currentSelection));
        _currentValue = snapshot.Value;
        _currentSelection = snapshot.Selection;
        _lastRecordTime = null;

        return snapshot;
    }

    /// <summary>
    /// Pops the most recent redo entry, pushing <paramref name="currentValue"/> back onto the undo
    /// stack.
    /// </summary>
    /// <param name="currentValue">The text currently in the editor.</param>
    /// <param name="currentSelection">The selection currently in the editor.</param>
    /// <returns>The state to restore, or <see langword="null"/> when there is nothing to redo.</returns>
    public TextEditorSnapshot? Redo(string currentValue, TextEditorRange currentSelection)
    {
        if (_redo.Count == 0)
            return null;

        var snapshot = _redo[^1];
        _redo.RemoveAt(_redo.Count - 1);

        _undo.Add(new TextEditorSnapshot(currentValue ?? string.Empty, currentSelection));
        if (_undo.Count > _capacity)
            _undo.RemoveAt(0);

        _currentValue = snapshot.Value;
        _currentSelection = snapshot.Selection;
        _lastRecordTime = null;

        return snapshot;
    }

    /// <summary>
    /// True when <paramref name="newValue"/> is <paramref name="oldValue"/> with exactly one
    /// character inserted or removed (typing / backspace / delete).
    /// </summary>
    private static bool IsSingleCharacterEdit(string oldValue, string newValue)
    {
        var diff = newValue.Length - oldValue.Length;
        if (diff is not (1 or -1))
            return false;

        var shorter = diff == 1 ? oldValue : newValue;
        var longer = diff == 1 ? newValue : oldValue;

        var prefix = 0;
        while (prefix < shorter.Length && shorter[prefix] == longer[prefix])
            prefix++;

        for (var i = prefix; i < shorter.Length; i++)
        {
            if (shorter[i] != longer[i + 1])
                return false;
        }

        return true;
    }
}
