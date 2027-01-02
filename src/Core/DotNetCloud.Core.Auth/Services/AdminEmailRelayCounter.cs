using System.Text.Json;
using DotNetCloud.Core.Constants;
using DotNetCloud.Core.Data.Context;
using DotNetCloud.Core.Data.Entities.Settings;
using DotNetCloud.Core.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace DotNetCloud.Core.Auth.Services;

/// <summary>
/// Rolling 24-hour SMTP relay counter for administrator email (and transactional mail sent through
/// the same mailbox).
/// </summary>
/// <remarks>
/// <para>
/// The SMTP provider counts one relay per recipient (CC/BCC included), allows a fixed number of
/// relays per rolling 24-hour period (500 by default) and does not carry unused relays over. The
/// counter therefore records a timestamp for every relay accepted by the SMTP server and prunes
/// anything older than 24 hours — never a calendar-day reset.
/// </para>
/// <para>
/// Usage is persisted in the hidden <c>AdminEmail:RelayUsage</c> system setting (JSON array of
/// Unix seconds) so a restart does not reset the count. Database failures are logged and ignored:
/// the in-memory window keeps working, the load is retried after a minute, and the persisted row
/// is only rewritten once it has been read, so a failed load can never erase the stored window.
/// </para>
/// </remarks>
public sealed class AdminEmailRelayCounter : IAdminEmailRelayCounter
{
    /// <summary>Length of the rolling window.</summary>
    public static readonly TimeSpan Window = TimeSpan.FromHours(24);

    /// <summary>Safety cap on persisted timestamps (a 500/day limit never exceeds this).</summary>
    internal const int MaxStoredTimestamps = 5000;

    /// <summary>Minimum delay before retrying a failed load of the persisted usage row.</summary>
    public static readonly TimeSpan LoadRetryDelay = TimeSpan.FromMinutes(1);

