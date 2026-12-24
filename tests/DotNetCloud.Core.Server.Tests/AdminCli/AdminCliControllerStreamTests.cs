using System.Security.Claims;
using System.Text;
using DotNetCloud.Core.Capabilities;
using DotNetCloud.Core.Data.Context;
using DotNetCloud.Core.Data.Naming;
using DotNetCloud.Core.Server.AdminCli;
using DotNetCloud.Core.Server.Controllers;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace DotNetCloud.Core.Server.Tests.AdminCli;

[TestClass]
public sealed class AdminCliControllerStreamTests
{
    private sealed class Harness : IDisposable
    {
        public required AdminCliOptions Options { get; init; }
        public required AdminCliSessionManager Manager { get; init; }
        public required AdminCliConfirmationService Confirmations { get; init; }
        public required AdminCliHistoryService History { get; init; }
        public required IAuditLogger Audit { get; init; }
        public required ServiceProvider Provider { get; init; }
        public required string TempDir { get; init; }

        public AdminCliController CreateController(Guid userId, MemoryStream? body = null)
        {
            var controller = new AdminCliController(
                Options, Manager, Confirmations, History, Audit, NullLogger<AdminCliController>.Instance);
            var context = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity(
                    [new Claim("sub", userId.ToString()), new Claim("role", "admin")], "Test"))
            };
            context.Response.Body = body ?? new MemoryStream();
            controller.ControllerContext = new ControllerContext { HttpContext = context };
            return controller;
        }

        public void Dispose()
        {
            Manager.ShutdownAsync().GetAwaiter().GetResult();
            Provider.Dispose();
            try
            {
                Directory.Delete(TempDir, recursive: true);
            }
            catch
            {
                // Best effort.
            }
        }
    }

    private static Harness CreateHarness(string script, AdminCliOptions? options = null)
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Inconclusive("POSIX shell script fixture is Unix-specific.");
            return null!;
        }

        var dir = Path.Combine(Path.GetTempPath(), "dncc-stream-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var scriptPath = Path.Combine(dir, "child.sh");
        File.WriteAllText(scriptPath, "#!/bin/sh\n" + script);
        File.SetUnixFileMode(scriptPath, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

        options ??= new AdminCliOptions();
        options.CliPath = scriptPath;
        options.AllowedPathRoots.Add(dir);
        options.OutputLogDirectory = Path.Combine(dir, "logs");

        var dbName = "dncc-stream-" + Guid.NewGuid().ToString("N");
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
        var scopeFactory = provider.GetRequiredService<IServiceScopeFactory>();

        var confirmations = new AdminCliConfirmationService();
        var manager = new AdminCliSessionManager(
            options, confirmations, scopeFactory, new AdminCliOutputLog(options),
            NullLogger<AdminCliSessionManager>.Instance);

        using var scope = provider.CreateScope();
        var history = scope.ServiceProvider.GetRequiredService<AdminCliHistoryService>();

        return new Harness
        {
            Options = options,
            Manager = manager,
            Confirmations = confirmations,
            History = history,
            Audit = audit.Object,
            Provider = provider,
            TempDir = dir
        };
    }

    [TestMethod]
    public async Task StreamSessionAsync_ReplaysOutputAndExitedEvent()
    {
        var harness = CreateHarness("echo stream-hello\nexit 0\n");
        try
        {
            var owner = Guid.NewGuid();
            var controller = harness.CreateController(owner);
            var start = await controller.StartSessionAsync(
                new AdminCliStartRequest { Command = "module list" }, CancellationToken.None);
            Assert.IsInstanceOfType<OkObjectResult>(start);
            var sessionId = harness.Manager.GetCurrent(owner)!.SessionId;

            using var body = new MemoryStream();
            var streamController = harness.CreateController(owner, body);
            var result = await streamController.StreamSessionAsync(sessionId, 0);

            Assert.IsInstanceOfType<EmptyResult>(result);
            var text = Encoding.UTF8.GetString(body.ToArray());
            Assert.IsTrue(text.Contains("data:"), "Expected SSE data frames.");
            Assert.IsTrue(text.Contains("stream-hello"), "Expected replayed output.");
            Assert.IsTrue(text.Contains("\"type\":\"exited\""), "Expected exited event.");
        }
        finally
        {
            harness.Dispose();
        }
    }

    [TestMethod]
    public async Task StreamSessionAsync_WrongOwner_ReturnsNotFound()
    {
        var harness = CreateHarness("echo hi\nexit 0\n");
        try
        {
            var owner = Guid.NewGuid();
            var controller = harness.CreateController(owner);
            await controller.StartSessionAsync(
                new AdminCliStartRequest { Command = "module list" }, CancellationToken.None);
            var sessionId = harness.Manager.GetCurrent(owner)!.SessionId;

            var other = harness.CreateController(Guid.NewGuid());
            var result = await other.StreamSessionAsync(sessionId, 0);

            Assert.IsInstanceOfType<NotFoundObjectResult>(result);
        }
        finally
        {
            harness.Dispose();
        }
    }

    [TestMethod]
    public async Task GetEventsAfter_RingBufferTrimmed_EmitsGapMarker()
    {
        var script = "i=0\nwhile [ $i -lt 200 ]; do echo \"line-$i-xxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxx\"; i=$((i+1)); done\n";
        var harness = CreateHarness(script, new AdminCliOptions { OutputRingBufferBytes = 4096 });
        try
        {
            var owner = Guid.NewGuid();
            var controller = harness.CreateController(owner);
            await controller.StartSessionAsync(
                new AdminCliStartRequest { Command = "module list" }, CancellationToken.None);
            var sessionId = harness.Manager.GetCurrent(owner)!.SessionId;

            AdminCliSessionSummary? summary = null;
            for (var i = 0; i < 100; i++)
            {
                summary = harness.Manager.GetCurrent(owner);
                if (summary?.State == "exited")
                {
                    break;
                }

                await Task.Delay(50);
            }

            Assert.IsNotNull(summary);
            var events = harness.Manager.GetEventsAfter(sessionId, 0);
            Assert.IsTrue(events.Count > 1);
            Assert.IsTrue(events[0].Json.Contains("earlier output trimmed"),
                "Expected a synthetic gap marker when old events were evicted.");
            Assert.IsTrue(events[0].Seq < events[1].Seq);
        }
        finally
        {
            harness.Dispose();
        }
    }
}
