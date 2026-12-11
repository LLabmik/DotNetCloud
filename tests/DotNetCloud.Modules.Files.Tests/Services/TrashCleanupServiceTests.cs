using DotNetCloud.Core.Events;
using DotNetCloud.Core.Services;
using DotNetCloud.Modules.Files.Data;
using DotNetCloud.Modules.Files.Data.Services.Background;
using DotNetCloud.Modules.Files.Events;
using DotNetCloud.Modules.Files.Models;
using DotNetCloud.Modules.Files.Options;
using DotNetCloud.Modules.Files.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using IEventBus = DotNetCloud.Core.Events.IEventBus;

namespace DotNetCloud.Modules.Files.Tests.Services;

/// <summary>
/// Tests for <see cref="TrashCleanupService"/> retention purge side effects.
/// </summary>
[TestClass]
public class TrashCleanupServiceTests
{
    [TestMethod]
    public async Task CleanupAsync_ExpiredTrash_ReleasesQuotaAndPublishesDelete()
    {
        var databaseName = Guid.CreateVersion7().ToString();
        var ownerId = Guid.CreateVersion7();

        var services = new ServiceCollection();
        services.AddDbContext<FilesDbContext>(o => o.UseInMemoryDatabase(databaseName));
        services.AddSingleton(Mock.Of<IFileStorageEngine>());

        var quotaMock = new Mock<IQuotaService>();
        services.AddSingleton(quotaMock.Object);
        var eventBusMock = new Mock<IEventBus>();
        services.AddSingleton(eventBusMock.Object);
        services.AddSingleton(Mock.Of<IBackgroundServiceTracker>());

        using var provider = services.BuildServiceProvider();

        using (var scope = provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<FilesDbContext>();
            var trashed = new FileNode
            {
                Name = "old.bin",
                NodeType = FileNodeType.File,
                OwnerId = ownerId,
                Size = 1234,
                IsDeleted = true,
                DeletedAt = DateTime.UtcNow.AddDays(-45),
                DeletedByUserId = ownerId,
            };
            trashed.MaterializedPath = $"/{trashed.Id}";
            db.FileNodes.Add(trashed);
            await db.SaveChangesAsync();
        }

        var service = new TrashCleanupService(
            provider.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<TrashCleanupService>.Instance,
            Microsoft.Extensions.Options.Options.Create(new TrashRetentionOptions { RetentionDays = 30 }),
            provider.GetRequiredService<IBackgroundServiceTracker>());

        await service.CleanupAsync(CancellationToken.None);

        quotaMock.Verify(q => q.AdjustUsedBytesAsync(ownerId, -1234, It.IsAny<CancellationToken>()), Times.Once,
            "Retention must release the quota the interactive delete would have released.");
        eventBusMock.Verify(e => e.PublishAsync(
                It.IsAny<FileDeletedEvent>(),
                It.IsAny<DotNetCloud.Core.Authorization.CallerContext>(),
                It.IsAny<CancellationToken>()),
            Times.Once,
            "Clients must be told that the file is gone.");
    }
}
