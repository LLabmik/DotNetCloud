using DotNetCloud.Core.Modules;
using Microsoft.Extensions.Configuration;

namespace DotNetCloud.Core.Server.Configuration;

/// <summary>
/// Reads the configured module selection (<c>enabledModules</c> in the CLI config) and decides the
/// initial registry status for newly discovered modules.
/// </summary>
/// <remarks>
/// The setup wizard records the operator's module choices in <c>config.json</c> and syncs them to the
/// <c>InstalledModules</c> registry. That sync runs before the core server has ever discovered the
/// modules on disk, so the registry has no rows to update yet; the supervisor's discovery pass and the
/// UI seeding pass then inserted every module as <c>Enabled</c>. Honouring the selection when a row is
/// first created keeps unselected optional modules (for example the demo preset's Email and AI
/// modules) from starting.
/// </remarks>
public static class ModuleSelectionConfiguration
{
    /// <summary>
    /// The configuration key holding the selected module ids (a JSON array in <c>config.json</c>).
    /// </summary>
    public const string ConfigurationKey = "enabledModules";

    /// <summary>
    /// Reads the configured module selection from <c>enabledModules</c>.
    /// </summary>
    /// <param name="configuration">The application configuration, or <see langword="null"/>.</param>
    /// <returns>
    /// The selected module ids (case-insensitive), or <see langword="null"/> when no selection is
    /// configured (every installed module stays enabled).
    /// </returns>
    public static IReadOnlySet<string>? FromConfiguration(IConfiguration? configuration)
        => FromIds(configuration?.GetSection(ConfigurationKey).Get<string[]>());

    /// <summary>
    /// Builds a selection set from raw module ids.
    /// </summary>
    /// <param name="moduleIds">The configured module ids.</param>
    /// <returns>
    /// The normalized ids, or <see langword="null"/> when the list is blank or empty.
    /// </returns>
    public static IReadOnlySet<string>? FromIds(IEnumerable<string?>? moduleIds)
    {
        var selection = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var moduleId in moduleIds ?? [])
        {
            var trimmed = moduleId?.Trim();
            if (!string.IsNullOrEmpty(trimmed))
            {
                selection.Add(trimmed);
            }
        }

        return selection.Count == 0 ? null : selection;
    }

    /// <summary>
    /// Determines the registry status a newly discovered module should start with.
    /// </summary>
    /// <param name="moduleId">The module identifier.</param>
    /// <param name="isRequired">Whether the module is a required product module.</param>
    /// <param name="selection">
    /// The configured module selection, or <see langword="null"/> when none is configured.
    /// </param>
    /// <returns>
    /// <see cref="ModuleInstallStatus.Disabled"/> when the module is optional and not selected;
    /// otherwise <see cref="ModuleInstallStatus.Enabled"/>.
    /// </returns>
    public static string GetInitialStatus(
        string moduleId,
        bool isRequired,
        IReadOnlySet<string>? selection)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(moduleId);

        return isRequired || selection is null || selection.Contains(moduleId)
            ? ModuleInstallStatus.Enabled
            : ModuleInstallStatus.Disabled;
    }
}
