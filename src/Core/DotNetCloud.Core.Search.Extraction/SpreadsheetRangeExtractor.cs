using System.Globalization;
using System.IO.Compression;
using System.Xml;
using System.Xml.Linq;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
using DotNetCloud.Core.DTOs.Search;
using NPOI.HSSF.UserModel;
using NPOI.SS.UserModel;

namespace DotNetCloud.Core.Search.Extraction;

/// <summary>
/// Reads a bounded range from a spreadsheet (XLSX/XLSM, XLS, ODS) with its sheet names and row
/// numbers, for the AI file-content tools. Output is bounded by rows and columns.
/// </summary>
public static class SpreadsheetRangeExtractor
{
    /// <summary>Largest number of rows returned in one call.</summary>
    public const int MaxRowsCap = 200;

    /// <summary>Largest number of columns returned per row.</summary>
    public const int MaxColumnsCap = 30;

    private const string XlsxMime = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";
    private const string XlsmMime = "application/vnd.ms-excel.sheet.macroEnabled.12";
    private const string XlsMime = "application/vnd.ms-excel";
    private const string OdsMime = "application/vnd.oasis.opendocument.spreadsheet";

    /// <summary>Returns whether the MIME type is a supported spreadsheet.</summary>
    /// <param name="mimeType">The MIME type.</param>
    /// <returns><see langword="true"/> for XLSX, XLSM, XLS and ODS.</returns>
    public static bool CanExtract(string? mimeType) =>
        mimeType is not null
        && (string.Equals(mimeType, XlsxMime, StringComparison.OrdinalIgnoreCase)
            || string.Equals(mimeType, XlsmMime, StringComparison.OrdinalIgnoreCase)
            || string.Equals(mimeType, XlsMime, StringComparison.OrdinalIgnoreCase)
            || string.Equals(mimeType, OdsMime, StringComparison.OrdinalIgnoreCase));

    /// <summary>Extracts a bounded range from the spreadsheet.</summary>
    /// <param name="stream">The spreadsheet content (seekable).</param>
    /// <param name="mimeType">The spreadsheet MIME type.</param>
    /// <param name="sheetName">Sheet to read; <see langword="null"/> reads the first sheet.</param>
    /// <param name="fromRow">1-based first row to return.</param>
    /// <param name="maxRows">Maximum rows to return; 0 lists sheet names only.</param>
    /// <param name="maxColumns">Maximum columns per row.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The extracted slice, or <see langword="null"/> when the format is unsupported.</returns>
    public static ExtractedSheet? Extract(
        Stream stream,
        string mimeType,
        string? sheetName,
        int fromRow,
        int maxRows,
        int maxColumns,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);

        var firstRow = Math.Max(1, fromRow);
        var rowLimit = Math.Clamp(maxRows, 0, MaxRowsCap);
        var columnLimit = Math.Clamp(maxColumns, 1, MaxColumnsCap);

        if (string.Equals(mimeType, XlsxMime, StringComparison.OrdinalIgnoreCase)
            || string.Equals(mimeType, XlsmMime, StringComparison.OrdinalIgnoreCase))
        {
            return ExtractXlsx(stream, sheetName, firstRow, rowLimit, columnLimit, cancellationToken);
        }

        if (string.Equals(mimeType, XlsMime, StringComparison.OrdinalIgnoreCase))
        {
            return ExtractXls(stream, sheetName, firstRow, rowLimit, columnLimit, cancellationToken);
        }

        if (string.Equals(mimeType, OdsMime, StringComparison.OrdinalIgnoreCase))
        {
            return ExtractOds(stream, sheetName, firstRow, rowLimit, columnLimit, cancellationToken);
        }

