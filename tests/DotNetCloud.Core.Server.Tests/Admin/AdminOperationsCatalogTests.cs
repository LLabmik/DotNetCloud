using DotNetCloud.Admin.Operations;
using DotNetCloud.Core.Capabilities;

namespace DotNetCloud.Core.Server.Tests.Admin;

/// <summary>
/// Tests for the administration operation allowlist, argument validation and output guard.
/// </summary>
[TestClass]
public class AdminOperationsCatalogTests
{
    [TestMethod]
    public void Allowed_ContainsOnlyTheDocumentedAllowlist()
    {
        var expected = new[]
        {
            AdminOperationNames.ModuleList,
            AdminOperationNames.ModuleInfo,
            AdminOperationNames.ModuleVerify,
            AdminOperationNames.ModuleStart,
            AdminOperationNames.ModuleStop,
            AdminOperationNames.ModuleRestart,
            AdminOperationNames.ModuleRollback,
            AdminOperationNames.LogsTail,
            AdminOperationNames.Version,
            AdminOperationNames.ServiceStatus
        };

        CollectionAssert.AreEquivalent(expected, AdminOperationsCatalog.Allowed.ToArray());
    }

    [TestMethod]
    [DataRow(AdminOperationNames.ModuleStart)]
    [DataRow(AdminOperationNames.ModuleStop)]
    [DataRow(AdminOperationNames.ModuleRestart)]
    [DataRow(AdminOperationNames.ModuleRollback)]
    public void IsMutating_LifecycleOperations_ReturnTrue(string operation)
    {
        Assert.IsTrue(AdminOperationsCatalog.IsMutating(operation));
    }

    [TestMethod]
    [DataRow(AdminOperationNames.ModuleList)]
    [DataRow(AdminOperationNames.ModuleInfo)]
    [DataRow(AdminOperationNames.ModuleVerify)]
    [DataRow(AdminOperationNames.LogsTail)]
    [DataRow(AdminOperationNames.Version)]
    [DataRow(AdminOperationNames.ServiceStatus)]
    public void IsMutating_ReadOnlyOperations_ReturnFalse(string operation)
    {
        Assert.IsFalse(AdminOperationsCatalog.IsMutating(operation));
    }

    [TestMethod]
    public void TryValidate_UnknownOperation_IsRefused()
    {
        Assert.IsFalse(AdminOperationsCatalog.TryValidate(
            new AdminOperationRequest { Operation = "shell.exec" },
            out var error));
        StringAssert.Contains(error, "not allowed");
    }

    [TestMethod]
    public void TryValidate_ModuleOperationWithoutModuleId_IsRefused()
    {
        Assert.IsFalse(AdminOperationsCatalog.TryValidate(
            new AdminOperationRequest { Operation = AdminOperationNames.ModuleRestart },
            out var error));
        StringAssert.Contains(error, "module id");
    }

    [TestMethod]
    public void TryValidate_ModuleOperationWithHostileModuleId_IsRefused()
    {
        Assert.IsFalse(AdminOperationsCatalog.TryValidate(
            new AdminOperationRequest
            {
                Operation = AdminOperationNames.ModuleInfo,
                ModuleId = "dotnetcloud.files; rm -rf /"
            },
            out _));
        Assert.IsFalse(AdminOperationsCatalog.TryValidate(
            new AdminOperationRequest
            {
                Operation = AdminOperationNames.ModuleInfo,
                ModuleId = "nodots"
            },
            out _));
    }

    [TestMethod]
    public void TryValidate_ValidModuleOperation_IsAccepted()
    {
        Assert.IsTrue(AdminOperationsCatalog.TryValidate(
            new AdminOperationRequest
            {
                Operation = AdminOperationNames.ModuleVerify,
                ModuleId = "dotnetcloud.files"
            },
            out var error));
        Assert.AreEqual(string.Empty, error);
    }

    [TestMethod]
    public void TryValidate_ModuleListWithModuleId_IsRefused()
    {
        Assert.IsFalse(AdminOperationsCatalog.TryValidate(
            new AdminOperationRequest
            {
                Operation = AdminOperationNames.ModuleList,
                ModuleId = "dotnetcloud.files"
            },
            out _));
    }

    [TestMethod]
    public void TryValidate_LogsTail_ValidatesRangeAndLevel()
    {
        Assert.IsTrue(AdminOperationsCatalog.TryValidate(
            new AdminOperationRequest
            {
                Operation = AdminOperationNames.LogsTail,
                Lines = 50,
                Level = "Warning"
            },
            out _));

        Assert.IsFalse(AdminOperationsCatalog.TryValidate(
            new AdminOperationRequest { Operation = AdminOperationNames.LogsTail, Lines = 0 },
            out _));
        Assert.IsFalse(AdminOperationsCatalog.TryValidate(
            new AdminOperationRequest
            {
                Operation = AdminOperationNames.LogsTail,
                Lines = AdminOperationLimits.MaxLogLines + 1
            },
            out _));
        Assert.IsFalse(AdminOperationsCatalog.TryValidate(
            new AdminOperationRequest { Operation = AdminOperationNames.LogsTail, Level = "Verbose" },
            out _));
    }

