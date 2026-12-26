using DotNetCloud.Core.Capabilities;
using DotNetCloud.Core.DTOs.Search;
using DotNetCloud.Core.Modules;
using DotNetCloud.Core.Search;
using DotNetCloud.Core.Search.Services;
using DotNetCloud.Core.Server.Grpc.ModuleAccess;
using DotNetCloud.Core.Server.ModuleLoading;
using DotNetCloud.Core.Server.Services;
using DotNetCloud.Core.Server.Tests.Consent;
using DotNetCloud.Core.Services.ModuleApis;
using Grpc.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace DotNetCloud.Core.Server.Tests.Services;

/// <summary>
/// Tests for the content-read half of <see cref="ModuleFileAccessService"/>: document text
/// extraction, spreadsheet ranges and content search. Every call is gated by <c>files:read</c>
/// consent and stays bounded.
/// </summary>
[TestClass]
public class ModuleFileAccessContentTests
{
    private const string ModuleId = "dotnetcloud.ai";

    private static readonly Guid UserId = Guid.CreateVersion7();
    private static readonly Guid NodeId = Guid.CreateVersion7();

    // ── ExtractTextAsync ────────────────────────────────────

    [TestMethod]
    public async Task ExtractTextAsync_WithoutFilesReadConsent_ThrowsConsentRequiredAndDoesNotCallFiles()
    {
        var files = new Mock<IFilesApiClient>(MockBehavior.Strict);
        var service = CreateService(files, grantedScopes: []);

        var ex = await Assert.ThrowsExactlyAsync<RpcException>(
            () => service.ExtractTextAsync(ModuleId, UserId, NodeId, 0, 0, CancellationToken.None));

        Assert.AreEqual(StatusCode.PermissionDenied, ex.StatusCode);
        Assert.AreEqual("MODULE_CONSENT_REQUIRED", ex.Trailers.GetValue("error-code"));
        files.VerifyNoOtherCalls();
    }

