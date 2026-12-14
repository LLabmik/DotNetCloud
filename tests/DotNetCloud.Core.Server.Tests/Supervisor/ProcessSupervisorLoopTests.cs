using System.Collections.Concurrent;
using System.Reflection;
using DotNetCloud.Core.Data.Context;
using DotNetCloud.Core.Data.Entities.Modules;
using DotNetCloud.Core.Data.Naming;
using DotNetCloud.Core.Data.Services;
using DotNetCloud.Core.Modules;
using DotNetCloud.Core.Modules.Supervisor;
using DotNetCloud.Core.Server.ModuleLoading;
using DotNetCloud.Core.Server.Quotas;
using DotNetCloud.Core.Server.Sandbox;
using DotNetCloud.Core.Server.Supervisor;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;

namespace DotNetCloud.Core.Server.Tests.Supervisor;

/// <summary>
/// Guards the two-loop shape of <see cref="ProcessSupervisor"/>: the status reconcile runs on its
/// own interval, independent of health probing, and a host shutdown ends both loops instead of
/// leaving one running as an orphaned task.
/// </summary>
[TestClass]
public class ProcessSupervisorLoopTests
{
    private static readonly TimeSpan ReconcileInterval = TimeSpan.FromMilliseconds(250);

    /// <summary>Long enough that no health tick can occur during a test.</summary>
    private static readonly TimeSpan SlowHealthInterval = TimeSpan.FromMinutes(30);

    private string _modulesDirectory = null!;
    private readonly List<IDisposable> _disposables = [];

    [TestInitialize]
    public void Setup()
    {
        _modulesDirectory = Path.Combine(
            Path.GetTempPath(), "dnc-supervisor-tests", Guid.NewGuid().ToString("N"), "modules");
    }

