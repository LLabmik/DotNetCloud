using System.Globalization;
using System.Text.Json;
using DotNetCloud.Core.AI;
using DotNetCloud.Core.Capabilities;
using DotNetCloud.Modules.AI.Services;
using DotNetCloud.Modules.Sdk.Api;
using Microsoft.Extensions.Logging;

namespace DotNetCloud.Modules.AI.Data.Services.Tools;

/// <summary>
/// <c>table_sum(source, sheet, column, operation)</c>: deterministic aggregation over a CSV/TSV,
/// ODS or XLSX table. The model cannot total a real spreadsheet (measured: 0/12 sheets correct),
/// so every total comes from this code path and the model only reports the returned number.
/// </summary>
internal sealed class TableSumTool : AiFileToolBase
{
    /// <summary>Tool name.</summary>
    public const string ToolName = "table_sum";

    /// <summary>Largest table file accepted, in bytes.</summary>
    public const long MaxFileBytes = 20L * 1024 * 1024;

    private static readonly string[] AllowedExtensions = [".csv", ".tsv", ".ods", ".xlsx"];

    /// <summary>Initializes a new instance of <see cref="TableSumTool"/>.</summary>
    public TableSumTool(IDncModuleApi moduleApi, IAuditLogger auditLogger, ILogger<AiFileToolBase> logger)
        : base(moduleApi, auditLogger, logger)
    {
    }

    /// <inheritdoc />
    public override LlmToolDefinition Definition { get; } = new()
    {
        Name = ToolName,
        Description =
            "Computes an exact total, count, minimum or maximum over a spreadsheet or CSV file "
            + "(or inline CSV). ALWAYS use this for any total, subtotal or count over tabular data — "
            + "never add up rows yourself. Give the file's id (from files.list/files.search) as "
            + "'source', the column letter (e.g. D) or header name (e.g. Debit), and optionally a sheet name.",
        ParametersJson = """
            {
              "type": "object",
              "properties": {
                "source": {
                  "type": "string",
                  "description": "The fileId (GUID) of a CSV/TSV, ODS or XLSX file from files.list/files.search, or inline CSV text."
                },
                "sheet": {
                  "type": "string",
                  "description": "Sheet name for ODS/XLSX. Omit to aggregate across all sheets."
                },
                "column": {
                  "type": "string",
                  "description": "Column letter (e.g. D) or header name (e.g. Debit)."
                },
                "operation": {
                  "type": "string",
                  "enum": ["sum", "count", "min", "max"],
                  "description": "Aggregation to apply. Defaults to sum."
                }
              },
              "required": ["source", "column"]
            }
            """
    };

    /// <inheritdoc />
    protected override string FailureMessage => AiFileToolDefaults.FileNotAccessibleMessage;

    /// <inheritdoc />
    protected override async Task<AiToolResult> ExecuteCoreAsync(
        AiToolExecutionContext context,
        JsonElement arguments,
        CancellationToken cancellationToken)
    {
        var source = GetStringOption(arguments, "source", out var invalidSource);
        if (invalidSource || string.IsNullOrWhiteSpace(source))
        {
            return Failure("INVALID_ARGUMENTS", "The 'source' argument is required (a fileId or inline CSV).");
        }

        var column = GetStringOption(arguments, "column", out var invalidColumn);
        if (invalidColumn || string.IsNullOrWhiteSpace(column))
        {
            return Failure("INVALID_ARGUMENTS", "The 'column' argument is required (a column letter or header name).");
        }

        var operation = GetStringOption(arguments, "operation", out var invalidOperation);
        if (invalidOperation)
        {
            return Failure("INVALID_ARGUMENTS", "operation must be one of: sum, count, min, max.");
        }

        operation = string.IsNullOrWhiteSpace(operation) ? "sum" : operation.Trim().ToLowerInvariant();
        if (operation is not ("sum" or "count" or "min" or "max"))
        {
            return Failure("INVALID_ARGUMENTS", "operation must be one of: sum, count, min, max.");
        }

        var sheetName = GetStringOption(arguments, "sheet", out var invalidSheet);
        if (invalidSheet)
        {
            return Failure("INVALID_ARGUMENTS", "The 'sheet' argument must be a string.");
        }

        sheetName = string.IsNullOrWhiteSpace(sheetName) ? null : sheetName.Trim();

        IReadOnlyList<SheetTable> tables;
        try
        {
            var loaded = await LoadTablesAsync(context, source.Trim(), cancellationToken);
            if (loaded.Error is not null)
            {
                return loaded.Error;
            }

            tables = loaded.Tables!;
        }
        catch (FormatException ex)
        {
            return Failure("UNREADABLE_TABLE", ex.Message);
        }

        var selected = sheetName is null
            ? tables.ToList()
            : tables.Where(t => string.Equals(t.Name, sheetName, StringComparison.OrdinalIgnoreCase)).ToList();
        if (selected.Count == 0)
        {
            var names = string.Join(", ", tables.Select(t => t.Name));
            return Failure(
                "SHEET_NOT_FOUND",
                $"No sheet named '{sheetName}'. Available sheets: {names}.");
        }

        var warnings = new List<string>();
        decimal total = 0m;
        decimal? min = null;
        decimal? max = null;
        var cells = 0;
        var skipped = 0;
        var sheetsUsed = 0;

        foreach (var table in selected)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (table.Rows.Count == 0)
            {
                continue;
            }

            var headerRow = FindHeaderRow(table);
            var columnIndex = ResolveColumn(table, headerRow, column.Trim());
            if (columnIndex < 0)
            {
                warnings.Add($"Sheet '{table.Name}': column '{column}' was not found.");
                continue;
            }

            sheetsUsed++;
            for (var r = (headerRow >= 0 ? headerRow + 1 : 0); r < table.Rows.Count; r++)
            {
                var row = table.Rows[r];
                if (IsTotalsRow(row))
                {
                    continue;
                }

                if (columnIndex >= row.Count)
                {
                    continue; // blank cell
                }

                var cell = row[columnIndex];
                if (cell.IsEmpty)
                {
                    continue;
                }

                if (!cell.IsNumeric)
                {
                    skipped++;
                    continue;
                }

                var value = cell.Number!.Value;
                total += value;
                cells++;
                min = min is null ? value : Math.Min(min.Value, value);
                max = max is null ? value : Math.Max(max.Value, value);
            }
        }

