using DotNetCloud.Core.DTOs;
using DotNetCloud.Core.Events;
using DotNetCloud.Core.Server.Services;
using DotNetCloud.Core.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace DotNetCloud.Core.Server.Tests.Services;

/// <summary>
/// Tests for <see cref="AdminEmailUserEventHandler"/> and <see cref="AdminEmailEventSubscriber"/>.
/// </summary>
[TestClass]
public sealed class AdminEmailEventSubscriberTests
{
    private Mock<IAdminEmailDispatcher> _dispatcher = null!;

    [TestInitialize]
    public void Setup()
    {
        _dispatcher = new Mock<IAdminEmailDispatcher>();
        _dispatcher
            .Setup(d => d.EnqueueAsync(It.IsAny<AdminEmailEvent>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
    }

    private AdminEmailUserEventHandler CreateHandler() =>
        new(_dispatcher.Object, TimeProvider.System);

    [TestMethod]
    public async Task UserCreatedEvent_EnqueuesUsersGroupEmail()
    {
        var evt = new UserCreatedEvent
        {
            EventId = Guid.CreateVersion7(),
            CreatedAt = new DateTime(2027, 1, 1, 12, 0, 0, DateTimeKind.Utc),
            UserId = Guid.CreateVersion7(),
            UserName = "alice",
            DisplayName = "Alice",
        };

        await CreateHandler().HandleAsync(evt);

        _dispatcher.Verify(
            d => d.EnqueueAsync(
                It.Is<AdminEmailEvent>(e =>
                    e.EventKey == AdminEmailEventKeys.UserCreated
                    && e.Group == AdminEmailGroup.Users
                    && e.Summary.Contains("alice", StringComparison.Ordinal)
                    && !e.IsBursty),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [TestMethod]
    public async Task UserCreatedEvent_ClosedSystem_EmailNamesTheCreatingAdministrator()
    {
        var adminId = Guid.CreateVersion7();
        var evt = new UserCreatedEvent
        {
            EventId = Guid.CreateVersion7(),
            CreatedAt = DateTime.UtcNow,
            UserId = Guid.CreateVersion7(),
            UserName = "newbie",
            DisplayName = "Newbie",
            CreatedByUserId = adminId,
            CreatedByUserName = "admin1",
        };

        await CreateHandler().HandleAsync(evt);

        _dispatcher.Verify(
            d => d.EnqueueAsync(
                It.Is<AdminEmailEvent>(e =>
                    e.EventKey == AdminEmailEventKeys.UserCreated
                    && e.DetailRows != null
                    && e.DetailRows.Any(r => r.Label == "Created by" && r.Value == $"admin1 ({adminId})")),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [TestMethod]
    public async Task UserCreatedEvent_SelfRegistration_ShowsSelfCreated()
    {
        var evt = new UserCreatedEvent
        {
            EventId = Guid.CreateVersion7(),
            CreatedAt = DateTime.UtcNow,
            UserId = Guid.CreateVersion7(),
            UserName = "newbie",
            DisplayName = "Newbie",
        };

        await CreateHandler().HandleAsync(evt);

        _dispatcher.Verify(
            d => d.EnqueueAsync(
                It.Is<AdminEmailEvent>(e =>
                    e.EventKey == AdminEmailEventKeys.UserCreated
                    && e.DetailRows != null
                    && e.DetailRows.Any(r => r.Label == "Created by" && r.Value == "Self Created")),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [TestMethod]
    public async Task UserCreatedEvent_DemoUser_IsSkipped()
    {
        var evt = new UserCreatedEvent
        {
            EventId = Guid.CreateVersion7(),
            CreatedAt = DateTime.UtcNow,
            UserId = Guid.CreateVersion7(),
            UserName = "trial",
            IsDemoUser = true,
        };

        await CreateHandler().HandleAsync(evt);

        _dispatcher.Verify(
            d => d.EnqueueAsync(It.IsAny<AdminEmailEvent>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [TestMethod]
    public async Task UserDeletedEvent_EmailNamesTheUser()
    {
        var evt = new UserDeletedEvent
        {
            EventId = Guid.CreateVersion7(),
            CreatedAt = DateTime.UtcNow,
            UserId = Guid.CreateVersion7(),
            UserName = "bob",
            DeletedAt = new DateTime(2027, 1, 1, 12, 0, 0, DateTimeKind.Utc),
        };

        await CreateHandler().HandleAsync(evt);

        _dispatcher.Verify(
            d => d.EnqueueAsync(
                It.Is<AdminEmailEvent>(e =>
                    e.EventKey == AdminEmailEventKeys.UserDeleted
                    && e.Group == AdminEmailGroup.Users
                    && e.Summary.Contains("bob", StringComparison.Ordinal)
                    && e.DetailRows != null
                    && e.DetailRows.Any(r => r.Value == "bob")),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [TestMethod]
    public async Task UserDeletedEvent_EmailNamesTheDeletingAdministrator()
    {
        var adminId = Guid.CreateVersion7();
        var evt = new UserDeletedEvent
        {
            EventId = Guid.CreateVersion7(),
            CreatedAt = DateTime.UtcNow,
            UserId = Guid.CreateVersion7(),
            UserName = "bob",
            DeletedAt = new DateTime(2027, 1, 1, 12, 0, 0, DateTimeKind.Utc),
            DeletedByUserId = adminId,
            DeletedByUserName = "alice",
        };

        await CreateHandler().HandleAsync(evt);

        _dispatcher.Verify(
            d => d.EnqueueAsync(
                It.Is<AdminEmailEvent>(e =>
                    e.EventKey == AdminEmailEventKeys.UserDeleted
                    && e.Summary.Contains("alice", StringComparison.Ordinal)
                    && e.DetailRows != null
                    && e.DetailRows.Any(r => r.Label == "Deleted by" && r.Value == $"alice ({adminId})")),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [TestMethod]
    public async Task UserDeletedEvent_WithoutActor_ReportsAutomatedDeletion()
    {
        var evt = new UserDeletedEvent
        {
            EventId = Guid.CreateVersion7(),
            CreatedAt = DateTime.UtcNow,
            UserId = Guid.CreateVersion7(),
            UserName = "bob",
            DeletedAt = new DateTime(2027, 1, 1, 12, 0, 0, DateTimeKind.Utc),
        };

        await CreateHandler().HandleAsync(evt);

        _dispatcher.Verify(
            d => d.EnqueueAsync(
                It.Is<AdminEmailEvent>(e =>
                    e.EventKey == AdminEmailEventKeys.UserDeleted
                    && e.DetailRows != null
                    && e.DetailRows.Any(r => r.Label == "Deleted by" && r.Value == "System (automated)")),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [TestMethod]
    public async Task Subscriber_SubscribesAndUnsubscribesUserEvents_AndHooksDatabaseAvailability()
    {
        var eventBus = new Mock<IEventBus>();
        eventBus
            .Setup(b => b.SubscribeAsync(It.IsAny<IEventHandler<UserCreatedEvent>>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        eventBus
            .Setup(b => b.SubscribeAsync(It.IsAny<IEventHandler<UserDeletedEvent>>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        eventBus
            .Setup(b => b.UnsubscribeAsync(It.IsAny<IEventHandler<UserCreatedEvent>>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        eventBus
            .Setup(b => b.UnsubscribeAsync(It.IsAny<IEventHandler<UserDeletedEvent>>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var connectivity = new DatabaseConnectivityState();
        var subscriber = new AdminEmailEventSubscriber(
            eventBus.Object,
            CreateHandler(),
            _dispatcher.Object,
            connectivity,
            NullLogger<AdminEmailEventSubscriber>.Instance);

        await subscriber.StartAsync(CancellationToken.None);
        connectivity.SetAvailable(false);

        _dispatcher.Verify(
            d => d.EnqueueAsync(
                It.Is<AdminEmailEvent>(e =>
                    e.EventKey == AdminEmailEventKeys.DatabaseUnavailable
                    && e.Group == AdminEmailGroup.System
                    && e.IsBursty),
                It.IsAny<CancellationToken>()),
            Times.Once);

        connectivity.SetAvailable(true);
        _dispatcher.Verify(
            d => d.EnqueueAsync(
                It.Is<AdminEmailEvent>(e => e.EventKey == AdminEmailEventKeys.DatabaseRecovered && e.IsBursty),
                It.IsAny<CancellationToken>()),
            Times.Once);

        await subscriber.StopAsync(CancellationToken.None);

        // Events after StopAsync must not be translated any more.
        connectivity.SetAvailable(false);
        _dispatcher.Verify(
            d => d.EnqueueAsync(
                It.Is<AdminEmailEvent>(e => e.EventKey == AdminEmailEventKeys.DatabaseUnavailable),
                It.IsAny<CancellationToken>()),
            Times.Once);

        eventBus.Verify(
            b => b.UnsubscribeAsync(It.IsAny<IEventHandler<UserCreatedEvent>>(), It.IsAny<CancellationToken>()),
            Times.Once);
        eventBus.Verify(
            b => b.UnsubscribeAsync(It.IsAny<IEventHandler<UserDeletedEvent>>(), It.IsAny<CancellationToken>()),
            Times.Once);
    }
}
