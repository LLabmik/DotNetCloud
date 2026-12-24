using System.Diagnostics;
using System.Security;

namespace DotNetCloud.Core.Server.AdminCli;

/// <summary>Availability snapshot for the Admin CLI feature.</summary>
/// <param name="Enabled">Whether the feature flag is on.</param>
/// <param name="Available">Whether the CLI binary is present and executable.</param>
/// <param name="Reason">Human-readable reason when unavailable.</param>
/// <param name="CliPath">Resolved CLI binary path, when found.</param>
public sealed record AdminCliAvailability(bool Enabled, bool Available, string? Reason, string? CliPath);

/// <summary>
/// Resolves the CLI binary, its working directory and the child-process environment on Linux and
/// Windows.
/// </summary>
public static class AdminCliEnvironment
{
    private static readonly string[] ForwardedVariables =
    [
        "DOTNETCLOUD_CONFIG_DIR",
        "DOTNETCLOUD_DATA_DIR",
        "DOTNETCLOUD_LOG_DIR",
        "DOTNETCLOUD_MODULES_DIR",
        "DOTNETCLOUD_INSTALL_DIR",
        "DOTNETCLOUD_SERVICE_USER",
        "DOTNETCLOUD_SERVICE_NAME",
        "DOTNETCLOUD_POSTGRES_ADMIN_CONNECTION",
        "ConnectionStrings__DefaultConnection",
        "Database__Provider",
        "DOTNET_ROOT",
        "DOTNET_ENVIRONMENT",
        "PATH",
        "HOME",
        "USERPROFILE",
        "TMPDIR",
        "TEMP",
        "TMP",
        "ProgramData",
        "APPDATA",
        "LOCALAPPDATA",
        "SystemRoot",
        "WINDIR",
        "SystemDrive",
        "ComSpec"
    ];

    /// <summary>
    /// Resolves the CLI binary path for the current platform; returns <see langword="null"/> when
    /// it does not exist or is not executable.
    /// </summary>
    public static string? ResolveCliPath(AdminCliOptions options)
    {
        foreach (var candidate in GetCandidatePaths(options))
        {
            if (IsExecutableFile(candidate, out var full))
            {
                return full;
            }
        }

        return null;
    }

    /// <summary>Gets the candidate CLI paths in priority order.</summary>
    internal static IEnumerable<string> GetCandidatePaths(AdminCliOptions options)
    {
        if (!string.IsNullOrWhiteSpace(options.CliPath))
        {
            // An explicitly configured path is authoritative — do not silently fall back to
            // another binary when it is wrong.
            yield return options.CliPath;
            yield break;
        }

        if (OperatingSystem.IsWindows())
        {
            // Default install layout: server lives in <install>\server, CLI is a sibling.
            yield return Path.Combine(AppContext.BaseDirectory, "..", "dotnetcloud.exe");
            yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "DotNetCloud", "dotnetcloud.exe");
        }
        else
        {
            yield return "/opt/dotnetcloud/dotnetcloud";
            yield return Path.Combine(AppContext.BaseDirectory, "..", "dotnetcloud");
        }
    }

    /// <summary>Returns the availability state for the current options/configuration.</summary>
    public static AdminCliAvailability GetAvailability(AdminCliOptions options)
    {
        if (!options.Enabled)
        {
            return new AdminCliAvailability(false, false, "Admin CLI is disabled in server configuration.", null);
        }

        var path = ResolveCliPath(options);
        if (path is null)
        {
            var configured = string.IsNullOrWhiteSpace(options.CliPath)
                ? "default install path"
                : options.CliPath;
            return new AdminCliAvailability(true, false, $"The dotnetcloud CLI binary was not found at the {configured}.", null);
        }

        return new AdminCliAvailability(true, true, null, path);
    }

    /// <summary>
    /// Builds the <see cref="ProcessStartInfo"/> used to launch the CLI. Arguments are passed via
    /// <see cref="ProcessStartInfo.ArgumentList"/> (never a shell).
    /// </summary>
    public static ProcessStartInfo CreateStartInfo(
        string cliPath,
        IReadOnlyList<string> arguments,
        AdminCliOptions options,
        out string workingDirectory)
    {
        workingDirectory = Path.GetDirectoryName(cliPath) ?? AppContext.BaseDirectory;

        var startInfo = new ProcessStartInfo
        {
            FileName = cliPath,
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            StandardOutputEncoding = new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            StandardErrorEncoding = new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false)
        };

        var configDir = !string.IsNullOrWhiteSpace(options.ConfigDir)
            ? options.ConfigDir
            : Environment.GetEnvironmentVariable("DOTNETCLOUD_CONFIG_DIR");

        // --config-dir is accepted anywhere on the command line; pass it explicitly when configured
        // so the CLI (especially on Windows) does not fall back to a user-local directory.
        if (!string.IsNullOrWhiteSpace(options.ConfigDir))
        {
            startInfo.ArgumentList.Add("--config-dir");
            startInfo.ArgumentList.Add(options.ConfigDir);
        }

        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        // Environment allowlist: start from an empty environment, then forward only known variables.
        startInfo.Environment.Clear();
        foreach (var name in ForwardedVariables)
        {
            var value = Environment.GetEnvironmentVariable(name);
            if (value is not null)
            {
                startInfo.Environment[name] = value;
            }
        }

        if (!string.IsNullOrWhiteSpace(configDir))
        {
            startInfo.Environment["DOTNETCLOUD_CONFIG_DIR"] = configDir;
        }

        if (!string.IsNullOrWhiteSpace(options.CliPath))
        {
            startInfo.Environment["DOTNETCLOUD_INSTALL_DIR"] = workingDirectory;
        }

        startInfo.Environment["DOTNETCLOUD_NO_SUDO"] = "1";
        startInfo.Environment["DOTNETCLOUD_FORCE_COLOR"] = "1";
        return startInfo;
    }

    private static bool IsExecutableFile(string candidate, out string fullPath)
    {
        fullPath = string.Empty;
        if (string.IsNullOrWhiteSpace(candidate) || candidate.Contains('\0'))
        {
            return false;
        }

        try
        {
            fullPath = Path.GetFullPath(candidate);
            if (!File.Exists(fullPath))
            {
                fullPath = string.Empty;
                return false;
            }

            var attributes = File.GetAttributes(fullPath);
            if ((attributes & FileAttributes.Directory) != 0)
            {
                fullPath = string.Empty;
                return false;
            }

            if (!OperatingSystem.IsWindows())
            {
                var mode = File.GetUnixFileMode(fullPath);
                const UnixFileMode anyExecute = UnixFileMode.UserExecute
                    | UnixFileMode.GroupExecute
                    | UnixFileMode.OtherExecute;
                if ((mode & anyExecute) == 0)
                {
                    fullPath = string.Empty;
                    return false;
                }
            }

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or SecurityException)
        {
            fullPath = string.Empty;
            return false;
        }
    }
}
