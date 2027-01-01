using System.Net;
using DotNetCloud.Client.Core.Api;
using DotNetCloud.Client.Core.Sync;
using DotNetCloud.Client.Core.VirtualFiles;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace DotNetCloud.Client.Core.Tests.Sync;

[TestClass]
[DoNotParallelize]
public sealed class SyncContextManagerVfsProviderTests
{
    private string? _previousDataRoot;
    private string _dataRoot = null!;
    private string _localRoot = null!;
    private readonly List<FakeVirtualFileProvider> _createdProviders = [];
    private Mock<IVirtualFileProviderFactory> _factoryMock = null!;
    private SyncContextManager _manager = null!;

    [TestInitialize]
    public void Initialize()
    {
        _previousDataRoot = Environment.GetEnvironmentVariable("DOTNETCLOUD_SYNC_DATA_ROOT");
        _dataRoot = Path.Combine(Path.GetTempPath(), $"dnc-scvfs-{Guid.NewGuid():N}");
        _localRoot = Path.Combine(Path.GetTempPath(), $"dnc-scvfs-local-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_dataRoot);
        Directory.CreateDirectory(_localRoot);
        Environment.SetEnvironmentVariable("DOTNETCLOUD_SYNC_DATA_ROOT", _dataRoot);

        _createdProviders.Clear();
        _factoryMock = new Mock<IVirtualFileProviderFactory>();
        _factoryMock.SetupGet(f => f.SupportsVirtualFiles).Returns(true);
        _factoryMock.Setup(f => f.Create()).Returns(() =>
        {
            var provider = new FakeVirtualFileProvider();
            _createdProviders.Add(provider);
            return provider;
        });
    }

    [TestCleanup]
    public async Task Cleanup()
    {
        try
        {
            if (_manager is not null)
                await _manager.StopAllAsync();
        }
        catch
        {
            // best-effort
        }

        Environment.SetEnvironmentVariable("DOTNETCLOUD_SYNC_DATA_ROOT", _previousDataRoot);

        TryDeleteDirectory(_dataRoot);
        TryDeleteDirectory(_localRoot);
    }

    private SyncContextManager CreateManager(VirtualFileStorageMode mode)
        => CreateManager(new VirtualFileSettings { StorageMode = mode });

    private SyncContextManager CreateManager(VirtualFileSettings settings)
    {
        var httpFactory = new Mock<IHttpClientFactory>();
        httpFactory
            .Setup(f => f.CreateClient(It.IsAny<string>()))
            .Returns(() => new HttpClient(new StubHttpMessageHandler())
            {
                BaseAddress = new Uri("http://127.0.0.1:1/"),
            });

        _manager = new SyncContextManager(
            httpFactory.Object,
            NullLoggerFactory.Instance,
            NullLogger<SyncContextManager>.Instance,
            settings,
            _factoryMock.Object);

        return _manager;
    }

    private AddAccountRequest CreateRequest(string localFolder) => new()
    {
        ServerBaseUrl = "http://127.0.0.1:1",
        UserId = Guid.CreateVersion7(),
        LocalFolderPath = localFolder,
        DisplayName = "test @ localhost",
        AccessToken = "test-access-token",
        RefreshToken = "test-refresh-token",
        ExpiresAt = DateTimeOffset.UtcNow.AddHours(1),
    };

    private string NewLocalFolder(string name)
    {
        var path = Path.Combine(_localRoot, name);
        Directory.CreateDirectory(path);
        return path;
    }

    // ── Provider lifecycle ──────────────────────────────────────────────────

    [TestMethod]
    public async Task StartContext_VirtualMode_CreatesAndInitializesProviderBeforeEngineStart()
    {
        var manager = CreateManager(VirtualFileStorageMode.FilesOnDemand);
        var folder = NewLocalFolder("documents");

        var registration = await manager.AddContextAsync(CreateRequest(folder));

        Assert.AreEqual(1, _createdProviders.Count);
        var provider = _createdProviders[0];
        Assert.IsNotNull(provider.Context);
        Assert.AreEqual(folder, provider.Context!.LocalFolderPath);
        Assert.AreEqual(Path.Combine(registration.DataDirectory, "state.db"), provider.Context.StateDatabasePath);
        Assert.IsNotNull(provider.Context.TransferClient);
        CollectionAssert.Contains(provider.Events, "Initialize");

        var status = await manager.GetStatusAsync(registration.Id);
        Assert.IsNotNull(status);
        Assert.AreNotEqual(SyncState.Error, status!.State, "Context should be online after provider init.");
    }

    [TestMethod]
    public async Task StartContext_TwoVirtualFolders_CreatesDistinctProvidersWithOwnContexts()
    {
        var manager = CreateManager(VirtualFileStorageMode.FilesOnDemand);
        var documents = NewLocalFolder("documents");
        var music = NewLocalFolder("music");

        var first = await manager.AddContextAsync(CreateRequest(documents));
        await manager.AddFolderAsync(first.Id, music, serverFolderId: null, serverFolderDisplayPath: null);

        Assert.AreEqual(2, _createdProviders.Count);
        Assert.AreNotSame(_createdProviders[0], _createdProviders[1]);

        var contexts = _createdProviders.Select(p => p.Context!).ToList();
        Assert.AreNotEqual(contexts[0].Id, contexts[1].Id);
        Assert.AreEqual(documents, contexts[0].LocalFolderPath);
        Assert.AreEqual(music, contexts[1].LocalFolderPath);
        Assert.AreNotEqual(contexts[0].StateDatabasePath, contexts[1].StateDatabasePath);
        Assert.IsNotNull(contexts[0].TransferClient);
        Assert.IsNotNull(contexts[1].TransferClient);
        Assert.AreNotSame(contexts[0].TransferClient, contexts[1].TransferClient);
    }

    [TestMethod]
    public async Task StartContext_DownloadAll_DoesNotCreateProvider()
    {
        var manager = CreateManager(VirtualFileStorageMode.DownloadAll);
        var folder = NewLocalFolder("documents");

        await manager.AddContextAsync(CreateRequest(folder));

        Assert.AreEqual(0, _createdProviders.Count);
    }

    [TestMethod]
    public async Task StartContext_WhenProviderInitThrows_DisposesProviderAndRegistersOfflineContext()
    {
        var manager = CreateManager(VirtualFileStorageMode.FilesOnDemand);
        _factoryMock.Setup(f => f.Create()).Returns(() =>
        {
            var provider = new FakeVirtualFileProvider
            {
                InitializeException = new InvalidOperationException("FUSE not available"),
            };
            _createdProviders.Add(provider);
            return provider;
        });

        var registration = await manager.AddContextAsync(CreateRequest(NewLocalFolder("documents")));

        Assert.AreEqual(1, _createdProviders.Count);
        CollectionAssert.Contains(_createdProviders[0].Events, "Dispose");

        var status = await manager.GetStatusAsync(registration.Id);
        Assert.IsNotNull(status);
        Assert.AreEqual(SyncState.Error, status!.State);
        Assert.IsTrue((status.LastError ?? string.Empty).Contains("FUSE not available", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task RemoveContext_WhenVirtual_ShutsDownOnlyThatProvider()
    {
        var manager = CreateManager(VirtualFileStorageMode.FilesOnDemand);
        var first = await manager.AddContextAsync(CreateRequest(NewLocalFolder("documents")));
        await manager.AddFolderAsync(first.Id, NewLocalFolder("music"), null, null);

        var firstProvider = _createdProviders[0];
        var secondProvider = _createdProviders[1];

        await manager.RemoveContextAsync(first.Id);

        CollectionAssert.Contains(firstProvider.Events, "Shutdown");
        CollectionAssert.Contains(firstProvider.Events, "Dispose");
        CollectionAssert.DoesNotContain(secondProvider.Events, "Shutdown");
        CollectionAssert.DoesNotContain(secondProvider.Events, "Dispose");
    }

    [TestMethod]
    public async Task StopAll_WhenVirtual_ShutsDownAllProviders()
    {
        var manager = CreateManager(VirtualFileStorageMode.FilesOnDemand);
        var first = await manager.AddContextAsync(CreateRequest(NewLocalFolder("documents")));
        await manager.AddFolderAsync(first.Id, NewLocalFolder("music"), null, null);

        await manager.StopAllAsync();

        Assert.AreEqual(2, _createdProviders.Count);
        foreach (var provider in _createdProviders)
        {
            CollectionAssert.Contains(provider.Events, "Shutdown");
            CollectionAssert.Contains(provider.Events, "Dispose");
        }
    }

    [TestMethod]
    public async Task AddFolder_WhenVirtualMode_StartsWithOwnProvider()
    {
        var manager = CreateManager(VirtualFileStorageMode.FilesOnDemand);
        var first = await manager.AddContextAsync(CreateRequest(NewLocalFolder("documents")));
        Assert.AreEqual(1, _createdProviders.Count);

        var music = NewLocalFolder("music");
        var added = await manager.AddFolderAsync(first.Id, music, null, null);

        Assert.AreEqual(2, _createdProviders.Count);
        Assert.AreEqual(music, _createdProviders[1].Context!.LocalFolderPath);
        CollectionAssert.Contains(_createdProviders[1].Events, "Initialize");
        Assert.IsNotNull(added);
    }

    // ── Helpers ─────────────────────────────────────────────────────────────

    private static void TryDeleteDirectory(string path)
    {
        for (var attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                if (Directory.Exists(path))
                    Directory.Delete(path, recursive: true);
                return;
            }
            catch (IOException)
            {
                Thread.Sleep(100);
            }
            catch (UnauthorizedAccessException)
            {
                Thread.Sleep(100);
            }
        }
    }

    private sealed class StubHttpMessageHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
            {
                RequestMessage = request,
            });
        }
    }

