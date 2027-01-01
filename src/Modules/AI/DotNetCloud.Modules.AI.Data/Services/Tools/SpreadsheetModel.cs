using System.Globalization;

namespace DotNetCloud.Modules.AI.Data.Services.Tools;

/// <summary>One table cell: its numeric value (when numeric) and its raw text (when not).</summary>
internal readonly record struct SpreadsheetCell(string? Text, decimal? Number)
{
    /// <summary>Whether the cell holds a numeric value.</summary>
    public bool IsNumeric => Number.HasValue;

    /// <summary>Whether the cell is empty (no number and no text).</summary>
    public bool IsEmpty => Number is null && string.IsNullOrWhiteSpace(Text);

    /// <summary>The cell text for a numeric cell is its invariant representation.</summary>
    public string? DisplayText => Text ?? Number?.ToString(CultureInfo.InvariantCulture);

    /// <summary>Creates a cell from raw text: numeric-looking text becomes a numeric cell.</summary>
    public static SpreadsheetCell FromText(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return default;
        }

        var trimmed = text.Trim();
        var numericText = trimmed.TrimStart('$', '\u20AC', '\u00A3', '\u00A5').Replace("\u00A0", string.Empty);
        if (decimal.TryParse(numericText, NumberStyles.Number | NumberStyles.AllowExponent, CultureInfo.InvariantCulture, out var number))
        {
            // Reject values that look like dotted identifiers/dates (e.g. "1.2.3") — TryParse already fails on those.
            return new SpreadsheetCell(trimmed, number);
        }

        return new SpreadsheetCell(trimmed, null);
    }

    /// <summary>Creates a numeric cell.</summary>
    public static SpreadsheetCell FromNumber(decimal number) =>
        new(number.ToString(CultureInfo.InvariantCulture), number);
}

/// <summary>One worksheet of a spreadsheet: a name and rows of cells.</summary>
internal sealed class SheetTable
{
    /// <summary>Sheet name.</summary>
    public required string Name { get; init; }

    /// <summary>Rows (row-major).</summary>
    public required IReadOnlyList<IReadOnlyList<SpreadsheetCell>> Rows { get; init; }
}

/// <summary>Column-letter helpers (A=0, Z=25, AA=26) and cell-reference parsing.</summary>
internal static class SpreadsheetColumn
{
    /// <summary>Parses a column letter label (for example <c>D</c> or <c>AA</c>) into a 0-based index.</summary>
    public static bool TryParseLetters(string? input, out int index)
    {
        index = -1;
        if (string.IsNullOrWhiteSpace(input))
        {
            return false;
        }

        var value = 0;
        var count = 0;
        foreach (var c in input.Trim())
        {
            if (!char.IsAsciiLetter(c) || ++count > 3)
            {
                return false;
            }

            value = value * 26 + (char.ToUpperInvariant(c) - 'A' + 1);
        }

        index = value - 1;
        return index >= 0;
    }

    /// <summary>Parses an A1-style cell reference such as <c>D5</c> into zero-based row/column indices.</summary>
    public static bool TryParseCellReference(string? reference, out int rowIndex, out int columnIndex)
    {
        rowIndex = -1;
        columnIndex = -1;
        if (string.IsNullOrWhiteSpace(reference))
        {
            return false;
        }

        var i = 0;
        var column = 0;
        while (i < reference.Length && char.IsAsciiLetter(reference[i]))
        {
            column = column * 26 + (char.ToUpperInvariant(reference[i]) - 'A' + 1);
            i++;
        }

        if (i == 0 || i >= reference.Length || !int.TryParse(reference[i..], NumberStyles.None, CultureInfo.InvariantCulture, out var row) || row < 1)
        {
            return false;
        }

        columnIndex = column - 1;
        rowIndex = row - 1;
        return true;
    }
}
