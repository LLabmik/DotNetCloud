using DotNetCloud.Core.Grpc;
using DotNetCloud.Core.Modules.Supervisor;
using DotNetCloud.Core.Server.Grpc.Clients;
using DotNetCloud.Core.Server.Grpc.Interceptors;
using DotNetCloud.Core.Server.Supervisor;
using DotNetCloud.Core.Services;
using Grpc.Core;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using EmailProto = DotNetCloud.Modules.Email.Host.Protos;

namespace DotNetCloud.Core.Server.Services;

/// <summary>
/// Drives email account syncs by invoking the Email module for a user the core vouches for.
/// </summary>
/// <remarks>
/// <para>
/// The Email module used to sweep every enabled account on its own timer, which meant the module
/// decided by itself that it was acting as each account's owner — an identity nobody verified. Now
/// the core schedules the work: it asks the module which accounts are due, confirms each owner with
/// the identity store, mints a short-lived ECDSA assertion naming that user for the email module,
/// and invokes the sync over the authenticated core→module channel. The module refuses a sync that
/// arrives without an assertion, or whose payload names a different user.
/// </para>
/// <para>
/// IMAP/SMTP/Gmail logic stays in the module. The core only decides <i>who</i> a sync runs as and
/// <i>when</i> it starts.
/// </para>
/// <para>
/// The module owns the shared channel (<see cref="ModuleEndpointProvider.GetChannel"/>): it must
/// never be disposed here, or every later core→email call fails.
/// </para>
/// </remarks>
internal sealed class EmailSyncScheduler : BackgroundService
{
    /// <summary>The module whose accounts are synced.</summary>
    internal const string ModuleId = "dotnetcloud.email";

    private const string ServiceName = "Email Account Sync";

    /// <summary>
    /// How long to wait before asking the module for candidates again after it could not be
    /// reached. Also the scheduling unit pinned by the loop's tests.
    /// </summary>
    internal static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(2);

    private readonly ModuleEndpointProvider _endpointProvider;
    private readonly ModuleAssertionKeyRing _assertionKeyRing;
    private readonly ICallerIdentityResolver _identityResolver;
    private readonly EmailSyncOptions _options;
    private readonly IBackgroundServiceTracker? _tracker;
    private readonly IProcessSupervisor? _supervisor;
    private readonly ILogger<EmailSyncScheduler> _logger;

