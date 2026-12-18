using DotNetCloud.Core.Grpc;
using DotNetCloud.Core.Security;
using DotNetCloud.Modules.Email.Data;
using DotNetCloud.Modules.Email.Host.Controllers;
using DotNetCloud.Modules.Email.Models;
using DotNetCloud.Modules.Email.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace DotNetCloud.Modules.Email.Tests;

/// <summary>
/// Tests for <see cref="EmailController.DeleteThread"/>: deleting a message moves it to Trash.
/// </summary>
/// <remarks>
/// The local row carries the message's folder, so the endpoint both asks the provider to move the
/// message to its Trash folder and re-points the local row at the local Trash mailbox, or marks it
/// deleted when it was already in Trash (or the account has no Trash folder).
/// </remarks>
[TestClass]
public class EmailControllerDeleteTests
{
    private static readonly Guid OwnerId = Guid.CreateVersion7();

    private sealed record Fixture(
        EmailDbContext Db,
        EmailAccount Account,
        EmailMailbox Inbox,
        EmailMailbox Trash,
        EmailThread Thread,
        EmailMessage Message);

    [TestMethod]
    public async Task DeleteThread_OwnedThread_MovesMessagesToTrashAndProvider()
    {
        var fixture = await CreateFixtureAsync();
        await using var db = fixture.Db;
        var provider = new Mock<IEmailProvider>();
        provider.SetupGet(p => p.ProviderType).Returns(EmailProviderType.ImapSmtp);

        IReadOnlyList<EmailAction>? applied = null;
        provider
            .Setup(p => p.ApplyActionsAsync(
                It.IsAny<EmailAccount>(), It.IsAny<IReadOnlyList<EmailAction>>(), It.IsAny<CancellationToken>()))
            .Callback<EmailAccount, IReadOnlyList<EmailAction>, CancellationToken>((_, actions, _) => applied = actions)
            .Returns(Task.CompletedTask);

        var controller = CreateController(fixture.Db, provider.Object);

        var result = await controller.DeleteThread(fixture.Thread.Id);

        Assert.IsInstanceOfType<NoContentResult>(result);
        Assert.IsNotNull(applied, "the provider must be asked to move the message to its Trash folder");
        Assert.AreEqual(EmailRuleActionType.Delete, applied[0].ActionType);
        Assert.AreEqual(fixture.Inbox.ProviderId, applied[0].MailboxProviderId, "IMAP UIDs are per folder");
        CollectionAssert.AreEqual(
            new[] { fixture.Message.ProviderMessageId },
            applied[0].MessageProviderIds.ToList());

        var stored = await fixture.Db.EmailMessages.SingleAsync(m => m.Id == fixture.Message.Id);
        Assert.AreEqual(fixture.Trash.Id, stored.MailboxId, "the message is now listed under Trash");
        Assert.IsFalse(stored.IsDeleted);
    }

    [TestMethod]
    public async Task DeleteThread_MessageAlreadyInTrash_SoftDeletesIt()
    {
        var fixture = await CreateFixtureAsync(inTrash: true);
        await using var db = fixture.Db;
        var provider = new Mock<IEmailProvider>();
        provider.SetupGet(p => p.ProviderType).Returns(EmailProviderType.ImapSmtp);

        var controller = CreateController(fixture.Db, provider.Object);

        var result = await controller.DeleteThread(fixture.Thread.Id);

        Assert.IsInstanceOfType<NoContentResult>(result);
        var stored = await fixture.Db.EmailMessages.IgnoreQueryFilters().SingleAsync(m => m.Id == fixture.Message.Id);
        Assert.IsTrue(stored.IsDeleted, "deleting from Trash removes the local row from every folder");
    }

