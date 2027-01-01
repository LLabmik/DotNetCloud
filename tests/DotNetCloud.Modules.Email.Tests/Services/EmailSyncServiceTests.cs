using DotNetCloud.Modules.Email.Data;
using DotNetCloud.Modules.Email.Data.Services;
using DotNetCloud.Modules.Email.Models;
using DotNetCloud.Modules.Email.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace DotNetCloud.Modules.Email.Tests.Services;

/// <summary>
/// Tests for <see cref="EmailSyncService"/> — the sync work the core now drives.
/// </summary>
/// <remarks>
/// The module used to sweep every enabled account on its own timer. These tests pin the two
/// properties that replaced it: a sync is only performed for the account's own owner, and the
/// module reports which accounts are due so the core can vouch for each user itself.
/// </remarks>
[TestClass]
public class EmailSyncServiceTests
{
    private static readonly DateTime OldSync = DateTime.UtcNow.AddHours(-2);

    private static (EmailSyncService Service, ServiceProvider Provider) CreateService(
        string dbName,
        IEmailProvider? provider = null,
        ILogger<EmailSyncService>? logger = null,
        IIdleWatchRegistry? idleWatcher = null)
    {
        var services = new ServiceCollection();
        services.AddDbContext<EmailDbContext>(o => o.UseInMemoryDatabase(dbName));
        services.AddSingleton(provider ?? Mock.Of<IEmailProvider>());

        var serviceProvider = services.BuildServiceProvider();

        var service = new EmailSyncService(
            serviceProvider.GetRequiredService<IServiceScopeFactory>(),
            logger ?? NullLogger<EmailSyncService>.Instance,
            idleWatcher: idleWatcher);

        return (service, serviceProvider);
    }

    private sealed class FakeIdleRegistry : IIdleWatchRegistry
    {
        public HashSet<Guid> Watching { get; } = [];

        public HashSet<Guid> Pending { get; } = [];

        public bool IsWatching(Guid accountId) => Watching.Contains(accountId);

        public bool ConsumePending(Guid accountId) => Pending.Remove(accountId);

        public void ClearPending(Guid accountId) => Pending.Remove(accountId);
    }

    private static EmailAccount CreateAccount(
        Guid ownerId,
        bool enabled = true,
        bool deleted = false,
        DateTime? updatedAt = null) => new()
        {
            OwnerId = ownerId,
            ProviderType = EmailProviderType.ImapSmtp,
            DisplayName = "Work",
            EmailAddress = "user@example.com",
            IsEnabled = enabled,
            IsDeleted = deleted,
            UpdatedAt = updatedAt ?? OldSync
        };

    private static async Task SeedAsync(string dbName, params EmailAccount[] accounts)
    {
        var options = new DbContextOptionsBuilder<EmailDbContext>()
            .UseInMemoryDatabase(dbName)
            .Options;

        await using var db = new EmailDbContext(options);
        db.EmailAccounts.AddRange(accounts);
        await db.SaveChangesAsync();
    }

    [TestMethod]
    public async Task SyncAccountAsync_AccountBelongsToAnotherUser_ReturnsFalseAndDoesNotSync()
    {
        var dbName = Guid.CreateVersion7().ToString();
        var ownerId = Guid.CreateVersion7();
        var otherUserId = Guid.CreateVersion7();
        var account = CreateAccount(ownerId);
        await SeedAsync(dbName, account);

        var provider = new Mock<IEmailProvider>();
        provider.SetupGet(p => p.ProviderType).Returns(EmailProviderType.ImapSmtp);

        var (service, services) = CreateService(dbName, provider.Object);
        await using (services)
        {
            var synced = await service.SyncAccountAsync(account.Id, otherUserId);

            Assert.IsFalse(synced);
            provider.Verify(
                p => p.ListMailboxesAsync(It.IsAny<EmailAccount>(), It.IsAny<CancellationToken>()),
                Times.Never);
        }
    }

    [TestMethod]
    public async Task SyncAccountAsync_EmptyUserId_ReturnsFalse()
    {
        var dbName = Guid.CreateVersion7().ToString();
        var account = CreateAccount(Guid.CreateVersion7());
        await SeedAsync(dbName, account);

        var (service, services) = CreateService(dbName);
        await using (services)
        {
            Assert.IsFalse(await service.SyncAccountAsync(account.Id, Guid.Empty));
        }
    }

