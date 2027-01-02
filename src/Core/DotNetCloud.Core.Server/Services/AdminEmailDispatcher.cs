using System.Threading.Channels;
using DotNetCloud.Core;
using DotNetCloud.Core.Capabilities;
using DotNetCloud.Core.DTOs;
using DotNetCloud.Core.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace DotNetCloud.Core.Server.Services;

/// <summary>
/// Bounded in-memory queue feeding <see cref="AdminEmailDispatcherHostedService"/>.
/// </summary>
/// <remarks>
/// Enqueueing is non-blocking and never throws into the caller. When the queue is full the
/// newest event is dropped with a warning and at most one audit entry per 15-minute window.
/// </remarks>
internal sealed class AdminEmailDispatcher : IAdminEmailDispatcher
{
    /// <summary>Maximum number of queued events before new events are dropped.</summary>
    internal const int Capacity = 500;

    /// <summary>Minimum interval between "queue full" audit entries.</summary>
    internal static readonly TimeSpan DropAuditWindow = TimeSpan.FromMinutes(15);

    private readonly Channel<AdminEmailEvent> _channel;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<AdminEmailDispatcher> _logger;
    private readonly object _dropGate = new();
    private DateTimeOffset _lastDropAuditAt = DateTimeOffset.MinValue;

    /// <summary>Initializes a new instance of <see cref="AdminEmailDispatcher"/>.</summary>
    public AdminEmailDispatcher(
        IServiceScopeFactory scopeFactory,
        TimeProvider timeProvider,
        ILogger<AdminEmailDispatcher> logger)
    {
        _scopeFactory = scopeFactory ?? throw new ArgumentNullException(nameof(scopeFactory));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));

        _channel = Channel.CreateBounded<AdminEmailEvent>(new BoundedChannelOptions(Capacity)
        {
            // Wait mode makes TryWrite return false when full, so the drop is detected here
            // instead of being swallowed silently by DropWrite.
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = true,
            SingleWriter = false,
        });
    }

    /// <summary>Reader consumed by the dispatcher worker.</summary>
    internal ChannelReader<AdminEmailEvent> Reader => _channel.Reader;

    /// <inheritdoc />
    public Task EnqueueAsync(AdminEmailEvent adminEvent, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(adminEvent);

        if (!_channel.Writer.TryWrite(adminEvent))
        {
            _logger.LogWarning(
                "Administrator email queue is full; dropping event {EventKey}.",
                LogSanitizer.Sanitize(adminEvent.EventKey));
            TryAuditDrop(adminEvent.EventKey);
        }

        return Task.CompletedTask;
    }

    private void TryAuditDrop(string eventKey)
    {
        var now = _timeProvider.GetUtcNow();
        lock (_dropGate)
        {
            if (now - _lastDropAuditAt < DropAuditWindow)
            {
                return;
            }

            _lastDropAuditAt = now;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var audit = scope.ServiceProvider.GetService<IAuditLogger>();
                if (audit is null)
                {
                    return;
                }

                await audit.LogAsync(new AuditEntry
                {
                    Caller = DotNetCloud.Core.Authorization.CallerContext.CreateSystemContext(),
                    ModuleId = "dotnetcloud.core",
                    Action = AuditAction.Create,
                    EntityType = "AdminEmail",
                    EntityId = Guid.CreateVersion7(),
                    Description = $"admin-email-queue-full:{LogSanitizer.Sanitize(eventKey)}",
                });
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Failed to write the administrator email queue-full audit entry.");
            }
        });
    }
}
