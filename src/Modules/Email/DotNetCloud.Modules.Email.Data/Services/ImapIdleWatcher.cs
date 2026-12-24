using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using DotNetCloud.Modules.Email.Models;
using MailKit;
using MailKit.Net.Imap;
using MailKit.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace DotNetCloud.Modules.Email.Data.Services;

/// <summary>
/// What the core's sync-candidate listing needs to know from the IMAP IDLE watcher.
/// </summary>
/// <remarks>
/// An account with a live IDLE listener is not polled: new mail reaches the core as a
/// <see cref="NewMailSignal"/>. Only a slow safety pass and a pending notification the core's
/// stream missed bring a watched account back into the candidate list.
/// </remarks>
public interface IIdleWatchRegistry
{
    /// <summary>Whether a live IDLE connection is currently watching the account's INBOX.</summary>
    /// <param name="accountId">The account identifier.</param>
    /// <returns><see langword="true"/> while the account is being watched over IDLE.</returns>
    bool IsWatching(Guid accountId);

    /// <summary>
    /// Whether IDLE announced new mail for the account since it was last synced and clears the flag.
    /// </summary>
    /// <param name="accountId">The account identifier.</param>
    /// <returns><see langword="true"/> when a notification was pending.</returns>
    bool ConsumePending(Guid accountId);

    /// <summary>Clears a pending notification once the account was synced.</summary>
    /// <param name="accountId">The account identifier.</param>
    void ClearPending(Guid accountId);
}

/// <summary>
/// New mail the module noticed over an IMAP IDLE connection.
/// </summary>
/// <param name="AccountId">The account whose server announced the message.</param>
/// <param name="UserId">The account's owner, i.e. the user the core must vouch for.</param>
/// <param name="Mailbox">The mailbox the server announced the message in.</param>
public sealed record NewMailSignal(Guid AccountId, Guid UserId, string Mailbox);

/// <summary>The connection parameters of one account's IMAP server.</summary>
/// <param name="Host">The IMAP host name.</param>
/// <param name="Port">The IMAP port.</param>
/// <param name="UseSsl">Whether the connection uses implicit SSL (otherwise STARTTLS).</param>
public sealed record ImapIdleEndpoint(string Host, int Port, bool UseSsl);

/// <summary>
/// The protocol surface one IDLE listener uses. MailKit implements it in production; tests supply
/// a fake.
/// </summary>
public interface IImapIdleConnection : IAsyncDisposable
{
    /// <summary>Whether the server advertised the IDLE capability.</summary>
    bool SupportsIdle { get; }

    /// <summary>The current INBOX message count.</summary>
    int InboxCount { get; }

    /// <summary>Raised when the server announces a change to the INBOX message count.</summary>
    event EventHandler? CountChanged;

    /// <summary>Connects to the IMAP server.</summary>
    Task ConnectAsync(ImapIdleEndpoint endpoint, CancellationToken ct);

    /// <summary>Authenticates the connected client.</summary>
    Task AuthenticateAsync(string username, string password, CancellationToken ct);

    /// <summary>Opens the INBOX read-only so it can be idled on.</summary>
    Task OpenInboxAsync(CancellationToken ct);

    /// <summary>
    /// Enters IDLE and returns (or throws <see cref="OperationCanceledException"/>) when
    /// <paramref name="doneToken"/> is cancelled.
    /// </summary>
    Task IdleAsync(CancellationToken doneToken, CancellationToken ct);
}

/// <summary>Creates IDLE connections; replaced by a fake in tests.</summary>
public interface IImapIdleConnectionFactory
{
    /// <summary>Creates one connection.</summary>
    IImapIdleConnection Create();
}

/// <summary>
/// Keeps an IMAP IDLE connection open for every IMAP account whose server supports IDLE, so new
/// mail is pushed to the core instead of polled.
/// </summary>
/// <remarks>
/// <para>
/// The watcher never syncs: it only raises <see cref="NewMailDetected"/> with the account and its
/// owner. The core still vouches for that user (signed assertion) and invokes
/// <c>TriggerSync</c> itself, so the "module never acts for a user nobody vouched for" rule holds.
/// The flag also survives a broken stream: <see cref="IIdleWatchRegistry.ConsumePending"/> keeps
/// the account in the core's next candidate listing.
/// </para>
/// <para>
/// Servers that do not advertise IDLE are remembered and left to the core's polling fallback —
/// they are not reconnected on every reconcile pass.
/// </para>
/// </remarks>
public sealed class ImapIdleWatcher : BackgroundService, IIdleWatchRegistry
{
    /// <summary>How often the account list is reconciled (new/disabled/deleted accounts).</summary>
    internal static readonly TimeSpan ReconcileInterval = TimeSpan.FromSeconds(30);

