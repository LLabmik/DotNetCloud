using DotNetCloud.Core.Server.AdminCli;

namespace DotNetCloud.Core.Server.Tests.AdminCli;

[TestClass]
public sealed class AdminCliCommandPolicyTests
{
    private static AdminCliCommandPolicy CreatePolicy(string? tempRoot = null, Action<AdminCliOptions>? configure = null)
    {
        var options = new AdminCliOptions();
        if (tempRoot is not null)
        {
            options.AllowedPathRoots.Add(tempRoot);
        }

        configure?.Invoke(options);
        return new AdminCliCommandPolicy(options, AppContext.BaseDirectory);
    }

    [TestMethod]
    public void Parse_ModuleList_IsAcceptedAsReadOnly()
    {
        var result = CreatePolicy().Parse("module list");

        Assert.IsTrue(result.Success, result.Error);
        Assert.AreEqual("module list", result.DisplayCommand);
        Assert.AreEqual(AdminCliCommandRisk.ReadOnly, result.Definition!.Risk);
        CollectionAssert.AreEqual(new[] { "module", "list" }, result.Arguments.ToArray());
    }

    [TestMethod]
    public void Parse_DatastoreStatus_IsAcceptedWithRealCliCommandName()
    {
        var result = CreatePolicy().Parse("datastore status");

        Assert.IsTrue(result.Success, result.Error);
        Assert.AreEqual("datastore status", result.DisplayCommand);
        Assert.IsFalse(CreatePolicy().Parse("data-store status").Success);
    }

    [TestMethod]
    public void Parse_UnknownCommand_IsRejected()
    {
        var result = CreatePolicy().Parse("definitely-not-a-command");

        Assert.IsFalse(result.Success);
        Assert.IsTrue(result.Error!.Contains("Unknown command"));
    }

    [TestMethod]
    public void Parse_ExcludedCommands_AreRejected()
    {
        var policy = CreatePolicy();

        Assert.IsFalse(policy.Parse("setup").Success);
        Assert.IsFalse(policy.Parse("update").Success);
        Assert.IsFalse(policy.Parse("start").Success);
        Assert.IsFalse(policy.Parse("restart").Success);
        Assert.IsFalse(policy.Parse("module dev").Success);
        Assert.IsFalse(policy.Parse("module pack").Success);
    }

    [TestMethod]
    public void Parse_DestructiveCommand_ClassifiedDestructive()
    {
        var result = CreatePolicy().Parse("module uninstall dotnetcloud.example");

        Assert.IsTrue(result.Success, result.Error);
        Assert.AreEqual(AdminCliCommandRisk.Destructive, result.Definition!.Risk);
    }

    [TestMethod]
    public void Parse_OptionsAndAliases_Normalized()
    {
        var result = CreatePolicy().Parse("logs --tail 50 -f");

        Assert.IsTrue(result.Success, result.Error);
        CollectionAssert.AreEqual(
            new[] { "logs", "--tail", "50", "--follow" },
            result.Arguments.ToArray());
    }

    [TestMethod]
    public void Parse_UnknownOption_IsRejected()
    {
        var result = CreatePolicy().Parse("module list --force");

        Assert.IsFalse(result.Success);
        Assert.IsTrue(result.Error!.Contains("Unknown option"));
    }

    [TestMethod]
    public void Parse_OptionMissingValue_IsRejected()
    {
        var result = CreatePolicy().Parse("logs --tail");

        Assert.IsFalse(result.Success);
        Assert.IsTrue(result.Error!.Contains("requires a value"));
    }

    [TestMethod]
    public void Parse_DisallowedOptionValue_IsRejected()
    {
        var result = CreatePolicy().Parse("backup --mode bogus");

        Assert.IsFalse(result.Success);
        Assert.IsTrue(result.Error!.Contains("not allowed"));
    }

