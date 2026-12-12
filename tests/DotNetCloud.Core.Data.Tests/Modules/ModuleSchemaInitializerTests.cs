using DotNetCloud.Core.Data.Modules;

namespace DotNetCloud.Core.Data.Tests.Modules;

/// <summary>
/// Guards the error classification that lets a module baseline a schema which already holds its
/// tables (adopted installs) instead of dying on the first replayed migration.
/// </summary>
[TestClass]
public class ModuleSchemaInitializerTests
{
    /// <summary>
    /// Only "the object is already there" means the history was missing and the schema can be
    /// baselined without replaying the migration.
    /// </summary>
    [TestMethod]
    [DataRow("42P07: relation \"EmailAccounts\" already exists", true)]
    [DataRow("There is already an object named 'Bookmarks' in the database.", true)]
    public void IsBenignCreateConflict_AlreadySatisfiedBatch_ReturnsTrue(string message, bool expected)
    {
        Assert.AreEqual(expected, ModuleSchemaInitializer.IsBenignCreateConflict(message));
    }

    /// <summary>
    /// Real failures must stay failures. In particular a duplicate-key error, a cascade-path error
    /// and a bad SET-options / filter clause mean the table was never created; treating them as
    /// benign leaves the schema incomplete and stamps the migration as applied.
    /// </summary>
    [TestMethod]
    [DataRow("23505: duplicate key value violates unique constraint \"PK_EmailAccounts\"", false)]
    [DataRow(
        "Introducing FOREIGN KEY constraint 'FK_BookmarkFolders_Bookmarks_BookmarkId' on table 'BookmarkFolders' " +
        "may cause cycles or multiple cascade paths.",
        false)]
    [DataRow(
        "INSERT failed because the following SET options have incorrect settings: 'QUOTED_IDENTIFIER'.",
        false)]
    [DataRow(
        "The filter expression 'X' for index 'IX_EmailMessages' on table 'EmailMessages' is incorrect. Incorrect WHERE clause.",
        false)]
    [DataRow("23503: insert or update on table \"Bookmarks\" violates foreign key constraint", false)]
    [DataRow("42P01: relation \"Bookmarks\" does not exist", false)]
    [DataRow("28P01: password authentication failed for user \"dnc_mod_example_00000000\"", false)]
    public void IsBenignCreateConflict_RealFailure_ReturnsFalse(string message, bool expected)
    {
        Assert.AreEqual(expected, ModuleSchemaInitializer.IsBenignCreateConflict(message));
    }
}
