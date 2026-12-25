using System.Text;
using System.Text.Json;
using DotNetCloud.Modules.Email.Data;
using DotNetCloud.Modules.Email.Data.Services;
using DotNetCloud.Modules.Email.Models;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace DotNetCloud.Modules.Email.Tests.Services;

/// <summary>
/// Tests for <see cref="ImapIdleWatcher"/> — the IMAP IDLE listener that pushes new-mail hints to
/// the core so IDLE-capable servers are not polled.
/// </summary>
[TestClass]
public class ImapIdleWatcherTests
{
    private sealed class FakeIdleConnection : IImapIdleConnection
    {
        private readonly TaskCompletionSource _idleEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public bool SupportsIdle { get; set; } = true;

        public int InboxCount { get; set; } = 10;

        public event EventHandler? CountChanged;

        public Task ConnectAsync(ImapIdleEndpoint endpoint, CancellationToken ct) => Task.CompletedTask;

        public Task AuthenticateAsync(string username, string password, CancellationToken ct) => Task.CompletedTask;

        public Task OpenInboxAsync(CancellationToken ct) => Task.CompletedTask;

        public Task IdleAsync(CancellationToken doneToken, CancellationToken ct)
        {
            _idleEntered.TrySetResult();
            return Task.Delay(Timeout.Infinite, doneToken);
        }

        public Task WaitForIdleAsync(TimeSpan timeout) => _idleEntered.Task.WaitAsync(timeout);

        public void AnnounceNewMessage()
        {
            InboxCount++;
            CountChanged?.Invoke(this, EventArgs.Empty);
        }

