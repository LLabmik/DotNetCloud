using DotNetCloud.Client.Core.Api;
using DotNetCloud.Client.Core.Auth;
using DotNetCloud.Client.Core.Conflict;
using DotNetCloud.Client.Core.LocalState;
using DotNetCloud.Client.Core.Platform;
using DotNetCloud.Client.Core.SelectiveSync;
using DotNetCloud.Client.Core.Sync;
using DotNetCloud.Client.Core.Transfer;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Moq;
using System.Diagnostics;
using System.Net;

namespace DotNetCloud.Client.Core.Tests.Sync;

[TestClass]
public class SyncEngineTests
{
    private string _tempDir = null!;
    private SyncContext _context = null!;
    private Mock<IDotNetCloudApiClient> _apiMock = null!;
    private Mock<ILocalStateDb> _stateDbMock = null!;
    private Mock<ILockedFileReader> _lockedFileReaderMock = null!;
    private SyncEngine _engine = null!;

    [TestInitialize]
    public void Initialize()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
        Directory.CreateDirectory(_tempDir);

        _context = new SyncContext
        {
            Id = Guid.CreateVersion7(),
            ServerBaseUrl = "https://cloud.example.com",
            UserId = Guid.CreateVersion7(),
            LocalFolderPath = _tempDir,
            StateDatabasePath = Path.Combine(_tempDir, "state.db"),
            AccountKey = "test-account",
        };

        _apiMock = new Mock<IDotNetCloudApiClient>();
        _apiMock.SetupProperty(a => a.AccessToken);

