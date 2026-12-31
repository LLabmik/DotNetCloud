using System.Text;

namespace DotNetCloud.UI.Shared.Components.Editors;

/// <summary>
/// The pure text edits behind the plain-text editor's editing helpers (indent, outdent, find)
/// and its line counter. Every method is a side-effect-free function over the editor text, so
/// the behaviour is unit-testable without a browser.
/// </summary>
public static class TextEditorEditing
{
    /// <summary>The default indent inserted by <see cref="Indent"/> — four spaces.</summary>
    public const string DefaultIndentUnit = "    ";

    /// <summary>The default number of leading spaces removed by <see cref="Outdent"/>.</summary>
    public const int DefaultIndentWidth = 4;

    /// <summary>
    /// Counts the lines in <paramref name="value"/>. An empty or null text still has one (empty) line.
    /// </summary>
    /// <param name="value">The editor text.</param>
    /// <returns>The number of lines, at least 1.</returns>
    public static int CountLines(string? value)
    {
        if (string.IsNullOrEmpty(value))
            return 1;

        var lines = 1;
        foreach (var c in value)
        {
            if (c == '\n')
                lines++;
        }

        return lines;
    }

    /// <summary>
    /// Inserts <paramref name="indentUnit"/> at the start of every line touched by
    /// <paramref name="selection"/>. A collapsed caret indents the line it sits on and moves
    /// right with the inserted text; a highlighted block keeps the same text selected.
    /// </summary>
    /// <param name="value">The current text.</param>
    /// <param name="selection">The current selection.</param>
    /// <param name="indentUnit">The text inserted at each line start (defaults to four spaces).</param>
    /// <returns>The indented text and the selection to restore.</returns>
    public static TextEditorEdit Indent(
        string value,
        TextEditorRange selection,
        string indentUnit = DefaultIndentUnit)
    {
        value ??= string.Empty;
        indentUnit ??= string.Empty;

        var range = selection.Clamp(value.Length);
        if (indentUnit.Length == 0)
            return new TextEditorEdit(value, range);

        var lineStarts = CoveredLineStarts(value, range);

        var sb = new StringBuilder(value.Length + (lineStarts.Count * indentUnit.Length));
        var cursor = 0;
        foreach (var start in lineStarts)
        {
            sb.Append(value, cursor, start - cursor);
            sb.Append(indentUnit);
            cursor = start;
        }

        sb.Append(value, cursor, value.Length - cursor);

        var startShift = lineStarts.Count(start => start <= range.Start) * indentUnit.Length;
        var newStart = range.Start + startShift;
        var newEnd = range.IsCollapsed
            ? newStart
            : range.End + (lineStarts.Count(start => start < range.End) * indentUnit.Length);

        return new TextEditorEdit(sb.ToString(), new TextEditorRange(newStart, Math.Max(newStart, newEnd)));
    }

    /// <summary>
    /// Removes one leading indent from every line touched by <paramref name="selection"/> — a tab
    /// counts as one indent, otherwise up to <paramref name="indentWidth"/> leading spaces are
    /// removed. Lines with no leading whitespace are left alone.
    /// </summary>
    /// <param name="value">The current text.</param>
    /// <param name="selection">The current selection.</param>
    /// <param name="indentWidth">Maximum leading spaces removed from a line (defaults to four).</param>
    /// <returns>The outdented text and the selection to restore.</returns>
    public static TextEditorEdit Outdent(
        string value,
        TextEditorRange selection,
        int indentWidth = DefaultIndentWidth)
    {
        value ??= string.Empty;

        var range = selection.Clamp(value.Length);
        if (indentWidth < 1)
            return new TextEditorEdit(value, range);

        var removals = new List<(int Start, int Length)>();
        foreach (var start in CoveredLineStarts(value, range))
        {
            if (start >= value.Length)
                continue;

            if (value[start] == '\t')
            {
                removals.Add((start, 1));
                continue;
            }

            var spaces = 0;
            while (spaces < indentWidth
                && start + spaces < value.Length
                && value[start + spaces] == ' ')
            {
                spaces++;
            }

            if (spaces > 0)
                removals.Add((start, spaces));
        }

        if (removals.Count == 0)
            return new TextEditorEdit(value, range);

        var sb = new StringBuilder(value.Length);
        var cursor = 0;
        foreach (var (start, length) in removals)
        {
            sb.Append(value, cursor, start - cursor);
            cursor = start + length;
        }

        sb.Append(value, cursor, value.Length - cursor);

        var newStart = MapPositionAfterRemovals(range.Start, removals);
        var newEnd = range.IsCollapsed
            ? newStart
            : Math.Max(newStart, MapPositionAfterRemovals(range.End, removals));

        return new TextEditorEdit(sb.ToString(), new TextEditorRange(newStart, newEnd));
    }