    private readonly IDbContextFactory? _dbContextFactory;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<AdminEmailRelayCounter> _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);

    private List<DateTimeOffset>? _timestamps;
    private bool _loaded;
    private DateTimeOffset _lastLoadFailureAt = DateTimeOffset.MinValue;

    /// <summary>Initializes a new instance of <see cref="AdminEmailRelayCounter"/>.</summary>
    /// <param name="dbContextFactory">Factory used to load and persist the usage row.</param>
    /// <param name="timeProvider">Clock.</param>
    /// <param name="logger">Logger.</param>
    public AdminEmailRelayCounter(
        IDbContextFactory? dbContextFactory,
        TimeProvider timeProvider,
        ILogger<AdminEmailRelayCounter> logger)
    {
        _dbContextFactory = dbContextFactory;
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public async Task<AdminEmailRelayUsage> GetUsageAsync(int dailyLimit, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await EnsureLoadedAsync(cancellationToken).ConfigureAwait(false);

            var now = _timeProvider.GetUtcNow();
            Prune(now);

            var timestamps = _timestamps!;
            var used = timestamps.Count;
            DateTimeOffset? nextFreeAt = null;
            if (dailyLimit > 0 && used >= dailyLimit && timestamps.Count > 0)
            {
                nextFreeAt = timestamps[0] + Window;
            }

            return new AdminEmailRelayUsage(used, nextFreeAt);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public async Task<IAdminEmailRelayReservation?> TryReserveAsync(int dailyLimit, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await EnsureLoadedAsync(cancellationToken).ConfigureAwait(false);

            var now = _timeProvider.GetUtcNow();
            Prune(now);

            var timestamps = _timestamps!;
            if (dailyLimit > 0 && timestamps.Count >= dailyLimit)
            {
                return null;
            }

            timestamps.Add(now);
            return new Reservation(this, now);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task EnsureLoadedAsync(CancellationToken cancellationToken)
    {
        _timestamps ??= [];

        if (_loaded)
        {
            return;
        }

        if (_dbContextFactory is null)
        {
            _loaded = true;
            return;
        }

        var now = _timeProvider.GetUtcNow();
        if (_lastLoadFailureAt != DateTimeOffset.MinValue && now - _lastLoadFailureAt < LoadRetryDelay)
        {
            return;
        }

        try
        {
            await using var dbContext = _dbContextFactory.CreateDbContext();
            var value = await dbContext.SystemSettings
                .AsNoTracking()
                .Where(s => s.Module == SystemSettingKeys.CoreModule && s.Key == SystemSettingKeys.AdminEmailRelayUsage)
                .Select(s => s.Value)
                .FirstOrDefaultAsync(cancellationToken)
                .ConfigureAwait(false);

            IEnumerable<DateTimeOffset> stored = [];
            if (!string.IsNullOrWhiteSpace(value))
            {
                var seconds = JsonSerializer.Deserialize<List<long>>(value);
                if (seconds is not null)
                {
                    stored = seconds
                        .Where(s => s > 0)
                        .Select(DateTimeOffset.FromUnixTimeSeconds);
                }
            }

            // Merge with any relay reserved while the persisted row could not be read.
            _timestamps = _timestamps
                .Concat(stored)
                .OrderBy(t => t)
                .ToList();
            _loaded = true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Best effort: the in-memory window still enforces the limit and the load is retried
            // after LoadRetryDelay. Persisting stays disabled until the stored window has been
            // read, so a failed load never overwrites the stored count with a partial view.
            _lastLoadFailureAt = now;
            _logger.LogWarning(
                ex,
                "The administrator email relay usage could not be loaded ({ErrorType}); retrying later.",
                ex.GetType().Name);
        }
    }

    private void Prune(DateTimeOffset now)
    {
        if (_timestamps is null)
        {
            return;
        }

        var cutoff = now - Window;
        var firstValid = 0;
        while (firstValid < _timestamps.Count && _timestamps[firstValid] <= cutoff)
        {
            firstValid++;
        }

        if (firstValid > 0)
        {
            _timestamps.RemoveRange(0, firstValid);
        }
    }

    private async Task CommitAsync(DateTimeOffset reservedAt, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            Prune(_timeProvider.GetUtcNow());
            await PersistAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task ReleaseAsync(DateTimeOffset reservedAt, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _timestamps?.Remove(reservedAt);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task PersistAsync(CancellationToken cancellationToken)
    {
        if (_dbContextFactory is null || _timestamps is null || !_loaded)
        {
            // Never rewrite the persisted window before it has been read: a failed load must not
            // replace the stored count with the partial in-memory view.
            return;
        }

        var toStore = _timestamps.Count > MaxStoredTimestamps
            ? _timestamps.Skip(_timestamps.Count - MaxStoredTimestamps)
            : _timestamps;
        var value = JsonSerializer.Serialize(toStore.Select(t => t.ToUnixTimeSeconds()).ToList());

        try
        {
            await using var dbContext = _dbContextFactory.CreateDbContext();
            var row = await dbContext.SystemSettings
                .AsTracking()
                .FirstOrDefaultAsync(
                    s => s.Module == SystemSettingKeys.CoreModule && s.Key == SystemSettingKeys.AdminEmailRelayUsage,
                    cancellationToken)
                .ConfigureAwait(false);

            if (row is null)
            {
                dbContext.SystemSettings.Add(new SystemSetting
                {
                    Module = SystemSettingKeys.CoreModule,
                    Key = SystemSettingKeys.AdminEmailRelayUsage,
                    Value = value,
                    Description = "Administrator email relay usage (rolling 24-hour timestamps).",
                    UpdatedAt = _timeProvider.GetUtcNow().UtcDateTime,
                });
            }
            else if (!string.Equals(row.Value, value, StringComparison.Ordinal))
            {
                row.Value = value;
                row.UpdatedAt = _timeProvider.GetUtcNow().UtcDateTime;
            }
            else
            {
                return;
            }

            await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The in-memory window keeps enforcing the limit; the next commit retries the save.
            _logger.LogWarning(
                ex,
                "The administrator email relay usage could not be persisted ({ErrorType}).",
                ex.GetType().Name);
        }
    }

    private sealed class Reservation : IAdminEmailRelayReservation
    {
        private readonly AdminEmailRelayCounter _counter;
        private bool _resolved;

        public Reservation(AdminEmailRelayCounter counter, DateTimeOffset reservedAt)
        {
            _counter = counter;
            ReservedAt = reservedAt;
        }

        /// <inheritdoc />
        public DateTimeOffset ReservedAt { get; }

        /// <inheritdoc />
        public async Task CommitAsync(CancellationToken cancellationToken = default)
        {
            if (_resolved)
            {
                return;
            }

            _resolved = true;
            await _counter.CommitAsync(ReservedAt, cancellationToken).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task ReleaseAsync(CancellationToken cancellationToken = default)
        {
            if (_resolved)
            {
                return;
            }

            _resolved = true;
            await _counter.ReleaseAsync(ReservedAt, cancellationToken).ConfigureAwait(false);
        }
    }
}