        if (cells == 0 && operation != "count")
        {
            return Failure(
                "NO_NUMERIC_CELLS",
                $"No numeric values were found in column '{column}'.");
        }

        var result = new Dictionary<string, object?>
        {
            ["value"] = Normalize(operation switch
            {
                "count" => cells,
                "min" => min ?? 0m,
                "max" => max ?? 0m,
                _ => total,
            }),
            ["cells"] = cells,
            ["skipped"] = skipped,
            ["sheets"] = sheetsUsed,
            ["warnings"] = warnings,
        };

        if (operation == "sum")
        {
            var reconciled = TryReconcileRunningBalance(selected);
            if (reconciled.HasValue)
            {
                result["reconciled"] = reconciled.Value;
            }
        }

        return new AiToolResult { Content = JsonSerializer.Serialize(result) };
    }

    private async Task<(IReadOnlyList<SheetTable>? Tables, AiToolResult? Error)> LoadTablesAsync(
        AiToolExecutionContext context,
        string source,
        CancellationToken ct)
    {
        if (!Guid.TryParse(source, out var fileId) || fileId == Guid.Empty)
        {
            // Inline CSV block.
            if (source.Contains('\n') || source.Contains(',') || source.Contains('\t'))
            {
                return ([CsvSheetReader.Read(source)], null);
            }

            return (null, Failure(
                "INVALID_ARGUMENTS",
                "source must be a fileId (GUID) of a CSV/TSV, ODS or XLSX file, or inline CSV text."));
        }

        var node = await InvokeCoreAsync(
            () => ModuleApi.GetNodeInfoAsync(fileId.ToString("D"), ct),
            ct);
        if (node is null)
        {
            return (null, Failure("NOT_FOUND", FailureMessage));
        }

        if (!string.Equals(node.NodeType, "File", StringComparison.OrdinalIgnoreCase))
        {
            return (null, Failure("NOT_A_FILE", "The id is a folder, not a file."));
        }

        if (node.Size > MaxFileBytes)
        {
            return (null, Failure(
                "FILE_TOO_LARGE",
                $"The table is larger than {MaxFileBytes / (1024 * 1024)} MB."));
        }

        var extension = Path.GetExtension(node.Name).ToLowerInvariant();
        if (!AllowedExtensions.Contains(extension))
        {
            return (null, Failure(
                "UNSUPPORTED_FILE_TYPE",
                "table_sum reads CSV/TSV, ODS and XLSX files only."));
        }

        await using var stream = await InvokeCoreAsync(
            () => ModuleApi.DownloadFileAsync(fileId.ToString("D"), ct),
            ct);
        if (stream is null)
        {
            return (null, Failure("NOT_FOUND", FailureMessage));
        }

        using var buffer = new MemoryStream();
        var chunk = new byte[64 * 1024];
        int read;
        while ((read = await stream.ReadAsync(chunk, ct)) > 0)
        {
            if (buffer.Length + read > MaxFileBytes)
            {
                return (null, Failure(
                    "FILE_TOO_LARGE",
                    $"The table is larger than {MaxFileBytes / (1024 * 1024)} MB."));
            }

            buffer.Write(chunk, 0, read);
        }

        buffer.Position = 0;
        IReadOnlyList<SheetTable> tables = extension switch
        {
            ".csv" or ".tsv" => [CsvSheetReader.Read(AiFileText.Decode(buffer.ToArray()), node.Name)],
            ".ods" => OdsSheetReader.Read(buffer),
            ".xlsx" => XlsxSheetReader.Read(buffer),
            _ => [],
        };

        await AuditAsync(
            context,
            fileId,
            "FileNode",
            $"ai-tool:table_sum:conversation={context.ConversationId:D}:file={fileId:D}:bytes={buffer.Length}",
            ct);

        return (tables, null);
    }

    private static int FindHeaderRow(SheetTable table)
    {
        var limit = Math.Min(table.Rows.Count, 3);
        for (var r = 0; r < limit; r++)
        {
            if (table.Rows[r].Any(cell => !cell.IsEmpty && !cell.IsNumeric))
            {
                return r;
            }
        }

        return -1;
    }

    private static int ResolveColumn(SheetTable table, int headerRow, string column)
    {
        if (headerRow >= 0)
        {
            var header = table.Rows[headerRow];
            for (var i = 0; i < header.Count; i++)
            {
                if (string.Equals(header[i].DisplayText?.Trim(), column, StringComparison.OrdinalIgnoreCase))
                {
                    return i;
                }
            }
        }

        if (SpreadsheetColumn.TryParseLetters(column, out var letterIndex))
        {
            var width = table.Rows.Count == 0 ? 0 : table.Rows.Max(row => row.Count);
            if (letterIndex < Math.Max(width, 1))
            {
                return letterIndex;
            }
        }

        return -1;
    }

    private static bool IsTotalsRow(IReadOnlyList<SpreadsheetCell> row)
    {
        foreach (var cell in row)
        {
            var text = cell.Text?.Trim();
            if (string.IsNullOrEmpty(text))
            {
                continue;
            }

            if (text.Equals("total", StringComparison.OrdinalIgnoreCase)
                || text.Equals("totals", StringComparison.OrdinalIgnoreCase)
                || text.Equals("subtotal", StringComparison.OrdinalIgnoreCase)
                || text.Equals("subtotals", StringComparison.OrdinalIgnoreCase)
                || text.StartsWith("total ", StringComparison.OrdinalIgnoreCase)
                || text.StartsWith("subtotal ", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Cheap correctness check when the sheets carry a running-balance column: closing − opening
    /// must equal credits − debits. Returns <see langword="null"/> when the layout has no
    /// balance/debit/credit header trio.
    /// </summary>
    private static bool? TryReconcileRunningBalance(IReadOnlyList<SheetTable> tables)
    {
        decimal debitSum = 0m;
        decimal creditSum = 0m;
        var balanceValues = new List<decimal>();
        var sawReconcilableSheet = false;

        foreach (var table in tables)
        {
            if (table.Rows.Count == 0)
            {
                continue;
            }

            var headerRow = FindHeaderRow(table);
            if (headerRow < 0)
            {
                return null;
            }

            var header = table.Rows[headerRow];
            var balanceColumn = IndexOfHeader(header, "balance");
            var debitColumn = IndexOfHeader(header, "debit", "money out", "out");
            var creditColumn = IndexOfHeader(header, "credit", "money in", "in");
            if (balanceColumn < 0 || debitColumn < 0 || creditColumn < 0)
            {
                return null;
            }

            sawReconcilableSheet = true;
            for (var r = headerRow + 1; r < table.Rows.Count; r++)
            {
                var row = table.Rows[r];
                if (IsTotalsRow(row))
                {
                    continue;
                }

                if (balanceColumn < row.Count && row[balanceColumn].IsNumeric)
                {
                    balanceValues.Add(row[balanceColumn].Number!.Value);
                }

                if (debitColumn < row.Count && row[debitColumn].IsNumeric)
                {
                    debitSum += row[debitColumn].Number!.Value;
                }

                if (creditColumn < row.Count && row[creditColumn].IsNumeric)
                {
                    creditSum += row[creditColumn].Number!.Value;
                }
            }
        }

        if (!sawReconcilableSheet || balanceValues.Count < 2)
        {
            return null;
        }

        var opening = balanceValues[0];
        var closing = balanceValues[^1];
        return Math.Abs((closing - opening) - (creditSum - debitSum)) <= 0.01m;
    }

    /// <summary>
    /// Finds a header cell by name. A whole-cell match always wins over a substring match, so a
    /// column called "Opening balance" cannot shadow the "Balance" column; short aliases such as
    /// "in"/"out" only match a whole cell.
    /// </summary>
    private static int IndexOfHeader(IReadOnlyList<SpreadsheetCell> header, params string[] names)
    {
        for (var i = 0; i < header.Count; i++)
        {
            var text = header[i].DisplayText?.Trim();
            if (string.IsNullOrEmpty(text))
            {
                continue;
            }

            foreach (var name in names)
            {
                if (text.Equals(name, StringComparison.OrdinalIgnoreCase))
                {
                    return i;
                }
            }
        }

        for (var i = 0; i < header.Count; i++)
        {
            var text = header[i].DisplayText?.Trim();
            if (string.IsNullOrEmpty(text))
            {
                continue;
            }

            foreach (var name in names)
            {
                if (name.Length >= 5 && text.Contains(name, StringComparison.OrdinalIgnoreCase))
                {
                    return i;
                }
            }
        }

        return -1;
    }

    private static decimal Normalize(decimal value) =>
        decimal.Parse(value.ToString("G29", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);

    /// <summary>Creates an error result whose content is a JSON error object.</summary>
    private static AiToolResult Failure(string code, string message) => new()
    {
        IsError = true,
        Content = JsonSerializer.Serialize(new { error = new { code, message } })
    };
}
