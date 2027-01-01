using System.Text.Json;
using DotNetCloud.Core.Authorization;
using DotNetCloud.Core.Capabilities;
using DotNetCloud.Core.Events;
using DotNetCloud.Core.Grpc.Capabilities;
using DotNetCloud.Core.Server.Grpc.Services;
using DotNetCloud.Core.Server.ModuleLoading;
using DotNetCloud.Core.Server.Services;
using DotNetCloud.Core.Server.Tests.Services;
using DotNetCloud.Modules.Chat.DTOs;
using DotNetCloud.Modules.Chat.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace DotNetCloud.Core.Server.Tests.Grpc;

/// <summary>
/// Regression tests for the CodeQL <c>cs/log-forging</c> alerts in
/// <see cref="CoreCapabilitiesServiceImpl"/>: request-provided values must be sanitized before
/// they reach a log entry.
/// </summary>
[TestClass]
public class CoreCapabilitiesLogSanitizationTests
{
    private const string ModuleId = "dotnetcloud.chat";
    private const string Hostile = "evil\r\nforged line";
    private const string HostileSanitized = "evil forged line";

    [TestMethod]
    public async Task GetUser_CrlfInUserId_DoesNotWriteLineBreaksToLog()
    {
        var logger = new CapturingLogger<CoreCapabilitiesServiceImpl>();
        var service = CreateService(logger);

        var response = await service.GetUser(
            new GetUserRequest { UserId = Hostile }, Context());

        Assert.IsFalse(response.Found);
        AssertNoLineBreaks(logger);
        Assert.IsTrue(logger.Messages.Any(m => m.Contains(HostileSanitized, StringComparison.Ordinal)));
    }

    [TestMethod]
    public async Task GetUser_ServiceFailure_LogsFailureEntry()
    {
        var logger = new CapturingLogger<CoreCapabilitiesServiceImpl>();
        var service = CreateService(logger);

        var response = await service.GetUser(
            new GetUserRequest { UserId = Guid.CreateVersion7().ToString() }, Context());

        Assert.IsFalse(response.Found);
        Assert.IsTrue(logger.Messages.Any(m => m.Contains("GetUser failed for", StringComparison.Ordinal)));
    }

    [TestMethod]
    public async Task LogAudit_CrlfInEntityType_DoesNotWriteLineBreaksToLog()
    {
        var logger = new CapturingLogger<CoreCapabilitiesServiceImpl>();
        var service = CreateService(logger);

        var response = await service.LogAudit(
            new LogAuditRequest
            {
                EntityType = Hostile,
                EntityId = "not-a-guid",
                Action = (int)AuditAction.Read,
            },
            Context());

        Assert.IsFalse(response.Success);
        AssertNoLineBreaks(logger);
        Assert.IsTrue(logger.Messages.Any(m => m.Contains(HostileSanitized, StringComparison.Ordinal)));
    }

    [TestMethod]
    public async Task LogAudit_AuditLoggerThrows_CrlfInEntityType_DoesNotWriteLineBreaksToLog()
    {
        var logger = new CapturingLogger<CoreCapabilitiesServiceImpl>();
        var service = CreateService(
            logger,
            configureServices: services => services.AddSingleton<IAuditLogger>(new ThrowingAuditLogger()));

        var response = await service.LogAudit(
            new LogAuditRequest
            {
                EntityType = Hostile,
                EntityId = Guid.CreateVersion7().ToString(),
                Action = (int)AuditAction.Read,
            },
            Context());

        Assert.IsFalse(response.Success);
        AssertNoLineBreaks(logger);
        Assert.IsTrue(logger.Messages.Any(m => m.Contains("LogAudit failed", StringComparison.Ordinal)));
    }

