using DotNetCloud.Core.Modules.Supervisor;
using DotNetCloud.Core.Server.Supervisor;

namespace DotNetCloud.ModulePackaging;

/// <summary>
/// Resolves the directories the installer works in and performs the contained moves between them.
/// </summary>
/// <remarks>
/// <code>
/// &lt;modules&gt;/
/// ├── &lt;moduleId&gt;/                        live install (what the supervisor discovers)
/// ├── .staging/&lt;moduleId&gt;/&lt;guid&gt;/         in-flight extraction (never discovered)
/// └── .previous/&lt;moduleId&gt;/&lt;version&gt;/     one retained generation, for rollback
/// </code>
/// Both working roots start with a dot, and the discovery service skips dot-directories, so an
/// in-flight or retained tree can never be mistaken for an installed module.
/// </remarks>
internal sealed class ModuleInstallLayout
{
    private const string StagingDirectoryName = ".staging";
    private const string PreviousDirectoryName = ".previous";
    private const string DevDirectoryName = ".dev";
    private const string ModulesDirectoryEnvironmentVariable = "DOTNETCLOUD_MODULES_DIR";

    /// <summary>Initializes a new instance of the <see cref="ModuleInstallLayout"/> class.</summary>
    /// <param name="options">Supervisor options supplying the modules directory.</param>
    public ModuleInstallLayout(ProcessSupervisorOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        var configured = Environment.GetEnvironmentVariable(ModulesDirectoryEnvironmentVariable);
        if (string.IsNullOrWhiteSpace(configured))
        {
            configured = string.IsNullOrWhiteSpace(options.ModulesDirectory) ? "modules" : options.ModulesDirectory;
        }

        ModulesRoot = Path.IsPathRooted(configured)
            ? Path.GetFullPath(configured)
            : Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, configured));
    }

    /// <summary>Gets the root that holds the live module directories.</summary>
    public string ModulesRoot { get; }

    /// <summary>
    /// Creates a fresh staging root for one install attempt.
    /// </summary>
    /// <param name="moduleId">The module id.</param>
    /// <returns>The empty staging directory (contained under <see cref="ModulesRoot"/>).</returns>
    public string CreateStagingRoot(string moduleId)
    {
        var stagingBase = Path.Combine(ModulesRoot, StagingDirectoryName);
        var root = Path.Combine(stagingBase, moduleId, Guid.CreateVersion7().ToString("N"));

        // A module id is user-supplied: the staging tree must stay inside the staging root.
        if (!PathContainment.TryResolveWithin(stagingBase, root, out _))
        {
            throw new ModulePackageException(
                $"Module id '{moduleId}' resolves outside the modules directory.");
        }

        Directory.CreateDirectory(root);
        return root;
    }

    /// <summary>
    /// Moves the current live install into the retained-previous slot.
    /// </summary>
    /// <param name="moduleId">The module id.</param>
    /// <param name="version">The version being replaced, used as the retained slot name.</param>
    /// <param name="keepVersionIdentity">
    /// When <see langword="false"/> the directory is parked in staging instead of the rollback slot
    /// (used by an explicit rollback, which discards the version it replaces).
    /// </param>
    /// <returns>The parked directory, or <see langword="null"/> when there was nothing to move.</returns>
    public string? ArchiveCurrent(string moduleId, string? version, bool keepVersionIdentity = true)
    {
        var live = GetModuleDirectory(moduleId);
        if (!Directory.Exists(live))
        {
            return null;
        }

        string target;
        if (keepVersionIdentity)
        {
            // Exactly one generation is retained, so stale slots are cleared first.
            var previousBase = Path.Combine(ModulesRoot, PreviousDirectoryName);
            var previousRoot = Path.Combine(previousBase, moduleId);

            // A module id is user-supplied: the retained slot must stay inside the rollback root.
            if (!PathContainment.TryResolveWithin(previousBase, previousRoot, out _))
            {
                throw new ModulePackageException(
                    $"Module id '{moduleId}' resolves outside the modules directory.");
            }

            if (Directory.Exists(previousRoot))
            {
                Directory.Delete(previousRoot, recursive: true);
            }

            target = Path.Combine(previousRoot, version ?? "unknown");

            // The version comes from a package manifest: the retained slot must stay inside the
            // rollback directory (a value containing ".." would otherwise walk out of it).
            if (!PathContainment.TryResolveWithin(previousRoot, target, out _))
            {
                throw new ModulePackageException(
                    $"Module version '{version}' resolves outside the rollback directory.");
            }
        }
        else
        {
            target = Path.Combine(CreateStagingRoot(moduleId), "displaced");
        }

        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        Directory.Move(live, target);
        return target;
    }

    /// <summary>
    /// Promotes a staged install root to the live module directory.
    /// </summary>
    /// <param name="stagedRoot">The staged install tree.</param>
    /// <param name="moduleId">The module id (the live directory name).</param>
    public void Promote(string stagedRoot, string moduleId)
    {
        var live = GetModuleDirectory(moduleId);

        if (Directory.Exists(live))
        {
            throw new IOException($"'{live}' already exists; the current install must be archived first.");
        }

        Directory.CreateDirectory(ModulesRoot);
        Directory.Move(stagedRoot, live);
    }

    /// <summary>
    /// Promotes the retained version back to the live module directory.
    /// </summary>
    /// <param name="moduleId">The module id.</param>
    /// <param name="retainedDirectory">The retained version directory.</param>
    public void PromotePrevious(string moduleId, string retainedDirectory)
    {
        var live = GetModuleDirectory(moduleId);

        if (Directory.Exists(live))
        {
            throw new IOException($"'{live}' already exists; the current install must be archived first.");
        }

        Directory.Move(retainedDirectory, live);

        // The slot is now empty; remove it so a second rollback reports "nothing retained".
        var previousBase = Path.Combine(ModulesRoot, PreviousDirectoryName);
        var previousRoot = Path.Combine(previousBase, moduleId);

        // A module id is user-supplied: the retained slot must stay inside the rollback root.
        if (!PathContainment.TryResolveWithin(previousBase, previousRoot, out _))
        {
            throw new ModulePackageException(
                $"Module id '{moduleId}' resolves outside the modules directory.");
        }

        TryDeleteDirectory(previousRoot);
    }

    /// <summary>
    /// Restores a parked directory to the live module directory, replacing whatever is there.
    /// </summary>
    /// <param name="parkedDirectory">The directory returned by <see cref="ArchiveCurrent"/>.</param>
    /// <param name="moduleId">The module id.</param>
    public void Restore(string? parkedDirectory, string moduleId)
    {
        var live = GetModuleDirectory(moduleId);

        if (parkedDirectory is null || !Directory.Exists(parkedDirectory))
        {
            return;
        }

        TryDeleteDirectory(live);
        Directory.Move(parkedDirectory, live);
    }

    /// <summary>
    /// Finds the single retained version of a module.
    /// </summary>
    /// <param name="moduleId">The module id.</param>
    /// <returns>The retained directory and version, or <see langword="null"/> when there is none.</returns>
    public (string Directory, string Version)? FindPrevious(string moduleId)
    {
        var previousBase = Path.Combine(ModulesRoot, PreviousDirectoryName);
        var previousRoot = Path.Combine(previousBase, moduleId);

        // A module id is user-supplied: refuse to read outside the retained-previous root.
        if (!PathContainment.TryResolveWithin(previousBase, previousRoot, out _))
        {
            return null;
        }

        if (!Directory.Exists(previousRoot))
        {
            return null;
        }

        var directories = Directory.GetDirectories(previousRoot);
        if (directories.Length != 1)
        {
            return null;
        }

        return (directories[0], Path.GetFileName(directories[0]));
    }

    /// <summary>Deletes a staging tree (or a parked directory) that is no longer needed.</summary>
    /// <param name="path">The directory to remove.</param>
    public void DeleteStaging(string? path)
    {
        if (path is null)
        {
            return;
        }

        TryDeleteDirectory(path);
    }

    /// <summary>Deletes the live module directory of a module that failed its first install.</summary>
    /// <param name="moduleId">The module id.</param>
    public void DeleteLive(string moduleId) => TryDeleteDirectory(GetModuleDirectory(moduleId));

    /// <summary>
    /// Resolves the development workspace of a module: <c>&lt;ModulesRoot&gt;/.dev/&lt;moduleId&gt;</c>.
    /// </summary>
    /// <remarks>
    /// Everything <c>dotnetcloud module dev</c> owns lives under this root: the staged build, the one
    /// previous build and <c>state.json</c>. It starts with a dot, so module discovery skips it and a
    /// half-swapped tree can never be mistaken for an install; an operator can delete the whole
    /// workspace.
    /// </remarks>
    /// <param name="moduleId">The module id.</param>
    /// <returns>The absolute dev root.</returns>
    /// <exception cref="ModulePackageException">The id would resolve outside the dev root.</exception>
    public string GetDevRoot(string moduleId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(moduleId);

        var devBase = Path.Combine(ModulesRoot, DevDirectoryName);
        var candidate = Path.Combine(devBase, moduleId);
        if (!PathContainment.TryResolveWithin(devBase, candidate, out var resolved))
        {
            throw new ModulePackageException($"Module id '{moduleId}' resolves outside the modules directory.");
        }

        return resolved;
    }

    /// <summary>Creates a fresh staging root for one dev deploy.</summary>
    /// <param name="moduleId">The module id.</param>
    /// <returns>The empty staging directory, contained under the dev root.</returns>
    public string CreateDevStagingRoot(string moduleId)
    {
        var root = Path.Combine(GetDevRoot(moduleId), "staging", Guid.CreateVersion7().ToString("N"));
        Directory.CreateDirectory(root);
        return root;
    }

    /// <summary>
    /// The single dev-only rollback slot: <c>&lt;ModulesRoot&gt;/.dev/&lt;moduleId&gt;/previous</c>.
    /// </summary>
    /// <remarks>
    /// Deliberately not <c>.previous/&lt;moduleId&gt;/&lt;version&gt;</c>: that slot is what
    /// <c>dotnetcloud module rollback</c> restores, and a dev build must never become a rollback
    /// target.
    /// </remarks>
    /// <param name="moduleId">The module id.</param>
    /// <returns>The absolute previous-dev-build directory.</returns>
    public string GetDevPreviousDirectory(string moduleId) =>
        Path.Combine(GetDevRoot(moduleId), "previous");

    /// <summary>The file recording which build a module is running in development.</summary>
    /// <param name="moduleId">The module id.</param>
    /// <returns>The absolute <c>state.json</c> path.</returns>
    public string GetDevStateFilePath(string moduleId) =>
        Path.Combine(GetDevRoot(moduleId), "state.json");

    /// <summary>
    /// Moves the live install into the dev-only rollback slot, replacing what was there.
    /// </summary>
    /// <param name="moduleId">The module id.</param>
    /// <returns>The directory the live install was parked in, or <see langword="null"/> when there was nothing to move.</returns>
    public string? MoveLiveToDevPrevious(string moduleId)
    {
        var live = GetModuleDirectory(moduleId);
        if (!Directory.Exists(live))
        {
            return null;
        }

        var target = GetDevPreviousDirectory(moduleId);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        TryDeleteDirectory(target);
        Directory.Move(live, target);
        return target;
    }

    /// <summary>
    /// Resolves <c>&lt;ModulesRoot&gt;/&lt;moduleId&gt;</c>, refusing to escape the root.
    /// </summary>
    /// <param name="moduleId">The module id.</param>
    /// <returns>The absolute module directory.</returns>
    /// <exception cref="ModulePackageException">The id would resolve outside the modules root.</exception>
    public string GetModuleDirectory(string moduleId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(moduleId);

        var candidate = Path.Combine(ModulesRoot, moduleId);
        if (!PathContainment.TryResolveWithin(ModulesRoot, candidate, out var resolved))
        {
            throw new ModulePackageException($"Module id '{moduleId}' resolves outside the modules directory.");
        }

        return resolved;
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best effort: a leftover staging tree is not an install failure.
        }
    }
}
