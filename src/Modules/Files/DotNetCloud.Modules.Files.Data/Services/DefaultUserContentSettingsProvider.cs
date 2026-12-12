using DotNetCloud.Core.Services;
using DotNetCloud.Modules.Files.Options;
using DotNetCloud.Modules.Files.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace DotNetCloud.Modules.Files.Data.Services;

/// <summary>
/// Default <see cref="IDefaultUserContentSettingsProvider"/>: reads the administrator-editable
/// <c>DefaultUserContent:*</c> rows (module <c>dotnetcloud.files</c>) and layers them over the
/// configuration-bound baseline.
/// </summary>
public sealed class DefaultUserContentSettingsProvider : IDefaultUserContentSettingsProvider
{
    private static readonly TimeSpan DefaultCacheTtl = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan DefaultBlockingRefreshTimeout = TimeSpan.FromSeconds(2);

    private readonly IOptions<DefaultUserContentOptions> _baseline;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<DefaultUserContentSettingsProvider> _logger;
    private readonly AdminSettingsCache<DefaultUserContentOptions> _cache;

    /// <summary>
    /// Initializes a new instance of the <see cref="DefaultUserContentSettingsProvider"/> class.
    /// </summary>
    public DefaultUserContentSettingsProvider(
        IOptions<DefaultUserContentOptions> baseline,
        IServiceScopeFactory scopeFactory,
        ILogger<DefaultUserContentSettingsProvider> logger)
        : this(baseline, scopeFactory, logger, DefaultCacheTtl)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="DefaultUserContentSettingsProvider"/> class
    /// with explicit cache controls (used by tests).
    /// </summary>
    public DefaultUserContentSettingsProvider(
        IOptions<DefaultUserContentOptions> baseline,
        IServiceScopeFactory scopeFactory,
        ILogger<DefaultUserContentSettingsProvider> logger,
        TimeSpan cacheTtl,
        TimeSpan? blockingRefreshTimeout = null)
    {
        _baseline = baseline;
        _scopeFactory = scopeFactory;
        _logger = logger;
        _cache = new AdminSettingsCache<DefaultUserContentOptions>(
            "the default-content settings",
            cacheTtl,
            blockingRefreshTimeout ?? DefaultBlockingRefreshTimeout,
            LoadAsync,
            () => DefaultUserContentOptions.Copy(_baseline.Value),
            logger);
    }

    /// <inheritdoc />
    public DefaultUserContentOptions Current => _cache.Current();

    /// <inheritdoc />
    public Task<DefaultUserContentOptions> GetAsync(CancellationToken cancellationToken = default)
        => _cache.GetAsync(cancellationToken);

    /// <inheritdoc />
    public void Invalidate() => _cache.Invalidate();

    private async Task<DefaultUserContentOptions?> LoadAsync(CancellationToken cancellationToken)
    {
        var effective = DefaultUserContentOptions.Copy(_baseline.Value);

        Dictionary<string, string> values;
        try
        {
            values = await ReadAdminValuesAsync().ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            // Do not cache a failed read: caching the baseline would hide the administrator's values
            // until the cache window elapsed.
            _logger.LogWarning(ex,
                "Could not read the default-content admin settings; keeping the last known values.");
            return null;
        }

        if (values.Count > 0)
            DefaultUserContentOptions.Apply(effective, values);

        return effective;
    }

    private async Task<Dictionary<string, string>> ReadAdminValuesAsync()
    {
        using var scope = _scopeFactory.CreateScope();
        if (scope.ServiceProvider.GetService(typeof(IAdminSettingsService)) is not IAdminSettingsService service)
        {
            _logger.LogDebug(
                "No IAdminSettingsService in this process; default content uses the configured Files:DefaultUserContent values.");
            return [];
        }

        var rows = await service.ListSettingsAsync(DefaultUserContentOptions.AdminSettings.ModuleId)
            .ConfigureAwait(false);

        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in rows)
        {
            if (string.Equals(row.Module, DefaultUserContentOptions.AdminSettings.ModuleId, StringComparison.OrdinalIgnoreCase))
                map[row.Key] = row.Value;
        }

        return map;
    }
}
