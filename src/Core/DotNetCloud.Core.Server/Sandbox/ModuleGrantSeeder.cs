using DotNetCloud.Core.Capabilities;
using DotNetCloud.Core.Data.Context;
using DotNetCloud.Core.Data.Entities.Modules;
using DotNetCloud.Core.Modules;
using DotNetCloud.Core.Server.ModuleLoading;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace DotNetCloud.Core.Server.Sandbox;

/// <summary>
/// Records the capability decisions a module's manifest asks for.
/// </summary>
/// <remarks>
/// <para>
/// The row is the operator's answer to the module's request: <c>Granted</c> allows a capability,
/// <c>Pending</c> and <c>Rejected</c> deny it. A row that already exists is never changed, so an
/// administrator's rejection survives restarts and re-installs.
/// </para>
/// <para>
/// For product-shipped (required and bundled) modules the manifest is the install-time request, so it
/// is accepted here. <strong>Store-tier modules are never auto-granted</strong> — a publisher must not
/// self-authorize through its own manifest, so their request lands as <c>Pending</c>.
/// </para>
/// <para>
/// This used to run only during the supervisor's startup reconciliation, so a store-module upgrade
/// that declared a <em>new</em> capability produced no request at all until the core restarted: the
/// module was denied every call needing it and the administrator had nothing to approve. Both the
/// installer and the startup reconciliation now go through this type.
/// </para>
/// </remarks>
internal static class ModuleGrantSeeder
{
    /// <summary>
    /// Records the grants declared by the manifest in <paramref name="moduleDirectory"/>.
    /// </summary>
    /// <param name="db">The core database context.</param>
    /// <param name="moduleId">The module id (its registry row must already exist).</param>
    /// <param name="moduleDirectory">The module's root directory (which holds <c>manifest.json</c>).</param>
    /// <param name="isStoreTier">Whether the module is store-tier (its requests are never auto-granted).</param>
    /// <param name="logger">Optional logger.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The number of rows written, split by decision.</returns>
    public static async Task<ModuleGrantSeedResult> SeedFromModuleDirectoryAsync(
        CoreDbContext db,
        string moduleId,
        string moduleDirectory,
        bool isStoreTier,
        ILogger? logger = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentException.ThrowIfNullOrWhiteSpace(moduleId);

        if (string.IsNullOrWhiteSpace(moduleDirectory))
        {
            return default;
        }

        var manifestPath = Path.Combine(moduleDirectory, "manifest.json");
        if (!File.Exists(manifestPath))
        {
            return default;
        }

        var loader = new ModuleManifestLoader(NullLogger<ModuleManifestLoader>.Instance);
        var result = loader.LoadAndValidate(manifestPath, moduleId);
        if (!result.IsValid || result.Manifest is null)
        {
            return default;
        }

        return await EnsureGrantsAsync(
            db,
            moduleId,
            result.Manifest.EffectiveCapabilities,
            isStoreTier,
            logger,
            cancellationToken);
    }

    /// <summary>
    /// Records a decision row for every restricted or privileged capability that has none yet.
    /// </summary>
    /// <param name="db">The core database context.</param>
    /// <param name="moduleId">The module id (its registry row must already exist).</param>
    /// <param name="declaredCapabilities">The capabilities the manifest declares.</param>
    /// <param name="isStoreTier">Whether the module is store-tier (its requests are never auto-granted).</param>
    /// <param name="logger">Optional logger.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The number of rows written, split by decision.</returns>
    public static async Task<ModuleGrantSeedResult> EnsureGrantsAsync(
        CoreDbContext db,
        string moduleId,
        IEnumerable<string> declaredCapabilities,
        bool isStoreTier,
        ILogger? logger = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentException.ThrowIfNullOrWhiteSpace(moduleId);
        ArgumentNullException.ThrowIfNull(declaredCapabilities);

        var existing = await db.ModuleCapabilityGrants
            .Where(grant => grant.ModuleId == moduleId)
            .Select(grant => grant.CapabilityName)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var known = new HashSet<string>(existing, StringComparer.OrdinalIgnoreCase);
        var granted = 0;
        var pending = 0;

        foreach (var capability in declaredCapabilities.Distinct(StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (string.IsNullOrWhiteSpace(capability)
                || !CapabilityCatalog.RequiresGrant(capability)
                || !known.Add(capability))
            {
                continue;
            }

            db.ModuleCapabilityGrants.Add(new ModuleCapabilityGrant
            {
                ModuleId = moduleId,
                CapabilityName = capability,
                GrantedAt = DateTime.UtcNow,
                Status = isStoreTier
                    ? ModuleCapabilityGrantStatus.Pending
                    : ModuleCapabilityGrantStatus.Granted,
            });

            var tier = CapabilityCatalog.GetCapabilityTier(capability);
            if (isStoreTier)
            {
                pending++;
                logger?.LogInformation(
                    "Module {ModuleId} requests {Tier} capability {Capability}; awaiting an administrator's decision",
                    moduleId, tier, capability);
            }
            else
            {
                granted++;
                logger?.LogInformation(
                    "Granted manifest-declared {Tier} capability {Capability} to product-shipped module {ModuleId}",
                    tier, capability, moduleId);
            }
        }

        if (granted + pending > 0)
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }

        return new ModuleGrantSeedResult(granted, pending);
    }
}

/// <summary>
/// How many capability decision rows a seeding pass wrote.
/// </summary>
/// <param name="Granted">Rows written as <c>Granted</c> (product-shipped modules).</param>
/// <param name="Pending">Rows written as <c>Pending</c> (store-tier requests awaiting an administrator).</param>
internal readonly record struct ModuleGrantSeedResult(int Granted, int Pending);
