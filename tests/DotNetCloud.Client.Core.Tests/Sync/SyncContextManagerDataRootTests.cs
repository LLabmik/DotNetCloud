using DotNetCloud.Client.Core.Sync;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DotNetCloud.Client.Core.Tests.Sync;

[TestClass]
public class SyncContextManagerDataRootTests
{
    private const string ContextFolder = "01a2973e421b754c8d21d6b0bb2241a1";

    private string _baseDir = null!;
    private string _preferredRoot = null!;
    private string _userRoot = null!;

    [TestInitialize]
    public void Initialize()
    {
        _baseDir = Path.Combine(Path.GetTempPath(), "dnc-dataroot-" + Guid.NewGuid().ToString("N"));
        _preferredRoot = Path.Combine(_baseDir, "programdata");
        _userRoot = Path.Combine(_baseDir, "localappdata");
        Directory.CreateDirectory(_preferredRoot);
        Directory.CreateDirectory(_userRoot);
    }

    [TestCleanup]
    public void Cleanup()
    {
        try
        {
            if (Directory.Exists(_baseDir))
            {
                foreach (var file in Directory.EnumerateFiles(_baseDir, "*", SearchOption.AllDirectories))
                    MakeWritable(file);
                Directory.Delete(_baseDir, recursive: true);
            }
        }
        catch (IOException)
        {
            // Best-effort cleanup of the temp directory.
        }
    }

    // ── ResolveDataRoot ─────────────────────────────────────────────────────

    [TestMethod]
    public void ResolveDataRoot_PreferredWritable_KeepsUsingPreferredRoot()
    {
        WriteStateData(_preferredRoot);

        var resolved = SyncContextManager.ResolveDataRoot(_preferredRoot, _userRoot);

        Assert.AreEqual(_preferredRoot, resolved);
        Assert.IsFalse(
            File.Exists(Path.Combine(_userRoot, "contexts.json")),
            "State must not be copied when the machine-wide root is writable.");
    }

    [TestMethod]
    public void ResolveDataRoot_PreferredStateFilesNotWritable_MigratesStateToUserRoot()
    {
        // Mirrors the real failure: the machine-wide root is readable, but its files were
        // created by an elevated run and cannot be written by the current user.
        WriteStateData(_preferredRoot);
        MakeUnwritable(Path.Combine(_preferredRoot, "contexts.json"));
        MakeUnwritable(Path.Combine(_preferredRoot, ContextFolder, "state.db"));
        MakeUnwritable(Path.Combine(_preferredRoot, ContextFolder, "state.db-wal"));
        MakeUnwritable(Path.Combine(_preferredRoot, ContextFolder, "state.db-shm"));

        var resolved = SyncContextManager.ResolveDataRoot(_preferredRoot, _userRoot);

        Assert.AreEqual(_userRoot, resolved);
        Assert.IsTrue(File.Exists(Path.Combine(_userRoot, "contexts.json")));
        Assert.IsTrue(File.Exists(Path.Combine(_userRoot, ContextFolder, "state.db")));
        Assert.IsTrue(File.Exists(Path.Combine(_userRoot, ContextFolder, "state.db-wal")));
        Assert.IsFalse(
            File.Exists(Path.Combine(_userRoot, ContextFolder, "state.db-shm")),
            "The SQLite shared-memory index must not be copied.");
    }

    [TestMethod]
    public void ResolveDataRoot_UserRootAlreadyHasState_KeepsUsingUserRoot()
    {
        WriteStateData(_preferredRoot);
        WriteStateData(_userRoot);

        var resolved = SyncContextManager.ResolveDataRoot(_preferredRoot, _userRoot);

        Assert.AreEqual(_userRoot, resolved);
    }

    [TestMethod]
    public void ResolveDataRoot_PreferredEmptyAndUnwritable_FallsBackToUserRoot()
    {
        if (OperatingSystem.IsWindows())
        {
            // A directory's Read-only attribute does not restrict creating files inside it.
            Assert.Inconclusive("Directory write denial cannot be simulated portably on Windows.");
            return;
        }

        MakeUnwritable(_preferredRoot);

        var resolved = SyncContextManager.ResolveDataRoot(_preferredRoot, _userRoot);

        Assert.AreEqual(_userRoot, resolved);
    }

    // ── Helpers ─────────────────────────────────────────────────────────────

    private static void WriteStateData(string root)
    {
        File.WriteAllText(Path.Combine(root, "contexts.json"), "[]");

        var contextDir = Path.Combine(root, ContextFolder);
        Directory.CreateDirectory(contextDir);
        File.WriteAllBytes(Path.Combine(contextDir, "state.db"), [0x1, 0x2, 0x3]);
        File.WriteAllBytes(Path.Combine(contextDir, "state.db-wal"), [0x4, 0x5]);
        File.WriteAllBytes(Path.Combine(contextDir, "state.db-shm"), [0x6]);
    }

    private static void MakeUnwritable(string path)
    {
        if (!File.Exists(path) && !Directory.Exists(path))
            return;

        if (OperatingSystem.IsWindows())
        {
            File.SetAttributes(path, File.GetAttributes(path) | FileAttributes.ReadOnly);
            return;
        }

        File.SetUnixFileMode(path, File.Exists(path)
            ? UnixFileMode.UserRead
            : UnixFileMode.UserRead | UnixFileMode.UserExecute);
    }

    private static void MakeWritable(string path)
    {
        if (!File.Exists(path))
            return;

        if (OperatingSystem.IsWindows())
            File.SetAttributes(path, File.GetAttributes(path) & ~FileAttributes.ReadOnly);
        else
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
    }
}
