using DotNetCloud.Core.Data.Context;
using DotNetCloud.Core.Modules;
using DotNetCloud.Core.Modules.Supervisor;
using DotNetCloud.Core.Modules.Ui;
using DotNetCloud.Core.Server.ModuleLoading;
using Microsoft.EntityFrameworkCore;

namespace DotNetCloud.Core.Server.Services;

/// <summary>
/// Resolves manifest-declared embeds against installed, enabled and running modules.
/// </summary>
internal sealed class ModuleEmbedResolver : IModuleEmbedResolver
{
    private readonly CoreDbContext _db;
    private readonly IModuleManifestRegistry _manifests;
    private readonly IProcessSupervisor? _supervisor;

    /// <summary>Initializes a new instance of the <see cref="ModuleEmbedResolver"/> class.</summary>
    public ModuleEmbedResolver(
        CoreDbContext db,
        IModuleManifestRegistry manifests,
        IProcessSupervisor? supervisor = null)
    {
        _db = db;
        _manifests = manifests;
        _supervisor = supervisor;
    }

    /// <inheritdoc />
    public async Task<ResolvedModuleEmbed?> ResolveAsync(
        string moduleId,
        string embedId,
        string resourceId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(moduleId) || string.IsNullOrWhiteSpace(embedId))
        {
            return null;
        }

        var manifest = await GetActiveManifestAsync(moduleId, cancellationToken);
        if (manifest is null)
        {
            return null;
        }

        var embed = manifest.Embeds.FirstOrDefault(candidate =>
            string.Equals(candidate.Id, embedId.Trim(), StringComparison.OrdinalIgnoreCase));
        return embed is null ? null : Build(moduleId, manifest, embed, resourceId);
    }

    /// <inheritdoc />
    public async Task<ResolvedModuleEmbed?> FindByMatchAsync(
        string match,
        string resourceId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(match))
        {
            return null;
        }

        var token = match.Trim();
        var enabledIds = await _db.InstalledModules
            .AsNoTracking()
            .Where(module => module.Status == "Enabled")
            .Select(module => module.ModuleId)
            .ToListAsync(cancellationToken);

        foreach (var moduleId in enabledIds.OrderBy(id => id, StringComparer.Ordinal))
        {
            var manifest = await GetActiveManifestAsync(moduleId, cancellationToken);
            if (manifest is null)
            {
                continue;
            }

            var embed = manifest.Embeds.FirstOrDefault(candidate =>
                candidate.Match.Any(value => string.Equals(value, token, StringComparison.OrdinalIgnoreCase)));
            if (embed is not null)
            {
                return Build(moduleId, manifest, embed, resourceId);
            }
        }

        return null;
    }

    private async Task<ModuleManifestData?> GetActiveManifestAsync(
        string moduleId,
        CancellationToken cancellationToken)
    {
        var status = await _db.InstalledModules
            .AsNoTracking()
            .Where(module => module.ModuleId == moduleId)
            .Select(module => module.Status)
            .FirstOrDefaultAsync(cancellationToken);

        if (!string.Equals(status, "Enabled", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var info = _supervisor?.GetModuleInfo(moduleId);
        if (info is not null && info.Status != ModuleProcessStatus.Running)
        {
            return null;
        }

        return _manifests.GetManifest(moduleId);
    }

    private static ResolvedModuleEmbed? Build(
        string moduleId,
        ModuleManifestData manifest,
        ManifestEmbed embed,
        string resourceId)
    {
        if (string.IsNullOrWhiteSpace(resourceId))
        {
            return null;
        }

        try
        {
            var path = ModuleTemplatePath.Expand(embed.Path, resourceId);
            return new ResolvedModuleEmbed
            {
                ModuleId = moduleId,
                ModuleName = string.IsNullOrWhiteSpace(manifest.Name) ? moduleId : manifest.Name,
                EmbedId = embed.Id,
                Path = path,
                DefaultHeight = embed.DefaultHeight,
                ReadOnly = embed.ReadOnly,
            };
        }
        catch (ArgumentException)
        {
            return null;
        }
    }
}