    /// <summary>How long one IDLE command is held before it is re-issued (RFC 2177 allows 29 min).</summary>
    internal static readonly TimeSpan IdleReissueAfter = TimeSpan.FromMinutes(9);

    internal static readonly TimeSpan InitialBackoff = TimeSpan.FromSeconds(5);

    internal static readonly TimeSpan MaxBackoff = TimeSpan.FromMinutes(5);

    private static readonly JsonSerializerOptions CredentialSerializerOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly EmailCredentialEncryptionService _encryption;
    private readonly ILogger<ImapIdleWatcher> _logger;
    private readonly IImapIdleConnectionFactory _connectionFactory;

    private readonly ConcurrentDictionary<Guid, AccountWatch> _watches = new();
    private readonly ConcurrentDictionary<Guid, byte> _watching = new();
    private readonly ConcurrentDictionary<Guid, byte> _pending = new();
    private readonly ConcurrentDictionary<Guid, byte> _unsupported = new();

    /// <summary>
    /// Initializes a new instance of the <see cref="ImapIdleWatcher"/> class.
    /// </summary>
    /// <param name="scopeFactory">Scope factory for the module database.</param>
    /// <param name="encryption">Decrypts the account's IMAP credentials.</param>
    /// <param name="logger">Logger.</param>
    /// <param name="connectionFactory">Creates IDLE connections; MailKit by default.</param>
    public ImapIdleWatcher(
        IServiceScopeFactory scopeFactory,
        EmailCredentialEncryptionService encryption,
        ILogger<ImapIdleWatcher> logger,
        IImapIdleConnectionFactory? connectionFactory = null)
    {
        _scopeFactory = scopeFactory;
        _encryption = encryption;
        _logger = logger;
        _connectionFactory = connectionFactory ?? new MailKitImapIdleConnectionFactory();
    }

    /// <summary>Raised when an IDLE connection reported new mail.</summary>
    public event Action<NewMailSignal>? NewMailDetected;

    /// <inheritdoc />
    public bool IsWatching(Guid accountId) => _watching.ContainsKey(accountId);

    /// <inheritdoc />
    public bool ConsumePending(Guid accountId) => _pending.TryRemove(accountId, out _);

    /// <inheritdoc />
    public void ClearPending(Guid accountId) => _pending.TryRemove(accountId, out _);

