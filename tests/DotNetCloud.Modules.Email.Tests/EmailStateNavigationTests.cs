using System.Net;
using System.Text;
using System.Text.Json;
using DotNetCloud.Modules.Email.Web.Services;
using DotNetCloud.Modules.Sdk.Web;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using Moq;

namespace DotNetCloud.Modules.Email.Tests;

/// <summary>
/// Drives the Email module UI's navigation and refresh behaviour without a browser.
/// </summary>
/// <remarks>
/// Blazor re-renders only the component that handled an event. The reported "Back hangs on Loading
/// messages…" was a child panel mutating <see cref="EmailState"/> directly, so the page that owns the
/// panel switch never re-rendered. These tests pin the contract that every transition is a state
/// method that notifies, and that the visible folder is re-read without banner chatter.
/// </remarks>
[TestClass]
public class EmailStateNavigationTests
{
    private static readonly Guid AccountId = Guid.CreateVersion7();

    private sealed class StubNavigationManager : NavigationManager
    {
        public StubNavigationManager() => Initialize("http://module.local/", "http://module.local/");
    }

    [TestMethod]
    public async Task CloseThreadAsync_ClearsThread_RaisesChangedAndReturnsToMailbox()
    {
        var inbox = CreateInbox();
        var thread = CreateThread();
        var handler = CreateRouter(Envelope(new[] { inbox }), Envelope(new[] { thread }));
        var (state, notifications) = CreateState(handler);
        Seed(state, inbox);

        state.View = EmailView.Thread;
        state.SelectedThread = thread;
        state.Messages.Add(new MessageEntry(new EmailMessageDto { Id = Guid.CreateVersion7() }, null));

        await state.CloseThreadAsync();

        Assert.IsNull(state.SelectedThread);
        Assert.AreEqual(0, state.Messages.Count);
        Assert.AreEqual(EmailView.Mailbox, state.View);
        Assert.IsTrue(notifications.Count >= 1, "the page owning the panel switch must be told to re-render");
        Assert.AreEqual(1, state.Threads.Count, "the folder is re-read when it becomes visible again");
    }

    [TestMethod]
    public async Task DiscardComposeAsync_ClearsCompose_KeepsSelectedMailbox_RefreshesThreads()
    {
        var inbox = CreateInbox();
        var thread = CreateThread();
        var handler = CreateRouter(Envelope(new[] { inbox }), Envelope(new[] { thread }));
        var (state, notifications) = CreateState(handler);
        Seed(state, inbox);

        state.View = EmailView.Compose;
        state.Compose = new ComposeDraft { AccountId = AccountId, Subject = "Draft" };

        await state.DiscardComposeAsync();

        Assert.IsNull(state.Compose);
        Assert.AreEqual(EmailView.Mailbox, state.View);
        Assert.AreEqual(inbox.Id, state.SelectedMailboxId, "the last shown folder must stay selected");
        Assert.IsTrue(notifications.Count >= 1);
        Assert.AreEqual(1, state.Threads.Count);
    }

    [TestMethod]
    public async Task RefreshVisibleFolderAsync_NewThreadFromHost_ReplacesListAndNotifies()
    {
        var inbox = CreateInbox();
        var handler = CreateRouter(Envelope(new[] { inbox }), Envelope(new[] { CreateThread() }));
        var (state, notifications) = CreateState(handler);
        Seed(state, inbox);
        state.View = EmailView.Mailbox;

        await state.RefreshVisibleFolderAsync();

        Assert.AreEqual(1, state.Threads.Count);
        Assert.AreEqual(1, notifications.Count, "one notification for one visible change");
    }

    [TestMethod]
    public async Task RefreshVisibleFolderAsync_NoChange_DoesNotNotify()
    {
        var inbox = CreateInbox();
        var thread = CreateThread();
        var handler = CreateRouter(Envelope(new[] { inbox }), Envelope(new[] { thread }));
        var (state, notifications) = CreateState(handler);
        Seed(state, inbox);
        state.View = EmailView.Mailbox;
        state.Threads.Add(thread);

        await state.RefreshVisibleFolderAsync();

        Assert.AreEqual(0, notifications.Count, "an unchanged poll must not re-render the list");
        Assert.AreEqual(1, state.Threads.Count);
    }

    [TestMethod]
    public async Task RefreshVisibleFolderAsync_WhileBusy_IsSkipped()
    {
        var handler = CreateRouter(Envelope(new[] { CreateInbox() }), Envelope(Array.Empty<EmailThreadDto>()));
        var (state, notifications) = CreateState(handler);
        Seed(state, CreateInbox());
        state.View = EmailView.Mailbox;
        state.Busy = true;

        await state.RefreshVisibleFolderAsync();

        Assert.AreEqual(0, handler.Requests.Count, "a poll must never run alongside a user action");
        Assert.AreEqual(0, notifications.Count);
    }