    private sealed class FakeVirtualFileProvider : IVirtualFileProvider
    {
        public List<string> Events { get; } = [];
        public SyncContext? Context { get; private set; }
        public Exception? InitializeException { get; set; }

        public bool SupportsVirtualFiles => true;

        public Task InitializeAsync(SyncContext context, CancellationToken ct = default)
        {
            Context = context;
            Events.Add("Initialize");
            if (InitializeException is not null)
                throw InitializeException;
            return Task.CompletedTask;
        }

        public Task CreatePlaceholdersAsync(SyncTreeNodeResponse tree, CancellationToken ct = default)
            => Task.CompletedTask;

        public Task HydrateFileAsync(string localPath, Guid nodeId, CancellationToken ct = default)
            => Task.CompletedTask;

        public Task DehydrateFileAsync(string localPath, CancellationToken ct = default)
            => Task.CompletedTask;

        public Task PinFileAsync(string localPath, CancellationToken ct = default)
            => Task.CompletedTask;

        public Task UnpinFileAsync(string localPath, CancellationToken ct = default)
            => Task.CompletedTask;

        public Task<bool> IsHydratedAsync(string localPath, CancellationToken ct = default)
            => Task.FromResult(false);

        public Task ShutdownAsync(CancellationToken ct = default)
        {
            Events.Add("Shutdown");
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync()
        {
            Events.Add("Dispose");
            return ValueTask.CompletedTask;
        }
    }
}