    [TestMethod]
    public async Task BroadcastRealtimeEvent_CrlfInGroupAndEventName_DoesNotWriteLineBreaksToLog()
    {
        var logger = new CapturingLogger<CoreCapabilitiesServiceImpl>();
        var broadcaster = new Mock<IRealtimeBroadcaster>();
        var service = CreateService(logger, broadcaster, declared: []);

        var response = await service.BroadcastRealtimeEvent(
            new BroadcastRealtimeEventRequest
            {
                Group = Hostile,
                EventName = Hostile,
                PayloadJson = "{}",
                TargetUserId = string.Empty,
            },
            Context());

        Assert.IsTrue(response.Success);
        AssertNoLineBreaks(logger);
        Assert.IsTrue(logger.Messages.Any(m => m.Contains(HostileSanitized, StringComparison.Ordinal)));
    }

    [TestMethod]
    public async Task BroadcastRealtimeEvent_BroadcasterThrows_CrlfInGroupAndEventName_DoesNotWriteLineBreaksToLog()
    {
        var logger = new CapturingLogger<CoreCapabilitiesServiceImpl>();
        var broadcaster = new Mock<IRealtimeBroadcaster>();
        broadcaster
            .Setup(b => b.BroadcastAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<object>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("boom"));
        var service = CreateService(logger, broadcaster, declared: []);

        var response = await service.BroadcastRealtimeEvent(
            new BroadcastRealtimeEventRequest
            {
                Group = Hostile,
                EventName = Hostile,
                PayloadJson = "{}",
                TargetUserId = string.Empty,
            },
            Context());

        Assert.IsFalse(response.Success);
        AssertNoLineBreaks(logger);
        Assert.IsTrue(logger.Messages.Any(m => m.Contains(HostileSanitized, StringComparison.Ordinal)));
    }

