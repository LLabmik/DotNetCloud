using DotNetCloud.Core.Services;
using DotNetCloud.Modules.Email.Models;
using DotNetCloud.Modules.Email.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace DotNetCloud.Modules.Email.Data.Services;

/// <summary>
/// Performs email account syncs when the core asks for them.
/// </summary>
/// <remarks>
/// <para>
/// This used to be a <c>BackgroundService</c> that swept every enabled account on its own timer, so
/// the module decided by itself which user each sync belonged to. Syncs are now driven by the core:
/// it lists the due accounts here (<see cref="ListSyncCandidatesAsync"/>) and then invokes a sync
/// naming both the account and the user it has signed an assertion for
/// (<see cref="SyncAccountAsync"/>). The module never acts for a user nobody vouched for.
/// </para>
/// <para>
/// IMAP/SMTP and Gmail logic stays where it is — this service only orchestrates providers and
/// persistence, as before.
/// </para>
/// </remarks>
public sealed class EmailSyncService : IEmailSyncService
{
    /// <summary>
    /// How old an IDLE-watched account's last sync may be before the core's polling pass picks it up
    /// again. IDLE only watches the INBOX message count: flags, other folders and deletions still
    /// need a periodic pass, and it also re-syncs an account whose notification the core stream missed.
    /// </summary>
    internal static readonly TimeSpan IdleSafetySyncInterval = TimeSpan.FromMinutes(15);

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<EmailSyncService> _logger;
    private readonly IBackgroundServiceTracker? _tracker;
    private readonly IIdleWatchRegistry? _idleWatcher;
    private readonly Dictionary<Guid, EmailSyncStatus> _statuses = new();

    /// <summary>
    /// Initializes a new instance of the <see cref="EmailSyncService"/> class.
    /// </summary>
    public EmailSyncService(
        IServiceScopeFactory scopeFactory,
        ILogger<EmailSyncService> logger,
        IBackgroundServiceTracker? tracker = null,
        IIdleWatchRegistry? idleWatcher = null)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
        _tracker = tracker;
        _idleWatcher = idleWatcher;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<EmailSyncCandidate>> ListSyncCandidatesAsync(
        TimeSpan minAge, CancellationToken ct = default)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<EmailDbContext>();

        var now = DateTime.UtcNow;
        var syncAll = minAge <= TimeSpan.Zero;
        var cutoff = now - (syncAll ? TimeSpan.Zero : minAge);

        // "Last sync" is the account's UpdatedAt, which a successful sync always refreshes.
        // Editing an account also bumps it, which only postpones that account's next sync.
        var accounts = await db.EmailAccounts
            .AsNoTracking()
            .Where(a => a.IsEnabled && !a.IsDeleted)
            .OrderBy(a => a.UpdatedAt)
            .Select(a => new { a.Id, a.OwnerId, a.UpdatedAt })
            .ToListAsync(ct);

        var candidates = new List<EmailSyncCandidate>();

        foreach (var account in accounts)
        {
            bool due;

            if (syncAll)
            {
                // An explicit sync-all (module start/restart) still covers every account.
                due = true;
            }
            else if (_idleWatcher is not null && _idleWatcher.IsWatching(account.Id))
            {
                // IDLE pushes new mail to the core; polling only stays as a slow safety pass and as
                // the fallback when a notification was missed.
                var pending = _idleWatcher.ConsumePending(account.Id);
                due = pending || account.UpdatedAt <= now - IdleSafetySyncInterval;
            }
            else
            {
                due = account.UpdatedAt <= cutoff;
            }

            if (due)
            {
                candidates.Add(new EmailSyncCandidate(account.Id, account.OwnerId, account.UpdatedAt));
            }
        }

