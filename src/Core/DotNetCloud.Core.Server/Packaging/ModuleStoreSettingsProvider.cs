using DotNetCloud.Core.Constants;

namespace DotNetCloud.ModulePackaging;

/// <summary>
/// Resolves the effective <see cref="ModuleStoreOptions"/> for a store operation. The module store
/// index URL is fixed to the official URL
/// (<see cref="SystemSettingKeys.ModuleStoreIndexUrlDefault"/>); the other options come from the
/// configuration-bound values (<c>Modules:Store</c>).
/// </summary>
/// <remarks>
/// <para>
/// The <c>dotnetcloud.core</c>/<see cref="SystemSettingKeys.ModuleStoreIndexUrl"/> system setting is
/// read-only and the provider never consults it, so a previously stored or incorrect value cannot
/// take effect. Signing trust always comes from <c>Modules:Store:TrustedKeys</c> in configuration.
/// </para>
/// </remarks>
public sealed class ModuleStoreSettingsProvider
{
    /// <summary>
    /// Returns the effective store options: <paramref name="configured"/> with the index URL fixed
    /// to the official module store URL.
    /// </summary>
    /// <param name="configured">The configuration-bound options.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The effective options for this operation.</returns>
    public Task<ModuleStoreOptions> GetEffectiveOptionsAsync(
        ModuleStoreOptions configured,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(GetEffectiveOptions(configured));

    /// <summary>
    /// Returns the effective store options synchronously: <paramref name="configured"/> with the
    /// index URL fixed to the official module store URL.
    /// </summary>
    /// <param name="configured">The configuration-bound options.</param>
    /// <returns>The effective options.</returns>
    public ModuleStoreOptions GetEffectiveOptions(ModuleStoreOptions configured)
    {
        ArgumentNullException.ThrowIfNull(configured);

        var effective = configured.Clone();
        effective.IndexUrl = SystemSettingKeys.ModuleStoreIndexUrlDefault;
        return effective;
    }
}