    /// <summary>
    /// Initializes a new instance of the <see cref="EmailSyncScheduler"/> class.
    /// </summary>
    public EmailSyncScheduler(
        ModuleEndpointProvider endpointProvider,
        ModuleAssertionKeyRing assertionKeyRing,
        ICallerIdentityResolver identityResolver,
        IOptions<EmailSyncOptions> options,
        ILogger<EmailSyncScheduler> logger,
        IBackgroundServiceTracker? tracker = null,
        IProcessSupervisor? supervisor = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        _endpointProvider = endpointProvider;
        _assertionKeyRing = assertionKeyRing;
        _identityResolver = identityResolver;
        _options = options.Value;
        _logger = logger;
        _tracker = tracker;
        _supervisor = supervisor;
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation(
            "EmailSyncScheduler started. Scan interval: {Interval}, min age: {MinAge}, startup delay: {Delay}",
            _options.ScanInterval, _options.MinAge, _options.StartupDelay);

        try
        {
            await WaitForModuleStartupAsync(stoppingToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        // The module pushes new mail it noticed over IMAP IDLE; the poll loop below stays for
        // servers without IDLE (and as a slow safety pass for watched accounts).
        var watchTask = WatchNewMailAsync(stoppingToken);

        try
        {
            // Check the module every second so a start or restart is noticed immediately; the
            // sync cycle itself still runs at most once per ScanInterval unless the module just
            // started.
            using var stateTimer = new PeriodicTimer(TimeSpan.FromSeconds(1));
            var wasRunning = false;
            var syncAllPending = true;
            var nextAttemptAt = DateTime.UtcNow;

            do
            {
                // A module that is not running (starting, restarting or stopped) must not be called,
                // and its start is the moment to sync every account instead of waiting for MinAge.
                var isRunning = _supervisor?.IsModuleRunning(ModuleId) ?? true;
                if (!isRunning)
                {
                    wasRunning = false;
                    syncAllPending = true;
                    continue;
                }

                if (!wasRunning)
                {
                    wasRunning = true;
                    syncAllPending = true;
                    nextAttemptAt = DateTime.UtcNow;
                }

                if (DateTime.UtcNow < nextAttemptAt)
                    continue;

                var moduleReached = false;
                var cycleFailed = false;
                try
                {
                    await _tracker.RunTrackedAsync(
                        ServiceName,
                        async () =>
                        {
                            moduleReached = await RunCycleAsync(stoppingToken, syncAllAccounts: syncAllPending)
                                .ConfigureAwait(false);
                        }).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "EmailSyncScheduler cycle failed");
                    cycleFailed = true;
                }

                (syncAllPending, nextAttemptAt) = NextSchedule(
                    syncAllPending, moduleReached, cycleFailed, DateTime.UtcNow,
                    _options.ScanInterval, RetryDelay);
            }
            while (await WaitForNextTickAsync(stateTimer, stoppingToken));
        }
        finally
        {
            try
            {
                await watchTask.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Stopping.
            }
        }

        _logger.LogInformation("EmailSyncScheduler stopped");
    }

    /// <summary>
    /// Consumes the Email module's IDLE new-mail stream: verifies the owner, mints an assertion and
    /// invokes the sync immediately instead of waiting for the next poll.
    /// </summary>
    /// <remarks>
    /// The stream is a hint, never an authorisation: the module names the account and owner, and this
    /// class still refuses users the core cannot vouch for. A broken stream (module restart) is
    /// reconnected after a short delay; while it is down the poll loop's pending-notification
    /// fallback still picks the account up.
    /// </remarks>
    private async Task WatchNewMailAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            if (_supervisor is not null && !_supervisor.IsModuleRunning(ModuleId))
            {
                if (!await DelayOrStoppedAsync(TimeSpan.FromSeconds(1), stoppingToken).ConfigureAwait(false))
                    return;
                continue;
            }

            try
            {
                var client = new EmailProto.EmailService.EmailServiceClient(
                    _endpointProvider.GetChannel(ModuleId));
                using var call = client.WatchNewMail(
                    new EmailProto.WatchNewMailRequest(),
                    cancellationToken: stoppingToken);

                await foreach (var notification in call.ResponseStream
                    .ReadAllAsync(stoppingToken)
                    .ConfigureAwait(false))
                {
                    if (!Guid.TryParse(notification.AccountId, out var accountId)
                        || !Guid.TryParse(notification.UserId, out var userId)
                        || accountId == Guid.Empty
                        || userId == Guid.Empty)
                    {
                        _logger.LogWarning(
                            "EmailSyncScheduler skipped an IDLE notification whose ids could not be parsed");
                        continue;
                    }

                    var outcome = await SyncAccountForUserAsync(client, accountId, userId, stoppingToken)
                        .ConfigureAwait(false);
                    if (outcome == SyncOutcome.Synced)
                    {
                        _logger.LogInformation(
                            "EmailSyncScheduler synced an account on an IMAP IDLE notification");
                    }
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (RpcException ex)
            {
                // A module that is starting or restarting closes the stream; reconnect shortly.
                _logger.LogDebug(
                    "EmailSyncScheduler IDLE watch ended ({Status}): {Detail}",
                    ex.StatusCode, ex.Status.Detail);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "EmailSyncScheduler IDLE watch failed; retrying");
            }

            if (!await DelayOrStoppedAsync(TimeSpan.FromSeconds(2), stoppingToken).ConfigureAwait(false))
                return;
        }
    }