        return null;
    }

    private static ExtractedSheet? ExtractXlsx(
        Stream stream,
        string? sheetName,
        int fromRow,
        int maxRows,
        int maxColumns,
        CancellationToken cancellationToken)
    {
        using var document = SpreadsheetDocument.Open(stream, false);
        var workbookPart = document.WorkbookPart;
        var sheets = workbookPart?.Workbook?.Sheets?.Elements<Sheet>().ToList();
        if (workbookPart is null || sheets is null || sheets.Count == 0)
        {
            return null;
        }

        var names = sheets.Select(sheet => sheet.Name?.Value ?? string.Empty).ToList();
        if (maxRows == 0)
        {
            return new ExtractedSheet { SheetNames = names };
        }

        var target = string.IsNullOrWhiteSpace(sheetName)
            ? sheets[0]
            : sheets.FirstOrDefault(sheet =>
                string.Equals(sheet.Name?.Value, sheetName, StringComparison.OrdinalIgnoreCase));
        if (target?.Id?.Value is not { } relationshipId
            || workbookPart.GetPartById(relationshipId) is not WorksheetPart worksheetPart)
        {
            return new ExtractedSheet { SheetNames = names };
        }

        var sharedStrings = workbookPart.SharedStringTablePart?.SharedStringTable;
        var sheetData = worksheetPart.Worksheet?.GetFirstChild<SheetData>();
        if (sheetData is null)
        {
            return new ExtractedSheet
            {
                SheetNames = names,
                SheetName = target.Name?.Value,
                Rows = [],
                TotalRows = 0
            };
        }

        var rows = new List<ExtractedSheetRow>(Math.Min(maxRows, 64));
        var totalRows = 0;
        var sequentialRow = 0;

        foreach (var row in sheetData.Elements<Row>())
        {
            cancellationToken.ThrowIfCancellationRequested();
            sequentialRow++;
            var rowNumber = (int?)row.RowIndex?.Value ?? sequentialRow;
            totalRows = Math.Max(totalRows, rowNumber);

            if (rowNumber < fromRow || rows.Count >= maxRows)
            {
                continue;
            }

            var cells = ReadXlsxRow(row, sharedStrings, maxColumns);
            if (cells.Count > 0)
            {
                rows.Add(new ExtractedSheetRow(rowNumber, cells));
            }
        }

        return new ExtractedSheet
        {
            SheetNames = names,
            SheetName = target.Name?.Value,
            Rows = rows,
            TotalRows = totalRows
        };
    }

    private static IReadOnlyList<string> ReadXlsxRow(
        Row row,
        SharedStringTable? sharedStrings,
        int maxColumns)
    {
        var values = new Dictionary<int, string>();
        var highestColumn = -1;
        var sequentialColumn = -1;

        foreach (var cell in row.Elements<Cell>())
        {
            var columnIndex = cell.CellReference?.Value is { } reference
                ? ColumnIndexFromReference(reference)
                : sequentialColumn + 1;
            sequentialColumn = columnIndex;

            if (columnIndex < 0 || columnIndex >= maxColumns)
            {
                continue;
            }

            var value = GetXlsxCellValue(cell, sharedStrings);
            if (string.IsNullOrWhiteSpace(value))
            {
                continue;
            }

            values[columnIndex] = value;
            highestColumn = Math.Max(highestColumn, columnIndex);
        }

        if (highestColumn < 0)
        {
            return [];
        }

        var cells = new string[highestColumn + 1];
        for (var i = 0; i < cells.Length; i++)
        {
            cells[i] = values.TryGetValue(i, out var value) ? value : string.Empty;
        }

        return cells;
    }

    private static string GetXlsxCellValue(Cell cell, SharedStringTable? sharedStrings)
    {
        var raw = cell.InnerText;
        if (cell.DataType?.Value == CellValues.SharedString
            && int.TryParse(raw, out var index)
            && sharedStrings is not null)
        {
            return sharedStrings.ElementAtOrDefault(index)?.InnerText ?? string.Empty;
        }

        return raw;
    }

    private static int ColumnIndexFromReference(string reference)
    {
        var index = 0;
        var letters = 0;
        foreach (var character in reference)
        {
            if (character is >= 'A' and <= 'Z')
            {
                index = index * 26 + (character - 'A' + 1);
                letters++;
            }
            else if (character is >= 'a' and <= 'z')
            {
                index = index * 26 + (character - 'a' + 1);
                letters++;
            }
            else
            {
                break;
            }
        }

        return letters == 0 ? -1 : index - 1;
    }

    private static ExtractedSheet ExtractXls(
        Stream stream,
        string? sheetName,
        int fromRow,
        int maxRows,
        int maxColumns,
        CancellationToken cancellationToken)
    {
        var workbook = new HSSFWorkbook(stream);
        var names = Enumerable.Range(0, workbook.NumberOfSheets)
            .Select(workbook.GetSheetName)
            .ToList();

        if (maxRows == 0)
        {
            return new ExtractedSheet { SheetNames = names };
        }

        ISheet? target = string.IsNullOrWhiteSpace(sheetName)
            ? workbook.GetSheetAt(0)
            : workbook.GetSheet(sheetName);
        if (target is null)
        {
            return new ExtractedSheet { SheetNames = names };
        }

        var rows = new List<ExtractedSheetRow>(Math.Min(maxRows, 64));
        var totalRows = 0;
        if (target.PhysicalNumberOfRows > 0)
        {
            totalRows = target.LastRowNum + 1;
        }

        for (var rowIndex = target.FirstRowNum; rowIndex <= target.LastRowNum; rowIndex++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var rowNumber = rowIndex + 1;
            if (rowNumber < fromRow)
            {
                continue;
            }

            if (rows.Count >= maxRows)
            {
                break;
            }

            var row = target.GetRow(rowIndex);
            if (row is null)
            {
                continue;
            }

            var cells = ReadNpoiRow(row, maxColumns);
            if (cells.Count > 0)
            {
                rows.Add(new ExtractedSheetRow(rowNumber, cells));
            }
        }

        return new ExtractedSheet
        {
            SheetNames = names,
            SheetName = target.SheetName,
            Rows = rows,
            TotalRows = totalRows
        };
    }

    private static IReadOnlyList<string> ReadNpoiRow(IRow row, int maxColumns)
    {
        var limit = (int)Math.Min(row.LastCellNum, maxColumns);
        var cells = new List<string>(Math.Max(0, limit));
        var highest = -1;

        for (var column = 0; column < limit; column++)
        {
            var cell = row.GetCell(column);
            var text = cell is null ? string.Empty : GetNpoiCellText(cell);
            cells.Add(text);
            if (!string.IsNullOrWhiteSpace(text))
            {
                highest = column;
            }
        }

        if (highest < 0)
        {
            return [];
        }

        return cells.Take(highest + 1).ToList();
    }

    private static string GetNpoiCellText(ICell cell) => cell.CellType switch
    {
        NPOI.SS.UserModel.CellType.String => cell.StringCellValue,
        NPOI.SS.UserModel.CellType.Numeric => cell.NumericCellValue.ToString(CultureInfo.InvariantCulture),
        NPOI.SS.UserModel.CellType.Boolean => cell.BooleanCellValue.ToString(),
        NPOI.SS.UserModel.CellType.Formula => cell.CellFormula,
        _ => string.Empty
    };

    private static ExtractedSheet? ExtractOds(
        Stream stream,
        string? sheetName,
        int fromRow,
        int maxRows,
        int maxColumns,
        CancellationToken cancellationToken)
    {
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
        var contentEntry = archive.GetEntry("content.xml");
        if (contentEntry is null)
        {
            return null;
        }

        using var contentStream = contentEntry.Open();
        using var reader = XmlReader.Create(contentStream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit });
        var document = XDocument.Load(reader);

        XNamespace tableNs = "urn:oasis:names:tc:opendocument:xmlns:table:1.0";
        XNamespace textNs = "urn:oasis:names:tc:opendocument:xmlns:text:1.0";
        XNamespace officeNs = "urn:oasis:names:tc:opendocument:xmlns:office:1.0";

        var tables = document.Descendants(tableNs + "table").ToList();
        var names = tables.Select(t => t.Attribute(tableNs + "name")?.Value ?? string.Empty).ToList();

        if (maxRows == 0)
        {
            return new ExtractedSheet { SheetNames = names };
        }

        var target = string.IsNullOrWhiteSpace(sheetName)
            ? tables.FirstOrDefault()
            : tables.FirstOrDefault(t =>
                string.Equals(t.Attribute(tableNs + "name")?.Value, sheetName, StringComparison.OrdinalIgnoreCase));
        if (target is null)
        {
            return new ExtractedSheet { SheetNames = names };
        }

        var rows = new List<ExtractedSheetRow>(Math.Min(maxRows, 64));
        var rowNumber = 0;
        foreach (var rowElement in target.Elements(tableNs + "table-row"))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var repeat = ParseRepeat(rowElement.Attribute(tableNs + "number-rows-repeated")?.Value);
            var cells = ReadOdsRow(rowElement, tableNs, textNs, officeNs, maxColumns);
            for (var repeatIndex = 0; repeatIndex < repeat; repeatIndex++)
            {
                rowNumber++;
                if (rowNumber < fromRow)
                {
                    continue;
                }

                if (rows.Count >= maxRows)
                {
                    break;
                }

                if (cells.Count > 0)
                {
                    rows.Add(new ExtractedSheetRow(rowNumber, cells));
                }
            }

            if (rows.Count >= maxRows)
            {
                break;
            }
        }

        return new ExtractedSheet
        {
            SheetNames = names,
            SheetName = target.Attribute(tableNs + "name")?.Value,
            Rows = rows,
            TotalRows = rowNumber
        };
    }

    private static IReadOnlyList<string> ReadOdsRow(
        XElement rowElement,
        XNamespace tableNs,
        XNamespace textNs,
        XNamespace officeNs,
        int maxColumns)
    {
        var cells = new List<string>();
        var highest = -1;

        foreach (var cell in rowElement.Elements())
        {
            if (cell.Name != tableNs + "table-cell" && cell.Name != tableNs + "covered-table-cell")
            {
                continue;
            }

            var repeat = ParseRepeat(cell.Attribute(tableNs + "number-columns-repeated")?.Value);
            var text = string.Join(
                " ",
                cell.Descendants(textNs + "p").Select(p => p.Value).Where(v => !string.IsNullOrWhiteSpace(v)));

            if (string.IsNullOrWhiteSpace(text))
            {
                text = cell.Attribute(officeNs + "value")?.Value ?? cell.Attribute(officeNs + "string-value")?.Value ?? string.Empty;
            }

            for (var repeatIndex = 0; repeatIndex < repeat && cells.Count < maxColumns; repeatIndex++)
            {
                cells.Add(text);
                if (!string.IsNullOrWhiteSpace(text))
                {
                    highest = cells.Count - 1;
                }
            }

            if (cells.Count >= maxColumns)
            {
                break;
            }
        }

        if (highest < 0)
        {
            return [];
        }

        return cells.Take(highest + 1).ToList();
    }

    private static int ParseRepeat(string? value)
    {
        if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
        {
            return Math.Clamp(parsed, 1, MaxRowsCap);
        }

        return 1;
    }
}