    [TestMethod]
    public async Task EmptyMailbox_Trash_DeletesProviderMessagesAndSoftDeletesLocalRows()
    {
        var fixture = await CreateFixtureAsync(inTrash: true);
        await using var db = fixture.Db;
        var provider = new Mock<IEmailProvider>();
        provider.SetupGet(p => p.ProviderType).Returns(EmailProviderType.ImapSmtp);
        provider
            .Setup(p => p.EmptyMailboxAsync(
                It.IsAny<EmailAccount>(), It.IsAny<EmailMailbox>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(1);

        var controller = CreateController(fixture.Db, provider.Object);

        var result = await controller.EmptyMailbox(fixture.Account.Id, fixture.Trash.Id);

        Assert.IsInstanceOfType(result, typeof(OkObjectResult));
        provider.Verify(
            p => p.EmptyMailboxAsync(fixture.Account, It.Is<EmailMailbox>(m => m.Id == fixture.Trash.Id), It.IsAny<CancellationToken>()),
            Times.Once);

        var stored = await fixture.Db.EmailMessages
            .IgnoreQueryFilters()
            .SingleAsync(m => m.Id == fixture.Message.Id);
        Assert.IsTrue(stored.IsDeleted, "emptying Trash removes its local rows too");
    }

    [TestMethod]
    public async Task EmptyMailbox_Inbox_ReturnsBadRequestWithoutTouchingTheProvider()
    {
        var fixture = await CreateFixtureAsync();
        await using var db = fixture.Db;
        var provider = new Mock<IEmailProvider>(MockBehavior.Strict);
        provider.SetupGet(p => p.ProviderType).Returns(EmailProviderType.ImapSmtp);

        var controller = CreateController(fixture.Db, provider.Object);

        var result = await controller.EmptyMailbox(fixture.Account.Id, fixture.Inbox.Id);

        Assert.IsInstanceOfType(result, typeof(BadRequestObjectResult));
        var stored = await fixture.Db.EmailMessages.SingleAsync(m => m.Id == fixture.Message.Id);
        Assert.AreEqual(fixture.Inbox.Id, stored.MailboxId);
        provider.VerifyNoOtherCalls();
    }

    [TestMethod]
    public async Task EmptyMailbox_AnotherUsersAccount_ReturnsNotFoundWithoutTouchingTheProvider()
    {
        var fixture = await CreateFixtureAsync(ownerId: Guid.CreateVersion7(), inTrash: true);
        await using var db = fixture.Db;
        var provider = new Mock<IEmailProvider>(MockBehavior.Strict);
        provider.SetupGet(p => p.ProviderType).Returns(EmailProviderType.ImapSmtp);

        var controller = CreateController(fixture.Db, provider.Object);

        var result = await controller.EmptyMailbox(fixture.Account.Id, fixture.Trash.Id);

        Assert.IsInstanceOfType(result, typeof(NotFoundObjectResult));
        var stored = await fixture.Db.EmailMessages.SingleAsync(m => m.Id == fixture.Message.Id);
        Assert.IsFalse(stored.IsDeleted);
        provider.VerifyNoOtherCalls();
    }

    [TestMethod]
    public async Task DeleteThread_AnotherUsersThread_ReturnsNotFoundWithoutTouchingTheProvider()
    {
        var fixture = await CreateFixtureAsync(ownerId: Guid.CreateVersion7());
        await using var db = fixture.Db;
        var provider = new Mock<IEmailProvider>(MockBehavior.Strict);
        provider.SetupGet(p => p.ProviderType).Returns(EmailProviderType.ImapSmtp);

        var controller = CreateController(fixture.Db, provider.Object);

        var result = await controller.DeleteThread(fixture.Thread.Id);

        Assert.IsInstanceOfType<NotFoundObjectResult>(result);
        var stored = await fixture.Db.EmailMessages.SingleAsync(m => m.Id == fixture.Message.Id);
        Assert.AreEqual(fixture.Inbox.Id, stored.MailboxId, "someone else's message must not move");
        provider.VerifyNoOtherCalls();
    }

    private static async Task<Fixture> CreateFixtureAsync(Guid? ownerId = null, bool inTrash = false)
    {
        var db = new EmailDbContext(new DbContextOptionsBuilder<EmailDbContext>()
            .UseInMemoryDatabase(Guid.CreateVersion7().ToString())
            .Options);

        var account = new EmailAccount
        {
            OwnerId = ownerId ?? OwnerId,
            DisplayName = "Work",
            EmailAddress = "work@example.com",
        };
        var inbox = new EmailMailbox
        {
            AccountId = account.Id,
            ProviderId = "INBOX",
            DisplayName = "Inbox",
            SyncFlags = (int)MailboxFlags.Inbox,
        };
        var trash = new EmailMailbox
        {
            AccountId = account.Id,
            ProviderId = "Trash",
            DisplayName = "Trash",
            SyncFlags = (int)MailboxFlags.Trash,
        };
        var thread = new EmailThread { AccountId = account.Id, Subject = "Hello", MessageCount = 1 };
        var message = new EmailMessage
        {
            ThreadId = thread.Id,
            AccountId = account.Id,
            MailboxId = inTrash ? trash.Id : inbox.Id,
            ProviderMessageId = "42",
            MessageIdHeader = "<m1@example.com>",
            Subject = "Hello",
        };

        db.EmailAccounts.Add(account);
        db.EmailMailboxes.AddRange(inbox, trash);
        db.EmailThreads.Add(thread);
        db.EmailMessages.Add(message);
        await db.SaveChangesAsync();

        return new Fixture(db, account, inbox, trash, thread, message);
    }

    private static EmailController CreateController(EmailDbContext db, IEmailProvider provider)
    {
        var accessor = new Mock<IModuleUserAssertionAccessor>();
        accessor.Setup(a => a.GetCurrentUserId()).Returns(OwnerId);

        var services = new ServiceCollection()
            .AddSingleton(accessor.Object)
            .BuildServiceProvider();

        return new EmailController(
            Mock.Of<IEmailAccountService>(),
            Mock.Of<IEmailRuleService>(),
            Mock.Of<IEmailSendService>(),
            Mock.Of<IEmailSyncService>(),
            Mock.Of<IAttachmentStorage>(),
            new FileValidationService(),
            [provider],
            db,
            NullLogger<EmailController>.Instance)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext { RequestServices = services },
            },
        };
    }
}
