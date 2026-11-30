using DotNetCloud.Core.DTOs.Media;
using DotNetCloud.Core.Server.Services;
using DotNetCloud.Core.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace DotNetCloud.Core.Server.Tests.Services;

/// <summary>
/// Covers the core-side scan coordinator behind the <c>IMediaLibrary</c> capability.
/// </summary>
[TestClass]
public class MediaLibraryScanCoordinatorTests
{
    private static readonly MediaLibrarySource Source = new()
    {
        SourceKind = MediaLibrarySourceKind.OwnedFileNode,
        FolderId = Guid.CreateVersion7(),
        DisplayPath = "/Photos",
        DisplayName = "Photos",
        Enabled = true,
    };

    [TestMethod]
    public async Task Start_CompletesTheScan_AndReportsTheFinalResult()
    {
        var scanner = new FakeScanner(waitForCancel: false);
        var coordinator = CreateCoordinator(scanner);
        var moduleId = "dotnetcloud.photos";
        var userId = Guid.CreateVersion7();

        var scanId = coordinator.Start(moduleId, "Photos", userId, [Source]);

        await WaitUntilAsync(() => coordinator.GetStatus(moduleId, userId, scanId) is { Running: false });

        var status = coordinator.GetStatus(moduleId, userId, scanId)!;
        Assert.IsFalse(status.Canceled);
        Assert.IsFalse(status.Failed);
        Assert.AreEqual(3, status.TotalFound);
        Assert.AreEqual(2, status.Imported);
        Assert.AreEqual(1, status.Skipped);
        Assert.AreEqual(100, status.PercentComplete);
        Assert.AreEqual("Photos", scanner.LastMediaType);
    }

    [TestMethod]
    public void GetStatus_IsScopedToTheModuleAndUser()
    {
        var coordinator = CreateCoordinator(new FakeScanner(waitForCancel: true));
        var moduleId = "dotnetcloud.photos";
        var userId = Guid.CreateVersion7();

        var scanId = coordinator.Start(moduleId, "Photos", userId, [Source]);

        Assert.IsNull(coordinator.GetStatus("dotnetcloud.music", userId, scanId));
        Assert.IsNull(coordinator.GetStatus(moduleId, Guid.CreateVersion7(), scanId));
        Assert.IsNotNull(coordinator.GetStatus(moduleId, userId, scanId));
    }

    [TestMethod]
    public async Task Start_WhileRunning_ReturnsTheSameHandle()
    {
        var coordinator = CreateCoordinator(new FakeScanner(waitForCancel: true));
        var moduleId = "dotnetcloud.photos";
        var userId = Guid.CreateVersion7();

        var first = coordinator.Start(moduleId, "Photos", userId, [Source]);
        var second = coordinator.Start(moduleId, "Photos", userId, [Source]);

        Assert.AreEqual(first, second);

        coordinator.Cancel(moduleId, userId, first);
        await WaitUntilAsync(() => coordinator.GetStatus(moduleId, userId, first) is { Running: false });
    }

    [TestMethod]
    public async Task Cancel_MarksTheScanCancelled()
    {
        var coordinator = CreateCoordinator(new FakeScanner(waitForCancel: true));
        var moduleId = "dotnetcloud.photos";
        var userId = Guid.CreateVersion7();

        var scanId = coordinator.Start(moduleId, "Photos", userId, [Source]);
        await WaitUntilAsync(() => coordinator.GetStatus(moduleId, userId, scanId) is { Running: true, Phase: "Indexing" });

        Assert.IsTrue(coordinator.Cancel(moduleId, userId, scanId));

        await WaitUntilAsync(() => coordinator.GetStatus(moduleId, userId, scanId) is { Running: false, Canceled: true });
    }

    [TestMethod]
    public void TryResolveMediaType_KnownModule_ReturnsItsMediaType()
    {
        Assert.IsTrue(ModuleMediaLibraryService.TryResolveMediaType("dotnetcloud.photos", out var mediaType, out var scanType));
        Assert.AreEqual("photos", mediaType);
        Assert.AreEqual("Photos", scanType);

        Assert.IsTrue(ModuleMediaLibraryService.TryResolveMediaType("dotnetcloud.music", out mediaType, out scanType));
        Assert.AreEqual("music", mediaType);
        Assert.AreEqual("Music", scanType);

        Assert.IsTrue(ModuleMediaLibraryService.TryResolveMediaType("dotnetcloud.video", out mediaType, out scanType));
        Assert.AreEqual("video", mediaType);
        Assert.AreEqual("Video", scanType);

        Assert.IsFalse(ModuleMediaLibraryService.TryResolveMediaType("dotnetcloud.notes", out _, out _));
    }

    private static MediaLibraryScanCoordinator CreateCoordinator(FakeScanner scanner)
    {
        var services = new ServiceCollection();
        services.AddSingleton<IMediaLibraryScanner>(scanner);
        var provider = services.BuildServiceProvider();

        return new MediaLibraryScanCoordinator(
            provider.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<MediaLibraryScanCoordinator>.Instance);
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);

        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                Assert.Fail("The scan did not reach the expected state in time.");
            }

            await Task.Delay(25);
        }
    }

    private sealed class FakeScanner : IMediaLibraryScanner
    {
        private readonly bool _waitForCancel;

        public FakeScanner(bool waitForCancel) => _waitForCancel = waitForCancel;

        public string? LastMediaType { get; private set; }

        public async Task<MediaScanResult> ScanSourcesAsync(
            IReadOnlyCollection<MediaLibrarySource> sources,
            Guid ownerId,
            string mediaType,
            IProgress<MediaScanProgress>? progress = null,
            CancellationToken cancellationToken = default)
        {
            LastMediaType = mediaType;

            progress?.Report(new MediaScanProgress
            {
                Phase = "Indexing",
                TotalFiles = 2,
                FilesProcessed = 1,
                Imported = 1,
                PercentComplete = 50,
            });

            if (_waitForCancel)
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }

            return new MediaScanResult { TotalFound = 3, Imported = 2, Skipped = 1 };
        }

        public Task<MediaScanResult> ScanAsync(string directoryPath, Guid ownerId, string mediaType, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<MediaScanResult> ScanFolderAsync(Guid? folderId, Guid ownerId, string mediaType, IProgress<MediaScanProgress>? progress = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<MediaDiscoveryResult> DiscoverNewMediaFilesAsync(IReadOnlyCollection<MediaLibrarySource> sources, Guid ownerId, string mediaType, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<int> CountLibraryItemsNotInSourcesAsync(IReadOnlyCollection<MediaLibrarySource> remainingSources, Guid ownerId, string mediaType, CancellationToken cancellationToken = default) =>
            Task.FromResult(0);

        public Task<int> RemoveLibraryItemsNotInSourcesAsync(IReadOnlyCollection<MediaLibrarySource> remainingSources, Guid ownerId, string mediaType, CancellationToken cancellationToken = default) =>
            Task.FromResult(0);
    }
}