    [TestMethod]
    public async Task DeleteThreadAsync_FromReadingView_DeletesThreadAndReturnsToTheFolder()
    {
        var inbox = CreateInbox();
        var thread = CreateThread();
        var handler = CreateRouter(Envelope(new[] { inbox }), Envelope(Array.Empty<EmailThreadDto>()));
        var (state, _) = CreateState(handler);
        Seed(state, inbox);
        state.View = EmailView.Thread;
        state.SelectedThread = thread;
        state.Messages.Add(new MessageEntry(new EmailMessageDto { Id = Guid.CreateVersion7() }, null));

        await state.DeleteThreadAsync(thread);

        var deleteIndex = handler.Requests.FindIndex(
            request => request.EndsWith($"/threads/{thread.Id}", StringComparison.Ordinal));
        Assert.IsTrue(deleteIndex >= 0, "the thread must be deleted on the host");
        Assert.AreEqual(HttpMethod.Delete, handler.Methods[deleteIndex]);
        Assert.IsNull(state.SelectedThread);
        Assert.AreEqual(0, state.Messages.Count);
        Assert.AreEqual(EmailView.Mailbox, state.View, "deleting the open thread returns to the folder");
        Assert.IsTrue(
            handler.Requests[^1].EndsWith($"/mailboxes/{inbox.Id}/threads", StringComparison.Ordinal),
            "the folder is re-read after the delete");
        Assert.IsTrue(state.BannerIsSuccess);
    }

    [TestMethod]
    public void CanEmptySelectedMailbox_TrashAndSpamOnly_IsTrueForThoseFolders()
    {
        var handler = CreateRouter(Envelope(Array.Empty<EmailMailboxDto>()), Envelope(Array.Empty<EmailThreadDto>()));
        var (state, _) = CreateState(handler);
        Seed(state, CreateInbox());

        Assert.IsFalse(state.CanEmptySelectedMailbox);

        foreach (var (flags, expectedLabel) in new[]
                 {
                     (EmailState.TrashFlag, "Empty Trash"),
                     (EmailState.SpamFlag, "Empty Spam"),
                 })
        {
            state.Mailboxes.Clear();
            state.Mailboxes.Add(new EmailMailboxDto
            {
                Id = Guid.CreateVersion7(),
                AccountId = AccountId,
                DisplayName = expectedLabel["Empty ".Length..],
                SyncFlags = flags,
            });
            state.SelectedMailboxId = state.Mailboxes[0].Id;

            Assert.IsTrue(state.CanEmptySelectedMailbox);
            Assert.AreEqual(expectedLabel, state.EmptySelectedMailboxLabel);
        }
    }

    [TestMethod]
    public async Task RequestEmptyMailbox_Confirmed_DeletesTheFolderAndRefreshesIt()
    {
        var trash = CreateInbox();
        trash = new EmailMailboxDto
        {
            Id = trash.Id,
            AccountId = AccountId,
            DisplayName = "Trash",
            SyncFlags = EmailState.TrashFlag,
        };
        var handler = CreateRouter(Envelope(new[] { trash }), Envelope(Array.Empty<EmailThreadDto>()));
        var (state, _) = CreateState(handler);
        Seed(state, trash);
        state.Threads.Add(CreateThread());

        state.RequestEmptyMailbox();
        Assert.IsNotNull(state.Confirm);
        Assert.AreEqual("Empty Trash", state.Confirm!.ConfirmLabel);
        Assert.IsTrue(state.Confirm.Danger);

        await state.AcceptConfirmAsync();

        var deleteIndex = handler.Requests.FindIndex(
            request => request.EndsWith($"/mailboxes/{trash.Id}/messages", StringComparison.Ordinal));
        Assert.IsTrue(deleteIndex >= 0, "the empty-folder endpoint must be called");
        Assert.AreEqual(HttpMethod.Delete, handler.Methods[deleteIndex]);
        Assert.AreEqual(0, state.Threads.Count, "the folder is re-read after emptying");
        Assert.IsTrue(state.BannerIsSuccess);
    }

    private static (EmailState State, List<int> Notifications) CreateState(StubHttpMessageHandler handler)
    {
        var api = new EmailApi(new ModuleApiClient(new HttpClient(handler) { BaseAddress = new Uri("http://module.local/") }));
        var bridge = new ModuleFrameBridge(new Mock<IJSRuntime>().Object);
        var state = new EmailState(api, bridge, new StubNavigationManager());
        var notifications = new List<int>();
        state.Changed += () => notifications.Add(1);
        return (state, notifications);
    }

    private static void Seed(EmailState state, EmailMailboxDto inbox)
    {
        state.Accounts.Add(new EmailAccountDto
        {
            Id = AccountId,
            DisplayName = "Work",
            EmailAddress = "work@example.com",
        });
        state.SelectedAccountId = AccountId;
        state.Mailboxes.Add(inbox);
        state.SelectedMailboxId = inbox.Id;
    }

    private static EmailMailboxDto CreateInbox() => new()
    {
        Id = Guid.CreateVersion7(),
        AccountId = AccountId,
        DisplayName = "Inbox",
        SyncFlags = EmailState.InboxFlag,
    };

    private static EmailThreadDto CreateThread() => new()
    {
        Id = Guid.CreateVersion7(),
        AccountId = AccountId,
        Subject = "Hello",
        MessageCount = 2,
        LastMessageAt = new DateTime(2026, 12, 1, 18, 5, 0, DateTimeKind.Utc),
    };

    private static string Envelope(object data) =>
        JsonSerializer.Serialize(new { success = true, data }, new JsonSerializerOptions(JsonSerializerDefaults.Web));

    private static StubHttpMessageHandler CreateRouter(string mailboxes, string threads) =>
        new(request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            var json = path.EndsWith("/mailboxes", StringComparison.Ordinal) ? mailboxes
                : path.Contains("/threads", StringComparison.Ordinal) ? threads
                : """{"success":true,"data":{}}""";

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json"),
            };
        });
}
