using System.Text.RegularExpressions;

namespace DotNetCloud.Core.Server.Tests.AdminCli;

[TestClass]
public sealed class AdminCliAsyncDisciplineTests
{
    private static readonly Regex Forbidden = new(
        @"\.Result\b|\.Wait\(|GetAwaiter\(\)\.GetResult\(\)|Thread\.Sleep\(",
        RegexOptions.Compiled);

    [TestMethod]
    public void AdminCliSources_ContainNoBlockingAsyncPatterns()
    {
        var root = FindRepoRoot();
        var directory = Path.Combine(root, "src", "Core", "DotNetCloud.Core.Server", "AdminCli");
        Assert.IsTrue(Directory.Exists(directory), $"Directory not found: {directory}");

        var violations = new List<string>();
        foreach (var file in Directory.EnumerateFiles(directory, "*.cs", SearchOption.AllDirectories))
        {
            var text = File.ReadAllText(file);
            foreach (Match match in Forbidden.Matches(text))
            {
                var line = text[..match.Index].Count(c => c == '\n') + 1;
                violations.Add($"{Path.GetFileName(file)}:{line} contains '{match.Value}'");
            }
        }

        Assert.AreEqual(0, violations.Count, string.Join(Environment.NewLine, violations));
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "DotNetCloud.sln")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new InvalidOperationException("Could not locate repository root.");
    }
}
