using System.Diagnostics;

// DotNetCloud desktop client updater helper (Windows).
//
// Launched by ClientUpdateService.ApplyUpdateWindowsAsync with:
//   --pid <pid>       process to wait for before replacing files
//   --source <dir>    extracted payload directory (new files)
//   --target <dir>    install directory to overwrite
//   --exe <path>      application executable to relaunch
//
// The process runs elevated (see app.manifest) so it can write to
// %ProgramFiles%, waits for the main app to exit, copies the new files,
// and relaunches the application.

var logPath = Path.Combine(
    Path.GetTempPath(),
    "DotNetCloud",
    "updates",
    $"dotnetcloud-updater-{Environment.ProcessId}.log");
Directory.CreateDirectory(Path.GetDirectoryName(logPath)!);

void Log(string message)
{
    var line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {message}";
    Console.WriteLine(line);
    try
    {
        File.AppendAllText(logPath, line + Environment.NewLine);
    }
    catch
    {
        // Logging is best-effort; never mask the actual failure.
    }
}

try
{
    var cliArgs = ParseArgs(Environment.GetCommandLineArgs().Skip(1));
    var pid = cliArgs.GetValueOrDefault("pid");
    var source = cliArgs.GetValueOrDefault("source");
    var target = cliArgs.GetValueOrDefault("target");
    var exe = cliArgs.GetValueOrDefault("exe");

    if (string.IsNullOrWhiteSpace(source) ||
        string.IsNullOrWhiteSpace(target) ||
        string.IsNullOrWhiteSpace(exe))
    {
        Log("Missing required arguments. Expected --pid <pid> --source <dir> --target <dir> --exe <path>.");
        return 1;
    }

    // This helper runs elevated and its arguments come from whoever launched it. Restrict the write
    // and relaunch targets to the real installation so the vendor signature cannot be used as a
    // generic "write to System32 and run my exe as admin" tool.
    var fullTarget = Path.GetFullPath(target!);
    if (!IsMachineInstallLocation(fullTarget))
    {
        Log($"Refusing target in a user-writable location: {fullTarget}");
        return 3;
    }

    if (!File.Exists(Path.Combine(fullTarget, "dotnetcloud-sync-tray.exe")))
    {
        Log($"Refusing target that is not a DotNetCloud install: {fullTarget}");
        return 3;
    }

    var fullExe = Path.GetFullPath(exe!);
    if (!IsWithin(fullTarget, fullExe))
    {
        Log($"Refusing to launch an executable outside the install directory: {fullExe}");
        return 3;
    }

    var fullSource = Path.GetFullPath(source!);
    if (!Directory.Exists(fullSource))
    {
        Log($"Update source directory not found: {fullSource}");
        return 4;
    }

    if (IsWithin(fullTarget, fullSource) || IsWithin(fullSource, fullTarget))
    {
        Log("Update source and target must be separate directories.");
        return 3;
    }
    if (!string.IsNullOrWhiteSpace(pid) && int.TryParse(pid, out var processId))
    {
        Log($"Waiting for process {processId} to exit…");
        try
        {
            using var process = Process.GetProcessById(processId);
            process.WaitForExit();
            Log($"Process {processId} exited.");
        }
        catch (ArgumentException)
        {
            Log($"Process {processId} is not running; continuing.");
        }
    }

    Log($"Copying files from {fullSource} to {fullTarget}…");
    CopyDirectory(fullSource, fullTarget);
    Log("Copy complete.");

    Log($"Launching {fullExe} as the signed-in user.");
    LaunchAsSignedInUser(fullExe);
    Log("Launch initiated.");
    return 0;
}
catch (Exception ex)
{
    Log($"Updater failed: {ex}");
    return 2;
}

// This helper runs elevated (app.manifest). A direct Process.Start would pass the Administrator
// token to the tray app, so every file it creates in the state root
// (C:\ProgramData\DotNetCloud\Sync) would be owned by Administrators and later unwritable by the
// normal user — SQLite then fails with "attempt to write a readonly database". Handing the launch
// to the shell runs explorer.exe unelevated as the signed-in user, so the tray app starts with
// the normal user token and owns its state files. Falls back to a direct launch if the shell
// hand-off cannot be started.
void LaunchAsSignedInUser(string exePath)
{
    try
    {
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{exePath}\"") { UseShellExecute = false });
        return;
    }
    catch (Exception ex)
    {
        Log($"Shell launch failed ({ex.Message}); launching directly.");
    }

    Process.Start(new ProcessStartInfo(exePath) { UseShellExecute = true });
}

static Dictionary<string, string> ParseArgs(IEnumerable<string> args)
{
    var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    var list = args.ToList();
    for (var i = 0; i < list.Count; i++)
    {
        var token = list[i];
        if (token.StartsWith("--", StringComparison.Ordinal))
        {
            var key = token[2..];
            var value = i + 1 < list.Count && !list[i + 1].StartsWith("--", StringComparison.Ordinal)
                ? list[i + 1]
                : string.Empty;
            result[key] = value;
            if (value.Length > 0)
                i++;
        }
    }

    return result;
}

static void CopyDirectory(string source, string target)
{
    Directory.CreateDirectory(target);

    foreach (var dir in Directory.EnumerateDirectories(source, "*", SearchOption.AllDirectories))
    {
        // Never follow reparse points/symlinks out of the payload.
        if ((File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0)
            continue;

        var relative = Path.GetRelativePath(source, dir);
        var destination = Path.Combine(target, relative);
        if (!IsWithin(target, Path.GetFullPath(destination)))
            throw new InvalidOperationException($"Directory escapes the install root: {relative}");

        Directory.CreateDirectory(destination);
    }

    foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
    {
        if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0)
            continue;

        var relative = Path.GetRelativePath(source, file);
        var destination = Path.Combine(target, relative);
        if (!IsWithin(target, Path.GetFullPath(destination)))
            throw new InvalidOperationException($"File escapes the install root: {relative}");

        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        CopyFileWithRetry(file, destination);
    }
}

static bool IsMachineInstallLocation(string path) =>
    new[]
    {
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
        Path.GetTempPath(),
    }.All(root => string.IsNullOrEmpty(root) || !IsWithin(root, path));

static bool IsWithin(string root, string candidate)
{
    var fullRoot = Path.GetFullPath(root);
    var fullCandidate = Path.GetFullPath(candidate);
    var prefix = fullRoot.EndsWith(Path.DirectorySeparatorChar)
        ? fullRoot
        : fullRoot + Path.DirectorySeparatorChar;

    return string.Equals(fullCandidate, fullRoot, StringComparison.OrdinalIgnoreCase)
        || fullCandidate.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
}

static void CopyFileWithRetry(string sourceFile, string destinationFile)
{
    const int maxAttempts = 10;
    for (var attempt = 1; ; attempt++)
    {
        try
        {
            File.Copy(sourceFile, destinationFile, overwrite: true);
            return;
        }
        catch (IOException) when (attempt < maxAttempts)
        {
            Thread.Sleep(300 * attempt);
        }
        catch (UnauthorizedAccessException) when (attempt < maxAttempts)
        {
            Thread.Sleep(300 * attempt);
        }
    }
}
