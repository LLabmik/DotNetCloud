using System.Text;

namespace DotNetCloud.Core.Server.AdminCli;

/// <summary>A styled text segment safe to render in the browser.</summary>
/// <param name="Text">Plain text (control characters removed).</param>
/// <param name="CssClass">Space-separated CSS classes, or <see langword="null"/> for default styling.</param>
public sealed record AdminCliOutputSegment(string Text, string? CssClass);

/// <summary>
/// Converts arbitrary child-process output into safe styled segments.
/// </summary>
/// <remarks>
/// Only SGR color/bold sequences are honoured (mapped to a fixed set of CSS classes); every other
/// ANSI/escape sequence and control character is stripped. State persists across <see cref="Feed"/>
/// calls so escape sequences split across chunks still tokenize correctly. The output is rendered
/// as text nodes and CSS classes — never raw HTML.
/// </remarks>
public sealed class AdminCliAnsiTokenizer
{
    private static readonly string[] ForegroundClasses =
    [
        "ansi-black", "ansi-red", "ansi-green", "ansi-yellow",
        "ansi-blue", "ansi-magenta", "ansi-cyan", "ansi-white"
    ];

    private static readonly string[] BrightForegroundClasses =
    [
        "ansi-bright-black", "ansi-bright-red", "ansi-bright-green", "ansi-bright-yellow",
        "ansi-bright-blue", "ansi-bright-magenta", "ansi-bright-cyan", "ansi-bright-white"
    ];

    private readonly StringBuilder _text = new();
    private readonly StringBuilder _escape = new();
    private readonly List<AdminCliOutputSegment> _segments = [];

    private bool _inEscape;
    private string? _foregroundClass;
    private bool _bold;

    /// <summary>Feeds a chunk of output and returns the completed styled segments.</summary>
    public IReadOnlyList<AdminCliOutputSegment> Feed(string chunk)
    {
        _segments.Clear();
        if (string.IsNullOrEmpty(chunk))
        {
            return _segments;
        }

        foreach (var c in chunk)
        {
            if (_inEscape)
            {
                _escape.Append(c);
                if (c == '[' && _escape.Length == 2)
                {
                    continue; // CSI introducer
                }

                if (c == '[' && _escape.Length > 2)
                {
                    // Malformed double CSI; drop and restart.
                    _escape.Clear();
                    continue;
                }

                if (_escape.Length >= 2 && c >= 0x40 && c <= 0x7E)
                {
                    CompleteEscape(c);
                    _inEscape = false;
                    _escape.Clear();
                }
                else if (_escape.Length > 32)
                {
                    // Bound pathological escape sequences.
                    _inEscape = false;
                    _escape.Clear();
                }

                continue;
            }

            if (c == '\u001b')
            {
                _inEscape = true;
                _escape.Append(c);
                continue;
            }

            if (c == '\n' || c == '\t')
            {
                _text.Append(c);
                continue;
            }

            if (char.IsControl(c))
            {
                continue; // strip CR and other control characters
            }

            _text.Append(c);
        }

        FlushText();
        return _segments;
    }

    /// <summary>Flushes any pending plain text (no style change).</summary>
    public IReadOnlyList<AdminCliOutputSegment> Complete()
    {
        _segments.Clear();
        if (_inEscape)
        {
            _inEscape = false;
            _escape.Clear();
        }

        FlushText();
        return _segments;
    }

    private void CompleteEscape(char final)
    {
        if (final != 'm' || _escape.Length < 3 || _escape[1] != '[')
        {
            return; // Drop non-SGR sequences entirely.
        }

        // _escape is ESC [ params m. Flush pending text with the previous style before the
        // style change so segments are split correctly.
        var parameters = _escape.ToString(2, _escape.Length - 3);
        FlushText();
        ApplySgr(parameters);
    }

    private void ApplySgr(string parameters)
    {
        var parts = parameters.Length == 0 ? ["0"] : parameters.Split(';');
        foreach (var part in parts)
        {
            if (!int.TryParse(part.Length == 0 ? "0" : part, out var code))
            {
                continue;
            }

            switch (code)
            {
                case 0:
                    _foregroundClass = null;
                    _bold = false;
                    break;
                case 1:
                    _bold = true;
                    break;
                case 22:
                    _bold = false;
                    break;
                case 39:
                    _foregroundClass = null;
                    break;
                default:
                    if (code is >= 30 and <= 37)
                    {
                        _foregroundClass = ForegroundClasses[code - 30];
                    }
                    else if (code is >= 90 and <= 97)
                    {
                        _foregroundClass = BrightForegroundClasses[code - 90];
                    }

                    // Background colors and other SGR codes are ignored (stripped).
                    break;
            }
        }
    }

    private void FlushText()
    {
        if (_text.Length == 0)
        {
            return;
        }

        var css = _bold
            ? (_foregroundClass is null ? "ansi-bold" : $"ansi-bold {_foregroundClass}")
            : _foregroundClass;

        _segments.Add(new AdminCliOutputSegment(_text.ToString(), css));
        _text.Clear();
    }
}
