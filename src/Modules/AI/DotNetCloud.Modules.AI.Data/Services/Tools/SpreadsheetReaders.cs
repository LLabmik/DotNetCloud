using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml.Linq;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;

namespace DotNetCloud.Modules.AI.Data.Services.Tools;

/// <summary>
/// Size limits for the zipped spreadsheet formats. The upload cap (20 MB) checks the compressed
/// package only: a crafted ODS or XLSX can inflate to gigabytes, so the decompressed size is
/// capped before any XML is parsed into memory.
/// </summary>
internal static class SpreadsheetLimits
{
    /// <summary>Maximum uncompressed bytes read from a spreadsheet package.</summary>
    public const long MaxDecompressedBytes = 64L * 1024 * 1024;

    /// <summary>
    /// Reads one zip entry into memory, refusing to decompress more than
    /// <see cref="MaxDecompressedBytes"/> bytes even when the entry header under-reports its size.
    /// </summary>
    public static byte[] ReadEntryBounded(ZipArchiveEntry entry)
    {
        EnsureWithinLimit(entry.Length);

        using var source = entry.Open();
        using var buffer = new MemoryStream();
        var chunk = new byte[64 * 1024];
        int read;
        while ((read = source.Read(chunk, 0, chunk.Length)) > 0)
        {
            if (buffer.Length + read > MaxDecompressedBytes)
            {
                throw TooLarge();
            }

            buffer.Write(chunk, 0, read);
        }

        return buffer.ToArray();
    }

    /// <summary>Rejects a package whose entries claim to decompress beyond the limit.</summary>
    public static void EnsurePackageWithinLimit(ZipArchive archive)
    {
        long total = 0;
        foreach (var entry in archive.Entries)
        {
            EnsureWithinLimit(entry.Length);
            total += entry.Length;
            if (total > MaxDecompressedBytes)
            {
                throw TooLarge();
            }
        }
    }

    private static void EnsureWithinLimit(long length)
    {
        if (length > MaxDecompressedBytes)
        {
            throw TooLarge();
        }
    }

    private static FormatException TooLarge()
        => new($"The spreadsheet is larger than {MaxDecompressedBytes / (1024 * 1024)} MB when decompressed.");
}

/// <summary>RFC 4180 CSV/TSV reader (delimiter auto-detected from the first line).</summary>
internal static class CsvSheetReader
{
    /// <summary>Maximum cells one table may carry.</summary>
    public const int MaxCells = 200_000;

    /// <summary>Reads delimited text into a single table.</summary>
    public static SheetTable Read(string text, string sheetName = "CSV")
    {
        var delimiter = DetectDelimiter(text);
        var rows = new List<IReadOnlyList<SpreadsheetCell>>();
        var row = new List<SpreadsheetCell>();
        var field = new StringBuilder();
        var inQuotes = false;
        var cellCount = 0;

        void FlushField()
        {
            row.Add(SpreadsheetCell.FromText(field.ToString()));
            field.Clear();
        }

        void FlushRow()
        {
            FlushField();
            if (!(row.Count == 1 && row[0].IsEmpty))
            {
                rows.Add(row);
                cellCount += row.Count;
            }

            row = new List<SpreadsheetCell>();
        }

        for (var i = 0; i < text.Length && cellCount < MaxCells; i++)
        {
            var c = text[i];
            if (inQuotes)
            {
                if (c == '"')
                {
                    if (i + 1 < text.Length && text[i + 1] == '"')
                    {
                        field.Append('"');
                        i++;
                    }
                    else
                    {
                        inQuotes = false;
                    }
                }
                else
                {
                    field.Append(c);
                }

                continue;
            }

            if (c == '"')
            {
                inQuotes = true;
            }
            else if (c == delimiter)
            {
                FlushField();
            }
            else if (c == '\r')
            {
                // handled with the following \n
            }
            else if (c == '\n')
            {
                FlushRow();
            }
            else
            {
                field.Append(c);
            }
        }

        if (field.Length > 0 || row.Count > 0)
        {
            FlushRow();
        }

        return new SheetTable { Name = sheetName, Rows = rows };
    }

    private static char DetectDelimiter(string text)
    {
        var firstLineEnd = text.IndexOf('\n');
        var firstLine = firstLineEnd >= 0 ? text[..firstLineEnd] : text;
        return !firstLine.Contains(',') && firstLine.Contains('\t') ? '\t' : ',';
    }
}

