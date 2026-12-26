using System.Text;
using System.Text.Json;
using DotNetCloud.Core.AI;
using DotNetCloud.Core.Authorization;
using DotNetCloud.Core.Capabilities;
using DotNetCloud.Core.Errors;
using DotNetCloud.Core.Modules;
using DotNetCloud.Modules.AI.Data;
using DotNetCloud.Modules.AI.Data.Services;
using DotNetCloud.Modules.AI.Data.Services.Tools;
using DotNetCloud.Modules.AI.Models;
using DotNetCloud.Modules.AI.Services;
using DotNetCloud.Modules.Sdk.Api;
using Grpc.Core;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using AuditAction = DotNetCloud.Core.Capabilities.AuditAction;
using AuditEntry = DotNetCloud.Core.Capabilities.AuditEntry;

namespace DotNetCloud.Modules.AI.Tests;

/// <summary>
/// Tests for the AI file write tools, the write confirmation gate and the chat-service wiring.
/// </summary>
[TestClass]
public class FileWriteToolsTests
{
    private CallerContext _caller;
    private Guid _conversationId;
    private Mock<IDncModuleApi> _api;
    private Mock<IAuditLogger> _auditLogger;
    private List<AuditEntry> _auditEntries;
    private List<AiFileWriteProposal> _proposals;
    private Mock<IAiFileWriteConfirmationService> _confirmations;

    [TestInitialize]
    public void Setup()
    {
        _caller = new CallerContext(Guid.CreateVersion7(), ["user"], CallerType.User);
        _conversationId = Guid.CreateVersion7();
        _api = new Mock<IDncModuleApi>();
        _auditEntries = [];
        _auditLogger = new Mock<IAuditLogger>();
        _auditLogger
            .Setup(a => a.LogAsync(It.IsAny<AuditEntry>(), It.IsAny<CancellationToken>()))
            .Callback<AuditEntry, CancellationToken>((entry, _) => _auditEntries.Add(entry))
            .Returns(Task.CompletedTask);

        _proposals = [];
        _confirmations = new Mock<IAiFileWriteConfirmationService>();
        _confirmations
            .Setup(c => c.ProposeAsync(
                It.IsAny<Guid>(),
                It.IsAny<Guid>(),
                It.IsAny<string>(),
                It.IsAny<AiFileWriteProposal>(),
                It.IsAny<CancellationToken>()))
            .Callback<Guid, Guid, string, AiFileWriteProposal, CancellationToken>(
                (_, _, _, proposal, _) => _proposals.Add(proposal))
            .ReturnsAsync((Guid _, Guid _, string toolCallId, AiFileWriteProposal proposal, CancellationToken _) =>
                new AiFileWriteConfirmationProposal(
                    Guid.CreateVersion7(),
                    toolCallId,
                    proposal.Action,
                    proposal.FileName,
                    proposal.Summary));
    }

    private AiToolExecutionContext Context(
        string mode = ConversationModes.Chat,
        AiFileWriteBudget? budget = null,
        string? toolCallId = "call-1") => new()
        {
            Caller = _caller,
            ConversationId = _conversationId,
            Mode = mode,
            FileWriteBudget = budget,
            ToolCallId = toolCallId
        };

    private AiFileWriteService CreateWriteService() =>
        new(_api.Object, _auditLogger.Object, NullLogger<AiFileWriteService>.Instance);

    private FilesCreateTool CreateCreateTool() =>
        new(_api.Object, _auditLogger.Object, CreateWriteService(), _confirmations.Object, NullLogger<AiFileToolBase>.Instance);

    private FilesAppendTool CreateAppendTool() =>
        new(_api.Object, _auditLogger.Object, CreateWriteService(), _confirmations.Object, NullLogger<AiFileToolBase>.Instance);

    private FilesUpdateTool CreateUpdateTool() =>
        new(_api.Object, _auditLogger.Object, CreateWriteService(), _confirmations.Object, NullLogger<AiFileToolBase>.Instance);

    private static JsonElement Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    private static DncFileNode Node(
        Guid id,
        string name,
        string nodeType = "File",
        string mimeType = "text/plain",
        long size = 10,
        string parentId = "") =>
        new(id.ToString("D"), name, nodeType, mimeType, size, parentId, "2026-12-26T00:00:00Z");

