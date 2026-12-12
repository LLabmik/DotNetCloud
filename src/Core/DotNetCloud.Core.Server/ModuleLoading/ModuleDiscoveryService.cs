using System.Security.Cryptography;
using System.Text.Json;
using DotNetCloud.Core.Modules.Supervisor;
using DotNetCloud.Core.Server.Supervisor;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace DotNetCloud.Core.Server.ModuleLoading;

/// <summary>
/// Discovered module information from the filesystem.
/// </summary>
/// <param name="ModuleId">The module identifier derived from the directory name.</param>
/// <param name="ExecutablePath">The full path to the module's executable.</param>
/// <param name="ManifestPath">The full path to the module's manifest.json, or null if not found.</param>
/// <param name="ModuleDirectory">The full path to the module's root directory.</param>
internal sealed record DiscoveredModule(
    string ModuleId,
    string ExecutablePath,
    string? ManifestPath,
    string ModuleDirectory);

/// <summary>
/// Discovers module binaries on the filesystem by scanning the configured modules directory.
/// </summary>
/// <remarks>
/// <para>
/// <b>Module Directory Convention:</b>
/// <code>
/// modules/
/// ├── dotnetcloud.files/
/// │   ├── dotnetcloud.files.dll        (or .exe)
/// │   ├── manifest.json                (optional, also supports code-based manifest)
/// │   └── appsettings.json             (optional module-specific config)
/// ├── dotnetcloud.chat/
/// │   ├── dotnetcloud.chat.dll
/// │   ├── manifest.json
/// │   └── appsettings.json
/// └── org.example.custom/
///     ├── org.example.custom.dll
///     └── manifest.json
/// </code>
/// </para>
/// <para>
/// Each module subdirectory name is used as the module identifier.
/// The module executable is expected to match the directory name with a .dll extension.
/// </para>
/// </remarks>
internal sealed class ModuleDiscoveryService
{
    private readonly ILogger<ModuleDiscoveryService> _logger;
    private readonly ProcessSupervisorOptions _options;

    public ModuleDiscoveryService(
        ILogger<ModuleDiscoveryService> logger,
        IOptions<ProcessSupervisorOptions> options)
    {
        _logger = logger;
        _options = options.Value;
    }

    /// <summary>
    /// Scans the modules directory and returns all discovered modules.
    /// </summary>
    /// <returns>A list of discovered module information.</returns>
    public IReadOnlyList<DiscoveredModule> DiscoverModules()
    {
        var modulesDir = GetModulesDirectory();

        if (!Directory.Exists(modulesDir))
        {
            _logger.LogInformation("Modules directory not found at {Path}, creating it", modulesDir);
            Directory.CreateDirectory(modulesDir);
            return [];
        }

        var discovered = new List<DiscoveredModule>();

        foreach (var moduleDir in Directory.GetDirectories(modulesDir))
        {
            // Dot-directories are installer working areas (".staging", ".previous"), never live
            // modules. Skipping them keeps a half-extracted tree out of discovery and the log.
            if (Path.GetFileName(moduleDir).StartsWith('.'))
            {
                continue;
            }

            var module = TryDiscoverModule(moduleDir);
            if (module is not null)
            {
                discovered.Add(module);
                _logger.LogInformation(
                    "Discovered module {ModuleId} at {Path}",
                    module.ModuleId, module.ExecutablePath);
            }
        }

        _logger.LogInformation("Module discovery complete: {Count} modules found in {Path}",
            discovered.Count, modulesDir);

        return discovered;
    }

    /// <summary>
    /// Discovers a single module from a specific directory.
    /// </summary>
    /// <param name="moduleId">The expected module identifier.</param>
    /// <returns>The discovered module, or null if not found.</returns>
    public DiscoveredModule? DiscoverModule(string moduleId)
    {
        ArgumentNullException.ThrowIfNull(moduleId);

        var modulesDir = Path.GetFullPath(GetModulesDirectory());
        var moduleDir = Path.GetFullPath(Path.Combine(modulesDir, moduleId));

        // Prevent path traversal: the resolved module directory must be within the modules root.
        // This is a single boolean guard (not an inline chain of comparisons) so the value is known
        // to be contained on the fall-through path — for humans and for static analysis alike. Every
        // later use of `moduleDir` is dominated by it.
        if (!PathContainment.TryResolveWithin(modulesDir, moduleDir, out _))
        {
            _logger.LogWarning(
                "Path traversal blocked for module {ModuleId}: resolved path {Path} is outside modules directory",
                LogSanitizer.Sanitize(moduleId), LogSanitizer.Sanitize(moduleDir));
            return null;
        }

        if (!Directory.Exists(moduleDir))
        {
            // An absent directory is a fact, not a fault: a module can be Enabled in the database and
            // simply not installed on this host, which is the normal state of a partial install. It is
            // logged at debug so the per-second status reconcile pass cannot fill the log with it; the
            // callers that care (explicit start, restart, the reconcile loop) report it in context.
            _logger.LogDebug(
                "Module directory not found for {ModuleId} at {Path}",
                LogSanitizer.Sanitize(moduleId), LogSanitizer.Sanitize(moduleDir));
            return null;
        }

        return TryDiscoverModule(moduleDir);
    }

