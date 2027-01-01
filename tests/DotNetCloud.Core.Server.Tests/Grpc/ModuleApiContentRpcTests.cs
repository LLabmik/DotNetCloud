using System.Text.Json;
using Api = DotNetCloud.Core.Grpc.ModuleApi.V1;
using DotNetCloud.Core.Authorization;
using DotNetCloud.Core.Capabilities;
using DotNetCloud.Core.DTOs.Search;
using DotNetCloud.Core.Modules;
using DotNetCloud.Core.Search;
using DotNetCloud.Core.Search.Services;
using DotNetCloud.Core.Server.Grpc.ModuleAccess;
using DotNetCloud.Core.Server.Grpc.Services;
using DotNetCloud.Core.Server.ModuleLoading;
using DotNetCloud.Core.Server.Services;
using DotNetCloud.Core.Server.Tests.Consent;
using DotNetCloud.Core.Server.Tests.Services;
using DotNetCloud.Core.Services.ModuleApis;
using Grpc.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace DotNetCloud.Core.Server.Tests.Grpc;

/// <summary>
/// Tests for the content RPCs on the canonical module API: <c>ExtractFileText</c>, <c>ExtractSheet</c>
/// and <c>SearchContent</c>. The acting user comes from the verified assertion, the request maps
/// onto the brokered file access service, and the response carries the bounded result.
/// </summary>
[TestClass]
public class ModuleApiContentRpcTests
{
    private const string ModuleId = "dotnetcloud.ai";
    private static readonly Guid UserId = Guid.CreateVersion7();
    private static readonly Guid NodeId = Guid.CreateVersion7();
    private const string XlsxMime = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";

    private static TestServerCallContext UserContext(string method)
    {
        var context = new TestServerCallContext(method, []);
        context.UserState["ModuleId"] = ModuleId;
        context.UserState["CallerContext"] = new CallerContext(UserId, [], CallerType.User);
        return context;
    }

    [TestMethod]
    public async Task ExtractFileText_InvalidNodeId_ThrowsInvalidArgument()
    {
        var harness = new Harness();

        var ex = await Assert.ThrowsExactlyAsync<RpcException>(
            () => harness.Service.ExtractFileText(
                new Api.ExtractFileTextRequest { NodeId = "not-a-guid" },
                UserContext("/dotnetcloud.moduleapi.v1.ModuleApi/ExtractFileText")));

        Assert.AreEqual(StatusCode.InvalidArgument, ex.StatusCode);
    }

