using DotNetCloud.Core.Data.Context;
using DotNetCloud.Core.Data.Entities.Admin;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace DotNetCloud.Core.Server.AdminCli;

/// <summary>
/// Persists per-administrator Admin CLI command history. All operations are best-effort: a
/// history failure never fails a command.
/// </summary>
public sealed class AdminCliHistoryService
{
    private readonly CoreDbContext _db;
    private readonly ILogger<AdminCliHistoryService> _logger;

    /// <summary>Initializes a new instance of the <see cref="AdminCliHistoryService"/> class.</summary>
    public AdminCliHistoryService(CoreDbContext db, ILogger<AdminCliHistoryService> logger)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>Records a started command and returns its history entry id.</summary>
    public async Task<Guid?> RecordStartAsync(Guid userId, string commandLine, string risk, CancellationToken cancellationToken = default)
    {
        try
        {
            var entry = new AdminCliHistoryEntry
            {
                UserId = userId,
                CommandLine = commandLine.Length > 2000 ? commandLine[..2000] : commandLine,
                Risk = risk,
                Status = "Running",
                StartedAtUtc = DateTime.UtcNow
            };
            _db.AdminCliHistoryEntries.Add(entry);
            await _db.SaveChangesAsync(cancellationToken);
            return entry.Id;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to record Admin CLI history start.");
            return null;
        }
    }

    /// <summary>Records the finish state of a history entry.</summary>
    public async Task RecordFinishAsync(Guid id, string status, int? exitCode, long? durationMs, CancellationToken cancellationToken = default)
    {
        try
        {
            // CoreDbContext is configured with global NoTracking; tracking is required for the update to persist.
            var entry = await _db.AdminCliHistoryEntries.AsTracking().FirstOrDefaultAsync(e => e.Id == id, cancellationToken);
            if (entry is null)
            {
                return;
            }

            entry.Status = status;
            entry.FinishedAtUtc = DateTime.UtcNow;
            entry.ExitCode = exitCode;
            entry.DurationMs = durationMs;
            await _db.SaveChangesAsync(cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to record Admin CLI history completion.");
        }
    }

    /// <summary>Lists recent history entries for one administrator, newest first.</summary>
    public async Task<IReadOnlyList<AdminCliHistoryEntry>> ListAsync(Guid userId, int take, CancellationToken cancellationToken = default)
    {
        if (take < 1)
        {
            take = 1;
        }
        else if (take > 200)
        {
            take = 200;
        }

        return await _db.AdminCliHistoryEntries
            .AsNoTracking()
            .Where(e => e.UserId == userId)
            .OrderByDescending(e => e.StartedAtUtc)
            .Take(take)
            .ToListAsync(cancellationToken);
    }

    /// <summary>Deletes all history for one administrator.</summary>
    public async Task ClearAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        try
        {
            var rows = await _db.AdminCliHistoryEntries
                .AsTracking()
                .Where(e => e.UserId == userId)
                .ToListAsync(cancellationToken);
            if (rows.Count > 0)
            {
                _db.AdminCliHistoryEntries.RemoveRange(rows);
                await _db.SaveChangesAsync(cancellationToken);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to clear Admin CLI history.");
        }
    }

    /// <summary>Prunes entries beyond the retention cap for one administrator.</summary>
    public async Task PruneAsync(Guid userId, int maxEntries, CancellationToken cancellationToken = default)
    {
        if (maxEntries < 1)
        {
            maxEntries = 1;
        }

        try
        {
            var all = await _db.AdminCliHistoryEntries
                .AsTracking()
                .Where(e => e.UserId == userId)
                .OrderByDescending(e => e.StartedAtUtc)
                .ToListAsync(cancellationToken);

            if (all.Count <= maxEntries)
            {
                return;
            }

            _db.AdminCliHistoryEntries.RemoveRange(all.Skip(maxEntries));
            await _db.SaveChangesAsync(cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to prune Admin CLI history.");
        }
    }

    /// <summary>Marks rows left in the Running state by a previous server process as Interrupted.</summary>
    public async Task MarkInterruptedAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var now = DateTime.UtcNow;
            var running = await _db.AdminCliHistoryEntries
                .AsTracking()
                .Where(e => e.Status == "Running" && e.FinishedAtUtc == null)
                .ToListAsync(cancellationToken);
            if (running.Count == 0)
            {
                return;
            }

            foreach (var row in running)
            {
                row.Status = "Interrupted";
                row.FinishedAtUtc = now;
            }

            await _db.SaveChangesAsync(cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to reconcile interrupted Admin CLI history rows.");
        }
    }
}
