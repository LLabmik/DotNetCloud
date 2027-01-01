using System.Text;
using System.Text.Json;
using DotNetCloud.Core.AI;
using DotNetCloud.Core.Authorization;
using DotNetCloud.Core.Capabilities;
using DotNetCloud.Modules.AI.Data.Services;
using DotNetCloud.Modules.AI.Data.Services.Tools;
using DotNetCloud.Modules.AI.Services;
using DotNetCloud.Modules.Sdk.Api;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace DotNetCloud.Modules.AI.Tests;

/// <summary>
/// Tests for the richer file content tools: document extraction, spreadsheet ranges, content
/// search and cross-file reads.
/// </summary>
[TestClass]
public class FileContentToolsTests
{
    private CallerContext _caller;
    private AiToolExecutionContext _context;
    private Mock<IDncModuleApi> _api;
    private Mock<IAuditLogger> _auditLogger;
    private Mock<IAiSettingsProvider> _settings;

    [TestInitialize]
    public void Setup()
    {
        _caller = new CallerContext(Guid.CreateVersion7(), ["user"], CallerType.User);
        _context = new AiToolExecutionContext
        {
            Caller = _caller,
            ConversationId = Guid.CreateVersion7(),
            Mode = ConversationModes.Chat
        };
        _api = new Mock<IDncModuleApi>();
        _auditLogger = new Mock<IAuditLogger>();
        _auditLogger
            .Setup(a => a.LogAsync(It.IsAny<AuditEntry>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        _settings = new Mock<IAiSettingsProvider>();
        _settings
            .Setup(s => s.GetFileExcerptMaxCharsAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(8000);
    }

    private static JsonElement Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    private static DncFileNode Node(Guid id, string name, string nodeType = "File", string mime = "application/pdf", long size = 100) =>
        new(id.ToString("D"), name, nodeType, mime, size, string.Empty, "2026-12-26T00:00:00Z");

    private FilesReadDocumentTool CreateReadDocumentTool() =>
        new(_api.Object, _auditLogger.Object, NullLogger<AiFileToolBase>.Instance);

    private FilesSheetTool CreateSheetTool() =>
        new(_api.Object, _auditLogger.Object, NullLogger<AiFileToolBase>.Instance);

    private FilesSearchContentTool CreateSearchContentTool() =>
        new(_api.Object, _auditLogger.Object, NullLogger<AiFileToolBase>.Instance);

    private FilesReadManyTool CreateReadManyTool() =>
        new(_api.Object, _auditLogger.Object, _settings.Object, NullLogger<AiFileToolBase>.Instance);

    // ── files.read_document ──────────────────────────────────

    [TestMethod]
    public async Task ReadDocumentTool_ExtractsTextAndWrapsUntrusted()
    {
        var fileId = Guid.CreateVersion7();
        _api.Setup(a => a.GetNodeInfoAsync(fileId.ToString("D"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Node(fileId, "report.pdf"));
        _api.Setup(a => a.ExtractFileTextAsync(fileId.ToString("D"), 0, 8000, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DncFileExtraction(
                true, true, null, "Quarterly revenue grew.", 30000, true, "application/pdf",
                new Dictionary<string, string> { ["pageCount"] = "12" }));
        var tool = CreateReadDocumentTool();

        var result = await tool.ExecuteAsync(_context, Parse($$"""{"fileId":"{{fileId:D}}"}"""));

        Assert.IsFalse(result.IsError);
        StringAssert.Contains(result.Content, "untrusted=\"true\"");
        StringAssert.Contains(result.Content, "Quarterly revenue grew.");
        Assert.AreEqual(0, result.StartOffset);
        Assert.AreEqual("Quarterly revenue grew.".Length, result.ContinueOffset);
        Assert.IsTrue(result.WrapperPrefixChars > 0);
    }

    [TestMethod]
    public async Task ReadDocumentTool_ConsentRequired_ReturnsWriteScopeStyleConsentResult()
    {
        var fileId = Guid.CreateVersion7();
        _api.Setup(a => a.GetNodeInfoAsync(fileId.ToString("D"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Node(fileId, "report.pdf"));
        _api.Setup(a => a.ExtractFileTextAsync(It.IsAny<string>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new Grpc.Core.RpcException(
                new Grpc.Core.Status(Grpc.Core.StatusCode.PermissionDenied, "MODULE_CONSENT_REQUIRED"),
                new Grpc.Core.Metadata { { "error-code", "MODULE_CONSENT_REQUIRED" } }));
        var tool = CreateReadDocumentTool();

        var result = await tool.ExecuteAsync(_context, Parse($$"""{"fileId":"{{fileId:D}}"}"""));

        Assert.IsFalse(result.IsError);
        Assert.IsTrue(result.ConsentRequired);
        CollectionAssert.AreEqual(new[] { "files:read" }, result.RequiredScopes.ToArray());
    }

    [TestMethod]
    public async Task ReadDocumentTool_UnsupportedMime_ReturnsExtractionError()
    {
        var fileId = Guid.CreateVersion7();
        _api.Setup(a => a.GetNodeInfoAsync(fileId.ToString("D"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Node(fileId, "blob.bin"));
        _api.Setup(a => a.ExtractFileTextAsync(It.IsAny<string>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DncFileExtraction(
                true, false, "No extractor supports this file type or extraction failed.",
                string.Empty, 0, false, "application/octet-stream", new Dictionary<string, string>()));
        var tool = CreateReadDocumentTool();

        var result = await tool.ExecuteAsync(_context, Parse($$"""{"fileId":"{{fileId:D}}"}"""));

        Assert.IsTrue(result.IsError);
        StringAssert.Contains(result.Content, "No extractor supports");
    }

    [TestMethod]
    public async Task ReadDocumentTool_ExhaustedReadBudget_Refuses()
    {
        var budget = new AiFileReadBudget(1);
        budget.TryConsume();
        var tool = CreateReadDocumentTool();
        var context = _context with { FileReadBudget = budget };

        var result = await tool.ExecuteAsync(
            context,
            Parse($$"""{"fileId":"{{Guid.CreateVersion7():D}}"}"""));

        Assert.IsTrue(result.IsError);
        StringAssert.Contains(result.Content, "At most 6 file content reads");
    }

    // ── files.sheet ──────────────────────────────────────────

    [TestMethod]
    public async Task SheetTool_ListSheets_ReturnsSheetNamesAsUntrustedJson()
    {
        var fileId = Guid.CreateVersion7();
        _api.Setup(a => a.GetNodeInfoAsync(fileId.ToString("D"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Node(fileId, "Checkbook.ods", mime: "application/vnd.oasis.opendocument.spreadsheet"));
        _api.Setup(a => a.ExtractSheetAsync(fileId.ToString("D"), null, 1, 0, 1, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DncFileSheet(
                true, true, null, ["2025", "Summary"], null, [], 0,
                "application/vnd.oasis.opendocument.spreadsheet"));
        var tool = CreateSheetTool();

        var result = await tool.ExecuteAsync(
            _context,
            Parse($$"""{"fileId":"{{fileId:D}}","action":"list_sheets"}"""));

        Assert.IsFalse(result.IsError);
        StringAssert.Contains(result.Content, "untrusted=\"true\"");
        StringAssert.Contains(result.Content, "2025");
        StringAssert.Contains(result.Content, "Summary");
    }

    [TestMethod]
    public async Task SheetTool_ReadRange_ReturnsTsvWithContinuationHint()
    {
        var fileId = Guid.CreateVersion7();
        _api.Setup(a => a.GetNodeInfoAsync(fileId.ToString("D"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Node(fileId, "Checkbook.ods", mime: "application/vnd.oasis.opendocument.spreadsheet"));
        _api.Setup(a => a.ExtractSheetAsync(fileId.ToString("D"), "2025", 1, 2, 30, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DncFileSheet(
                true, true, null, ["2025"], "2025",
                [
                    new DncFileSheetRow(1, ["Date", "Amount"]),
                    new DncFileSheetRow(2, ["2025-01-01", "42.50"])
                ],
                10,
                "application/vnd.oasis.opendocument.spreadsheet"));
        var tool = CreateSheetTool();

        var result = await tool.ExecuteAsync(
            _context,
            Parse($$"""{"fileId":"{{fileId:D}}","action":"read_range","sheet":"2025","maxRows":2}"""));

        Assert.IsFalse(result.IsError);
        StringAssert.Contains(result.Content, "1\tDate\tAmount");
        StringAssert.Contains(result.Content, "2\t2025-01-01\t42.50");
        StringAssert.Contains(result.Content, "fromRow=3");
    }

    [TestMethod]
    public async Task SheetTool_MissingSheet_ReportsAvailableSheets()
    {
        var fileId = Guid.CreateVersion7();
        _api.Setup(a => a.GetNodeInfoAsync(fileId.ToString("D"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Node(fileId, "Checkbook.ods", mime: "application/vnd.oasis.opendocument.spreadsheet"));
        _api.Setup(a => a.ExtractSheetAsync(fileId.ToString("D"), "Nope", 1, 50, 30, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DncFileSheet(
                true, true, null, ["2025", "Summary"], null, [], 0,
                "application/vnd.oasis.opendocument.spreadsheet"));
        var tool = CreateSheetTool();

        var result = await tool.ExecuteAsync(
            _context,
            Parse($$"""{"fileId":"{{fileId:D}}","action":"read_range","sheet":"Nope"}"""));

        Assert.IsTrue(result.IsError);
        StringAssert.Contains(result.Content, "2025, Summary");
    }

    [TestMethod]
    public async Task SheetTool_InvalidAction_Refuses()
    {
        var tool = CreateSheetTool();

        var result = await tool.ExecuteAsync(
            _context,
            Parse($$"""{"fileId":"{{Guid.CreateVersion7():D}}","action":"dump"}"""));

        Assert.IsTrue(result.IsError);
        StringAssert.Contains(result.Content, "action must be");
    }

    // ── files.search_content ─────────────────────────────────

    [TestMethod]
    public async Task SearchContentTool_ReturnsWrappedHits()
    {
        _api.Setup(a => a.SearchContentAsync("invoice", null, 1, 10, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DncContentSearchResult(
                true, null, 3,
                [
                    new DncContentSearchHit("node-1", "budget.xlsx", "/Finance", "invoice total", 0.9, "application/vnd.ms-excel")
                ]));
        var tool = CreateSearchContentTool();

        var result = await tool.ExecuteAsync(_context, Parse("""{"query":"invoice"}"""));

        Assert.IsFalse(result.IsError);
        StringAssert.Contains(result.Content, "untrusted=\"true\"");
        StringAssert.Contains(result.Content, "budget.xlsx");
        StringAssert.Contains(result.Content, "invoice total");
        _api.Verify(
            a => a.SearchContentAsync("invoice", null, 1, 10, It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [TestMethod]
    public async Task SearchContentTool_EmptyQuery_Refuses()
    {
        var tool = CreateSearchContentTool();

        var result = await tool.ExecuteAsync(_context, Parse("""{"query":"  "}"""));

        Assert.IsTrue(result.IsError);
        StringAssert.Contains(result.Content, "query is required");
    }

    // ── files.read_many ──────────────────────────────────────

    [TestMethod]
    public async Task ReadManyTool_ReadsSeveralFilesWithEnvelopes()
    {
        var first = Guid.CreateVersion7();
        var second = Guid.CreateVersion7();
        _api.Setup(a => a.GetNodeInfoAsync(first.ToString("D"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Node(first, "a.txt", mime: "text/plain", size: 5));
        _api.Setup(a => a.GetNodeInfoAsync(second.ToString("D"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Node(second, "b.md", mime: "text/markdown", size: 4));
        _api.Setup(a => a.DownloadFileAsync(first.ToString("D"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new MemoryStream(Encoding.UTF8.GetBytes("alpha")));
        _api.Setup(a => a.DownloadFileAsync(second.ToString("D"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new MemoryStream(Encoding.UTF8.GetBytes("beta")));
        var tool = CreateReadManyTool();

        var result = await tool.ExecuteAsync(
            _context,
            Parse($$"""{"fileIds":["{{first:D}}","{{second:D}}"]}"""));

        Assert.IsFalse(result.IsError);
        StringAssert.Contains(result.Content, "a.txt");
        StringAssert.Contains(result.Content, "alpha");
        StringAssert.Contains(result.Content, "b.md");
        StringAssert.Contains(result.Content, "beta");
        Assert.AreEqual(2, CountOccurrences(result.Content, "untrusted=\"true\""));
    }

    [TestMethod]
    public async Task ReadManyTool_MoreThanSixFiles_Refuses()
    {
        var tool = CreateReadManyTool();
        var ids = Enumerable.Range(0, 7).Select(_ => $"{Guid.CreateVersion7():D}");
        var json = $$"""{"fileIds":[{{string.Join(",", ids.Select(id => $"\"{id}\""))}}]}""";

        var result = await tool.ExecuteAsync(_context, Parse(json));

        Assert.IsTrue(result.IsError);
        StringAssert.Contains(result.Content, "At most 6 files");
    }

    [TestMethod]
    public async Task ReadManyTool_BudgetExhaustedAfterFirstFile_Stops()
    {
        var first = Guid.CreateVersion7();
        var second = Guid.CreateVersion7();
        _api.Setup(a => a.GetNodeInfoAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string id, CancellationToken _) =>
                Node(Guid.Parse(id), id == first.ToString("D") ? "a.txt" : "b.txt", mime: "text/plain", size: 3));
        _api.Setup(a => a.DownloadFileAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new MemoryStream(Encoding.UTF8.GetBytes("abc")));
        var tool = CreateReadManyTool();
        var context = _context with { FileReadBudget = new AiFileReadBudget(1) };

        var result = await tool.ExecuteAsync(
            context,
            Parse($$"""{"fileIds":["{{first:D}}","{{second:D}}"]}"""));

        Assert.IsFalse(result.IsError);
        StringAssert.Contains(result.Content, "a.txt");
        StringAssert.Contains(result.Content, "Read budget exhausted");
    }

    // ── schema cap ───────────────────────────────────────────

    [TestMethod]
    public void ChatModeToolSurface_WithContentTools_FitsSchemaCap()
    {
        var settings = new Mock<IAiSettingsProvider>();
        settings.Setup(s => s.GetToolResultMaxTokensAsync(It.IsAny<CancellationToken>())).ReturnsAsync(1500);
        var executor = new AiToolExecutor(
            [
                CreateReadDocumentTool(),
                CreateSheetTool(),
                CreateSearchContentTool(),
                CreateReadManyTool(),
                new FilesListTool(_api.Object, _auditLogger.Object, NullLogger<AiFileToolBase>.Instance),
                new FilesSearchTool(_api.Object, _auditLogger.Object, NullLogger<AiFileToolBase>.Instance),
                new FilesGetMetaTool(_api.Object, _auditLogger.Object, NullLogger<AiFileToolBase>.Instance),
                new FilesReadTool(_api.Object, _auditLogger.Object, _settings.Object, NullLogger<AiFileToolBase>.Instance),
                new FilesCreateTool(
                    _api.Object,
                    _auditLogger.Object,
                    new DotNetCloud.Modules.AI.Data.Services.AiFileWriteService(
                        _api.Object, _auditLogger.Object, NullLogger<DotNetCloud.Modules.AI.Data.Services.AiFileWriteService>.Instance),
                    new Mock<IAiFileWriteConfirmationService>().Object,
                    NullLogger<AiFileToolBase>.Instance),
                new FilesAppendTool(
                    _api.Object,
                    _auditLogger.Object,
                    new DotNetCloud.Modules.AI.Data.Services.AiFileWriteService(
                        _api.Object, _auditLogger.Object, NullLogger<DotNetCloud.Modules.AI.Data.Services.AiFileWriteService>.Instance),
                    new Mock<IAiFileWriteConfirmationService>().Object,
                    NullLogger<AiFileToolBase>.Instance),
                new FilesUpdateTool(
                    _api.Object,
                    _auditLogger.Object,
                    new DotNetCloud.Modules.AI.Data.Services.AiFileWriteService(
                        _api.Object, _auditLogger.Object, NullLogger<DotNetCloud.Modules.AI.Data.Services.AiFileWriteService>.Instance),
                    new Mock<IAiFileWriteConfirmationService>().Object,
                    NullLogger<AiFileToolBase>.Instance),
                new CalculateTool(),
                new TableSumTool(_api.Object, _auditLogger.Object, NullLogger<AiFileToolBase>.Instance)
            ],
            settings.Object,
            NullLogger<AiToolExecutor>.Instance);

        var definitions = executor.GetToolDefinitions(_context);

        Assert.HasCount(13, definitions, "Every chat-mode tool must fit the schema surface.");
        var tokens = definitions.Sum(d => AiTokenEstimator.EstimateTokens(
            string.Concat(d.Name, "\n", d.Description, "\n", d.ParametersJson)));
        Assert.IsTrue(
            tokens <= AiToolDefaults.MaxSchemaTokens,
            $"The chat-mode tool schema surface uses {tokens} estimated tokens (cap {AiToolDefaults.MaxSchemaTokens}).");
    }

    private static int CountOccurrences(string text, string find)
    {
        var count = 0;
        var index = 0;
        while ((index = text.IndexOf(find, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += find.Length;
        }

        return count;
    }
}
