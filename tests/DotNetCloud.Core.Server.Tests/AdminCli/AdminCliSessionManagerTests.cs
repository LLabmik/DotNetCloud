using DotNetCloud.Core.Capabilities;
using DotNetCloud.Core.Data.Context;
using DotNetCloud.Core.Data.Naming;
using DotNetCloud.Core.Server.AdminCli;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace DotNetCloud.Core.Server.Tests.AdminCli;

[TestClass]
public sealed class AdminCliSessionManagerTests
{
    private static string CreateScript(string body)
    {
        var path = Path.Combine(Path.GetTempPath(), "dncc-script-" + Guid.NewGuid().ToString("N") + ".sh");
        File.WriteAllText(path, "#!/bin/sh\n" + body);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        return path;
    }

    private static (AdminCliSessionManager Manager, Mock<IAuditLogger> Audit, ServiceProvider Provider, string Dir) CreateManager(string script, AdminCliOptions options)
    {
        var dir = Path.Combine(Path.GetTempPath(), "dncc-manager-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        options.CliPath = script;
        options.OutputLogDirectory = Path.Combine(dir, "logs");
        options.AllowedPathRoots.Add(dir);

        var dbName = "dncc-manager-" + Guid.NewGuid().ToString("N");
        var audit = new Mock<IAuditLogger>();
        audit.Setup(a => a.LogAsync(It.IsAny<AuditEntry>(), It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(options);
        services.AddSingleton(audit.Object);
        services.AddScoped<AdminCliHistoryService>();
        services.AddScoped(_ => new CoreDbContext(
            new DbContextOptionsBuilder<CoreDbContext>().UseInMemoryDatabase(dbName).Options,
            new PostgreSqlNamingStrategy()));
        var provider = services.BuildServiceProvider();

        var manager = new AdminCliSessionManager(
            options,
            new AdminCliConfirmationService(),
            provider.GetRequiredService<IServiceScopeFactory>(),
            new AdminCliOutputLog(options),
            NullLogger<AdminCliSessionManager>.Instance);
        return (manager, audit, provider, dir);
    }

    [TestMethod]
    public async Task StartAsync_DisabledFeature_IsRejected()
    {
        var options = new AdminCliOptions { Enabled = false };
        var manager = new AdminCliSessionManager(
            options,
            new AdminCliConfirmationService(),
            new ServiceCollection().BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(),
            new AdminCliOutputLog(options),
            NullLogger<AdminCliSessionManager>.Instance);
        var parsed = new AdminCliCommandPolicy(options, AppContext.BaseDirectory).Parse("version");

        var result = await manager.StartAsync(Guid.NewGuid(), ["admin"], parsed, null);

        Assert.IsFalse(result.Success);
        Assert.AreEqual("DISABLED", result.ErrorCode);
    }

    [TestMethod]
    public async Task StartAsync_InteractiveCommand_StreamsOutputAndAcceptsInput()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Inconclusive("POSIX shell script fixture is Unix-specific.");
            return;
        }

        var script = CreateScript("echo hello-dncc\nread line\necho got-$line\nexit 0\n");
        var options = new AdminCliOptions { HistoryMaxEntries = 5, IdleTimeoutMinutes = 5 };
        var (manager, audit, provider, dir) = CreateManager(script, options);
        try
        {
            var userId = Guid.NewGuid();
            var parsed = new AdminCliCommandPolicy(options, AppContext.BaseDirectory).Parse("module list");
            var start = await manager.StartAsync(userId, ["admin"], parsed, null);
            Assert.IsTrue(start.Success, start.ErrorMessage);
            var sessionId = start.Session!.SessionId;

            // Wait for the prompt/waiting state and the greeting output.
            string? output = null;
            for (var i = 0; i < 100 && output is null; i++)
            {
                var events = manager.GetEventsAfter(sessionId, 0);
                output = events.Select(e => e.Json).FirstOrDefault(j => j.Contains("hello-dncc"));
                if (output is null)
                {
                    await Task.Delay(50);
                }
            }

            Assert.IsNotNull(output, "Expected greeting output from the child process.");

            var input = await manager.SendInputAsync(userId, sessionId, "world");
            Assert.IsTrue(input.Success, input.Error);

            AdminCliSessionSummary? summary = null;
            for (var i = 0; i < 100; i++)
            {
                summary = manager.GetCurrent(userId);
                if (summary?.State == "exited")
                {
                    break;
                }

                await Task.Delay(50);
            }

            Assert.IsNotNull(summary);
            Assert.AreEqual("exited", summary!.State);
            Assert.AreEqual(0, summary.ExitCode);

            var allJson = string.Join("\n", manager.GetEventsAfter(sessionId, 0).Select(e => e.Json));
            Assert.IsTrue(allJson.Contains("got-world"), "Expected echoed input in session output.");
            Assert.IsTrue(allJson.Contains("\"type\":\"exited\""));

            using var scope = provider.CreateScope();
            var history = scope.ServiceProvider.GetRequiredService<AdminCliHistoryService>();
            var entries = await history.ListAsync(userId, 10);
            Assert.AreEqual(1, entries.Count);
            Assert.AreEqual("Completed", entries[0].Status);
            Assert.AreEqual(0, entries[0].ExitCode);

            audit.Verify(a => a.LogAsync(
                It.Is<AuditEntry>(e => e.Action == AuditAction.AdminCliCommand),
                It.IsAny<CancellationToken>()), Times.AtLeast(2));
        }
        finally
        {
            await manager.ShutdownAsync();
            provider.Dispose();
            Directory.Delete(dir, recursive: true);
            File.Delete(script);
        }
    }

    [TestMethod]
    public async Task StartAsync_WhileRunning_IsRejectedAndCancelStopsProcess()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Inconclusive("POSIX shell script fixture is Unix-specific.");
            return;
        }

