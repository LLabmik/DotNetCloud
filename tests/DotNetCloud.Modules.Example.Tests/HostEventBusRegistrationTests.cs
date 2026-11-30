using DotNetCloud.Core.Authorization;
using DotNetCloud.Core.Events;
using DotNetCloud.Modules.Example.Host.Services;
using Microsoft.Extensions.DependencyInjection;

namespace DotNetCloud.Modules.Example.Tests;

/// <summary>
/// Guards the Example host's event-bus registration.
/// </summary>
/// <remarks>
/// <c>ExampleModule.InitializeAsync</c> resolves <see cref="IEventBus"/> to subscribe its handlers.
/// The host did not register one, so every <c>Initialize</c> call from the supervisor failed with
/// "No service for type IEventBus has been registered" and the module never reported Healthy.
/// </remarks>
[TestClass]
public class HostEventBusRegistrationTests
{
    [TestMethod]
    public void AddInProcessEventBus_RegistersTheBusAsASingleton()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddInProcessEventBus();

        using var provider = services.BuildServiceProvider();
        var first = provider.GetService<IEventBus>();
        var second = provider.GetService<IEventBus>();

        Assert.IsNotNull(first);
        Assert.AreSame(first, second);
    }

    [TestMethod]
    public async Task AddInProcessEventBus_SubscribedHandlerReceivesPublishedEvent()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddInProcessEventBus();

        using var provider = services.BuildServiceProvider();
        var bus = provider.GetRequiredService<IEventBus>();
        var handler = new RecordingHandler();

        await bus.SubscribeAsync<HostProbeEvent>(handler);
        await bus.PublishAsync(
            new HostProbeEvent { EventId = Guid.CreateVersion7(), CreatedAt = DateTime.UtcNow },
            CallerContext.CreateSystemContext());

        Assert.AreEqual(1, handler.Handled);
    }

    private sealed record HostProbeEvent : IEvent
    {
        public required Guid EventId { get; init; }

        public required DateTime CreatedAt { get; init; }
    }

    private sealed class RecordingHandler : IEventHandler<HostProbeEvent>
    {
        public int Handled { get; private set; }

        public Task HandleAsync(HostProbeEvent @event, CancellationToken cancellationToken = default)
        {
            Handled++;
            return Task.CompletedTask;
        }
    }
}
