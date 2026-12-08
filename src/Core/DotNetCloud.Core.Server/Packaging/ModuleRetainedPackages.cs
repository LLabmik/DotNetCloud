using System.IO;
using DotNetCloud.Core.Server.Supervisor;

namespace DotNetCloud.ModulePackaging;

/// <summary>
/// Keeps the verified package and its detached signature for every installed module.
/// </summary>
/// <remarks>
/// <para>
/// Rollback used to promote the retained binaries without re-checking them, so a version whose key
/// was revoked after install could still be restored, and anything able to write to the retained
/// directory could have tampered bytes promoted by an administrator (S-14). The retained copy under
/// <c>&lt;modules&gt;/.packages/&lt;id&gt;/&lt;version&gt;/</c> is what a rollback re-verifies before
/// promoting.
/// </para>
/// <para>
/// Like the staging and rollback slots, the root starts with a dot so module discovery never mistakes
/// it for an installed module.
/// </para>
/// </remarks>
internal static class ModuleRetainedPackages
{
    private const string RetainedDirectoryName = ".packages";

    /// <summary>Resolves the retained-package directory for one installed version.</summary>
    /// <param name="layout">The install layout (supplies the modules root).</param>
    /// <param name="moduleId">The module id.</param>
    /// <param name="version">The module version.</param>
    /// <returns>The absolute directory (not created).</returns>
    /// <exception cref="ModulePackageException">The id or version would resolve outside the root.</exception>
    public static string GetDirectory(ModuleInstallLayout layout, string moduleId, string version)
    {
        ArgumentNullException.ThrowIfNull(layout);

        var retainedRoot = Path.Combine(layout.ModulesRoot, RetainedDirectoryName);
        var candidate = Path.Combine(retainedRoot, moduleId, version);

        if (!PathContainment.TryResolveWithin(retainedRoot, candidate, out var resolved))
        {
            throw new ModulePackageException(
                $"Module '{moduleId}' version '{version}' resolves outside the retained-package directory.");
        }

        return resolved;
    }

    /// <summary>Finds the retained package a rollback should re-verify.</summary>
    /// <param name="layout">The install layout.</param>
    /// <param name="moduleId">The module id.</param>
    /// <param name="version">The module version.</param>
    /// <returns>
    /// The retained package path and signature path (when present), or <see langword="null"/> when
    /// there is no usable retained copy.
    /// </returns>
    public static (string PackagePath, string? SignaturePath)? Find(
        ModuleInstallLayout layout, string moduleId, string version)
    {
        var directory = GetDirectory(layout, moduleId, version);

        if (!Directory.Exists(directory))
        {
            return null;
        }

        var packages = Directory.GetFiles(directory, "*.dncpkg");

        // Exactly one retained package per (id, version); anything else is not something to promote.
        if (packages.Length != 1)
        {
            return null;
        }

        var signaturePath = ModulePackageFormat.GetSignaturePath(packages[0]);
        return (packages[0], File.Exists(signaturePath) ? signaturePath : null);
    }

    /// <summary>
    /// Copies the verified package (and its signature) into the retained-package directory.
    /// </summary>
    /// <param name="layout">The install layout.</param>
    /// <param name="moduleId">The module id.</param>
    /// <param name="version">The module version.</param>
    /// <param name="packagePath">The verified package that was installed.</param>
    /// <param name="signaturePath">The detached signature, when one accompanied the package.</param>
    /// <returns>The retained package path.</returns>
    public static string Save(
        ModuleInstallLayout layout,
        string moduleId,
        string version,
        string packagePath,
        string? signaturePath)
    {
        var directory = GetDirectory(layout, moduleId, version);
        Directory.CreateDirectory(directory);

        var fileName = Path.GetFileName(packagePath);
        if (!ModulePackageFormat.TryParseFileName(fileName, out var fileId, out var fileVersion)
            || !string.Equals(fileId, moduleId, StringComparison.Ordinal)
            || !string.Equals(fileVersion, version, StringComparison.Ordinal))
        {
            // Never derive a retained file name from an unvalidated path segment.
            fileName = $"{moduleId}-{version}.dncpkg";
        }

        var target = Path.Combine(directory, fileName);
        File.Copy(packagePath, target, overwrite: true);

        var signatureTarget = ModulePackageFormat.GetSignaturePath(target);
        var signatureSource = signaturePath ?? ModulePackageFormat.GetSignaturePath(packagePath);

        if (File.Exists(signatureSource))
        {
            File.Copy(signatureSource, signatureTarget, overwrite: true);
        }
        else
        {
            TryDelete(signatureTarget);
        }

        return target;
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best effort: a stale signature is overwritten by the next install.
        }
    }
}
