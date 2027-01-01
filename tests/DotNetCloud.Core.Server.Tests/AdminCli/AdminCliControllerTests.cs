using System.Reflection;
using System.Security.Claims;
using System.Text.Json;
using DotNetCloud.Core.Auth.Authorization;
using DotNetCloud.Core.Capabilities;
using DotNetCloud.Core.Data.Context;
using DotNetCloud.Core.Data.Naming;
using DotNetCloud.Core.Server.AdminCli;
using DotNetCloud.Core.Server.Controllers;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace DotNetCloud.Core.Server.Tests.AdminCli;

[TestClass]
public sealed class AdminCliControllerTests
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private static CoreDbContext CreateContext(string name) =>
        new(new DbContextOptionsBuilder<CoreDbContext>().UseInMemoryDatabase(name).Options,
            new PostgreSqlNamingStrategy());

    private static AdminCliController CreateController(
        AdminCliOptions options,
        out Mock<IAuditLogger> audit,
        Guid? userId = null)
    {
        var db = CreateContext("dncc-controller-" + Guid.NewGuid().ToString("N"));
        var history = new AdminCliHistoryService(db, NullLogger<AdminCliHistoryService>.Instance);
        var confirmations = new AdminCliConfirmationService();
        var scopeFactory = new ServiceCollection().BuildServiceProvider().GetRequiredService<IServiceScopeFactory>();
        var outputLog = new AdminCliOutputLog(options);
        var manager = new AdminCliSessionManager(
            options, confirmations, scopeFactory, outputLog, NullLogger<AdminCliSessionManager>.Instance);
        audit = new Mock<IAuditLogger>();
        audit.Setup(a => a.LogAsync(It.IsAny<AuditEntry>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var controller = new AdminCliController(
            options, manager, confirmations, history, audit.Object, NullLogger<AdminCliController>.Instance);

        var id = userId ?? Guid.NewGuid();
        var principal = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim("sub", id.ToString()),
            new Claim("role", "admin")
        ], "Test"));

        controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext { User = principal }
        };
        return controller;
    }

    [TestMethod]
    public void Controller_RequiresAdminPolicy()
    {
        var authorize = typeof(AdminCliController).GetCustomAttribute<AuthorizeAttribute>();

        Assert.IsNotNull(authorize);
        Assert.AreEqual(AuthorizationPolicies.RequireAdmin, authorize!.Policy);
    }

    [TestMethod]
    public void GetCatalog_WhenDisabled_ReturnsNotFound()
    {
        var controller = CreateController(new AdminCliOptions { Enabled = false }, out _);

        var result = controller.GetCatalog();

        Assert.IsInstanceOfType<NotFoundObjectResult>(result);
    }

    [TestMethod]
    public void GetCatalog_Enabled_ReturnsCommandsAndUnavailableReason()
    {
        var controller = CreateController(new AdminCliOptions
        {
            Enabled = true,
            CliPath = Path.Combine(Path.GetTempPath(), "missing-dncc-" + Guid.NewGuid().ToString("N"))
        }, out _);

        var ok = controller.GetCatalog() as OkObjectResult;
        Assert.IsNotNull(ok);

        using var document = JsonDocument.Parse(JsonSerializer.Serialize(ok!.Value, JsonOptions));
        var data = document.RootElement.GetProperty("data");
        Assert.IsTrue(data.GetProperty("enabled").GetBoolean());
        Assert.IsFalse(data.GetProperty("available").GetBoolean());
        Assert.IsTrue(data.GetProperty("commands").GetArrayLength() > 10);
    }

    [TestMethod]
    public async Task ConfirmAsync_DestructiveCommand_IssuesToken()
    {
        var controller = CreateController(new AdminCliOptions { Enabled = true }, out _);

        var result = await controller.ConfirmAsync(
            new AdminCliConfirmRequest { Command = "module uninstall dotnetcloud.example" },
            CancellationToken.None);

        var ok = result as OkObjectResult;
        Assert.IsNotNull(ok);
        using var document = JsonDocument.Parse(JsonSerializer.Serialize(ok!.Value, JsonOptions));
        var token = document.RootElement.GetProperty("data").GetProperty("token").GetString();
        Assert.IsFalse(string.IsNullOrWhiteSpace(token));
    }

    [TestMethod]
    public async Task ConfirmAsync_ReadOnlyCommand_IsRejected()
    {
        var controller = CreateController(new AdminCliOptions { Enabled = true }, out _);

        var result = await controller.ConfirmAsync(
            new AdminCliConfirmRequest { Command = "version" },
            CancellationToken.None);

        Assert.IsInstanceOfType<BadRequestObjectResult>(result);
    }

    [TestMethod]
    public async Task StartSessionAsync_InvalidCommand_ReturnsBadRequestAndAudits()
    {
        var controller = CreateController(new AdminCliOptions { Enabled = true }, out var audit);

        var result = await controller.StartSessionAsync(
            new AdminCliStartRequest { Command = "rm -rf /" },
            CancellationToken.None);

        Assert.IsInstanceOfType<BadRequestObjectResult>(result);
        audit.Verify(a => a.LogAsync(
            It.Is<AuditEntry>(e => e.Action == AuditAction.AdminCliCommand
                && e.Description != null
                && e.Description.Contains("rejected")),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    private static string CreateFakeCliFile()
    {
        var path = Path.Combine(Path.GetTempPath(), "dncc-fake-cli-" + Guid.NewGuid().ToString("N"));
        File.WriteAllText(path, "#!/bin/sh\nexit 0\n");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        return path;
    }

    [TestMethod]
    public async Task StartSessionAsync_DestructiveWithoutToken_ReturnsConfirmationRequired()
    {
        var cliPath = CreateFakeCliFile();
        try
        {
            var controller = CreateController(new AdminCliOptions
            {
                Enabled = true,
                CliPath = cliPath
            }, out _);

            var result = await controller.StartSessionAsync(
                new AdminCliStartRequest { Command = "module uninstall dotnetcloud.example" },
                CancellationToken.None);

            var bad = result as BadRequestObjectResult;
            Assert.IsNotNull(bad);
            using var document = JsonDocument.Parse(JsonSerializer.Serialize(bad!.Value, JsonOptions));
            Assert.AreEqual("CONFIRMATION_REQUIRED", document.RootElement.GetProperty("error").GetProperty("code").GetString());
        }
        finally
        {
            File.Delete(cliPath);
        }
    }

    [TestMethod]
    public async Task StartSessionAsync_CliUnavailable_ReturnsBadRequestWithCode()
    {
        var controller = CreateController(new AdminCliOptions
        {
            Enabled = true,
            CliPath = Path.Combine(Path.GetTempPath(), "missing-dncc-" + Guid.NewGuid().ToString("N"))
        }, out _);

        var result = await controller.StartSessionAsync(
            new AdminCliStartRequest { Command = "version" },
            CancellationToken.None);

        var bad = result as BadRequestObjectResult;
        Assert.IsNotNull(bad);
        using var document = JsonDocument.Parse(JsonSerializer.Serialize(bad!.Value, JsonOptions));
        Assert.AreEqual("CLI_UNAVAILABLE", document.RootElement.GetProperty("error").GetProperty("code").GetString());
    }
}
