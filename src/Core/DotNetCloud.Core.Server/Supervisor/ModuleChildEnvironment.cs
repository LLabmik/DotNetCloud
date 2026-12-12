using System.Diagnostics;

namespace DotNetCloud.Core.Server.Supervisor;

/// <summary>
/// Builds the environment block a module host process is started with.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="ProcessStartInfo.Environment"/> is seeded from the <em>core process's</em> environment
/// when <see cref="ProcessStartInfo.UseShellExecute"/> is <see langword="false"/>. Production
/// installs set <c>ConnectionStrings__DefaultConnection</c>, <c>DOTNETCLOUD_CONFIG_DIR</c> and
/// <c>DOTNETCLOUD_DATA_DIR</c> as process variables, so without this step every module — including a
/// store package — could read the core's database password from its own environment.
/// </para>
/// <para>
/// The child gets a small allow-list of values it needs to run .NET (loader paths, temp directory,
/// locale, Windows system directories) plus exactly the module variables the supervisor decided to
/// pass. Everything else is dropped.
/// </para>
/// </remarks>
internal static class ModuleChildEnvironment
{
    /// <summary>
    /// Variables inherited from the core process because a .NET host or the OS loader needs them.
    /// Deliberately excludes anything that can carry credentials or core topology.
    /// </summary>
    private static readonly string[] InheritedVariables =
    [
        // POSIX process basics.
        "PATH",
        "HOME",
        "TMPDIR",
        "LANG",
        "LC_ALL",
        "LC_CTYPE",
        "TZ",

        // Windows process basics (ignored on other platforms).
        "SystemRoot",
        "windir",
        "SystemDrive",
        "COMSPEC",
        "PATHEXT",
        "TEMP",
        "TMP",
        "USERPROFILE",
        "HOMEDRIVE",
        "HOMEPATH",
        "APPDATA",
        "LOCALAPPDATA",
        "ProgramData",
        "ProgramFiles",
        "ProgramFiles(x86)",
        "NUMBER_OF_PROCESSORS",
        "PROCESSOR_ARCHITECTURE",
        "PROCESSOR_IDENTIFIER",

        // .NET runtime / host resolution.
        "DOTNET_ROOT",
        "DOTNET_ROOT(x86)",
        "DOTNET_ROOT_X64",
        "DOTNET_ROOT_ARM64",
        "DOTNET_HOST_PATH",
        "DOTNET_CLI_HOME",
        "DOTNET_SYSTEM_GLOBALIZATION_INVARIANT",

        // Environment name only — no secrets. Module hosts report it and load appsettings by it.
        "ASPNETCORE_ENVIRONMENT",
        "DOTNET_ENVIRONMENT",
    ];

    /// <summary>
    /// Applies the allow-listed inherited variables and <paramref name="moduleVariables"/> to
    /// <paramref name="startInfo"/>, removing every other inherited variable first.
    /// </summary>
    /// <param name="startInfo">The process start information to normalise.</param>
    /// <param name="moduleVariables">The supervisor-decided module variables.</param>
    /// <param name="moduleId">
    /// The module being launched. When supplied, configuration variables for that module's own
    /// section (for example <c>Files__Collabora__ServerUrl</c> for <c>dotnetcloud.files</c>) are
    /// forwarded. A host historically inherited these from the core process, which is how
    /// settings that exist only in <c>/etc/dotnetcloud/env</c> reached the module.
    /// </param>
    internal static void Apply(
        ProcessStartInfo startInfo,
        IReadOnlyDictionary<string, string> moduleVariables,
        string? moduleId = null)
    {
        ArgumentNullException.ThrowIfNull(startInfo);
        ArgumentNullException.ThrowIfNull(moduleVariables);

        startInfo.Environment.Clear();

        foreach (var name in InheritedVariables)
        {
            var value = Environment.GetEnvironmentVariable(name);
            if (!string.IsNullOrEmpty(value))
            {
                startInfo.Environment[name] = value;
            }
        }

        // Only the module's own configuration section, never the core's.
        if (!string.IsNullOrWhiteSpace(moduleId))
        {
            var prefix = GetModuleConfigPrefix(moduleId);
            foreach (System.Collections.DictionaryEntry entry in Environment.GetEnvironmentVariables())
            {
                if (entry.Key is string name &&
                    entry.Value is string value &&
                    name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    startInfo.Environment[name] = value;
                }
            }
        }

        foreach (var (name, value) in moduleVariables)
        {
            startInfo.Environment[name] = value;
        }
    }

    /// <summary>
    /// Returns the configuration prefix for a module id: <c>dotnetcloud.files</c> becomes
    /// <c>Files__</c>, <c>net.vendor.whiteboard</c> becomes <c>Whiteboard__</c>.
    /// </summary>
    /// <param name="moduleId">The module id.</param>
    /// <returns>The prefix used by environment-based configuration.</returns>
    internal static string GetModuleConfigPrefix(string moduleId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(moduleId);

        var lastSegment = moduleId;
        var lastDot = moduleId.LastIndexOf('.');
        if (lastDot >= 0 && lastDot + 1 < moduleId.Length)
        {
            lastSegment = moduleId[(lastDot + 1)..];
        }

        return char.ToUpperInvariant(lastSegment[0]) + lastSegment[1..] + "__";
    }
}
