using DotNetCloud.Admin.Operations;
using DotNetCloud.Core.Admin;
using DotNetCloud.Core.Data.Context;
using DotNetCloud.Core.Data.Entities.Modules;
using DotNetCloud.Core.Data.Naming;
using DotNetCloud.Core.Modules;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace DotNetCloud.Core.Server.Tests.Services;

/// <summary>
/// Tests for the allowlisted administration operations service: the closed allowlist, typed
/// argument validation, module lifecycle changes (persisted through the no-tracking context),
/// required-module refusals, log tailing, output scrubbing and truncation.
/// </summary>
[TestClass]
public class AdminOperationsServiceTests
{
    private string _tempDirectory = null!;

    [TestInitialize]
    public void Setup()
    {
        _tempDirectory = Path.Combine(Path.GetTempPath(), "dnc-admin-ops-" + Guid.CreateVersion7().ToString("N"));
        Directory.CreateDirectory(_tempDirectory);
    }

    [TestCleanup]
    public void Cleanup()
    {
        if (Directory.Exists(_tempDirectory))
        {
            Directory.Delete(_tempDirectory, recursive: true);
        }
    }

    [TestMethod]
    public async Task ExecuteAsync_UnknownOperation_ReturnsUnknownOperation()
    {
        var harness = new Harness();

        var result = await harness.Service.ExecuteAsync(new AdminOperationInvocation("run.command"));

        Assert.IsFalse(result.Success);
        Assert.AreEqual(AdminOperationResult.UnknownOperation, result.ErrorCode);
    }

    [TestMethod]
    public async Task ExecuteAsync_ModuleOperationWithoutModuleId_ReturnsInvalidArguments()
    {
        var harness = new Harness();

        var result = await harness.Service.ExecuteAsync(new AdminOperationInvocation(AdminOperationCatalog.ModuleInfo));

        Assert.IsFalse(result.Success);
        Assert.AreEqual(AdminOperationResult.InvalidArguments, result.ErrorCode);
    }

    [TestMethod]
    public async Task ExecuteAsync_NonModuleOperationWithModuleId_ReturnsInvalidArguments()
    {
        var harness = new Harness();

        var result = await harness.Service.ExecuteAsync(
            new AdminOperationInvocation(AdminOperationCatalog.Version, ModuleId: "dotnetcloud.notes"));

        Assert.IsFalse(result.Success);
        Assert.AreEqual(AdminOperationResult.InvalidArguments, result.ErrorCode);
    }

    [TestMethod]
    public async Task ExecuteAsync_ModuleIdWithTraversal_ReturnsInvalidArguments()
    {
        var harness = new Harness();

        var result = await harness.Service.ExecuteAsync(
            new AdminOperationInvocation(AdminOperationCatalog.ModuleInfo, ModuleId: "../../etc"));

        Assert.IsFalse(result.Success);
        Assert.AreEqual(AdminOperationResult.InvalidArguments, result.ErrorCode);
    }

    [TestMethod]
    public async Task ExecuteAsync_LogsTailLinesOutOfRange_ReturnsInvalidArguments()
    {
        var harness = new Harness();

        var result = await harness.Service.ExecuteAsync(
            new AdminOperationInvocation(AdminOperationCatalog.LogsTail, Lines: 5000));

        Assert.IsFalse(result.Success);
        Assert.AreEqual(AdminOperationResult.InvalidArguments, result.ErrorCode);
    }

    [TestMethod]
    public async Task ExecuteAsync_ModuleList_ReturnsInstalledModules()
    {
        var harness = new Harness();
        await harness.AddModuleAsync("dotnetcloud.notes", "1.4.0", ModuleInstallStatus.Enabled);
        await harness.AddModuleAsync("dotnetcloud.music", "0.9.1", ModuleInstallStatus.Disabled);

        var result = await harness.Service.ExecuteAsync(new AdminOperationInvocation(AdminOperationCatalog.ModuleList));

        Assert.IsTrue(result.Success);
        StringAssert.Contains(result.Output, "dotnetcloud.notes 1.4.0 status=Enabled");
        StringAssert.Contains(result.Output, "dotnetcloud.music 0.9.1 status=Disabled");
    }

