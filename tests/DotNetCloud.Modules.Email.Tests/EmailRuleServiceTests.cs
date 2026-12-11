using DotNetCloud.Core.Authorization;
using DotNetCloud.Core.Events;
using DotNetCloud.Modules.Email.Data;
using DotNetCloud.Modules.Email.Data.Services;
using DotNetCloud.Modules.Email.Models;
using DotNetCloud.Modules.Email.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using System.Linq;

namespace DotNetCloud.Modules.Email.Tests;

[TestClass]
public class EmailRuleServiceTests
{
    private EmailDbContext _db;
    private EmailRuleService _service;
    private Mock<IEventBus> _eventBusMock;
    private CallerContext _caller;
    private static readonly Guid UserId = Guid.CreateVersion7();

    [TestInitialize]
    public void Setup()
    {
        var options = new DbContextOptionsBuilder<EmailDbContext>()
            .UseInMemoryDatabase(Guid.CreateVersion7().ToString())
            .Options;
        _db = new EmailDbContext(options);
        _eventBusMock = new Mock<IEventBus>();
        _service = new EmailRuleService(_db, Enumerable.Empty<IEmailProvider>(), _eventBusMock.Object, NullLogger<EmailRuleService>.Instance);
        _caller = new CallerContext(UserId, new[] { "user" }, CallerType.User);
    }

    [TestCleanup]
    public void Cleanup()
    {
        _db.Dispose();
    }

    [TestMethod]
    public async Task ListAsync_NoRules_ReturnsEmptyList()
    {
        var results = await _service.ListAsync(_caller, null);
        Assert.IsNotNull(results);
        Assert.AreEqual(0, results.Count);
    }

    [TestMethod]
    public async Task GetAsync_NonExistentRule_ReturnsNull()
    {
        var result = await _service.GetAsync(Guid.CreateVersion7(), _caller);
        Assert.IsNull(result);
    }

    [TestMethod]
    public async Task UpdateAsync_WithConditionGroups_ReplacesGroups()
    {
        var created = await _service.CreateAsync(new CreateEmailRuleRequest
        {
            Name = "Rule",
            ConditionGroups =
            [
                new CreateConditionGroupRequest
                {
                    Conditions =
                    [
                        new CreateConditionRequest
                        {
                            Field = EmailRuleField.Subject,
                            Operator = EmailRuleOperator.Contains,
                            Value = "old"
                        }
                    ]
                }
            ],
            Actions = [new CreateRuleActionRequest { ActionType = EmailRuleActionType.MarkRead }]
        }, _caller);

        var updated = await _service.UpdateAsync(created.Id, new UpdateEmailRuleRequest
        {
            ConditionGroups =
            [
                new CreateConditionGroupRequest
                {
                    Conditions =
                    [
                        new CreateConditionRequest
                        {
                            Field = EmailRuleField.Subject,
                            Operator = EmailRuleOperator.Contains,
                            Value = "new"
                        }
                    ]
                }
            ],
            Actions = [new CreateRuleActionRequest { ActionType = EmailRuleActionType.Star }]
        }, _caller);

        Assert.AreEqual(1, updated.ConditionGroups.Count);
        var group = updated.ConditionGroups.Single();
        Assert.AreEqual(1, group.Conditions.Count);
        Assert.AreEqual("new", group.Conditions.Single().Value);
        Assert.AreEqual(1, updated.Actions.Count);
        Assert.AreEqual(EmailRuleActionType.Star, updated.Actions.Single().ActionType);
    }

    [TestMethod]
    public async Task EvaluateForMessageAsync_MessageOutsideInbox_CarriesItsFolderWithTheAction()
    {
        // Arrange: a message that lives in "Archive". IMAP UIDs are per folder, so the action
        // must name the folder or the provider would act on an unrelated INBOX message.
        var mailbox = new EmailMailbox
        {
            AccountId = Guid.CreateVersion7(),
            DisplayName = "Archive",
            ProviderId = "Archive",
        };
        _db.EmailMailboxes.Add(mailbox);

        var account = new EmailAccount
        {
            Id = mailbox.AccountId,
            OwnerId = UserId,
            ProviderType = EmailProviderType.ImapSmtp,
            EmailAddress = "user@test.local",
        };
        _db.EmailAccounts.Add(account);

        var message = new EmailMessage
        {
            Id = Guid.CreateVersion7(),
            AccountId = account.Id,
            MailboxId = mailbox.Id,
            ProviderMessageId = "412",
            Subject = "Statement from the bank",
            FromJson = "[{\"Email\":\"bank@example.com\"}]",
            ToJson = "[{\"Email\":\"user@test.local\"}]",
            DateReceived = DateTime.UtcNow,
        };
        _db.EmailMessages.Add(message);
        await _db.SaveChangesAsync();

        await _service.CreateAsync(new CreateEmailRuleRequest
        {
            Name = "Star bank mail",
            ConditionGroups =
            [
                new CreateConditionGroupRequest
                {
                    Conditions =
                    [
                        new CreateConditionRequest
                        {
                            Field = EmailRuleField.Subject,
                            Operator = EmailRuleOperator.Contains,
                            Value = "bank"
                        }
                    ]
                }
            ],
            Actions = [new CreateRuleActionRequest { ActionType = EmailRuleActionType.Star }]
        }, _caller);

        var providerMock = new Mock<IEmailProvider>();
        providerMock.SetupGet(p => p.ProviderType).Returns(EmailProviderType.ImapSmtp);
        List<EmailAction>? captured = null;
        providerMock
            .Setup(p => p.ApplyActionsAsync(
                It.IsAny<EmailAccount>(),
                It.IsAny<IReadOnlyList<EmailAction>>(),
                It.IsAny<CancellationToken>()))
            .Callback<EmailAccount, IReadOnlyList<EmailAction>, CancellationToken>((_, actions, _) => captured = actions.ToList())
            .Returns(Task.CompletedTask);

        var service = new EmailRuleService(
            _db,
            new[] { providerMock.Object },
            _eventBusMock.Object,
            NullLogger<EmailRuleService>.Instance);

        // Act
        var triggered = await service.EvaluateForMessageAsync(message, account);

        // Assert
        Assert.AreEqual(1, triggered.Count);
        Assert.IsNotNull(captured);
        Assert.AreEqual("412", captured!.Single().MessageProviderIds.Single());
        Assert.AreEqual("Archive", captured.Single().MailboxProviderId);
    }
}
