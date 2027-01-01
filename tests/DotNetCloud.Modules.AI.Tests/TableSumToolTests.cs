using System.IO.Compression;
using System.Text;
using System.Text.Json;
using DotNetCloud.Core.AI;
using DotNetCloud.Core.Authorization;
using DotNetCloud.Core.Capabilities;
using DotNetCloud.Modules.AI.Data.Services.Tools;
using DotNetCloud.Modules.AI.Services;
using DotNetCloud.Modules.Sdk.Api;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace DotNetCloud.Modules.AI.Tests;

/// <summary>
/// Tests for <see cref="TableSumTool"/>: deterministic totals over CSV, ODS and XLSX data,
/// header/letter column lookup, totals-row exclusion, float cells, reconciliation and errors.
/// </summary>
[TestClass]
public class TableSumToolTests
{
    private static readonly AiToolExecutionContext Context = new()
    {
        Caller = new CallerContext(Guid.CreateVersion7(), ["user"], CallerType.User),
        ConversationId = Guid.CreateVersion7()
    };

    private static JsonElement Args(object value) =>
        JsonDocument.Parse(JsonSerializer.Serialize(value)).RootElement.Clone();

    private static Mock<IDncModuleApi> CoreWithFile(string fileId, string name, byte[] content)
    {
        var core = new Mock<IDncModuleApi>();
        core.Setup(api => api.GetNodeInfoAsync(fileId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DncFileNode(fileId, name, "File", "application/octet-stream", content.Length, string.Empty, "2026-12-31T00:00:00Z"));
        core.Setup(api => api.DownloadFileAsync(fileId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new MemoryStream(content, writable: false));
        return core;
    }

    private static TableSumTool CreateTool(Mock<IDncModuleApi> core)
    {
        var auditLogger = new Mock<IAuditLogger>();
        auditLogger
            .Setup(a => a.LogAsync(It.IsAny<AuditEntry>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        return new TableSumTool(core.Object, auditLogger.Object, NullLogger<AiFileToolBase>.Instance);
    }

    private static JsonDocument ResultJson(AiToolResult result)
    {
        Assert.IsFalse(result.IsError, result.Content);
        return JsonDocument.Parse(result.Content);
    }

    // ── CSV ─────────────────────────────────────────────────────────────────

    [TestMethod]
    public async Task TableSum_InlineCsv_ByHeader_SumsOnlyNumericCells()
    {
        var csv = "Date,Description,Debit,Credit\n" +
                  "2023-01-01,Rent,1200.00,\n" +
                  "2023-01-02,Salary,,2500.50\n" +
                  "2023-01-03,Food,100.25,\n";
        var tool = CreateTool(new Mock<IDncModuleApi>());

        using var json = ResultJson(await tool.ExecuteAsync(
            Context, Args(new { source = csv, column = "Debit" }), CancellationToken.None));

        Assert.AreEqual(1300.25m, json.RootElement.GetProperty("value").GetDecimal());
        Assert.AreEqual(2, json.RootElement.GetProperty("cells").GetInt32());
        Assert.AreEqual(0, json.RootElement.GetProperty("skipped").GetInt32());
    }

    [TestMethod]
    public async Task TableSum_Csv_ByColumnLetter_MatchesHeaderColumn()
    {
        var csv = "Date,Debit,Credit\n2023-01-01,10.00,20.00\n2023-01-02,5.50,1.00\n";
        var tool = CreateTool(new Mock<IDncModuleApi>());

        using var byLetter = ResultJson(await tool.ExecuteAsync(
            Context, Args(new { source = csv, column = "B" }), CancellationToken.None));
        using var byHeader = ResultJson(await tool.ExecuteAsync(
            Context, Args(new { source = csv, column = "Debit" }), CancellationToken.None));

        Assert.AreEqual(15.5m, byLetter.RootElement.GetProperty("value").GetDecimal());
        Assert.AreEqual(byHeader.RootElement.GetProperty("value").GetDecimal(), byLetter.RootElement.GetProperty("value").GetDecimal());
    }

    [TestMethod]
    public async Task TableSum_Csv_TotalsRowIsNotDoubleCounted()
    {
        var csv = "Date,Debit\n2023-01-01,10.00\n2023-01-02,20.00\nTotal,30.00\n";
        var tool = CreateTool(new Mock<IDncModuleApi>());

        using var json = ResultJson(await tool.ExecuteAsync(
            Context, Args(new { source = csv, column = "Debit" }), CancellationToken.None));

        Assert.AreEqual(30m, json.RootElement.GetProperty("value").GetDecimal());
        Assert.AreEqual(2, json.RootElement.GetProperty("cells").GetInt32());
    }

    [TestMethod]
    public async Task TableSum_Csv_OpeningBalanceColumn_DoesNotShadowReconciliationColumns()
    {
        // "Opening balance" contains "balance" and "in" (Opening). Only whole-cell matching can
        // pick the real Debit/Credit/Balance columns, or reconciliation reports a false mismatch.
        var csv = "Date,Description,Opening balance,Debit,Credit,Balance\n" +
                  "2023-01-01,Opening,1000.00,,,1000.00\n" +
                  "2023-01-02,Rent,,1000.15,,0.00\n" +
                  "2023-01-03,Salary,,,1500.25,1500.10\n";
        var tool = CreateTool(new Mock<IDncModuleApi>());

        using var json = ResultJson(await tool.ExecuteAsync(
            Context, Args(new { source = csv, column = "Debit" }), CancellationToken.None));

        Assert.AreEqual(1000.15m, json.RootElement.GetProperty("value").GetDecimal());
        Assert.IsTrue(json.RootElement.GetProperty("reconciled").GetBoolean());
    }

    [TestMethod]
    public async Task TableSum_Operations_CountMinMaxWork()
    {
        var csv = "Name,Amount\na,10\nb,30.5\nc,2\n";
        var tool = CreateTool(new Mock<IDncModuleApi>());

        using var count = ResultJson(await tool.ExecuteAsync(Context, Args(new { source = csv, column = "Amount", operation = "count" }), CancellationToken.None));
        using var min = ResultJson(await tool.ExecuteAsync(Context, Args(new { source = csv, column = "Amount", operation = "min" }), CancellationToken.None));
        using var max = ResultJson(await tool.ExecuteAsync(Context, Args(new { source = csv, column = "Amount", operation = "max" }), CancellationToken.None));

        Assert.AreEqual(3m, count.RootElement.GetProperty("value").GetDecimal());
        Assert.AreEqual(2m, min.RootElement.GetProperty("value").GetDecimal());
        Assert.AreEqual(30.5m, max.RootElement.GetProperty("value").GetDecimal());
    }

    [TestMethod]
    public async Task TableSum_UnknownSheet_ReturnsSheetNotFoundError()
    {
        var csv = "Name,Amount\na,10\n";
        var tool = CreateTool(new Mock<IDncModuleApi>());

        var result = await tool.ExecuteAsync(
            Context, Args(new { source = csv, column = "Amount", sheet = "December" }), CancellationToken.None);

        Assert.IsTrue(result.IsError);
        StringAssert.Contains(result.Content, "SHEET_NOT_FOUND");
    }

    [TestMethod]
    public async Task TableSum_MissingColumn_ReturnsNoNumericCellsError()
    {
        var csv = "Name,Amount\na,10\n";
        var tool = CreateTool(new Mock<IDncModuleApi>());

        var result = await tool.ExecuteAsync(
            Context, Args(new { source = csv, column = "Z" }), CancellationToken.None);

        Assert.IsTrue(result.IsError);
        StringAssert.Contains(result.Content, "NO_NUMERIC_CELLS");
    }

    // ── ODS ─────────────────────────────────────────────────────────────────

    private const string OdsHeader = """
        <table:table-row>
          <table:table-cell office:value-type="string"><text:p>Date</text:p></table:table-cell>
          <table:table-cell office:value-type="string"><text:p>Description</text:p></table:table-cell>
          <table:table-cell office:value-type="string"><text:p>Debit</text:p></table:table-cell>
          <table:table-cell office:value-type="string"><text:p>Credit</text:p></table:table-cell>
          <table:table-cell office:value-type="string"><text:p>Balance</text:p></table:table-cell>
        </table:table-row>
        """;

    private static string OdsRow(string description, string? debit, string? credit, string balance, bool debitAsFloat = false)
    {
        var debitCell = debit is null
            ? "<table:table-cell/>"
            : $"<table:table-cell office:value-type=\"{(debitAsFloat ? "float" : "currency")}\" office:value=\"{debit}\"><text:p>{debit}</text:p></table:table-cell>";
        var creditCell = credit is null
            ? "<table:table-cell/>"
            : $"<table:table-cell office:value-type=\"currency\" office:value=\"{credit}\"><text:p>{credit}</text:p></table:table-cell>";

        return $"<table:table-row>" +
               $"<table:table-cell office:value-type=\"string\"><text:p>2023-01-01</text:p></table:table-cell>" +
               $"<table:table-cell office:value-type=\"string\"><text:p>{description}</text:p></table:table-cell>" +
               debitCell + creditCell +
               $"<table:table-cell office:value-type=\"currency\" office:value=\"{balance}\"><text:p>{balance}</text:p></table:table-cell>" +
               $"</table:table-row>";
    }

    private static string OdsDocument(params (string Name, string Rows)[] sheets)
    {
        var body = new StringBuilder();
        foreach (var (name, rows) in sheets)
        {
            body.Append($"<table:table table:name=\"{name}\">");
            body.Append(OdsHeader);
            body.Append(rows);
            body.Append("</table:table>");
        }

        return "<?xml version=\"1.0\" encoding=\"UTF-8\"?>" +
               "<office:document-content " +
               "xmlns:office=\"urn:oasis:names:tc:opendocument:xmlns:office:1.0\" " +
               "xmlns:table=\"urn:oasis:names:tc:opendocument:xmlns:table:1.0\" " +
               "xmlns:text=\"urn:oasis:names:tc:opendocument:xmlns:text:1.0\">" +
               "<office:body><office:spreadsheet>" + body + "</office:spreadsheet></office:body></office:document-content>";
    }

    private static byte[] ZipWithContentXml(string contentXml)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            var entry = zip.CreateEntry("content.xml");
            using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
            writer.Write(contentXml);
        }

        return ms.ToArray();
    }

    [TestMethod]
    public async Task TableSum_OdsRegister_ReturnsExactTotalsWithReconciliation()
    {
        // Two monthly sheets; Debit 1000.10 + 0.05 (float cell) = 1000.15; Credit 1500.25.
        // Opening balance 1000.00 → closing = 1000.00 + 1500.25 - 1000.15 = 1500.10 (reconciled).
        var jan = OdsRow("Opening balance", null, null, "1000.00")
                  + OdsRow("Rent", "1000.10", null, "0.00", debitAsFloat: false)
                  + OdsRow("Salary", null, "1500.25", "1500.15");
        var feb = OdsRow("Fee", "0.05", null, "1500.10", debitAsFloat: true)
                  + "<table:table-row><table:table-cell office:value-type=\"string\"><text:p>Total</text:p></table:table-cell><table:table-cell/><table:table-cell office:value-type=\"currency\" office:value=\"1000.15\"><text:p>1000.15</text:p></table:table-cell><table:table-cell/><table:table-cell/></table:table-row>";

        var ods = ZipWithContentXml(OdsDocument(("Jan", jan), ("Feb", feb)));
        var fileId = Guid.CreateVersion7().ToString();
        var core = CoreWithFile(fileId, "register.ods", ods);
        var tool = CreateTool(core);

        using var debit = ResultJson(await tool.ExecuteAsync(
            Context, Args(new { source = fileId, column = "Debit" }), CancellationToken.None));
        using var credit = ResultJson(await tool.ExecuteAsync(
            Context, Args(new { source = fileId, column = "Credit" }), CancellationToken.None));

        Assert.AreEqual(1000.15m, debit.RootElement.GetProperty("value").GetDecimal());
        Assert.AreEqual(2, debit.RootElement.GetProperty("cells").GetInt32());
        Assert.AreEqual(2, debit.RootElement.GetProperty("sheets").GetInt32());
        Assert.IsTrue(debit.RootElement.GetProperty("reconciled").GetBoolean());

        Assert.AreEqual(1500.25m, credit.RootElement.GetProperty("value").GetDecimal());
        Assert.AreEqual(1, credit.RootElement.GetProperty("cells").GetInt32());
    }

    [TestMethod]
    public async Task TableSum_OdsSingleSheetByColumnLetter_FiltersBySheet()
    {
        var jan = OdsRow("Rent", "100.00", null, "900.00");
        var feb = OdsRow("Rent", "50.00", null, "850.00");
        var ods = ZipWithContentXml(OdsDocument(("Jan", jan), ("Feb", feb)));
        var fileId = Guid.CreateVersion7().ToString();
        var tool = CreateTool(CoreWithFile(fileId, "register.ods", ods));

        // Column C is Debit (A=Date, B=Description, C=Debit).
        using var json = ResultJson(await tool.ExecuteAsync(
            Context, Args(new { source = fileId, sheet = "Feb", column = "C" }), CancellationToken.None));

        Assert.AreEqual(50m, json.RootElement.GetProperty("value").GetDecimal());
        Assert.AreEqual(1, json.RootElement.GetProperty("sheets").GetInt32());
    }

    [TestMethod]
    public async Task TableSum_OdsRepeatedRowsAndColumns_AreExpanded()
    {
        var content = OdsDocument(("Jan",
            // A data row followed by a 1024-column empty padding cell, then a data row repeated twice.
            OdsRow("Rent", "25.00", null, "10.00") +
            "<table:table-row table:number-rows-repeated=\"2\">" +
            "<table:table-cell office:value-type=\"string\"><text:p>2023-01-01</text:p></table:table-cell>" +
            "<table:table-cell office:value-type=\"string\"><text:p>Fee</text:p></table:table-cell>" +
            "<table:table-cell office:value-type=\"currency\" office:value=\"10.00\"><text:p>10.00</text:p></table:table-cell>" +
            "<table:table-cell table:number-columns-repeated=\"1020\"/>" +
            "</table:table-row>"));
        var fileId = Guid.CreateVersion7().ToString();
        var tool = CreateTool(CoreWithFile(fileId, "repeated.ods", ZipWithContentXml(content)));

        using var json = ResultJson(await tool.ExecuteAsync(
            Context, Args(new { source = fileId, column = "C" }), CancellationToken.None));

        // Debit is column C (A=Date, B=Description, C=Debit): 25 + 10 + 10 for the repeated row.
        Assert.AreEqual(45m, json.RootElement.GetProperty("value").GetDecimal());
        Assert.AreEqual(3, json.RootElement.GetProperty("cells").GetInt32());
    }

    // ── XLSX ────────────────────────────────────────────────────────────────

    private static byte[] BuildXlsx(Action<SheetData> populate)
    {
        using var ms = new MemoryStream();
        using (var document = SpreadsheetDocument.Create(ms, SpreadsheetDocumentType.Workbook, autoSave: true))
        {
            var workbookPart = document.AddWorkbookPart();
            workbookPart.Workbook = new Workbook();
            var sheets = workbookPart.Workbook.AppendChild(new Sheets());
            var worksheetPart = workbookPart.AddNewPart<WorksheetPart>();
            var sheetData = new SheetData();
            worksheetPart.Worksheet = new Worksheet(sheetData);

            populate(sheetData);

            sheets.Append(new Sheet
            {
                Id = workbookPart.GetIdOfPart(worksheetPart),
                SheetId = 1,
                Name = "Data",
            });
            workbookPart.Workbook.Save();
        }

        return ms.ToArray();
    }

    private static Cell TextCell(string reference, string text) => new()
    {
        CellReference = reference,
        DataType = CellValues.InlineString,
        InlineString = new InlineString(new DocumentFormat.OpenXml.Spreadsheet.Text(text)),
    };

    private static Cell NumberCell(string reference, string value) => new()
    {
        CellReference = reference,
        CellValue = new CellValue(value),
    };

    [TestMethod]
    public async Task TableSum_XlsxFile_SumsByHeaderAcrossAllSheets()
    {
        var xlsx = BuildXlsx(sheetData =>
        {
            var header = new Row();
            header.Append(TextCell("A1", "Name"), TextCell("B1", "Amount"));
            sheetData.Append(header);

            var row2 = new Row();
            row2.Append(TextCell("A2", "one"), NumberCell("B2", "10.25"));
            sheetData.Append(row2);

            var row3 = new Row();
            row3.Append(TextCell("A3", "two"), NumberCell("B3", "20.75"));
            sheetData.Append(row3);

            var totals = new Row();
            totals.Append(TextCell("A4", "Total"), NumberCell("B4", "31.00"));
            sheetData.Append(totals);
        });

        var fileId = Guid.CreateVersion7().ToString();
        var tool = CreateTool(CoreWithFile(fileId, "amounts.xlsx", xlsx));

        using var json = ResultJson(await tool.ExecuteAsync(
            Context, Args(new { source = fileId, column = "Amount" }), CancellationToken.None));

        Assert.AreEqual(31m, json.RootElement.GetProperty("value").GetDecimal());
        Assert.AreEqual(2, json.RootElement.GetProperty("cells").GetInt32());
    }

    // ── Errors / bounds ─────────────────────────────────────────────────────

    [TestMethod]
    public async Task TableSum_MissingFile_ReturnsNotFound()
    {
        var core = new Mock<IDncModuleApi>();
        core.Setup(api => api.GetNodeInfoAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((DncFileNode?)null);
        var tool = CreateTool(core);

        var result = await tool.ExecuteAsync(
            Context, Args(new { source = Guid.CreateVersion7().ToString(), column = "D" }), CancellationToken.None);

        Assert.IsTrue(result.IsError);
        StringAssert.Contains(result.Content, "NOT_FOUND");
    }

    [TestMethod]
    public async Task TableSum_UnsupportedExtension_IsRefused()
    {
        var fileId = Guid.CreateVersion7().ToString();
        var tool = CreateTool(CoreWithFile(fileId, "manual.pdf", "%PDF-1.7"u8.ToArray()));

        var result = await tool.ExecuteAsync(
            Context, Args(new { source = fileId, column = "D" }), CancellationToken.None);

        Assert.IsTrue(result.IsError);
        StringAssert.Contains(result.Content, "UNSUPPORTED_FILE_TYPE");
    }

    [TestMethod]
    public async Task TableSum_InvalidOperation_ReturnsInvalidArguments()
    {
        var tool = CreateTool(new Mock<IDncModuleApi>());

        var result = await tool.ExecuteAsync(
            Context, Args(new { source = "a,b\n1,2\n", column = "B", operation = "median" }), CancellationToken.None);

        Assert.IsTrue(result.IsError);
        StringAssert.Contains(result.Content, "INVALID_ARGUMENTS");
    }

    [TestMethod]
    public async Task TableSum_ZipBombOdsAndXlsx_AreRefusedBeforeParsing()
    {
        // A tiny zip whose entry inflates past the 64 MB decompressed limit. The compressed size
        // passes the 20 MB file check, so only the decompressed-size cap can stop it.
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            var chunk = Encoding.UTF8.GetBytes(new string(' ', 1024 * 1024));
            foreach (var name in new[] { "content.xml", "xl/worksheets/sheet1.xml" })
            {
                var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
                using var stream = entry.Open();
                for (var i = 0; i < 65; i++)
                {
                    stream.Write(chunk, 0, chunk.Length);
                }
            }
        }

        var bytes = ms.ToArray();
        Assert.IsTrue(bytes.Length < 1024 * 1024, "The bomb fixture should be small when compressed.");

        foreach (var fileName in new[] { "bomb.ods", "bomb.xlsx" })
        {
            var fileId = Guid.CreateVersion7().ToString();
            var tool = CreateTool(CoreWithFile(fileId, fileName, bytes));

            var result = await tool.ExecuteAsync(
                Context, Args(new { source = fileId, column = "Amount" }), CancellationToken.None);

            Assert.IsTrue(result.IsError, fileName);
            StringAssert.Contains(result.Content, "UNREADABLE_TABLE");
        }
    }
}
