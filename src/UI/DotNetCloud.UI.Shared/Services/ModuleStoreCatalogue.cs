using DotNetCloud.Core.DTOs;
using DotNetCloud.Core.Server.ModuleLoading;

namespace DotNetCloud.UI.Shared.Services;

/// <summary>
/// One module in the admin store catalogue, together with every version the configured source lists.
/// </summary>
/// <remarks>
/// A store index lists one entry per published version, so the same module appears several times.
/// The admin page shows one row per module and reveals the remaining versions on demand.
/// </remarks>
/// <param name="ModuleId">The module id shared by every listed version.</param>
/// <param name="Versions">The listed versions for the module, newest first.</param>
public sealed record ModuleStoreCatalogueEntry(
    string ModuleId,
    IReadOnlyList<ModuleStorePackageDto> Versions)
{
    /// <summary>Gets the version the collapsed module row shows.</summary>
    /// <remarks>
    /// The newest version that is still published wins, because a withdrawn version cannot be
    /// installed and would hide the version an administrator may legitimately choose. When every
    /// version is withdrawn the newest one is still shown so the module remains visible and its
    /// version list can be opened.
    /// </remarks>
    public ModuleStorePackageDto Display => Versions.FirstOrDefault(version => !version.Yanked) ?? Versions[0];

    /// <summary>Gets the display name reported by the catalogue.</summary>
    public string Name => Display.Name;

    /// <summary>
    /// Gets every listed version except the one shown in the collapsed row, newest first. This is the
    /// list the expanded table renders, so the visible version never repeats.
    /// </summary>
    public IReadOnlyList<ModuleStorePackageDto> OtherVersions =>
        Versions.Where(version => !ReferenceEquals(version, Display)).ToList();

    /// <summary>Gets a value indicating whether there is any version left to expand.</summary>
    public bool HasOtherVersions => OtherVersions.Count > 0;
}

/// <summary>
/// Groups a store catalogue by module so the admin store page shows the latest version of each
/// module instead of every published version.
/// </summary>
public static class ModuleStoreCatalogue
{
    /// <summary>
    /// Groups the flattened catalogue into one entry per module, newest version first.
    /// </summary>
    /// <param name="packages">Every version listed by the configured store source.</param>
    /// <returns>
    /// One entry per module id, ordered by display name, each holding the versions newest first.
    /// </returns>
    public static IReadOnlyList<ModuleStoreCatalogueEntry> GroupByModule(
        IEnumerable<ModuleStorePackageDto> packages)
    {
        ArgumentNullException.ThrowIfNull(packages);

        return packages
            .GroupBy(package => package.ModuleId, StringComparer.Ordinal)
            .Select(group => new ModuleStoreCatalogueEntry(
                group.Key,
                group.OrderByDescending(package => package.Version, VersionComparer.Instance).ToList()))
            .OrderBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(entry => entry.ModuleId, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>
    /// Orders version strings with the core's semver rules, so <c>1.10.0</c> sorts above
    /// <c>1.9.0</c> (ordinal string order would put it below).
    /// </summary>
    private sealed class VersionComparer : IComparer<string>
    {
        public static readonly VersionComparer Instance = new();

        public int Compare(string? x, string? y)
        {
            var hasX = ModuleCompatibility.TryParseVersion(x, out var left);
            var hasY = ModuleCompatibility.TryParseVersion(y, out var right);

            return (hasX, hasY) switch
            {
                (true, true) => left.CompareTo(right),
                (true, false) => 1,
                (false, true) => -1,
                _ => string.CompareOrdinal(x, y),
            };
        }
    }
}