    [TestMethod]
    public async Task ExecuteAsync_ModuleInfo_IncludesGrants()
    {
        var harness = new Harness();
        await harness.AddModuleAsync(
            "dotnetcloud.notes",
            "1.4.0",
            ModuleInstallStatus.Enabled,
            grants: ["IAuditLogger", "IStorageProvider"]);

        var result = await harness.Service.ExecuteAsync(
            new AdminOperationInvocation(AdminOperationCatalog.ModuleInfo, ModuleId: "dotnetcloud.notes"));

        Assert.IsTrue(result.Success);
        StringAssert.Contains(result.Output, "version: 1.4.0");
        StringAssert.Contains(result.Output, "grants: IAuditLogger, IStorageProvider");
    }

    [TestMethod]
    public async Task ExecuteAsync_ModuleInfo_UnknownModule_ReturnsNotFound()
    {
        var harness = new Harness();

        var result = await harness.Service.ExecuteAsync(
            new AdminOperationInvocation(AdminOperationCatalog.ModuleInfo, ModuleId: "dotnetcloud.nope"));

        Assert.IsFalse(result.Success);
        Assert.AreEqual(AdminOperationResult.NotFound, result.ErrorCode);
    }

    [TestMethod]
    public async Task ExecuteAsync_ModuleRestart_PersistsRestartPending()
    {
        var harness = new Harness();
        await harness.AddModuleAsync("dotnetcloud.notes", "1.4.0", ModuleInstallStatus.Enabled);

        var result = await harness.Service.ExecuteAsync(
            new AdminOperationInvocation(AdminOperationCatalog.ModuleRestart, ModuleId: "dotnetcloud.notes"));

        Assert.IsTrue(result.Success);
        Assert.AreEqual(
            ModuleInstallStatus.RestartPending,
            await harness.ReadStatusAsync("dotnetcloud.notes"));
    }

    [TestMethod]
    public async Task ExecuteAsync_ModuleStart_PersistsEnabled()
    {
        var harness = new Harness();
        await harness.AddModuleAsync("dotnetcloud.notes", "1.4.0", ModuleInstallStatus.Disabled);

        var result = await harness.Service.ExecuteAsync(
            new AdminOperationInvocation(AdminOperationCatalog.ModuleStart, ModuleId: "dotnetcloud.notes"));

        Assert.IsTrue(result.Success);
        Assert.AreEqual(
            ModuleInstallStatus.Enabled,
            await harness.ReadStatusAsync("dotnetcloud.notes"));
    }

    [TestMethod]
    public async Task ExecuteAsync_ModuleStop_NormalModule_PersistsDisabled()
    {
        var harness = new Harness();
        await harness.AddModuleAsync("dotnetcloud.music", "0.9.1", ModuleInstallStatus.Enabled);

        var result = await harness.Service.ExecuteAsync(
            new AdminOperationInvocation(AdminOperationCatalog.ModuleStop, ModuleId: "dotnetcloud.music"));

        Assert.IsTrue(result.Success);
        Assert.AreEqual(
            ModuleInstallStatus.Disabled,
            await harness.ReadStatusAsync("dotnetcloud.music"));
    }

    [TestMethod]
    public async Task ExecuteAsync_ModuleStop_RequiredModule_IsRefusedAndLeavesStatusUnchanged()
    {
        var harness = new Harness();
        await harness.AddModuleAsync("dotnetcloud.notes", "1.4.0", ModuleInstallStatus.Enabled);

        var result = await harness.Service.ExecuteAsync(
            new AdminOperationInvocation(AdminOperationCatalog.ModuleStop, ModuleId: "dotnetcloud.notes"));

        Assert.IsFalse(result.Success);
        Assert.AreEqual(AdminOperationResult.Refused, result.ErrorCode);
        StringAssert.Contains(result.ErrorMessage, "architecturally required");
        Assert.AreEqual(
            ModuleInstallStatus.Enabled,
            await harness.ReadStatusAsync("dotnetcloud.notes"));
    }