    private static async Task<bool> DelayOrStoppedAsync(TimeSpan delay, CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(delay, stoppingToken).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    /// <summary>
    /// Waits for the Email module to be running, up to the configured startup delay. When the module
    /// is already up the first sync starts immediately instead of sitting out the whole delay.
    /// </summary>
    private async Task WaitForModuleStartupAsync(CancellationToken stoppingToken)
    {
        if (_supervisor is null)
        {
            await Task.Delay(_options.StartupDelay, stoppingToken).ConfigureAwait(false);
            return;
        }

        var deadline = DateTime.UtcNow + _options.StartupDelay;
        while (!stoppingToken.IsCancellationRequested && DateTime.UtcNow < deadline)
        {
            if (_supervisor.IsModuleRunning(ModuleId))
                return;

            await Task.Delay(TimeSpan.FromSeconds(1), stoppingToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Decides when the next cycle runs and whether it still owes the startup sync-all.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A module that did not answer the candidate request yet (its process is spawned but the gRPC
    /// endpoint is not listening) has not been synced, so the sync-all stays pending and the
    /// scheduler retries shortly instead of waiting out a full scan interval. Only a cycle the
    /// module actually answered clears the pending sync-all.
    /// </para>
    /// <para>
    /// An unexpected failure is a bug, not a booting module: it keeps the sync-all pending but
    /// backs off to the scan interval so the error cannot flood the log.
    /// </para>
    /// </remarks>
    /// <param name="syncAllPending">Whether the pending cycle must sync every account.</param>
    /// <param name="moduleReached">Whether the module answered the candidate request.</param>
    /// <param name="cycleFailed">Whether the cycle threw an unexpected exception.</param>
    /// <param name="now">The current UTC time.</param>
    /// <param name="scanInterval">The configured scan interval.</param>
    /// <param name="retryDelay">The delay before retrying an unreachable module.</param>
    /// <returns>The updated pending flag and the next attempt time.</returns>
    internal static (bool SyncAllPending, DateTime NextAttemptAt) NextSchedule(
        bool syncAllPending,
        bool moduleReached,
        bool cycleFailed,
        DateTime now,
        TimeSpan scanInterval,
        TimeSpan retryDelay)
    {
        if (moduleReached)
            return (false, now + scanInterval);

        if (cycleFailed)
            return (syncAllPending, now + scanInterval);

        return (syncAllPending, now + retryDelay);
    }

    /// <summary>
    /// One scheduling cycle: list the accounts the module says are due, then invoke a sync for each
    /// with an assertion naming its owner.
    /// </summary>
    /// <returns>
    /// <see langword="true"/> when the module answered the candidate request; <see langword="false"/>
    /// when it could not be reached (its process may only just have been spawned).
    /// </returns>
    internal async Task<bool> RunCycleAsync(CancellationToken cancellationToken, bool syncAllAccounts = false)
    {
        var client = new EmailProto.EmailService.EmailServiceClient(
            _endpointProvider.GetChannel(ModuleId));

        EmailProto.ListSyncCandidatesResponse candidates;
        try
        {
            candidates = await client.ListSyncCandidatesAsync(
                new EmailProto.ListSyncCandidatesRequest
                {
                    MinAgeSeconds = syncAllAccounts ? 0 : (int)_options.MinAge.TotalSeconds
                },
                deadline: DateTime.UtcNow.AddSeconds(30),
                cancellationToken: cancellationToken);
        }
        catch (RpcException ex)
        {
            // A module that is not running yet (or is restarting) is normal, not an error.
            _logger.LogDebug(
                "EmailSyncScheduler could not list sync candidates ({Status}): {Detail}",
                ex.StatusCode, ex.Status.Detail);
            return false;
        }

        if (!candidates.Success)
        {
            _logger.LogWarning(
                "Email module refused to list sync candidates: {Error}", candidates.ErrorMessage);
            return true;
        }

        if (candidates.Candidates.Count == 0)
            return true;

        var synced = 0;
        var skipped = 0;
        var failed = 0;

        foreach (var candidate in candidates.Candidates)
        {
            if (!TryParseCandidate(candidate, out var accountId, out var userId))
            {
                // The ids come from the module payload and are account identifiers: the outcome is
                // logged, the values are not.
                _logger.LogWarning(
                    "EmailSyncScheduler skipped a sync candidate whose ids could not be parsed");
                skipped++;
                continue;
            }

            switch (await SyncAccountForUserAsync(client, accountId, userId, cancellationToken)
                .ConfigureAwait(false))
            {
                case SyncOutcome.Synced:
                    synced++;
                    break;
                case SyncOutcome.Skipped:
                    skipped++;
                    break;
                default:
                    failed++;
                    break;
            }
        }

        _logger.LogInformation(
            "EmailSyncScheduler cycle complete: {Synced} synced, {Skipped} skipped, {Failed} failed",
            synced, skipped, failed);
        return true;
    }

    private enum SyncOutcome
    {
        Synced,
        Skipped,
        Failed,
    }

    /// <summary>
    /// Vouches for <paramref name="userId"/>, mints the assertion and invokes the sync for one
    /// account. Shared by the polling cycle and the IDLE stream.
    /// </summary>
    private async Task<SyncOutcome> SyncAccountForUserAsync(
        EmailProto.EmailService.EmailServiceClient client,
        Guid accountId,
        Guid userId,
        CancellationToken cancellationToken)
    {
        // Only vouch for accounts that exist and are active. Minting an assertion for an
        // unknown or disabled user would let stale module data keep acting on their behalf.
        if (!await CanActForUserAsync(userId, cancellationToken).ConfigureAwait(false))
        {
            _logger.LogInformation(
                "EmailSyncScheduler skipped a due account: user {UserId} is unknown or inactive",
                userId);
            return SyncOutcome.Skipped;
        }

        try
        {
            var assertion = _assertionKeyRing.Mint(userId, ModuleId, operation: "email.sync");

            var response = await client.TriggerSyncAsync(
                new EmailProto.TriggerSyncRequest
                {
                    AccountId = accountId.ToString(),
                    UserId = userId.ToString()
                },
                new CallOptions(
                    headers: new Metadata { { ModuleIdentityMetadata.UserAssertionHeader, assertion } },
                    deadline: DateTime.UtcNow.Add(_options.SyncCallTimeout),
                    cancellationToken: cancellationToken));

            if (response.Success)
            {
                return SyncOutcome.Synced;
            }

            _logger.LogWarning("Email sync was not accepted: {Error}", response.ErrorMessage);
            return SyncOutcome.Failed;
        }
        catch (RpcException ex)
        {
            _logger.LogWarning(
                "Email sync failed ({Status}): {Detail}",
                ex.StatusCode, ex.Status.Detail);
            return SyncOutcome.Failed;
        }
    }

    /// <summary>
    /// Decides whether the core may vouch for <paramref name="userId"/> on an email sync.
    /// </summary>
    /// <param name="userId">The user the module reported as an account owner.</param>
    /// <param name="cancellationToken">A token to cancel the lookup.</param>
    /// <returns>
    /// <see langword="true"/> only when the user exists and is active; an unknown or disabled
    /// account must not be able to have its mailboxes read on the strength of stale module data.
    /// </returns>
    internal async Task<bool> CanActForUserAsync(Guid userId, CancellationToken cancellationToken)
    {
        if (userId == Guid.Empty)
            return false;

        var roles = await _identityResolver.ResolveRolesAsync(userId, cancellationToken);
        return roles is not null;
    }

    /// <summary>
    /// Parses the ids of a candidate reported by the module.
    /// </summary>
    /// <remarks>
    /// The ids come from another process, so they are validated before the core mints an assertion
    /// for them: an empty or unparsable user id must never reach the signer.
    /// </remarks>
    /// <param name="candidate">The candidate reported by the Email module.</param>
    /// <param name="accountId">The parsed account id.</param>
    /// <param name="userId">The parsed user id.</param>
    /// <returns><see langword="true"/> when both ids are usable.</returns>
    internal static bool TryParseCandidate(
        EmailProto.SyncCandidate candidate,
        out Guid accountId,
        out Guid userId)
    {
        accountId = Guid.Empty;
        userId = Guid.Empty;

        if (candidate is null)
            return false;

        return Guid.TryParse(candidate.AccountId, out accountId)
            && Guid.TryParse(candidate.UserId, out userId)
            && accountId != Guid.Empty
            && userId != Guid.Empty;
    }

    private static async Task<bool> WaitForNextTickAsync(PeriodicTimer timer, CancellationToken stoppingToken)
    {
        try
        {
            return await timer.WaitForNextTickAsync(stoppingToken);
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }
}