        _stateDbMock = new Mock<ILocalStateDb>();
        _stateDbMock.Setup(db => db.InitializeAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        _stateDbMock.Setup(db => db.GetCheckpointAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((DateTime?)null);
        _stateDbMock.Setup(db => db.GetSyncCursorAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string?)null);
        _stateDbMock.Setup(db => db.UpdateSyncCursorAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        _stateDbMock.Setup(db => db.GetPendingOperationCountAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PendingOperationCount());
        _stateDbMock.Setup(db => db.GetPendingOperationsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
        _stateDbMock.Setup(db => db.GetAllFileRecordsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
        _stateDbMock.Setup(db => db.GetPendingUploadPathsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new HashSet<string>());
        _stateDbMock.Setup(db => db.GetActiveUploadSessionsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Array.Empty<ActiveUploadSessionRecord>());
        _stateDbMock.Setup(db => db.GetPendingDeleteNodeIdsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new HashSet<Guid>());
        _stateDbMock.Setup(db => db.UpdateCheckpointAsync(It.IsAny<string>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        _apiMock.Setup(a => a.GetChangesSinceAsync(It.IsAny<DateTime>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
        _apiMock.Setup(a => a.GetChangesSinceAsync(It.IsAny<string?>(), It.IsAny<int>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PagedSyncChangesResponse { Changes = [], NextCursor = null, HasMore = false });
        _apiMock.Setup(a => a.GetNodeAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new FileNodeResponse { Id = Guid.CreateVersion7(), Name = "file", NodeType = "File" });
        _apiMock.Setup(a => a.GetFolderTreeAsync(It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SyncTreeNodeResponse { NodeId = Guid.Empty, Name = "/", NodeType = "Folder" });

        var tokenStoreMock = new Mock<ITokenStore>();
        tokenStoreMock.Setup(ts => ts.LoadAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new TokenInfo { AccessToken = "test-token", ExpiresAt = DateTimeOffset.UtcNow.AddHours(1) });

        _lockedFileReaderMock = new Mock<ILockedFileReader>();
        _lockedFileReaderMock
            .Setup(r => r.TryReadLockedFileAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Stream?)null);

        _engine = new SyncEngine(
            _apiMock.Object,
            tokenStoreMock.Object,
            new Mock<IChunkedTransferClient>().Object,
            new Mock<IConflictResolver>().Object,
            _stateDbMock.Object,
            new SelectiveSyncConfig(),
            new DotNetCloud.Client.Core.SyncIgnore.SyncIgnoreParser(),
            _lockedFileReaderMock.Object,
            NullLogger<SyncEngine>.Instance);

        // Speed up Tier 2 retries so locked file tests don't take 6+ seconds.
        _engine.Tier2RetryDelay = TimeSpan.Zero;
        // Skip stability delay in tests that don't specifically test it.
        _engine.FileStabilityDelay = TimeSpan.Zero;
    }

    [TestCleanup]
    public void Cleanup()
    {
        _engine.DisposeAsync().AsTask().GetAwaiter().GetResult();
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }

    // ── StartAsync ──────────────────────────────────────────────────────────

    [TestMethod]
    public async Task StartAsync_InitializesStateDb()
    {
        await _engine.StartAsync(_context);
        await _engine.StopAsync();

        _stateDbMock.Verify(db => db.InitializeAsync(_context.StateDatabasePath, It.IsAny<CancellationToken>()), Times.Once);
    }

    [TestMethod]
    public async Task StartAsync_CallerTokenCancelledAfterStart_DoesNotCancelEngineLifetime()
    {
        // The tray's add-account flow passes a token that is cancelled after 30 s. Linking the
        // engine's lifetime CTS to it killed the SSE listener, the periodic scan and every later
        // sync pass about 30 seconds after a fresh first-run.
        using var callerCts = new CancellationTokenSource();

        await _engine.StartAsync(_context, callerCts.Token);
        callerCts.Cancel();

        Assert.IsFalse(
            _engine.IsLifetimeTokenCancelled,
            "Cancelling the start-up token must not cancel the engine's lifetime token.");

        await _engine.StopAsync();
        Assert.IsTrue(_engine.IsLifetimeTokenCancelled, "StopAsync must cancel the engine's lifetime token.");
    }

    // ── GetStatusAsync ──────────────────────────────────────────────────────

    [TestMethod]
    public async Task GetStatusAsync_InitialState_ReturnsIdle()
    {
        var status = await _engine.GetStatusAsync(_context);

        Assert.AreEqual(SyncState.Idle, status.State);
        Assert.AreEqual(0, status.PendingUploads);
        Assert.AreEqual(0, status.PendingDownloads);
    }

    // ── PauseAsync / ResumeAsync ────────────────────────────────────────────

    [TestMethod]
    public async Task PauseAsync_SetsPausedState()
    {
        await _engine.StartAsync(_context);
        await _engine.PauseAsync(_context);

        var status = await _engine.GetStatusAsync(_context);
        Assert.AreEqual(SyncState.Paused, status.State);
        await _engine.StopAsync();
    }

    [TestMethod]
    public async Task ResumeAsync_AfterPause_SetsIdleState()
    {
        await _engine.StartAsync(_context);
        await _engine.PauseAsync(_context);
        await _engine.ResumeAsync(_context);

        // Brief delay for async sync to settle
        await Task.Delay(50);

        var status = await _engine.GetStatusAsync(_context);
        Assert.IsTrue(status.State is SyncState.Idle or SyncState.Syncing);
        await _engine.StopAsync();
    }

    // ── SyncAsync ───────────────────────────────────────────────────────────

    [TestMethod]
    public async Task SyncAsync_NoChanges_UpdatesCheckpoint()
    {
        await _engine.StartAsync(_context);
        await _engine.SyncAsync(_context);
        await _engine.StopAsync();

        _stateDbMock.Verify(db => db.UpdateCheckpointAsync(
            _context.StateDatabasePath,
            It.IsAny<DateTime>(),
            It.IsAny<CancellationToken>()), Times.AtLeastOnce);
    }

    [TestMethod]
    public async Task SyncAsync_WhenPaused_DoesNotSync()
    {
        await _engine.StartAsync(_context);
        await _engine.PauseAsync(_context);
        await _engine.SyncAsync(_context);
        await _engine.StopAsync();

        _stateDbMock.Verify(db => db.UpdateCheckpointAsync(
            It.IsAny<string>(),
            It.IsAny<DateTime>(),
            It.IsAny<CancellationToken>()), Times.Never);
    }

    [TestMethod]
    public async Task SyncAsync_BurstWhileRunning_CoalescesIntoSingleTrailingPass()
    {
        var firstPassGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var checkpointCalls = 0;

        _stateDbMock
            .Setup(db => db.UpdateCheckpointAsync(It.IsAny<string>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .Returns(async () =>
            {
                var callIndex = Interlocked.Increment(ref checkpointCalls);
                if (callIndex == 1)
                    await firstPassGate.Task;
            });

        await _engine.StartAsync(_context);

        var firstPass = _engine.SyncAsync(_context);

        var spinUntilEntered = Stopwatch.StartNew();
        while (Volatile.Read(ref checkpointCalls) == 0 && spinUntilEntered.Elapsed < TimeSpan.FromSeconds(2))
            await Task.Delay(10);

        Assert.AreEqual(1, Volatile.Read(ref checkpointCalls), "First sync pass did not start in time.");

        var burstTasks = Enumerable.Range(0, 5)
            .Select(_ => _engine.SyncAsync(_context))
            .ToArray();

        firstPassGate.SetResult();

        await Task.WhenAll(burstTasks.Append(firstPass));

        var spinUntilTrailing = Stopwatch.StartNew();
        while (Volatile.Read(ref checkpointCalls) < 2 && spinUntilTrailing.Elapsed < TimeSpan.FromSeconds(2))
            await Task.Delay(10);

        Assert.AreEqual(2, Volatile.Read(ref checkpointCalls));

        await _engine.StopAsync();
    }

    [TestMethod]
    public async Task SyncAsync_SelfOriginatedRemoteChangeWithDifferentHashFormat_DoesNotQueueDownload()
    {
        var deviceId = Guid.CreateVersion7();
        var nodeId = Guid.CreateVersion7();
        var localPath = Path.Combine(_tempDir, "echo-self-originated.txt");
        File.WriteAllText(localPath, "self-originated content");

        var localModifiedAt = File.GetLastWriteTimeUtc(localPath);
        var localRecord = new LocalFileRecord
        {
            LocalPath = localPath,
            NodeId = nodeId,
            ContentHash = "raw-file-sha256",
            LastSyncedAt = localModifiedAt.AddSeconds(1),
            LocalModifiedAt = localModifiedAt,
        };

        _engine.DeviceId = deviceId;

        _stateDbMock
            .Setup(db => db.GetAllFileRecordsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([localRecord]);
        _stateDbMock
            .Setup(db => db.GetFileRecordByNodeIdAsync(It.IsAny<string>(), nodeId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(localRecord);
        _stateDbMock
            .Setup(db => db.GetFileRecordAsync(It.IsAny<string>(), localPath, It.IsAny<CancellationToken>()))
            .ReturnsAsync(localRecord);

        _apiMock
            .Setup(a => a.GetChangesSinceAsync(It.IsAny<string?>(), It.IsAny<int>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PagedSyncChangesResponse
            {
                Changes =
                [
                    new SyncChangeResponse
                    {
                        NodeId = nodeId,
                        Name = Path.GetFileName(localPath),
                        NodeType = "File",
                        ContentHash = "server-manifest-hash",
                        UpdatedAt = DateTime.UtcNow,
                        OriginatingDeviceId = deviceId,
                    },
                ],
                NextCursor = null,
                HasMore = false,
            });

        await _engine.StartAsync(_context);
        await _engine.SyncAsync(_context);
        await _engine.StopAsync();

        _stateDbMock.Verify(db => db.QueueOperationAsync(
            It.IsAny<string>(),
            It.Is<PendingDownload>(op => op.NodeId == nodeId),
            It.IsAny<CancellationToken>()), Times.Never);

        _stateDbMock.Verify(db => db.UpsertFileRecordAsync(
            It.IsAny<string>(),
            It.Is<LocalFileRecord>(r => r.NodeId == nodeId && r.ContentHash == "server-manifest-hash"),
            It.IsAny<CancellationToken>()), Times.AtLeastOnce);
    }

    [TestMethod]
    public async Task SyncAsync_RemoteFolderRename_MovesLocalFolderAndUpdatesChildRecordsByNodeId()
    {
        // Arrange: local folder "old" with one child file, tracked with real row Ids.
        var oldFolderPath = Path.Combine(_tempDir, "old");
        var newFolderPath = Path.Combine(_tempDir, "new");
        Directory.CreateDirectory(oldFolderPath);
        var oldChildPath = Path.Combine(oldFolderPath, "child.txt");
        var newChildPath = Path.Combine(newFolderPath, "child.txt");
        File.WriteAllText(oldChildPath, "child content");

        var folderNodeId = Guid.CreateVersion7();
        var childNodeId = Guid.CreateVersion7();

        var folderRecord = new LocalFileRecord
        {
            Id = 7,
            LocalPath = oldFolderPath,
            NodeId = folderNodeId,
            SyncStateTag = "Directory",
            LastSyncedAt = DateTime.UtcNow,
            LocalModifiedAt = Directory.GetLastWriteTimeUtc(oldFolderPath),
        };
        var childRecord = new LocalFileRecord
        {
            Id = 8,
            LocalPath = oldChildPath,
            NodeId = childNodeId,
            ContentHash = "child-hash",
            LastSyncedAt = DateTime.UtcNow,
            LocalModifiedAt = File.GetLastWriteTimeUtc(oldChildPath),
        };

        _apiMock
            .Setup(a => a.GetFolderTreeAsync(It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SyncTreeNodeResponse
            {
                NodeId = Guid.Empty,
                Name = "/",
                NodeType = "Folder",
                Children =
                [
                    new SyncTreeNodeResponse
                    {
                        NodeId = folderNodeId,
                        Name = "new",
                        NodeType = "Folder",
                        Children =
                        [
                            new SyncTreeNodeResponse
                            {
                                NodeId = childNodeId,
                                Name = "child.txt",
                                NodeType = "File",
                                Size = 13,
                                ContentHash = "child-hash",
                            },
                        ],
                    },
                ],
            });

        _apiMock
            .Setup(a => a.GetChangesSinceAsync(It.IsAny<string?>(), It.IsAny<int>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PagedSyncChangesResponse
            {
                Changes =
                [
                    new SyncChangeResponse
                    {
                        NodeId = folderNodeId,
                        ParentId = Guid.Empty,
                        Name = "new",
                        NodeType = "Folder",
                        UpdatedAt = DateTime.UtcNow,
                    },
                ],
                NextCursor = null,
                HasMore = false,
            });

        _stateDbMock
            .Setup(db => db.GetAllFileRecordsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([folderRecord, childRecord]);
        _stateDbMock
            .Setup(db => db.GetFileRecordByNodeIdAsync(It.IsAny<string>(), folderNodeId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(folderRecord);
        _stateDbMock
            .Setup(db => db.GetFileRecordByNodeIdAsync(It.IsAny<string>(), childNodeId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(childRecord);

        // Act
        await _engine.StartAsync(_context);
        await _engine.SyncAsync(_context);
        await _engine.StopAsync();

        // Assert: folder moved locally; both records updated by NodeId rather than
        // re-inserted with their existing primary key (which raises a UNIQUE violation).
        Assert.IsFalse(Directory.Exists(oldFolderPath));
        Assert.IsTrue(File.Exists(newChildPath));

        _stateDbMock.Verify(db => db.UpdateFileRecordPathAsync(
            _context.StateDatabasePath,
            childNodeId,
            newChildPath,
            "child-hash",
            It.IsAny<DateTime>(),
            It.IsAny<CancellationToken>()), Times.Once);

        _stateDbMock.Verify(db => db.UpdateFileRecordPathAsync(
            _context.StateDatabasePath,
            folderNodeId,
            newFolderPath,
            It.IsAny<string?>(),
            It.IsAny<DateTime>(),
            It.IsAny<CancellationToken>()), Times.Once);

        _stateDbMock.Verify(db => db.UpsertFileRecordsBatchAsync(
            It.IsAny<string>(),
            It.IsAny<IReadOnlyList<LocalFileRecord>>(),
            It.IsAny<CancellationToken>()), Times.Never);
    }

    [TestMethod]
    public async Task SyncAsync_StateDbSaveFails_ErrorIncludesInnerExceptionCause()
    {
        // EF Core reports every failed SaveChanges with the generic wrapper message; the
        // actual constraint violation lives in the inner exception and must reach the UI.
        var dbUpdate = new DbUpdateException(
            "An error occurred while saving the entity changes. See the inner exception for details.",
            new SqliteException("SQLite Error 19: 'UNIQUE constraint failed: FileRecords.LocalPath'.", 19));

        _stateDbMock
            .Setup(db => db.UpdateCheckpointAsync(It.IsAny<string>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(dbUpdate);

        await _engine.StartAsync(_context);
        await _engine.SyncAsync(_context);

        var status = await _engine.GetStatusAsync(_context);
        Assert.AreEqual(SyncState.Error, status.State);
        Assert.IsNotNull(status.LastError);
        StringAssert.Contains(status.LastError, "UNIQUE constraint failed: FileRecords.LocalPath");

        await _engine.StopAsync();
    }

    [TestMethod]
    public async Task SyncAsync_ReadOnlyStateDb_ReportsActionableNotWritableMessage()
    {
        // SQLite error 8 (attempt to write a readonly database) must be reported as an actionable
        // message naming the state database, not EF Core's generic wrapper text.
        var readOnlyDb = new DbUpdateException(
            "An error occurred while saving the entity changes. See the inner exception for details.",
            new SqliteException("SQLite Error 8: 'attempt to write a readonly database'.", 8));

        _stateDbMock
            .Setup(db => db.UpdateCheckpointAsync(It.IsAny<string>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(readOnlyDb);

        await _engine.StartAsync(_context);
        await _engine.SyncAsync(_context);

        var status = await _engine.GetStatusAsync(_context);
        Assert.AreEqual(SyncState.Error, status.State);
        Assert.IsNotNull(status.LastError);
        StringAssert.Contains(status.LastError, "not writable");
        StringAssert.Contains(status.LastError, _context.StateDatabasePath);

        await _engine.StopAsync();
    }

    [TestMethod]
    public async Task SyncAsync_DiskFullError_SetsErrorAndPausesFurtherSyncAttempts()
    {
        _stateDbMock
            .Setup(db => db.UpdateCheckpointAsync(It.IsAny<string>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new DiskFullIOException());

        await _engine.StartAsync(_context);
        await _engine.SyncAsync(_context);

        var statusAfterError = await _engine.GetStatusAsync(_context);
        Assert.AreEqual(SyncState.Error, statusAfterError.State);
        Assert.IsNotNull(statusAfterError.LastError);
        StringAssert.Contains(statusAfterError.LastError, "Disk full");

        _stateDbMock.Invocations.Clear();
        await _engine.SyncAsync(_context);

        _stateDbMock.Verify(db => db.UpdateCheckpointAsync(
            It.IsAny<string>(),
            It.IsAny<DateTime>(),
            It.IsAny<CancellationToken>()), Times.Never);

        await _engine.StopAsync();
    }

    // ── StatusChanged event ─────────────────────────────────────────────────

    [TestMethod]
    public async Task StatusChanged_FiredOnStateTransition()
    {
        SyncStatusChangedEventArgs? eventArgs = null;
        _engine.StatusChanged += (_, args) => eventArgs = args;

        await _engine.StartAsync(_context);

        Assert.IsNotNull(eventArgs);
        Assert.AreEqual(_context.Id, eventArgs.Context.Id);
        await _engine.StopAsync();
    }

    // ── Locked File Handling (Task 3.3) ────────────────────────────────────

    [TestMethod]
    public async Task SyncAsync_FileOpenedWithReadWriteShare_UploadsSuccessfully()
    {
        // Arrange: create a temp file and hold it open with FileShare.ReadWrite | FileShare.Delete
        // (simulates an app like Word that allows concurrent readers while the file is open).
        var filePath = Path.Combine(_tempDir, "shared-file.txt");
        File.WriteAllText(filePath, "hello world");

        var transferMock = new Mock<IChunkedTransferClient>();
        var expectedNodeId = Guid.CreateVersion7();
        transferMock
            .Setup(t => t.UploadAsync(
                It.IsAny<Guid?>(), filePath, It.IsAny<Stream>(), It.IsAny<IProgress<TransferProgress>?>(),
                It.IsAny<CancellationToken>(), It.IsAny<string?>(), It.IsAny<int?>(), It.IsAny<string?>()))
            .ReturnsAsync(new UploadResult(expectedNodeId, null));

        _stateDbMock.Setup(db => db.RemoveOperationAsync(
                It.IsAny<string>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        _stateDbMock.Setup(db => db.UpsertFileRecordAsync(
                It.IsAny<string>(), It.IsAny<LocalFileRecord>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var pendingOp = new PendingUpload { Id = 1, LocalPath = filePath, RetryCount = 0 };
        _stateDbMock
            .Setup(db => db.GetPendingOperationsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([pendingOp]);

        // Hold the file open with ReadWrite share (like Word or Excel would).
        using var holderStream = new FileStream(filePath, FileMode.Open, FileAccess.ReadWrite,
            FileShare.ReadWrite | FileShare.Delete);

        var engine = new SyncEngine(
            _apiMock.Object,
            new Mock<ITokenStore>().Object,
            transferMock.Object,
            new Mock<IConflictResolver>().Object,
            _stateDbMock.Object,
            new SelectiveSyncConfig(),
            new DotNetCloud.Client.Core.SyncIgnore.SyncIgnoreParser(),
            _lockedFileReaderMock.Object,
            NullLogger<SyncEngine>.Instance);
        engine.Tier2RetryDelay = TimeSpan.Zero;
        engine.FileStabilityDelay = TimeSpan.Zero;

        // Set up token mock used by RefreshAccessTokenAsync
        // (engine uses _api.AccessToken assignment, not token store, in this test)

        // Act
        await engine.StartAsync(_context);
        await engine.SyncAsync(_context);
        await engine.StopAsync();

        // Assert: upload was called (Tier 1 FileShare.ReadWrite succeeded)
        transferMock.Verify(
            t => t.UploadAsync(It.IsAny<Guid?>(), filePath, It.IsAny<Stream>(),
                It.IsAny<IProgress<TransferProgress>?>(), It.IsAny<CancellationToken>(), It.IsAny<string?>(), It.IsAny<int?>(), It.IsAny<string?>()),
            Times.Once);
    }

    [TestMethod]
    public async Task SyncAsync_LockedFileVssSucceeds_UploadsFromVssStream()
    {
        // Arrange: lock the file with FileShare.None so Tiers 1 and 2 fail,
        // then mock ILockedFileReader to return a stream (simulating VSS success).
        var filePath = Path.Combine(_tempDir, "vss-file.txt");
        var fileContent = "vss test content"u8.ToArray();
        File.WriteAllBytes(filePath, fileContent);

        var transferMock = new Mock<IChunkedTransferClient>();
        var expectedNodeId = Guid.CreateVersion7();
        transferMock
            .Setup(t => t.UploadAsync(
                It.IsAny<Guid?>(), filePath, It.IsAny<Stream>(), It.IsAny<IProgress<TransferProgress>?>(),
                It.IsAny<CancellationToken>(), It.IsAny<string?>(), It.IsAny<int?>(), It.IsAny<string?>()))
            .ReturnsAsync(new UploadResult(expectedNodeId, null));

        _stateDbMock.Setup(db => db.RemoveOperationAsync(
                It.IsAny<string>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        _stateDbMock.Setup(db => db.UpsertFileRecordAsync(
                It.IsAny<string>(), It.IsAny<LocalFileRecord>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var pendingOp = new PendingUpload { Id = 1, LocalPath = filePath, RetryCount = 0 };
        _stateDbMock
            .Setup(db => db.GetPendingOperationsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([pendingOp]);

        // VSS mock provides a stream with the file's bytes.
        _lockedFileReaderMock
            .Setup(r => r.TryReadLockedFileAsync(filePath, It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new MemoryStream(fileContent));

        var engine = new SyncEngine(
            _apiMock.Object,
            new Mock<ITokenStore>().Object,
            transferMock.Object,
            new Mock<IConflictResolver>().Object,
            _stateDbMock.Object,
            new SelectiveSyncConfig(),
            new DotNetCloud.Client.Core.SyncIgnore.SyncIgnoreParser(),
            _lockedFileReaderMock.Object,
            NullLogger<SyncEngine>.Instance);
        engine.Tier2RetryDelay = TimeSpan.Zero;
        engine.FileStabilityDelay = TimeSpan.Zero;

        // Lock the file so Tiers 1 and 2 fail.
        using var lockStream = new FileStream(filePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        // Act
        await engine.StartAsync(_context);
        await engine.SyncAsync(_context);
        await engine.StopAsync();

        // Assert: upload called with the VSS stream (Tier 3 succeeded).
        transferMock.Verify(
            t => t.UploadAsync(It.IsAny<Guid?>(), filePath, It.IsAny<Stream>(),
                It.IsAny<IProgress<TransferProgress>?>(), It.IsAny<CancellationToken>(), It.IsAny<string?>(), It.IsAny<int?>(), It.IsAny<string?>()),
            Times.Once);
    }

    [TestMethod]
    public async Task SyncAsync_LockedFileAllTiersFail_DefersWithoutIncrementingRetryCount()
    {
        // Arrange: lock the file and have VSS also fail → expect Tier 4 (deferred).
        var filePath = Path.Combine(_tempDir, "deferred-file.txt");
        File.WriteAllText(filePath, "deferred content");

        _stateDbMock
            .Setup(db => db.UpdateOperationRetryAsync(
                It.IsAny<string>(), It.IsAny<int>(), It.IsAny<int>(),
                It.IsAny<DateTime?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        _stateDbMock
            .Setup(db => db.GetFileRecordAsync(It.IsAny<string>(), filePath, It.IsAny<CancellationToken>()))
            .ReturnsAsync((LocalFileRecord?)null);

        const int originalRetryCount = 2;
        var pendingOp = new PendingUpload { Id = 42, LocalPath = filePath, RetryCount = originalRetryCount };
        _stateDbMock
            .Setup(db => db.GetPendingOperationsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([pendingOp]);

        // VSS also returns null → all tiers fail.
        _lockedFileReaderMock
            .Setup(r => r.TryReadLockedFileAsync(filePath, It.IsAny<CancellationToken>()))
            .ReturnsAsync((Stream?)null);

        var engine = new SyncEngine(
            _apiMock.Object,
            new Mock<ITokenStore>().Object,
            new Mock<IChunkedTransferClient>().Object,
            new Mock<IConflictResolver>().Object,
            _stateDbMock.Object,
            new SelectiveSyncConfig(),
            new DotNetCloud.Client.Core.SyncIgnore.SyncIgnoreParser(),
            _lockedFileReaderMock.Object,
            NullLogger<SyncEngine>.Instance);
        engine.Tier2RetryDelay = TimeSpan.Zero;
        engine.FileStabilityDelay = TimeSpan.Zero;

        // Lock file with FileShare.None so Tiers 1 and 2 both fail.
        using var lockStream = new FileStream(filePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        // Act
        await engine.StartAsync(_context);
        await engine.SyncAsync(_context);
        await engine.StopAsync();

        // Assert: UpdateOperationRetryAsync called with the SAME RetryCount (not incremented).
        _stateDbMock.Verify(db => db.UpdateOperationRetryAsync(
            It.IsAny<string>(),
            42,
            originalRetryCount,    // RetryCount unchanged
            It.IsAny<DateTime?>(),
            It.IsAny<string?>(),
            It.IsAny<CancellationToken>()), Times.Once);

        // Assert: NOT moved to permanent failure queue.
        _stateDbMock.Verify(db => db.MoveToFailedAsync(
            It.IsAny<string>(), It.IsAny<PendingOperationRecord>(),
            It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [TestMethod]
    public async Task SyncAsync_AfterSyncPass_ReleasesLockedFileReaderSnapshot()
    {
        // Arrange: after each sync pass, SyncEngine must call ReleaseSnapshot
        // so that VSS shadow copies (held during the pass) are freed.
        await _engine.StartAsync(_context);

        // Act: run a sync pass with no pending operations.
        await _engine.SyncAsync(_context);

        await _engine.StopAsync();

        // Assert: ReleaseSnapshot was called at least once (from SyncAsync finally block).
        _lockedFileReaderMock.Verify(r => r.ReleaseSnapshot(), Times.AtLeastOnce);
    }

    // ── File stability (still-growing detection) ──────────────────────────

    [TestMethod]
    public async Task SyncAsync_FileGrowingDuringStabilityCheck_DefersUploadWithoutIncrementingRetry()
    {
        // Arrange: a file that will grow during the stability delay window.
        var filePath = Path.Combine(_tempDir, "growing-file.bin");
        File.WriteAllBytes(filePath, new byte[1024]);

        _stateDbMock
            .Setup(db => db.UpdateOperationRetryAsync(
                It.IsAny<string>(), It.IsAny<int>(), It.IsAny<int>(),
                It.IsAny<DateTime?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        const int originalRetryCount = 0;
        var pendingOp = new PendingUpload { Id = 100, LocalPath = filePath, RetryCount = originalRetryCount };
        _stateDbMock
            .Setup(db => db.GetPendingOperationsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([pendingOp]);

        var engine = new SyncEngine(
            _apiMock.Object,
            new Mock<ITokenStore>().Object,
            new Mock<IChunkedTransferClient>().Object,
            new Mock<IConflictResolver>().Object,
            _stateDbMock.Object,
            new SelectiveSyncConfig(),
            new DotNetCloud.Client.Core.SyncIgnore.SyncIgnoreParser(),
            _lockedFileReaderMock.Object,
            NullLogger<SyncEngine>.Instance);
        engine.Tier2RetryDelay = TimeSpan.Zero;
        // Use a short stability delay so the test runs fast.
        engine.FileStabilityDelay = TimeSpan.FromMilliseconds(200);

        // Simulate growth: append data after the stability check reads the initial size.
        _ = Task.Run(async () =>
        {
            await Task.Delay(100); // midway through the 200ms stability window
            await using var fs = new FileStream(filePath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
            fs.Write(new byte[2048]);
        });

        // Act
        await engine.StartAsync(_context);
        await engine.SyncAsync(_context);
        await engine.StopAsync();

        // Assert: deferred via UpdateOperationRetryAsync with unchanged RetryCount.
        _stateDbMock.Verify(db => db.UpdateOperationRetryAsync(
            It.IsAny<string>(),
            100,
            originalRetryCount,
            It.IsAny<DateTime?>(),
            It.IsAny<string?>(),
            It.IsAny<CancellationToken>()), Times.Once);

        // Assert: NOT removed (not counted as completed).
        _stateDbMock.Verify(db => db.RemoveOperationAsync(
            It.IsAny<string>(), 100, It.IsAny<CancellationToken>()), Times.Never);
    }

    [TestMethod]
    public async Task SyncAsync_FileStableBeforeUpload_ProceedsNormally()
    {
        // Arrange: a file that does NOT grow — upload should proceed.
        var filePath = Path.Combine(_tempDir, "stable-file.txt");
        File.WriteAllText(filePath, "stable content");

        var transferMock = new Mock<IChunkedTransferClient>();
        var expectedNodeId = Guid.CreateVersion7();
        transferMock
            .Setup(t => t.UploadAsync(
                It.IsAny<Guid?>(), filePath, It.IsAny<Stream>(),
                It.IsAny<IProgress<TransferProgress>>(), It.IsAny<CancellationToken>(),
                It.IsAny<string?>(), It.IsAny<int?>()))
            .ReturnsAsync(new UploadResult(expectedNodeId, null));

        var pendingOp = new PendingUpload { Id = 101, LocalPath = filePath, RetryCount = 0 };
        _stateDbMock
            .Setup(db => db.GetPendingOperationsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([pendingOp]);

        var engine = new SyncEngine(
            _apiMock.Object,
            new Mock<ITokenStore>().Object,
            transferMock.Object,
            new Mock<IConflictResolver>().Object,
            _stateDbMock.Object,
            new SelectiveSyncConfig(),
            new DotNetCloud.Client.Core.SyncIgnore.SyncIgnoreParser(),
            _lockedFileReaderMock.Object,
            NullLogger<SyncEngine>.Instance);
        engine.Tier2RetryDelay = TimeSpan.Zero;
        engine.FileStabilityDelay = TimeSpan.FromMilliseconds(50);

        // Act
        await engine.StartAsync(_context);
        await engine.SyncAsync(_context);
        await engine.StopAsync();

        // Assert: upload proceeded (UploadAsync was called).
        transferMock.Verify(t => t.UploadAsync(
            It.IsAny<Guid?>(), filePath, It.IsAny<Stream>(),
            It.IsAny<IProgress<TransferProgress>>(), It.IsAny<CancellationToken>(),
            It.IsAny<string?>(), It.IsAny<int?>()), Times.Once);

        // Assert: operation completed (removed from queue).
        _stateDbMock.Verify(db => db.RemoveOperationAsync(
            It.IsAny<string>(), 101, It.IsAny<CancellationToken>()), Times.Once);
    }

    [TestMethod]
    public async Task SyncAsync_UploadPendingOperation_FiresFileTransferProgressAndCompleteEvents()
    {
        // Arrange: a pending upload; the UploadAsync mock invokes the progress reporter.
        var filePath = Path.Combine(_tempDir, "progress-file.txt");
        File.WriteAllText(filePath, "progress test content");

        var transferMock = new Mock<IChunkedTransferClient>();
        var expectedNodeId = Guid.CreateVersion7();
        transferMock
            .Setup(t => t.UploadAsync(
                It.IsAny<Guid?>(), filePath, It.IsAny<Stream>(),
                It.IsNotNull<IProgress<TransferProgress>>(),
                It.IsAny<CancellationToken>(), It.IsAny<string?>(), It.IsAny<int?>(), It.IsAny<string?>(), It.IsAny<Guid?>()))
            .Callback<Guid?, string, Stream, IProgress<TransferProgress>?, CancellationToken, string?, int?, string?, Guid?>(
                (_, _, _, progress, _, _, _, _, _) =>
                {
                    // Simulate one progress callback before completing.
                    progress?.Report(new TransferProgress
                    {
                        BytesTransferred = 512,
                        TotalBytes = 1024,
                        ChunksTransferred = 1,
                        TotalChunks = 2,
                    });
                })
            .ReturnsAsync(new UploadResult(expectedNodeId, null));

        _stateDbMock.Setup(db => db.RemoveOperationAsync(
                It.IsAny<string>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        _stateDbMock.Setup(db => db.UpsertFileRecordAsync(
                It.IsAny<string>(), It.IsAny<LocalFileRecord>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        _stateDbMock
            .Setup(db => db.GetPendingOperationsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([new PendingUpload { Id = 1, LocalPath = filePath, RetryCount = 0 }]);

        var engine = new SyncEngine(
            _apiMock.Object,
            new Mock<ITokenStore>().Object,
            transferMock.Object,
            new Mock<IConflictResolver>().Object,
            _stateDbMock.Object,
            new SelectiveSyncConfig(),
            new DotNetCloud.Client.Core.SyncIgnore.SyncIgnoreParser(),
            _lockedFileReaderMock.Object,
            NullLogger<SyncEngine>.Instance);
        engine.Tier2RetryDelay = TimeSpan.Zero;
        engine.FileStabilityDelay = TimeSpan.Zero;

        var progressEvents = new List<FileTransferProgressEventArgs>();
        var completeEvents = new List<FileTransferCompleteEventArgs>();
        engine.FileTransferProgress += (_, e) => progressEvents.Add(e);
        engine.FileTransferComplete += (_, e) => completeEvents.Add(e);

        // Act
        await engine.StartAsync(_context);
        await engine.SyncAsync(_context);
        await engine.StopAsync();

        // Assert: at least one FileTransferProgress event with direction=upload.
        Assert.IsTrue(progressEvents.Count >= 1, "Expected at least one FileTransferProgress event.");
        Assert.AreEqual("upload", progressEvents[0].Direction);
        Assert.AreEqual(Path.GetFileName(filePath), progressEvents[0].FileName);
        Assert.AreEqual(512L, progressEvents[0].Progress.BytesTransferred);

        // Assert: exactly one FileTransferComplete event with direction=upload.
        Assert.AreEqual(1, completeEvents.Count, "Expected one FileTransferComplete event.");
        Assert.AreEqual("upload", completeEvents[0].Direction);
        Assert.AreEqual(Path.GetFileName(filePath), completeEvents[0].FileName);
    }

    [TestMethod]
    public async Task SyncAsync_UploadNullProgress_DoesNotThrow()
    {
        // Verify that if no subscribers are attached, progress callbacks don't error.
        var filePath = Path.Combine(_tempDir, "null-progress-file.txt");
        File.WriteAllText(filePath, "null progress content");

        var transferMock = new Mock<IChunkedTransferClient>();
        transferMock
            .Setup(t => t.UploadAsync(
                It.IsAny<Guid?>(), filePath, It.IsAny<Stream>(), It.IsAny<IProgress<TransferProgress>?>(),
                It.IsAny<CancellationToken>(), It.IsAny<string?>(), It.IsAny<int?>(), It.IsAny<string?>()))
            .ReturnsAsync(new UploadResult(Guid.CreateVersion7(), null));

        _stateDbMock.Setup(db => db.RemoveOperationAsync(
                It.IsAny<string>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        _stateDbMock.Setup(db => db.UpsertFileRecordAsync(
                It.IsAny<string>(), It.IsAny<LocalFileRecord>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        _stateDbMock
            .Setup(db => db.GetPendingOperationsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([new PendingUpload { Id = 1, LocalPath = filePath, RetryCount = 0 }]);

        var engine = new SyncEngine(
            _apiMock.Object,
            new Mock<ITokenStore>().Object,
            transferMock.Object,
            new Mock<IConflictResolver>().Object,
            _stateDbMock.Object,
            new SelectiveSyncConfig(),
            new DotNetCloud.Client.Core.SyncIgnore.SyncIgnoreParser(),
            _lockedFileReaderMock.Object,
            NullLogger<SyncEngine>.Instance);
        engine.Tier2RetryDelay = TimeSpan.Zero;
        engine.FileStabilityDelay = TimeSpan.Zero;

        // No event subscribers — should not throw.
        await engine.StartAsync(_context);
        await engine.SyncAsync(_context);
        await engine.StopAsync();

        transferMock.Verify(
            t => t.UploadAsync(It.IsAny<Guid?>(), filePath, It.IsAny<Stream>(),
                It.IsAny<IProgress<TransferProgress>?>(), It.IsAny<CancellationToken>(), It.IsAny<string?>(), It.IsAny<int?>(), It.IsAny<string?>()),
            Times.Once);
    }

    // ── Cursor-based pagination (Tasks 2.4 + 2.5) ──────────────────────────

    [TestMethod]
    public async Task SyncAsync_PaginatedChanges_FetchesAllPagesAndPersistsCursor()
    {
        // Arrange: server returns two pages — page 1 (hasMore=true, cursor="page2"),
        // page 2 (hasMore=false, no cursor).
        var nodeId = Guid.CreateVersion7();
        var page1 = new PagedSyncChangesResponse
        {
            Changes = [new SyncChangeResponse { NodeId = nodeId, Name = "file.txt", NodeType = "File", UpdatedAt = DateTime.UtcNow }],
            NextCursor = "page2cursor",
            HasMore = true,
        };
        var page2 = new PagedSyncChangesResponse
        {
            Changes = [new SyncChangeResponse { NodeId = Guid.CreateVersion7(), Name = "file2.txt", NodeType = "File", UpdatedAt = DateTime.UtcNow }],
            NextCursor = "finalcursor",
            HasMore = false,
        };

        var callCount = 0;
        _apiMock.Setup(a => a.GetChangesSinceAsync(It.IsAny<string?>(), It.IsAny<int>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => callCount++ == 0 ? page1 : page2);

        string? savedCursor = null;
        _stateDbMock.Setup(db => db.UpdateSyncCursorAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Callback<string, string, CancellationToken>((_, c, __) => savedCursor = c)
            .Returns(Task.CompletedTask);

        await _engine.StartAsync(_context);
        await _engine.SyncAsync(_context);
        await _engine.StopAsync();

        // Both pages were fetched
        Assert.AreEqual(2, callCount, "Expected exactly 2 pages fetched.");
        // Cursor was persisted at least once (after page 1 and page 2)
        _stateDbMock.Verify(db => db.UpdateSyncCursorAsync(
            _context.StateDatabasePath, It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.AtLeast(1));
        // Final saved cursor is from page 2
        Assert.AreEqual("finalcursor", savedCursor);
    }

    [TestMethod]
    public async Task SyncAsync_CursorFromPreviousSync_SentToServer()
    {
        // Arrange: stored cursor "storedCursor" should be passed to GetChangesSinceAsync on next sync.
        _stateDbMock.Setup(db => db.GetSyncCursorAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync("storedCursor");

        string? receivedCursor = null;
        _apiMock.Setup(a => a.GetChangesSinceAsync(It.IsAny<string?>(), It.IsAny<int>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .Callback<string?, int, Guid?, CancellationToken>((c, _, __, ___) => receivedCursor = c)
            .ReturnsAsync(new PagedSyncChangesResponse { Changes = [], NextCursor = null, HasMore = false });

        await _engine.StartAsync(_context);
        await _engine.SyncAsync(_context);
        await _engine.StopAsync();

        Assert.AreEqual("storedCursor", receivedCursor, "Expected stored cursor passed to GetChangesSinceAsync.");
    }

    [TestMethod]
    public async Task SyncAsync_ReconcileWithTrackedRecord_FileMissing_SkipsRedownload()
    {
        // Arrange: server tree contains a file that is missing locally. The state DB has a
        // record for the same node pointing at a non-existent path.
        // With the reconciliation fix, the engine should NOT remove the record and
        // NOT queue a download — it defers to ScanLocalDirectoryAsync to queue a PendingDelete.
        var nodeId = Guid.CreateVersion7();
        var missingPath = Path.Combine(_tempDir, "missing", "remote.txt");

        _apiMock.Setup(a => a.GetFolderTreeAsync(It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SyncTreeNodeResponse
            {
                NodeId = Guid.Empty,
                Name = "/",
                NodeType = "Folder",
                Children =
                [
                    new SyncTreeNodeResponse
                    {
                        NodeId = nodeId,
                        Name = "remote.txt",
                        NodeType = "File",
                    },
                ],
            });

        var trackedRecord = new LocalFileRecord
        {
            LocalPath = missingPath,
            NodeId = nodeId,
            LastSyncedAt = DateTime.UtcNow.AddMinutes(-5),
            LocalModifiedAt = DateTime.UtcNow.AddMinutes(-10),
        };

        _stateDbMock.Setup(db => db.GetFileRecordByNodeIdAsync(_context.StateDatabasePath, nodeId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(trackedRecord);

        // Provide the tracked record via GetAllFileRecordsAsync so ScanLocalDirectoryAsync can detect the deletion.
        _stateDbMock.Setup(db => db.GetAllFileRecordsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([trackedRecord]);

        _stateDbMock.Setup(db => db.QueueOperationAsync(
                _context.StateDatabasePath,
                It.IsAny<PendingOperationRecord>(),
                It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        await _engine.StartAsync(_context);

        // Act
        await _engine.SyncAsync(_context);
        await _engine.StopAsync();

        // Assert: file record was NOT removed by reconciliation.
        _stateDbMock.Verify(db => db.RemoveFileRecordAsync(
            _context.StateDatabasePath,
            missingPath,
            It.IsAny<CancellationToken>()), Times.Never);

        // Assert: NO PendingDownload queued (reconciliation skipped re-download).
        _stateDbMock.Verify(db => db.QueueOperationAsync(
            _context.StateDatabasePath,
            It.Is<PendingDownload>(d => d.NodeId == nodeId),
            It.IsAny<CancellationToken>()), Times.Never);

        // Assert: PendingDelete WAS queued by ScanLocalDirectoryAsync.
        _stateDbMock.Verify(db => db.QueueOperationAsync(
            _context.StateDatabasePath,
            It.Is<PendingDelete>(d => d.NodeId == nodeId),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [TestMethod]
    public async Task SyncAsync_RemoteChangeMissingNodeMap_UsesParentPathForDownload()
    {
        var parentId = Guid.CreateVersion7();
        var childId = Guid.CreateVersion7();
        var expectedPath = Path.Combine(_tempDir, "Docs", "notes.txt");

        // Tree snapshot contains only the parent folder. The changed file is absent from the map,
        // but provides ParentId in the change feed.
        _apiMock.Setup(a => a.GetFolderTreeAsync(It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SyncTreeNodeResponse
            {
                NodeId = Guid.Empty,
                Name = "/",
                NodeType = "Folder",
                Children =
                [
                    new SyncTreeNodeResponse
                    {
                        NodeId = parentId,
                        Name = "Docs",
                        NodeType = "Folder",
                    },
                ],
            });

        _apiMock.SetupSequence(a => a.GetChangesSinceAsync(It.IsAny<string?>(), It.IsAny<int>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PagedSyncChangesResponse
            {
                Changes =
                [
                    new SyncChangeResponse
                    {
                        NodeId = childId,
                        ParentId = parentId,
                        Name = "notes.txt",
                        NodeType = "File",
                        UpdatedAt = DateTime.UtcNow,
                    },
                ],
                HasMore = false,
                NextCursor = null,
            });

        _stateDbMock.Setup(db => db.GetFileRecordByNodeIdAsync(_context.StateDatabasePath, childId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((LocalFileRecord?)null);
        _stateDbMock.Setup(db => db.GetFileRecordAsync(_context.StateDatabasePath, expectedPath, It.IsAny<CancellationToken>()))
            .ReturnsAsync((LocalFileRecord?)null);
        _stateDbMock.Setup(db => db.GetPendingOperationsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);

        PendingDownload? queuedDownload = null;
        _stateDbMock.Setup(db => db.QueueOperationAsync(
                _context.StateDatabasePath,
                It.IsAny<PendingOperationRecord>(),
                It.IsAny<CancellationToken>()))
            .Callback<string, PendingOperationRecord, CancellationToken>((_, op, _) =>
            {
                if (op is PendingDownload pd && pd.NodeId == childId)
                    queuedDownload = pd;
            })
            .Returns(Task.CompletedTask);

        await _engine.StartAsync(_context);
        await _engine.SyncAsync(_context);
        await _engine.StopAsync();

        Assert.IsNotNull(queuedDownload, "Expected the changed file to be queued for download.");
        Assert.AreEqual(expectedPath, queuedDownload!.LocalPath);
    }

    // ── Idempotent uploads (Issue #40) ──────────────────────────────────────

    [TestMethod]
    public async Task SyncAsync_ExistingFileServerHashMatches_SkipsUploadAndMarksSynced()
    {
        // Arrange: create a real file whose hash matches what the server reports.
        var filePath = Path.Combine(_tempDir, "idempotent.txt");
        var content = "already-synced content"u8.ToArray();
        await File.WriteAllBytesAsync(filePath, content);
        var hash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(content));
        var fileMtime = new FileInfo(filePath).LastWriteTimeUtc;

        var existingNodeId = Guid.CreateVersion7();
        _apiMock.Setup(a => a.GetNodeAsync(existingNodeId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new FileNodeResponse { Id = existingNodeId, Name = "idempotent.txt", NodeType = "File", ContentHash = hash });

        // The idempotency check now compares the locally-stored content hash against the server hash,
        // but only if the file's mtime hasn't changed since the hash was recorded.
        _stateDbMock.Setup(db => db.GetFileRecordAsync(It.IsAny<string>(), filePath, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new LocalFileRecord
            {
                LocalPath = filePath,
                NodeId = existingNodeId,
                ContentHash = hash,
                LocalModifiedAt = fileMtime,
                LastSyncedAt = DateTime.UtcNow.AddMinutes(-5),
            });

        var transferMock = new Mock<IChunkedTransferClient>();
        _stateDbMock.Setup(db => db.RemoveOperationAsync(It.IsAny<string>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        _stateDbMock.Setup(db => db.UpsertFileRecordAsync(It.IsAny<string>(), It.IsAny<LocalFileRecord>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        _stateDbMock.Setup(db => db.GetPendingOperationsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([new PendingUpload { Id = 1, LocalPath = filePath, NodeId = existingNodeId, RetryCount = 0 }]);

        await using var engine = BuildEngine(transferMock.Object);

        // Act
        await engine.StartAsync(_context);
        await engine.SyncAsync(_context);
        await engine.StopAsync();

        // Assert: upload was NOT performed.
        transferMock.Verify(
            t => t.UploadAsync(It.IsAny<Guid?>(), It.IsAny<string>(), It.IsAny<Stream>(),
                It.IsAny<IProgress<TransferProgress>?>(), It.IsAny<CancellationToken>(), It.IsAny<string?>(), It.IsAny<int?>(), It.IsAny<string?>()),
            Times.Never);

        // Assert: local record was upserted (marked synced).
        _stateDbMock.Verify(db => db.UpsertFileRecordAsync(
            _context.StateDatabasePath,
            It.Is<LocalFileRecord>(r => r.LocalPath == filePath && r.NodeId == existingNodeId),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [TestMethod]
    public async Task SyncAsync_ExistingFileServerHashMismatch_ProceedsWithUpload()
    {
        // Arrange: server has a different hash → normal upload should proceed.
        var filePath = Path.Combine(_tempDir, "changed.txt");
        await File.WriteAllTextAsync(filePath, "new content");

        var existingNodeId = Guid.CreateVersion7();
        _apiMock.Setup(a => a.GetNodeAsync(existingNodeId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new FileNodeResponse { Id = existingNodeId, Name = "changed.txt", NodeType = "File", ContentHash = "oldhashhex" });

        var uploadedNodeId = Guid.CreateVersion7();
        var transferMock = new Mock<IChunkedTransferClient>();
        transferMock.Setup(t => t.UploadAsync(
                It.IsAny<Guid?>(), filePath, It.IsAny<Stream>(), It.IsAny<IProgress<TransferProgress>?>(),
                It.IsAny<CancellationToken>(), It.IsAny<string?>(), It.IsAny<int?>(), It.IsAny<string?>()))
            .ReturnsAsync(new UploadResult(uploadedNodeId, null));

        _stateDbMock.Setup(db => db.RemoveOperationAsync(It.IsAny<string>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        _stateDbMock.Setup(db => db.UpsertFileRecordAsync(It.IsAny<string>(), It.IsAny<LocalFileRecord>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        _stateDbMock.Setup(db => db.GetPendingOperationsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([new PendingUpload { Id = 1, LocalPath = filePath, NodeId = existingNodeId, RetryCount = 0 }]);

        await using var engine = BuildEngine(transferMock.Object);

        // Act
        await engine.StartAsync(_context);
        await engine.SyncAsync(_context);
        await engine.StopAsync();

        // Assert: upload WAS called.
        transferMock.Verify(
            t => t.UploadAsync(existingNodeId, filePath, It.IsAny<Stream>(),
                It.IsAny<IProgress<TransferProgress>?>(), It.IsAny<CancellationToken>(), It.IsAny<string?>(), It.IsAny<int?>(), It.IsAny<string?>()),
            Times.Once);
    }

    [TestMethod]
    public async Task SyncAsync_NewFileNoNodeId_SkipsIdempotencyCheckAndUploads()
    {
        // Arrange: no NodeId on the operation → GetNodeAsync must never be called.
        var filePath = Path.Combine(_tempDir, "newfile.txt");
        await File.WriteAllTextAsync(filePath, "brand new");

        var transferMock = new Mock<IChunkedTransferClient>();
        transferMock.Setup(t => t.UploadAsync(
                null, filePath, It.IsAny<Stream>(), It.IsAny<IProgress<TransferProgress>?>(),
                It.IsAny<CancellationToken>(), It.IsAny<string?>(), It.IsAny<int?>(), It.IsAny<string?>()))
            .ReturnsAsync(new UploadResult(Guid.CreateVersion7(), null));

        _stateDbMock.Setup(db => db.RemoveOperationAsync(It.IsAny<string>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        _stateDbMock.Setup(db => db.UpsertFileRecordAsync(It.IsAny<string>(), It.IsAny<LocalFileRecord>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        _stateDbMock.Setup(db => db.GetPendingOperationsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([new PendingUpload { Id = 1, LocalPath = filePath, NodeId = null, RetryCount = 0 }]);

        await using var engine = BuildEngine(transferMock.Object);

        // Act
        await engine.StartAsync(_context);
        await engine.SyncAsync(_context);
        await engine.StopAsync();

        // Assert: GetNodeAsync was never called since there's no existing NodeId.
        _apiMock.Verify(a => a.GetNodeAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);

        // Assert: upload proceeded normally.
        transferMock.Verify(
            t => t.UploadAsync(null, filePath, It.IsAny<Stream>(),
                It.IsAny<IProgress<TransferProgress>?>(), It.IsAny<CancellationToken>(), It.IsAny<string?>(), It.IsAny<int?>(), It.IsAny<string?>()),
            Times.Once);
    }

    // ── Case-sensitivity conflict (Issue #41) ───────────────────────────────

    [TestMethod]
    public async Task SyncAsync_NameConflictException_MovesOperationToFailedWithoutRetry()
    {
        // Arrange: upload throws NameConflictException (server 409 NAME_CONFLICT).
        var filePath = Path.Combine(_tempDir, "conflict.txt");
        await File.WriteAllTextAsync(filePath, "conflict test");

        var transferMock = new Mock<IChunkedTransferClient>();
        transferMock.Setup(t => t.UploadAsync(
                It.IsAny<Guid?>(), filePath, It.IsAny<Stream>(), It.IsAny<IProgress<TransferProgress>?>(),
                It.IsAny<CancellationToken>(), It.IsAny<string?>(), It.IsAny<int?>(), It.IsAny<string?>()))
            .ThrowsAsync(new NameConflictException("A file named 'Conflict.txt' already exists."));

        _stateDbMock.Setup(db => db.MoveToFailedAsync(
                It.IsAny<string>(), It.IsAny<PendingOperationRecord>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var pendingOp = new PendingUpload { Id = 1, LocalPath = filePath, NodeId = null, RetryCount = 0 };
        _stateDbMock.Setup(db => db.GetPendingOperationsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([pendingOp]);
        await using var engine = BuildEngine(transferMock.Object);

        // Act
        await engine.StartAsync(_context);
        await engine.SyncAsync(_context);
        await engine.StopAsync();

        // Assert: moved to failed queue immediately.
        _stateDbMock.Verify(db => db.MoveToFailedAsync(
            _context.StateDatabasePath,
            pendingOp,
            It.Is<string>(s => s.Contains("Conflict.txt")),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [TestMethod]
    public async Task SyncAsync_NameConflictException_DoesNotRetry()
    {
        // Upload throws NameConflictException → UpdateOperationRetryAsync must never be called.
        var filePath = Path.Combine(_tempDir, "no-retry.txt");
        await File.WriteAllTextAsync(filePath, "no retry test");

        var transferMock = new Mock<IChunkedTransferClient>();
        transferMock.Setup(t => t.UploadAsync(
                It.IsAny<Guid?>(), filePath, It.IsAny<Stream>(), It.IsAny<IProgress<TransferProgress>?>(),
                It.IsAny<CancellationToken>(), It.IsAny<string?>(), It.IsAny<int?>(), It.IsAny<string?>()))
            .ThrowsAsync(new NameConflictException("Conflict."));

        _stateDbMock.Setup(db => db.MoveToFailedAsync(
                It.IsAny<string>(), It.IsAny<PendingOperationRecord>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        _stateDbMock.Setup(db => db.GetPendingOperationsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([new PendingUpload { Id = 2, LocalPath = filePath, NodeId = null, RetryCount = 0 }]);

        await using var engine = BuildEngine(transferMock.Object);

        // Act
        await engine.StartAsync(_context);
        await engine.SyncAsync(_context);
        await engine.StopAsync();

        // Assert: retry scheduling was NOT called.
        _stateDbMock.Verify(db => db.UpdateOperationRetryAsync(
            It.IsAny<string>(), It.IsAny<int>(), It.IsAny<int>(),
            It.IsAny<DateTime?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [TestMethod]
    public async Task SyncAsync_PendingDownloadNotFound_MovesToFailedWithoutRetry()
    {
        var localPath = Path.Combine(_tempDir, "missing-remote-file.txt");
        var nodeId = Guid.CreateVersion7();
        var pendingOp = new PendingDownload { Id = 7, LocalPath = localPath, NodeId = nodeId, RetryCount = 0 };

        var transferMock = new Mock<IChunkedTransferClient>();
        transferMock
            .Setup(t => t.DownloadAsync(nodeId, It.IsAny<IProgress<TransferProgress>?>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("Not Found", null, System.Net.HttpStatusCode.NotFound));

        _stateDbMock.Setup(db => db.GetPendingOperationsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([pendingOp]);
        _stateDbMock.Setup(db => db.MoveToFailedAsync(
                It.IsAny<string>(), It.IsAny<PendingOperationRecord>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        await using var engine = BuildEngine(transferMock.Object);

        await engine.StartAsync(_context);
        await engine.SyncAsync(_context);
        await engine.StopAsync();

        _stateDbMock.Verify(db => db.MoveToFailedAsync(
            _context.StateDatabasePath,
            pendingOp,
            It.Is<string>(s => s.Contains("Not Found")),
            It.IsAny<CancellationToken>()), Times.Once);
        _stateDbMock.Verify(db => db.UpdateOperationRetryAsync(
            It.IsAny<string>(), It.IsAny<int>(), It.IsAny<int>(),
            It.IsAny<DateTime?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [TestMethod]
    public async Task SyncAsync_PendingDownloadNotFoundWithoutStatusCode_MovesToFailedWithoutRetry()
    {
        var localPath = Path.Combine(_tempDir, "missing-remote-file-no-status.txt");
        var nodeId = Guid.CreateVersion7();
        var pendingOp = new PendingDownload { Id = 8, LocalPath = localPath, NodeId = nodeId, RetryCount = 0 };

        var transferMock = new Mock<IChunkedTransferClient>();
        transferMock
            .Setup(t => t.DownloadAsync(nodeId, It.IsAny<IProgress<TransferProgress>?>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("Response status code does not indicate success: 404 (Not Found)."));

        _stateDbMock.Setup(db => db.GetPendingOperationsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([pendingOp]);
        _stateDbMock.Setup(db => db.MoveToFailedAsync(
                It.IsAny<string>(), It.IsAny<PendingOperationRecord>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        await using var engine = BuildEngine(transferMock.Object);

        await engine.StartAsync(_context);
        await engine.SyncAsync(_context);
        await engine.StopAsync();

        _stateDbMock.Verify(db => db.MoveToFailedAsync(
            _context.StateDatabasePath,
            pendingOp,
            It.Is<string>(s => s.Contains("404")),
            It.IsAny<CancellationToken>()), Times.Once);
        _stateDbMock.Verify(db => db.UpdateOperationRetryAsync(
            It.IsAny<string>(), It.IsAny<int>(), It.IsAny<int>(),
            It.IsAny<DateTime?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    // ── POSIX metadata downloads (Issue #42) ────────────────────────────────

    [TestMethod]
    public async Task SyncAsync_Download_AppliesPosixModeOnLinux()
    {
        if (!OperatingSystem.IsLinux())
            return;

        var localPath = Path.Combine(_tempDir, "posix-file.txt");
        var nodeId = Guid.CreateVersion7();

        var transferMock = new Mock<IChunkedTransferClient>();
        transferMock
            .Setup(t => t.DownloadAsync(nodeId, It.IsAny<IProgress<TransferProgress>?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MemoryStream("content"u8.ToArray()));

        _stateDbMock.Setup(db => db.GetPendingOperationsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([new PendingDownload { Id = 1, LocalPath = localPath, NodeId = nodeId, PosixMode = 420 }]); // 0o644
        _stateDbMock.Setup(db => db.RemoveOperationAsync(It.IsAny<string>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        _stateDbMock.Setup(db => db.UpsertFileRecordAsync(It.IsAny<string>(), It.IsAny<LocalFileRecord>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        await using var engine = BuildEngine(transferMock.Object);
        await engine.StartAsync(_context);
        await engine.SyncAsync(_context);
        await engine.StopAsync();

        Assert.IsTrue(File.Exists(localPath), "Expected downloaded file to exist.");
        var actualMode = (int)File.GetUnixFileMode(localPath);
        Assert.AreEqual(420, actualMode, $"Expected mode 0o644 (420) but got {actualMode}.");
    }

    [TestMethod]
    public async Task SyncAsync_Download_NullPosixMode_AppliesDefault644OnLinux()
    {
        if (!OperatingSystem.IsLinux())
            return;

        var localPath = Path.Combine(_tempDir, "default-mode-file.txt");
        var nodeId = Guid.CreateVersion7();

        var transferMock = new Mock<IChunkedTransferClient>();
        transferMock
            .Setup(t => t.DownloadAsync(nodeId, It.IsAny<IProgress<TransferProgress>?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MemoryStream("content"u8.ToArray()));

        _stateDbMock.Setup(db => db.GetPendingOperationsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([new PendingDownload { Id = 1, LocalPath = localPath, NodeId = nodeId, PosixMode = null }]);
        _stateDbMock.Setup(db => db.RemoveOperationAsync(It.IsAny<string>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        _stateDbMock.Setup(db => db.UpsertFileRecordAsync(It.IsAny<string>(), It.IsAny<LocalFileRecord>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        await using var engine = BuildEngine(transferMock.Object);
        await engine.StartAsync(_context);
        await engine.SyncAsync(_context);
        await engine.StopAsync();

        Assert.IsTrue(File.Exists(localPath), "Expected downloaded file to exist.");
        var expectedMode = (int)(UnixFileMode.UserRead | UnixFileMode.UserWrite
            | UnixFileMode.GroupRead | UnixFileMode.OtherRead); // 0o644 = 420
        var actualMode = (int)File.GetUnixFileMode(localPath);
        Assert.AreEqual(expectedMode, actualMode, $"Expected default mode 0o644 (420) but got {actualMode}.");
    }

    [TestMethod]
    public async Task SyncAsync_PendingSymlinkDownload_TargetEscapesSyncFolder_BlocksMaterialization()
    {
        var symlinkPath = Path.Combine(_tempDir, "links", "blocked-link");
        var nodeId = Guid.CreateVersion7();

        _stateDbMock.Setup(db => db.GetPendingOperationsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([new PendingDownload
            {
                Id = 1,
                LocalPath = symlinkPath,
                NodeId = nodeId,
                LinkTarget = "../../../etc/passwd",
            }]);
        _stateDbMock.Setup(db => db.RemoveOperationAsync(It.IsAny<string>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        await _engine.StartAsync(_context);
        await _engine.SyncAsync(_context);
        await _engine.StopAsync();

        Assert.IsFalse(File.Exists(symlinkPath), "Symlink should not be created when target escapes sync root.");
        _stateDbMock.Verify(db => db.UpsertFileRecordAsync(
            It.IsAny<string>(),
            It.IsAny<LocalFileRecord>(),
            It.IsAny<CancellationToken>()), Times.Never);
    }

    [TestMethod]
    public async Task SyncAsync_RemoteChangeWithTraversalName_SkipsChangeWithoutErrorState()
    {
        _apiMock.Setup(a => a.GetFolderTreeAsync(It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SyncTreeNodeResponse { NodeId = Guid.Empty, Name = "/", NodeType = "Folder" });
        _apiMock.Setup(a => a.GetChangesSinceAsync(It.IsAny<string?>(), It.IsAny<int>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PagedSyncChangesResponse
            {
                Changes =
                [
                    new SyncChangeResponse
                    {
                        NodeId = Guid.CreateVersion7(),
                        Name = "../../outside.txt",
                        NodeType = "File",
                        UpdatedAt = DateTime.UtcNow,
                    },
                ],
                HasMore = false,
                NextCursor = null,
            });

        await _engine.StartAsync(_context);
        await _engine.SyncAsync(_context);

        var status = await _engine.GetStatusAsync(_context);

        await _engine.StopAsync();

        // The bad name must not abort the pass (that would stop the cursor advancing forever).
        Assert.AreNotEqual(SyncState.Error, status.State);
        _stateDbMock.Verify(db => db.QueueOperationAsync(
            It.IsAny<string>(),
            It.IsAny<PendingOperationRecord>(),
            It.IsAny<CancellationToken>()), Times.Never);
    }

    // ── Private helpers ─────────────────────────────────────────────────────

    private SyncEngine BuildEngine(
        IChunkedTransferClient? transfer = null,
        ISelectiveSyncConfig? selectiveSync = null) =>
        new(
            _apiMock.Object,
            new Mock<ITokenStore>().Object,
            transfer ?? new Mock<IChunkedTransferClient>().Object,
            new Mock<IConflictResolver>().Object,
            _stateDbMock.Object,
            selectiveSync ?? new SelectiveSyncConfig(),
            new DotNetCloud.Client.Core.SyncIgnore.SyncIgnoreParser(),
            _lockedFileReaderMock.Object,
            NullLogger<SyncEngine>.Instance)
        {
            Tier2RetryDelay = TimeSpan.Zero,
        };

    // ── Folder-scoped sync (multi-folder per account) ──────────────────────

    [TestMethod]
    public void BuildPathMap_ScopedRoot_DoesNotPrependFolderName()
    {
        var folderId = Guid.CreateVersion7();
        var fileId = Guid.CreateVersion7();
        var scopedTree = new SyncTreeNodeResponse
        {
            NodeId = folderId,
            Name = "Docs",
            NodeType = "Folder",
            Children =
            [
                new SyncTreeNodeResponse { NodeId = fileId, Name = "notes.txt", NodeType = "File" },
            ],
        };

        var map = new Dictionary<Guid, string>();
        SyncEngine.BuildPathMap(scopedTree, "", map, isRoot: true);

        Assert.AreEqual("", map[folderId], "Scoped root should be a path-less anchor.");
        Assert.AreEqual("notes.txt", map[fileId], "Children should be relative to the local root, not the folder name.");
    }

    [TestMethod]
    public void BuildPathMap_FullTreeRoot_KeepsRootRelativePaths()
    {
        var rootId = Guid.CreateVersion7();
        var fileId = Guid.CreateVersion7();
        var fullTree = new SyncTreeNodeResponse
        {
            NodeId = Guid.Empty,
            Name = "/",
            NodeType = "Folder",
            Children =
            [
                new SyncTreeNodeResponse
                {
                    NodeId = rootId,
                    Name = "Docs",
                    NodeType = "Folder",
                    Children =
                    [
                        new SyncTreeNodeResponse { NodeId = fileId, Name = "notes.txt", NodeType = "File" },
                    ],
                },
            ],
        };

        var map = new Dictionary<Guid, string>();
        SyncEngine.BuildPathMap(fullTree, "", map, isRoot: true);

        Assert.AreEqual("Docs", map[rootId]);
        Assert.AreEqual(Path.Combine("Docs", "notes.txt"), map[fileId]);
    }

    [TestMethod]
    public async Task ApplyRemoteChanges_WithServerFolderId_PassesFolderIdToTree()
    {
        var folderId = Guid.CreateVersion7();
        _context = new SyncContext
        {
            Id = _context.Id,
            ServerBaseUrl = _context.ServerBaseUrl,
            UserId = _context.UserId,
            LocalFolderPath = _tempDir,
            StateDatabasePath = _context.StateDatabasePath,
            AccountKey = _context.AccountKey,
            ServerFolderId = folderId,
        };

        Guid? receivedFolderId = null;
        _apiMock.Setup(a => a.GetFolderTreeAsync(It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .Callback<Guid?, CancellationToken>((fid, _) => receivedFolderId = fid)
            .ReturnsAsync(new SyncTreeNodeResponse
            {
                NodeId = folderId,
                Name = "Docs",
                NodeType = "Folder",
            });

        await using var engine = BuildEngine();
        await engine.StartAsync(_context);
        await engine.SyncAsync(_context);
        await engine.StopAsync();

        Assert.AreEqual(folderId, receivedFolderId, "Tree fetch should be scoped to the folder.");
    }

    [TestMethod]
    public async Task EnsureParentFolder_WithServerFolderId_SeedsScopedParentForRootFile()
    {
        var folderId = Guid.CreateVersion7();
        _context = new SyncContext
        {
            Id = _context.Id,
            ServerBaseUrl = _context.ServerBaseUrl,
            UserId = _context.UserId,
            LocalFolderPath = _tempDir,
            StateDatabasePath = _context.StateDatabasePath,
            AccountKey = _context.AccountKey,
            ServerFolderId = folderId,
        };

        var filePath = Path.Combine(_tempDir, "root-file.txt");
        File.WriteAllText(filePath, "hello");

        var transferMock = new Mock<IChunkedTransferClient>();
        Guid? capturedParentFolderId = null;
        transferMock
            .Setup(t => t.UploadAsync(
                It.IsAny<Guid?>(), filePath, It.IsAny<Stream>(), It.IsAny<IProgress<TransferProgress>?>(),
                It.IsAny<CancellationToken>(), It.IsAny<string?>(), It.IsAny<int?>(), It.IsAny<string?>(), It.IsAny<Guid?>()))
            .Callback<Guid?, string, Stream, IProgress<TransferProgress>?, CancellationToken, string?, int?, string?, Guid?>((_, _, _, _, _, _, _, _, parentFolderId) => capturedParentFolderId = parentFolderId)
            .ReturnsAsync(new UploadResult(Guid.CreateVersion7(), null));

        _stateDbMock.Setup(db => db.RemoveOperationAsync(It.IsAny<string>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        _stateDbMock.Setup(db => db.UpsertFileRecordAsync(It.IsAny<string>(), It.IsAny<LocalFileRecord>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        _stateDbMock.Setup(db => db.GetPendingOperationsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([new PendingUpload { Id = 1, LocalPath = filePath, RetryCount = 0 }]);

        await using var engine = BuildEngine(transferMock.Object);
        await engine.StartAsync(_context);
        await engine.SyncAsync(_context);
        await engine.StopAsync();

        Assert.AreEqual(folderId, capturedParentFolderId, "Root-level upload should be placed inside the scoped folder.");
    }

    [TestMethod]
    public async Task SyncAsync_SizeLimit_ExcludesOverLimitFolderAndRaisesPrompt()
    {
        // Arrange: a server tree with one over-limit folder containing a huge file.
        var tree = new SyncTreeNodeResponse
        {
            NodeId = Guid.Empty,
            Name = "/",
            NodeType = "Folder",
            Children =
            [
                new SyncTreeNodeResponse
                {
                    NodeId = Guid.CreateVersion7(),
                    Name = "bigfiles",
                    NodeType = "Folder",
                    Children =
                    [
                        new SyncTreeNodeResponse
                        {
                            NodeId = Guid.CreateVersion7(),
                            Name = "huge.bin",
                            NodeType = "File",
                            Size = 300L * 1024 * 1024,
                        },
                    ],
                },
            ],
        };

        _apiMock.Setup(a => a.GetFolderTreeAsync(It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(tree);

        string? promptedPath = null;
        var engine = BuildEngine();
        engine.SizeLimitEnabled = true;
        engine.MaxFolderSizeBytes = 250L * 1024 * 1024;
        engine.SizeLimitDecisionRequested += (_, e) => promptedPath = e.RelativePath;

        await using var _ = engine;
        await engine.StartAsync(_context);
        await engine.SyncAsync(_context);
        await engine.StopAsync();

        // The over-limit folder's file must NOT be queued for download.
        _stateDbMock.Verify(
            db => db.QueueOperationAsync(It.IsAny<string>(), It.IsAny<PendingDownload>(), It.IsAny<CancellationToken>()),
            Times.Never);
        Assert.AreEqual("bigfiles", promptedPath, "A prompt should be raised for the undecided over-limit folder.");
    }

    // ── Scoped-folder exclusion (whole-account vs added scoped folders) ────

    [TestMethod]
    public async Task SyncAsync_ExcludedScopedFolder_SkipsDownloadsForExcludedSubtree()
    {
        var picturesId = Guid.CreateVersion7();
        var docsId = Guid.CreateVersion7();

        // Whole-account tree containing a folder owned by a sibling scoped context
        // (Pictures) and a normal folder (Docs).
        var tree = new SyncTreeNodeResponse
        {
            NodeId = Guid.Empty,
            Name = "/",
            NodeType = "Folder",
            Children =
            [
                new SyncTreeNodeResponse
                {
                    NodeId = picturesId,
                    Name = "Pictures",
                    NodeType = "Folder",
                    Children =
                    [
                        new SyncTreeNodeResponse { NodeId = Guid.CreateVersion7(), Name = "photo.jpg", NodeType = "File", Size = 123 },
                    ],
                },
                new SyncTreeNodeResponse
                {
                    NodeId = docsId,
                    Name = "Docs",
                    NodeType = "Folder",
                    Children =
                    [
                        new SyncTreeNodeResponse { NodeId = Guid.CreateVersion7(), Name = "notes.txt", NodeType = "File", Size = 456 },
                    ],
                },
            ],
        };

        _apiMock.Setup(a => a.GetFolderTreeAsync(It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(tree);

        var queuedDownloads = new List<string>();
        _stateDbMock
            .Setup(db => db.QueueOperationAsync(It.IsAny<string>(), It.IsAny<PendingOperationRecord>(), It.IsAny<CancellationToken>()))
            .Callback<string, PendingOperationRecord, CancellationToken>((_, op, _) =>
            {
                if (op is PendingDownload d)
                    queuedDownloads.Add(d.LocalPath);
            })
            .Returns(Task.CompletedTask);

        var engine = BuildEngine();
        engine.ExcludedServerFolderIds = [picturesId];

        await using var _ = engine;
        await engine.StartAsync(_context);
        await engine.SyncAsync(_context);
        await engine.StopAsync();

        Assert.IsFalse(
            queuedDownloads.Any(p => p.Contains(Path.Combine("Pictures", "photo.jpg"), StringComparison.OrdinalIgnoreCase)),
            "Files inside an excluded scoped folder must not be downloaded into the whole-account mirror.");
        Assert.IsTrue(
            queuedDownloads.Any(p => p.Contains(Path.Combine("Docs", "notes.txt"), StringComparison.OrdinalIgnoreCase)),
            "Files outside the excluded folder must still sync.");
    }

    [TestMethod]
    public async Task SyncAsync_ExcludedScopedFolder_SkipsUploadsForLocalMirror()
    {
        var picturesId = Guid.CreateVersion7();

        var tree = new SyncTreeNodeResponse
        {
            NodeId = Guid.Empty,
            Name = "/",
            NodeType = "Folder",
            Children =
            [
                new SyncTreeNodeResponse
                {
                    NodeId = picturesId,
                    Name = "Pictures",
                    NodeType = "Folder",
                },
            ],
        };

        _apiMock.Setup(a => a.GetFolderTreeAsync(It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(tree);
        _apiMock.Setup(a => a.ListChildrenAsync(It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);

        // A leftover local mirror of the scoped folder (like /home/benk/synctray/Pictures).
        var mirrorDir = Path.Combine(_tempDir, "Pictures");
        Directory.CreateDirectory(mirrorDir);
        var mirrorFile = Path.Combine(mirrorDir, "local.jpg");
        File.WriteAllText(mirrorFile, "data");

        var queuedUploads = new List<string>();
        _stateDbMock
            .Setup(db => db.QueueOperationsBatchAsync(It.IsAny<string>(), It.IsAny<IReadOnlyList<PendingOperationRecord>>(), It.IsAny<CancellationToken>()))
            .Callback<string, IReadOnlyList<PendingOperationRecord>, CancellationToken>((_, ops, _) =>
            {
                foreach (var op in ops)
                {
                    if (op is PendingUpload u)
                        queuedUploads.Add(u.LocalPath);
                }
            })
            .Returns(Task.CompletedTask);

        var engine = BuildEngine();
        engine.ExcludedServerFolderIds = [picturesId];

        await using var _ = engine;
        await engine.StartAsync(_context);
        await engine.SyncAsync(_context);
        await engine.StopAsync();

        Assert.IsFalse(
            queuedUploads.Any(p => string.Equals(p, mirrorFile, StringComparison.OrdinalIgnoreCase)),
            "Local files under an excluded scoped folder must not be uploaded back into the excluded server folder.");
    }

    // ── Issue #51: Case-conflict detection ──────────────────────────────────

    [TestMethod]
    public void ResolveCaseConflict_NoExistingFile_ReturnsOriginalPath()
    {
        var path = Path.Combine(_tempDir, "newfile.txt");
        var result = SyncEngine.ResolveCaseConflict(path);
        Assert.AreEqual(path, result);
    }

    [TestMethod]
    public void ResolveCaseConflict_SameCase_ReturnsOriginalPath()
    {
        var existing = Path.Combine(_tempDir, "document.txt");
        File.WriteAllText(existing, "content");

        var result = SyncEngine.ResolveCaseConflict(existing);
        Assert.AreEqual(existing, result);
    }

    [TestMethod]
    public void ResolveCaseConflict_DifferentCase_ReturnsCaseConflictPath()
    {
        if (!OperatingSystem.IsWindows() && !OperatingSystem.IsMacOS())
            return; // Only meaningful on case-insensitive filesystems.

        var existing = Path.Combine(_tempDir, "Document.txt");
        File.WriteAllText(existing, "content");

        // Request the same file with different casing.
        var requested = Path.Combine(_tempDir, "DOCUMENT.txt");
        var result = SyncEngine.ResolveCaseConflict(requested);

        StringAssert.Contains(result, "(case conflict)");
        Assert.AreNotEqual(requested, result);
    }

    [TestMethod]
    public void BuildCaseConflictPath_ProducesCorrectFormat()
    {
        var path = Path.Combine(_tempDir, "report.docx");
        var result = SyncEngine.BuildCaseConflictPath(path);

        StringAssert.Contains(result, "report (case conflict).docx");
        Assert.AreEqual(Path.GetDirectoryName(path), Path.GetDirectoryName(result));
    }

    [TestMethod]
    public void BuildCaseConflictPath_IncrementsWhenExists()
    {
        var conflictPath = Path.Combine(_tempDir, "report (case conflict).docx");
        File.WriteAllText(conflictPath, "existing conflict");

        var path = Path.Combine(_tempDir, "report.docx");
        var result = SyncEngine.BuildCaseConflictPath(path);

        StringAssert.Contains(result, "report (case conflict 1).docx");
    }

    // ── Issue #57: FSW.Error event handler ──────────────────────────────────

    [TestMethod]
    public async Task StartAsync_FswErrorEvent_HandlerIsWired()
    {
        // Arrange & Act: start engine (which creates a FileSystemWatcher
        // and wires Error, Changed, Created, Deleted, Renamed handlers).
        await _engine.StartAsync(_context);

        // We can't externally trigger FileSystemWatcher.Error, but we
        // can verify the engine started with real-time monitoring enabled.
        var status = await _engine.GetStatusAsync(_context);
        Assert.IsNotNull(status, "Engine should report status after start.");

        await _engine.StopAsync();
    }

    // ── Local directory scan (upload path) ─────────────────────────────────

    [TestMethod]
    public async Task SyncAsync_DownloadWithNonSeekableStream_FiresTransferCompleteWithoutThrowing()
    {
        // Regression: stream.Length on an HTTP response stream (non-seekable) throws
        // NotSupportedException. FileTransferComplete should use FileInfo.Length instead.
        var localPath = Path.Combine(_tempDir, "non-seekable.txt");
        var nodeId = Guid.CreateVersion7();
        var content = "hello world"u8.ToArray();

        // Wrap content in a non-seekable stream to reproduce the HTTP response stream behaviour.
        var nonSeekableStream = new NonSeekableStream(new MemoryStream(content));

        var transferMock = new Mock<IChunkedTransferClient>();
        transferMock
            .Setup(t => t.DownloadAsync(nodeId, It.IsAny<IProgress<TransferProgress>?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(nonSeekableStream);

        _stateDbMock.Setup(db => db.GetPendingOperationsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([new PendingDownload { Id = 1, LocalPath = localPath, NodeId = nodeId }]);
        _stateDbMock.Setup(db => db.RemoveOperationAsync(It.IsAny<string>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        _stateDbMock.Setup(db => db.UpsertFileRecordAsync(It.IsAny<string>(), It.IsAny<LocalFileRecord>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        FileTransferCompleteEventArgs? completed = null;
        await using var engine = BuildEngine(transferMock.Object);
        engine.FileTransferComplete += (_, e) => completed = e;

        await engine.StartAsync(_context);
        await engine.SyncAsync(_context);
        await engine.StopAsync();

        Assert.IsTrue(File.Exists(localPath), "File should be written to disk.");
        Assert.IsNotNull(completed, "FileTransferComplete event should have fired.");
        Assert.AreEqual("download", completed!.Direction);
        Assert.AreEqual(content.Length, completed.TotalBytes);
    }

    [TestMethod]
    public async Task SyncAsync_NewLocalFile_QueuesUpload()
    {
        // Arrange: create a file on disk that has no state.db record.
        var filePath = Path.Combine(_tempDir, "new-file.txt");
        File.WriteAllText(filePath, "hello");

        _stateDbMock
            .Setup(db => db.GetAllFileRecordsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
        _stateDbMock
            .Setup(db => db.GetPendingUploadPathsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new HashSet<string>());
        _stateDbMock
            .Setup(db => db.QueueOperationsBatchAsync(It.IsAny<string>(), It.IsAny<IReadOnlyList<PendingOperationRecord>>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        // Act
        await _engine.StartAsync(_context);
        await _engine.SyncAsync(_context);
        await _engine.StopAsync();

        // Assert: a PendingUpload was queued for the new file.
        _stateDbMock.Verify(db => db.QueueOperationsBatchAsync(
            _context.StateDatabasePath,
            It.Is<IReadOnlyList<PendingOperationRecord>>(ops => ops.Count == 1 && ((PendingUpload)ops[0]).LocalPath == filePath && ((PendingUpload)ops[0]).NodeId == null),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [TestMethod]
    public async Task SyncAsync_VirtualFileMode_DoesNotQueueUploadsForUnscannedFolder()
    {
        // Arrange: a file exists on disk but the context is a files-on-demand mount —
        // local change detection must be skipped (the mount queues operations itself).
        var filePath = Path.Combine(_tempDir, "on-demand.txt");
        File.WriteAllText(filePath, "hello");

        _stateDbMock
            .Setup(db => db.GetAllFileRecordsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
        _stateDbMock
            .Setup(db => db.GetPendingUploadPathsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new HashSet<string>());
        _stateDbMock
            .Setup(db => db.QueueOperationsBatchAsync(It.IsAny<string>(), It.IsAny<IReadOnlyList<PendingOperationRecord>>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        _engine.VirtualFileMode = true;

        // Act
        await _engine.StartAsync(_context);
        await _engine.SyncAsync(_context);
        await _engine.StopAsync();

        // Assert: the scan never ran, so nothing was queued from the local folder.
        _stateDbMock.Verify(db => db.QueueOperationsBatchAsync(
            It.IsAny<string>(), It.IsAny<IReadOnlyList<PendingOperationRecord>>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [TestMethod]
    public async Task SyncAsync_VirtualFileMode_BlocksZeroByteUploadOverNonEmptyServerFile()
    {
        // Arrange: a 0-byte local file where the server copy has content. This is the
        // failure mode that truncated `.syncignore` and created a bogus empty video node.
        var localPath = Path.Combine(_tempDir, "empty.txt");
        await File.WriteAllBytesAsync(localPath, []);
        var nodeId = Guid.CreateVersion7();

        _stateDbMock
            .Setup(db => db.GetPendingOperationsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([new PendingUpload { LocalPath = localPath, NodeId = nodeId }]);
        _stateDbMock
            .Setup(db => db.GetFileRecordAsync(It.IsAny<string>(), localPath, It.IsAny<CancellationToken>()))
            .ReturnsAsync((LocalFileRecord?)null);
        _stateDbMock
            .Setup(db => db.RemovePendingOperationByPathAsync(It.IsAny<string>(), localPath, It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        _apiMock
            .Setup(a => a.GetNodeAsync(nodeId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new FileNodeResponse
            {
                Id = nodeId,
                Name = "empty.txt",
                NodeType = "File",
                Size = 2048,
                ContentHash = "manifest-hash",
            });

        _engine.VirtualFileMode = true;

        // Act
        await _engine.StartAsync(_context);
        await _engine.SyncAsync(_context);
        await _engine.StopAsync();

        // Assert: the upload was dropped instead of overwriting the server file with 0 bytes.
        _stateDbMock.Verify(db => db.RemovePendingOperationByPathAsync(
            _context.StateDatabasePath, localPath, It.IsAny<CancellationToken>()), Times.Once);
    }

    [TestMethod]
    public async Task SyncAsync_VirtualFileMode_DeletedUntrackedNodeReusingLiveFolderName_KeepsLiveRecords()
    {
        // Arrange: the server deleted an old "Music" folder and later created a new one with the
        // same name. The stale deletion entry is not tracked; resolving it by name (sync root +
        // "Music") would land on the *live* folder and wipe its records.
        var musicFolderNodeId = Guid.CreateVersion7();
        var liveFileNodeId = Guid.CreateVersion7();
        var deletedFolderNodeId = Guid.CreateVersion7();
        var musicPath = Path.Combine(_tempDir, "Music");
        var liveFilePath = Path.Combine(musicPath, "keep.flac");
        Directory.CreateDirectory(musicPath);
        File.WriteAllText(liveFilePath, "audio");

        var liveRecord = new LocalFileRecord
        {
            LocalPath = liveFilePath,
            NodeId = liveFileNodeId,
            HydrationState = HydrationState.CloudOnly,
            LastSyncedAt = DateTime.UtcNow,
            LocalModifiedAt = DateTime.UtcNow,
        };

        _stateDbMock
            .Setup(db => db.GetAllFileRecordsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([liveRecord]);
        _stateDbMock
            .Setup(db => db.GetFileRecordByNodeIdAsync(_context.StateDatabasePath, liveFileNodeId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(liveRecord);
        _stateDbMock
            .Setup(db => db.GetFileRecordByNodeIdAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((LocalFileRecord?)null);
        _stateDbMock
            .Setup(db => db.GetFileRecordAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((LocalFileRecord?)null);
        _stateDbMock
            .Setup(db => db.RemoveFileRecordsUnderPathAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        _stateDbMock
            .Setup(db => db.RemoveFileRecordAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        _apiMock
            .Setup(a => a.GetFolderTreeAsync(It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SyncTreeNodeResponse
            {
                NodeId = Guid.Empty,
                Name = "/",
                NodeType = "Folder",
                Children =
                [
                    new SyncTreeNodeResponse
                    {
                        NodeId = musicFolderNodeId,
                        Name = "Music",
                        NodeType = "Folder",
                        Children = [new SyncTreeNodeResponse { NodeId = liveFileNodeId, Name = "keep.flac", NodeType = "File" }],
                    },
                ],
            });
        _apiMock
            .Setup(a => a.GetChangesSinceAsync(It.IsAny<string?>(), It.IsAny<int>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PagedSyncChangesResponse
            {
                Changes =
                [
                    new SyncChangeResponse
                    {
                        NodeId = deletedFolderNodeId,
                        Name = "Music",
                        NodeType = "Folder",
                        IsDeleted = true,
                        ParentId = null,
                    },
                ],
                NextCursor = "cursor-1",
                HasMore = false,
            });

        _engine.VirtualFileMode = true;

        // Act
        await _engine.StartAsync(_context);
        await _engine.SyncAsync(_context);
        await _engine.StopAsync();

        // Assert: the live folder and its records are untouched.
        Assert.IsTrue(Directory.Exists(musicPath), "The live folder must not be deleted by a stale same-named deletion.");
        _stateDbMock.Verify(db => db.RemoveFileRecordsUnderPathAsync(
            It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        _stateDbMock.Verify(db => db.RemoveFileRecordAsync(
            It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [TestMethod]
    public async Task SyncAsync_VirtualFileMode_FailedRemoteChange_DoesNotQueueDownload()
    {
        // Arrange: applying a remote change fails. In files-on-demand mode the path lives inside
        // the mount, so queuing a PendingDownload would write through the provider's own create
        // handler (EIO plus a bogus upload of the .dnctmp file).
        var nodeId = Guid.CreateVersion7();
        var localPath = Path.Combine(_tempDir, "boom.txt");

        _apiMock
            .Setup(a => a.GetFolderTreeAsync(It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SyncTreeNodeResponse
            {
                NodeId = Guid.Empty,
                Name = "/",
                NodeType = "Folder",
                Children = [new SyncTreeNodeResponse { NodeId = nodeId, Name = "boom.txt", NodeType = "File", ContentHash = "h1", Size = 3 }],
            });
        _apiMock
            .Setup(a => a.GetChangesSinceAsync(It.IsAny<string?>(), It.IsAny<int>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PagedSyncChangesResponse
            {
                Changes =
                [
                    new SyncChangeResponse
                    {
                        NodeId = nodeId,
                        Name = "boom.txt",
                        NodeType = "File",
                        ContentHash = "h1",
                        Size = 3,
                        UpdatedAt = DateTime.UtcNow,
                    },
                ],
                NextCursor = "cursor-1",
                HasMore = false,
            });
        _stateDbMock
            .Setup(db => db.GetFileRecordByNodeIdAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((LocalFileRecord?)null);
        _stateDbMock
            .Setup(db => db.GetFileRecordAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((LocalFileRecord?)null);
        _stateDbMock
            .Setup(db => db.UpsertFileRecordAsync(It.IsAny<string>(), It.IsAny<LocalFileRecord>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("simulated state-db failure"));
        _stateDbMock
            .Setup(db => db.QueueOperationAsync(It.IsAny<string>(), It.IsAny<PendingOperationRecord>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        _engine.VirtualFileMode = true;

        // Act
        await _engine.StartAsync(_context);
        await _engine.SyncAsync(_context);
        await _engine.StopAsync();

        // Assert: no download (and no other operation) was queued for the failed change.
        _stateDbMock.Verify(db => db.QueueOperationAsync(
            It.IsAny<string>(), It.IsAny<PendingOperationRecord>(), It.IsAny<CancellationToken>()), Times.Never);
        _stateDbMock.Verify(db => db.QueueOperationsBatchAsync(
            It.IsAny<string>(), It.IsAny<IReadOnlyList<PendingOperationRecord>>(), It.IsAny<CancellationToken>()), Times.Never);
        Assert.IsFalse(File.Exists(localPath), "No content should be written to the mount path in virtual mode.");
    }

    [TestMethod]
    public async Task SyncAsync_ModifiedLocalFile_QueuesUpload()
    {
        // Arrange: file exists on disk and in state.db, but was modified after LastSyncedAt.
        var filePath = Path.Combine(_tempDir, "modified-file.txt");
        File.WriteAllText(filePath, "updated content");

        var nodeId = Guid.CreateVersion7();
        var record = new LocalFileRecord
        {
            LocalPath = filePath,
            NodeId = nodeId,
            ContentHash = "oldhash",
            LastSyncedAt = DateTime.UtcNow.AddHours(-1), // older than file mtime
            LocalModifiedAt = DateTime.UtcNow.AddHours(-1),
        };

        _stateDbMock
            .Setup(db => db.GetAllFileRecordsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([record]);
        _stateDbMock
            .Setup(db => db.GetPendingUploadPathsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new HashSet<string>());
        _stateDbMock
            .Setup(db => db.QueueOperationsBatchAsync(It.IsAny<string>(), It.IsAny<IReadOnlyList<PendingOperationRecord>>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        // The file still exists on the server — server tree includes this node.
        _apiMock.Setup(a => a.GetFolderTreeAsync(It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SyncTreeNodeResponse
            {
                NodeId = Guid.Empty,
                Name = "/",
                NodeType = "Folder",
                Children = [new SyncTreeNodeResponse { NodeId = nodeId, Name = "modified-file.txt", NodeType = "File", ContentHash = "oldhash" }],
            });

        // Act
        await _engine.StartAsync(_context);
        await _engine.SyncAsync(_context);
        await _engine.StopAsync();

        // Assert: a PendingUpload was queued with the existing NodeId.
        _stateDbMock.Verify(db => db.QueueOperationsBatchAsync(
            _context.StateDatabasePath,
            It.Is<IReadOnlyList<PendingOperationRecord>>(ops => ops.Count == 1 && ((PendingUpload)ops[0]).LocalPath == filePath && ((PendingUpload)ops[0]).NodeId == nodeId),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [TestMethod]
    public async Task SyncAsync_UnmodifiedLocalFile_DoesNotQueueUpload()
    {
        // Arrange: file exists on disk with mtime BEFORE LastSyncedAt → no change.
        var filePath = Path.Combine(_tempDir, "unchanged-file.txt");
        File.WriteAllText(filePath, "same content");
        // Back-date the file so mtime < LastSyncedAt
        File.SetLastWriteTimeUtc(filePath, DateTime.UtcNow.AddHours(-2));

        var record = new LocalFileRecord
        {
            LocalPath = filePath,
            NodeId = Guid.CreateVersion7(),
            ContentHash = "samehash",
            LastSyncedAt = DateTime.UtcNow.AddHours(-1), // newer than file mtime
            LocalModifiedAt = DateTime.UtcNow.AddHours(-2),
        };

        _stateDbMock
            .Setup(db => db.GetAllFileRecordsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([record]);
        _stateDbMock
            .Setup(db => db.GetPendingUploadPathsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new HashSet<string>());

        // Act
        await _engine.StartAsync(_context);
        await _engine.SyncAsync(_context);
        await _engine.StopAsync();

        // Assert: no upload queued.
        _stateDbMock.Verify(db => db.QueueOperationAsync(
            It.IsAny<string>(),
            It.Is<PendingUpload>(u => u.LocalPath == filePath),
            It.IsAny<CancellationToken>()), Times.Never);
    }

    [TestMethod]
    public async Task SyncAsync_AlreadyQueuedFile_DoesNotDoubleQueue()
    {
        // Arrange: new file on disk, but already in the pending-upload set.
        var filePath = Path.Combine(_tempDir, "already-queued.txt");
        File.WriteAllText(filePath, "content");

        _stateDbMock
            .Setup(db => db.GetAllFileRecordsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
        _stateDbMock
            .Setup(db => db.GetPendingUploadPathsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new HashSet<string>(StringComparer.OrdinalIgnoreCase) { filePath });

        // Act
        await _engine.StartAsync(_context);
        await _engine.SyncAsync(_context);
        await _engine.StopAsync();

        // Assert: no duplicate queue entry.
        _stateDbMock.Verify(db => db.QueueOperationAsync(
            It.IsAny<string>(),
            It.Is<PendingUpload>(u => u.LocalPath == filePath),
            It.IsAny<CancellationToken>()), Times.Never);
    }

    // ── Local deletion propagation ──────────────────────────────────────────

    [TestMethod]
    public async Task SyncAsync_LocallyDeletedTrackedFile_QueuesPendingDelete()
    {
        // Arrange: a file that was previously synced (tracked) but has since been deleted from disk.
        var deletedFilePath = Path.Combine(_tempDir, "deleted-file.txt");
        var nodeId = Guid.CreateVersion7();

        // File does NOT exist on disk (user deleted it).
        // But we have a tracking record for it in the state DB.
        var trackedRecord = new LocalFileRecord
        {
            LocalPath = deletedFilePath,
            NodeId = nodeId,
            ContentHash = "abc123",
            LastSyncedAt = DateTime.UtcNow.AddMinutes(-5),
            LocalModifiedAt = DateTime.UtcNow.AddMinutes(-10),
        };

        _stateDbMock.Setup(db => db.GetAllFileRecordsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([trackedRecord]);

        // No pending deletes already queued.
        _stateDbMock.Setup(db => db.GetPendingDeleteNodeIdsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new HashSet<Guid>());

        _stateDbMock.Setup(db => db.QueueOperationAsync(
                It.IsAny<string>(), It.IsAny<PendingOperationRecord>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        // Act
        await _engine.StartAsync(_context);
        await _engine.SyncAsync(_context);
        await _engine.StopAsync();

        // Assert: a PendingDelete was queued for the missing file's NodeId.
        _stateDbMock.Verify(db => db.QueueOperationAsync(
            It.IsAny<string>(),
            It.Is<PendingDelete>(d => d.NodeId == nodeId && d.LocalPath == deletedFilePath),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [TestMethod]
    public async Task SyncAsync_EmptySyncRootWithManyTrackedFiles_DoesNotPropagateDeletes()
    {
        // Arrange: the sync root is present but empty (unmounted drive, restored home directory)
        // while many files are still tracked. This must not be treated as "the user deleted all".
        var records = Enumerable.Range(0, 25)
            .Select(i => new LocalFileRecord
            {
                LocalPath = Path.Combine(_tempDir, $"vanished-{i}.txt"),
                NodeId = Guid.CreateVersion7(),
                ContentHash = $"hash{i}",
                LastSyncedAt = DateTime.UtcNow.AddMinutes(-5),
                LocalModifiedAt = DateTime.UtcNow.AddMinutes(-10),
            })
            .ToList();

        _stateDbMock.Setup(db => db.GetAllFileRecordsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(records);
        _stateDbMock.Setup(db => db.GetPendingDeleteNodeIdsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new HashSet<Guid>());
        _stateDbMock.Setup(db => db.QueueOperationAsync(
                It.IsAny<string>(), It.IsAny<PendingOperationRecord>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        // Act
        await _engine.StartAsync(_context);
        await _engine.SyncAsync(_context);
        var status = await _engine.GetStatusAsync(_context);
        await _engine.StopAsync();

        // Assert
        _stateDbMock.Verify(db => db.QueueOperationAsync(
            It.IsAny<string>(),
            It.IsAny<PendingDelete>(),
            It.IsAny<CancellationToken>()), Times.Never);
        Assert.AreNotEqual(SyncState.Error, status.State);
    }

    [TestMethod]
    public async Task SyncAsync_LocallyDeletedFile_ExecutesPendingDelete_CallsServerDelete()
    {
        // Arrange: a PendingDelete in the queue; verify it calls _api.DeleteAsync + removes the record.
        var deletedFilePath = Path.Combine(_tempDir, "gone-file.txt");
        var nodeId = Guid.CreateVersion7();

        var pendingOp = new PendingDelete { Id = 99, LocalPath = deletedFilePath, NodeId = nodeId };
        _stateDbMock
            .Setup(db => db.GetPendingOperationsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([pendingOp]);
        _stateDbMock.Setup(db => db.RemoveOperationAsync(
                It.IsAny<string>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        _stateDbMock.Setup(db => db.RemoveFileRecordAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        _apiMock.Setup(a => a.DeleteAsync(nodeId, It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        // Act
        await _engine.StartAsync(_context);
        await _engine.SyncAsync(_context);
        await _engine.StopAsync();

        // Assert: server-side delete was called.
        _apiMock.Verify(a => a.DeleteAsync(nodeId, It.IsAny<CancellationToken>()), Times.Once);

        // Assert: the operation was removed from the queue after success.
        _stateDbMock.Verify(db => db.RemoveOperationAsync(
            It.IsAny<string>(), 99, It.IsAny<CancellationToken>()), Times.Once);

        // Assert: the local file record was cleaned up.
        _stateDbMock.Verify(db => db.RemoveFileRecordAsync(
            It.IsAny<string>(), deletedFilePath, It.IsAny<CancellationToken>()), Times.Once);
    }

    [TestMethod]
    public async Task ReconcileServerTree_SkipsFilesWithPendingDelete()
    {
        // Arrange: server tree has a file that is missing locally,
        // but it has a pending delete queued — should NOT re-download.
        var nodeId = Guid.CreateVersion7();
        var serverTree = new SyncTreeNodeResponse
        {
            NodeId = Guid.Empty,
            Name = "/",
            NodeType = "Folder",
            Children =
            [
                new SyncTreeNodeResponse
                {
                    NodeId = nodeId,
                    Name = "deleted-file.txt",
                    NodeType = "File",
                    ContentHash = "abc123",
                }
            ],
        };

        _apiMock.Setup(a => a.GetFolderTreeAsync(It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(serverTree);

        // Pending delete already queued for this nodeId.
        _stateDbMock.Setup(db => db.GetPendingDeleteNodeIdsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new HashSet<Guid> { nodeId });

        // Act
        await _engine.StartAsync(_context);
        await _engine.SyncAsync(_context);
        await _engine.StopAsync();

        // Assert: no download was queued for the file with a pending delete.
        _stateDbMock.Verify(db => db.QueueOperationAsync(
            It.IsAny<string>(),
            It.Is<PendingDownload>(d => d.NodeId == nodeId),
            It.IsAny<CancellationToken>()), Times.Never);
    }

    [TestMethod]
    public async Task SyncAsync_Reconcile_TrackedFileMissingLocally_SkipsRedownloadAndQueuesPendingDelete()
    {
        // Arrange: a file that exists on the server and is tracked in state DB,
        // but was deleted from disk. Reconciliation should NOT re-download it —
        // ScanLocalDirectoryAsync should detect it and queue a PendingDelete.
        var nodeId = Guid.CreateVersion7();
        var deletedFilePath = Path.Combine(_tempDir, "user-deleted.txt");

        var serverTree = new SyncTreeNodeResponse
        {
            NodeId = Guid.Empty,
            Name = "/",
            NodeType = "Folder",
            Children =
            [
                new SyncTreeNodeResponse
                {
                    NodeId = nodeId, Name = "user-deleted.txt", NodeType = "File", ContentHash = "abc",
                }
            ],
        };

        _apiMock.Setup(a => a.GetFolderTreeAsync(It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(serverTree);

        // File record exists (previously synced) but file is NOT on disk.
        var trackedRecord = new LocalFileRecord
        {
            LocalPath = deletedFilePath,
            NodeId = nodeId,
            ContentHash = "abc",
            LastSyncedAt = DateTime.UtcNow.AddMinutes(-5),
            LocalModifiedAt = DateTime.UtcNow.AddMinutes(-10),
        };

        _stateDbMock.Setup(db => db.GetFileRecordByNodeIdAsync(
                It.IsAny<string>(), nodeId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(trackedRecord);

        _stateDbMock.Setup(db => db.GetAllFileRecordsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([trackedRecord]);

        _stateDbMock.Setup(db => db.QueueOperationAsync(
                It.IsAny<string>(), It.IsAny<PendingOperationRecord>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        // Act
        await _engine.StartAsync(_context);
        await _engine.SyncAsync(_context);
        await _engine.StopAsync();

        // Assert: NO PendingDownload queued (reconciliation didn't re-download).
        _stateDbMock.Verify(db => db.QueueOperationAsync(
            It.IsAny<string>(),
            It.Is<PendingDownload>(d => d.NodeId == nodeId),
            It.IsAny<CancellationToken>()), Times.Never);

        // Assert: PendingDelete WAS queued (scan detected the missing file).
        _stateDbMock.Verify(db => db.QueueOperationAsync(
            It.IsAny<string>(),
            It.Is<PendingDelete>(d => d.NodeId == nodeId),
            It.IsAny<CancellationToken>()), Times.Once);

        // Assert: file record was NOT removed by reconciliation.
        _stateDbMock.Verify(db => db.RemoveFileRecordAsync(
            It.IsAny<string>(), deletedFilePath, It.IsAny<CancellationToken>()), Times.Never);
    }

    // ── Physical mode after virtual sync (Step 5b) ──────────────────────────

    [TestMethod]
    public async Task ScanLocalDirectory_PhysicalMode_CloudOnlyRecordMissingFile_DoesNotQueueDelete()
    {
        // Arrange: a CloudOnly record left over from virtual mode; its file was never on disk.
        var nodeId = Guid.CreateVersion7();
        var missingPath = Path.Combine(_tempDir, "cloud-only.txt");
        var trackedRecord = new LocalFileRecord
        {
            LocalPath = missingPath,
            NodeId = nodeId,
            ContentHash = "abc",
            LastSyncedAt = DateTime.UtcNow.AddMinutes(-5),
            LocalModifiedAt = DateTime.UtcNow.AddMinutes(-10),
            HydrationState = HydrationState.CloudOnly,
        };

        _stateDbMock.Setup(db => db.GetAllFileRecordsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([trackedRecord]);
        _stateDbMock.Setup(db => db.GetPendingDeleteNodeIdsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new HashSet<Guid>());
        _stateDbMock.Setup(db => db.QueueOperationAsync(
                It.IsAny<string>(), It.IsAny<PendingOperationRecord>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        // Act
        await _engine.StartAsync(_context);
        await _engine.SyncAsync(_context);
        await _engine.StopAsync();

        // Assert: the CloudOnly record is never propagated as a server deletion.
        _stateDbMock.Verify(db => db.QueueOperationAsync(
            It.IsAny<string>(),
            It.Is<PendingDelete>(d => d.NodeId == nodeId),
            It.IsAny<CancellationToken>()), Times.Never);
    }

    [TestMethod]
    public async Task ScanLocalDirectory_PhysicalMode_CloudOnlyPlaceholderFile_DoesNotQueueUpload()
    {
        // Arrange: an on-disk Windows Cloud Filter placeholder with a CloudOnly record.
        var nodeId = Guid.CreateVersion7();
        var placeholderPath = Path.Combine(_tempDir, "placeholder.txt");
        File.WriteAllText(placeholderPath, "placeholder-bytes");
        var trackedRecord = new LocalFileRecord
        {
            LocalPath = placeholderPath,
            NodeId = nodeId,
            ContentHash = "abc",
            LastSyncedAt = DateTime.UtcNow.AddMinutes(-5),
            LocalModifiedAt = DateTime.UtcNow.AddMinutes(-10),
            HydrationState = HydrationState.CloudOnly,
        };

        _stateDbMock.Setup(db => db.GetAllFileRecordsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([trackedRecord]);
        _stateDbMock.Setup(db => db.GetPendingDeleteNodeIdsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new HashSet<Guid>());
        _stateDbMock.Setup(db => db.QueueOperationAsync(
                It.IsAny<string>(), It.IsAny<PendingOperationRecord>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        _stateDbMock.Setup(db => db.RemoveFileRecordsBatchAsync(
                It.IsAny<string>(), It.IsAny<IReadOnlyList<string>>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        // Act
        await _engine.StartAsync(_context);
        await _engine.SyncAsync(_context);
        await _engine.StopAsync();

        // Assert: placeholder bytes are never uploaded over the server copy.
        _stateDbMock.Verify(db => db.QueueOperationAsync(
            It.IsAny<string>(),
            It.Is<PendingUpload>(u => u.LocalPath == placeholderPath),
            It.IsAny<CancellationToken>()), Times.Never);

        // Assert: the placeholder was dropped locally and its record removed so it re-downloads.
        Assert.IsFalse(File.Exists(placeholderPath), "Leftover placeholder should be deleted.");
        _stateDbMock.Verify(db => db.RemoveFileRecordsBatchAsync(
            It.IsAny<string>(),
            It.Is<IReadOnlyList<string>>(paths => paths.Contains(placeholderPath)),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [TestMethod]
    public async Task ScanLocalDirectory_PhysicalMode_HydratedRecordMissingFile_StillQueuesDelete()
    {
        // Arrange: a genuinely hydrated tracked file deleted by the user — must still propagate.
        var nodeId = Guid.CreateVersion7();
        var deletedFilePath = Path.Combine(_tempDir, "user-deleted.txt");
        var trackedRecord = new LocalFileRecord
        {
            LocalPath = deletedFilePath,
            NodeId = nodeId,
            ContentHash = "abc",
            LastSyncedAt = DateTime.UtcNow.AddMinutes(-5),
            LocalModifiedAt = DateTime.UtcNow.AddMinutes(-10),
            HydrationState = HydrationState.Hydrated,
        };

        _stateDbMock.Setup(db => db.GetAllFileRecordsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([trackedRecord]);
        _stateDbMock.Setup(db => db.GetPendingDeleteNodeIdsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new HashSet<Guid>());
        _stateDbMock.Setup(db => db.QueueOperationAsync(
                It.IsAny<string>(), It.IsAny<PendingOperationRecord>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        // Act
        await _engine.StartAsync(_context);
        await _engine.SyncAsync(_context);
        await _engine.StopAsync();

        // Assert: normal hydration state keeps delete propagation intact.
        _stateDbMock.Verify(db => db.QueueOperationAsync(
            It.IsAny<string>(),
            It.Is<PendingDelete>(d => d.NodeId == nodeId),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [TestMethod]
    public async Task SyncAsync_PhysicalMode_ServerEmptyFolderNotInChangeFeed_IsCreatedLocally()
    {
        // Arrange: the server tree holds an empty folder, but the change feed is empty (the cursor
        // is already past the folder's creation — e.g. after a cursor reset recovered the
        // server-side device cursor). Folder creations only arrive via the change feed, so the
        // tree reconciliation must materialise the directory.
        var templatesId = Guid.CreateVersion7();
        var templatesPath = Path.Combine(_tempDir, "Templates");

        _apiMock.Setup(a => a.GetFolderTreeAsync(It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SyncTreeNodeResponse
            {
                NodeId = Guid.Empty,
                Name = "/",
                NodeType = "Folder",
                Children =
                [
                    new SyncTreeNodeResponse { NodeId = templatesId, Name = "Templates", NodeType = "Folder" },
                ],
            });
        _stateDbMock
            .Setup(db => db.UpsertFileRecordAsync(It.IsAny<string>(), It.IsAny<LocalFileRecord>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        // Act
        await _engine.StartAsync(_context);
        await _engine.SyncAsync(_context);
        await _engine.StopAsync();

        // Assert
        Assert.IsTrue(Directory.Exists(templatesPath), "An empty server folder must be created locally from the tree.");
    }

    [TestMethod]
    public async Task SyncAsync_PhysicalMode_LocallyDeletedEmptyFolder_IsNotRecreatedAndQueuesDelete()
    {
        // Arrange: the folder was materialised from a full sync (its directory record is Hydrated)
        // and the user deleted it locally. The tree still lists it, but the reconciliation must
        // not re-create it — the deletion has to propagate as a folder-level PendingDelete.
        var templatesId = Guid.CreateVersion7();
        var templatesPath = Path.Combine(_tempDir, "Templates");

        _apiMock.Setup(a => a.GetFolderTreeAsync(It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SyncTreeNodeResponse
            {
                NodeId = Guid.Empty,
                Name = "/",
                NodeType = "Folder",
                Children =
                [
                    new SyncTreeNodeResponse { NodeId = templatesId, Name = "Templates", NodeType = "Folder" },
                ],
            });

        var folderRecord = new LocalFileRecord
        {
            LocalPath = templatesPath,
            NodeId = templatesId,
            SyncStateTag = "Directory",
            HydrationState = HydrationState.Hydrated,
            LastSyncedAt = DateTime.UtcNow.AddHours(1),
            LocalModifiedAt = DateTime.UtcNow.AddHours(1),
        };
        _stateDbMock
            .Setup(db => db.GetAllFileRecordsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([folderRecord]);
        _stateDbMock
            .Setup(db => db.GetFileRecordByNodeIdAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((LocalFileRecord?)null);
        _stateDbMock
            .Setup(db => db.QueueOperationAsync(It.IsAny<string>(), It.IsAny<PendingOperationRecord>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        _stateDbMock
            .Setup(db => db.UpsertFileRecordAsync(It.IsAny<string>(), It.IsAny<LocalFileRecord>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        // Act
        await _engine.StartAsync(_context);
        await _engine.SyncAsync(_context);
        await _engine.StopAsync();

        // Assert: the folder is not re-created and its deletion is queued for the server.
        Assert.IsFalse(Directory.Exists(templatesPath), "A locally deleted folder must not be re-created from the tree.");
        _stateDbMock.Verify(db => db.QueueOperationAsync(
            It.IsAny<string>(),
            It.Is<PendingDelete>(d => d.NodeId == templatesId),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [TestMethod]
    public async Task ReconcileServerTree_PhysicalMode_CloudOnlyRecordMissingFile_QueuesDownload()
    {
        // Arrange: server has the file; the CloudOnly record has no local copy in physical mode.
        var nodeId = Guid.CreateVersion7();
        var missingPath = Path.Combine(_tempDir, "cloud-only.txt");
        var serverTree = new SyncTreeNodeResponse
        {
            NodeId = Guid.Empty,
            Name = "/",
            NodeType = "Folder",
            Children =
            [
                new SyncTreeNodeResponse
                {
                    NodeId = nodeId, Name = "cloud-only.txt", NodeType = "File", ContentHash = "abc",
                }
            ],
        };

        _apiMock.Setup(a => a.GetFolderTreeAsync(It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(serverTree);

        var trackedRecord = new LocalFileRecord
        {
            LocalPath = missingPath,
            NodeId = nodeId,
            ContentHash = "abc",
            LastSyncedAt = DateTime.UtcNow.AddMinutes(-5),
            LocalModifiedAt = DateTime.UtcNow.AddMinutes(-10),
            HydrationState = HydrationState.CloudOnly,
        };

        _stateDbMock.Setup(db => db.GetFileRecordByNodeIdAsync(
                It.IsAny<string>(), nodeId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(trackedRecord);
        _stateDbMock.Setup(db => db.GetAllFileRecordsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([trackedRecord]);
        _stateDbMock.Setup(db => db.QueueOperationAsync(
                It.IsAny<string>(), It.IsAny<PendingOperationRecord>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        // Act
        await _engine.StartAsync(_context);
        await _engine.SyncAsync(_context);
        await _engine.StopAsync();

        // Assert: the file is re-downloaded instead of being treated as a user deletion.
        _stateDbMock.Verify(db => db.QueueOperationAsync(
            It.IsAny<string>(),
            It.Is<PendingDownload>(d => d.NodeId == nodeId),
            It.IsAny<CancellationToken>()), Times.Once);
        _stateDbMock.Verify(db => db.QueueOperationAsync(
            It.IsAny<string>(),
            It.Is<PendingDelete>(d => d.NodeId == nodeId),
            It.IsAny<CancellationToken>()), Times.Never);
    }

    [TestMethod]
    public async Task SyncAsync_DeletedDirectory_QueuesFolderLevelDelete()
    {
        // Arrange: a directory with tracked files was entirely deleted.
        var folderNodeId = Guid.CreateVersion7();
        var fileNodeId1 = Guid.CreateVersion7();
        var fileNodeId2 = Guid.CreateVersion7();
        var folderPath = Path.Combine(_tempDir, "photos");
        var filePath1 = Path.Combine(folderPath, "a.jpg");
        var filePath2 = Path.Combine(folderPath, "b.jpg");

        // Directory does NOT exist (user deleted it).
        var serverTree = new SyncTreeNodeResponse
        {
            NodeId = Guid.Empty,
            Name = "/",
            NodeType = "Folder",
            Children =
            [
                new SyncTreeNodeResponse
                {
                    NodeId = folderNodeId, Name = "photos", NodeType = "Folder",
                    Children =
                    [
                        new SyncTreeNodeResponse { NodeId = fileNodeId1, Name = "a.jpg", NodeType = "File", ContentHash = "aaa" },
                        new SyncTreeNodeResponse { NodeId = fileNodeId2, Name = "b.jpg", NodeType = "File", ContentHash = "bbb" },
                    ],
                }
            ],
        };

        _apiMock.Setup(a => a.GetFolderTreeAsync(It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(serverTree);

        var records = new List<LocalFileRecord>
        {
            new() { LocalPath = filePath1, NodeId = fileNodeId1, ContentHash = "aaa", LastSyncedAt = DateTime.UtcNow.AddMinutes(-5), LocalModifiedAt = DateTime.UtcNow.AddMinutes(-10) },
            new() { LocalPath = filePath2, NodeId = fileNodeId2, ContentHash = "bbb", LastSyncedAt = DateTime.UtcNow.AddMinutes(-5), LocalModifiedAt = DateTime.UtcNow.AddMinutes(-10) },
        };

        _stateDbMock.Setup(db => db.GetAllFileRecordsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(records);

        _stateDbMock.Setup(db => db.GetFileRecordByNodeIdAsync(
                It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string _, Guid nid, CancellationToken _) =>
                records.FirstOrDefault(r => r.NodeId == nid));

        _stateDbMock.Setup(db => db.QueueOperationAsync(
                It.IsAny<string>(), It.IsAny<PendingOperationRecord>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        // Act
        await _engine.StartAsync(_context);
        await _engine.SyncAsync(_context);
        await _engine.StopAsync();

        // Assert: a single PendingDelete for the FOLDER (not individual files).
        _stateDbMock.Verify(db => db.QueueOperationAsync(
            It.IsAny<string>(),
            It.Is<PendingDelete>(d => d.NodeId == folderNodeId),
            It.IsAny<CancellationToken>()), Times.Once);

        // Assert: NO individual file deletes queued.
        _stateDbMock.Verify(db => db.QueueOperationAsync(
            It.IsAny<string>(),
            It.Is<PendingDelete>(d => d.NodeId == fileNodeId1 || d.NodeId == fileNodeId2),
            It.IsAny<CancellationToken>()), Times.Never);
    }

    // ── Excluded ("ignored") folders must never delete server content ─────

    [TestMethod]
    public async Task SyncAsync_LocalCleanupUnderSelectiveSyncExclusion_DoesNotQueueServerDelete()
    {
        // Reproduces the reported bug: unchecking a previously synced folder makes the client
        // delete the local copies, and the engine must NOT turn that client-side cleanup into
        // a server-side deletion of the folder.
        var folderNodeId = Guid.CreateVersion7();
        var fileNodeId = Guid.CreateVersion7();
        var filePath = Path.Combine(_tempDir, "Ignored", "secret.txt");

        var serverTree = new SyncTreeNodeResponse
        {
            NodeId = Guid.Empty,
            Name = "/",
            NodeType = "Folder",
            Children =
            [
                new SyncTreeNodeResponse
                {
                    NodeId = folderNodeId, Name = "Ignored", NodeType = "Folder",
                    Children =
                    [
                        new SyncTreeNodeResponse { NodeId = fileNodeId, Name = "secret.txt", NodeType = "File", ContentHash = "abc" },
                    ],
                },
            ],
        };

        _apiMock.Setup(a => a.GetFolderTreeAsync(It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(serverTree);

        // The folder and its file are gone locally (the client removed them when excluded),
        // but the state DB still tracks the file.
        var trackedRecord = new LocalFileRecord
        {
            LocalPath = filePath,
            NodeId = fileNodeId,
            ContentHash = "abc",
            LastSyncedAt = DateTime.UtcNow.AddMinutes(-5),
            LocalModifiedAt = DateTime.UtcNow.AddMinutes(-10),
        };
        _stateDbMock.Setup(db => db.GetAllFileRecordsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([trackedRecord]);
        _stateDbMock.Setup(db => db.GetFileRecordByNodeIdAsync(It.IsAny<string>(), fileNodeId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(trackedRecord);

        var selectiveSync = new SelectiveSyncConfig();
        selectiveSync.Exclude(_context.Id, "/Ignored");

        var engine = BuildEngine(selectiveSync: selectiveSync);
        await using var _ = engine;

        await engine.StartAsync(_context);
        await engine.SyncAsync(_context);
        await engine.StopAsync();

        // Assert: nothing is deleted on the server, and no delete is even queued.
        _apiMock.Verify(a => a.DeleteAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
        _stateDbMock.Verify(db => db.QueueOperationAsync(
            It.IsAny<string>(),
            It.Is<PendingDelete>(_ => true),
            It.IsAny<CancellationToken>()), Times.Never);

        // Assert: the stale tracking record was dropped, so re-including the folder re-downloads it.
        _stateDbMock.Verify(db => db.RemoveFileRecordsBatchAsync(
            It.IsAny<string>(),
            It.Is<IReadOnlyList<string>>(paths => paths.Contains(filePath)),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [TestMethod]
    public async Task SyncAsync_LocalCleanupUnderOverLimitFolder_DoesNotQueueServerDelete()
    {
        // An over-limit folder awaiting the user's decision is excluded from sync for this pass.
        // Locally missing tracked files there must not be propagated to the server as deletions.
        var folderNodeId = Guid.CreateVersion7();
        var fileNodeId = Guid.CreateVersion7();
        var filePath = Path.Combine(_tempDir, "BigFiles", "huge.bin");

        var serverTree = new SyncTreeNodeResponse
        {
            NodeId = Guid.Empty,
            Name = "/",
            NodeType = "Folder",
            Children =
            [
                new SyncTreeNodeResponse
                {
                    NodeId = folderNodeId, Name = "BigFiles", NodeType = "Folder",
                    Children =
                    [
                        new SyncTreeNodeResponse { NodeId = fileNodeId, Name = "huge.bin", NodeType = "File", Size = 5_000_000 },
                    ],
                },
            ],
        };

        _apiMock.Setup(a => a.GetFolderTreeAsync(It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(serverTree);

        var trackedRecord = new LocalFileRecord
        {
            LocalPath = filePath,
            NodeId = fileNodeId,
            ContentHash = "abc",
            LastSyncedAt = DateTime.UtcNow.AddMinutes(-5),
            LocalModifiedAt = DateTime.UtcNow.AddMinutes(-10),
        };
        _stateDbMock.Setup(db => db.GetAllFileRecordsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([trackedRecord]);

        string? promptedPath = null;
        var engine = BuildEngine();
        engine.SizeLimitEnabled = true;
        engine.MaxFolderSizeBytes = 1024; // 1 KB — BigFiles is far over the limit.
        engine.SizeLimitDecisionRequested += (_, e) => promptedPath = e.RelativePath;
        await using var _ = engine;

        await engine.StartAsync(_context);
        await engine.SyncAsync(_context);
        await engine.StopAsync();

        // Sanity check: the size-limit exclusion really was active for this pass.
        Assert.AreEqual("BigFiles", promptedPath, "The over-limit folder should have been excluded and prompted.");

        // Assert: nothing is deleted on the server, and no delete is even queued.
        _apiMock.Verify(a => a.DeleteAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
        _stateDbMock.Verify(db => db.QueueOperationAsync(
            It.IsAny<string>(),
            It.Is<PendingDelete>(_ => true),
            It.IsAny<CancellationToken>()), Times.Never);
    }

    [TestMethod]
    public async Task SyncAsync_QueuedDeleteForExcludedFolder_IsDiscardedWithoutServerDelete()
    {
        // A deletion queued before the folder was excluded must be discarded at execution time —
        // this is the last line of defence against deleting an ignored folder from the server.
        var filePath = Path.Combine(_tempDir, "Ignored", "secret.txt");
        var nodeId = Guid.CreateVersion7();

        _stateDbMock
            .Setup(db => db.GetPendingOperationsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([new PendingDelete { Id = 42, LocalPath = filePath, NodeId = nodeId }]);

        var selectiveSync = new SelectiveSyncConfig();
        selectiveSync.Exclude(_context.Id, "/Ignored");

        var engine = BuildEngine(selectiveSync: selectiveSync);
        await using var _ = engine;

        await engine.StartAsync(_context);
        await engine.SyncAsync(_context);
        await engine.StopAsync();

        // Assert: the server delete was never issued and the operation was dropped.
        _apiMock.Verify(a => a.DeleteAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
        _stateDbMock.Verify(db => db.RemoveOperationAsync(
            It.IsAny<string>(), 42, It.IsAny<CancellationToken>()), Times.Once);

        // Assert: the local tracking record was forgotten so re-including re-downloads the file.
        _stateDbMock.Verify(db => db.RemoveFileRecordAsync(
            It.IsAny<string>(), filePath, It.IsAny<CancellationToken>()), Times.Once);
    }

    [TestMethod]
    public async Task SyncAsync_PendingDelete404_TreatedAsSuccess()
    {
        // Arrange: a PendingDelete that gets 404 (node already deleted, e.g. cascade).
        // Should be treated as success, not failure.
        var deletedFilePath = Path.Combine(_tempDir, "cascade-deleted.txt");
        var nodeId = Guid.CreateVersion7();

        var pendingOp = new PendingDelete { Id = 77, LocalPath = deletedFilePath, NodeId = nodeId };
        _stateDbMock
            .Setup(db => db.GetPendingOperationsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([pendingOp]);
        _stateDbMock.Setup(db => db.RemoveOperationAsync(
                It.IsAny<string>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        _stateDbMock.Setup(db => db.RemoveFileRecordAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        _apiMock.Setup(a => a.DeleteAsync(nodeId, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("Not Found", null, System.Net.HttpStatusCode.NotFound));

        // Act
        await _engine.StartAsync(_context);
        await _engine.SyncAsync(_context);
        await _engine.StopAsync();

        // Assert: operation was removed (treated as success, not moved to failed queue).
        _stateDbMock.Verify(db => db.RemoveOperationAsync(
            It.IsAny<string>(), 77, It.IsAny<CancellationToken>()), Times.Once);

        // Assert: NOT moved to failed queue.
        _stateDbMock.Verify(db => db.MoveToFailedAsync(
            It.IsAny<string>(), It.IsAny<PendingOperationRecord>(),
            It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    // ── Remote folder deletion (change feed) ────────────────────────────────

    [TestMethod]
    public async Task SyncAsync_RemoteFolderDeletion_DeletesLocalDirectory()
    {
        // Arrange: a folder "Music/Tool" exists locally with a tracked file inside it.
        // The change feed reports IsDeleted for the folder node.
        var musicFolderNodeId = Guid.CreateVersion7();
        var folderNodeId = Guid.CreateVersion7();
        var fileNodeId = Guid.CreateVersion7();
        var folderPath = Path.Combine(_tempDir, "Music", "Tool");
        var filePath = Path.Combine(folderPath, "track.mp3");
        Directory.CreateDirectory(folderPath);
        File.WriteAllText(filePath, "audio-content");

        var trackedRecord = new LocalFileRecord
        {
            LocalPath = filePath,
            NodeId = fileNodeId,
            ContentHash = "abc123",
            LastSyncedAt = DateTime.UtcNow.AddHours(1), // Synced "after" file mtime so not locally modified.
            LocalModifiedAt = File.GetLastWriteTimeUtc(filePath),
        };

        _stateDbMock.Setup(db => db.GetAllFileRecordsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([trackedRecord]);

        // Tree still has Music folder but Tool subfolder is gone.
        _apiMock.Setup(a => a.GetFolderTreeAsync(It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SyncTreeNodeResponse
            {
                NodeId = Guid.Empty,
                Name = "/",
                NodeType = "Folder",
                Children =
                [
                    new SyncTreeNodeResponse { NodeId = musicFolderNodeId, Name = "Music", NodeType = "Folder" },
                ],
            });

        // Change feed reports a folder deletion. ParentId points to Music so path resolves to Music/Tool.
        _apiMock.Setup(a => a.GetChangesSinceAsync(It.IsAny<string?>(), It.IsAny<int>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PagedSyncChangesResponse
            {
                Changes =
                [
                    new SyncChangeResponse
                    {
                        NodeId = folderNodeId,
                        Name = "Tool",
                        NodeType = "Folder",
                        IsDeleted = true,
                        ParentId = musicFolderNodeId,
                    },
                ],
                NextCursor = "cursor-1",
                HasMore = false,
            });

        _stateDbMock.Setup(db => db.GetFileRecordByNodeIdAsync(It.IsAny<string>(), folderNodeId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((LocalFileRecord?)null);
        _stateDbMock.Setup(db => db.RemoveFileRecordsUnderPathAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        await _engine.StartAsync(_context);

        // Act
        await _engine.SyncAsync(_context);
        await _engine.StopAsync();

        // Assert: local directory was deleted.
        Assert.IsFalse(Directory.Exists(folderPath), "Folder should have been deleted locally after remote deletion.");

        // Assert: child records were cleaned up.
        _stateDbMock.Verify(db => db.RemoveFileRecordsUnderPathAsync(
            _context.StateDatabasePath,
            It.Is<string>(p => p.Contains("Tool")),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [TestMethod]
    public async Task SyncAsync_RemoteFileDeletion_UntrackedLocalFile_IsKept()
    {
        // Arrange: a file created since the last scan has no state-database record yet.
        var nodeId = Guid.CreateVersion7();
        var localPath = Path.Combine(_tempDir, "new.txt");
        File.WriteAllText(localPath, "unsynced work");

        _stateDbMock.Setup(db => db.GetFileRecordAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((LocalFileRecord?)null);
        _stateDbMock.Setup(db => db.QueueOperationAsync(
                It.IsAny<string>(), It.IsAny<PendingOperationRecord>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        _stateDbMock.Setup(db => db.RemoveFileRecordAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        _apiMock.Setup(a => a.GetChangesSinceAsync(
                It.IsAny<string?>(), It.IsAny<int>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PagedSyncChangesResponse
            {
                Changes =
                [
                    new SyncChangeResponse
                    {
                        NodeId = nodeId,
                        Name = "new.txt",
                        NodeType = "File",
                        IsDeleted = true,
                        ParentId = null,
                    },
                ],
                NextCursor = "cursor-1",
                HasMore = false,
            });

        await _engine.StartAsync(_context);

        // Act
        await _engine.SyncAsync(_context);
        await _engine.StopAsync();

        // Assert: the untracked file was not deleted by the remote-deletion pass.
        Assert.IsTrue(File.Exists(localPath), "An untracked local file must survive a remote deletion.");
    }

    [TestMethod]
    public async Task SyncAsync_RemoteFolderDeletion_FolderWithUntrackedFile_IsKept()
    {
        // Arrange: the folder holds one tracked file and one file created since the last scan.
        var musicFolderNodeId = Guid.CreateVersion7();
        var folderNodeId = Guid.CreateVersion7();
        var trackedFileId = Guid.CreateVersion7();
        var folderPath = Path.Combine(_tempDir, "Music", "Tool");
        var trackedPath = Path.Combine(folderPath, "track.mp3");
        var untrackedPath = Path.Combine(folderPath, "new-photo.jpg");
        Directory.CreateDirectory(folderPath);
        File.WriteAllText(trackedPath, "audio");
        File.WriteAllText(untrackedPath, "photo");

        _stateDbMock.Setup(db => db.GetAllFileRecordsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(
            [
                new LocalFileRecord
                {
                    LocalPath = trackedPath,
                    NodeId = trackedFileId,
                    ContentHash = "abc123",
                    LastSyncedAt = DateTime.UtcNow.AddHours(1),
                    LocalModifiedAt = File.GetLastWriteTimeUtc(trackedPath),
                },
            ]);
        _stateDbMock.Setup(db => db.QueueOperationAsync(
                It.IsAny<string>(), It.IsAny<PendingOperationRecord>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        _stateDbMock.Setup(db => db.RemoveFileRecordsUnderPathAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        _apiMock.Setup(a => a.GetFolderTreeAsync(It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SyncTreeNodeResponse
            {
                NodeId = Guid.Empty,
                Name = "/",
                NodeType = "Folder",
                Children = [new SyncTreeNodeResponse { NodeId = musicFolderNodeId, Name = "Music", NodeType = "Folder" }],
            });
        _apiMock.Setup(a => a.GetChangesSinceAsync(
                It.IsAny<string?>(), It.IsAny<int>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PagedSyncChangesResponse
            {
                Changes =
                [
                    new SyncChangeResponse
                    {
                        NodeId = folderNodeId,
                        Name = "Tool",
                        NodeType = "Folder",
                        IsDeleted = true,
                        ParentId = musicFolderNodeId,
                    },
                ],
                NextCursor = "cursor-1",
                HasMore = false,
            });
        _stateDbMock.Setup(db => db.GetFileRecordByNodeIdAsync(
                It.IsAny<string>(), folderNodeId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((LocalFileRecord?)null);

        await _engine.StartAsync(_context);

        // Act
        await _engine.SyncAsync(_context);
        await _engine.StopAsync();

        // Assert: the folder and the untracked file are still there.
        Assert.IsTrue(Directory.Exists(folderPath), "A folder containing an untracked file must not be deleted.");
        Assert.IsTrue(File.Exists(untrackedPath), "The untracked file must survive a remote folder deletion.");
        _stateDbMock.Verify(db => db.RemoveFileRecordsUnderPathAsync(
            It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [TestMethod]
    public async Task SyncAsync_RemoteFileNameEscapesSyncRoot_IsSkipped()
    {
        // Arrange: a hostile server names a node with a path traversal.
        _apiMock.Setup(a => a.GetChangesSinceAsync(
                It.IsAny<string?>(), It.IsAny<int>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PagedSyncChangesResponse
            {
                Changes =
                [
                    new SyncChangeResponse
                    {
                        NodeId = Guid.CreateVersion7(),
                        Name = "../dnc-escape-" + Guid.NewGuid().ToString("N") + ".txt",
                        NodeType = "File",
                        IsDeleted = false,
                        ParentId = null,
                    },
                ],
                NextCursor = "cursor-1",
                HasMore = false,
            });

        await _engine.StartAsync(_context);

        // Act (must not throw)
        await _engine.SyncAsync(_context);
        await _engine.StopAsync();

        // Assert: nothing was written outside the sync root.
        var escapedPath = Path.GetFullPath(Path.Combine(_tempDir, "..", "dnc-escape-*.txt"));
        var directory = Path.GetDirectoryName(escapedPath)!;
        var pattern = Path.GetFileName(escapedPath);
        Assert.AreEqual(0, Directory.GetFiles(directory, pattern).Length,
            "A server-supplied name must never write outside the sync root.");
    }

    // ── Reverse reconciliation (tracked file absent from server tree) ───────

    [TestMethod]
    public async Task SyncAsync_VirtualStateDbBackedView_RemotelyDeletedRecord_IsRemovedWithoutTouchingTheFile()
    {
        // Arrange: a record whose node is gone from the server (confirmed 404). With a
        // state-DB-backed view (FUSE) there is no local content behind the record: the engine
        // must drop the record instead of hashing the path through the mount (which would
        // hydrate a deleted node and then look like a local edit).
        var nodeId = Guid.CreateVersion7();
        var localPath = Path.Combine(_tempDir, "deleted-node.txt");
        File.WriteAllText(localPath, "placeholder bytes");

        var record = new LocalFileRecord
        {
            LocalPath = localPath,
            NodeId = nodeId,
            ContentHash = "recorded-hash",
            SyncStateTag = "Synced",
            HydrationState = HydrationState.Hydrated,
            LastSyncedAt = DateTime.UtcNow.AddHours(1),
            LocalModifiedAt = File.GetLastWriteTimeUtc(localPath),
        };

        var vfsMock = new Mock<DotNetCloud.Client.Core.VirtualFiles.IVirtualFileProvider>();
        vfsMock.SetupGet(p => p.ViewIsStateDbBacked).Returns(true);
        _engine.VirtualFileMode = true;
        _engine.VirtualFileProvider = vfsMock.Object;

        // The tree must contain at least one node, or reverse reconciliation is skipped entirely
        // (an empty tree with tracked records is treated as a failed/partial fetch).
        _apiMock
            .Setup(a => a.GetFolderTreeAsync(It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SyncTreeNodeResponse
            {
                NodeId = Guid.Empty,
                Name = "/",
                NodeType = "Folder",
                Children =
                [
                    new SyncTreeNodeResponse { NodeId = Guid.CreateVersion7(), Name = "other.txt", NodeType = "File" },
                ],
            });

        _stateDbMock
            .Setup(db => db.GetAllFileRecordsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([record]);
        _stateDbMock
            .Setup(db => db.GetFileRecordByNodeIdAsync(It.IsAny<string>(), nodeId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(record);
        _stateDbMock
            .Setup(db => db.RemoveFileRecordAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        _apiMock
            .Setup(a => a.GetNodeAsync(nodeId, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("Not Found", null, HttpStatusCode.NotFound));

        // Act
        await _engine.StartAsync(_context);
        await _engine.SyncAsync(_context);
        await _engine.StopAsync();

        // Assert: the record is gone and the engine never treated the path as a local edit.
        _stateDbMock.Verify(db => db.RemoveFileRecordAsync(
            _context.StateDatabasePath, localPath, It.IsAny<CancellationToken>()), Times.Once);
        Assert.IsTrue(File.Exists(localPath),
            "A state-DB-backed virtual view must not delete or hash the backing path.");
        _stateDbMock.Verify(db => db.QueueOperationAsync(
            It.IsAny<string>(), It.IsAny<PendingOperationRecord>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [TestMethod]
    public async Task SyncAsync_ReverseReconciliation_TrackedFileAbsentFromServerTree_DeletesLocally()
    {
        // Arrange: a tracked file exists locally but its NodeId is NOT in the server tree.
        // The change feed returns no changes (cursor already past deletion).
        var nodeId = Guid.CreateVersion7();
        var filePath = Path.Combine(_tempDir, "old-file.txt");
        File.WriteAllText(filePath, "some content");

        var trackedRecord = new LocalFileRecord
        {
            LocalPath = filePath,
            NodeId = nodeId,
            ContentHash = "hash123",
            LastSyncedAt = DateTime.UtcNow.AddHours(1), // Synced "after" file mtime so not locally modified.
            LocalModifiedAt = File.GetLastWriteTimeUtc(filePath),
        };

        _stateDbMock.Setup(db => db.GetAllFileRecordsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([trackedRecord]);

        // Server still has one file, but not this one — the tracked file was deleted remotely.
        _apiMock.Setup(a => a.GetFolderTreeAsync(It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SyncTreeNodeResponse
            {
                NodeId = Guid.Empty,
                Name = "/",
                NodeType = "Folder",
                Children =
                [
                    new SyncTreeNodeResponse
                    {
                        NodeId = Guid.CreateVersion7(),
                        Name = "still-there.txt",
                        NodeType = "File",
                        Size = 1,
                        ContentHash = "other-hash",
                    },
                ],
            });

        _stateDbMock.Setup(db => db.RemoveFileRecordAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        // The node is really gone: the server answers 404 for the direct lookup.
        _apiMock.Setup(a => a.GetNodeAsync(nodeId, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("Not found", null, HttpStatusCode.NotFound));

        await _engine.StartAsync(_context);

        // Act
        await _engine.SyncAsync(_context);
        await _engine.StopAsync();

        // Assert: local file was deleted.
        Assert.IsFalse(File.Exists(filePath), "Local file should have been deleted when absent from server tree.");

        // Assert: tracking record was removed.
        _stateDbMock.Verify(db => db.RemoveFileRecordAsync(
            _context.StateDatabasePath,
            filePath,
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [TestMethod]
    public async Task SyncAsync_ReverseReconciliation_NodeStillOnServer_KeepsLocalFile()
    {
        // The change feed can deliver a brand-new file before the tree snapshot used for this pass
        // includes it. The record is absent from the tree, but the node still resolves on the
        // server — deleting the local file would propagate the deletion back to the server.
        var nodeId = Guid.CreateVersion7();
        var filePath = Path.Combine(_tempDir, "fresh-file.txt");
        File.WriteAllText(filePath, "fresh content");

        var trackedRecord = new LocalFileRecord
        {
            LocalPath = filePath,
            NodeId = nodeId,
            ContentHash = "hash123",
            LastSyncedAt = DateTime.UtcNow.AddHours(1),
            LocalModifiedAt = File.GetLastWriteTimeUtc(filePath),
        };

        _stateDbMock.Setup(db => db.GetAllFileRecordsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([trackedRecord]);

        _apiMock.Setup(a => a.GetFolderTreeAsync(It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SyncTreeNodeResponse
            {
                NodeId = Guid.Empty,
                Name = "/",
                NodeType = "Folder",
                Children =
                [
                    new SyncTreeNodeResponse
                    {
                        NodeId = Guid.CreateVersion7(),
                        Name = "still-there.txt",
                        NodeType = "File",
                        Size = 1,
                        ContentHash = "other-hash",
                    },
                ],
            });

        // The direct lookup still resolves the node (the shared Initialize setup returns a node).
        _apiMock.Setup(a => a.GetNodeAsync(nodeId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new FileNodeResponse
            {
                Id = nodeId,
                Name = "fresh-file.txt",
                NodeType = "File",
                Size = 13,
                ContentHash = "hash123",
            });

        await _engine.StartAsync(_context);

        // Act
        await _engine.SyncAsync(_context);
        await _engine.StopAsync();

        // Assert: local file kept and record retained.
        Assert.IsTrue(File.Exists(filePath), "A node that still exists on the server must not be deleted locally.");

        _stateDbMock.Verify(db => db.RemoveFileRecordAsync(
            It.IsAny<string>(), filePath, It.IsAny<CancellationToken>()), Times.Never);
    }

    [TestMethod]
    public async Task SyncAsync_ReverseReconciliation_EmptyServerTree_KeepsLocalFile()
    {
        // A tree with no nodes while records are tracked is a failed/partial fetch, not a mass delete.
        var nodeId = Guid.CreateVersion7();
        var filePath = Path.Combine(_tempDir, "keep-me.txt");
        File.WriteAllText(filePath, "content");

        var trackedRecord = new LocalFileRecord
        {
            LocalPath = filePath,
            NodeId = nodeId,
            ContentHash = "hash123",
            LastSyncedAt = DateTime.UtcNow.AddHours(1),
            LocalModifiedAt = File.GetLastWriteTimeUtc(filePath),
        };

        _stateDbMock.Setup(db => db.GetAllFileRecordsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([trackedRecord]);

        _apiMock.Setup(a => a.GetFolderTreeAsync(It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SyncTreeNodeResponse
            {
                NodeId = Guid.Empty,
                Name = "/",
                NodeType = "Folder",
            });

        await _engine.StartAsync(_context);

        await _engine.SyncAsync(_context);
        await _engine.StopAsync();

        Assert.IsTrue(File.Exists(filePath), "An empty server tree must never delete tracked local files.");
        _stateDbMock.Verify(
            db => db.RemoveFileRecordAsync(_context.StateDatabasePath, filePath, It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [TestMethod]
    public async Task SyncAsync_ReverseReconciliation_LocallyModifiedFile_KeepsAndReUploads()
    {
        // Arrange: a tracked file exists locally but its NodeId is NOT in the server tree.
        // However, the local file was modified since last sync — conflict resolution keeps local.
        var nodeId = Guid.CreateVersion7();
        var filePath = Path.Combine(_tempDir, "modified-file.txt");
        File.WriteAllText(filePath, "original content");

        var lastSyncTime = DateTime.UtcNow.AddMinutes(-10);
        var trackedRecord = new LocalFileRecord
        {
            LocalPath = filePath,
            NodeId = nodeId,
            ContentHash = "old-hash",
            LastSyncedAt = lastSyncTime,
            LocalModifiedAt = lastSyncTime.AddMinutes(-1), // Record says file was synced at earlier mtime.
        };

        // Now modify the file so its mtime is newer than the record.
        File.WriteAllText(filePath, "modified content");

        _stateDbMock.Setup(db => db.GetAllFileRecordsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([trackedRecord]);

        // Server tree is empty — file was deleted remotely.
        _apiMock.Setup(a => a.GetFolderTreeAsync(It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SyncTreeNodeResponse
            {
                NodeId = Guid.Empty,
                Name = "/",
                NodeType = "Folder",
            });

        _stateDbMock.Setup(db => db.QueueOperationsBatchAsync(
                It.IsAny<string>(), It.IsAny<IReadOnlyList<PendingOperationRecord>>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        await _engine.StartAsync(_context);

        // Act
        await _engine.SyncAsync(_context);
        await _engine.StopAsync();

        // Assert: local file was NOT deleted.
        Assert.IsTrue(File.Exists(filePath), "Locally-modified file should be kept even when absent from server tree.");

        // Assert: a PendingUpload was queued (stale NodeId cleared, so new upload without old NodeId).
        _stateDbMock.Verify(db => db.QueueOperationsBatchAsync(
            _context.StateDatabasePath,
            It.Is<IReadOnlyList<PendingOperationRecord>>(ops => ops.Any(o => ((PendingUpload)o).LocalPath == filePath)),
            It.IsAny<CancellationToken>()), Times.AtLeastOnce);

        // Assert: stale tracking record WAS removed (NodeId no longer on server, content genuinely changed).
        _stateDbMock.Verify(db => db.RemoveFileRecordsBatchAsync(
            _context.StateDatabasePath,
            It.Is<IReadOnlyList<string>>(paths => paths.Contains(filePath)),
            It.IsAny<CancellationToken>()), Times.AtLeastOnce);
    }

    // ── Untracked files not on server are always uploaded ──────────────────

    [TestMethod]
    public async Task SyncAsync_UntrackedFilesNotOnServer_QueuedForUpload()
    {
        // Arrange: "Music/Tool" exists locally with untracked files (no state.db records).
        // The folder does NOT exist on the server tree. A checkpoint exists.
        // These files should be uploaded as new files — never deleted based on timestamps.
        var musicNodeId = Guid.CreateVersion7();
        var toolDir = Path.Combine(_tempDir, "Music", "Tool");
        Directory.CreateDirectory(toolDir);
        var file1 = Path.Combine(toolDir, "track1.mp3");
        var file2 = Path.Combine(toolDir, "track2.mp3");
        File.WriteAllText(file1, "audio1");
        File.WriteAllText(file2, "audio2");

        // Set file timestamps to well before the checkpoint — this should NOT matter.
        // Untracked files are always uploaded regardless of filesystem timestamps.
        var oldTime = DateTime.UtcNow.AddDays(-7);
        File.SetCreationTimeUtc(file1, oldTime);
        File.SetCreationTimeUtc(file2, oldTime);
        File.SetLastWriteTimeUtc(file1, oldTime);
        File.SetLastWriteTimeUtc(file2, oldTime);

        // No tracked records — state.db was already cleaned up.
        _stateDbMock.Setup(db => db.GetAllFileRecordsAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);

        // Checkpoint exists (we have synced before).
        _stateDbMock.Setup(db => db.GetCheckpointAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(DateTime.UtcNow.AddHours(-1));

        // Server tree has Music but NOT Tool subfolder.
        _apiMock.Setup(a => a.GetFolderTreeAsync(It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SyncTreeNodeResponse
            {
                NodeId = Guid.Empty,
                Name = "/",
                NodeType = "Folder",
                Children =
                [
                    new SyncTreeNodeResponse { NodeId = musicNodeId, Name = "Music", NodeType = "Folder" },
                ],
            });

        _stateDbMock.Setup(db => db.QueueOperationsBatchAsync(
                It.IsAny<string>(), It.IsAny<IReadOnlyList<PendingOperationRecord>>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        await _engine.StartAsync(_context);

        // Act
        await _engine.SyncAsync(_context);
        await _engine.StopAsync();

        // Assert: files still exist locally (NOT deleted).
        Assert.IsTrue(File.Exists(file1), "Untracked local file should not be deleted.");
        Assert.IsTrue(File.Exists(file2), "Untracked local file should not be deleted.");

        // Assert: both files were queued for upload via batch.
        _stateDbMock.Verify(db => db.QueueOperationsBatchAsync(
            _context.StateDatabasePath,
            It.Is<IReadOnlyList<PendingOperationRecord>>(ops => ops.OfType<PendingUpload>().Any(u => u.LocalPath == file1)),
            It.IsAny<CancellationToken>()), Times.Once);
        _stateDbMock.Verify(db => db.QueueOperationsBatchAsync(
            _context.StateDatabasePath,
            It.Is<IReadOnlyList<PendingOperationRecord>>(ops => ops.OfType<PendingUpload>().Any(u => u.LocalPath == file2)),
            It.IsAny<CancellationToken>()), Times.Once);

        // Music folder should still exist.
        Assert.IsTrue(Directory.Exists(Path.Combine(_tempDir, "Music")), "Parent folder on server should be kept.");
    }

    private sealed class DiskFullIOException : IOException
    {
        public DiskFullIOException()
            : base("There is not enough space on the disk.")
        {
            HResult = unchecked((int)0x80070070);
        }
    }

    /// <summary>
    /// Wraps a readable stream but disables CanSeek so that calling .Length throws
    /// NotSupportedException — replicating the behaviour of an HTTP response stream.
    /// </summary>
    private sealed class NonSeekableStream(Stream inner) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException("Stream is not seekable.");
        public override long Position
        {
            get => throw new NotSupportedException("Stream is not seekable.");
            set => throw new NotSupportedException("Stream is not seekable.");
        }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException("Stream is not seekable.");
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing) { if (disposing) inner.Dispose(); base.Dispose(disposing); }
    }
}



