using DotNetCloud.Client.Core.Sync;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DotNetCloud.Client.Core.Tests.Sync;

[TestClass]
public class SyncExceptionFormatterTests
{
    [TestMethod]
    public void Describe_NoInnerException_ReturnsMessage()
    {
        var ex = new InvalidOperationException("plain failure");

        Assert.AreEqual("plain failure", SyncExceptionFormatter.Describe(ex));
    }

    [TestMethod]
    public void Describe_DbUpdateException_FoldsInnerConstraintViolationIntoMessage()
    {
        var ex = new DbUpdateException(
            "An error occurred while saving the entity changes. See the inner exception for details.",
            new SqliteException("SQLite Error 19: 'UNIQUE constraint failed: FileRecords.LocalPath'.", 19));

        var described = SyncExceptionFormatter.Describe(ex);

        StringAssert.Contains(described, "An error occurred while saving the entity changes");
        StringAssert.Contains(described, "UNIQUE constraint failed: FileRecords.LocalPath");
    }

    [TestMethod]
    public void DescribeSyncFailure_SqliteReadOnly_ReturnsActionableMessageNamingDatabase()
    {
        var ex = new DbUpdateException(
            "An error occurred while saving the entity changes. See the inner exception for details.",
            new SqliteException("SQLite Error 8: 'attempt to write a readonly database'.", 8));

        var described = SyncExceptionFormatter.DescribeSyncFailure(ex, "/state/dir/state.db");

        StringAssert.Contains(described, "not writable");
        StringAssert.Contains(described, "/state/dir/state.db");
        StringAssert.Contains(described, "restart SyncTray");
    }

    [TestMethod]
    public void DescribeSyncFailure_OtherSqliteError_FallsBackToInnerExceptionChain()
    {
        var ex = new DbUpdateException(
            "An error occurred while saving the entity changes. See the inner exception for details.",
            new SqliteException("SQLite Error 19: 'UNIQUE constraint failed: FileRecords.LocalPath'.", 19));

        var described = SyncExceptionFormatter.DescribeSyncFailure(ex, "/state/dir/state.db");

        StringAssert.Contains(described, "UNIQUE constraint failed");
        Assert.IsFalse(described.Contains("not writable", StringComparison.Ordinal));
    }

    [TestMethod]
    public void Describe_MultiLineMessages_UsesFirstLineAndSkipsDuplicates()
    {
        var ex = new InvalidOperationException(
            "outer line one\nouter line two",
            new InvalidOperationException("outer line one", new ArgumentException("root cause\nmore detail")));

        Assert.AreEqual("outer line one → root cause", SyncExceptionFormatter.Describe(ex));
    }

    [TestMethod]
    public void Describe_LongChain_IsLengthBounded()
    {
        var ex = new InvalidOperationException(new string('a', 500));

        var described = SyncExceptionFormatter.Describe(ex);

        Assert.IsTrue(described.Length <= 401, $"Length was {described.Length}.");
        Assert.IsTrue(described.EndsWith('…'));
    }
}