    [TestMethod]
    public void Parse_MissingRequiredArgument_IsRejected()
    {
        var result = CreatePolicy().Parse("module info");

        Assert.IsFalse(result.Success);
        Assert.IsTrue(result.Error!.Contains("Missing required argument"));
    }

    [TestMethod]
    public void Parse_TooManyArguments_IsRejected()
    {
        var result = CreatePolicy().Parse("module list extra");

        Assert.IsFalse(result.Success);
        Assert.IsTrue(result.Error!.Contains("Too many arguments"));
    }

    [TestMethod]
    public void Parse_QuotedArgument_IsKeptAsSingleToken()
    {
        var result = CreatePolicy().Parse("logs \"dotnetcloud files\" --tail 5");

        Assert.IsTrue(result.Success, result.Error);
        CollectionAssert.AreEqual(
            new[] { "logs", "dotnetcloud files", "--tail", "5" },
            result.Arguments.ToArray());
    }

    [TestMethod]
    public void Parse_UnterminatedQuote_IsRejected()
    {
        var result = CreatePolicy().Parse("logs \"dotnetcloud files");

        Assert.IsFalse(result.Success);
        Assert.IsTrue(result.Error!.Contains("Unterminated quote"));
    }

    [TestMethod]
    public void Parse_ControlCharacters_AreRejected()
    {
        var result = CreatePolicy().Parse("module list\u0001");

        Assert.IsFalse(result.Success);
        Assert.IsTrue(result.Error!.Contains("control characters"));
    }

    [TestMethod]
    public void Parse_CommandTooLong_IsRejected()
    {
        var result = CreatePolicy().Parse("module info " + new string('a', 2500));

        Assert.IsFalse(result.Success);
        Assert.IsTrue(result.Error!.Contains("too long"));
    }

    [TestMethod]
    public void Parse_PathInsideAllowedRoot_IsNormalized()
    {
        var root = Path.Combine(Path.GetTempPath(), "dncc-policy-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var policy = CreatePolicy(root);
            var file = Path.Combine(root, "backup.zip");
            var result = policy.Parse($"restore \"{file}\"");

            Assert.IsTrue(result.Success, result.Error);
            Assert.AreEqual(Path.GetFullPath(file), result.Arguments[1]);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [TestMethod]
    public void Parse_PathOutsideAllowedRoot_IsRejected()
    {
        var root = Path.Combine(Path.GetTempPath(), "dncc-policy-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var policy = CreatePolicy(root);
            var outside = OperatingSystem.IsWindows() ? @"C:\Windows\win.ini" : "/etc/passwd";
            var result = policy.Parse($"restore \"{outside}\"");

            Assert.IsFalse(result.Success);
            Assert.IsTrue(result.Error!.Contains("outside the allowed directories"));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [TestMethod]
    public void Parse_PathTraversalEscape_IsRejected()
    {
        var root = Path.Combine(Path.GetTempPath(), "dncc-policy-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var policy = CreatePolicy(root);
            var escaped = Path.Combine(root, "..", "escaped.zip");
            var result = policy.Parse($"restore \"{escaped}\"");

            Assert.IsFalse(result.Success);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [TestMethod]
    public void Parse_AllowedCommandsNarrowing_IsEnforced()
    {
        var policy = CreatePolicy(configure: o => o.AllowedCommands.Add("version"));

        Assert.IsTrue(policy.Parse("version").Success);
        var denied = policy.Parse("module list");
        Assert.IsFalse(denied.Success);
        Assert.IsTrue(denied.Error!.Contains("disabled by server configuration"));
    }

    [TestMethod]
    public void Tokenize_WindowsPath_KeepsBackslashesAndSpaces()
    {
        Assert.IsTrue(AdminCliCommandPolicy.Tokenize("restore \"C:\\Backups\\my backup.zip\"", out var tokens, out _));
        CollectionAssert.AreEqual(new[] { "restore", "C:\\Backups\\my backup.zip" }, tokens);
    }
}
