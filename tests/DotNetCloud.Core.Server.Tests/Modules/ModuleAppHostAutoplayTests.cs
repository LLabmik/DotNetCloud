namespace DotNetCloud.Core.Server.Tests.Modules;

/// <summary>
/// Guards the autoplay delegation on the module UI iframe.
/// </summary>
/// <remarks>
/// The frame is sandboxed without <c>allow-same-origin</c>, so it has an opaque origin and Chrome
/// treats it as cross-origin for autoplay. Without <c>allow="autoplay"</c> a module's notification
/// sound (the Email new-mail chime) only played inside a click handler; a message that arrived
/// while nobody had clicked was silent.
/// </remarks>
[TestClass]
public class ModuleAppHostAutoplayTests
{
    [TestMethod]
    public void FrameMarkup_DelegatesAutoplayToTheSandboxedFrame()
    {
        var markup = ReadSource("src/UI/DotNetCloud.UI.Web/Components/Modules/ModuleAppHost.razor");

        StringAssert.Contains(
            markup,
            "allow=\"autoplay\"",
            "an opaque-origin frame gets no autoplay permission unless the host delegates it");
        StringAssert.Contains(
            markup,
            "sandbox=\"allow-scripts",
            "the delegation must not have replaced the sandbox");
    }

    private static string ReadSource(string relativePath)
    {
        var root = FindRepositoryRoot();
        if (root is null)
        {
            Assert.Inconclusive("Repository root (DotNetCloud.sln) not found; run the tests from the repository.");
        }

        var path = Path.Combine(root, relativePath.Replace('/', Path.DirectorySeparatorChar));
        Assert.IsTrue(File.Exists(path), $"Expected source file was not found: {path}");
        return File.ReadAllText(path);
    }

    private static string? FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);

        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "DotNetCloud.sln")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        return null;
    }
}
