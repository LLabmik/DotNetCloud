using DotNetCloud.Core.Events;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace DotNetCloud.Core.Server.AdminCli;

/// <summary>
/// Background lifecycle for Admin CLI sessions: reconciles stale history on startup, cleans up
/// deleted users' sessions, sweeps idle/timeout sessions and kills running processes on shutdown.
/// </summary>
public sealed class AdminCliHostedService : IHostedService
{
    private readonly AdminCliSessionManager _sessions;
    private readonly IEventBus _eventBus;
    private readonly ILogger<AdminCliHostedService> _logger;
    private readonly CancellationTokenSource _loopCts = new();
    private UserDeletedHandler? _handler;
    private Task? _loopTask;

    /// <summary>Initializes a new instance of the <see cref="AdminCliHostedService"/> class.</summary>
    public AdminCliHostedService(
        AdminCliSessionManager sessions,
        IEventBus eventBus,
        ILogger<AdminCliHostedService> logger)
    {
        _sessions = sessions ?? throw new ArgumentNullException(nameof(sessions));
        _eventBus = eventBus ?? throw new ArgumentNullException(nameof(eventBus));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        await _sessions.ReconcileHistoryAsync().ConfigureAwait(false);

        _handler = new UserDeletedHandler(_sessions, _logger);
        try
        {
            await _eventBus.SubscribeAsync<UserDeletedEvent>(_handler, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to subscribe Admin CLI user-deleted handler.");
        }

        _loopTask = Task.Run(() => SweepLoopAsync(_loopCts.Token));
    }

    /// <inheritdoc />
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        _loopCts.Cancel();

        if (_handler is not null)
        {
            try
            {
                await _eventBus.UnsubscribeAsync<UserDeletedEvent>(_handler, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to unsubscribe Admin CLI user-deleted handler.");
            }
        }

        await _sessions.ShutdownAsync().ConfigureAwait(false);
    }

    private async Task SweepLoopAsync(CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
        try
        {
            while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
            {
                await _sessions.SweepAsync().ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // Application is stopping.
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Admin CLI sweep loop failed.");
        }
    }

    private sealed class UserDeletedHandler : IEventHandler<UserDeletedEvent>
    {
        private readonly AdminCliSessionManager _sessions;
        private readonly ILogger _logger;

        public UserDeletedHandler(AdminCliSessionManager sessions, ILogger logger)
        {
            _sessions = sessions;
            _logger = logger;
        }

        public async Task HandleAsync(UserDeletedEvent @event, CancellationToken cancellationToken = default)
        {
            try
            {
                await _sessions.HandleUserDeletedAsync(@event.UserId).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to clean up Admin CLI state for a deleted user.");
            }
        }
    }
}
