using System.Diagnostics;
using System.Runtime.InteropServices;

namespace DotNetCloud.CLI.Infrastructure;

/// <summary>
/// Writes and manages the systemd service unit file for DotNetCloud.
/// Supports two modes: a permissive unit for initial installation and a
/// hardened unit that is applied after setup completes successfully.
/// </summary>
internal static class SystemdServiceHelper
{
    private const string ServiceName = "dotnetcloud.service";
    private const string ServicePath = "/etc/systemd/system/" + ServiceName;
    private const string InstallDir = "/opt/dotnetcloud";
    private const string DataDir = "/var/lib/dotnetcloud";
    private const string LogDir = "/var/log/dotnetcloud";
    private const string RunDir = "/run/dotnetcloud";
    private const string ConfigDir = "/etc/dotnetcloud";
    private const string ServiceUser = "dotnetcloud";
    private const string ServiceGroup = "dotnetcloud";

    /// <summary>
    /// Directories the hardened unit must leave writable for the service account. The modules
    /// directory is what admin-UI installs stage under and swap in.
    /// </summary>
    internal static readonly string[] RequiredReadWritePaths =
    [
        DataDir,
        LogDir,
        RunDir,
        ConfigDir,
        InstallDir + "/modules",
    ];

    /// <summary>
    /// Default TMDB API key for video metadata enrichment.
    /// </summary>
    /// <remarks>
    /// Deliberately empty: third-party API keys must never be committed to the repository, and an
    /// empty value simply disables enrichment until an operator supplies their own key.
    /// </remarks>
    private const string TmdbApiKeyDefault = "";

    /// <summary>
    /// Returns <c>true</c> when running on Linux and the systemd service file exists.
    /// </summary>
    public static bool ServiceFileExists()
    {
        return RuntimeInformation.IsOSPlatform(OSPlatform.Linux) && File.Exists(ServicePath);
    }

