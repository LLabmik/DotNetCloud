#if !WINDOWS_BUILD
using DotNetCloud.Client.Core.Platform.Linux;
#endif
using DotNetCloud.Client.Core.LocalState;
using DotNetCloud.Client.Core.Platform.Windows;
using DotNetCloud.Client.Core.Transfer;
using Microsoft.Extensions.Logging;

namespace DotNetCloud.Client.Core.VirtualFiles;

/// <summary>
/// Creates platform-appropriate virtual file providers (one per sync context)
/// and reports whether virtual (files-on-demand) sync is available on this device.
/// </summary>
public sealed class VirtualFileProviderFactory : IVirtualFileProviderFactory
{
    private readonly IChunkedTransferClient _chunkedTransfer;
    private readonly ILocalStateDb _localStateDb;
    private readonly VirtualFileSettings _settings;
    private readonly LruCacheManager _cache;
    private readonly ILoggerFactory _loggerFactory;
    private readonly Func<bool> _fuseAvailabilityProbe;
    private bool? _supportsVirtualFiles;

    /// <summary>
    /// Initializes a new instance of <see cref="VirtualFileProviderFactory"/>.
    /// </summary>
    /// <param name="chunkedTransfer">Fallback transfer client (contexts supply their own).</param>
    /// <param name="localStateDb">Local state database used by the providers.</param>
    /// <param name="settings">Virtual file settings.</param>
    /// <param name="cache">Shared LRU content cache.</param>
    /// <param name="loggerFactory">Logger factory for the created providers.</param>
    /// <param name="fuseAvailabilityProbe">Optional runtime FUSE probe override (tests).</param>
    public VirtualFileProviderFactory(
        IChunkedTransferClient chunkedTransfer,
        ILocalStateDb localStateDb,
        VirtualFileSettings settings,
        LruCacheManager cache,
        ILoggerFactory loggerFactory,
        Func<bool>? fuseAvailabilityProbe = null)
    {
        _chunkedTransfer = chunkedTransfer;
        _localStateDb = localStateDb;
        _settings = settings;
        _cache = cache;
        _loggerFactory = loggerFactory;
        _fuseAvailabilityProbe = fuseAvailabilityProbe ?? DefaultFuseAvailabilityProbe;
    }

    /// <inheritdoc/>
    public bool SupportsVirtualFiles =>
        _supportsVirtualFiles ??= ResolveSupportsVirtualFiles(
            OperatingSystem.IsWindows(),
            OperatingSystem.IsLinux(),
            _fuseAvailabilityProbe);

    /// <inheritdoc/>
    public IVirtualFileProvider Create()
    {
        if (OperatingSystem.IsWindows())
        {
            return new CloudFilterSyncProvider(
                _chunkedTransfer,
                _localStateDb,
                _settings,
                _loggerFactory.CreateLogger<CloudFilterSyncProvider>(),
                _loggerFactory.CreateLogger<CloudFilterCallbacks>());
        }
#if !WINDOWS_BUILD
        if (OperatingSystem.IsLinux())
        {
            return new FuseSyncFilesystem(
                _chunkedTransfer,
                _localStateDb,
                _settings,
                _cache,
                _loggerFactory.CreateLogger<FuseSyncFilesystem>(),
                _loggerFactory.CreateLogger<DotNetCloudFuseOperations>());
        }
#endif
        return new NoOpVirtualFileProvider(_loggerFactory.CreateLogger<NoOpVirtualFileProvider>());
    }

    /// <summary>
    /// Resolves whether virtual files are supported for the given platform flags.
    /// </summary>
    internal static bool ResolveSupportsVirtualFiles(bool isWindows, bool isLinux, Func<bool> fuseProbe)
    {
        if (isWindows)
            return true;
        if (isLinux)
            return fuseProbe();
        return false;
    }

    private static bool DefaultFuseAvailabilityProbe()
    {
#if !WINDOWS_BUILD
        return FuseSyncFilesystem.IsFuseAvailable();
#else
        return false;
#endif
    }
}
