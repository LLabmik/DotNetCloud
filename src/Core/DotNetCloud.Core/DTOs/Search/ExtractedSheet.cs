namespace DotNetCloud.Core.DTOs.Search;

/// <summary>
/// A bounded slice of a spreadsheet: the sheet names and, when requested, the rows of one sheet.
/// </summary>
public sealed record ExtractedSheet
{
    /// <summary>All sheet names in the workbook.</summary>
    public IReadOnlyList<string> SheetNames { get; init; } = [];

    /// <summary>The sheet the rows were read from, or <see langword="null"/> when only names were requested.</summary>
    public string? SheetName { get; init; }

    /// <summary>The rows returned for <see cref="SheetName"/>.</summary>
    public IReadOnlyList<ExtractedSheetRow> Rows { get; init; } = [];

    /// <summary>The highest populated row number in <see cref="SheetName"/>.</summary>
    public int TotalRows { get; init; }
}

/// <summary>One row of a spreadsheet with its 1-based row number and cell text.</summary>
/// <param name="RowNumber">The 1-based row number.</param>
/// <param name="Cells">The cell text in column order (empty strings for gaps).</param>
public sealed record ExtractedSheetRow(int RowNumber, IReadOnlyList<string> Cells);