    /// <summary>
    /// Deletes a module's installation directory (uninstall).
    /// </summary>
    /// <param name="moduleId">The module identifier, which is also the directory name.</param>
    /// <returns><see langword="true"/> when a directory existed and was deleted.</returns>
    /// <remarks>
    /// The path is resolved through <see cref="DiscoverModule(string)"/>, so the same traversal guard
    /// that protects discovery also protects deletion: a module id may never resolve outside the
    /// modules root, and the root itself is never deleted.
    /// </remarks>
    public bool RemoveModuleDirectory(string moduleId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(moduleId);

        var discovered = DiscoverModule(moduleId);
        if (discovered is null)
        {
            return false;
        }

        var modulesRoot = Path.GetFullPath(GetModulesDirectory());
        var moduleDirectory = Path.GetFullPath(discovered.ModuleDirectory);

        // Defence in depth: the id already went through the containment guard in DiscoverModule, so
        // the delete target can never resolve outside the modules root; this re-check keeps the
        // deletion safe if that ever changes.
        var relative = Path.GetRelativePath(modulesRoot, moduleDirectory);
        var firstSegment = relative.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar])[0];
        if (string.Equals(relative, ".", StringComparison.Ordinal)
            || Path.IsPathRooted(relative)
            || string.Equals(firstSegment, "..", StringComparison.Ordinal))
        {
            _logger.LogWarning(
                "Refusing to delete {Path}: it is not inside the modules directory {Root}",
                LogSanitizer.Sanitize(moduleDirectory), LogSanitizer.Sanitize(modulesRoot));
            return false;
        }

        try
        {
            Directory.Delete(moduleDirectory, recursive: true);
            _logger.LogInformation(
                "Deleted module directory for {ModuleId} at {Path}",
                LogSanitizer.Sanitize(moduleId), LogSanitizer.Sanitize(moduleDirectory));
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogError(
                ex,
                "Could not delete the module directory for {ModuleId} at {Path}",
                LogSanitizer.Sanitize(moduleId),
                LogSanitizer.Sanitize(moduleDirectory));
            return false;
        }
    }

    /// <summary>
    /// Re-checks an installed package against the hash recorded at install time.
    /// </summary>
    /// <remarks>
    /// The install-time signature check only proves what was installed. Modules run as the same OS
    /// user as the core, so one module could rewrite another's assembly and wait for a restart.
    /// A module without a receipt (a bundled or development module) is trusted as before.
    /// </remarks>
    private bool VerifyInstalledBinary(string moduleDir, string executablePath, string moduleId)
    {
        var receiptPath = Path.Combine(moduleDir, "install-receipt.json");
        if (!File.Exists(receiptPath))
        {
            return true;
        }

        try
        {
            using var receipt = JsonDocument.Parse(File.ReadAllText(receiptPath));
            var expected = receipt.RootElement.TryGetProperty("entryPointSha256", out var lower)
                ? lower.GetString()
                : receipt.RootElement.TryGetProperty("EntryPointSha256", out var upper) ? upper.GetString() : null;

            if (string.IsNullOrWhiteSpace(expected))
            {
                return true;
            }

            using var stream = File.OpenRead(executablePath);
            var actual = Convert.ToHexString(SHA256.HashData(stream));
            if (string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            _logger.LogError(
                "Refusing to launch module {ModuleId}: {Path} does not match the install receipt. Reinstall the module from a verified package.",
                LogSanitizer.Sanitize(moduleId),
                LogSanitizer.Sanitize(executablePath));
            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            _logger.LogError(ex,
                "Refusing to launch module {ModuleId}: its install receipt could not be verified.",
                LogSanitizer.Sanitize(moduleId));
            return false;
        }
    }

    private DiscoveredModule? TryDiscoverModule(string moduleDir)
    {
        var dirName = Path.GetFileName(moduleDir);
        var moduleId = dirName;

        // Look for executable matching directory name
        var dllPath = Path.Combine(moduleDir, $"{dirName}.dll");
        var exePath = Path.Combine(moduleDir, $"{dirName}.exe");

        string? executablePath = null;
        if (File.Exists(dllPath))
        {
            executablePath = dllPath;
        }
        else if (File.Exists(exePath))
        {
            executablePath = exePath;
        }

        if (executablePath is null)
        {
            _logger.LogWarning(
                "No executable found for module {ModuleId} in {Path}. Expected {DllName} or {ExeName}",
                LogSanitizer.Sanitize(moduleId),
                LogSanitizer.Sanitize(moduleDir),
                LogSanitizer.Sanitize($"{dirName}.dll"),
                LogSanitizer.Sanitize($"{dirName}.exe"));
            return null;
        }

        if (!VerifyInstalledBinary(moduleDir, executablePath, moduleId))
        {
            return null;
        }

        // Look for manifest.json
        var manifestPath = Path.Combine(moduleDir, "manifest.json");
        if (!File.Exists(manifestPath))
        {
            manifestPath = null;
        }

        return new DiscoveredModule(moduleId, executablePath, manifestPath, moduleDir);
    }

    private string GetModulesDirectory()
    {
        var path = _options.ModulesDirectory;

        // If relative, resolve against application base directory
        if (!Path.IsPathRooted(path))
        {
            path = Path.Combine(AppContext.BaseDirectory, path);
        }

        return path;
    }
}
