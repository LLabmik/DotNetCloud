using DotNetCloud.Core.Capabilities;
using DotNetCloud.Core.DTOs;
using DotNetCloud.Core.Server.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace DotNetCloud.Core.Server.Tests.Services;

/// <summary>
/// Tests for the bounded <see cref="AdminEmailDispatcher"/> queue.
/// </summary>
[TestClass]
public sealed class AdminEmailDispatcherTests
{
    private static AdminEmailEvent NewEvent() => new()
    {
        EventKey = "user.created",
        Group = AdminEmailGroup.Users,
        Title = "Test",
        Summary = "Summary",
    };

    [TestMethod]
    public async Task EnqueueAsync_WhenQueueFull_DropsWithoutThrowing_AndAuditsAtMostOncePerWindow()
    {
        var audit = new Mock<IAuditLogger>();
        audit
            .Setup(a => a.LogAsync(It.IsAny<AuditEntry>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var services = new ServiceCollection();
        services.AddSingleton(audit.Object);
        await using var provider = services.BuildServiceProvider();

        var time = new ManualTimeProvider(new DateTimeOffset(2027, 1, 1, 12, 0, 0, TimeSpan.Zero));
        var dispatcher = new AdminEmailDispatcher(
            provider.GetRequiredService<IServiceScopeFactory>(),
            time,
            NullLogger<AdminEmailDispatcher>.Instance);

        for (var i = 0; i < AdminEmailDispatcher.Capacity + 5; i++)
        {
            await dispatcher.EnqueueAsync(NewEvent());
        }

        await WaitUntilAsync(() => audit.Invocations.Any(i => i.Method.Name == nameof(IAuditLogger.LogAsync)));

        // More drops inside the 15-minute window must not add audit entries.
        await dispatcher.EnqueueAsync(NewEvent());
        await Task.Delay(150);
        var dropEntries = audit.Invocations
            .Where(i => i.Method.Name == nameof(IAuditLogger.LogAsync))
            .Select(i => i.Arguments.Count > 0 ? i.Arguments[0] as AuditEntry : null)
            .Where(e => e is not null && e.Description != null && e.Description.StartsWith("admin-email-queue-full", StringComparison.Ordinal))
            .ToList();
        Assert.AreEqual(1, dropEntries.Count);

        time.Advance(TimeSpan.FromMinutes(16));
        await dispatcher.EnqueueAsync(NewEvent());
        await WaitUntilAsync(() =>
        {
            var count = audit.Invocations
                .Count(i => i.Method.Name == nameof(IAuditLogger.LogAsync));
            return count >= 2;
        });
    }

    private static async Task WaitUntilAsync(Func<bool> condition, int timeoutMs = 3000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (!condition())
        {
            if (DateTime.UtcNow >= deadline)
            {
                Assert.Fail("Timed out waiting for the condition.");
            }

            await Task.Delay(10);
        }
    }
}