    /// <summary>Gets whether the server was found not to support IDLE for the account.</summary>
    /// <param name="accountId">The account identifier.</param>
    /// <returns><see langword="true"/> when the account is left to polling.</returns>
    internal bool IsIdleUnsupported(Guid accountId) => _unsupported.ContainsKey(accountId);

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await ReconcileAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "IMAP IDLE account reconcile failed");
            }

            try
            {
                await Task.Delay(ReconcileInterval, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }

        foreach (var watch in _watches.Values)
        {
            watch.Cancel();
        }

        var tasks = _watches.Values.Select(watch => watch.Task).Where(task => task is not null).ToList();
        try
        {
            await Task.WhenAll(tasks!).WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Shutdown: the per-account loops observe cancellation and unwind on their own.
        }

        _logger.LogInformation("IMAP IDLE watcher stopped");
    }

    /// <summary>Starts listeners for newly eligible accounts and stops those no longer eligible.</summary>
    internal async Task ReconcileAsync(CancellationToken ct)
    {
        List<Guid> accounts;
        using (var scope = _scopeFactory.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmailDbContext>();
            accounts = await db.EmailAccounts
                .AsNoTracking()
                .Where(a => a.IsEnabled && !a.IsDeleted
                    && a.ProviderType == EmailProviderType.ImapSmtp
                    && a.EncryptedCredentialBlob != null)
                .Select(a => a.Id)
                .ToListAsync(ct)
                .ConfigureAwait(false);
        }

        var eligible = accounts.Where(id => !_unsupported.ContainsKey(id)).ToHashSet();

        foreach (var (accountId, watch) in _watches.ToArray())
        {
            if (!eligible.Contains(accountId))
            {
                watch.Cancel();
            }
        }

        foreach (var accountId in eligible)
        {
            if (_watches.ContainsKey(accountId))
            {
                continue;
            }

            var watch = new AccountWatch();
            _watches[accountId] = watch;
            var task = WatchAccountAsync(accountId, watch.Token);
            watch.Task = task;
            _ = task.ContinueWith(
                _ => _watches.TryRemove(new KeyValuePair<Guid, AccountWatch>(accountId, watch)),
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        }
    }

    /// <summary>Runs the IDLE loop for one account until it is cancelled or unusable.</summary>
    internal async Task WatchAccountAsync(Guid accountId, CancellationToken ct)
    {
        var backoff = InitialBackoff;

        while (!ct.IsCancellationRequested)
        {
            EmailAccount? account;
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<EmailDbContext>();
                account = await db.EmailAccounts
                    .AsNoTracking()
                    .FirstOrDefaultAsync(
                        a => a.Id == accountId && a.IsEnabled && !a.IsDeleted, ct)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "IMAP IDLE could not read the account; retrying later");
                if (!await DelayAsync(backoff, ct).ConfigureAwait(false))
                {
                    return;
                }

                backoff = NextBackoff(backoff);
                continue;
            }

            if (account is null || string.IsNullOrEmpty(account.EncryptedCredentialBlob))
            {
                return;
            }

            ImapSmtpCredentials credentials;
            try
            {
                credentials = DecryptCredentials(account);
            }
            catch (Exception ex)
            {
                // Unusable credentials are the poller's problem to surface; watching cannot work.
                _logger.LogWarning(ex, "IMAP IDLE could not read the stored credentials for an account");
                return;
            }

            var connection = _connectionFactory.Create();
            try
            {
                await connection.ConnectAsync(
                    new ImapIdleEndpoint(credentials.ImapHost, credentials.ImapPort, credentials.ImapUseSsl),
                    ct).ConfigureAwait(false);
                await connection.AuthenticateAsync(credentials.Username, credentials.Password, ct)
                    .ConfigureAwait(false);

                if (!connection.SupportsIdle)
                {
                    _logger.LogInformation(
                        "IMAP server for account {AccountId} does not advertise IDLE; leaving it to polling",
                        accountId);
                    _unsupported[accountId] = 1;
                    return;
                }

                await connection.OpenInboxAsync(ct).ConfigureAwait(false);
                _watching[accountId] = 1;
                backoff = InitialBackoff;
                _logger.LogInformation("IMAP IDLE listener started for account {AccountId}", accountId);

                var lastCount = connection.InboxCount;
                var newMail = 0;
                CancellationTokenSource? idleDone = null;

                void OnCountChanged(object? sender, EventArgs e)
                {
                    var count = connection.InboxCount;
                    if (count > lastCount)
                    {
                        Interlocked.Exchange(ref newMail, 1);
                    }

                    lastCount = count;
                    try
                    {
                        idleDone?.Cancel();
                    }
                    catch (ObjectDisposedException)
                    {
                        // The idle command already ended; the change is still recorded.
                    }
                }

                connection.CountChanged += OnCountChanged;
                try
                {
                    while (!ct.IsCancellationRequested)
                    {
                        Interlocked.Exchange(ref newMail, 0);
                        using var done = CancellationTokenSource.CreateLinkedTokenSource(ct);
                        done.CancelAfter(IdleReissueAfter);
                        idleDone = done;
                        try
                        {
                            await connection.IdleAsync(done.Token, ct).ConfigureAwait(false);
                        }
                        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                        {
                            // IDLE ended on purpose: the re-issue timer elapsed, or a count change
                            // cancelled it so the notification below can be raised.
                        }
                        finally
                        {
                            idleDone = null;
                        }

                        if (Volatile.Read(ref newMail) == 1 && !ct.IsCancellationRequested)
                        {
                            _pending[accountId] = 1;
                            RaiseNewMail(new NewMailSignal(account.Id, account.OwnerId, "INBOX"));
                        }
                    }
                }
                finally
                {
                    connection.CountChanged -= OnCountChanged;
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                _watching.TryRemove(accountId, out _);
                _logger.LogWarning(
                    ex,
                    "IMAP IDLE listener disconnected; reconnecting in {Seconds} s",
                    backoff.TotalSeconds.ToString("0", CultureInfo.InvariantCulture));

                if (!await DelayAsync(backoff, ct).ConfigureAwait(false))
                {
                    return;
                }

                backoff = NextBackoff(backoff);
            }
            finally
            {
                _watching.TryRemove(accountId, out _);
                await connection.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    private static TimeSpan NextBackoff(TimeSpan current)
    {
        var next = TimeSpan.FromTicks(current.Ticks * 2);
        return next > MaxBackoff ? MaxBackoff : next;
    }

    private static async Task<bool> DelayAsync(TimeSpan delay, CancellationToken ct)
    {
        try
        {
            await Task.Delay(delay, ct).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    private ImapSmtpCredentials DecryptCredentials(EmailAccount account)
    {
        var bytes = _encryption.Unprotect(account.EncryptedCredentialBlob!, account.OwnerId);
        var json = System.Text.Encoding.UTF8.GetString(bytes);
        return JsonSerializer.Deserialize<ImapSmtpCredentials>(json, CredentialSerializerOptions)
            ?? throw new InvalidOperationException("Failed to deserialize IMAP/SMTP credentials.");
    }

    private void RaiseNewMail(NewMailSignal signal)
    {
        var handlers = NewMailDetected;
        if (handlers is null)
        {
            return;
        }

        foreach (var handler in handlers.GetInvocationList())
        {
            try
            {
                ((Action<NewMailSignal>)handler)(signal);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "An IMAP IDLE new-mail subscriber failed");
            }
        }
    }

    private sealed class AccountWatch
    {
        private readonly CancellationTokenSource _cts = new();

        public CancellationToken Token => _cts.Token;

        public Task? Task { get; set; }

        public void Cancel()
        {
            try
            {
                _cts.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // Already stopped.
            }
        }
    }
}

/// <summary>Creates MailKit-backed IDLE connections.</summary>
internal sealed class MailKitImapIdleConnectionFactory : IImapIdleConnectionFactory
{
    /// <inheritdoc />
    public IImapIdleConnection Create() => new MailKitImapIdleConnection();
}

/// <summary>One MailKit IMAP client opened for IDLE on INBOX.</summary>
internal sealed class MailKitImapIdleConnection : IImapIdleConnection
{
    private readonly ImapClient _client = new();
    private IMailFolder? _inbox;

    /// <inheritdoc />
    public bool SupportsIdle => _client.Capabilities.HasFlag(ImapCapabilities.Idle);

    /// <inheritdoc />
    public int InboxCount => _inbox?.Count ?? 0;

    /// <inheritdoc />
    public event EventHandler? CountChanged;

    /// <inheritdoc />
    public async Task ConnectAsync(ImapIdleEndpoint endpoint, CancellationToken ct)
    {
        await _client.ConnectAsync(
            endpoint.Host,
            endpoint.Port,
            endpoint.UseSsl ? SecureSocketOptions.SslOnConnect : SecureSocketOptions.StartTls,
            ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task AuthenticateAsync(string username, string password, CancellationToken ct) =>
        await _client.AuthenticateAsync(username, password, ct).ConfigureAwait(false);

    /// <inheritdoc />
    public async Task OpenInboxAsync(CancellationToken ct)
    {
        var inbox = _client.Inbox
            ?? throw new InvalidOperationException("IMAP INBOX not found.");
        await inbox.OpenAsync(FolderAccess.ReadOnly, ct).ConfigureAwait(false);
        inbox.CountChanged += OnInboxCountChanged;
        _inbox = inbox;
    }

    /// <inheritdoc />
    public async Task IdleAsync(CancellationToken doneToken, CancellationToken ct) =>
        await _client.IdleAsync(doneToken, ct).ConfigureAwait(false);

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (_inbox is not null)
        {
            _inbox.CountChanged -= OnInboxCountChanged;
            _inbox = null;
        }

        try
        {
            if (_client.IsConnected)
            {
                await _client.DisconnectAsync(true).ConfigureAwait(false);
            }
        }
        catch (Exception)
        {
            // Closing a dead connection is best-effort.
        }

        _client.Dispose();
    }

    private void OnInboxCountChanged(object? sender, EventArgs e) =>
        CountChanged?.Invoke(this, EventArgs.Empty);
}
