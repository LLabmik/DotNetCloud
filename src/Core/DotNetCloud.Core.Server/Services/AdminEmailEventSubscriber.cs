using DotNetCloud.Core.DTOs;
using DotNetCloud.Core.Events;
using DotNetCloud.Core.Services;
using Microsoft.Extensions.Logging;
using IEventBus = DotNetCloud.Core.Events.IEventBus;

namespace DotNetCloud.Core.Server.Services;

/// <summary>
/// Translates domain events into administrator notification email events.
/// </summary>
/// <remarks>
/// Subscribes <see cref="UserCreatedEvent"/> and <see cref="UserDeletedEvent"/> on the event bus
/// and hooks <see cref="DatabaseConnectivityState.AvailabilityChanged"/> for database
/// outage/recovery mails.
/// </remarks>
internal sealed class AdminEmailEventSubscriber : IHostedService
{
    private readonly IEventBus _eventBus;
    private readonly AdminEmailUserEventHandler _userHandler;
    private readonly IAdminEmailDispatcher _dispatcher;
    private readonly DatabaseConnectivityState _connectivity;
    private readonly ILogger<AdminEmailEventSubscriber> _logger;

    /// <summary>Initializes a new instance of <see cref="AdminEmailEventSubscriber"/>.</summary>
    public AdminEmailEventSubscriber(
        IEventBus eventBus,
        AdminEmailUserEventHandler userHandler,
        IAdminEmailDispatcher dispatcher,
        DatabaseConnectivityState connectivity,
        ILogger<AdminEmailEventSubscriber> logger)
    {
        _eventBus = eventBus ?? throw new ArgumentNullException(nameof(eventBus));
        _userHandler = userHandler ?? throw new ArgumentNullException(nameof(userHandler));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _connectivity = connectivity ?? throw new ArgumentNullException(nameof(connectivity));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        await _eventBus.SubscribeAsync<UserCreatedEvent>(_userHandler, cancellationToken);
        await _eventBus.SubscribeAsync<UserDeletedEvent>(_userHandler, cancellationToken);
        _connectivity.AvailabilityChanged += OnAvailabilityChanged;

        _logger.LogInformation(
            "Administrator email subscriber registered (user created, user deleted, database availability).");
    }

    /// <inheritdoc />
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        _connectivity.AvailabilityChanged -= OnAvailabilityChanged;
        await _eventBus.UnsubscribeAsync<UserCreatedEvent>(_userHandler, cancellationToken);
        await _eventBus.UnsubscribeAsync<UserDeletedEvent>(_userHandler, cancellationToken);
    }

    private void OnAvailabilityChanged(object? sender, EventArgs e)
    {
        var available = _connectivity.IsAvailable;

        var adminEvent = new AdminEmailEvent
        {
            EventKey = available ? AdminEmailEventKeys.DatabaseRecovered : AdminEmailEventKeys.DatabaseUnavailable,
            Group = AdminEmailGroup.System,
            Title = available ? "Database connection restored" : "Database unavailable",
            Summary = available
                ? "The DotNetCloud database is reachable again."
                : "The DotNetCloud database could not be reached. The server is running in degraded mode until the connection is restored.",
            DetailRows = [new AdminEmailDetailRow("Database status", available ? "Available" : "Unavailable")],
            ActionUrl = "/admin/system",
            IsBursty = true,
        };

        // EnqueueAsync is non-blocking and never throws; the dedupe window prevents flap-spam.
        _ = _dispatcher.EnqueueAsync(adminEvent);
    }
}

/// <summary>
/// Event handler turning <see cref="UserCreatedEvent"/> / <see cref="UserDeletedEvent"/> into
/// administrator notification emails.
/// </summary>
internal sealed class AdminEmailUserEventHandler :
    IEventHandler<UserCreatedEvent>,
    IEventHandler<UserDeletedEvent>
{
    private readonly IAdminEmailDispatcher _dispatcher;
    private readonly TimeProvider _timeProvider;

    /// <summary>Initializes a new instance of <see cref="AdminEmailUserEventHandler"/>.</summary>
    public AdminEmailUserEventHandler(IAdminEmailDispatcher dispatcher, TimeProvider timeProvider)
    {
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
    }

    /// <inheritdoc />
    public async Task HandleAsync(UserCreatedEvent @event, CancellationToken cancellationToken = default)
    {
        // Demo registrations are noisy and disposable; never email about them.
        if (@event.IsDemoUser)
        {
            return;
        }

        var displayName = string.IsNullOrWhiteSpace(@event.DisplayName) ? "(not set)" : @event.DisplayName!;
        var createdBy = !string.IsNullOrWhiteSpace(@event.CreatedByUserName)
            ? @event.CreatedByUserId is { } creatorId
                ? $"{@event.CreatedByUserName} ({creatorId})"
                : @event.CreatedByUserName!
            : @event.CreatedByUserId is { } creatorOnly ? creatorOnly.ToString() : "Self Created";

        await _dispatcher.EnqueueAsync(new AdminEmailEvent
        {
            EventKey = AdminEmailEventKeys.UserCreated,
            Group = AdminEmailGroup.Users,
            Title = "New user registered",
            Summary = $"A new user account '{@event.UserName}' was created.",
            DetailRows =
            [
                new AdminEmailDetailRow("Username", @event.UserName),
                new AdminEmailDetailRow("Display name", displayName),
                new AdminEmailDetailRow("User ID", @event.UserId.ToString()),
                new AdminEmailDetailRow("Created by", createdBy),
                new AdminEmailDetailRow("Registered at (UTC)", FormatUtc(@event.CreatedAt)),
            ],
            ActionUrl = "/admin/users",
            OccurredAtUtc = @event.CreatedAt == default ? _timeProvider.GetUtcNow().UtcDateTime : @event.CreatedAt,
        }, cancellationToken);
    }

    /// <inheritdoc />
    public async Task HandleAsync(UserDeletedEvent @event, CancellationToken cancellationToken = default)
    {
        var userName = string.IsNullOrWhiteSpace(@event.UserName) ? "(unknown)" : @event.UserName!;
        var deletedBy = string.IsNullOrWhiteSpace(@event.DeletedByUserName)
            ? @event.DeletedByUserId is { } actorId ? actorId.ToString() : "System (automated)"
            : @event.DeletedByUserName!;
        var deletedByText = @event.DeletedByUserId is { } deletedByActor
            && !string.IsNullOrWhiteSpace(@event.DeletedByUserName)
            ? $"{deletedBy} ({deletedByActor})"
            : deletedBy;

        await _dispatcher.EnqueueAsync(new AdminEmailEvent
        {
            EventKey = AdminEmailEventKeys.UserDeleted,
            Group = AdminEmailGroup.Users,
            Title = "User deleted",
            Summary = $"The user account '{userName}' was permanently deleted by {deletedBy}.",
            DetailRows =
            [
                new AdminEmailDetailRow("Username", userName),
                new AdminEmailDetailRow("User ID", @event.UserId.ToString()),
                new AdminEmailDetailRow("Deleted by", deletedByText),
                new AdminEmailDetailRow("Deleted at (UTC)", FormatUtc(@event.DeletedAt)),
            ],
            ActionUrl = "/admin/users",
            OccurredAtUtc = @event.DeletedAt == default ? _timeProvider.GetUtcNow().UtcDateTime : @event.DeletedAt,
        }, cancellationToken);
    }

    private static string FormatUtc(DateTime value) =>
        value.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);
}
