using DotNetCloud.Core.Data.Context;
using DotNetCloud.Core.Modules;
using DotNetCloud.Core.Modules.FileHandlers;
using DotNetCloud.Core.Modules.Supervisor;
using DotNetCloud.Core.Modules.Ui;
using DotNetCloud.Core.Server.ModuleLoading;
using Microsoft.EntityFrameworkCore;

namespace DotNetCloud.Core.Server.Services;

/// <summary>
/// Resolves module-owned file availability against the live module installation and manifest state.
/// </summary>
/// <remarks>
/// The resolver never trusts the MIME type or module id stored on a node for discoverability: a
/// handler is active only when the owning module has an <c>Enabled</c> installation row and its
/// current manifest declares a matching <c>fileHandlers</c> entry. Missing/disabled modules remain
/// visible with an explicit state and install/enable hint; no dead Open link is generated.
/// </remarks>
internal sealed class ModuleFileAvailabilityResolver : IModuleFileAvailabilityResolver
{
    private readonly CoreDbContext _db;
    private readonly IModuleManifestRegistry _manifests;
    private readonly IProcessSupervisor? _supervisor;

    /// <summary>Initializes a new instance of the <see cref="ModuleFileAvailabilityResolver"/> class.</summary>
    public ModuleFileAvailabilityResolver(
        CoreDbContext db,
        IModuleManifestRegistry manifests,
        IProcessSupervisor? supervisor = null)
    {
        _db = db;
        _manifests = manifests;
        _supervisor = supervisor;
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

        var manifest = _manifests.GetManifest(moduleId);
        var displayName = ResolveDisplayName(moduleId, manifest);

        var status = await _db.InstalledModules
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

        var info = _supervisor?.GetModuleInfo(moduleId);
        if (info is not null && info.Status != ModuleProcessStatus.Running)
        {
            return new ModuleFileAvailability
            {
                State = ModuleFileAvailabilityState.ModuleStopped,
                ModuleId = moduleId,
                ModuleName = displayName,
                Message = $"{displayName} is not running right now. Try again when the module is ready.",
            };
        }

        var handler = FindHandlerForModule(manifest, moduleId, mimeType);
        if (handler is null)
        {
            return new ModuleFileAvailability
            {
                State = ModuleFileAvailabilityState.HandlerUnavailable,
                ModuleId = moduleId,
                ModuleName = displayName,
                Message = $"The installed version of {displayName} cannot open this file type.",
            };
        }

        var openUrl = BuildOpenUrl(moduleId, handler.OpenPath, externalId);
        if (openUrl is null)
        {
            return new ModuleFileAvailability
            {
                State = ModuleFileAvailabilityState.HandlerUnavailable,
                ModuleId = moduleId,
                ModuleName = displayName,
                Message = $"The installed version of {displayName} has an invalid open route.",
            };
        }

        return new ModuleFileAvailability
        {
            State = ModuleFileAvailabilityState.Available,
            ModuleId = moduleId,
            ModuleName = displayName,
            OpenUrl = openUrl,
        };
    }

    /// <inheritdoc />
    public async Task<ModuleFileHandlerMatch?> FindHandlerAsync(
        string? mimeType,
        string? fileName,
        string fileNodeId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(fileNodeId))
        {
            return null;
        }

        var enabledModules = await _db.InstalledModules
            .AsNoTracking()
            .Where(module => module.Status == "Enabled")
            .Select(module => module.ModuleId)
            .ToListAsync(cancellationToken);

        if (enabledModules.Count == 0)
        {
            return null;
        }

        var enabled = new HashSet<string>(enabledModules, StringComparer.OrdinalIgnoreCase);
        var candidates = new List<(string ModuleId, string ModuleName, ManifestFileHandler Handler)>();

        foreach (var moduleId in enabled.OrderBy(id => id, StringComparer.Ordinal))
        {
            var manifest = _manifests.GetManifest(moduleId);
            if (manifest is null)
            {
                continue;
            }

            var info = _supervisor?.GetModuleInfo(moduleId);
            if (info is not null && info.Status != ModuleProcessStatus.Running)
            {
                continue;
            }

            foreach (var handler in manifest.FileHandlers)
            {
                if (!handler.AcceptsFileNodeId)
                {
                    continue;
                }

                if (Matches(handler, mimeType, fileName))
                {
                    candidates.Add((moduleId, ResolveDisplayName(moduleId, manifest), handler));
                    break;
                }
            }
        }

        if (candidates.Count == 0)
        {
            return null;
        }

        var selected = candidates.OrderBy(candidate => candidate.ModuleId, StringComparer.Ordinal).First();
        var openUrl = BuildOpenUrl(selected.ModuleId, selected.Handler.OpenPath, fileNodeId);
        if (openUrl is null)
        {
            return null;
        }

        return new ModuleFileHandlerMatch
        {
            ModuleId = selected.ModuleId,
            ModuleName = selected.ModuleName,
            MimeType = selected.Handler.MimeType,
            OpenUrl = openUrl,
        };
    }

    private static ManifestFileHandler? FindHandlerForModule(
        ModuleManifestData? manifest,
        string moduleId,
        string? mimeType)
    {
        if (manifest is null || manifest.FileHandlers.Count == 0)
        {
            return null;
        }

        foreach (var handler in manifest.FileHandlers)
        {
            if (!string.IsNullOrWhiteSpace(handler.ModuleId)
                && !string.Equals(handler.ModuleId, moduleId, StringComparison.Ordinal))
            {
                continue;
            }

            if (!string.IsNullOrWhiteSpace(mimeType)
                && string.Equals(handler.MimeType, mimeType.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                return handler;
            }
        }

        // A module-owned node stores the handler MIME type when it was created. A module upgrade
        // that drops that MIME type makes the handler unavailable; do not fall back to a different
        // handler silently. With no MIME type stored, only a single-handler module is unambiguous.
        if (string.IsNullOrWhiteSpace(mimeType) && manifest.FileHandlers.Count == 1)
        {
            return manifest.FileHandlers[0];
        }

        return null;
    }

    private static bool Matches(ManifestFileHandler handler, string? mimeType, string? fileName)
    {
        if (!string.IsNullOrWhiteSpace(mimeType)
            && string.Equals(handler.MimeType, mimeType.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (string.IsNullOrWhiteSpace(fileName))
        {
            return false;
        }

        foreach (var extension in handler.Extensions)
        {
            if (!string.IsNullOrWhiteSpace(extension)
                && fileName.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static string? BuildOpenUrl(string moduleId, string openPath, string externalId)
    {
        var shellPath = ModuleAppUrls.ShellPath(moduleId);
        if (shellPath.Length == 0 || string.IsNullOrWhiteSpace(externalId))
        {
            return null;
        }

        try
        {
            var expanded = ModuleTemplatePath.Expand(openPath, externalId);
            return shellPath.TrimEnd('/') + expanded;
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    private static string ResolveDisplayName(string moduleId, ModuleManifestData? manifest)
    {
        if (!string.IsNullOrWhiteSpace(manifest?.Name))
        {
            return manifest.Name;
        }

        var lastSegment = moduleId.Split('.', StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? moduleId;
        var words = lastSegment
            .Split(['-', '_'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(word => char.ToUpperInvariant(word[0]) + word[1..]);

        return string.Join(' ', words);
    }
}