    [TestCleanup]
    public void Cleanup()
    {
        foreach (var disposable in _disposables)
        {
            disposable.Dispose();
        }

        _disposables.Clear();

        var root = Directory.GetParent(_modulesDirectory)?.FullName;
        if (root is not null && Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [TestMethod]
    public async Task StoppingTheHostEndsBothLoopsAndLeavesNoOrphanedTask()
    {
        var log = new SupervisorLogCapture();
        var scopes = new CountingScopeFactory(CreateScopeFactory());
        var supervisor = CreateSupervisor(log, scopes);

        await supervisor.StartAsync(CancellationToken.None);
        await WaitUntilAsync(
            () => log.CountContaining("Health monitor started") == 1
                && log.CountContaining("Status reconcile loop started") == 1,
            "both loops to report started");

        using var stopTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await supervisor.StopAsync(stopTimeout.Token);

        Assert.IsNotNull(supervisor.ExecuteTask);
        Assert.IsTrue(
            supervisor.ExecuteTask.IsCompleted,
            "ExecuteAsync must return once the host stops; otherwise a loop is still running.");
        Assert.AreEqual(1, log.CountContaining("Health monitor stopped"));
        Assert.AreEqual(1, log.CountContaining("Status reconcile loop stopped"));

        supervisor.Dispose();
    }

    [TestMethod]
    public async Task TheReconcileLoopTicksOnItsOwnIntervalWhileHealthProbingIsSlow()
    {
        // The whole point of the phase: the reconcile cadence must not be gated by
        // HealthCheckInterval. Each pass opens a scope to read the status table.
        var log = new SupervisorLogCapture();
        var scopes = new CountingScopeFactory(CreateScopeFactory());
        var supervisor = CreateSupervisor(log, scopes);

        try
        {
            await supervisor.StartAsync(CancellationToken.None);
            await WaitUntilAsync(
                () => scopes.Count >= 3,
                $"three status reconcile passes at {ReconcileInterval.TotalMilliseconds} ms");
        }
        finally
        {
            using var stopTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await supervisor.StopAsync(stopTimeout.Token);
            supervisor.Dispose();
        }

        Assert.IsTrue(
            scopes.Count >= 3,
            $"Expected at least 3 status queries within the wait, saw {scopes.Count}.");
    }

    [TestMethod]
    public async Task ReconcileReportsAModuleThatWasNeverInstalledAsInformation()
    {
        // The catalogue seeds a row for every known module. A host that never installed this one has
        // nothing to start and nothing wrong with it, so the report must not claim a fault.
        var log = new SupervisorLogCapture();
        var scopes = new CountingScopeFactory(CreateScopeFactory());
        SeedInstalledModule(scopes, "probe.neverinstalled", publisherId: null);
        var supervisor = CreateSupervisor(log, scopes);

        try
        {
            await supervisor.StartAsync(CancellationToken.None);
            await WaitUntilAsync(
                () => log.CountContaining("is enabled but is not installed on this host") == 1,
                "a never-installed module to be reported once");
        }
        finally
        {
            using var stopTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await supervisor.StopAsync(stopTimeout.Token);
            supervisor.Dispose();
        }

        Assert.AreEqual(
            0,
            log.CountContaining("was installed from a store package"),
            "a module with no install record must not be reported as a lost installation");
    }

    [TestMethod]
    public async Task ReconcileWarnsWhenAStoreInstalledModuleLosesItsBinaries()
    {
        // Only the package installer records a publisher, so a publisher on the row means the module
        // really was installed here: a missing directory is a fault nothing will recover from.
        var log = new SupervisorLogCapture();
        var scopes = new CountingScopeFactory(CreateScopeFactory());
        SeedInstalledModule(scopes, "probe.storeinstalled", publisherId: "acme-modules");
        var supervisor = CreateSupervisor(log, scopes);

        try
        {
            await supervisor.StartAsync(CancellationToken.None);
            await WaitUntilAsync(
                () => log.CountContaining("was installed from a store package") == 1,
                "a lost installation to be reported once");
        }
        finally
        {
            using var stopTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await supervisor.StopAsync(stopTimeout.Token);
            supervisor.Dispose();
        }

        Assert.AreEqual(
            0,
            log.CountContaining("is enabled but is not installed on this host"),
            "an installed module must not be reported as never installed");
    }

    [TestMethod]
    public async Task ALoopThatFaultsIsRestartedInsteadOfStayingDead()
    {
        // Production incident 2026-12-13: a transient SQL Server error escaped a health-probe pass,
        // the sibling loop was cancelled, and nothing probed the modules again. The wrapper must
        // restart a loop that ends or faults instead of letting the supervisor silently go dead.
        var log = new SupervisorLogCapture();
        var scopes = new CountingScopeFactory(CreateScopeFactory());
        var supervisor = CreateSupervisor(log, scopes);

        var wrapper = typeof(ProcessSupervisor).GetMethod(
            "RunLoopWithRestartAsync", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.IsNotNull(wrapper, "RunLoopWithRestartAsync is the fault-tolerance wrapper under test.");

        var attempts = 0;
        using var stop = new CancellationTokenSource();

        Task FaultingLoop(CancellationToken _)
        {
            if (Interlocked.Increment(ref attempts) >= 3)
            {
                // Third attempt: end the run the way a host shutdown would.
                stop.Cancel();
                return Task.CompletedTask;
            }

            throw new InvalidOperationException("simulated supervisor loop fault");
        }

        try
        {
            var run = (Task)wrapper.Invoke(
                supervisor,
                ["health monitor", (Func<CancellationToken, Task>)FaultingLoop, stop.Token])!;

            await run.WaitAsync(TimeSpan.FromSeconds(15));
        }
        finally
        {
            supervisor.Dispose();
        }

        Assert.AreEqual(3, Volatile.Read(ref attempts), "the wrapper must restart a faulted loop");
        Assert.AreEqual(
            2,
            log.CountContaining("health monitor loop failed; restarting it"),
            "each fault must be logged before the loop is restarted");
    }

    private static void SeedInstalledModule(
        CountingScopeFactory scopes, string moduleId, string? publisherId)
    {
        using var scope = scopes.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<CoreDbContext>();
        dbContext.InstalledModules.Add(new InstalledModule
        {
            ModuleId = moduleId,
            Status = "Enabled",
            PublisherId = publisherId,
        });
        dbContext.SaveChanges();
    }

    private ProcessSupervisor CreateSupervisor(SupervisorLogCapture log, CountingScopeFactory scopes)
    {
        var options = new ProcessSupervisorOptions
        {
            ModulesDirectory = _modulesDirectory,
            HealthCheckInterval = SlowHealthInterval,
            StatusReconcileInterval = ReconcileInterval,
        };

        var optionsAccessor = Options.Create(options);
        var credentials = new ModuleCredentialStore();
        var assertions = new ModuleAssertionKeyRing();
        _disposables.Add(assertions);

        var provisioning = new Mock<IModuleDataStoreProvisioningService>();

        return new ProcessSupervisor(
            log,
            optionsAccessor,
            new ModuleDiscoveryService(NullLogger<ModuleDiscoveryService>.Instance, optionsAccessor),
            new ModuleManifestLoader(NullLogger<ModuleManifestLoader>.Instance),
            new ModuleManifestRegistry(),
            new GrpcChannelManager(NullLogger<GrpcChannelManager>.Instance, credentials),
            new ResourceLimiter(NullLogger<ResourceLimiter>.Instance),
            scopes,
            new ModuleSchemaService([], NullLogger<ModuleSchemaService>.Instance),
            credentials,
            assertions,
            provisioning.Object,
            new CoreDatabaseOptions("Server=unused;Database=unused", DatabaseProvider.SqlServer),
            new ModuleQuotaResolver(scopes, Options.Create(new ModuleQuotasOptions()), optionsAccessor),
            new ModuleEndpointAllocator(
                ModuleTransportKind.Tcp, unixSocketDirectory: null, "dotnetcloud", options, Path.GetTempPath()));
    }

    /// <summary>
    /// A scope factory over a real (empty) InMemory context, so the status query is exercised
    /// rather than short-circuited by a failure.
    /// </summary>
    private IServiceScopeFactory CreateScopeFactory()
    {
        var services = new ServiceCollection();

        // One name and one explicit root, defined outside the options callback: AddDbContext runs that
        // callback again for every context it creates, so a Guid inside it gives each scope its own
        // empty database and a seeded row would never be visible to the supervisor.
        var databaseName = $"ProcessSupervisorLoopTests_{Guid.NewGuid():N}";
        var root = new InMemoryDatabaseRoot();
        services.AddDbContext<CoreDbContext>(options =>
            options.UseInMemoryDatabase(databaseName, root));
        services.AddSingleton<ITableNamingStrategy>(new PostgreSqlNamingStrategy());

        var provider = services.BuildServiceProvider();
        _disposables.Add(provider);

        return provider.GetRequiredService<IServiceScopeFactory>();
    }

    private static async Task WaitUntilAsync(Func<bool> condition, string expectation)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(20);

        while (DateTime.UtcNow < deadline)
        {
            if (condition())
            {
                return;
            }

            await Task.Delay(25);
        }

        Assert.Fail($"Timed out waiting for {expectation}.");
    }

    /// <summary>Counts <see cref="IServiceScopeFactory.CreateScope"/> calls: one per reconcile pass.</summary>
    private sealed class CountingScopeFactory(IServiceScopeFactory inner) : IServiceScopeFactory
    {
        private int _count;

        public int Count => Volatile.Read(ref _count);

        public IServiceScope CreateScope()
        {
            Interlocked.Increment(ref _count);
            return inner.CreateScope();
        }
    }

    /// <summary>Captures the supervisor's own log lines.</summary>
    private sealed class SupervisorLogCapture : ILogger<ProcessSupervisor>
    {
        private readonly ConcurrentQueue<string> _messages = new();

        public int CountContaining(string text) =>
            _messages.Count(message => message.Contains(text, StringComparison.Ordinal));

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            ArgumentNullException.ThrowIfNull(formatter);
            _messages.Enqueue(formatter(state, exception));
        }
    }
}