        public void AnnounceMessageRemoved()
        {
            InboxCount--;
            CountChanged?.Invoke(this, EventArgs.Empty);
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class FakeConnectionFactory : IImapIdleConnectionFactory
    {
        private readonly FakeIdleConnection _connection;

        public FakeConnectionFactory(FakeIdleConnection connection) => _connection = connection;

        public IImapIdleConnection Create() => _connection;
    }

    private sealed class CapturingLogger : Microsoft.Extensions.Logging.ILogger<ImapIdleWatcher>
    {
        public List<string> Messages { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel logLevel) => true;

        public void Log<TState>(
            Microsoft.Extensions.Logging.LogLevel logLevel,
            Microsoft.Extensions.Logging.EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
            => Messages.Add(formatter(state, exception));
    }

    private static (ImapIdleWatcher Watcher, ServiceProvider Provider, Guid AccountId, Guid OwnerId)
        CreateSubject(FakeIdleConnection connection, Microsoft.Extensions.Logging.ILogger<ImapIdleWatcher>? logger = null)
    {
        var dbName = Guid.CreateVersion7().ToString();
        var services = new ServiceCollection();
        services.AddDbContext<EmailDbContext>(o => o.UseInMemoryDatabase(dbName));
        var provider = services.BuildServiceProvider();

        var encryption = new EmailCredentialEncryptionService(new EphemeralDataProtectionProvider());
        var ownerId = Guid.CreateVersion7();
        var credentialsJson = JsonSerializer.Serialize(new
        {
            ImapHost = "imap.example.com",
            ImapPort = 993,
            ImapUseSsl = true,
            SmtpHost = "smtp.example.com",
            SmtpPort = 587,
            Username = "user@example.com",
            Password = "secret",
        });

        var account = new EmailAccount
        {
            OwnerId = ownerId,
            ProviderType = EmailProviderType.ImapSmtp,
            DisplayName = "Work",
            EmailAddress = "user@example.com",
            EncryptedCredentialBlob = encryption.Protect(Encoding.UTF8.GetBytes(credentialsJson), ownerId),
        };

        using (var scope = provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EmailDbContext>();
            db.EmailAccounts.Add(account);
            db.SaveChanges();
        }

        var watcher = new ImapIdleWatcher(
            provider.GetRequiredService<IServiceScopeFactory>(),
            encryption,
            logger ?? NullLogger<ImapIdleWatcher>.Instance,
            new FakeConnectionFactory(connection));

        return (watcher, provider, account.Id, ownerId);
    }

    [TestMethod]
    public async Task WatchAccountAsync_NewMessageInInbox_RaisesNewMailSignalAndMarksPending()
    {
        var connection = new FakeIdleConnection();
        var (watcher, provider, accountId, ownerId) = CreateSubject(connection);

        await using (provider)
        {
            var signals = new List<NewMailSignal>();
            watcher.NewMailDetected += signals.Add;

            using var cts = new CancellationTokenSource();
            var task = watcher.WatchAccountAsync(accountId, cts.Token);

            await connection.WaitForIdleAsync(TimeSpan.FromSeconds(5));
            Assert.IsTrue(watcher.IsWatching(accountId), "the account is watched once IDLE is running");

            connection.AnnounceNewMessage();

            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (signals.Count == 0 && DateTime.UtcNow < deadline)
            {
                await Task.Delay(20);
            }

            Assert.AreEqual(1, signals.Count);
            Assert.AreEqual(accountId, signals[0].AccountId);
            Assert.AreEqual(ownerId, signals[0].UserId);
            Assert.AreEqual("INBOX", signals[0].Mailbox);

            Assert.IsTrue(
                watcher.ConsumePending(accountId),
                "the notification stays pending until the account is synced");
            Assert.IsFalse(watcher.ConsumePending(accountId), "a notification is consumed once");

            cts.Cancel();
            await task;
            Assert.IsFalse(watcher.IsWatching(accountId), "cancelling the watch clears the live state");
        }
    }

    [TestMethod]
    public async Task WatchAccountAsync_MessageRemoved_DoesNotRaiseNewMail()
    {
        var connection = new FakeIdleConnection();
        var (watcher, provider, accountId, _) = CreateSubject(connection);

        await using (provider)
        {
            var signals = new List<NewMailSignal>();
            watcher.NewMailDetected += signals.Add;

            using var cts = new CancellationTokenSource();
            var task = watcher.WatchAccountAsync(accountId, cts.Token);

            await connection.WaitForIdleAsync(TimeSpan.FromSeconds(5));
            connection.AnnounceMessageRemoved();
            await Task.Delay(250);

            Assert.AreEqual(0, signals.Count, "a shrinking mailbox (expunge) is not new mail");

            cts.Cancel();
            await task;
        }
    }

    [TestMethod]
    public async Task WatchAccountAsync_ServerWithoutIdle_StopsAndIsRememberedAsUnsupported()
    {
        var connection = new FakeIdleConnection { SupportsIdle = false };
        var (watcher, provider, accountId, _) = CreateSubject(connection);

        await using (provider)
        {
            using var cts = new CancellationTokenSource();
            await watcher.WatchAccountAsync(accountId, cts.Token);

            Assert.IsFalse(watcher.IsWatching(accountId));
            Assert.IsTrue(
                watcher.IsIdleUnsupported(accountId),
                "a server without IDLE is left to polling and not reconnected");
        }
    }

    [TestMethod]
    public async Task WatchAccountAsync_StartingIdle_DoesNotLogAccountId()
    {
        var logger = new CapturingLogger();
        var connection = new FakeIdleConnection();
        var (watcher, provider, accountId, _) = CreateSubject(connection, logger);

        await using (provider)
        {
            using var cts = new CancellationTokenSource();
            var task = watcher.WatchAccountAsync(accountId, cts.Token);
            await connection.WaitForIdleAsync(TimeSpan.FromSeconds(5));
            cts.Cancel();
            await task;

            Assert.IsTrue(logger.Messages.Count > 0, "the watcher logged its start");
            Assert.IsFalse(
                logger.Messages.Any(m => m.Contains(accountId.ToString(), StringComparison.OrdinalIgnoreCase)),
                "account identifiers must never be written to logs");
        }
    }

    [TestMethod]
    public async Task WatchAccountAsync_ServerWithoutIdle_DoesNotLogAccountId()
    {
        var logger = new CapturingLogger();
        var connection = new FakeIdleConnection { SupportsIdle = false };
        var (watcher, provider, accountId, _) = CreateSubject(connection, logger);

        await using (provider)
        {
            using var cts = new CancellationTokenSource();
            await watcher.WatchAccountAsync(accountId, cts.Token);

            Assert.IsTrue(logger.Messages.Count > 0, "the watcher logged the unsupported server");
            Assert.IsFalse(
                logger.Messages.Any(m => m.Contains(accountId.ToString(), StringComparison.OrdinalIgnoreCase)),
                "account identifiers must never be written to logs");
        }
    }
}
