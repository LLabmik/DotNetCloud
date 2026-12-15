using DotNetCloud.Core.Data.Context;
using DotNetCloud.Core.Modules.FileHandlers;
using Microsoft.EntityFrameworkCore;

namespace DotNetCloud.Modules.Files.Data.Services;

/// <summary>
/// Standalone Files-host availability resolver backed by the shared <c>InstalledModules</c> table.
/// </summary>
/// <remarks>
/// The core server registers the full resolver that also resolves active manifest handlers and open
/// URLs. The standalone Files host has no manifest registry, so this fallback still reports the
/// missing/disabled/available installation state in Files API responses instead of returning a dead
/// link or claiming content exists. It never reports a node as openable without an open URL.
/// </remarks>
public sealed class FilesInstalledModuleFileAvailabilityResolver : IModuleFileAvailabilityResolver
{
    private readonly CoreDbContext? _coreDb;

    /// <summary>Initializes a new instance of the <see cref="FilesInstalledModuleFileAvailabilityResolver"/> class.</summary>
    public FilesInstalledModuleFileAvailabilityResolver(CoreDbContext? coreDb = null)
    {
        _coreDb = coreDb;
    }

    /// <inheritdoc />
    public async Task<ModuleFileAvailability> ResolveAsync(
        string moduleId,
        string? mimeType,
        string externalId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(moduleId))
        {
            return new ModuleFileAvailability
            {
                State = ModuleFileAvailabilityState.ModuleNotInstalled,
                Message = "This file is not associated with a module.",
            };
        }

        var displayName = Humanize(moduleId);
        var status = _coreDb is null
            ? null
            : await _coreDb.InstalledModules
                .AsNoTracking()
                .Where(module => module.ModuleId == moduleId)
                .Select(module => module.Status)
                .FirstOrDefaultAsync(cancellationToken);

        if (status is null)
        {
            return new ModuleFileAvailability
            {
                State = ModuleFileAvailabilityState.ModuleNotInstalled,
                ModuleId = moduleId,
                ModuleName = displayName,
                Message = $"Install {displayName} to open this file.",
            };
        }

        if (!string.Equals(status, "Enabled", StringComparison.OrdinalIgnoreCase))
        {
            return new ModuleFileAvailability
            {
                State = ModuleFileAvailabilityState.ModuleDisabled,
                ModuleId = moduleId,
                ModuleName = displayName,
                Message = $"Enable {displayName} to open this file.",
            };
        }

        // The full handler/open-url resolution lives in the core server; a standalone Files host
        // still reports the module as available, but does not fabricate an open URL.
        return new ModuleFileAvailability
        {
            State = ModuleFileAvailabilityState.Available,
            ModuleId = moduleId,
            ModuleName = displayName,
        };
    }

    /// <inheritdoc />
    public Task<ModuleFileHandlerMatch?> FindHandlerAsync(
        string? mimeType,
        string? fileName,
        string fileNodeId,
        CancellationToken cancellationToken = default) =>
        Task.FromResult<ModuleFileHandlerMatch?>(null);

    private static string Humanize(string moduleId)
    {
        var lastSegment = moduleId.Split('.', StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? moduleId;
        var words = lastSegment
            .Split(['-', '_'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(word => char.ToUpperInvariant(word[0]) + word[1..]);

        return string.Join(' ', words);
    }
}
