using System.Text;
using System.Text.Json;
using DotNetCloud.Core.Capabilities;
using DotNetCloud.Core.Grpc;
using DotNetCloud.Modules.AI.Data.Services;
using DotNetCloud.Modules.AI.Services;
using DotNetCloud.Modules.Sdk.Api;
using Grpc.Core;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace DotNetCloud.Modules.AI.Tests;

/// <summary>
/// Tests for the read-only Files tools: scope mapping, fail-closed permission handling, consent
/// message, binary refusal, excerpt bounds and the untrusted document wrapper.
/// </summary>
[TestClass]
public class FilesToolsTests
{
    private static readonly Guid UserId = Guid.CreateVersion7();

    private static JsonElement Args(object value) =>
        JsonDocument.Parse(JsonSerializer.Serialize(value)).RootElement.Clone();

    private static Mock<IAiSettingsProvider> CreateSettings(int excerptChars = 5_000)
    {
        var settings = new Mock<IAiSettingsProvider>();
        settings.Setup(s => s.GetFileExcerptMaxCharsAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(excerptChars);
        settings.Setup(s => s.GetToolResultMaxTokensAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(1_500);
        return settings;
    }

    private static Mock<IModuleUserAssertionAccessor> CreateAssertions(Guid? asserted = null)
    {
        var accessor = new Mock<IModuleUserAssertionAccessor>();
        accessor.Setup(a => a.GetCurrentUserId()).Returns(asserted);
        return accessor;
    }

    private static DncFileNode Node(
        string name,
        string nodeType = "File",
        long size = 100,
        string mimeType = "text/plain",
        string? id = null) =>
        new(id ?? Guid.CreateVersion7().ToString(), name, nodeType, mimeType, size, string.Empty, "2026-12-31T00:00:00Z");

    // ── files.list ───────────────────────────────────────────────────────────

    [TestMethod]
    public async Task ListTool_DefaultScope_ListsVisibleNodes()
    {
        var core = new Mock<IDncModuleApi>();
        FileListScope? seenScope = null;
        core.Setup(api => api.ListFilesAsync(
                It.IsAny<string?>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<FileListScope>(), It.IsAny<CancellationToken>()))
            .Callback<string?, int, int, FileListScope, CancellationToken>((_, _, _, scope, _) => seenScope = scope)
            .ReturnsAsync([Node("report.pdf")]);

        var tool = new FilesListTool(core.Object, CreateAssertions(UserId).Object, NullLogger<FilesListTool>.Instance);
        var result = await tool.ExecuteAsync(UserId, Args(new { }), CancellationToken.None);

        Assert.IsFalse(result.IsError);
        Assert.AreEqual(FileListScope.Visible, seenScope);
        StringAssert.Contains(result.Content, "report.pdf");
    }

    [TestMethod]
    public async Task ListTool_SharedScope_RequestsSharedScope()
    {
        var core = new Mock<IDncModuleApi>();
        FileListScope? seenScope = null;
        core.Setup(api => api.ListFilesAsync(
                It.IsAny<string?>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<FileListScope>(), It.IsAny<CancellationToken>()))
            .Callback<string?, int, int, FileListScope, CancellationToken>((_, _, _, scope, _) => seenScope = scope)
            .ReturnsAsync([]);

        var tool = new FilesListTool(core.Object, CreateAssertions(UserId).Object, NullLogger<FilesListTool>.Instance);
        await tool.ExecuteAsync(UserId, Args(new { scope = "shared", page = 2 }), CancellationToken.None);

        Assert.AreEqual(FileListScope.Shared, seenScope);
    }

    [TestMethod]
    public async Task ListTool_InvalidScope_ReturnsInvalidArguments()
    {
        var core = new Mock<IDncModuleApi>(MockBehavior.Strict);
        var tool = new FilesListTool(core.Object, CreateAssertions(UserId).Object, NullLogger<FilesListTool>.Instance);

        var result = await tool.ExecuteAsync(UserId, Args(new { scope = "everything" }), CancellationToken.None);

        Assert.IsTrue(result.IsError);
        StringAssert.Contains(result.Content, "INVALID_ARGUMENTS");
    }

    [TestMethod]
    public async Task ListTool_ConsentRequired_ReturnsClearMessageNotErrorCrash()
    {
        var core = new Mock<IDncModuleApi>();
        var metadata = new Metadata { { "error-code", "MODULE_CONSENT_REQUIRED" } };
        core.Setup(api => api.ListFilesAsync(
                It.IsAny<string?>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<FileListScope>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new RpcException(
                new Status(StatusCode.PermissionDenied, "[MODULE_CONSENT_REQUIRED] consent needed"), metadata));

        var tool = new FilesListTool(core.Object, CreateAssertions(UserId).Object, NullLogger<FilesListTool>.Instance);
        var result = await tool.ExecuteAsync(UserId, Args(new { }), CancellationToken.None);

        Assert.IsTrue(result.IsError);
        StringAssert.Contains(result.Content, "CONSENT_REQUIRED");
        StringAssert.Contains(result.Content, "needs permission to read your files");
    }

    [TestMethod]
    public async Task ListTool_AssertedUserMismatch_FailsClosed()
    {
        var core = new Mock<IDncModuleApi>(MockBehavior.Strict);
        var tool = new FilesListTool(core.Object, CreateAssertions(Guid.CreateVersion7()).Object, NullLogger<FilesListTool>.Instance);

        var result = await tool.ExecuteAsync(UserId, Args(new { }), CancellationToken.None);

        Assert.IsTrue(result.IsError);
        StringAssert.Contains(result.Content, "IDENTITY_MISMATCH");
    }

    // ── files.search ─────────────────────────────────────────────────────────

    [TestMethod]
    public async Task SearchTool_FindsMatchingNodesAcrossFolders()
    {
        var folder = Node("Projects", "Folder");
        var match = Node("checkbook-register.ods");
        var core = new Mock<IDncModuleApi>();
        core.Setup(api => api.ListFilesAsync(
                null, 1, It.IsAny<int>(), FileListScope.Visible, It.IsAny<CancellationToken>()))
            .ReturnsAsync([folder, Node("notes.txt")]);
        core.Setup(api => api.ListFilesAsync(
                folder.Id, 1, It.IsAny<int>(), FileListScope.Visible, It.IsAny<CancellationToken>()))
            .ReturnsAsync([match]);

        var tool = new FilesSearchTool(core.Object, CreateAssertions(UserId).Object, NullLogger<FilesSearchTool>.Instance);
        var result = await tool.ExecuteAsync(UserId, Args(new { query = "checkbook" }), CancellationToken.None);

        Assert.IsFalse(result.IsError);
        StringAssert.Contains(result.Content, "checkbook-register.ods");
    }

    [TestMethod]
    public async Task SearchTool_TypeFilter_ExcludesOtherNodeTypes()
    {
        var core = new Mock<IDncModuleApi>();
        core.Setup(api => api.ListFilesAsync(
                It.IsAny<string?>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<FileListScope>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([Node("reports.txt"), Node("reports-folder", "Folder")]);

        var tool = new FilesSearchTool(core.Object, CreateAssertions(UserId).Object, NullLogger<FilesSearchTool>.Instance);
        var result = await tool.ExecuteAsync(UserId, Args(new { query = "reports", type = "folder" }), CancellationToken.None);

        StringAssert.Contains(result.Content, "reports-folder");
        Assert.DoesNotContain("reports.txt", result.Content);
    }

    [TestMethod]
    public async Task SearchTool_EmptyQuery_ReturnsInvalidArguments()
    {
        var core = new Mock<IDncModuleApi>(MockBehavior.Strict);
        var tool = new FilesSearchTool(core.Object, CreateAssertions(UserId).Object, NullLogger<FilesSearchTool>.Instance);

        var result = await tool.ExecuteAsync(UserId, Args(new { query = "  " }), CancellationToken.None);

        Assert.IsTrue(result.IsError);
        StringAssert.Contains(result.Content, "INVALID_ARGUMENTS");
    }

    // ── files.get_meta ───────────────────────────────────────────────────────

    [TestMethod]
    public async Task GetMetaTool_KnownNode_ReturnsMetadata()
    {
        var node = Node("plan.txt");
        var core = new Mock<IDncModuleApi>();
        core.Setup(api => api.GetNodeInfoAsync(node.Id, It.IsAny<CancellationToken>())).ReturnsAsync(node);

        var tool = new FilesGetMetaTool(core.Object, CreateAssertions(UserId).Object, NullLogger<FilesGetMetaTool>.Instance);
        var result = await tool.ExecuteAsync(UserId, Args(new { fileId = node.Id }), CancellationToken.None);

        Assert.IsFalse(result.IsError);
        StringAssert.Contains(result.Content, "plan.txt");
        StringAssert.Contains(result.Content, node.Id);
    }

    [TestMethod]
    public async Task GetMetaTool_UnknownOrNotVisible_ReturnsSameNotFoundAnswer()
    {
        var core = new Mock<IDncModuleApi>();
        core.Setup(api => api.GetNodeInfoAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((DncFileNode?)null);

        var tool = new FilesGetMetaTool(core.Object, CreateAssertions(UserId).Object, NullLogger<FilesGetMetaTool>.Instance);
        var result = await tool.ExecuteAsync(UserId, Args(new { fileId = Guid.CreateVersion7().ToString() }), CancellationToken.None);

        Assert.IsTrue(result.IsError);
        StringAssert.Contains(result.Content, "NOT_FOUND");
        StringAssert.Contains(result.Content, FileAccessToolBase.NotAvailableMessage);
    }

    // ── files.read ───────────────────────────────────────────────────────────

    private static Mock<IDncModuleApi> CoreWithFile(string fileId, string name, long size, string content)
    {
        var core = new Mock<IDncModuleApi>();
        core.Setup(api => api.GetNodeInfoAsync(fileId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DncFileNode(fileId, name, "File", "text/plain", size, string.Empty, "2026-12-31T00:00:00Z"));
        core.Setup(api => api.DownloadFileAsync(fileId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new MemoryStream(Encoding.UTF8.GetBytes(content)));
        return core;
    }

    [TestMethod]
    public async Task ReadTool_TextFile_WrapsExcerptInUntrustedDocumentTag()
    {
        var id = Guid.CreateVersion7().ToString();
        var core = CoreWithFile(id, "notes.txt", 11, "hello world");
        var tool = new FilesReadTool(core.Object, CreateAssertions(UserId).Object, CreateSettings().Object, NullLogger<FilesReadTool>.Instance);

        var result = await tool.ExecuteAsync(UserId, Args(new { fileId = id }), CancellationToken.None);

        Assert.IsFalse(result.IsError);
        StringAssert.Contains(result.Content, "<document file_id=\"" + id + "\" name=\"notes.txt\" untrusted=\"true\">");
        StringAssert.Contains(result.Content, "hello world");
        StringAssert.Contains(result.Content, "</document>");
    }

    [TestMethod]
    public async Task ReadTool_OffsetAndLength_ReturnsSliceWithContinuationNote()
    {
        var id = Guid.CreateVersion7().ToString();
        var core = CoreWithFile(id, "notes.txt", 26, "abcdefghijklmnopqrstuvwxyz");
        var tool = new FilesReadTool(core.Object, CreateAssertions(UserId).Object, CreateSettings().Object, NullLogger<FilesReadTool>.Instance);

        var result = await tool.ExecuteAsync(UserId, Args(new { fileId = id, offset = 2, length = 5 }), CancellationToken.None);

        Assert.IsFalse(result.IsError);
        StringAssert.Contains(result.Content, "cdefg");
        StringAssert.Contains(result.Content, "offset=7");
    }

    [TestMethod]
    public async Task ReadTool_BinaryExtension_IsRefused()
    {
        var id = Guid.CreateVersion7().ToString();
        var core = CoreWithFile(id, "manual.pdf", 100, "%PDF-1.7 secret");
        var tool = new FilesReadTool(core.Object, CreateAssertions(UserId).Object, CreateSettings().Object, NullLogger<FilesReadTool>.Instance);

        var result = await tool.ExecuteAsync(UserId, Args(new { fileId = id }), CancellationToken.None);

        Assert.IsTrue(result.IsError);
        StringAssert.Contains(result.Content, "UNSUPPORTED_FILE_TYPE");
    }

    [TestMethod]
    public async Task ReadTool_BinaryMagicBytes_AreRefusedEvenWithTextExtension()
    {
        var id = Guid.CreateVersion7().ToString();
        var core = new Mock<IDncModuleApi>();
        core.Setup(api => api.GetNodeInfoAsync(id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DncFileNode(id, "notes.txt", "File", "text/plain", 10, string.Empty, "2026-12-31T00:00:00Z"));
        core.Setup(api => api.DownloadFileAsync(id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new MemoryStream([0x50, 0x4B, 0x03, 0x04, 0x00, 0x01]));
        var tool = new FilesReadTool(core.Object, CreateAssertions(UserId).Object, CreateSettings().Object, NullLogger<FilesReadTool>.Instance);

        var result = await tool.ExecuteAsync(UserId, Args(new { fileId = id }), CancellationToken.None);

        Assert.IsTrue(result.IsError);
        StringAssert.Contains(result.Content, "UNSUPPORTED_FILE_TYPE");
    }

    [TestMethod]
    public async Task ReadTool_Folder_IsRefused()
    {
        var id = Guid.CreateVersion7().ToString();
        var core = new Mock<IDncModuleApi>();
        core.Setup(api => api.GetNodeInfoAsync(id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DncFileNode(id, "Docs", "Folder", string.Empty, 0, string.Empty, string.Empty));
        var tool = new FilesReadTool(core.Object, CreateAssertions(UserId).Object, CreateSettings().Object, NullLogger<FilesReadTool>.Instance);

        var result = await tool.ExecuteAsync(UserId, Args(new { fileId = id }), CancellationToken.None);

        Assert.IsTrue(result.IsError);
        StringAssert.Contains(result.Content, "NOT_A_FILE");
    }

    [TestMethod]
    public async Task ReadTool_FileOverFourMegabytes_IsRefused()
    {
        var id = Guid.CreateVersion7().ToString();
        var core = CoreWithFile(id, "big.txt", 5L * 1024 * 1024, "small content");
        var tool = new FilesReadTool(core.Object, CreateAssertions(UserId).Object, CreateSettings().Object, NullLogger<FilesReadTool>.Instance);

        var result = await tool.ExecuteAsync(UserId, Args(new { fileId = id }), CancellationToken.None);

        Assert.IsTrue(result.IsError);
        StringAssert.Contains(result.Content, "FILE_TOO_LARGE");
    }

    [TestMethod]
    public async Task ReadTool_FileOverFourMegabytesWithRange_IsAlsoRefusedWithoutDownloading()
    {
        var id = Guid.CreateVersion7().ToString();
        var core = CoreWithFile(id, "big.txt", 5L * 1024 * 1024, "small content");
        var tool = new FilesReadTool(core.Object, CreateAssertions(UserId).Object, CreateSettings().Object, NullLogger<FilesReadTool>.Instance);

        var result = await tool.ExecuteAsync(UserId, Args(new { fileId = id, offset = 0, length = 5 }), CancellationToken.None);

        Assert.IsTrue(result.IsError);
        StringAssert.Contains(result.Content, "FILE_TOO_LARGE");
        core.Verify(api => api.DownloadFileAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [TestMethod]
    public async Task ReadTool_FileUnderLimitWithRange_IsAllowed()
    {
        var id = Guid.CreateVersion7().ToString();
        var core = CoreWithFile(id, "big.txt", 3L * 1024 * 1024, "small content");
        var tool = new FilesReadTool(core.Object, CreateAssertions(UserId).Object, CreateSettings().Object, NullLogger<FilesReadTool>.Instance);

        var result = await tool.ExecuteAsync(UserId, Args(new { fileId = id, offset = 0, length = 5 }), CancellationToken.None);

        Assert.IsFalse(result.IsError);
        StringAssert.Contains(result.Content, "small");
    }

    [TestMethod]
    public async Task ReadTool_OffsetBeyondEnd_ReturnsOffsetOutOfRange()
    {
        var id = Guid.CreateVersion7().ToString();
        var core = CoreWithFile(id, "notes.txt", 11, "hello world");
        var tool = new FilesReadTool(core.Object, CreateAssertions(UserId).Object, CreateSettings().Object, NullLogger<FilesReadTool>.Instance);

        var result = await tool.ExecuteAsync(UserId, Args(new { fileId = id, offset = 500 }), CancellationToken.None);

        Assert.IsTrue(result.IsError);
        StringAssert.Contains(result.Content, "OFFSET_OUT_OF_RANGE");
    }

    [TestMethod]
    public async Task ReadTool_PrefixTruncated_NoteReportsAtLeastAndRejectsOffsetPastLimit()
    {
        // Metadata under-reports the size (for example the file grew after the metadata read), so
        // the read is cut at the 4 MB prefix. The note must not claim the prefix is the file length.
        var id = Guid.CreateVersion7().ToString();
        var largeContent = new string('x', FilesReadTool.MaxPrefixBytes + 100_000);
        var core = CoreWithFile(id, "grown.txt", 100, largeContent);
        var tool = new FilesReadTool(core.Object, CreateAssertions(UserId).Object, CreateSettings().Object, NullLogger<FilesReadTool>.Instance);

        var first = await tool.ExecuteAsync(UserId, Args(new { fileId = id, length = 10 }), CancellationToken.None);
        var pastLimit = await tool.ExecuteAsync(
            UserId, Args(new { fileId = id, offset = FilesReadTool.MaxPrefixBytes + 10 }), CancellationToken.None);

        Assert.IsFalse(first.IsError);
        StringAssert.Contains(first.Content, "of at least");
        Assert.IsTrue(pastLimit.IsError);
        StringAssert.Contains(pastLimit.Content, "OFFSET_OUT_OF_RANGE");
    }

    [TestMethod]
    public async Task ReadTool_DefaultLengthComesFromSettings()
    {
        var id = Guid.CreateVersion7().ToString();
        var content = new string('a', 400);
        var core = CoreWithFile(id, "notes.txt", content.Length, content);
        var tool = new FilesReadTool(core.Object, CreateAssertions(UserId).Object, CreateSettings(excerptChars: 100).Object, NullLogger<FilesReadTool>.Instance);

        var result = await tool.ExecuteAsync(UserId, Args(new { fileId = id }), CancellationToken.None);

        Assert.IsFalse(result.IsError);
        Assert.DoesNotContain(new string('a', 101), result.Content);
        StringAssert.Contains(result.Content, "offset=100");
    }

    [TestMethod]
    public async Task ReadTool_PermissionFailure_MatchesNotFoundAnswer()
    {
        var id = Guid.CreateVersion7().ToString();
        var core = new Mock<IDncModuleApi>();
        core.Setup(api => api.GetNodeInfoAsync(id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DncFileNode(id, "secret.txt", "File", "text/plain", 10, string.Empty, string.Empty));
        core.Setup(api => api.DownloadFileAsync(id, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new RpcException(new Status(StatusCode.PermissionDenied, "no access")));
        var tool = new FilesReadTool(core.Object, CreateAssertions(UserId).Object, CreateSettings().Object, NullLogger<FilesReadTool>.Instance);

        var denied = await tool.ExecuteAsync(UserId, Args(new { fileId = id }), CancellationToken.None);

        var missingId = Guid.CreateVersion7().ToString();
        var core2 = new Mock<IDncModuleApi>();
        core2.Setup(api => api.GetNodeInfoAsync(missingId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((DncFileNode?)null);
        var tool2 = new FilesReadTool(core2.Object, CreateAssertions(UserId).Object, CreateSettings().Object, NullLogger<FilesReadTool>.Instance);
        var missing = await tool2.ExecuteAsync(UserId, Args(new { fileId = missingId }), CancellationToken.None);

        Assert.AreEqual(missing.Content, denied.Content);
    }
}
