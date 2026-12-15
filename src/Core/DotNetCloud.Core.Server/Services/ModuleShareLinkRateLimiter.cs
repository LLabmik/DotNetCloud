using System.Collections.Concurrent;
using DotNetCloud.Core.Server.Configuration;

namespace DotNetCloud.Core.Server.Services;

/// <summary>
/// Per-share fixed-window rate limiter for anonymous public share access.
/// </summary>
/// <remarks>
/// Anonymous share requests carry no user identity, so buckets are keyed by share id and client,
/// with a separate pre-validation bucket (<c>share-resolve:{client}</c>) for token resolution
/// attempts. Limits reuse the <c>RateLimiting:PublicSharePermitLimit</c> /
/// <c>PublicShareWindowSeconds</c> configuration so the existing public-share tuning applies to
/// module share links too.
/// </remarks>
internal sealed class ModuleShareLinkRateLimiter
{
    private const int MaxTrackedKeys = 4096;
    private readonly ConcurrentDictionary<string, WindowCounter> _counters = new(StringComparer.Ordinal);
    private readonly RateLimitingOptions _options;
    private readonly TimeProvider _timeProvider;

    /// <summary>Initializes a new instance of the <see cref="ModuleShareLinkRateLimiter"/> class.</summary>
    public ModuleShareLinkRateLimiter(RateLimitingOptions options, TimeProvider timeProvider)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
    }

    /// <summary>Attempts to consume one unit for a key (for example <c>share:{id}</c>).</summary>
    /// <param name="key">The rate-limit bucket key.</param>
    /// <returns><see langword="false"/> when the bucket is over its configured limit.</returns>
    public bool TryAcquire(string key)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            return true;
        }

        var limit = _options.PublicSharePermitLimit;
        if (limit <= 0)
        {
            return true;
        }

        var windowSeconds = Math.Max(1, _options.PublicShareWindowSeconds);
        var window = _timeProvider.GetUtcNow().ToUnixTimeSeconds() / windowSeconds;

        if (_counters.Count > MaxTrackedKeys)
        {
            foreach (var entry in _counters.Where(pair => pair.Value.Window != window).Take(MaxTrackedKeys / 2))
            {
                _counters.TryRemove(entry.Key, out _);
            }
        }

        var counter = _counters.GetOrAdd(key, static _ => new WindowCounter());
        return counter.TryIncrement(window, limit);
    }

    private sealed class WindowCounter
    {
        private readonly object _gate = new();
        private long _window = long.MinValue;
        private int _count;

        public long Window
        {
            get
            {
                lock (_gate)
                {
                    return _window;
                }
            }
        }

        public bool TryIncrement(long window, int limit)
        {
            lock (_gate)
            {
                if (_window != window)
                {
                    _window = window;
                    _count = 0;
                }

                if (_count >= limit)
                {
                    return false;
                }

                _count++;
                return true;
            }
        }
    }
}
