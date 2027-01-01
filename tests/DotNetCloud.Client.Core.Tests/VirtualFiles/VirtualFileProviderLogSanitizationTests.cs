using DotNetCloud.Client.Core.LocalState;
using DotNetCloud.Client.Core.Platform.Windows;
using DotNetCloud.Client.Core.Sync;
using DotNetCloud.Client.Core.Transfer;
using DotNetCloud.Client.Core.VirtualFiles;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace DotNetCloud.Client.Core.Tests.VirtualFiles;

/// <summary>
/// Regression tests for the CodeQL <c>cs/exposure-of-sensitive-information</c> alerts in the
/// virtual-file providers: the sync context display name can be an account email address and must
/// not be written to logs.
/// </summary>
[TestClass]
public sealed class VirtualFileProviderLogSanitizationTests
{
    private const string DisplayName = "user@example.com @ cloud.example.com";

    [TestMethod]
    public async Task NoOpVirtualFileProvider_InitializeAsync_EmailDisplayNameNotLogged()
    {
        var logger = new CapturingLogger<NoOpVirtualFileProvider>();
        var provider = new NoOpVirtualFileProvider(logger);
        var context = CreateContext("/tmp/synctray-noop", Path.Combine(Path.GetTempPath(), "synctray-noop"));

        await provider.InitializeAsync(context);

        AssertNoEmail(logger.Messages);
        Assert.IsTrue(
            logger.Messages.Any(m => m.Contains(context.Id.ToString(), StringComparison.Ordinal)),
            "the sync context id should identify the log entry: " + string.Join(" | ", logger.Messages));
    }

    [TestMethod]
    public async Task CloudFilterSyncProvider_InitializeAsync_EmailDisplayNameNotLogged()
    {
        var logger = new CapturingLogger<CloudFilterSyncProvider>();
        var provider = new CloudFilterSyncProvider(
            Mock.Of<IChunkedTransferClient>(),
            Mock.Of<ILocalStateDb>(),
            new VirtualFileSettings(),
            logger,
            NullLogger<CloudFilterCallbacks>.Instance);

        var folder = Path.Combine(Path.GetTempPath(), $"dnc-cf-{Guid.NewGuid():N}");
        var context = CreateContext(folder, Path.Combine(folder, "state.db"));

        try
        {
            await provider.InitializeAsync(context);
        }
        catch
        {
            // Cloud Filter is Windows-only: other hosts throw DllNotFoundException, and a
            // missing folder makes the API call fail on Windows as well.
        }

        AssertNoEmail(logger.Messages);
        Assert.IsTrue(
            logger.Messages.Any(m => m.Contains(context.Id.ToString(), StringComparison.Ordinal)),
            "the sync context id should identify the log entry: " + string.Join(" | ", logger.Messages));

        await provider.DisposeAsync();
    }

    [TestMethod]
    public async Task FuseSyncFilesystem_InitializeAsync_EmailDisplayNameNotLogged()
    {
        var fuseType = typeof(IVirtualFileProvider).Assembly.GetType(
            "DotNetCloud.Client.Core.Platform.Linux.FuseSyncFilesystem");
        if (fuseType is null)
            Assert.Inconclusive("FuseSyncFilesystem not available on this platform.");

        var operationsType = typeof(IVirtualFileProvider).Assembly.GetType(
            "DotNetCloud.Client.Core.Platform.Linux.DotNetCloudFuseOperations");
        Assert.IsNotNull(operationsType);

        var logger = Activator.CreateInstance(typeof(CapturingLogger<>).MakeGenericType(fuseType))!;
        var operationsLogger = Activator.CreateInstance(typeof(CapturingLogger<>).MakeGenericType(operationsType!))!;
        var messages = ((ICapturingLogger)logger).Messages;

        using var cache = new LruCacheManager(
            new VirtualFileSettings(), NullLogger<LruCacheManager>.Instance);
        var provider = (IVirtualFileProvider)Activator.CreateInstance(
            fuseType!,
            Mock.Of<IChunkedTransferClient>(),
            Mock.Of<ILocalStateDb>(),
            new VirtualFileSettings(),
            cache,
            logger,
            operationsLogger)!;

        // /proc is not writable: Ensure Directory.CreateDirectory fails before any mount starts.
        var folder = $"/proc/dnc-fuse-test-{Guid.NewGuid():N}";
        var context = CreateContext(folder, Path.Combine(Path.GetTempPath(), $"dnc-fuse-{Guid.NewGuid():N}", "state.db"));

        try
        {
            await provider.InitializeAsync(context);
        }
        catch
        {
            // Expected — FUSE may be unavailable or the folder cannot be created.
        }

        AssertNoEmail(messages);
        Assert.IsTrue(
            messages.Any(m => m.Contains(context.Id.ToString(), StringComparison.Ordinal)),
            "the sync context id should identify the log entry: " + string.Join(" | ", messages));

        await provider.DisposeAsync();
    }

    private static SyncContext CreateContext(string localFolder, string stateDatabasePath) => new()
    {
        Id = Guid.CreateVersion7(),
        ServerBaseUrl = "https://cloud.example.com",
        UserId = Guid.CreateVersion7(),
        LocalFolderPath = localFolder,
        StateDatabasePath = stateDatabasePath,
        AccountKey = "test-account",
        DisplayName = DisplayName,
    };

    private static void AssertNoEmail(IEnumerable<string> messages)
    {
        var list = messages.ToList();
        Assert.IsFalse(
            list.Any(m => m.Contains("user@example.com", StringComparison.OrdinalIgnoreCase)),
            "the account email/display name must not be logged: " + string.Join(" | ", list));
    }

    internal interface ICapturingLogger
    {
        List<string> Messages { get; }
    }

    internal sealed class CapturingLogger<T> : ILogger<T>, ICapturingLogger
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