/// <summary>OpenDocument Spreadsheet (ODS) reader: reads <c>content.xml</c> from the zip package.</summary>
internal static class OdsSheetReader
{
    private const int MaxRows = 50_000;
    private const int MaxColumns = 1_024;
    private const int MaxCells = 200_000;

    private static readonly XNamespace Office = "urn:oasis:names:tc:opendocument:xmlns:office:1.0";
    private static readonly XNamespace TableNs = "urn:oasis:names:tc:opendocument:xmlns:table:1.0";
    private static readonly XNamespace TextNs = "urn:oasis:names:tc:opendocument:xmlns:text:1.0";

    /// <summary>Reads all sheets of an ODS package stream.</summary>
    public static IReadOnlyList<SheetTable> Read(Stream stream)
    {
        using var archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
        var entry = archive.GetEntry("content.xml")
            ?? throw new FormatException("The ODS file has no content.xml.");
        var contentBytes = SpreadsheetLimits.ReadEntryBounded(entry);
        using var contentStream = new MemoryStream(contentBytes, writable: false);
        var document = XDocument.Load(contentStream);

        var spreadsheet = document.Root?
            .Element(Office + "body")?
            .Element(Office + "spreadsheet");
        if (spreadsheet is null)
        {
            throw new FormatException("The ODS file has no spreadsheet body.");
        }

        var result = new List<SheetTable>();
        var index = 0;
        var totalCells = 0;

        foreach (var tableElement in spreadsheet.Elements(TableNs + "table"))
        {
            index++;
            var name = (string?)tableElement.Attribute(TableNs + "name") ?? $"Sheet{index}";
            var rows = new List<IReadOnlyList<SpreadsheetCell>>();

            foreach (var rowElement in tableElement.Elements(TableNs + "table-row"))
            {
                if (rows.Count >= MaxRows || totalCells >= MaxCells)
                {
                    break;
                }

                var rowRepeat = ReadRepeat((string?)rowElement.Attribute(TableNs + "number-rows-repeated"));
                var cells = new List<SpreadsheetCell>();

                foreach (var cellElement in rowElement.Elements())
                {
                    if (cellElement.Name != TableNs + "table-cell" && cellElement.Name != TableNs + "covered-table-cell")
                    {
                        continue;
                    }

                    if (cells.Count >= MaxColumns)
                    {
                        break;
                    }

                    var columnRepeat = ReadRepeat((string?)cellElement.Attribute(TableNs + "number-columns-repeated"));
                    var cell = ReadCell(cellElement);

                    // Repeated cells (including the 1024-wide empty padding ODS writes at the end of
                    // a row) define column positions, so they are expanded up to the column cap and
                    // trailing empties are trimmed afterwards.
                    for (var r = 0; r < columnRepeat && cells.Count < MaxColumns; r++)
                    {
                        cells.Add(cell);
                    }
                }

                TrimTrailingEmpty(cells);
                if (cells.Count == 0)
                {
                    // Skip blank rows (including big padded repetitions).
                    continue;
                }

                var repeat = Math.Min(rowRepeat, MaxRows - rows.Count);
                for (var r = 0; r < repeat && totalCells + cells.Count <= MaxCells; r++)
                {
                    rows.Add(cells);
                    totalCells += cells.Count;
                }
            }

            result.Add(new SheetTable { Name = name, Rows = rows });
        }

        return result;
    }

    private static SpreadsheetCell ReadCell(XElement cellElement)
    {
        var valueType = (string?)cellElement.Attribute(Office + "value-type");
        var valueAttribute = (string?)cellElement.Attribute(Office + "value");

        // office:value is authoritative for numeric cells — both currency and float (the register
        // has 4 float cells that a currency-only reader would miss).
        if (valueAttribute is not null
            && decimal.TryParse(valueAttribute, NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
            &&(valueType is "float" or "currency" or "percentage" or null))
        {
            return SpreadsheetCell.FromNumber(number);
        }

        var text = string.Concat(cellElement.Elements(TextNs + "p").Select(p => p.Value));
        return SpreadsheetCell.FromText(text);
    }

    private static int ReadRepeat(string? value) =>
        int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var count) && count > 0 ? count : 1;