    private void SetupDownload(Guid fileId, string content)
    {
        _api.Setup(a => a.DownloadFileAsync(fileId.ToString("D"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new MemoryStream(Encoding.UTF8.GetBytes(content)));
    }

    // ── creation ─────────────────────────────────────────────

    [TestMethod]
    public async Task FilesCreateTool_NewTextFile_ProposesConfirmationWithoutUploading()
    {
        _api.Setup(a => a.ListFilesAsync(null, 1, 500, FileListScopes.Own, It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
        var tool = CreateCreateTool();

        var result = await tool.ExecuteAsync(
            Context(),
            Parse("""{"name":"notes.md","content":"hello world"}"""));

        Assert.IsFalse(result.IsError);
        Assert.IsTrue(result.FileWriteConfirmationRequired);
        Assert.AreEqual("call-1", result.FileWriteConfirmationId);
        Assert.AreEqual(AiFileWriteActions.Create, result.FileWriteAction);
        Assert.AreEqual("notes.md", result.FileWriteFileName);
        StringAssert.Contains(result.FileWriteSummary!, "Create notes.md");
        StringAssert.Contains(result.Content, "confirmation");

        Assert.HasCount(1, _proposals);
        Assert.AreEqual("hello world", _proposals[0].Payload);
        Assert.AreEqual("text/markdown", _proposals[0].ContentType);
        Assert.IsNull(_proposals[0].ParentId);
        _api.Verify(
            a => a.UploadFileAsync(
                It.IsAny<string?>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<Stream>(),
                It.IsAny<long>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [TestMethod]
    public async Task FilesCreateTool_ExistingSameName_RefusesWithoutProposing()
    {
        _api.Setup(a => a.ListFilesAsync(null, 1, 500, FileListScopes.Own, It.IsAny<CancellationToken>()))
            .ReturnsAsync([Node(Guid.CreateVersion7(), "notes.md")]);
        var tool = CreateCreateTool();

        var result = await tool.ExecuteAsync(
            Context(),
            Parse("""{"name":"notes.md","content":"hello"}"""));

        Assert.IsTrue(result.IsError);
        StringAssert.Contains(result.Content, "already exists");
        Assert.IsEmpty(_proposals);
    }

    [TestMethod]
    public async Task FilesCreateTool_BinaryExtension_Refuses()
    {
        var tool = CreateCreateTool();

        var result = await tool.ExecuteAsync(
            Context(),
            Parse("""{"name":"photo.png","content":"not really"}"""));

        Assert.IsTrue(result.IsError);
        StringAssert.Contains(result.Content, "plain-text");
    }

    [TestMethod]
    public async Task FilesCreateTool_WithParentFolder_ValidatesFolderAndUsesIt()
    {
        var folderId = Guid.CreateVersion7();
        _api.Setup(a => a.GetNodeInfoAsync(folderId.ToString("D"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Node(folderId, "Docs", "Folder", string.Empty, 0));
        _api.Setup(a => a.ListFilesAsync(folderId.ToString("D"), 1, 500, FileListScopes.Own, It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
        var tool = CreateCreateTool();

        var result = await tool.ExecuteAsync(
            Context(),
            Parse($$"""{"name":"notes.txt","content":"hello","parentId":"{{folderId:D}}"}"""));

        Assert.IsFalse(result.IsError);
        Assert.AreEqual(folderId, _proposals[0].ParentId);
    }

    [TestMethod]
    public async Task FilesCreateTool_ParentNotAFolder_Refuses()
    {
        var fileId = Guid.CreateVersion7();
        _api.Setup(a => a.GetNodeInfoAsync(fileId.ToString("D"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Node(fileId, "notes.txt"));
        var tool = CreateCreateTool();

        var result = await tool.ExecuteAsync(
            Context(),
            Parse($$"""{"name":"other.txt","content":"hello","parentId":"{{fileId:D}}"}"""));

        Assert.IsTrue(result.IsError);
        StringAssert.Contains(result.Content, "must be a folder");
    }

    // ── consent / capability / budget ────────────────────────

    [TestMethod]
    public async Task FilesCreateTool_MissingWriteConsent_ReturnsConsentRequiredWithWriteScope()
    {
        _api.Setup(a => a.ListFilesAsync(null, 1, 500, FileListScopes.Own, It.IsAny<CancellationToken>()))
            .ThrowsAsync(ConsentRequiredRpc());
        var tool = CreateCreateTool();

        var result = await tool.ExecuteAsync(
            Context(),
            Parse("""{"name":"notes.md","content":"hello"}"""));

        Assert.IsFalse(result.IsError);
        Assert.IsTrue(result.ConsentRequired);
        CollectionAssert.AreEqual(
            new[] { AiFileWriteDefaults.FilesWriteScope },
            result.RequiredScopes.ToArray());
        StringAssert.Contains(result.Content, "files:write");
    }

    [TestMethod]
    public async Task FilesCreateTool_CapabilityNotGranted_ReturnsCapabilityMessage()
    {
        _api.Setup(a => a.ListFilesAsync(null, 1, 500, FileListScopes.Own, It.IsAny<CancellationToken>()))
            .ThrowsAsync(CapabilityNotGrantedRpc());
        var tool = CreateCreateTool();

        var result = await tool.ExecuteAsync(
            Context(),
            Parse("""{"name":"notes.md","content":"hello"}"""));

        Assert.IsTrue(result.IsError);
        StringAssert.Contains(result.Content, "IFileWriter");
    }

    [TestMethod]
    public async Task FilesWriteTool_BudgetExhausted_RefusesFourthWrite()
    {
        _api.Setup(a => a.ListFilesAsync(null, 1, 500, FileListScopes.Own, It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
        var budget = new AiFileWriteBudget(AiFileWriteDefaults.WritesPerMessage);
        var tool = CreateCreateTool();

        for (var i = 0; i < AiFileWriteDefaults.WritesPerMessage; i++)
        {
            var ok = await tool.ExecuteAsync(
                Context(budget: budget, toolCallId: $"call-{i}"),
                Parse("""{"name":"notes.md","content":"hello"}"""));
            Assert.IsFalse(ok.IsError);
        }

        var fourth = await tool.ExecuteAsync(
            Context(budget: budget, toolCallId: "call-3"),
            Parse("""{"name":"notes.md","content":"hello"}"""));

        Assert.IsTrue(fourth.IsError);
        StringAssert.Contains(fourth.Content, "At most 3 file writes");
    }

    [TestMethod]
    public void WriteTools_AreUnavailableInAdminModeAndWithoutAssertedUser()
    {
        var tool = CreateCreateTool();

        Assert.IsFalse(tool.IsAvailable(Context(ConversationModes.Admin)));
        Assert.IsFalse(tool.IsAvailable(new AiToolExecutionContext
        {
            Caller = CallerContext.CreateSystemContext(),
            ConversationId = _conversationId,
            Mode = ConversationModes.Chat
        }));
        Assert.IsTrue(tool.IsAvailable(Context()));
    }

    [TestMethod]
    public void ChatModeToolSurface_FitsSchemaCap()
    {
        var settings = new Mock<IAiSettingsProvider>();
        settings.Setup(s => s.GetToolResultMaxTokensAsync(It.IsAny<CancellationToken>())).ReturnsAsync(1500);
        var executor = new AiToolExecutor(
            [
                CreateCreateTool(),
                CreateAppendTool(),
                CreateUpdateTool(),
                new FilesListTool(_api.Object, _auditLogger.Object, NullLogger<AiFileToolBase>.Instance),
                new FilesSearchTool(_api.Object, _auditLogger.Object, NullLogger<AiFileToolBase>.Instance),
                new FilesGetMetaTool(_api.Object, _auditLogger.Object, NullLogger<AiFileToolBase>.Instance),
                new FilesReadTool(
                    _api.Object,
                    _auditLogger.Object,
                    Mock.Of<IAiSettingsProvider>(),
                    NullLogger<AiFileToolBase>.Instance)
            ],
            settings.Object,
            NullLogger<AiToolExecutor>.Instance);

        var definitions = executor.GetToolDefinitions(Context());

        Assert.HasCount(7, definitions);
        var tokens = definitions.Sum(d => AiTokenEstimator.EstimateTokens(
            string.Concat(d.Name, "\n", d.Description, "\n", d.ParametersJson)));
        Assert.IsTrue(
            tokens <= AiToolDefaults.MaxSchemaTokens,
            $"The chat-mode tool schema surface uses {tokens} estimated tokens (cap {AiToolDefaults.MaxSchemaTokens}).");
    }

    // ── append ───────────────────────────────────────────────

    [TestMethod]
    public async Task FilesAppendTool_ExistingTextFile_ProposesCurrentPlusText()
    {
        var fileId = Guid.CreateVersion7();
        var parentId = Guid.CreateVersion7();
        _api.Setup(a => a.GetNodeInfoAsync(fileId.ToString("D"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Node(fileId, "notes.txt", size: 5, parentId: parentId.ToString("D")));
        SetupDownload(fileId, "hello");
        var tool = CreateAppendTool();

        var result = await tool.ExecuteAsync(
            Context(),
            Parse($$"""{"fileId":"{{fileId:D}}","text":" world"}"""));

        Assert.IsFalse(result.IsError);
        Assert.AreEqual(AiFileWriteActions.Append, result.FileWriteAction);
        Assert.AreEqual("notes.txt", result.FileWriteFileName);
        Assert.HasCount(1, _proposals);
        Assert.AreEqual("hello world", _proposals[0].Payload);
        Assert.AreEqual(parentId, _proposals[0].ParentId);
        Assert.AreEqual(fileId, _proposals[0].NodeId);
        StringAssert.Contains(_proposals[0].Summary, "Append 6 character(s) to notes.txt");
    }

    [TestMethod]
    public async Task FilesAppendTool_TextOverLimit_Refuses()
    {
        var fileId = Guid.CreateVersion7();
        _api.Setup(a => a.GetNodeInfoAsync(fileId.ToString("D"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Node(fileId, "notes.txt"));
        var tool = CreateAppendTool();
        var text = new string('a', AiFileWriteDefaults.MaxAppendChars + 1);

        var result = await tool.ExecuteAsync(
            Context(),
            Parse($$"""{"fileId":"{{fileId:D}}","text":"{{text}}"}"""));

        Assert.IsTrue(result.IsError);
        StringAssert.Contains(result.Content, "32000");
        Assert.IsEmpty(_proposals);
    }

    [TestMethod]
    public async Task FilesAppendTool_BinaryFile_Refuses()
    {
        var fileId = Guid.CreateVersion7();
        _api.Setup(a => a.GetNodeInfoAsync(fileId.ToString("D"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Node(fileId, "report.pdf", mimeType: "application/pdf", size: 100));
        var tool = CreateAppendTool();

        var result = await tool.ExecuteAsync(
            Context(),
            Parse($$"""{"fileId":"{{fileId:D}}","text":"more"}"""));

        Assert.IsTrue(result.IsError);
        StringAssert.Contains(result.Content, "plain-text");
        _api.Verify(
            a => a.DownloadFileAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [TestMethod]
    public async Task FilesAppendTool_FileOverRewriteCap_Refuses()
    {
        var fileId = Guid.CreateVersion7();
        _api.Setup(a => a.GetNodeInfoAsync(fileId.ToString("D"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Node(fileId, "big.txt", size: AiFileWriteDefaults.MaxRewriteBytes + 1));
        var tool = CreateAppendTool();

        var result = await tool.ExecuteAsync(
            Context(),
            Parse($$"""{"fileId":"{{fileId:D}}","text":"more"}"""));

        Assert.IsTrue(result.IsError);
        StringAssert.Contains(result.Content, "2 MB");
    }

    [TestMethod]
    public async Task FilesAppendTool_UnknownFile_ReturnsNotAccessible()
    {
        var fileId = Guid.CreateVersion7();
        _api.Setup(a => a.GetNodeInfoAsync(fileId.ToString("D"), It.IsAny<CancellationToken>()))
            .ReturnsAsync((DncFileNode?)null);
        var tool = CreateAppendTool();

        var result = await tool.ExecuteAsync(
            Context(),
            Parse($$"""{"fileId":"{{fileId:D}}","text":"more"}"""));

        Assert.IsTrue(result.IsError);
        StringAssert.Contains(result.Content, "not found");
    }

    // ── update ───────────────────────────────────────────────

    [TestMethod]
    public async Task FilesUpdateTool_SingleMatch_ReplacesExactlyOnce()
    {
        var fileId = Guid.CreateVersion7();
        _api.Setup(a => a.GetNodeInfoAsync(fileId.ToString("D"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Node(fileId, "notes.txt", size: 11));
        SetupDownload(fileId, "hello world");
        var tool = CreateUpdateTool();

        var result = await tool.ExecuteAsync(
            Context(),
            Parse($$"""{"fileId":"{{fileId:D}}","find":"world","replace":"there"}"""));

        Assert.IsFalse(result.IsError);
        Assert.AreEqual(AiFileWriteActions.Update, result.FileWriteAction);
        Assert.AreEqual("hello there", _proposals[0].Payload);
        StringAssert.Contains(_proposals[0].Summary, "Replace 1 occurrence(s)");
    }

    [TestMethod]
    public async Task FilesUpdateTool_MultipleMatchesWithoutReplaceAll_Refuses()
    {
        var fileId = Guid.CreateVersion7();
        _api.Setup(a => a.GetNodeInfoAsync(fileId.ToString("D"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Node(fileId, "notes.txt", size: 21));
        SetupDownload(fileId, "cat sat cat sat cat");
        var tool = CreateUpdateTool();

        var result = await tool.ExecuteAsync(
            Context(),
            Parse($$"""{"fileId":"{{fileId:D}}","find":"cat","replace":"dog"}"""));

        Assert.IsTrue(result.IsError);
        StringAssert.Contains(result.Content, "more than once");
        Assert.IsEmpty(_proposals);
    }

    [TestMethod]
    public async Task FilesUpdateTool_ReplaceAll_ReplacesEveryOccurrence()
    {
        var fileId = Guid.CreateVersion7();
        _api.Setup(a => a.GetNodeInfoAsync(fileId.ToString("D"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Node(fileId, "notes.txt", size: 19));
        SetupDownload(fileId, "cat sat cat sat cat");
        var tool = CreateUpdateTool();

        var result = await tool.ExecuteAsync(
            Context(),
            Parse($$"""{"fileId":"{{fileId:D}}","find":"cat","replace":"dog","replaceAll":true}"""));

        Assert.IsFalse(result.IsError);
        Assert.AreEqual("dog sat dog sat dog", _proposals[0].Payload);
        StringAssert.Contains(_proposals[0].Summary, "Replace 3 occurrence(s)");
    }

    [TestMethod]
    public async Task FilesUpdateTool_MissingText_Refuses()
    {
        var fileId = Guid.CreateVersion7();
        _api.Setup(a => a.GetNodeInfoAsync(fileId.ToString("D"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Node(fileId, "notes.txt", size: 11));
        SetupDownload(fileId, "hello world");
        var tool = CreateUpdateTool();

        var result = await tool.ExecuteAsync(
            Context(),
            Parse($$"""{"fileId":"{{fileId:D}}","find":"absent","replace":"x"}"""));

        Assert.IsTrue(result.IsError);
        StringAssert.Contains(result.Content, "not found");
    }

    [TestMethod]
    public async Task FilesUpdateTool_EmptyFind_Refuses()
    {
        var tool = CreateUpdateTool();

        var result = await tool.ExecuteAsync(
            Context(),
            Parse("""{"fileId":"00000000-0000-0000-0000-000000000001","find":"","replace":"x"}"""));

        Assert.IsTrue(result.IsError);
        StringAssert.Contains(result.Content, "find is required");
    }

    // ── executor pass-through ────────────────────────────────

    [TestMethod]
    public async Task Executor_PassesFileWriteProposalFlagsThrough()
    {
        _api.Setup(a => a.ListFilesAsync(null, 1, 500, FileListScopes.Own, It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
        var settings = new Mock<IAiSettingsProvider>();
        settings.Setup(s => s.GetToolResultMaxTokensAsync(It.IsAny<CancellationToken>())).ReturnsAsync(1500);
        var executor = new AiToolExecutor(
            [CreateCreateTool()],
            settings.Object,
            NullLogger<AiToolExecutor>.Instance);

        var result = await executor.ExecuteAsync(
            new LlmToolCall
            {
                Id = "call-42",
                Name = "files.create",
                ArgumentsJson = """{"name":"notes.md","content":"hello"}"""
            },
            Context());

        Assert.IsFalse(result.IsError);
        Assert.IsTrue(result.FileWriteConfirmationRequired);
        Assert.AreEqual("call-42", result.FileWriteConfirmationId);
        Assert.AreEqual(AiFileWriteActions.Create, result.FileWriteAction);
        Assert.AreEqual("notes.md", result.FileWriteFileName);
        Assert.IsNotNull(result.FileWriteSummary);
    }

    // ── confirmation service ─────────────────────────────────

    [TestMethod]
    public async Task ConfirmationService_ProposeThenConfirm_UploadsStoredPayloadOnce()
    {
        using var db = CreateDb();
        var uploads = new List<(string? ParentId, string FileName, string ContentType, string Content)>();
        SetupUpload(uploads);
        var service = CreateConfirmationService(db);
        var proposal = await service.ProposeAsync(_conversationId, _caller.UserId, "call-1", CreateProposal());
        await SeedToolMessageAsync(db, "call-1");

        var result = await service.ConfirmAsync(_caller, _conversationId, "call-1");

        Assert.IsTrue(result.Success);
        Assert.AreEqual("confirmed", result.Status);
        Assert.IsNotNull(result.NodeId);
        Assert.HasCount(1, uploads);
        Assert.AreEqual("notes.md", uploads[0].FileName);
        Assert.AreEqual("text/markdown", uploads[0].ContentType);
        Assert.AreEqual("hello", uploads[0].Content);

        var stored = await db.FileWriteConfirmations.AsNoTracking().SingleAsync();
        Assert.AreEqual(FileWriteConfirmationStatus.Confirmed, stored.Status);
        Assert.AreEqual("Succeeded", stored.OutcomeStatus);
        Assert.AreEqual(proposal.Id, stored.Id);
        Assert.IsNotNull(stored.ResultNodeId);

        var toolMessage = await db.ConversationMessages.AsNoTracking()
            .SingleAsync(m => m.ToolCallId == "call-1");
        StringAssert.Contains(toolMessage.Content, "Wrote notes.md");
        Assert.IsTrue(_auditEntries.Any(e => e.Action == AuditAction.Create));
    }

    [TestMethod]
    public async Task ConfirmationService_ConsentRequired_SurfacesWriteScope()
    {
        using var db = CreateDb();
        _api.Setup(a => a.UploadFileAsync(
                It.IsAny<string?>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<Stream>(),
                It.IsAny<long>(),
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(ConsentRequiredRpc());
        var service = CreateConfirmationService(db);
        await service.ProposeAsync(_conversationId, _caller.UserId, "call-1", CreateProposal());
        await SeedToolMessageAsync(db, "call-1");

        var result = await service.ConfirmAsync(_caller, _conversationId, "call-1");

        Assert.IsFalse(result.Success);
        Assert.AreEqual("failed", result.Status);
        Assert.IsTrue(result.ConsentRequired);
        CollectionAssert.AreEqual(
            new[] { ModuleScopes.FilesWrite },
            result.RequiredScopes!.ToArray());
        StringAssert.Contains(result.ErrorMessage, "files:write");
    }

    [TestMethod]
    public async Task ConfirmationService_Decline_NeverWrites()
    {
        using var db = CreateDb();
        var uploads = new List<(string?, string, string, string)>();
        SetupUpload(uploads);
        var service = CreateConfirmationService(db);
        await service.ProposeAsync(_conversationId, _caller.UserId, "call-1", CreateProposal());

        var result = await service.DeclineAsync(_caller, _conversationId, "call-1");

        Assert.IsTrue(result.Success);
        Assert.AreEqual("declined", result.Status);
        Assert.IsEmpty(uploads);
        var stored = await db.FileWriteConfirmations.AsNoTracking().SingleAsync();
        Assert.AreEqual(FileWriteConfirmationStatus.Declined, stored.Status);
        Assert.IsTrue(_auditEntries.Any(e => e.Description?.Contains("declined") == true));
    }

    [TestMethod]
    public async Task ConfirmationService_Expired_NeverWrites()
    {
        using var db = CreateDb();
        var uploads = new List<(string?, string, string, string)>();
        SetupUpload(uploads);
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var service = CreateConfirmationService(db, clock);
        await service.ProposeAsync(_conversationId, _caller.UserId, "call-1", CreateProposal());
        clock.Now = clock.Now.AddMinutes(16);

        var result = await service.ConfirmAsync(_caller, _conversationId, "call-1");

        Assert.IsFalse(result.Success);
        Assert.AreEqual("expired", result.Status);
        Assert.IsEmpty(uploads);
        var stored = await db.FileWriteConfirmations.AsNoTracking().SingleAsync();
        Assert.AreEqual(FileWriteConfirmationStatus.Expired, stored.Status);
    }

    [TestMethod]
    public async Task ConfirmationService_OtherUser_IsNotFoundAndWritesNothing()
    {
        using var db = CreateDb();
        var uploads = new List<(string?, string, string, string)>();
        SetupUpload(uploads);
        var service = CreateConfirmationService(db);
        await service.ProposeAsync(_conversationId, _caller.UserId, "call-1", CreateProposal());
        var other = new CallerContext(Guid.CreateVersion7(), ["user"], CallerType.User);

        var result = await service.ConfirmAsync(other, _conversationId, "call-1");

        Assert.IsFalse(result.Success);
        Assert.IsTrue(result.IsNotFound);
        Assert.IsEmpty(uploads);
    }

    [TestMethod]
    public async Task ConfirmationService_ForeignProposal_IsForbiddenAndWritesNothing()
    {
        using var db = CreateDb();
        var uploads = new List<(string?, string, string, string)>();
        SetupUpload(uploads);
        var service = CreateConfirmationService(db);
        await service.ProposeAsync(_conversationId, _caller.UserId, "call-1", CreateProposal());
        var row = await db.FileWriteConfirmations.SingleAsync();
        row.RequestedByUserId = Guid.CreateVersion7();
        await db.SaveChangesAsync();

        var result = await service.ConfirmAsync(_caller, _conversationId, "call-1");

        Assert.IsFalse(result.Success);
        Assert.IsTrue(result.IsForbidden);
        Assert.IsEmpty(uploads);
    }

    [TestMethod]
    public async Task ConfirmationService_ReplayedConfirm_WritesOnce()
    {
        using var db = CreateDb();
        var uploads = new List<(string?, string, string, string)>();
        SetupUpload(uploads);
        var service = CreateConfirmationService(db);
        await service.ProposeAsync(_conversationId, _caller.UserId, "call-1", CreateProposal());

        var first = await service.ConfirmAsync(_caller, _conversationId, "call-1");
        var second = await service.ConfirmAsync(_caller, _conversationId, "call-1");

        Assert.IsTrue(first.Success);
        Assert.IsFalse(second.Success);
        Assert.HasCount(1, uploads);
    }

    [TestMethod]
    public async Task ConfirmationService_ToolCallIdReuse_RetiresDecidedRow()
    {
        using var db = CreateDb();
        var uploads = new List<(string?, string, string, string)>();
        SetupUpload(uploads);
        var service = CreateConfirmationService(db);
        var first = await service.ProposeAsync(_conversationId, _caller.UserId, "call_0", CreateProposal());
        await service.DeclineAsync(_caller, _conversationId, "call_0");

        var second = await service.ProposeAsync(_conversationId, _caller.UserId, "call_0", CreateProposal());

        Assert.AreNotEqual(first.Id, second.Id);
        Assert.AreEqual("call_0", second.ToolCallId);
        var confirmed = await service.ConfirmAsync(_caller, _conversationId, "call_0");
        Assert.IsTrue(confirmed.Success);
        Assert.HasCount(1, uploads);
    }

    [TestMethod]
    public async Task ConfirmationService_ReadOnlyRefusal_MapsToReadOnlyMessage()
    {
        using var db = CreateDb();
        _api.Setup(a => a.UploadFileAsync(
                It.IsAny<string?>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<Stream>(),
                It.IsAny<long>(),
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(new RpcException(new Status(
                StatusCode.FailedPrecondition,
                "FILE_READ_ONLY: Default content is read-only. Copy it before uploading changes.")));
        var service = CreateConfirmationService(db);
        await service.ProposeAsync(_conversationId, _caller.UserId, "call-1", CreateProposal());

        var result = await service.ConfirmAsync(_caller, _conversationId, "call-1");

        Assert.IsFalse(result.Success);
        StringAssert.Contains(result.ErrorMessage!, "read-only");
        var stored = await db.FileWriteConfirmations.AsNoTracking().SingleAsync();
        Assert.AreEqual(FileWriteConfirmationStatus.Confirmed, stored.Status);
        Assert.AreEqual("Failed", stored.OutcomeStatus);
        Assert.IsNull(stored.ResultNodeId);
    }

    [TestMethod]
    public async Task ConfirmationService_TamperedPayload_FailsIntegrityCheckWithoutUploading()
    {
        using var db = CreateDb();
        var uploads = new List<(string?, string, string, string)>();
        SetupUpload(uploads);
        var service = CreateConfirmationService(db);
        await service.ProposeAsync(_conversationId, _caller.UserId, "call-1", CreateProposal());
        var row = await db.FileWriteConfirmations.SingleAsync();
        row.Payload = "tampered";
        await db.SaveChangesAsync();

        var result = await service.ConfirmAsync(_caller, _conversationId, "call-1");

        Assert.IsFalse(result.Success);
        StringAssert.Contains(result.ErrorMessage!, "integrity");
        Assert.IsEmpty(uploads);
    }

    [TestMethod]
    public async Task ConfirmationService_ExpirePending_ExpiresOnlyPendingRows()
    {
        using var db = CreateDb();
        var uploads = new List<(string?, string, string, string)>();
        SetupUpload(uploads);
        var service = CreateConfirmationService(db);
        await service.ProposeAsync(_conversationId, _caller.UserId, "call-1", CreateProposal());
        await service.ProposeAsync(_conversationId, _caller.UserId, "call-2", CreateProposal());
        await service.DeclineAsync(_caller, _conversationId, "call-1");

        var expired = await service.ExpirePendingAsync(_conversationId, "NewTurn");

        Assert.AreEqual(1, expired);
        var rows = await db.FileWriteConfirmations.AsNoTracking().ToListAsync();
        Assert.AreEqual(FileWriteConfirmationStatus.Declined, rows.Single(r => r.ToolCallId == "call-1").Status);
        Assert.AreEqual(FileWriteConfirmationStatus.Expired, rows.Single(r => r.ToolCallId == "call-2").Status);
    }

    // ── chat service wiring ──────────────────────────────────

    [TestMethod]
    public async Task ChatService_FileWriteConfirmation_PropagatesToResponse()
    {
        var toolResult = new AiToolExecutionResult
        {
            CallId = "call-1",
            ToolName = "files.append",
            Content = AiFileWriteDefaults.ConfirmationRequiredMessage,
            OriginalTokens = 10,
            FileWriteConfirmationRequired = true,
            FileWriteConfirmationId = "call-1",
            FileWriteAction = AiFileWriteActions.Append,
            FileWriteFileName = "notes.md",
            FileWriteSummary = "Append 5 character(s) to notes.md"
        };
        var (service, ollama, db, queue) = CreateChatService(toolResult);
        using var _ = db;
        using var __ = queue;
        var calls = 0;
        ollama.Setup(o => o.ChatAsync(It.IsAny<LlmRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => ++calls == 1
                ? ToolCallResponse("files.append")
                : AnswerResponse());

        var conversation = await service.CreateConversationAsync(_caller, "Write", null);
        var response = await service.SendMessageAsync(_caller, conversation.Id, "add a line");

        Assert.IsTrue(response.FileWriteConfirmationRequired);
        Assert.AreEqual("call-1", response.FileWriteConfirmationId);
        Assert.AreEqual(AiFileWriteActions.Append, response.FileWriteAction);
        Assert.AreEqual("notes.md", response.FileWriteFileName);
        Assert.AreEqual("Append 5 character(s) to notes.md", response.FileWriteSummary);
        Assert.HasCount(1, response.FileWriteConfirmations);
    }

    [TestMethod]
    public async Task ChatService_StreamingFileWriteConfirmation_EmitsConfirmationFrame()
    {
        var toolResult = new AiToolExecutionResult
        {
            CallId = "call-1",
            ToolName = "files.append",
            Content = AiFileWriteDefaults.ConfirmationRequiredMessage,
            OriginalTokens = 10,
            FileWriteConfirmationRequired = true,
            FileWriteConfirmationId = "call-1",
            FileWriteAction = AiFileWriteActions.Append,
            FileWriteFileName = "notes.md",
            FileWriteSummary = "Append 5 character(s) to notes.md"
        };
        var (service, ollama, db, queue) = CreateChatService(toolResult, streaming: true);
        using var _ = db;
        using var __ = queue;
        var calls = 0;
        ollama.Setup(o => o.ChatStreamingAsync(It.IsAny<LlmRequest>(), It.IsAny<CancellationToken>()))
            .Returns(() => ++calls == 1
                ? StreamToolCallChunks("files.append")
                : StreamFinalAnswerChunks());

        var conversation = await service.CreateConversationAsync(_caller, "Write stream", null);
        var chunks = new List<LlmResponseChunk>();
        await foreach (var chunk in service.SendMessageStreamingAsync(_caller, conversation.Id, "add a line"))
        {
            chunks.Add(chunk);
        }

        var frame = chunks.SingleOrDefault(c => c.Status == LlmStreamStatus.FileWriteConfirmationRequired);
        Assert.IsNotNull(frame);
        Assert.IsTrue(frame.FileWriteConfirmationRequired);
        Assert.AreEqual("call-1", frame.FileWriteConfirmationId);
        Assert.AreEqual(AiFileWriteActions.Append, frame.FileWriteAction);
        Assert.AreEqual("notes.md", frame.FileWriteFileName);
    }

    [TestMethod]
    public async Task ChatService_NewTurn_ExpiresPendingFileWrites()
    {
        var fileWrites = new Mock<IAiFileWriteConfirmationService>();
        var (service, ollama, db, queue) = CreateChatService(null, fileWriteConfirmations: fileWrites.Object);
        using var _ = db;
        using var __ = queue;
        ollama.Setup(o => o.ChatAsync(It.IsAny<LlmRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(AnswerResponse());
        var conversation = await service.CreateConversationAsync(_caller, "Write", null);

        await service.SendMessageAsync(_caller, conversation.Id, "hello");

        fileWrites.Verify(
            w => w.ExpirePendingAsync(conversation.Id, "NewTurn", It.IsAny<CancellationToken>()),
            Times.Once);
    }

    // ── helpers ──────────────────────────────────────────────

    private static RpcException ConsentRequiredRpc() => new(new Status(
        StatusCode.PermissionDenied,
        ErrorCodes.ModuleConsentRequired),
        new Metadata { { "error-code", ErrorCodes.ModuleConsentRequired } });

    private static RpcException CapabilityNotGrantedRpc() => new(new Status(
        StatusCode.PermissionDenied,
        ErrorCodes.CapabilityNotGranted),
        new Metadata { { "error-code", ErrorCodes.CapabilityNotGranted } });

    private static AiFileWriteProposal CreateProposal() => new()
    {
        Action = AiFileWriteActions.Create,
        FileName = "notes.md",
        ContentType = "text/markdown",
        Payload = "hello",
        Summary = "Create notes.md (5 bytes) — \"hello\""
    };

    private void SetupUpload(List<(string? ParentId, string FileName, string ContentType, string Content)> uploads)
    {
        _api.Setup(a => a.UploadFileAsync(
                It.IsAny<string?>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<Stream>(),
                It.IsAny<long>(),
                It.IsAny<CancellationToken>()))
            .Returns(async (
                string? parentId,
                string fileName,
                string contentType,
                Stream content,
                long totalSize,
                CancellationToken _) =>
            {
                using var reader = new StreamReader(content, Encoding.UTF8, leaveOpen: true);
                var text = await reader.ReadToEndAsync();
                uploads.Add((parentId, fileName, contentType, text));
                return Node(Guid.CreateVersion7(), fileName, size: text.Length);
            });
    }

    private AiFileWriteConfirmationService CreateConfirmationService(AiDbContext db, TimeProvider? clock = null) =>
        new(
            db,
            CreateWriteService(),
            _auditLogger.Object,
            NullLogger<AiFileWriteConfirmationService>.Instance,
            clock);

    private AiDbContext CreateDb()
    {
        var options = new DbContextOptionsBuilder<AiDbContext>()
            .UseInMemoryDatabase(Guid.CreateVersion7().ToString())
            .Options;
        var db = new AiDbContext(options);
        db.Conversations.Add(new Conversation
        {
            Id = _conversationId,
            OwnerId = _caller.UserId,
            Title = "Write test",
            Model = "test-model",
            Mode = ConversationModes.Chat,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        });
        db.SaveChanges();
        return db;
    }

    private static async Task SeedToolMessageAsync(AiDbContext db, string toolCallId)
    {
        db.ConversationMessages.Add(new ConversationMessage
        {
            Id = Guid.CreateVersion7(),
            ConversationId = db.Conversations.Select(c => c.Id).First(),
            Role = "tool",
            Content = AiFileWriteDefaults.ConfirmationRequiredMessage,
            ToolCallId = toolCallId,
            ToolName = "files.create",
            CreatedAt = DateTime.UtcNow
        });
        await db.SaveChangesAsync();
    }

    private (AiChatService Service, Mock<IOllamaClient> Ollama, AiDbContext Db, AiCompletionQueue Queue) CreateChatService(
        AiToolExecutionResult? toolResult = null,
        bool streaming = false,
        IAiFileWriteConfirmationService? fileWriteConfirmations = null)
    {
        var options = new DbContextOptionsBuilder<AiDbContext>()
            .UseInMemoryDatabase(Guid.CreateVersion7().ToString())
            .Options;
        var db = new AiDbContext(options);
        var ollama = new Mock<IOllamaClient>();
        var settings = new Mock<IAiSettingsProvider>();
        settings.Setup(s => s.GetDefaultModelAsync(It.IsAny<CancellationToken>())).ReturnsAsync("test-model");
        var contextManager = new Mock<IAiContextManager>();
        contextManager
            .Setup(m => m.EnsureFitsAsync(
                It.IsAny<Conversation>(), It.IsAny<ConversationMessage>(), It.IsAny<AiContextCallSite>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AiContextFitResult());
        contextManager
            .Setup(m => m.OnTurnCompletedAsync(
                It.IsAny<Conversation>(), It.IsAny<ConversationMessage>(), It.IsAny<ConversationMessage>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AiContextFitResult());
        contextManager
            .Setup(m => m.GetCompactionState(It.IsAny<Guid>()))
            .Returns(AiCompactionState.Idle);
        contextManager
            .Setup(m => m.GetUsageAsync(It.IsAny<Conversation>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AiContextUsage
            {
                ContextTokens = 10,
                ContextWindowTokens = 65536,
                HighWaterTokens = 45000
            });

        var tools = new Mock<IAiToolExecutor>();
        tools
            .Setup(t => t.GetToolDefinitions(It.IsAny<AiToolExecutionContext?>()))
            .Returns([new LlmToolDefinition { Name = "files.append", Description = "Append" }]);
        if (toolResult is not null)
        {
            tools
                .Setup(t => t.ExecuteAsync(
                    It.IsAny<LlmToolCall>(), It.IsAny<AiToolExecutionContext>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(toolResult);
        }

        var queue = new AiCompletionQueue();
        var service = new AiChatService(
            db,
            ollama.Object,
            queue,
            settings.Object,
            contextManager.Object,
            _auditLogger.Object,
            NullLogger<AiChatService>.Instance,
            tools.Object,
            moduleApi: null,
            fileWriteConfirmations: fileWriteConfirmations);

        return (service, ollama, db, queue);
    }

    private static LlmResponse AnswerResponse() => new()
    {
        Model = "test-model",
        Message = new LlmMessage("assistant", "Done."),
        Done = true
    };

    private static LlmResponse ToolCallResponse(string toolName) => new()
    {
        Model = "test-model",
        Message = new LlmMessage("assistant", string.Empty)
        {
            ToolCalls =
            [
                new LlmToolCall
                {
                    Id = "call-1",
                    Name = toolName,
                    ArgumentsJson = """{"fileId":"00000000-0000-0000-0000-000000000001","text":"hi"}"""
                }
            ]
        },
        Done = true
    };

    private static async IAsyncEnumerable<LlmResponseChunk> StreamToolCallChunks(string toolName)
    {
        await Task.Yield();
        yield return new LlmResponseChunk
        {
            Model = "test-model",
            Content = string.Empty,
            ToolCalls =
            [
                new LlmToolCall
                {
                    Id = "call-1",
                    Name = toolName,
                    ArgumentsJson = """{"fileId":"00000000-0000-0000-0000-000000000001","text":"hi"}"""
                }
            ],
            Done = false
        };
        yield return new LlmResponseChunk
        {
            Model = "test-model",
            Content = string.Empty,
            Done = true,
            EvalCount = 2,
            PromptEvalCount = 20
        };
    }

    private static async IAsyncEnumerable<LlmResponseChunk> StreamFinalAnswerChunks()
    {
        await Task.Yield();
        yield return new LlmResponseChunk
        {
            Model = "test-model",
            Content = "Awaiting confirmation.",
            Done = true,
            EvalCount = 3,
            PromptEvalCount = 30
        };
    }

    private sealed class FakeTimeProvider : TimeProvider
    {
        public FakeTimeProvider(DateTimeOffset now) => Now = now;

        public DateTimeOffset Now { get; set; }

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
