using DotNetCloud.Modules.Files.Data;
using DotNetCloud.Modules.Files.Models;
using Microsoft.EntityFrameworkCore;

namespace DotNetCloud.Modules.Files.Tests.Data;

/// <summary>
/// The filtered unique indexes must use the predicate syntax of the configured provider: T-SQL has
/// no boolean literal, so the PostgreSQL text failed to create the Files schema on SQL Server.
/// </summary>
[TestClass]
public class FilesDbContextProviderFilterTests
{
    [TestMethod]
    public void OnModelCreating_WithSqlServer_UsesTsqlPredicates()
    {
        var options = new DbContextOptionsBuilder<FilesDbContext>()
            .UseSqlServer("Server=localhost;Database=filter-test;Trusted_Connection=True;TrustServerCertificate=True")
            .Options;

        using var db = new FilesDbContext(options);

        var filters = db.Model.FindEntityType(typeof(FileNode))!.GetIndexes()
            .Where(i => i.GetDatabaseName() is "uq_file_nodes_parent_name_active" or "uq_file_nodes_root_name_active" or "uq_file_nodes_owner_module_external_active")
            .Select(i => i.GetFilter())
            .ToList();

        Assert.AreEqual(3, filters.Count);
        foreach (var filter in filters)
        {
            StringAssert.Contains(filter, "[IsDeleted] = 0");
            Assert.IsFalse(filter!.Contains("false", StringComparison.OrdinalIgnoreCase));
        }
    }

    [TestMethod]
    public void OnModelCreating_WithNpgsql_UsesBooleanPredicates()
    {
        var options = new DbContextOptionsBuilder<FilesDbContext>()
            .UseNpgsql("Host=localhost;Database=filter-test;Username=test;Password=test")
            .Options;

        using var db = new FilesDbContext(options);

        var filters = db.Model.FindEntityType(typeof(FileNode))!.GetIndexes()
            .Where(i => i.GetDatabaseName() is "uq_file_nodes_parent_name_active" or "uq_file_nodes_root_name_active" or "uq_file_nodes_owner_module_external_active")
            .Select(i => i.GetFilter())
            .ToList();

        Assert.AreEqual(3, filters.Count);
        foreach (var filter in filters)
        {
            StringAssert.Contains(filter, "= false");
        }
    }
}
