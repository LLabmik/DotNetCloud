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

    [TestMethod]
    public async Task RefreshVisibleFolderAsync_NewThreadInInbox_PlaysNewMailSoundOnce()
    {
        var inbox = CreateInbox();
        var existing = CreateThread();
        var arriving = CreateThread();
        var threadPolls = 0;
        var handler = new StubHttpMessageHandler(request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            var json = path.EndsWith("/mailboxes", StringComparison.Ordinal)
                ? Envelope(new[] { inbox })
                : path.Contains("/threads", StringComparison.Ordinal)
                    ? Envelope(threadPolls++ == 0
                        ? new[] { existing }
                        : new[] { existing, arriving })
                    : """{"success":true,"data":{}}""";

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json"),
            };
        });

        var sound = new RecordingSoundPlayer();
        var (state, _) = CreateState(handler, sound);
        Seed(state, inbox);
        state.View = EmailView.Mailbox;

        await state.RefreshVisibleFolderAsync();
        Assert.AreEqual(0, sound.Plays, "the first look at a folder only sets the baseline");

        await state.RefreshVisibleFolderAsync();
        Assert.AreEqual(1, sound.Plays, "a new thread in the inbox must chime once");
        Assert.AreEqual(2, state.Threads.Count);

        await state.RefreshVisibleFolderAsync();
        Assert.AreEqual(1, sound.Plays, "an unchanged poll must not chime again");
    }

    [TestMethod]
    public async Task RefreshVisibleFolderAsync_NewMessageInExistingThread_PlaysNewMailSound()
    {
        var inbox = CreateInbox();
        var thread = CreateThread();
        var updated = new EmailThreadDto
        {
            Id = thread.Id,
            AccountId = thread.AccountId,
            Subject = thread.Subject,
            MessageCount = thread.MessageCount + 1,
            LastMessageAt = new DateTime(2026, 12, 1, 18, 10, 0, DateTimeKind.Utc),
        };
        var threadPolls = 0;
        var handler = new StubHttpMessageHandler(request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            var json = path.EndsWith("/mailboxes", StringComparison.Ordinal)
                ? Envelope(new[] { inbox })
                : path.Contains("/threads", StringComparison.Ordinal)
                    ? Envelope(threadPolls++ == 0
                        ? new[] { thread }
                        : new[] { updated })
                    : """{"success":true,"data":{}}""";

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json"),
            };
        });

        var sound = new RecordingSoundPlayer();
        var (state, _) = CreateState(handler, sound);
        Seed(state, inbox);
        state.View = EmailView.Mailbox;

        await state.RefreshVisibleFolderAsync();
        await state.RefreshVisibleFolderAsync();

        Assert.AreEqual(1, sound.Plays, "a reply arriving in an open thread must chime");
    }

    [TestMethod]
    public async Task RefreshVisibleFolderAsync_NewThreadInSentFolder_DoesNotPlaySound()
    {
        var sent = new EmailMailboxDto
        {
            Id = Guid.CreateVersion7(),
            AccountId = AccountId,
            DisplayName = "Sent Items",
            SyncFlags = EmailState.SentFlag,
        };
        var threadPolls = 0;
        var handler = new StubHttpMessageHandler(request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            var json = path.EndsWith("/mailboxes", StringComparison.Ordinal)
                ? Envelope(new[] { sent })
                : path.Contains("/threads", StringComparison.Ordinal)
                    ? Envelope(threadPolls++ == 0
                        ? Array.Empty<EmailThreadDto>()
                        : new[] { CreateThread() })
                    : """{"success":true,"data":{}}""";

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json"),
            };
        });

        var sound = new RecordingSoundPlayer();
        var (state, _) = CreateState(handler, sound);
        Seed(state, sent);
        state.View = EmailView.Mailbox;

        await state.RefreshVisibleFolderAsync();
        await state.RefreshVisibleFolderAsync();

        Assert.AreEqual(0, sound.Plays, "the user's own sent items are not incoming mail");
    }

    [TestMethod]
    public async Task SyncAccountAsync_NewMailFetchedBySync_PlaysSound()
    {
        var inbox = CreateInbox();
        var existing = CreateThread();
        var arriving = CreateThread();
        var synced = false;
        var handler = new StubHttpMessageHandler(request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (request.Method == HttpMethod.Post && path.EndsWith("/sync", StringComparison.Ordinal))
            {
                synced = true;
                return JsonResponse(Envelope(new { syncing = true }));
            }

            var json = path.EndsWith("/mailboxes", StringComparison.Ordinal)
                ? Envelope(new[] { inbox })
                : path.Contains("/threads", StringComparison.Ordinal)
                    ? Envelope(synced ? new[] { existing, arriving } : new[] { existing })
                    : """{"success":true,"data":{}}""";

            return JsonResponse(json);
        });

        var sound = new RecordingSoundPlayer();
        var (state, _) = CreateState(handler, sound);
        Seed(state, inbox);
        state.View = EmailView.Mailbox;

        await state.RefreshVisibleFolderAsync();
        Assert.AreEqual(0, sound.Plays, "the first look at the folder sets the baseline");

        await state.SyncAccountAsync();

        Assert.AreEqual(1, sound.Plays, "mail brought in by a manual sync must chime too");
        Assert.AreEqual(2, state.Threads.Count);
    }

    [TestMethod]
    public async Task AutoRefreshLoop_StaleAccount_SyncsAndPlaysSoundForNewMail()
    {
        var inbox = CreateInbox();
        var existing = CreateThread();
        var arriving = CreateThread();
        var synced = false;
        var oldSync = DateTime.UtcNow.AddHours(-2);
        var handler = new StubHttpMessageHandler(request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (request.Method == HttpMethod.Post && path.EndsWith("/sync", StringComparison.Ordinal))
            {
                synced = true;
                return JsonResponse(Envelope(new { syncing = true }));
            }

            if (path.EndsWith("/mailboxes", StringComparison.Ordinal))
            {
                var mailbox = inbox with { LastSyncedAt = synced ? DateTime.UtcNow : oldSync };
                return JsonResponse(Envelope(new[] { mailbox }));
            }

            if (path.Contains("/threads", StringComparison.Ordinal))
            {
                return JsonResponse(Envelope(
                    synced ? new[] { existing, arriving } : new[] { existing }));
            }

            return JsonResponse("""{"success":true,"data":{}}""");
        });

        var sound = new RecordingSoundPlayer();
        var (state, _) = CreateState(handler, sound);
        Seed(state, inbox);
        state.View = EmailView.Mailbox;
        state.AutoRefreshInterval = TimeSpan.FromMilliseconds(25);
        state.SyncIfStaleAfter = TimeSpan.FromMilliseconds(1);

        state.StartAutoRefresh();
        try
        {
            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (sound.Plays == 0 && DateTime.UtcNow < deadline)
            {
                await Task.Delay(20);
            }
        }
        finally
        {
            state.StopAutoRefresh();
        }

        Assert.AreEqual(1, sound.Plays, "a stale account must be synced by the poll and chime");
        Assert.IsTrue(handler.Methods.Contains(HttpMethod.Post), "the poll must start a sync");
    }

    [TestMethod]
    public void AutoRefreshInterval_Default_IsFiveSeconds()
    {
        var handler = CreateRouter(
            Envelope(Array.Empty<EmailMailboxDto>()),
            Envelope(Array.Empty<EmailThreadDto>()));
        var (state, _) = CreateState(handler);

        Assert.AreEqual(
            TimeSpan.FromSeconds(5),
            state.AutoRefreshInterval,
            "IDLE-synced mail must appear within seconds without pressing Sync now");
    }

    [TestMethod]
    public async Task AutoRefreshLoop_IdleWatchedAccount_DoesNotTriggerPollSync()
    {
        var inbox = CreateInbox() with { LastSyncedAt = DateTime.UtcNow.AddHours(-2) };
        var existing = CreateThread();
        var handler = new StubHttpMessageHandler(request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/mailboxes", StringComparison.Ordinal))
            {
                return JsonResponse(Envelope(new[] { inbox }));
            }

            if (path.Contains("/threads", StringComparison.Ordinal))
            {
                return JsonResponse(Envelope(new[] { existing }));
            }

            return JsonResponse("""{"success":true,"data":{}}""");
        });

        var sound = new RecordingSoundPlayer();
        var (state, _) = CreateState(handler, sound);
        Seed(state, inbox);
        state.Accounts[0] = state.Accounts[0] with { IsIdleWatched = true };
        state.View = EmailView.Mailbox;
        state.AutoRefreshInterval = TimeSpan.FromMilliseconds(25);
        state.SyncIfStaleAfter = TimeSpan.FromMilliseconds(1);

        state.StartAutoRefresh();
        try
        {
            await Task.Delay(200);
        }
        finally
        {
            state.StopAutoRefresh();
        }

        Assert.IsFalse(
            handler.Methods.Contains(HttpMethod.Post),
            "an account pushed over IMAP IDLE must not be poll-synced by the UI");
        Assert.AreEqual(0, sound.Plays);
    }

    [TestMethod]
    public async Task InitializeAsync_LoadsModuleVersionForHelpPage()
    {
        var inbox = CreateInbox() with { LastSyncedAt = DateTime.UtcNow };
        var handler = new StubHttpMessageHandler(request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/api/info", StringComparison.Ordinal))
            {
                return JsonResponse(
                    """{"module":"dotnetcloud.email","version":"1.2.9","status":"running"}""");
            }

            if (path.EndsWith("/accounts", StringComparison.Ordinal))
            {
                return JsonResponse(Envelope(new[]
                {
                    new EmailAccountDto { Id = AccountId, DisplayName = "Work", EmailAddress = "work@example.com" },
                }));
            }

            if (path.EndsWith("/mailboxes", StringComparison.Ordinal))
            {
                return JsonResponse(Envelope(new[] { inbox }));
            }

            if (path.Contains("/threads", StringComparison.Ordinal))
            {
                return JsonResponse(Envelope(Array.Empty<EmailThreadDto>()));
            }

            if (path.EndsWith("/rules", StringComparison.Ordinal))
            {
                return JsonResponse(Envelope(Array.Empty<object>()));
            }

            if (path.Contains("gmail/oauth/status", StringComparison.Ordinal))
            {
                return JsonResponse(Envelope(new { configured = false }));
            }

            return JsonResponse("""{"success":true,"data":{}}""");
        });

        var (state, _) = CreateState(handler);
        await state.InitializeAsync();

        Assert.AreEqual("1.2.9", state.ModuleVersion);
    }

    private static HttpResponseMessage JsonResponse(string json) =>
        new(HttpStatusCode.OK)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };

    private sealed class RecordingSoundPlayer : IEmailSoundPlayer
    {
        public int Plays { get; private set; }

        public ValueTask PlayNewMailAsync()
        {
            Plays++;
            return ValueTask.CompletedTask;
        }
    }

    private static (EmailState State, List<int> Notifications) CreateState(
        StubHttpMessageHandler handler,
        IEmailSoundPlayer? soundPlayer = null)
    {
        var api = new EmailApi(new ModuleApiClient(new HttpClient(handler) { BaseAddress = new Uri("http://module.local/") }));
        var bridge = new ModuleFrameBridge(new Mock<IJSRuntime>().Object);
        var state = new EmailState(api, bridge, new StubNavigationManager(), soundPlayer);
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