    [TestMethod]
    public async Task ExecuteAsync_LogsTail_ReturnsNewestLogTailAndClampsToRequestedLines()
    {
        var logDirectory = Path.Combine(_tempDirectory, "logs");
        Directory.CreateDirectory(logDirectory);
        var oldest = Path.Combine(logDirectory, "dotnetcloud-20260101.log");
        var newest = Path.Combine(logDirectory, "dotnetcloud-20260102.log");
        await File.WriteAllLinesAsync(oldest, ["old-1", "old-2", "old-3"]);
        await File.WriteAllLinesAsync(newest, ["line-1", "line-2", "line-3", "line-4", "line-5"]);
        File.SetLastWriteTimeUtc(oldest, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        File.SetLastWriteTimeUtc(newest, new DateTime(2026, 1, 2, 0, 0, 0, DateTimeKind.Utc));

        var harness = new Harness(new AdminOperationsOptions { LogDirectory = logDirectory });

        var result = await harness.Service.ExecuteAsync(
            new AdminOperationInvocation(AdminOperationCatalog.LogsTail, Lines: 2));

        Assert.IsTrue(result.Success);
        StringAssert.Contains(result.Output, "file: dotnetcloud-20260102.log");
        StringAssert.Contains(result.Output, "line-4");
        StringAssert.Contains(result.Output, "line-5");
        Assert.IsFalse(result.Output.Contains("line-3", StringComparison.Ordinal), "tail keeps only the requested number of lines");
    }

    [TestMethod]
    public async Task ExecuteAsync_LogsTail_ScrubsCredentialsFromOutput()
    {
        var logDirectory = Path.Combine(_tempDirectory, "logs");
        Directory.CreateDirectory(logDirectory);
        var newest = Path.Combine(logDirectory, "dotnetcloud-20260102.log");
        await File.WriteAllLinesAsync(newest, [
            "connect Host=db;Password=SuperSecret123!;Username=app",
            "Authorization: Bearer abcdef1234567890",
            "password=topsecret",
            "postgres://user:pgpass@db:5432/dotnetcloud",
        ]);

        var harness = new Harness(new AdminOperationsOptions { LogDirectory = logDirectory });

        var result = await harness.Service.ExecuteAsync(
            new AdminOperationInvocation(AdminOperationCatalog.LogsTail, Lines: 10));

        Assert.IsTrue(result.Success);
        Assert.IsFalse(result.Output.Contains("SuperSecret123", StringComparison.Ordinal));
        Assert.IsFalse(result.Output.Contains("abcdef1234567890", StringComparison.Ordinal));
        Assert.IsFalse(result.Output.Contains("topsecret", StringComparison.Ordinal));
        Assert.IsFalse(result.Output.Contains("pgpass", StringComparison.Ordinal));
        Assert.IsTrue(result.Output.Contains("***", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task ExecuteAsync_Version_ReturnsConfiguredVersion()
    {
        var harness = new Harness(new AdminOperationsOptions { Version = "9.9.9-test" });

        var result = await harness.Service.ExecuteAsync(new AdminOperationInvocation(AdminOperationCatalog.Version));

        Assert.IsTrue(result.Success);
        Assert.AreEqual("9.9.9-test", result.Output);
    }

    [TestMethod]
    public async Task ExecuteAsync_ServiceStatus_CountsModulesByStatus()
    {
        var harness = new Harness();
        await harness.AddModuleAsync("dotnetcloud.files", "1.0.0", ModuleInstallStatus.Enabled);
        await harness.AddModuleAsync("dotnetcloud.notes", "1.4.0", ModuleInstallStatus.Disabled);
        await harness.AddModuleAsync("dotnetcloud.music", "0.9.1", ModuleInstallStatus.Failed);

        var result = await harness.Service.ExecuteAsync(new AdminOperationInvocation(AdminOperationCatalog.ServiceStatus));

        Assert.IsTrue(result.Success);
        StringAssert.Contains(result.Output, "modules installed: 3");
        StringAssert.Contains(result.Output, "modules enabled: 1");
        StringAssert.Contains(result.Output, "modules disabled: 1");
        StringAssert.Contains(result.Output, "modules other status: 1");
    }

    [TestMethod]
    public async Task ExecuteAsync_ServiceStatus_ReportsProcessUptimeNotMachineUptime()
    {
        var harness = new Harness();

        var result = await harness.Service.ExecuteAsync(new AdminOperationInvocation(AdminOperationCatalog.ServiceStatus));

        Assert.IsTrue(result.Success);
        var uptimeLine = result.Output
            .Split('\n')
            .Single(line => line.StartsWith("uptime: ", StringComparison.Ordinal));
        Assert.IsTrue(
            TimeSpan.TryParseExact(
                uptimeLine["uptime: ".Length..].Trim(),
                @"d\.hh\:mm\:ss",
                System.Globalization.CultureInfo.InvariantCulture,
                out var uptime),
            uptimeLine);

        var expected = DateTime.UtcNow - System.Diagnostics.Process.GetCurrentProcess().StartTime.ToUniversalTime();
        Assert.IsTrue(
            Math.Abs((uptime - expected).TotalSeconds) < 120,
            $"Reported uptime {uptime} does not match the core process uptime {expected}.");

        // Environment.TickCount64 (machine uptime) is hours or days away from the process uptime on
        // any machine that has been up for a while; the old value must not leak through.
        var machineUptime = TimeSpan.FromMilliseconds(Environment.TickCount64);
        if (machineUptime > expected + TimeSpan.FromMinutes(10))
        {
            Assert.IsTrue(
                uptime < machineUptime - TimeSpan.FromMinutes(5),
                $"Reported uptime {uptime} looks like the machine uptime {machineUptime}.");
        }
    }

    [TestMethod]
    public async Task ExecuteAsync_ModuleVerify_ManifestMatches_MapsVerified()
    {
        var modulesDirectory = Path.Combine(_tempDirectory, "modules");
        Directory.CreateDirectory(Path.Combine(modulesDirectory, "dotnetcloud.notes"));
        await File.WriteAllTextAsync(
            Path.Combine(modulesDirectory, "dotnetcloud.notes", "manifest.json"),
            """{ "manifestVersion": 2, "id": "dotnetcloud.notes", "version": "1.4.0", "capabilities": ["IAuditLogger"] }""");

        var harness = new Harness(new AdminOperationsOptions { ModulesDirectory = modulesDirectory });
        await harness.AddModuleAsync("dotnetcloud.notes", "1.4.0", ModuleInstallStatus.Enabled);

        var result = await harness.Service.ExecuteAsync(
            new AdminOperationInvocation(AdminOperationCatalog.ModuleVerify, ModuleId: "dotnetcloud.notes"));

        Assert.IsTrue(result.Success);
        StringAssert.Contains(result.Output, "result: verified");
    }

    [TestMethod]
    public async Task ExecuteAsync_ModuleVerify_VersionMismatch_Fails()
    {
        var modulesDirectory = Path.Combine(_tempDirectory, "modules");
        Directory.CreateDirectory(Path.Combine(modulesDirectory, "dotnetcloud.notes"));
        await File.WriteAllTextAsync(
            Path.Combine(modulesDirectory, "dotnetcloud.notes", "manifest.json"),
            """{ "manifestVersion": 2, "id": "dotnetcloud.notes", "version": "0.1.0" }""");

        var harness = new Harness(new AdminOperationsOptions { ModulesDirectory = modulesDirectory });
        await harness.AddModuleAsync("dotnetcloud.notes", "1.4.0", ModuleInstallStatus.Enabled);

        var result = await harness.Service.ExecuteAsync(
            new AdminOperationInvocation(AdminOperationCatalog.ModuleVerify, ModuleId: "dotnetcloud.notes"));

        Assert.IsFalse(result.Success);
        Assert.AreEqual(AdminOperationResult.Failed, result.ErrorCode);
        StringAssert.Contains(result.ErrorMessage, "does not match record");
    }

    [TestMethod]
    public async Task ExecuteAsync_ModuleVerify_MissingManifest_Fails()
    {
        var modulesDirectory = Path.Combine(_tempDirectory, "modules");
        Directory.CreateDirectory(modulesDirectory);
        var harness = new Harness(new AdminOperationsOptions { ModulesDirectory = modulesDirectory });
        await harness.AddModuleAsync("dotnetcloud.notes", "1.4.0", ModuleInstallStatus.Enabled);

        var result = await harness.Service.ExecuteAsync(
            new AdminOperationInvocation(AdminOperationCatalog.ModuleVerify, ModuleId: "dotnetcloud.notes"));

        Assert.IsFalse(result.Success);
        Assert.AreEqual(AdminOperationResult.Failed, result.ErrorCode);
        StringAssert.Contains(result.ErrorMessage, "Manifest not found");
    }

    [TestMethod]
    public void CapAndScrub_MultiMegabyteOutput_IsTruncatedToTheCap()
    {
        var huge = new string('x', 5 * 1024 * 1024);

        var capped = AdminOperationOutput.CapAndScrub(huge, 16_000);

        Assert.IsTrue(capped.Length < 16_300, "the cap bounds the returned text");
        StringAssert.Contains(capped, "[truncated " + (huge.Length - 16_000) + " chars]");
    }

    [TestMethod]
    public void Scrub_ConnectionStringAndTokens_AreReplaced()
    {
        var text = "Server=db;User Id=app;Password=Hunter2;Bearer eyJhbGciOiJIUzI1NiJ9.payload.sig token=abc123";

        var scrubbed = AdminOperationOutput.Scrub(text);

        Assert.IsFalse(scrubbed.Contains("Hunter2", StringComparison.Ordinal));
        Assert.IsFalse(scrubbed.Contains("eyJhbGciOiJIUzI1NiJ9", StringComparison.Ordinal));
        Assert.IsFalse(scrubbed.Contains("abc123", StringComparison.Ordinal));
    }

    private sealed class Harness
    {
        private readonly string _databaseName = Guid.CreateVersion7().ToString();
        private readonly IServiceProvider _provider;

        public Harness(AdminOperationsOptions? options = null)
        {
            var services = new ServiceCollection();
            services.AddScoped(_ => new CoreDbContext(
                new DbContextOptionsBuilder<CoreDbContext>()
                    .UseInMemoryDatabase(_databaseName)
                    .Options,
                new PostgreSqlNamingStrategy()));

            _provider = services.BuildServiceProvider();

            Service = new AdminOperationsService(
                _provider.GetRequiredService<IServiceScopeFactory>(),
                NullLogger<AdminOperationsService>.Instance,
                options ?? new AdminOperationsOptions { LogDirectory = TempLogDirectory });
        }

        // Every harness gets its own log directory under a temp path; tests that exercise logs.tail
        // pass an explicit LogDirectory.
        private static string TempLogDirectory => Path.Combine(Path.GetTempPath(), "dnc-admin-ops-logs-" + Guid.CreateVersion7().ToString("N"));

        public AdminOperationsService Service { get; }

        public async Task AddModuleAsync(
            string moduleId,
            string version,
            string status,
            IReadOnlyList<string>? grants = null)
        {
            using var scope = _provider.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<CoreDbContext>();

            var module = new InstalledModule
            {
                ModuleId = moduleId,
                Version = version,
                Status = status,
                IsRequired = RequiredModules.IsRequired(moduleId),
                InstalledAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow,
            };

            foreach (var grant in grants ?? [])
            {
                module.CapabilityGrants.Add(new ModuleCapabilityGrant
                {
                    ModuleId = moduleId,
                    CapabilityName = grant,
                    GrantedAt = DateTime.UtcNow,
                });
            }

            db.InstalledModules.Add(module);
            await db.SaveChangesAsync();
        }

        public async Task<string> ReadStatusAsync(string moduleId)
        {
            using var scope = _provider.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<CoreDbContext>();
            return await db.InstalledModules
                .AsNoTracking()
                .Where(module => module.ModuleId == moduleId)
                .Select(module => module.Status)
                .SingleAsync();
        }
    }
}
