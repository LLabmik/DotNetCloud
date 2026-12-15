using DotNetCloud.Modules.Files.Data;
using DotNetCloud.Modules.Files.Data.Services;
using DotNetCloud.Modules.Files.Models;
using Microsoft.EntityFrameworkCore;

namespace DotNetCloud.Modules.Files.Tests.Services;

[TestClass]
public class ModuleOwnedFileStoreTests
{
    private const string ModuleId = "net.llabmik.whiteboard";

    private string _dbName = null!;
    private FilesDbContext _db = null!;

    [TestInitialize]
    public void Setup()
    {
        _dbName = Guid.CreateVersion7().ToString();
        _db = new FilesDbContext(new DbContextOptionsBuilder<FilesDbContext>()
            .UseInMemoryDatabase(_dbName)
            .Options);
    }

    [TestCleanup]
    public void Cleanup() => _db.Dispose();

    private FileNode AddNode(string? moduleId, string? externalId, bool isDeleted = false)
    {
        var node = new FileNode
        {
            Name = "board.whiteboard.json",
            NodeType = FileNodeType.File,
            MimeType = "application/vnd.dotnetcloud.whiteboard+json",
            OwnerId = Guid.CreateVersion7(),
            ModuleId = moduleId,
            ExternalId = externalId,
            IsDeleted = isDeleted,
        };
        _db.FileNodes.Add(node);
        _db.SaveChanges();
        return node;
    }

    [TestMethod]
    public async Task CountAsync_CountsModuleOwnedNodesIncludingDeletedTombstones()
    {
        AddNode(ModuleId, "board-1");
        AddNode(ModuleId, "board-2", isDeleted: true);
        AddNode("org.example.other", "board-3");
        AddNode(null, null);

        var store = new ModuleOwnedFileStore(_db);

        Assert.AreEqual(2, await store.CountAsync(ModuleId));
    }

    [TestMethod]
    public async Task RemoveAsync_DeletesOnlyTheTargetModulesNodes()
    {
        AddNode(ModuleId, "board-1");
        AddNode(ModuleId, "board-2", isDeleted: true);
        var other = AddNode("org.example.other", "board-3");

        var store = new ModuleOwnedFileStore(_db);
        var removed = await store.RemoveAsync(ModuleId);

        Assert.AreEqual(2, removed);
        Assert.IsFalse(_db.FileNodes.IgnoreQueryFilters().Any(node => node.ModuleId == ModuleId));
        Assert.IsTrue(_db.FileNodes.IgnoreQueryFilters().Any(node => node.Id == other.Id));
    }
}
