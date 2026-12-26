using System.Runtime.InteropServices;

namespace DotNetCloud.Admin.Operations;

/// <summary>
/// Runtime paths and display values shared by the CLI and the core host when executing
/// administration operations.
/// </summary>
public sealed class AdminOperationsOptions
{
    private const string ModulesDirectoryEnvironmentVariable = "DOTNETCLOUD_MODULES_DIR";

    /// <summary>Directory that holds installed module directories.</summary>
    public string ModulesDirectory { get; init; } = ResolveModulesDirectory();

    /// <summary>Directory that holds the server's log files.</summary>
    public string LogDirectory { get; init; } = string.Empty;

    /// <summary>Configured HTTP port.</summary>
    public int HttpPort { get; init; } = 5080;

    /// <summary>Configured HTTPS port.</summary>
    public int HttpsPort { get; init; } = 5443;

    /// <summary>Whether HTTPS is enabled.</summary>
    public bool HttpsEnabled { get; init; } = true;

    /// <summary>Configured database provider label for display.</summary>
    public string DatabaseProvider { get; init; } = string.Empty;

    /// <summary>Configured enabled module ids for display.</summary>
    public IReadOnlyList<string> EnabledModules { get; init; } = [];

    /// <summary>PID file used by a non-hosted CLI probe, or empty to use the default path.</summary>
    public string PidFilePath { get; init; } = string.Empty;

    /// <summary>
    /// When set, service status probes the current process rather than a PID file, because the
    /// operation runs inside the core process itself.
    /// </summary>
    public bool HostedInCoreProcess { get; init; }

    /// <summary>DotNetCloud version for display.</summary>
    public string Version { get; init; } = string.Empty;

    /// <summary>Resolved PID file path used for service status.</summary>
    public string ResolvePidFilePath()
    {
        if (!string.IsNullOrWhiteSpace(PidFilePath))
        {
            return PidFilePath;
        }

        // On Linux system installs, use the FHS runtime directory so the path matches systemd.
        if (OperatingSystem.IsLinux() && Directory.Exists("/run"))
        {
            return "/run/dotnetcloud/dotnetcloud.pid";
        }

        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        if (!string.IsNullOrEmpty(appData))
        {
            return Path.Combine(appData, "dotnetcloud", "dotnetcloud.pid");
        }

        return Path.Combine(Path.GetTempPath(), "dotnetcloud", "dotnetcloud.pid");
    }

    /// <summary>Resolves the default modules directory.</summary>
    public static string ResolveModulesDirectory()
    {
        var configured = Environment.GetEnvironmentVariable(ModulesDirectoryEnvironmentVariable);
        var root = string.IsNullOrWhiteSpace(configured)
            ? Path.Combine(AppContext.BaseDirectory, "modules")
            : configured;

        return Path.GetFullPath(root);
    }

    /// <summary>Gets a short runtime description.</summary>
    public static string RuntimeDescription => RuntimeInformation.FrameworkDescription;

    /// <summary>Gets the OS description.</summary>
    public static string OsDescription => RuntimeInformation.OSDescription;

    /// <summary>Gets the process architecture.</summary>
    public static string Architecture => RuntimeInformation.OSArchitecture.ToString();
}
