using DotNetCloud.Core.Authorization;
using DotNetCloud.Core.Capabilities;
using DotNetCloud.Core.Errors;
using DotNetCloud.Modules.Email.Data;
using DotNetCloud.Modules.Email.Data.Services;
using DotNetCloud.Modules.Email.Models;
using DotNetCloud.Modules.Email.Services;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace DotNetCloud.Modules.Email.Tests;

[TestClass]
public class EmailAccountServiceTests
{
    private EmailDbContext _db;
    private EmailAccountService _service;
    private CallerContext _caller;
    private static readonly Guid UserId = Guid.CreateVersion7();

    [TestInitialize]
    public void Setup()
    {
        var options = new DbContextOptionsBuilder<EmailDbContext>()
            .UseInMemoryDatabase(Guid.CreateVersion7().ToString())
            .Options;
        _db = new EmailDbContext(options);
        var protectionProvider = DataProtectionProvider.Create("DotNetCloud.Test");
        var encryption = new EmailCredentialEncryptionService(protectionProvider);
        _service = new EmailAccountService(
            _db,
            encryption,
            Array.Empty<IEmailProvider>(),
            Mock.Of<IAuditLogger>(),
            NullLogger<EmailAccountService>.Instance);
        _caller = new CallerContext(UserId, new[] { "user" }, CallerType.User);
    }

    [TestCleanup]
    public void Cleanup()
    {
        _db.Dispose();
    }

    [TestMethod]
    public async Task CreateAsync_ValidRequest_ReturnsAccount()
    {
        var request = new CreateEmailAccountRequest
        {
            ProviderType = EmailProviderType.ImapSmtp,
            EmailAddress = "test@example.com",
            DisplayName = "Test User",
            CredentialsJson = "{\"imap_server\":\"imap.example.com\"}"
        };

        var result = await _service.CreateAsync(request, _caller);

        Assert.IsNotNull(result);
        Assert.AreNotEqual(Guid.Empty, result.Id);
        Assert.AreEqual("test@example.com", result.EmailAddress);
    }

    [TestMethod]
    public async Task ListAsync_NoAccounts_ReturnsEmptyList()
    {
        var results = await _service.ListAsync(_caller);

        Assert.IsNotNull(results);
        Assert.AreEqual(0, results.Count);
    }

    [TestMethod]
    public async Task ListAsync_MultipleAccounts_ReturnsAllOwnedByCaller()
    {
        await _service.CreateAsync(new CreateEmailAccountRequest
        {
            ProviderType = EmailProviderType.ImapSmtp,
            EmailAddress = "a@example.com",
            DisplayName = "A",
            CredentialsJson = "{}"
        }, _caller);
        await _service.CreateAsync(new CreateEmailAccountRequest
        {
            ProviderType = EmailProviderType.ImapSmtp,
            EmailAddress = "b@example.com",
            DisplayName = "B",
            CredentialsJson = "{}"
        }, _caller);

        var results = await _service.ListAsync(_caller);

        Assert.AreEqual(2, results.Count);
    }

    [TestMethod]
    public async Task GetAsync_ExistingAccount_ReturnsAccount()
    {
        var created = await _service.CreateAsync(new CreateEmailAccountRequest
        {
            ProviderType = EmailProviderType.ImapSmtp,
            EmailAddress = "gettest@example.com",
            DisplayName = "Get Test",
            CredentialsJson = "{}"
        }, _caller);

        var result = await _service.GetAsync(created.Id, _caller);

        Assert.IsNotNull(result);
        Assert.AreEqual(created.Id, result.Id);
    }

    [TestMethod]
    public async Task GetAsync_NonExistentAccount_ReturnsNull()
    {
        var result = await _service.GetAsync(Guid.CreateVersion7(), _caller);

        Assert.IsNull(result);
    }

    [TestMethod]
    public async Task DeleteAsync_ExistingAccount_RemovesAccount()
    {
        var created = await _service.CreateAsync(new CreateEmailAccountRequest
        {
            ProviderType = EmailProviderType.ImapSmtp,
            EmailAddress = "deletetest@example.com",
            DisplayName = "Delete Test",
            CredentialsJson = "{}"
        }, _caller);

        await _service.DeleteAsync(created.Id, _caller);

        var result = await _service.GetAsync(created.Id, _caller);
        Assert.IsNull(result);
    }