    [TestMethod]
    public async Task ExtractTextAsync_SlicesTextAndReportsTotals()
    {
        var files = FileWithContent("0123456789");
        var extraction = new Mock<IExtractionService>();
        extraction
            .Setup(e => e.ExtractAsync(It.IsAny<byte[]>(), "application/pdf", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ExtractedContent
            {
                Text = "0123456789",
                Metadata = new Dictionary<string, string> { ["pageCount"] = "3" }
            });
        var service = CreateService(files, [ModuleScopes.FilesRead], extraction);

        var result = await service.ExtractTextAsync(ModuleId, UserId, NodeId, offset: 3, maxChars: 4, CancellationToken.None);

        Assert.AreEqual(FilesAccessStatus.Success, result.Status);
        Assert.IsTrue(result.Success);
        Assert.AreEqual("3456", result.Text);
        Assert.AreEqual(10, result.TotalChars);
        Assert.IsTrue(result.Truncated);
        Assert.AreEqual("application/pdf", result.MimeType);
        Assert.AreEqual("3", result.Metadata["pageCount"]);
    }

    [TestMethod]
    public async Task ExtractTextAsync_RequestedMaxCharsOverCap_SlicesAt32000()
    {
        var files = FileWithContent("x");
        var extraction = new Mock<IExtractionService>();
        extraction
            .Setup(e => e.ExtractAsync(It.IsAny<byte[]>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ExtractedContent { Text = new string('a', 40_000) });
        var service = CreateService(files, [ModuleScopes.FilesRead], extraction);

        var result = await service.ExtractTextAsync(ModuleId, UserId, NodeId, 0, 999_999, CancellationToken.None);

        Assert.AreEqual(ModuleFileAccessService.MaxExtractChars, result.Text.Length);
        Assert.IsTrue(result.Truncated);
    }

    [TestMethod]
    public async Task ExtractTextAsync_FileLargerThan10Mb_FailsWithoutDownloading()
    {
        var files = new Mock<IFilesApiClient>();
        files
            .Setup(c => c.GetNodeAsync(UserId, NodeId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new FileNodeResult
            {
                Status = FilesAccessStatus.Success,
                Node = new FileNodeInfo
                {
                    Id = NodeId,
                    Name = "huge.pdf",
                    NodeType = "File",
                    MimeType = "application/pdf",
                    Size = ModuleFileAccessService.MaxExtractBytes + 1
                }
            });
        var service = CreateService(files, [ModuleScopes.FilesRead]);

        var result = await service.ExtractTextAsync(ModuleId, UserId, NodeId, 0, 0, CancellationToken.None);

        Assert.AreEqual(FilesAccessStatus.Failed, result.Status);
        StringAssert.Contains(result.ErrorMessage, "10 MB");
        files.Verify(c => c.OpenReadAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [TestMethod]
    public async Task ExtractTextAsync_Folder_Fails()
    {
        var files = new Mock<IFilesApiClient>();
        files
            .Setup(c => c.GetNodeAsync(UserId, NodeId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new FileNodeResult
            {
                Status = FilesAccessStatus.Success,
                Node = new FileNodeInfo { Id = NodeId, Name = "Docs", NodeType = "Folder" }
            });
        var service = CreateService(files, [ModuleScopes.FilesRead]);

        var result = await service.ExtractTextAsync(ModuleId, UserId, NodeId, 0, 0, CancellationToken.None);

        Assert.AreEqual(FilesAccessStatus.Failed, result.Status);
        StringAssert.Contains(result.ErrorMessage, "Only files");
    }

    [TestMethod]
    public async Task ExtractTextAsync_UnknownNode_ReturnsNotFound()
    {
        var files = new Mock<IFilesApiClient>();
        files
            .Setup(c => c.GetNodeAsync(UserId, NodeId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new FileNodeResult { Status = FilesAccessStatus.NotFound });
        var service = CreateService(files, [ModuleScopes.FilesRead]);

        var result = await service.ExtractTextAsync(ModuleId, UserId, NodeId, 0, 0, CancellationToken.None);

        Assert.AreEqual(FilesAccessStatus.NotFound, result.Status);
        Assert.IsFalse(result.Success);
    }

    [TestMethod]
    public async Task ExtractTextAsync_NoExtractorForType_Fails()
    {
        var files = FileWithContent("bytes", mimeType: "application/octet-stream");
        var extraction = new Mock<IExtractionService>();
        extraction
            .Setup(e => e.ExtractAsync(It.IsAny<byte[]>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ExtractedContent?)null);
        var service = CreateService(files, [ModuleScopes.FilesRead], extraction);

        var result = await service.ExtractTextAsync(ModuleId, UserId, NodeId, 0, 0, CancellationToken.None);

        Assert.AreEqual(FilesAccessStatus.Failed, result.Status);
        Assert.IsFalse(result.Success);
        StringAssert.Contains(result.ErrorMessage, "No extractor");
    }

    // ── ExtractSheetAsync ───────────────────────────────────

    [TestMethod]
    public async Task ExtractSheetAsync_ForwardsRangeAndReturnsRows()
    {
        string? capturedSheet = null;
        var capturedFrom = 0;
        var capturedMaxRows = 0;
        var capturedMaxColumns = 0;
        var files = FileWithContent("xlsx", mimeType: "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");
        var extraction = new Mock<IExtractionService>();
        extraction
            .Setup(e => e.ExtractSheetAsync(
                It.IsAny<byte[]>(), It.IsAny<string>(), It.IsAny<string?>(),
                It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .Callback<byte[], string, string?, int, int, int, CancellationToken>(
                (_, _, sheet, fromRow, maxRows, maxColumns, _) =>
                {
                    capturedSheet = sheet;
                    capturedFrom = fromRow;
                    capturedMaxRows = maxRows;
                    capturedMaxColumns = maxColumns;
                })
            .ReturnsAsync(new ExtractedSheet
            {
                SheetNames = ["2025", "Summary"],
                SheetName = "2025",
                Rows =
                [
                    new ExtractedSheetRow(1, ["Date", "Amount"]),
                    new ExtractedSheetRow(2, ["2025-01-01", "42.50"])
                ],
                TotalRows = 10
            });
        var service = CreateService(files, [ModuleScopes.FilesRead], extraction);

        var result = await service.ExtractSheetAsync(
            ModuleId, UserId, NodeId, sheetName: " ", fromRow: 0, maxRows: 2, maxColumns: 0, CancellationToken.None);

        Assert.AreEqual(FilesAccessStatus.Success, result.Status);
        Assert.IsTrue(result.Success);
        Assert.AreEqual("2025", result.SheetName);
        Assert.HasCount(2, result.Rows);
        Assert.HasCount(2, result.Rows[1].Cells);
        Assert.AreEqual(10, result.TotalRows);
        Assert.IsNull(capturedSheet, "A blank sheet name must read the first sheet.");
        Assert.AreEqual(1, capturedFrom, "fromRow must be clamped to 1.");
        Assert.AreEqual(2, capturedMaxRows);
        Assert.AreEqual(30, capturedMaxColumns);
    }

    [TestMethod]
    public async Task ExtractSheetAsync_NotASpreadsheet_Fails()
    {
        var files = FileWithContent("plain", mimeType: "text/plain");
        var extraction = new Mock<IExtractionService>();
        extraction
            .Setup(e => e.ExtractSheetAsync(
                It.IsAny<byte[]>(), It.IsAny<string>(), It.IsAny<string?>(),
                It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((ExtractedSheet?)null);
        var service = CreateService(files, [ModuleScopes.FilesRead], extraction);

        var result = await service.ExtractSheetAsync(ModuleId, UserId, NodeId, null, 1, 10, 5, CancellationToken.None);

        Assert.AreEqual(FilesAccessStatus.Failed, result.Status);
        StringAssert.Contains(result.ErrorMessage, "spreadsheet");
    }

    [TestMethod]
    public async Task ExtractSheetAsync_WithoutFilesReadConsent_ThrowsConsentRequired()
    {
        var files = new Mock<IFilesApiClient>(MockBehavior.Strict);
        var service = CreateService(files, grantedScopes: []);

        var ex = await Assert.ThrowsExactlyAsync<RpcException>(
            () => service.ExtractSheetAsync(ModuleId, UserId, NodeId, null, 1, 10, 5, CancellationToken.None));

        Assert.AreEqual(StatusCode.PermissionDenied, ex.StatusCode);
        files.VerifyNoOtherCalls();
    }

    // ── SearchContentAsync ──────────────────────────────────

    [TestMethod]
    public async Task SearchContentAsync_RunsFilesScopedSearchAndMapsHits()
    {
        SearchQuery? captured = null;
        var provider = new Mock<ISearchProvider>();
        provider
            .Setup(p => p.SearchAsync(It.IsAny<SearchQuery>(), It.IsAny<CancellationToken>()))
            .Callback<SearchQuery, CancellationToken>((q, _) => captured = q)
            .ReturnsAsync(new SearchResultDto
            {
                TotalCount = 3,
                Page = 1,
                PageSize = 10,
                Items =
                [
                    new SearchResultItem
                    {
                        ModuleId = "files",
                        EntityId = NodeId.ToString("D"),
                        EntityType = "FileNode",
                        Title = "budget.xlsx",
                        Snippet = "invoice total",
                        RelevanceScore = 0.9,
                        UpdatedAt = DateTimeOffset.UtcNow,
                        Metadata = new Dictionary<string, string>
                        {
                            ["Path"] = "/Finance",
                            ["MimeType"] = "application/vnd.ms-excel"
                        }
                    }
                ]
            });
        var groupId = Guid.CreateVersion7();
        var groups = new Mock<IGroupDirectory>();
        groups
            .Setup(g => g.GetGroupsForUserAsync(UserId, It.IsAny<CancellationToken>()))
            .ReturnsAsync([new GroupInfo
            {
                Id = groupId,
                OrganizationId = Guid.CreateVersion7(),
                Name = "Finance",
                CreatedAt = DateTime.UtcNow
            }]);
        var service = CreateService(new Mock<IFilesApiClient>(), [ModuleScopes.FilesRead], searchProvider: provider, groups: groups);

        var result = await service.SearchContentAsync(ModuleId, UserId, "invoice", 1, 50, CancellationToken.None);

        Assert.AreEqual(FilesAccessStatus.Success, result.Status);
        Assert.AreEqual(3, result.Total);
        Assert.HasCount(1, result.Hits);
        Assert.AreEqual(NodeId.ToString("D"), result.Hits[0].NodeId);
        Assert.AreEqual("budget.xlsx", result.Hits[0].Name);
        Assert.AreEqual("/Finance", result.Hits[0].PathHint);
        Assert.AreEqual("invoice total", result.Hits[0].Snippet);
        Assert.AreEqual(0.9, result.Hits[0].Score);
        Assert.AreEqual("application/vnd.ms-excel", result.Hits[0].MimeType);
        Assert.IsNotNull(captured);
        Assert.AreEqual("files", captured.ModuleFilter);
        Assert.AreEqual(UserId, captured.UserId);
        CollectionAssert.AreEqual(new[] { groupId }, captured.GroupIds.ToArray());
        Assert.AreEqual(ModuleFileAccessService.MaxSearchPageSize, captured.PageSize, "Page size must be capped at 10.");
    }

    [TestMethod]
    public async Task SearchContentAsync_EmptyQuery_FailsWithoutSearching()
    {
        var provider = new Mock<ISearchProvider>(MockBehavior.Strict);
        var service = CreateService(new Mock<IFilesApiClient>(), [ModuleScopes.FilesRead], searchProvider: provider);

        var result = await service.SearchContentAsync(ModuleId, UserId, "   ", 1, 10, CancellationToken.None);

        Assert.AreEqual(FilesAccessStatus.Failed, result.Status);
        StringAssert.Contains(result.ErrorMessage, "query");
        provider.VerifyNoOtherCalls();
    }

    [TestMethod]
    public async Task SearchContentAsync_LongQuery_TruncatedTo256Chars()
    {
        SearchQuery? captured = null;
        var provider = new Mock<ISearchProvider>();
        provider
            .Setup(p => p.SearchAsync(It.IsAny<SearchQuery>(), It.IsAny<CancellationToken>()))
            .Callback<SearchQuery, CancellationToken>((q, _) => captured = q)
            .ReturnsAsync(new SearchResultDto
            {
                TotalCount = 0,
                Page = 1,
                PageSize = 10,
                Items = []
            });
        var service = CreateService(new Mock<IFilesApiClient>(), [ModuleScopes.FilesRead], searchProvider: provider);

        await service.SearchContentAsync(ModuleId, UserId, new string('q', 500), 1, 10, CancellationToken.None);

        Assert.IsNotNull(captured);
        Assert.AreEqual(ModuleFileAccessService.MaxSearchQueryChars, captured.QueryText.Length);
    }

    [TestMethod]
    public async Task SearchContentAsync_WithoutFilesReadConsent_ThrowsConsentRequired()
    {
        var service = CreateService(new Mock<IFilesApiClient>(), grantedScopes: []);

        var ex = await Assert.ThrowsExactlyAsync<RpcException>(
            () => service.SearchContentAsync(ModuleId, UserId, "invoice", 1, 10, CancellationToken.None));

        Assert.AreEqual(StatusCode.PermissionDenied, ex.StatusCode);
    }

    // ── harness ─────────────────────────────────────────────

    private static Mock<IFilesApiClient> FileWithContent(
        string content,
        string mimeType = "application/pdf")
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes(content);
        var files = new Mock<IFilesApiClient>();
        files
            .Setup(c => c.GetNodeAsync(UserId, NodeId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new FileNodeResult
            {
                Status = FilesAccessStatus.Success,
                Node = new FileNodeInfo
                {
                    Id = NodeId,
                    Name = "document.pdf",
                    NodeType = "File",
                    MimeType = mimeType,
                    Size = bytes.Length
                }
            });
        files
            .Setup(c => c.OpenReadAsync(UserId, NodeId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid _, Guid _, CancellationToken _) => new FileReadResult
            {
                Status = FilesAccessStatus.Success,
                Content = new MemoryStream(bytes)
            });
        return files;
    }

    private static ModuleFileAccessService CreateService(
        Mock<IFilesApiClient> files,
        IReadOnlyList<string> grantedScopes,
        Mock<IExtractionService>? extraction = null,
        Mock<ISearchProvider>? searchProvider = null,
        Mock<IGroupDirectory>? groups = null)
    {
        var services = new ServiceCollection();
        services.AddScoped(_ => files.Object);
        if (extraction is not null)
        {
            services.AddScoped(_ => extraction.Object);
        }

        if (searchProvider is not null)
        {
            services.AddScoped<ISearchProvider>(_ => searchProvider.Object);
            services.AddScoped(_ => new SearchQueryService(
                searchProvider.Object, NullLogger<SearchQueryService>.Instance));
        }

        if (groups is not null)
        {
            services.AddScoped(_ => groups.Object);
        }

        var provider = services.BuildServiceProvider();

        var manifests = new ModuleManifestRegistry();
        manifests.Record(ModuleId, new ModuleManifestData
        {
            Id = ModuleId,
            Name = "AI",
            Version = "2.2.0",
            ManifestVersion = 2,
            UserConsentScopes = [ModuleScopes.FilesRead, ModuleScopes.FilesWrite],
        });

        var policy = ConsentTestDoubles.Policy(
            manifests,
            new ConsentTestDoubles.GrantingConsentService(grantedScopes));

        return new ModuleFileAccessService(
            provider.GetRequiredService<IServiceScopeFactory>(),
            policy,
            manifests,
            NullLogger<ModuleFileAccessService>.Instance);
    }
}
