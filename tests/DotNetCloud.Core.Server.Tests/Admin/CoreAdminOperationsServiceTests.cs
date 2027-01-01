using DotNetCloud.Core.Authorization;
using DotNetCloud.Core.Capabilities;
using DotNetCloud.Core.Data.Context;
using DotNetCloud.Core.Data.Entities.Identity;
using DotNetCloud.Core.Data.Naming;
using DotNetCloud.Core.Server.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using AuditAction = DotNetCloud.Core.Capabilities.AuditAction;
using AuditEntry = DotNetCloud.Core.Capabilities.AuditEntry;

namespace DotNetCloud.Core.Server.Tests.Admin;

/// <summary>
/// Tests for the core-side <see cref="IAdminOperations"/> gate: the acting user's Administrator
/// role is checked per call, refusals are audited, and executions are audited.
/// </summary>
[TestClass]
public class CoreAdminOperationsServiceTests
{
    private const string AdminUserIdText = "0195f8f0-0000-7000-8000-000000000001";

    private static readonly Guid AdminUserId = Guid.Parse(AdminUserIdText);

    private Mock<UserManager<ApplicationUser>> _userManager = null!;
    private Mock<IAuditLogger> _auditLogger = null!;
    private List<AuditEntry> _auditEntries = null!;
    private CoreAdminOperationsService _service = null!;

