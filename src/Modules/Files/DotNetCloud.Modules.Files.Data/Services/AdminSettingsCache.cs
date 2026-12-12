using Microsoft.Extensions.Logging;

namespace DotNetCloud.Modules.Files.Data.Services;

/// <summary>
/// Shared cache used by the Files settings providers. Each provider layers administrator-editable
/// rows over a configuration-bound baseline and exposes the result through a cached read.
/// </summary>
/// <remarks>
/// <para>
/// The synchronous <see cref="Current"/> read exists for callers that cannot await (DI handler
/// factories, WOPI plumbing). It is bounded, because blocking a ThreadPool thread on the async gate
/// starves the pool and the gate holder's continuation can then never run — that is how the Files
/// page used to hang until a restart.
/// </para>
/// <para>
/// A failed or cancelled load is never cached. Caching the configuration baseline after a failed
/// read would hide the administrator's values until the cache window elapsed.
/// </para>
/// </remarks>
/// <typeparam name="T">Settings type produced by the provider.</typeparam>
internal sealed class AdminSettingsCache<T>
    where T : class
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Func<CancellationToken, Task<T?>> _load;
    private readonly Func<T> _baseline;
    private readonly TimeSpan _cacheTtl;
    private readonly TimeSpan _blockingRefreshTimeout;
    private readonly ILogger _logger;
    private readonly string _description;

    /// <summary>
    /// Initializes a new instance of the <see cref="AdminSettingsCache{T}"/> class.
    /// </summary>
    /// <param name="description">Human-readable name used in the warning about a slow refresh.</param>
    /// <param name="cacheTtl">How long a resolved value is cached; <see cref="TimeSpan.Zero"/> disables caching.</param>
    /// <param name="blockingRefreshTimeout">Upper bound for the synchronous read.</param>
    /// <param name="load">Loads the settings; returns <see langword="null"/> when the read failed.</param>
    /// <param name="baseline">Returns the configured baseline value.</param>
    /// <param name="logger">Logger instance.</param>
    public AdminSettingsCache(
        string description,
        TimeSpan cacheTtl,
        TimeSpan blockingRefreshTimeout,
        Func<CancellationToken, Task<T?>> load,
        Func<T> baseline,
        ILogger logger)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(description);
        ArgumentNullException.ThrowIfNull(load);
        ArgumentNullException.ThrowIfNull(baseline);
        ArgumentNullException.ThrowIfNull(logger);

        _description = description;
        _cacheTtl = cacheTtl;
        _blockingRefreshTimeout = blockingRefreshTimeout;
        _load = load;
        _baseline = baseline;
        _logger = logger;
    }

    /// <summary>
    /// Gets the cached value, refreshing it when the cache window has elapsed. The refresh is
    /// bounded: when it does not finish in time the last known value (or the baseline) is returned.
    /// </summary>
    public T Current()
    {
        if (!IsExpired())
        {
            return _cached!;
        }

        using var timeout = new CancellationTokenSource(_blockingRefreshTimeout);
        try
        {
            return GetAsync(timeout.Token).GetAwaiter().GetResult();
        }
        catch (OperationCanceledException)
        {
            _logger.LogWarning(
                "Refreshing {Description} took longer than {Timeout}; using the last known values.",
                _description,
                _blockingRefreshTimeout);
            return _cached ?? _baseline();
        }
    }

    /// <summary>Gets the cached value, refreshing it when the cache window has elapsed.</summary>
    /// <param name="cancellationToken">Cancellation token.</param>
    public async Task<T> GetAsync(CancellationToken cancellationToken = default)
    {
        if (!IsExpired())
        {
            return _cached!;
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!IsExpired())
            {
                return _cached!;
            }

            var resolved = await _load(cancellationToken).ConfigureAwait(false);

            // Cancelled or failed: keep the previous value and do not cache the fallback.
            if (resolved is null || cancellationToken.IsCancellationRequested)
            {
                return _cached ?? resolved ?? _baseline();
            }

            _cached = resolved;
            _cachedAtUtc = DateTime.UtcNow;
            return resolved;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Drops the cached value so the next read goes to the settings store.</summary>
    public void Invalidate()
    {
        _cached = null;
        _cachedAtUtc = default;
    }

    private T? _cached;
    private DateTime _cachedAtUtc;

    private bool IsExpired() =>
        _cached is null || _cacheTtl <= TimeSpan.Zero || DateTime.UtcNow - _cachedAtUtc >= _cacheTtl;
}