        return candidates;
    }

    /// <inheritdoc />
    public async Task<bool> SyncAccountAsync(Guid accountId, Guid userId, CancellationToken ct = default)
    {
        if (userId == Guid.Empty)
        {
            _logger.LogWarning("Refusing to sync an account for an empty user id");
            return false;
        }

        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<EmailDbContext>();
        var providers = scope.ServiceProvider.GetRequiredService<IEnumerable<IEmailProvider>>();

        // Ownership is checked here, not by the caller: an account id must never be enough on its
        // own to make the module read somebody else's mailbox.
        var account = await db.EmailAccounts
            .FirstOrDefaultAsync(a => a.Id == accountId && a.OwnerId == userId && !a.IsDeleted, ct);

        if (account is null)
        {
            _logger.LogWarning(
                "Sync requested for an account which does not belong to user {UserId}",
                userId);
            return false;
        }

        return await SyncAccountInternalAsync(account, db, providers, ct);
    }

    /// <inheritdoc />
    public Task<EmailSyncStatus?> GetSyncStatusAsync(Guid accountId, CancellationToken ct = default)
    {
        lock (_statuses)
        {
            return Task.FromResult(_statuses.GetValueOrDefault(accountId));
        }
    }

    /// <summary>
    /// Runs the sync for one account and reports whether it completed.
    /// </summary>
    /// <returns>
    /// <see langword="true"/> when every mailbox synced; <see langword="false"/> when no provider is
    /// registered or the sync failed (the failure is recorded on the status and never echoed back).
    /// </returns>
    private async Task<bool> SyncAccountInternalAsync(EmailAccount account, EmailDbContext db,
        IEnumerable<IEmailProvider> providers, CancellationToken ct)
    {
        var provider = providers.FirstOrDefault(p => p.ProviderType == account.ProviderType);
        if (provider is null)
        {
            // The account id and address are sensitive identifiers: log the provider type only.
            _logger.LogWarning(
                "No provider is registered for the account provider type {ProviderType}",
                account.ProviderType);
            return false;
        }

        _logger.LogInformation("Starting a mail account sync");

        var status = new EmailSyncStatus
        {
            AccountId = account.Id,
            StartedAt = DateTime.UtcNow,
            Status = "Running"
        };

        lock (_statuses)
        {
            _statuses[account.Id] = status;
        }

        try
        {
            // Discover mailboxes
            var mailboxes = await provider.ListMailboxesAsync(account, ct);

            // Upsert mailboxes in DB
            foreach (var mb in mailboxes)
            {
                var existing = await db.EmailMailboxes
                    .FirstOrDefaultAsync(m => m.AccountId == account.Id && m.ProviderId == mb.ProviderId, ct);

                if (existing is null)
                {
                    db.EmailMailboxes.Add(mb);
                }
                else
                {
                    existing.DisplayName = mb.DisplayName;
                    existing.SyncFlags = mb.SyncFlags;
                }
            }

            await db.SaveChangesAsync(ct);

            // Reload mailboxes from DB to get correct IDs (the objects from
            // ListMailboxesAsync have locally-generated IDs that may differ). These are tracked on
            // purpose: LastSyncedAt is bookkeeping the UI uses to decide whether opening an account
            // should trigger a sync, so it must be written after each successful mailbox sync.
            var dbMailboxes = await db.EmailMailboxes
                .Where(m => m.AccountId == account.Id)
                .ToListAsync(ct);

            // Sync each mailbox
            var totalNew = 0;
            var totalUpdated = 0;
            var totalDeleted = 0;

            foreach (var mailbox in dbMailboxes)
            {
                var result = await provider.SyncMailboxAsync(account, mailbox, ct);
                totalNew += result.NewMessages;
                totalUpdated += result.UpdatedMessages;
                totalDeleted += result.DeletedMessages;

                // Only a mailbox whose sync returned is marked as synced.
                mailbox.LastSyncedAt = DateTime.UtcNow;

                if (result.SyncWatermark is not null)
                    account.SyncStateJson = result.SyncWatermark;
            }

            account.UpdatedAt = DateTime.UtcNow;
            await db.SaveChangesAsync(ct);

            status.NewMessages = totalNew;
            status.UpdatedMessages = totalUpdated;
            status.DeletedMessages = totalDeleted;
            status.CompletedAt = DateTime.UtcNow;
            status.Status = "Completed";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Mail account sync failed");
            status.CompletedAt = DateTime.UtcNow;
            status.Status = "Failed";
            // Never echo the provider exception to the caller: a failed connection to an internal
            // host would otherwise be usable as a port scanner.
            status.ErrorMessage = "Mailbox sync failed. Check the server logs for details.";
            RecordStatus(account.Id, status);
            return false;
        }

        RecordStatus(account.Id, status);
        _idleWatcher?.ClearPending(account.Id);
        return true;
    }

    private void RecordStatus(Guid accountId, EmailSyncStatus status)
    {
        lock (_statuses)
        {
            _statuses[accountId] = status;
        }
    }
}