    [TestMethod]
    public async Task SyncAccountAsync_OwnersAccount_SyncsAndReturnsTrue()
    {
        var dbName = Guid.CreateVersion7().ToString();
        var ownerId = Guid.CreateVersion7();
        var account = CreateAccount(ownerId);
        await SeedAsync(dbName, account);

        var provider = new Mock<IEmailProvider>();
        provider.SetupGet(p => p.ProviderType).Returns(EmailProviderType.ImapSmtp);
        provider
            .Setup(p => p.ListMailboxesAsync(It.IsAny<EmailAccount>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Array.Empty<EmailMailbox>());

        var (service, services) = CreateService(dbName, provider.Object);
        await using (services)
        {
            var synced = await service.SyncAccountAsync(account.Id, ownerId);

            Assert.IsTrue(synced);
            provider.Verify(
                p => p.ListMailboxesAsync(
                    It.Is<EmailAccount>(a => a.Id == account.Id), It.IsAny<CancellationToken>()),
                Times.Once);

            var status = await service.GetSyncStatusAsync(account.Id);
            Assert.IsNotNull(status);
            Assert.AreEqual("Completed", status.Status);
        }
    }

    [TestMethod]
    public async Task ListSyncCandidatesAsync_ReturnsOnlyEnabledNonDeletedDueAccounts()
    {
        var dbName = Guid.CreateVersion7().ToString();

        var due = CreateAccount(Guid.CreateVersion7());
        var recentlySynced = CreateAccount(Guid.CreateVersion7(), updatedAt: DateTime.UtcNow);
        var disabled = CreateAccount(Guid.CreateVersion7(), enabled: false);
        var deleted = CreateAccount(Guid.CreateVersion7(), deleted: true);

        await SeedAsync(dbName, due, recentlySynced, disabled, deleted);

        var (service, services) = CreateService(dbName);
        await using (services)
        {
            var candidates = await service.ListSyncCandidatesAsync(TimeSpan.FromMinutes(5));

            Assert.AreEqual(1, candidates.Count);
            Assert.AreEqual(due.Id, candidates[0].AccountId);
            Assert.AreEqual(due.OwnerId, candidates[0].UserId);
        }
    }

    [TestMethod]
    public async Task ListSyncCandidatesAsync_IdleWatchedFreshAccount_IsNotPolled()
    {
        var dbName = Guid.CreateVersion7().ToString();
        var account = CreateAccount(Guid.CreateVersion7(), updatedAt: DateTime.UtcNow);
        await SeedAsync(dbName, account);

        var idle = new FakeIdleRegistry();
        idle.Watching.Add(account.Id);

        var (service, services) = CreateService(dbName, idleWatcher: idle);
        await using (services)
        {
            var candidates = await service.ListSyncCandidatesAsync(TimeSpan.FromSeconds(30));

            Assert.AreEqual(0, candidates.Count, "an account pushed over IDLE must not be polled");
        }
    }

    [TestMethod]
    public async Task ListSyncCandidatesAsync_IdleWatchedPendingNotification_IsReportedAndConsumed()
    {
        var dbName = Guid.CreateVersion7().ToString();
        var account = CreateAccount(Guid.CreateVersion7(), updatedAt: DateTime.UtcNow);
        await SeedAsync(dbName, account);

        var idle = new FakeIdleRegistry();
        idle.Watching.Add(account.Id);
        idle.Pending.Add(account.Id);

        var (service, services) = CreateService(dbName, idleWatcher: idle);
        await using (services)
        {
            var first = await service.ListSyncCandidatesAsync(TimeSpan.FromSeconds(30));
            Assert.AreEqual(1, first.Count, "a pending IDLE notification must be picked up as a fallback");

            var second = await service.ListSyncCandidatesAsync(TimeSpan.FromSeconds(30));
            Assert.AreEqual(0, second.Count, "the pending notification is consumed once reported");
        }
    }

    [TestMethod]
    public async Task ListSyncCandidatesAsync_IdleWatchedAccountBeyondSafetyInterval_IsReported()
    {
        var dbName = Guid.CreateVersion7().ToString();
        var account = CreateAccount(
            Guid.CreateVersion7(),
            updatedAt: DateTime.UtcNow - EmailSyncService.IdleSafetySyncInterval - TimeSpan.FromMinutes(1));
        await SeedAsync(dbName, account);

        var idle = new FakeIdleRegistry();
        idle.Watching.Add(account.Id);

        var (service, services) = CreateService(dbName, idleWatcher: idle);
        await using (services)
        {
            var candidates = await service.ListSyncCandidatesAsync(TimeSpan.FromSeconds(30));

            Assert.AreEqual(1, candidates.Count, "IDLE-watched accounts still get the slow safety pass");
        }
    }

    [TestMethod]
    public async Task ListSyncCandidatesAsync_ZeroMinAge_IncludesIdleWatchedAccount()
    {
        var dbName = Guid.CreateVersion7().ToString();
        var account = CreateAccount(Guid.CreateVersion7(), updatedAt: DateTime.UtcNow);
        await SeedAsync(dbName, account);

        var idle = new FakeIdleRegistry();
        idle.Watching.Add(account.Id);

        var (service, services) = CreateService(dbName, idleWatcher: idle);
        await using (services)
        {
            var candidates = await service.ListSyncCandidatesAsync(TimeSpan.Zero);

            Assert.AreEqual(1, candidates.Count, "an explicit sync-all (module start) covers every account");
        }
    }

    [TestMethod]
    public async Task ListSyncCandidatesAsync_ZeroMinAge_ReportsRecentlySyncedAccountsToo()
    {
        var dbName = Guid.CreateVersion7().ToString();
        var account = CreateAccount(Guid.CreateVersion7(), updatedAt: DateTime.UtcNow);
        await SeedAsync(dbName, account);

        var (service, services) = CreateService(dbName);
        await using (services)
        {
            var candidates = await service.ListSyncCandidatesAsync(TimeSpan.Zero);

            Assert.AreEqual(1, candidates.Count);
            Assert.AreEqual(account.Id, candidates[0].AccountId);
        }
    }

    [TestMethod]
    public async Task SyncAccountAsync_ForeignAccount_DoesNotWriteAccountIdToLog()
    {
        var dbName = Guid.CreateVersion7().ToString();
        var account = CreateAccount(Guid.CreateVersion7());
        await SeedAsync(dbName, account);
        var logger = new CapturingLogger<EmailSyncService>();

        var (service, services) = CreateService(dbName, logger: logger);
        await using (services)
        {
            var synced = await service.SyncAccountAsync(account.Id, Guid.CreateVersion7());

            Assert.IsFalse(synced);
        }

        Assert.AreEqual(1, logger.Messages.Count);
        Assert.IsFalse(
            logger.Messages[0].Contains(account.Id.ToString(), StringComparison.OrdinalIgnoreCase),
            "The account identifier must not be written to the log in clear text.");
    }

    [TestMethod]
    public async Task SyncAccountAsync_SuccessfulMailboxSync_SetsLastSyncedAt()
    {
        var dbName = Guid.CreateVersion7().ToString();
        var ownerId = Guid.CreateVersion7();
        var account = CreateAccount(ownerId);
        await SeedAsync(dbName, account);

        var provider = new Mock<IEmailProvider>();
        provider.SetupGet(p => p.ProviderType).Returns(EmailProviderType.ImapSmtp);
        provider
            .Setup(p => p.ListMailboxesAsync(It.IsAny<EmailAccount>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[]
            {
                new EmailMailbox { AccountId = account.Id, ProviderId = "INBOX", DisplayName = "Inbox" },
            });
        provider
            .Setup(p => p.SyncMailboxAsync(It.IsAny<EmailAccount>(), It.IsAny<EmailMailbox>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new EmailSyncResult());

        var (service, services) = CreateService(dbName, provider.Object);
        await using (services)
        {
            Assert.IsTrue(await service.SyncAccountAsync(account.Id, ownerId));
        }

        await using var db = new EmailDbContext(
            new DbContextOptionsBuilder<EmailDbContext>().UseInMemoryDatabase(dbName).Options);
        var mailbox = await db.EmailMailboxes.SingleAsync();
        Assert.IsNotNull(mailbox.LastSyncedAt, "the UI uses LastSyncedAt to decide whether to sync on open");
    }

    [TestMethod]
    public async Task SyncAccountAsync_ProviderThrows_LeavesLastSyncedAtUnset()
    {
        var dbName = Guid.CreateVersion7().ToString();
        var ownerId = Guid.CreateVersion7();
        var account = CreateAccount(ownerId);
        await SeedAsync(dbName, account);

        var provider = new Mock<IEmailProvider>();
        provider.SetupGet(p => p.ProviderType).Returns(EmailProviderType.ImapSmtp);
        provider
            .Setup(p => p.ListMailboxesAsync(It.IsAny<EmailAccount>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[]
            {
                new EmailMailbox { AccountId = account.Id, ProviderId = "INBOX", DisplayName = "Inbox" },
            });
        provider
            .Setup(p => p.SyncMailboxAsync(It.IsAny<EmailAccount>(), It.IsAny<EmailMailbox>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("IMAP refused the connection"));

        var (service, services) = CreateService(dbName, provider.Object);
        await using (services)
        {
            Assert.IsFalse(
                await service.SyncAccountAsync(account.Id, ownerId),
                "a failed sync must be reported so the core does not count it as synced");

            var status = await service.GetSyncStatusAsync(account.Id);
            Assert.IsNotNull(status);
            Assert.AreEqual("Failed", status.Status);
            Assert.IsFalse(
                status.ErrorMessage?.Contains("IMAP", StringComparison.Ordinal) == true,
                "the provider exception must not be echoed back");
        }

        await using var db = new EmailDbContext(
            new DbContextOptionsBuilder<EmailDbContext>().UseInMemoryDatabase(dbName).Options);
        var mailbox = await db.EmailMailboxes.SingleAsync();
        Assert.IsNull(mailbox.LastSyncedAt, "a failed sync must not look fresh");
    }

    [TestMethod]
    public async Task SyncAccountAsync_NoRegisteredProvider_ReturnsFalse()
    {
        var dbName = Guid.CreateVersion7().ToString();
        var ownerId = Guid.CreateVersion7();
        var account = CreateAccount(ownerId);
        await SeedAsync(dbName, account);

        var (service, services) = CreateService(dbName, Mock.Of<IEmailProvider>());
        await using (services)
        {
            Assert.IsFalse(await service.SyncAccountAsync(account.Id, ownerId));
        }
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