    [TestMethod]
    public void TryValidate_NonLogOperationWithLogOptions_IsRefused()
    {
        Assert.IsFalse(AdminOperationsCatalog.TryValidate(
            new AdminOperationRequest { Operation = AdminOperationNames.Version, Lines = 10 },
            out _));
        Assert.IsFalse(AdminOperationsCatalog.TryValidate(
            new AdminOperationRequest { Operation = AdminOperationNames.ServiceStatus, Level = "Error" },
            out _));
    }

    [TestMethod]
    public void IsValidModuleId_TrailingNewline_IsRejected()
    {
        Assert.IsTrue(AdminOperationsCatalog.IsValidModuleId("dotnetcloud.files"));
        Assert.IsFalse(AdminOperationsCatalog.IsValidModuleId("dotnetcloud.files\n"));
    }

    [TestMethod]
    public void OutputGuard_RedactsCredentials()
    {
        var raw =
            "Password=hunter2\n" +
            "Authorization: Bearer abcdefghijklmnopqrstuvwxyz\n" +
            "https://user:pass@example.com/path\n" +
            "Server=db.internal;Database=dotnetcloud;User Id=sa;Password=topsecret";

        var scrubbed = AdminOperationOutputGuard.SanitizeAndLimit(raw, AdminOperationNames.LogsTail);

        Assert.IsFalse(scrubbed.Contains("hunter2", StringComparison.Ordinal));
        Assert.IsFalse(scrubbed.Contains("abcdefghijklmnopqrstuvwxyz", StringComparison.Ordinal));
        Assert.IsFalse(scrubbed.Contains("user:pass", StringComparison.Ordinal));
        Assert.IsFalse(scrubbed.Contains("topsecret", StringComparison.Ordinal));
        StringAssert.Contains(scrubbed, "[redacted]");
    }

    [TestMethod]
    public void OutputGuard_RedactsQuotedAndCompoundCredentials()
    {
        var raw =
            "{\"password\":\"hunter2\"}\n" +
            "Password=\"x-secret-value\"\n" +
            "dbPassword=dbpass99\n" +
            "Authorization: Basic dXNlcjpwYXNz\n" +
            "-----BEGIN RSA PRIVATE KEY-----\n" +
            "MIIBOgIBAAJBAKj34GkxFhD90vcN\n" +
            "-----END RSA PRIVATE KEY-----";

        var scrubbed = AdminOperationOutputGuard.SanitizeAndLimit(raw, AdminOperationNames.LogsTail);

        Assert.IsFalse(scrubbed.Contains("hunter2", StringComparison.Ordinal));
        Assert.IsFalse(scrubbed.Contains("x-secret-value", StringComparison.Ordinal));
        Assert.IsFalse(scrubbed.Contains("dbpass99", StringComparison.Ordinal));
        Assert.IsFalse(scrubbed.Contains("dXNlcjpwYXNz", StringComparison.Ordinal));
        Assert.IsFalse(scrubbed.Contains("MIIBOgIBAAJBAKj34GkxFhD90vcN", StringComparison.Ordinal));
        StringAssert.Contains(scrubbed, "[redacted]");
        StringAssert.Contains(scrubbed, "[private-key redacted]");
    }

    [TestMethod]
    public void OutputGuard_LongOperationName_StillRespectsCap()
    {
        var operation = new string('o', 500);

        var scrubbed = AdminOperationOutputGuard.SanitizeAndLimit(
            new string('x', AdminOperationLimits.MaxOutputChars * 2),
            operation);

        Assert.IsTrue(scrubbed.Length <= AdminOperationLimits.MaxOutputChars);
    }

    [TestMethod]
    public void OutputGuard_CapsLongOutput()
    {
        var scrubbed = AdminOperationOutputGuard.SanitizeAndLimit(
            new string('x', AdminOperationLimits.MaxOutputChars * 2),
            AdminOperationNames.ModuleList);

        Assert.IsTrue(scrubbed.Length <= AdminOperationLimits.MaxOutputChars);
        StringAssert.Contains(scrubbed, "[truncated:");
    }

    [TestMethod]
    public void Tail_ReturnsLastLines()
    {
        var text = "one\ntwo\nthree\nfour";

        Assert.AreEqual("three\nfour", AdminOperationOutputGuard.Tail(text, 2));
        Assert.AreEqual(string.Empty, AdminOperationOutputGuard.Tail(text, 0));
        Assert.AreEqual(text, AdminOperationOutputGuard.Tail(text, 10));
    }
}