    [TestInitialize]
    public void Setup()
    {
        var store = new Mock<IUserStore<ApplicationUser>>();
        _userManager = new Mock<UserManager<ApplicationUser>>(
            store.Object, null!, null!, null!, null!, null!, null!, null!, null!);
        _userManager
            .Setup(m => m.FindByIdAsync(AdminUserIdText))
            .ReturnsAsync(new ApplicationUser
            {
                Id = AdminUserId,
                UserName = "admin",
                DisplayName = "Admin",
                IsActive = true
            });
        _userManager
            .Setup(m => m.GetRolesAsync(It.IsAny<ApplicationUser>()))
            .ReturnsAsync(new List<string> { "User" });

        _auditEntries = [];
        _auditLogger = new Mock<IAuditLogger>();
        _auditLogger
            .Setup(a => a.LogAsync(It.IsAny<AuditEntry>(), It.IsAny<CancellationToken>()))
            .Callback<AuditEntry, CancellationToken>((entry, _) => _auditEntries.Add(entry))
            .Returns(Task.CompletedTask);

        var services = new ServiceCollection();
        services.AddSingleton(_userManager.Object);
        services.AddSingleton(_auditLogger.Object);
        services.AddScoped(_ =>
        {
            var options = new DbContextOptionsBuilder<CoreDbContext>()
                .UseInMemoryDatabase(Guid.CreateVersion7().ToString())
                .Options;
            return new CoreDbContext(options, new PostgreSqlNamingStrategy());
        });
        var provider = services.BuildServiceProvider();

        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Database:Provider"] = "SqlServer"
            })
            .Build();

        _service = new CoreAdminOperationsService(
            provider.GetRequiredService<IServiceScopeFactory>(),
            configuration,
            NullLogger<CoreAdminOperationsService>.Instance);
    }

    [TestMethod]
    public async Task ExecuteAsync_EmptyActingUser_IsForbiddenAndAudited()
    {
        var result = await _service.ExecuteAsync(
            Guid.Empty,
            new AdminOperationRequest { Operation = AdminOperationNames.ModuleList });

        Assert.AreEqual(AdminOperationStatus.Forbidden, result.Status);
        Assert.AreEqual(1, _auditEntries.Count);
        Assert.AreEqual(AuditAction.AdminOperationDenied, _auditEntries[0].Action);
        _userManager.Verify(m => m.FindByIdAsync(It.IsAny<string>()), Times.Never);
    }

    [TestMethod]
    public async Task ExecuteAsync_NonAdministrator_IsForbiddenAndAudited()
    {
        var result = await _service.ExecuteAsync(
            AdminUserId,
            new AdminOperationRequest
            {
                Operation = AdminOperationNames.ModuleRestart,
                ModuleId = "dotnetcloud.files",
                ConversationId = Guid.CreateVersion7()
            });

        Assert.AreEqual(AdminOperationStatus.Forbidden, result.Status);
        Assert.AreEqual(1, _auditEntries.Count);
        Assert.AreEqual(AuditAction.AdminOperationDenied, _auditEntries[0].Action);
        CollectionAssert.DoesNotContain(
            _auditEntries[0].Caller.Roles.ToList(),
            SystemRoleNames.Administrator,
            "a denied non-administrator must not be audited as an Administrator");
        var description = _auditEntries[0].Description;
        StringAssert.Contains(description, "operation=module.restart");
        StringAssert.Contains(description, "module=dotnetcloud.files");
        StringAssert.Contains(description, "outcome=Forbidden");
    }

    [TestMethod]
    public async Task ExecuteAsync_UnknownOperation_ByAdministrator_IsRefusedAndAudited()
    {
        _userManager
            .Setup(m => m.GetRolesAsync(It.IsAny<ApplicationUser>()))
            .ReturnsAsync(new List<string> { SystemRoleNames.Administrator });

        var result = await _service.ExecuteAsync(
            AdminUserId,
            new AdminOperationRequest { Operation = "shell.exec", ModuleId = null });

        Assert.AreEqual(AdminOperationStatus.Refused, result.Status);
        Assert.AreEqual(1, _auditEntries.Count);
        Assert.AreEqual(AuditAction.AdminOperationDenied, _auditEntries[0].Action);
        var description = _auditEntries[0].Description;
        StringAssert.Contains(description, "operation=(unknown)");
    }

    [TestMethod]
    public async Task ExecuteAsync_ReadOnlyVersion_ByAdministrator_SucceedsAndAudited()
    {
        _userManager
            .Setup(m => m.GetRolesAsync(It.IsAny<ApplicationUser>()))
            .ReturnsAsync(new List<string> { SystemRoleNames.Administrator });

        var result = await _service.ExecuteAsync(
            AdminUserId,
            new AdminOperationRequest { Operation = AdminOperationNames.Version });

        Assert.AreEqual(AdminOperationStatus.Succeeded, result.Status);
        Assert.IsFalse(string.IsNullOrWhiteSpace(result.Output));
        Assert.AreEqual(1, _auditEntries.Count);
        Assert.AreEqual(AuditAction.AdminOperationExecuted, _auditEntries[0].Action);
        StringAssert.Contains(_auditEntries[0].Description, "operation=version");
    }

    [TestMethod]
    public async Task ExecuteAsync_ExecutionThrows_UnlistedOperationWithLineBreak_DoesNotWriteLineBreaksToLog()
    {
        _userManager
            .Setup(m => m.GetRolesAsync(It.IsAny<ApplicationUser>()))
            .ReturnsAsync(new List<string> { SystemRoleNames.Administrator });

        var services = new ServiceCollection();
        services.AddSingleton(_userManager.Object);
        services.AddSingleton(_auditLogger.Object);
        // Resolution of the database context fails, forcing the execution catch path.
        services.AddScoped<CoreDbContext>(_ => throw new InvalidOperationException("boom"));
        var provider = services.BuildServiceProvider();

        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Database:Provider"] = "SqlServer"
            })
            .Build();

        var logger = new CapturingLogger<CoreAdminOperationsService>();
        var service = new CoreAdminOperationsService(
            provider.GetRequiredService<IServiceScopeFactory>(),
            configuration,
            logger);

        var result = await service.ExecuteAsync(
            AdminUserId,
            new AdminOperationRequest { Operation = "evil\r\nforged line" });

        Assert.AreEqual(AdminOperationStatus.Failed, result.Status);
        Assert.IsTrue(
            logger.Messages.Any(m => m.Contains("Administration operation (unknown) failed", StringComparison.Ordinal)),
            "the operation name should be logged: " + string.Join(" | ", logger.Messages));
        Assert.IsFalse(logger.Messages.Any(m => m.Contains('\r') || m.Contains('\n')));
    }

    private sealed class CapturingLogger<T> : ILogger<T>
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