    [TestMethod]
    public async Task ExtractFileText_MapsTextSliceAndMetadata()
    {
        var harness = new Harness();
        harness.Node("report.pdf", "application/pdf", 200);
        harness.Extraction
            .Setup(e => e.ExtractAsync(It.IsAny<byte[]>(), "application/pdf", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ExtractedContent
            {
                Text = "0123456789",
                Metadata = new Dictionary<string, string> { ["pageCount"] = "12" }
            });

        var response = await harness.Service.ExtractFileText(
            new Api.ExtractFileTextRequest { NodeId = NodeId.ToString("D"), Offset = 2, MaxChars = 4 },
            UserContext("/dotnetcloud.moduleapi.v1.ModuleApi/ExtractFileText"));

        Assert.IsTrue(response.Found);
        Assert.IsTrue(response.Success);
        Assert.AreEqual("2345", response.Text);
        Assert.AreEqual(10, response.TotalChars);
        Assert.IsTrue(response.Truncated);
        Assert.AreEqual("application/pdf", response.MimeType);
        using var metadata = JsonDocument.Parse(response.Metadata);
        Assert.AreEqual("12", metadata.RootElement.GetProperty("pageCount").GetString());
        harness.Files.Verify(
            c => c.GetNodeAsync(UserId, NodeId, It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [TestMethod]
    public async Task ExtractFileText_NodeNotFound_ReturnsFoundFalseWithoutExtracting()
    {
        var harness = new Harness();
        harness.Files
            .Setup(c => c.GetNodeAsync(UserId, NodeId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new FileNodeResult { Status = FilesAccessStatus.NotFound });

        var response = await harness.Service.ExtractFileText(
            new Api.ExtractFileTextRequest { NodeId = NodeId.ToString("D") },
            UserContext("/dotnetcloud.moduleapi.v1.ModuleApi/ExtractFileText"));

        Assert.IsFalse(response.Found);
        Assert.IsFalse(response.Success);
        harness.Extraction.Verify(
            e => e.ExtractAsync(It.IsAny<byte[]>(), It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [TestMethod]
    public async Task ExtractFileText_WithoutActingUser_ThrowsUnauthenticated()
    {
        var harness = new Harness();
        var context = UserContext("/dotnetcloud.moduleapi.v1.ModuleApi/ExtractFileText");
        context.UserState["CallerContext"] = CallerContext.CreateSystemContext();

        var ex = await Assert.ThrowsExactlyAsync<RpcException>(
            () => harness.Service.ExtractFileText(
                new Api.ExtractFileTextRequest { NodeId = NodeId.ToString("D") },
                context));

        Assert.AreEqual(StatusCode.Unauthenticated, ex.StatusCode);
    }

    [TestMethod]
    public async Task ExtractSheet_MapsSheetNamesAndRows()
    {
        var harness = new Harness();
        harness.Node("Checkbook.ods", XlsxMime, 200);
        harness.Extraction
            .Setup(e => e.ExtractSheetAsync(
                It.IsAny<byte[]>(), XlsxMime, "2025", 2, 5, 10, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ExtractedSheet
            {
                SheetNames = ["2025", "Summary"],
                SheetName = "2025",
                Rows =
                [
                    new ExtractedSheetRow(2, ["2025-01-01", "42.50"]),
                    new ExtractedSheetRow(3, ["2025-01-02", "10.00"])
                ],
                TotalRows = 40
            });

        var response = await harness.Service.ExtractSheet(
            new Api.ExtractSheetRequest
            {
                NodeId = NodeId.ToString("D"),
                Sheet = "2025",
                FromRow = 2,
                MaxRows = 5,
                MaxColumns = 10
            },
            UserContext("/dotnetcloud.moduleapi.v1.ModuleApi/ExtractSheet"));

        Assert.IsTrue(response.Found);
        Assert.IsTrue(response.Success);
        Assert.AreEqual("2025", response.SheetName);
        Assert.AreEqual(40, response.TotalRows);
        CollectionAssert.AreEqual(new[] { "2025", "Summary" }, response.SheetNames.ToArray());
        Assert.HasCount(2, response.Rows);
        Assert.AreEqual(2, response.Rows[0].RowNumber);
        CollectionAssert.AreEqual(new[] { "2025-01-01", "42.50" }, response.Rows[0].Cells.ToArray());
        Assert.AreEqual(XlsxMime, response.MimeType);
    }

    [TestMethod]
    public async Task ExtractSheet_InvalidNodeId_ThrowsInvalidArgument()
    {
        var harness = new Harness();

        var ex = await Assert.ThrowsExactlyAsync<RpcException>(
            () => harness.Service.ExtractSheet(
                new Api.ExtractSheetRequest { NodeId = "bogus" },
                UserContext("/dotnetcloud.moduleapi.v1.ModuleApi/ExtractSheet")));

        Assert.AreEqual(StatusCode.InvalidArgument, ex.StatusCode);
    }

    [TestMethod]
    public async Task SearchContent_MapsHitsAndTotal()
    {
        var harness = new Harness();
        harness.SearchProvider
            .Setup(p => p.SearchAsync(It.IsAny<SearchQuery>(), It.IsAny<CancellationToken>()))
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

        var response = await harness.Service.SearchContent(
            new Api.SearchContentRequest { Query = "invoice", Page = 1, PageSize = 10 },
            UserContext("/dotnetcloud.moduleapi.v1.ModuleApi/SearchContent"));

        Assert.IsTrue(response.Success);
        Assert.AreEqual(3, response.TotalCount);
        Assert.HasCount(1, response.Items);
        Assert.AreEqual(NodeId.ToString("D"), response.Items[0].NodeId);
        Assert.AreEqual("budget.xlsx", response.Items[0].Name);
        Assert.AreEqual("/Finance", response.Items[0].PathHint);
        Assert.AreEqual("invoice total", response.Items[0].Snippet);
        Assert.AreEqual(0.9, response.Items[0].Score);
        Assert.AreEqual("application/vnd.ms-excel", response.Items[0].MimeType);
    }

    [TestMethod]
    public async Task SearchContent_EmptyQuery_ReturnsNotSuccessful()
    {
        var harness = new Harness();

        var response = await harness.Service.SearchContent(
            new Api.SearchContentRequest { Query = "   " },
            UserContext("/dotnetcloud.moduleapi.v1.ModuleApi/SearchContent"));

        Assert.IsFalse(response.Success);
        StringAssert.Contains(response.Error, "query");
        harness.SearchProvider.Verify(
            p => p.SearchAsync(It.IsAny<SearchQuery>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    private sealed class Harness
    {
        public Harness()
        {
            var services = new ServiceCollection();
            services.AddScoped(_ => Files.Object);
            services.AddScoped(_ => Extraction.Object);
            services.AddScoped<ISearchProvider>(_ => SearchProvider.Object);
            services.AddScoped(_ => new SearchQueryService(
                SearchProvider.Object,
                NullLogger<SearchQueryService>.Instance));
            var provider = services.BuildServiceProvider();

            var manifests = new ModuleManifestRegistry();
            manifests.Record(ModuleId, new ModuleManifestData
            {
                Id = ModuleId,
                Name = "AI Assistant",
                Version = "2.2.0",
                ManifestVersion = 2,
                UserConsentScopes = [ModuleScopes.FilesRead]
            });

            var policy = ConsentTestDoubles.Policy(
                manifests,
                new ConsentTestDoubles.GrantingConsentService([ModuleScopes.FilesRead]));

            var fileAccess = new ModuleFileAccessService(
                provider.GetRequiredService<IServiceScopeFactory>(),
                policy,
                manifests,
                NullLogger<ModuleFileAccessService>.Instance);

            var legacy = new Mock<CoreCapabilitiesServiceImpl>(
                NullLogger<CoreCapabilitiesServiceImpl>.Instance,
                provider,
                null!,
                null!,
                ConsentTestDoubles.NoConsent());

            Service = new ModuleApiV1Service(
                legacy.Object,
                new ModuleHealthRegistry(TimeProvider.System),
                policy,
                fileAccess,
                NullLogger<ModuleApiV1Service>.Instance);
        }

        public Mock<IFilesApiClient> Files { get; } = new();

        public Mock<IExtractionService> Extraction { get; } = new();

        public Mock<ISearchProvider> SearchProvider { get; } = new();

        public ModuleApiV1Service Service { get; }

        public void Node(string name, string mimeType, long size)
        {
            var bytes = new byte[] { 1, 2, 3 };
            Files
                .Setup(c => c.GetNodeAsync(UserId, NodeId, It.IsAny<CancellationToken>()))
                .ReturnsAsync(new FileNodeResult
                {
                    Status = FilesAccessStatus.Success,
                    Node = new FileNodeInfo
                    {
                        Id = NodeId,
                        Name = name,
                        NodeType = "File",
                        MimeType = mimeType,
                        Size = size
                    }
                });
            Files
                .Setup(c => c.OpenReadAsync(UserId, NodeId, It.IsAny<CancellationToken>()))
                .ReturnsAsync((Guid _, Guid _, CancellationToken _) => new FileReadResult
                {
                    Status = FilesAccessStatus.Success,
                    Content = new MemoryStream(bytes)
                });
        }
    }
}