    internal static void TrimTrailingEmpty(List<SpreadsheetCell> cells)
    {
        while (cells.Count > 0 && cells[^1].IsEmpty)
        {
            cells.RemoveAt(cells.Count - 1);
        }
    }
}

/// <summary>Office Open XML (XLSX) reader using DocumentFormat.OpenXml.</summary>
internal static class XlsxSheetReader
{
    private const int MaxRows = 50_000;
    private const int MaxColumns = 1_024;
    private const int MaxCells = 200_000;

    /// <summary>Reads all sheets of an XLSX package stream.</summary>
    public static IReadOnlyList<SheetTable> Read(Stream stream)
    {
        // Bound the decompressed size before OpenXml parses any part (shared strings and sheet
        // XML are loaded whole, so a zip bomb would otherwise exhaust memory).
        var start = stream.CanSeek ? stream.Position : 0;
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true))
        {
            SpreadsheetLimits.EnsurePackageWithinLimit(archive);
        }

        if (stream.CanSeek)
        {
            stream.Position = start;
        }

        using var document = SpreadsheetDocument.Open(stream, false);
        var workbookPart = document.WorkbookPart
            ?? throw new FormatException("The XLSX file has no workbook.");

        var shared = workbookPart.SharedStringTablePart?.SharedStringTable?
            .Elements<SharedStringItem>()
            .Select(item => item.InnerText)
            .ToArray() ?? [];

        var result = new List<SheetTable>();
        var index = 0;
        var totalCells = 0;

        var sheets = workbookPart.Workbook?.Sheets?.Elements<Sheet>().ToArray() ?? [];
        foreach (var sheet in sheets)
        {
            if (totalCells >= MaxCells)
            {
                break;
            }

            index++;
            var name = sheet.Name?.Value ?? $"Sheet{index}";
            if (sheet.Id?.Value is not { } relationshipId
                || workbookPart.GetPartById(relationshipId) is not WorksheetPart worksheetPart)
            {
                continue;
            }

            var rows = new List<IReadOnlyList<SpreadsheetCell>>();
            var sheetData = worksheetPart.Worksheet?.GetFirstChild<SheetData>();
            if (sheetData is not null)
            {
                foreach (var row in sheetData.Elements<Row>())
                {
                    if (rows.Count >= MaxRows || totalCells >= MaxCells)
                    {
                        break;
                    }

                    var cells = new List<SpreadsheetCell>();
                    foreach (var cell in row.Elements<Cell>())
                    {
                        var columnIndex = cells.Count;
                        if (!string.IsNullOrEmpty(cell.CellReference?.Value)
                            && SpreadsheetColumn.TryParseCellReference(cell.CellReference.Value, out _, out var parsedColumn))
                        {
                            columnIndex = parsedColumn;
                        }

                        if (columnIndex >= MaxColumns)
                        {
                            break;
                        }

                        while (cells.Count < columnIndex)
                        {
                            cells.Add(default);
                        }

                        cells.Add(ReadCell(cell, shared));
                    }

                    OdsSheetReader.TrimTrailingEmpty(cells);
                    if (cells.Count == 0)
                    {
                        continue;
                    }

                    rows.Add(cells);
                    totalCells += cells.Count;
                }
            }

            result.Add(new SheetTable { Name = name, Rows = rows });
        }

        return result;
    }

    private static SpreadsheetCell ReadCell(Cell cell, string[] sharedStrings)
    {
        var cellType = cell.DataType?.Value;
        if (cellType == CellValues.SharedString)
        {
            return int.TryParse(cell.CellValue?.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var sharedIndex)
                && sharedIndex >= 0 && sharedIndex < sharedStrings.Length
                ? SpreadsheetCell.FromText(sharedStrings[sharedIndex])
                : default;
        }

        if (cellType == CellValues.InlineString)
        {
            return SpreadsheetCell.FromText(cell.InlineString?.InnerText);
        }

        if (cellType == CellValues.String || cellType == CellValues.Boolean)
        {
            return SpreadsheetCell.FromText(cell.CellValue?.Text);
        }

        var raw = cell.CellValue?.Text;
        if (decimal.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
        {
            return SpreadsheetCell.FromNumber(number);
        }

        return SpreadsheetCell.FromText(raw);
    }
}