        var script = CreateScript("echo started\nsleep 30\n");
        var options = new AdminCliOptions();
        var (manager, _, provider, dir) = CreateManager(script, options);
        try
        {
            var userId = Guid.NewGuid();
            var parsed = new AdminCliCommandPolicy(options, AppContext.BaseDirectory).Parse("module list");
            var start = await manager.StartAsync(userId, ["admin"], parsed, null);
            Assert.IsTrue(start.Success, start.ErrorMessage);

            var second = await manager.StartAsync(userId, ["admin"], parsed, null);
            Assert.IsFalse(second.Success);
            Assert.AreEqual("SESSION_ACTIVE", second.ErrorCode);

            var cancel = await manager.CancelAsync(userId, start.Session!.SessionId);
            Assert.IsTrue(cancel.Success);

            AdminCliSessionSummary? summary = null;
            for (var i = 0; i < 150; i++)
            {
                summary = manager.GetCurrent(userId);
                if (summary?.State == "exited")
                {
                    break;
                }

                await Task.Delay(50);
            }

            Assert.IsNotNull(summary);
            Assert.AreEqual("exited", summary!.State);
        }
        finally
        {
            await manager.ShutdownAsync();
            provider.Dispose();
            Directory.Delete(dir, recursive: true);
            File.Delete(script);
        }
    }

    [TestMethod]
    public async Task SendInputAsync_WrongUser_IsRejected()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Inconclusive("POSIX shell script fixture is Unix-specific.");
            return;
        }

        var script = CreateScript("read line\nexit 0\n");
        var options = new AdminCliOptions();
        var (manager, _, provider, dir) = CreateManager(script, options);
        try
        {
            var owner = Guid.NewGuid();
            var parsed = new AdminCliCommandPolicy(options, AppContext.BaseDirectory).Parse("module list");
            var start = await manager.StartAsync(owner, ["admin"], parsed, null);
            Assert.IsTrue(start.Success, start.ErrorMessage);

            var result = await manager.SendInputAsync(Guid.NewGuid(), start.Session!.SessionId, "nope");
            Assert.IsFalse(result.Success);
        }
        finally
        {
            await manager.ShutdownAsync();
            provider.Dispose();
            Directory.Delete(dir, recursive: true);
            File.Delete(script);
        }
    }

    [TestMethod]
    public async Task RegisterReader_TwoReaders_AreIndependent()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Inconclusive("POSIX shell script fixture is Unix-specific.");
            return;
        }

        var script = CreateScript("sleep 5\n");
        var options = new AdminCliOptions();
        var (manager, _, provider, dir) = CreateManager(script, options);
        try
        {
            var userId = Guid.NewGuid();
            var parsed = new AdminCliCommandPolicy(options, AppContext.BaseDirectory).Parse("module list");
            var start = await manager.StartAsync(userId, ["admin"], parsed, null);
            Assert.IsTrue(start.Success, start.ErrorMessage);

            var sessionId = start.Session!.SessionId;
            using var first = manager.RegisterReader(sessionId, CancellationToken.None);
            using var second = manager.RegisterReader(sessionId, CancellationToken.None);

            first.Cancel();

            Assert.IsFalse(second.Token.IsCancellationRequested,
                "Cancelling one SSE reader must not cancel another reader (e.g. a second browser tab).");
        }
        finally
        {
            await manager.ShutdownAsync();
            provider.Dispose();
            Directory.Delete(dir, recursive: true);
            File.Delete(script);
        }
    }
}
