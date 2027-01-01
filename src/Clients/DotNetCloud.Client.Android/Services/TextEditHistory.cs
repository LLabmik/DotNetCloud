namespace DotNetCloud.Client.Android.Services;

/// <summary>
/// A bounded undo/redo history for the Android plain-text editor. Undo entries hold the text as
/// it was <em>before</em> an edit; consecutive single-character edits (typing, backspace) within
/// <see cref="CoalesceWindow"/> of each other are coalesced into one undo step.
/// </summary>
public sealed class TextEditHistory
{
    /// <summary>Default maximum number of undo entries kept.</summary>
    public const int DefaultCapacity = 100;

    /// <summary>
    /// Single-character edits that arrive within this window of the previous edit are coalesced
    /// into the same undo step.
    /// </summary>
    public static readonly TimeSpan CoalesceWindow = TimeSpan.FromMilliseconds(700);

    private readonly List<string> _undo = [];
    private readonly List<string> _redo = [];
    private readonly int _capacity;

    private string _current = string.Empty;
    private DateTimeOffset? _lastRecordTime;

    /// <summary>Initializes a new <see cref="TextEditHistory"/>.</summary>
    /// <param name="capacity">Maximum number of undo steps to keep.</param>
    public TextEditHistory(int capacity = DefaultCapacity)
    {
        _capacity = Math.Max(1, capacity);
    }

    /// <summary>Gets a value indicating whether there is a previous state to restore.</summary>
    public bool CanUndo => _undo.Count > 0;

    /// <summary>Gets a value indicating whether there is a redo state to restore.</summary>
    public bool CanRedo => _redo.Count > 0;

    /// <summary>Gets the number of undo steps currently stored.</summary>
    public int UndoCount => _undo.Count;

    /// <summary>Clears the history and records <paramref name="value"/> as the starting state.</summary>
    /// <param name="value">The starting text.</param>
    public void Reset(string? value)
    {
        _undo.Clear();
        _redo.Clear();
        _current = value ?? string.Empty;
        _lastRecordTime = null;
    }

    /// <summary>
    /// Records a text change (call after every edit).
    /// </summary>
    /// <param name="value">The text after the change.</param>
    /// <param name="timestamp">When the change happened (used to coalesce typing bursts).</param>
    /// <returns><see langword="true"/> when the text changed; <see langword="false"/> otherwise.</returns>
    public bool Record(string? value, DateTimeOffset timestamp)
    {
        value ??= string.Empty;

        if (string.Equals(value, _current, StringComparison.Ordinal))
            return false;

        var coalesce = _lastRecordTime is { } last
            && timestamp >= last
            && timestamp - last <= CoalesceWindow
            && IsSingleCharacterEdit(_current, value);

        if (!coalesce)
        {
            _undo.Add(_current);
            if (_undo.Count > _capacity)
                _undo.RemoveAt(0);
        }

        _redo.Clear();
        _current = value;
        _lastRecordTime = timestamp;
        return true;
    }

    /// <summary>Pops the most recent undo entry and pushes <paramref name="current"/> onto redo.</summary>
    /// <param name="current">The text currently in the editor.</param>
    /// <returns>The state to restore, or <see langword="null"/> when there is nothing to undo.</returns>
    public string? Undo(string? current)
    {
        if (_undo.Count == 0)
            return null;

        var previous = _undo[^1];
        _undo.RemoveAt(_undo.Count - 1);

        _redo.Add(current ?? string.Empty);
        _current = previous;
        _lastRecordTime = null;
        return previous;
    }

    /// <summary>Pops the most recent redo entry and pushes <paramref name="current"/> onto undo.</summary>
    /// <param name="current">The text currently in the editor.</param>
    /// <returns>The state to restore, or <see langword="null"/> when there is nothing to redo.</returns>
    public string? Redo(string? current)
    {
        if (_redo.Count == 0)
            return null;

        var next = _redo[^1];
        _redo.RemoveAt(_redo.Count - 1);

        _undo.Add(current ?? string.Empty);
        if (_undo.Count > _capacity)
            _undo.RemoveAt(0);

        _current = next;
        _lastRecordTime = null;
        return next;
    }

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