    /// <summary>
    /// Changes ownership of a file to the dotnetcloud service user so the server
    /// process can read it (e.g., the one-time admin seed file).
    /// </summary>
    /// <param name="filePath">Absolute path to the file.</param>
    public static void FixOwnership(string filePath)
    {
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
            return;

        if (!File.Exists(filePath))
            return;

        try
        {
            var psi = new ProcessStartInfo("chown", $"{ServiceUser}:{ServiceGroup} \"{filePath}\"")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false
            };
            using var proc = Process.Start(psi);
            proc?.WaitForExit(5000);
        }
        catch
        {
            // Best effort — server will still try to read the file.
        }
    }

    /// <summary>
    /// Changes ownership of a directory tree to the dotnetcloud service user so the server
    /// process can write logs there (e.g., the log directory created by sudo setup).
    /// </summary>
    /// <param name="directoryPath">Absolute path to the directory.</param>
    public static void FixDirectoryOwnership(string directoryPath)
    {
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
            return;

        if (!Directory.Exists(directoryPath))
            return;

        try
        {
            var psi = new ProcessStartInfo("chown", $"-R {ServiceUser}:{ServiceGroup} \"{directoryPath}\"")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false
            };
            using var proc = Process.Start(psi);
            proc?.WaitForExit(5000);
        }
        catch
        {
            // Best effort — server will still start.
        }
    }

    /// <summary>
    /// Applies security hardening directives to the systemd service unit file, or repairs an
    /// already-hardened unit whose <c>ReadWritePaths</c> is missing a directory the server now
    /// needs (such as the modules directory), and reloads systemd. Call this after setup
    /// completes successfully.
    /// </summary>
    /// <returns><c>true</c> if the service file was updated; <c>false</c> if not applicable.</returns>
    public static bool ApplyHardening()
    {
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
        {
            return false;
        }

        if (!File.Exists(ServicePath))
        {
            return false;
        }

        var contents = File.ReadAllText(ServicePath);
        var updated = contents.Contains("NoNewPrivileges=true", StringComparison.Ordinal)
            ? EnsureRequiredReadWritePaths(contents)
            : GenerateUnitFile(hardened: true);

        if (string.Equals(updated, contents, StringComparison.Ordinal))
        {
            return false;
        }

        File.WriteAllText(ServicePath, updated);

        // Reload systemd so it picks up the updated unit.
        RunSystemctl("daemon-reload");

        return true;
    }

    /// <summary>
    /// Ensures an already-hardened unit lists every required write path. Operator additions are
    /// preserved; a missing path is added as its own <c>ReadWritePaths=</c> line. This upgrades
    /// hardened units written before the modules directory existed.
    /// </summary>
    /// <param name="contents">The existing unit file text.</param>
    /// <returns>The repaired unit text, or <paramref name="contents"/> when nothing is missing.</returns>
    internal static string EnsureRequiredReadWritePaths(string contents)
    {
        var newline = contents.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var lines = contents.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n').ToList();

        var present = new HashSet<string>(StringComparer.Ordinal);
        var lastReadWriteLine = -1;
        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            if (!line.StartsWith("ReadWritePaths=", StringComparison.Ordinal))
            {
                continue;
            }

            lastReadWriteLine = i;
            var value = line["ReadWritePaths=".Length..];
            while (value.EndsWith('\\') && i + 1 < lines.Count)
            {
                value = value[..^1];
                i++;
                value += " " + lines[i];
                lastReadWriteLine = i;
            }

            foreach (var token in value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            {
                var path = token.Trim('"');
                if (path.StartsWith('-'))
                {
                    path = path[1..];
                }

                present.Add(path);
            }
        }

        var missing = new List<string>();
        foreach (var path in RequiredReadWritePaths)
        {
            if (!present.Contains(path))
            {
                missing.Add(path);
            }
        }

        if (missing.Count == 0)
        {
            return contents;
        }

        var addition = "ReadWritePaths=" + string.Join(' ', missing);
        if (lastReadWriteLine >= 0)
        {
            lines.Insert(lastReadWriteLine + 1, addition);
        }
        else
        {
            var anchor = lines.FindIndex(line => line.StartsWith("ProtectSystem=", StringComparison.Ordinal));
            if (anchor < 0)
            {
                anchor = lines.FindIndex(line => line.Trim() == "[Service]");
            }

            lines.Insert(anchor >= 0 ? anchor + 1 : lines.Count, addition);
        }

        return string.Join(newline, lines);
    }

    /// <summary>
    /// Ensures the modules directory and the installer's hidden working roots exist and belong to
    /// the service account, so a module install from the admin UI can stage and swap under the
    /// hardened unit. Uses <c>chown</c>; a non-root caller simply gets <see langword="false"/>.
    /// </summary>
    /// <param name="modulesDirectory">
    /// Optional modules root to repair; defaults to <c>/opt/dotnetcloud/modules</c>.
    /// </param>
    /// <returns><c>true</c> when the directory ownership was applied; <c>false</c> otherwise.</returns>
    public static bool EnsureModuleDirectoriesWritable(string? modulesDirectory = null)
    {
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
        {
            return false;
        }

        var modulesDir = string.IsNullOrWhiteSpace(modulesDirectory)
            ? Path.Combine(InstallDir, "modules")
            : Path.GetFullPath(modulesDirectory);
        if (!Directory.Exists(modulesDir))
        {
            return false;
        }

        try
        {
            Directory.CreateDirectory(Path.Combine(modulesDir, ".staging"));
            Directory.CreateDirectory(Path.Combine(modulesDir, ".previous"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best effort: the chown below may still repair a directory that already existed.
        }

        try
        {
            var psi = new ProcessStartInfo("chown", $"-R {ServiceUser}:{ServiceGroup} \"{modulesDir}\"")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false
            };
            using var proc = Process.Start(psi);
            if (proc is null)
            {
                return false;
            }

            if (!proc.WaitForExit(120_000))
            {
                try
                {
                    proc.Kill(entireProcessTree: true);
                }
                catch
                {
                    // Already exited.
                }

                return false;
            }

            return proc.ExitCode == 0;
        }
        catch
        {
            // Best effort — setup still succeeds when it cannot change ownership.
            return false;
        }
    }

    /// <summary>
    /// Generates the systemd unit file content.
    /// </summary>
    /// <param name="hardened">
    /// When <c>true</c>, includes <c>NoNewPrivileges</c>, <c>ProtectSystem</c>,
    /// <c>ProtectHome</c>, and <c>PrivateTmp</c> directives.
    /// </param>
    internal static string GenerateUnitFile(bool hardened)
    {
        var hardeningBlock = hardened
            ? $"""

            # Security hardening (applied by dotnetcloud setup)
            NoNewPrivileges=true
            ProtectSystem=strict
            ProtectHome=true
            ReadWritePaths={DataDir} {LogDir} {RunDir} {ConfigDir} {InstallDir}/modules
            PrivateTmp=true
            """
            : "";

        return $"""
            [Unit]
            Description=DotNetCloud Core Server
            Documentation=https://github.com/LLabmik/DotNetCloud
            After=network.target postgresql.service mssql-server.service
            Requires=network.target

            [Service]
            Type=forking
            PIDFile={RunDir}/dotnetcloud.pid
            GuessMainPID=no
            User={ServiceUser}
            Group={ServiceGroup}
            RuntimeDirectory=dotnetcloud
            WorkingDirectory={InstallDir}/server
            ExecStart={InstallDir}/dotnetcloud start
            Restart=always
            RestartSec=10
            TimeoutStartSec=60
            TimeoutStopSec=30
            {hardeningBlock}
            # Environment
            Environment=DOTNET_ENVIRONMENT=Production
            Environment=DOTNET_ROOT=/usr/lib/dotnet
            # TMDB enrichment is opt-in: set Video__Enrichment__TmdbApiKey in {ConfigDir}/env.
            Environment=Video__Enrichment__TmdbApiKey={TmdbApiKeyDefault}
            EnvironmentFile=-{ConfigDir}/env
            Environment=DOTNETCLOUD_CONFIG_DIR={ConfigDir}
            Environment=DOTNETCLOUD_DATA_DIR={DataDir}
            Environment=DOTNETCLOUD_LOG_DIR={LogDir}

            [Install]
            WantedBy=multi-user.target
            """.Replace("            ", ""); // Strip leading indentation from raw string literal
    }

    /// <summary>
    /// Enables the service on boot and starts it immediately.
    /// </summary>
    /// <returns><c>true</c> if systemctl exited successfully; <c>false</c> otherwise.</returns>
    public static bool EnableAndStart()
    {
        if (!ServiceFileExists())
        {
            return false;
        }

        return RunSystemctl("enable --now dotnetcloud.service");
    }

    /// <summary>
    /// Restarts the dotnetcloud systemd service.
    /// </summary>
    /// <returns><c>true</c> if systemctl exited successfully; <c>false</c> otherwise.</returns>
    public static bool RestartService()
    {
        if (!ServiceFileExists())
        {
            return false;
        }

        return RunSystemctl("restart dotnetcloud.service");
    }

    private static bool RunSystemctl(string arguments)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo("systemctl", arguments)
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            });
            process?.WaitForExit();
            return process?.ExitCode == 0;
        }
        catch
        {
            // Best-effort — systemctl may not be available in containers or during tests.
            return false;
        }
    }
}