    [TestMethod]
    public async Task CreateMailboxAsync_ValidName_CreatesAndReturnsTheRow()
    {
        var account = await CreateAccountAsync();
        var provider = new Mock<IEmailProvider>();
        provider.SetupGet(p => p.ProviderType).Returns(EmailProviderType.ImapSmtp);
        provider
            .Setup(p => p.CreateMailboxAsync(It.IsAny<EmailAccount>(), null, "Projects", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new EmailMailbox { ProviderId = "Projects", DisplayName = "Projects", Depth = 0 });

        var service = CreateService(provider.Object);
        var created = await service.CreateMailboxAsync(
            account.Id,
            new CreateEmailMailboxRequest { Name = "  Projects  " },
            _caller);

        Assert.AreEqual("Projects", created.DisplayName);
        Assert.AreEqual("Projects", created.ProviderId);
        Assert.AreEqual(account.Id, created.AccountId);
        Assert.AreEqual(1, await _db.EmailMailboxes.CountAsync());
        provider.Verify(
            p => p.CreateMailboxAsync(It.IsAny<EmailAccount>(), null, "Projects", It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [TestMethod]
    public async Task CreateMailboxAsync_Subfolder_PassesTheParentProviderId()
    {
        var account = await CreateAccountAsync();
        var parent = new EmailMailbox { AccountId = account.Id, ProviderId = "INBOX/Projects", DisplayName = "Projects", Depth = 1 };
        _db.EmailMailboxes.Add(parent);
        await _db.SaveChangesAsync();

        var provider = new Mock<IEmailProvider>();
        provider.SetupGet(p => p.ProviderType).Returns(EmailProviderType.ImapSmtp);
        provider
            .Setup(p => p.CreateMailboxAsync(It.IsAny<EmailAccount>(), "INBOX/Projects", "2026", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new EmailMailbox { ProviderId = "INBOX/Projects/2026", DisplayName = "2026", Depth = 2 });

        var service = CreateService(provider.Object);
        var created = await service.CreateMailboxAsync(
            account.Id,
            new CreateEmailMailboxRequest { Name = "2026", ParentMailboxId = parent.Id },
            _caller);

        Assert.AreEqual("INBOX/Projects/2026", created.ProviderId);
        Assert.AreEqual(2, created.Depth);
    }

    [TestMethod]
    public async Task CreateMailboxAsync_InvalidName_ThrowsAndDoesNotCallTheProvider()
    {
        var account = await CreateAccountAsync();
        var provider = new Mock<IEmailProvider>();

        var service = CreateService(provider.Object);

        await Assert.ThrowsExactlyAsync<ValidationException>(() =>
            service.CreateMailboxAsync(account.Id, new CreateEmailMailboxRequest { Name = "a/b" }, _caller));

        provider.Verify(
            p => p.CreateMailboxAsync(It.IsAny<EmailAccount>(), It.IsAny<string?>(), It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [TestMethod]
    public async Task CreateMailboxAsync_DuplicateProviderId_ThrowsConflict()
    {
        var account = await CreateAccountAsync();
        _db.EmailMailboxes.Add(new EmailMailbox { AccountId = account.Id, ProviderId = "Projects", DisplayName = "Projects" });
        await _db.SaveChangesAsync();

        var provider = new Mock<IEmailProvider>();
        provider.SetupGet(p => p.ProviderType).Returns(EmailProviderType.ImapSmtp);
        provider
            .Setup(p => p.CreateMailboxAsync(It.IsAny<EmailAccount>(), null, "Projects", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new EmailMailbox { ProviderId = "Projects", DisplayName = "Projects" });

        var service = CreateService(provider.Object);

        await Assert.ThrowsExactlyAsync<EmailMailboxConflictException>(() =>
            service.CreateMailboxAsync(account.Id, new CreateEmailMailboxRequest { Name = "Projects" }, _caller));
    }

    private async Task<EmailAccount> CreateAccountAsync() =>
        await _service.CreateAsync(new CreateEmailAccountRequest
        {
            ProviderType = EmailProviderType.ImapSmtp,
            EmailAddress = "folders@example.com",
            DisplayName = "Folders",
            CredentialsJson = "{}"
        }, _caller);

    private EmailAccountService CreateService(params IEmailProvider[] providers)
    {
        var protectionProvider = DataProtectionProvider.Create("DotNetCloud.Test");
        var encryption = new EmailCredentialEncryptionService(protectionProvider);
        return new EmailAccountService(
            _db,
            encryption,
            providers,
            Mock.Of<IAuditLogger>(),
            NullLogger<EmailAccountService>.Instance);
    }
}