    /// <summary>
    /// Finds the next (or previous) occurrence of <paramref name="query"/> starting at
    /// <paramref name="fromIndex"/>, wrapping around the ends of the text. Returns
    /// <see langword="null"/> when the query is empty or does not occur.
    /// </summary>
    /// <param name="value">The text to search.</param>
    /// <param name="query">The text to look for.</param>
    /// <param name="fromIndex">
    /// Where to start: forward searches start at this index, backward searches look before it.
    /// </param>
    /// <param name="backwards">True to search toward the start of the text.</param>
    /// <param name="caseSensitive">True for an ordinal, case-sensitive search.</param>
    /// <returns>The match, or <see langword="null"/> when there is none.</returns>
    public static TextEditorFindResult? Find(
        string value,
        string query,
        int fromIndex,
        bool backwards = false,
        bool caseSensitive = false)
    {
        value ??= string.Empty;
        if (string.IsNullOrEmpty(query))
            return null;

        var comparison = caseSensitive
            ? StringComparison.Ordinal
            : StringComparison.OrdinalIgnoreCase;

        var matches = new List<int>();
        var searchFrom = 0;
        while (searchFrom <= value.Length - query.Length)
        {
            var found = value.IndexOf(query, searchFrom, comparison);
            if (found < 0)
                break;

            matches.Add(found);
            searchFrom = found + Math.Max(1, query.Length);
        }

        if (matches.Count == 0)
            return null;

        var origin = Math.Clamp(fromIndex, 0, value.Length);
        var chosen = -1;
        var wrapped = false;

        if (backwards)
        {
            for (var i = matches.Count - 1; i >= 0; i--)
            {
                if (matches[i] < origin)
                {
                    chosen = i;
                    break;
                }
            }

            if (chosen < 0)
            {
                chosen = matches.Count - 1;
                wrapped = true;
            }
        }
        else
        {
            for (var i = 0; i < matches.Count; i++)
            {
                if (matches[i] >= origin)
                {
                    chosen = i;
                    break;
                }
            }

            if (chosen < 0)
            {
                chosen = 0;
                wrapped = true;
            }
        }

        return new TextEditorFindResult(
            matches[chosen],
            query.Length,
            chosen + 1,
            matches.Count,
            wrapped);
    }

    /// <summary>
    /// The start indices of every line covered by the selection: the line the range starts on
    /// through the line the last selected character sits on. A selection that ends exactly at a
    /// line start does not include that next line.
    /// </summary>
    private static List<int> CoveredLineStarts(string value, TextEditorRange range)
    {
        var firstLineStart = LineStartOf(value, range.Start);
        var lastLineStart = range.IsCollapsed
            ? firstLineStart
            : LineStartOf(value, Math.Max(range.Start, range.End - 1));

        var starts = new List<int> { firstLineStart };
        var cursor = firstLineStart;
        while (cursor < lastLineStart)
        {
            var next = value.IndexOf('\n', cursor);
            if (next < 0 || next + 1 > lastLineStart)
                break;

            cursor = next + 1;
            starts.Add(cursor);
        }

        return starts;
    }

    private static int LineStartOf(string value, int index)
    {
        var position = Math.Clamp(index, 0, value.Length);
        if (position == 0)
            return 0;

        var newline = value.LastIndexOf('\n', position - 1);
        return newline < 0 ? 0 : newline + 1;
    }

    private static int MapPositionAfterRemovals(int position, List<(int Start, int Length)> removals)
    {
        var shift = 0;
        foreach (var (start, length) in removals)
        {
            var end = start + length;
            if (position >= end)
            {
                shift += length;
            }
            else if (position > start)
            {
                // The position sat inside the whitespace that was removed — collapse to the line start.
                return start - shift;
            }
            else
            {
                break;
            }
        }

        return position - shift;
    }
}