    [TestMethod]
    public async Task BroadcastRealtimeEvent_CalendarPushFailure_LogsSanitizedEventName()
    {
        var logger = new CapturingLogger<CoreCapabilitiesServiceImpl>();
        var broadcaster = new Mock<IRealtimeBroadcaster>();
        var chatApiClient = new Mock<DotNetCloud.Core.Services.ModuleApis.IChatApiClient>();
        chatApiClient
            .Setup(c => c.SendPushNotificationAsync(
                It.IsAny<Guid>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<IReadOnlyDictionary<string, string>?>(),
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("boom"));
        var service = CreateService(
            logger,
            broadcaster,
            declared: [],
            configureServices: services => services.AddSingleton(chatApiClient.Object));

        var response = await service.BroadcastRealtimeEvent(
            new BroadcastRealtimeEventRequest
            {
                EventName = "CalendarEventCreated",
                TargetUserId = Guid.CreateVersion7().ToString(),
                PayloadJson = "{}",
            },
            Context());

        Assert.IsTrue(response.Success);
        Assert.IsTrue(logger.Messages.Any(
            m => m.Contains("Failed to send push for calendar event CalendarEventCreated", StringComparison.Ordinal)));
    }

    [TestMethod]
    public async Task BroadcastRealtimeEvent_ChatForwarder_ModuleIdAndEventAreSanitizedInLog()
    {
        var logger = new CapturingLogger<CoreCapabilitiesServiceImpl>();
        var broadcaster = new Mock<IRealtimeBroadcaster>();
        var notifier = new Mock<IChatMessageNotifier>();
        var service = CreateService(
            logger,
            broadcaster,
            declared: [],
            configureServices: services => services.AddSingleton(notifier.Object));

        var channelId = Guid.CreateVersion7();
        var message = new MessageDto
        {
            Id = Guid.CreateVersion7(),
            Content = "hello",
            Type = "text",
        };
        var payload = JsonSerializer.Serialize(new { channelId, message });

        var response = await service.BroadcastRealtimeEvent(
            new BroadcastRealtimeEventRequest
            {
                Group = $"chat-channel-{channelId}",
                EventName = "NewMessage",
                PayloadJson = payload,
            },
            Context(moduleId: "dotnetcloud.chat\r\nforged line"));

        Assert.IsTrue(response.Success);
        AssertNoLineBreaks(logger);
        Assert.IsTrue(logger.Messages.Any(
            m => m.Contains("Forwarded NewMessage to IChatMessageNotifier", StringComparison.Ordinal)));
    }

    [TestMethod]
    public async Task BroadcastRealtimeEvent_ChatForwarderThrows_CrlfInModuleId_DoesNotWriteLineBreaksToLog()
    {
        var logger = new CapturingLogger<CoreCapabilitiesServiceImpl>();
        var broadcaster = new Mock<IRealtimeBroadcaster>();
        var notifier = new Mock<IChatMessageNotifier>();
        notifier
            .Setup(n => n.NotifyMessageReceived(It.IsAny<Guid>(), It.IsAny<MessageDto>()))
            .Throws(new InvalidOperationException("boom"));
        var service = CreateService(
            logger,
            broadcaster,
            declared: [],
            configureServices: services => services.AddSingleton(notifier.Object));

        var channelId = Guid.CreateVersion7();
        var message = new MessageDto
        {
            Id = Guid.CreateVersion7(),
            Content = "hello",
            Type = "text",
        };
        var payload = JsonSerializer.Serialize(new { channelId, message });

        var response = await service.BroadcastRealtimeEvent(
            new BroadcastRealtimeEventRequest
            {
                Group = $"chat-channel-{channelId}",
                EventName = "NewMessage",
                PayloadJson = payload,
            },
            Context(moduleId: "dotnetcloud.chat\r\nforged line"));

        Assert.IsTrue(response.Success);
        AssertNoLineBreaks(logger);
        Assert.IsTrue(logger.Messages.Any(
            m => m.Contains("Failed to forward NewMessage to IChatMessageNotifier", StringComparison.Ordinal)));
    }

    private static CoreCapabilitiesServiceImpl CreateService(
        ILogger<CoreCapabilitiesServiceImpl> logger,
        Mock<IRealtimeBroadcaster>? broadcaster = null,
        IReadOnlyCollection<string>? declared = null,
        Action<IServiceCollection>? configureServices = null)
    {
        var registry = new Mock<IModuleManifestRegistry>();
        registry
            .Setup(r => r.GetRealtimeEvents(It.IsAny<string>()))
            .Returns(declared);

        var services = new ServiceCollection();
        if (broadcaster is not null)
            services.AddSingleton(broadcaster.Object);
        services.AddSingleton(registry.Object);
        configureServices?.Invoke(services);
        var provider = services.BuildServiceProvider();

        return new CoreCapabilitiesServiceImpl(
            logger,
            provider,
            new SearchIndexingService(
                Mock.Of<IServiceScopeFactory>(),
                NullLogger<SearchIndexingService>.Instance),
            new ModuleEventInbox(
                Mock.Of<DotNetCloud.Core.Events.IEventBus>(),
                registry.Object,
                NullLogger<ModuleEventInbox>.Instance),
            ConsentTestDoubles.NoConsent());
    }

    private static TestServerCallContext Context(string moduleId = ModuleId)
    {
        var context = new TestServerCallContext();
        context.UserState["ModuleId"] = moduleId;
        context.UserState["CallerContext"] = CallerContext.CreateModuleContext(Guid.CreateVersion7());
        return context;
    }

    private static void AssertNoLineBreaks<T>(CapturingLogger<T> logger)
    {
        Assert.IsFalse(
            logger.Messages.Any(m => m.Contains('\r') || m.Contains('\n')),
            "log entries must not contain line breaks: " + string.Join(" | ", logger.Messages));
    }

    private sealed class ThrowingAuditLogger : IAuditLogger
    {
        public Task LogAsync(AuditEntry entry, CancellationToken cancellationToken = default)
            => throw new InvalidOperationException("boom");
    }

    private sealed class CapturingLogger<T> : ILogger<T>
    {
        public List<string> Messages { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
            => Messages.Add(formatter(state, exception));
    }
}
