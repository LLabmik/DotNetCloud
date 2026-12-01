# Plan: Email Module — Icon, Navigation, Live Refresh, Sync Cadence, Folders, Timestamps

> **Version:** 1.3
> **Created:** 2026-11-30
> **Status:** Implemented, unit-verified and live-verified (2026-12-01)
> **Branch:** `fix/email-module`

---

## TL;DR

| #   | Reported symptom                                                      | Root cause                                                                                                                                                                                                                                                                     | Fix                                                                                                                                                                                   |
| --- | --------------------------------------------------------------------- | ------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------ | ------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| 1   | Drafts folder icon does not render                                    | `MailboxIcon()` returns `"draft"`; `MaterialSvgIcons` has no `draft`/`drafts` path, so `MaterialIcon` falls back to printing the word **draft**                                                                                                                                | Add the official `drafts` path to `MaterialSvgIcons`, emit `"drafts"` (plus alias)                                                                                                    |
| 2   | Opening a message then **Back** hangs on _"Loading messages…"_        | `ThreadDetailPanel.Back()` mutates `EmailState` directly and never raises `Changed`, so the parent page never re-renders its panel switch; the thread panel re-renders itself with `SelectedThread == null` (its "no thread" branch is literally the text _Loading messages…_) | Move the transition into `EmailState.CloseThreadAsync()` which notifies, then refresh the folder                                                                                      |
| 3   | How often do we sync with IMAP?                                       | Core `EmailSyncScheduler` scans every **5 min** (hard-coded), each account is due when `UpdatedAt` is ≥ 5 min old → 5–10 min worst case. Manual _Sync now_ only. No IMAP IDLE.                                                                                                 | Make the cadence configurable (`Email:Sync`), set `LastSyncedAt`, sync-on-open when stale; optional single-session sync before lowering the interval                                  |
| 4   | New mail only shows after manual refresh                              | The module UI has **no** polling, no SSE, and the sync publishes no "message received" event; `Threads` is loaded only on folder select / initial load                                                                                                                         | 30 s visible-folder poll with change detection + sync-on-open + refresh after actions                                                                                                 |
| 5   | No way to create folders / subfolders                                 | No provider method, no service method, no REST endpoint, no UI                                                                                                                                                                                                                 | `IEmailProvider.CreateMailboxAsync` (IMAP `CreateAsync`, Gmail `Labels.Create`), service + `POST …/mailboxes`, "New folder" UI with parent picker; store folder depth for indentation |
| 6   | Discarding a new message should return to the last folder and refresh | `ComposePanel.Discard()` has the **same** defect as #2: direct state writes, no `Changed`, no refresh                                                                                                                                                                          | `EmailState.DiscardComposeAsync()` → clear draft, `View = Mailbox`, notify, refresh                                                                                                   |
| 7   | Thread row right side shows an unexplained **1** and **Nov 30**       | `ThreadListPanel.razor:29-33` renders `thread.MessageCount` as a bare, unlabelled number and `FormatListDate()` — a date-only `ToLocalTime()` string that never shows a time and ignores the user's clock preference                                                           | Label the count, and render the timestamp through the shared time control (time today, date otherwise, full date+time tooltip)                                                        |

`SelectedMailboxId` is already preserved across compose/discard, so "redisplay last shown folder" only needs the notification + a reload.

---

## Findings (evidence)

### 1. Drafts icon

- `src/Modules/Email/DotNetCloud.Modules.Email.Web/Pages/Email.razor.cs:88` — `MailboxIcon()` returns `"draft"` for `DraftsFlag`.
- `src/UI/DotNetCloud.UI.Shared/Components/DataDisplay/MaterialSvgIcons.cs` — 161 icons, **no** `draft` and no `drafts` (verified by comparing every icon the Email UI emits against the map).
- `MaterialIcon.razor` renders `svgPath is null` as `<span class="material-icon--fallback">@Icon</span>` → the literal word "draft" appears in the sidebar (small, unstyled — reads as "no icon").
- All other Email icons (`move_to_inbox`, `outbox`, `inbox`, `delete`, `block`, `inventory_2`, `folder`, `chevron_*`, attachment-type icons, …) **do** exist in the map.
- Exchange for this class of bug: `tests/DotNetCloud.UI.Shared.Tests/MaterialSvgIconsTests.cs` already has per-feature `[DataRow]` guard lists, but none for Email.

### 2. Back hangs on "Loading messages…"

- `src/Modules/Email/DotNetCloud.Modules.Email.Web/UI/ThreadDetailPanel.razor.cs:19-25`:

  ```csharp
  private void Back()
  {
      State.SelectedThread = null;
      State.Messages.Clear();
      State.View = EmailView.Mailbox;   // no NotifyChanged()
  }
  ```

- `EmailState.NotifyChanged()` (`EmailState.cs:944`) is the only thing that raises `Changed`, which `EmailPanelBase` uses to re-render `Email.razor` and its `@switch (State.View)`.
- Blazor re-renders **only the component that handled the event** (plus descendants) — the `Email` page that owns the panel switch is _not_ re-rendered. So `ThreadDetailPanel` re-renders itself, `SelectedThread` is now `null`, and its first branch (`ThreadDetailPanel.razor:3-6`) renders _"Loading messages…"_. Exactly the reported symptom.
- Same latent defect (not yet reported, but broken):
  - `UI/WelcomePanel.razor:16` — `@onclick="() => State.View = EmailView.AddAccount"` (child panel → parent never re-renders → button appears dead).
  - `UI/ComposePanel.razor.cs:18-22` — `Discard()` (issue #6).
- Direct writes from **`Pages/Email.razor` itself** (Account button, Help, `Confirm = null`) are safe by accident — the page is the event-rendering component.

### 3. IMAP sync cadence

- `src/Core/DotNetCloud.Core.Server/Services/EmailSyncScheduler.cs:40-49`:

  | Constant          | Value                                           | Effect                                                    |
  | ----------------- | ----------------------------------------------- | --------------------------------------------------------- |
  | `ScanInterval`    | 5 min (`static readonly`, **not configurable**) | how often the core asks the module which accounts are due |
  | `StartupDelay`    | 45 s                                            | first scan after core start                               |
  | `SyncCallTimeout` | 2 min                                           | per-account gRPC deadline                                 |

- `ListSyncCandidatesAsync(minAge)` (`EmailSyncService.cs:47`) selects accounts with `UpdatedAt <= now - minAge`, and the scheduler passes `MinAgeSeconds = ScanInterval` (`EmailSyncScheduler.cs:130`) → an account syncs once per 5 min; because the scan and the cutoff share the same 5 min, the observable delay is **5–10 min**.
- `EmailSyncService.SyncAccountInternalAsync` (`EmailSyncService.cs:170`) loops every DB mailbox and calls `provider.SyncMailboxAsync` per mailbox; `ImapSmtpEmailProvider` opens a **new IMAP connection per call** (`ConnectImapAsync` at lines 52, 78, 443, 489). A 8-folder account = **9 logins per sync**.
- `EmailMailbox.LastSyncedAt` is **never written** — the column, the DTO field and `SyncCandidate.LastSyncedAt` are always `null` (bookkeeping gap; also blocks a "sync if stale" decision in the UI).
- No IMAP IDLE (`MailKit` supports it, unused). Manual _Sync now_ → `POST accounts/{id}/sync` executes a full sync inline.

**Recommendation:** match Nextcloud's model — periodic poll (5 min default, configurable), plus an immediate sync when a user opens the app and the account is stale. IMAP IDLE is a later enhancement, not a prerequisite.

### 4. New messages do not appear automatically

- `EmailState` loads mailboxes/threads only in `InitializeAsync`, `SelectAccountAsync`, `SelectMailboxAsync` and after `SendAsync` / `SyncAccountAsync`. There is **no timer, no SSE subscription**.
- The module UI _can_ do SSE (`ModuleStreamClient` exists, the AI module streams through the same proxy at `AiChatController.StreamMessage`), but the Email host has no stream endpoint.
- `EmailMessageReceivedEvent` is declared, listed in the manifest, and subscribed by a log-only handler — but **nothing publishes it**; the IMAP sync publishes only `SearchIndexRequestEvent`. So no push channel exists even server-side.
- Therefore: mail arrives in the DB after a sync, and the UI shows it only when the user changes folder/account, hits _Sync now_, or reloads the frame.

**Chosen design:** client-side polling of the **visible folder** (30 s) with change detection, no banner noise, plus a refresh after every user action. It is cheap — both calls are local EF queries on the module host — and needs no new endpoint, no proxy streaming and no event fan-out. SSE can replace polling later without changing the UI contract (`RefreshVisibleFolderAsync`).

### 5. No folder creation

- `IEmailProvider` (`src/Modules/Email/DotNetCloud.Modules.Email/Services/IEmailProvider.cs`) has `ListMailboxesAsync` but no create.
- `EmailController` exposes `GET accounts/{id}/mailboxes` only (`EmailController.cs:196`).
- `IEmailAccountService` has no create-mailbox method.
- `EmailMailbox` has no parent/depth column; `ImapSmtpEmailProvider.MapFolderToMailbox` (line 785) stores `ProviderId = folder.FullName`, `DisplayName = folder.Name` (leaf only) — nested folders are flattened and two leaves with the same name are indistinguishable in the sidebar.
- The sidebar (`Pages/Email.razor:47-70`) renders a flat list with no create affordance.
- Gmail: "folders" are labels; nesting exists only as a `/`-separated name.

### 6. Discard compose

- `UI/ComposePanel.razor.cs:18-22` writes `State.Compose = null; State.View = EmailView.Mailbox;` directly (no notify, no refresh). Both the ✕ and the _Discard_ button call it.
- `BeginCompose` does not clear `SelectedMailboxId`, so the last folder is still selected — only the re-render and the reload are missing.

### 7. Thread row right side: "1 Nov 30"

- `UI/ThreadListPanel.razor:29-33`: `<span class="thread-count">@thread.MessageCount</span>` is a bare number — no label, no tooltip, no `aria-label` — followed by `@FormatListDate(thread.LastMessageAt)`.
  - **The `1` is `EmailThreadDto.MessageCount`**: how many messages are grouped in that conversation. It is not unread count (nothing surfaces `IsRead`), not an index.
- `ThreadListPanel.razor.cs` — `FormatListDate` does `local.ToString("MMM dd")`: a date with no year and never a time, formatted from `DateTime.ToLocalTime()` with no clock-format preference and no full value on hover.
- `ThreadDetailPanel.razor.cs` — `FormatDate` does `local.ToString("g", CultureInfo.CurrentCulture)`; same `ToLocalTime()` problem and invariant-English output in the module bundle.
- **`ToLocalTime()` is not the viewer's zone in this frame.** `DotNetCloud.Modules.Email.Web.csproj` sets `<InvariantGlobalization>true</InvariantGlobalization>` and does not load all globalization data, so `TimeZoneInfo.Local` is UTC and `TimeZoneInfo.FindSystemTimeZoneById("America/Chicago")` throws `TimeZoneNotFoundException` — exactly the failure `BrowserTimeProvider` exists to avoid (repo memory `DotNetCloud-browser-time-provider.md`).
- The frame also cannot read the shell's preference itself: opaque origin (no cookies, no `localStorage`) and no `dotnetcloud.getTimezone` helper in the module bundle.
- **What already exists** (`src/UI/DotNetCloud.UI.Shared`): `Services/BrowserTimeProvider` (`FormatTime`, `FormatDateTime`, `TimeFormatPattern`, `ToLocal`), `Services/UserTimeFormat` (12h/24h setting `dotnetcloud.ui`/`timeFormat`) and `Components/DataDisplay/RelativeTimestamp` (relative + ISO tooltip). There is **no absolute** date/time control, and none of them is registered in the Email frame.
- **Frame contract gap**: `ModuleAppProtocol` `dnc:init`/`dnc:theme` payloads carry `{ role, moduleId, theme, locale, title }` only (`src/UI/DotNetCloud.UI.Web/wwwroot/js/module-app-host.js` `sendInit()`); `ModuleFrameBridge` exposes `Theme`/`Locale` only. No time zone, no clock preference.

---

## Steps

### Step 1 — Drafts icon (and an Email icon guard)

- ✓ Add `["drafts"]` to `MaterialSvgIcons` (`src/UI/DotNetCloud.UI.Shared/Components/DataDisplay/MaterialSvgIcons.cs`):
  `M21.99 8c0-.72-.37-1.35-.94-1.7L12 1 2.95 6.3C2.38 6.65 2 7.28 2 8v10c0 1.1.9 2 2 2h16c1.1 0 2-.9 2-2l-.01-8zM12 13 3.74 7.84 12 3l8.26 4.84L12 13z`
- ✓ Also map `["draft"]` to the same path (back-compat for module UIs packed against older names).
- ✓ `Pages/Email.razor.cs` `MailboxIcon()` → return `"drafts"`.
- ✓ Add `GetPath_IconUsedByEmailSidebar_ReturnsPathData` to `tests/DotNetCloud.UI.Shared.Tests/MaterialSvgIconsTests.cs` with `[DataRow]` for every dynamic Email name: `move_to_inbox, outbox, drafts, delete, block, inventory_2, folder, chevron_left, chevron_right, edit, person_add, settings, sync, help, mail, arrow_back, download, close, attach_file, image, picture_as_pdf, text_snippet, music_note, movie, article, table_chart, slideshow`.
- ✓ **Re-pack the SDK** (see Risks): bump `DotNetCloudSdkVersion` in `Directory.Packages.props`, run `pwsh ./scripts/pack-module-sdk.ps1 -Output .sdk-feed`, restore.

### Step 2 — Panel navigation goes through `EmailState` (fixes #2, #6 groundwork, Welcome button)

- ✓ `EmailState`: add transitions that notify (and refresh where appropriate):
  - ✓ `Task CloseThreadAsync()` — `SelectedThread = null; Messages.Clear(); View = Mailbox; NotifyChanged();` then `await RefreshVisibleFolderAsync()`.
  - ✓ `Task DiscardComposeAsync()` — `Compose = null; View = Mailbox; NotifyChanged();` then `await RefreshVisibleFolderAsync()`.
  - ✓ `void ShowAddAccount()` / `void ShowHelp()` — set `View`, notify.
  - ✓ `void DismissConfirm()` — `Confirm = null`, notify (replaces the inline write in `Email.razor`).
- ✓ `ThreadDetailPanel.Back()` → `await State.CloseThreadAsync()`.
- ✓ `ComposePanel.Discard()` → `await State.DiscardComposeAsync()`.
- ✓ `WelcomePanel.razor` "Add account" → `State.ShowAddAccount()`; `Email.razor` Account/Help buttons → the same methods.
- ✓ Cosmetic: the "no thread open" branch of `ThreadDetailPanel.razor` should say _No message selected_ (keep _Loading messages…_ only for `Messages.Count == 0` while a thread is set).
- ✓ Add a rule to `EmailState` docs ("panels never assign state fields; every transition is a method that notifies") and enforce by review.
- ✓ Tests (`tests/DotNetCloud.Modules.Email.Tests/EmailStateNavigationTests.cs` + a small harness, see Test plan): `CloseThreadAsync` clears the thread, returns to `Mailbox`, raises `Changed`; `DiscardComposeAsync` clears `Compose`, keeps `SelectedMailboxId`, raises `Changed`, reloads threads.

### Step 3 — Auto-refresh of the visible folder (fixes #4)

- ✓ `EmailState` additions:

  ```csharp
  /// <summary>How often the visible folder is re-read while the frame is open.</summary>
  public TimeSpan AutoRefreshInterval { get; set; } = TimeSpan.FromSeconds(30);

  public void StartAutoRefresh();                      // idempotent; PeriodicTimer loop, CTS owned by the state
  public void StopAutoRefresh();                       // cancel + dispose; called from Email.Dispose

  /// <summary>Re-reads mailboxes and the open folder's threads without banner chatter.</summary>
  public async Task RefreshVisibleFolderAsync(CancellationToken ct = default)
  {
      if (Busy || View != EmailView.Mailbox || SelectedAccount is not { } account) return;
      // 1. ListMailboxesAsync -> merge (new folders from other devices, LastSyncedAt)
      // 2. ListThreadsAsync(selected) -> replace only when the signature changed
      // 3. NotifyChanged() once, only if something changed
  }
  ```

  - Signature for change detection: ordered `(thread.Id, thread.MessageCount, thread.LastMessageAt)` + ordered `(mailbox.Id, DisplayName, SyncFlags, SortOrder)`.
  - **Never** route the poll through `RunAsync` (it clears `BannerText` and toggles `Busy`); swallow `ModuleApiException`/`HttpRequestException` silently (one debug-level trace is fine).
  - `System.Threading.PeriodicTimer` (tests inject a short interval or call `RefreshVisibleFolderAsync` directly; no real sleeping in tests — repo rule).

- ✓ `Email.razor.cs`: `OnAfterRenderAsync(firstRender)` → `State.StartAutoRefresh()`; override `Dispose` in the page to `State.StopAutoRefresh()` before `base.Dispose()`.
- ✓ Refresh after user actions that already reload (thread select → back, folder switch, send, sync) is covered by Step 2 + existing loads.
- ☐ Optional 3b: refresh when the frame regains visibility (small `wwwroot/js/emailVisibility.js` in `Email.Web` + `[JSInvokable]`), so returning to the tab is instant instead of waiting ≤ 30 s.
- ☐ Optional 3c (later): replace polling with a module SSE endpoint (`api/v1/email/events/stream`, `ModuleStreamClient`, publish `EmailMessageReceivedEvent` from sync). Not needed for this batch; polling keeps the contract.

### Step 4 — Sync cadence and freshness (answers #3, feeds #4)

- ✓ New `EmailSyncOptions` in `src/Core/DotNetCloud.Core.Server/Services/` (`ScanIntervalSeconds` 300, `MinAgeSeconds` 300, `StartupDelaySeconds` 45, `SyncCallTimeoutSeconds` 120) bound from `Email:Sync`; register with `builder.Services.Configure<EmailSyncOptions>(...)` next to `AddHostedService<EmailSyncScheduler>()` (`Program.cs:853`).
- ✓ `EmailSyncScheduler`: replace the three `static readonly` constants with the bound values (keep the current values as defaults so behaviour is unchanged until an admin opts in); pass `MinAgeSeconds` from options instead of `ScanInterval`.
- ✓ `EmailSyncService`: set `mailbox.LastSyncedAt = DateTime.UtcNow` after each successful `SyncMailboxAsync` (and only then) — makes the column, DTO field and `SyncCandidate.LastSyncedAt` meaningful.
- ✓ **Sync on open**: in `EmailState.SelectAccountAsync` / `InitializeAsync`, if the newest `LastSyncedAt` is `null` or older than `SyncIfStaleAfter` (2 min), fire `_api.SyncAccountAsync(account.Id)` **without awaiting** the folder load on it (start it, then poll/refresh 2–3 s later; ignore failures). This is what makes a just-opened app show mail from a second ago.
- ☐ Optional 4b (recommended before lowering the interval below ~2 min): single IMAP session per account sync — new `IEmailProvider.SyncAccountAsync(account, mailboxes, ct)` that connects once, lists folders and syncs each on the same `ImapClient` (cuts N+1 logins to 1). Keep `SyncMailboxAsync` for the manual single-folder path.
- ✓ Document the cadence in `docs/user/EMAIL.md` (_Syncing_): 5-minute default, configurable via `Email:Sync:ScanIntervalSeconds`, immediate sync when opening the app, manual _Sync now_.
- ✓ Tests (`tests/DotNetCloud.Core.Server.Tests/Services/EmailSyncSchedulerTests.cs` + `EmailSyncServiceTests`): options defaults are the documented values; a bound `ScanIntervalSeconds` is used for the scan and as `MinAgeSeconds`; `LastSyncedAt` is set after a mailbox sync (`EmailSyncServiceTests`).

### Step 5 — Create folders and subfolders (fixes #5)

**Data**

- ✓ `EmailMailbox`: add `int Depth` (0 = top level). Only used for sidebar indentation; no schema change to `ProviderId`.
- ✓ `EmailMailboxConfiguration`: nothing extra (unique `(AccountId, ProviderId)` already exists).
- ✓ EF migrations **both** providers: `AddEmailMailboxDepth` (`src/Modules/Email/DotNetCloud.Modules.Email.Data/Migrations`) and `..._AddEmailMailboxDepth_SqlServer` (`.../DotNetCloud.Modules.Email.Data.SqlServer/Migrations`), default 0, backfill 0.
- ✓ `MapFolderToMailbox` (IMAP): `Depth = parent chain length` (walk `folder.ParentFolder`, or count `/` segments of `FullName` when the parent is unavailable); Gmail: count `/` in the label name.
- ✓ `ListMailboxesAsync` (service): order by `Depth`, then `SortOrder`, then `DisplayName` (stable parent-above-child ordering).

**Provider**

- ✓ `IEmailProvider`: `Task<EmailMailbox> CreateMailboxAsync(EmailAccount account, string? parentProviderId, string name, CancellationToken ct = default);`
- ✓ IMAP: `GetFolder(...)`/namespace root → `await parent.CreateAsync(name, isTopLevel: parentProviderId is null, ct)` (MailKit) → return a `EmailMailbox` with `ProviderId = parent.FullName + delimiter + name`, `DisplayName = name`, `Depth = parent.Depth + 1`.
- ✓ Gmail: `service.Users.Labels.Create(new Label { Name = parent is null ? name : $"{parent}/{name}" })` → `MapLabelToMailbox`.
- ✓ Validation shared by both: name non-empty, ≤ 200 chars, no `\` and no namespace delimiter, no duplicate `(AccountId, ProviderId)`.

**Service + API**

- ✓ `IEmailAccountService.CreateMailboxAsync(Guid accountId, CreateEmailMailboxRequest request, CallerContext caller, CancellationToken ct)` — ownership check like `ListMailboxesAsync`, resolve parent (must belong to the same account), call the provider, upsert the row (`ProviderId` unique), return `EmailMailbox`.
- ✓ `EmailController`: `POST api/v1/email/accounts/{id:guid}/mailboxes` with `{ name, parentMailboxId? }` → `201 Created` + envelope; `400` validation, `404` account/mailbox, `409` duplicate. Error codes added to `ErrorCodes`.
- ✓ `EmailApi.CreateMailboxAsync(Guid accountId, string name, Guid? parentMailboxId, ct)`; `EmailMailboxDto` gains `Depth`.

**UI**

- ✓ Sidebar: a `+` (`MaterialIcon Icon="create_new_folder"` — already in the map) button in the _Folders_ section header; indentation via `padding-left` bound to `Depth` (CSS custom property `--depth`, rule in `wwwroot/css/app.css`).
- ✓ `EmailState`: `FolderDraft? NewFolder` (`Name`, `ParentId`, `Busy`), `BeginCreateFolder()`, `CreateFolderAsync()`, `CancelCreateFolder()`; on success reload mailboxes, select the new folder, banner _"Folder created."_
- ✓ Modal in `Pages/Email.razor` (same `overlay-backdrop`/`modal` markup as the confirm dialog): name field, _Create inside_ select (None = top level, default = currently selected folder, indented by depth), Create/Cancel. No `@code`, no `<style>` — code-behind + `.razor.css`.
- ☐ Optional 5b (later, separate plan): rename / delete folder, move message, unread badges (needs `IsRead` aggregation — the model already has `IsRead`).

### Step 6 — Docs

- ✓ `docs/user/EMAIL.md`: folders section (create + subfolders, Gmail label caveat), syncing section (cadence, config key, sync-on-open), auto-refresh note, and a note that dates/times follow the profile clock setting in the viewer's own time zone.
- ✓ This plan: flip boxes as steps land; add a _Verification log_ subsection with the live check.
- ✓ Update `/docs/IMPLEMENTATION_CHECKLIST.md` and `/docs/MASTER_PROJECT_PLAN.md` (targeted edits) when the batch is implemented.

### Step 7 — Timestamps and thread-row metadata (fixes #7)

**Display rules (recommended)**

- Thread row right side: `HH:mm` / `h:mm tt` when the last message is **today**, `MMM d` within the current year, `MMM d, yyyy` otherwise; `title` carries the full ISO value.
- Count badge: `title`/`aria-label` "N messages"; **rendered only when `MessageCount > 1`** (decided 2026-11-30 — a one-message thread shows no badge, so a stray number can never appear). Keep it in the same `.thread-meta` row:

  ```razor
  @if (thread.MessageCount > 1)
  {
      <span class="thread-count" title="@thread.MessageCount messages" aria-label="@thread.MessageCount messages">@thread.MessageCount</span>
  }
  ```

- Message header: full date **and** time (`MMM d, yyyy` + clock per preference) with an ISO `title`.
- Every stored value is UTC (`DateReceived`, `LastMessageAt`, `CreatedAt`); conversion happens in the browser, never via `DateTime.ToLocalTime()`.

**Plumbing (this is the part that does not exist yet)**

- ✓ Extend the frame payload: `module-app-host.js` `sendInit()` (and the theme re-send) adds `timeZone: Intl.DateTimeFormat().resolvedOptions().timeZone` and `hour12`; `ModuleAppHost.razor.cs` mount options pass the shell's `BrowserTimeProvider.Use24HourClock` (the shell already applies the user's `timeFormat` setting in `MainLayout`).
- ✓ `ModuleFrameBridge` (SDK): expose `TimeZoneId` and `Use24HourClock`, set from the init/theme messages; `dncModuleBridge.js` / `dncModuleFrame.js` forward both fields.
- ✓ New shared control `UI/Components/DataDisplay/LocalTimestamp.razor(.cs)`: `[Parameter] DateTime? Utc`, `Kind` (`Auto` / `Time` / `DateAndTime`), `CssClass`; renders an ISO `title` and formats through a new `ModuleTimeFormatter` (SDK, browser-safe) that asks JS for the UTC offset **of that instant** (`new Date(iso).getTimezoneOffset()`, memoised per hour bucket) — DST-correct without ICU. Inject a `TimeProvider` for the today/this-year boundaries (repo rule: no sleeping in tests).
- ✓ `Email.Web/Program.cs`: register the bridge-backed formatter; panels inject it.
- ✓ `ThreadListPanel.razor`: replace lines 29-33 → count badge only when `MessageCount > 1` (labelled) + `<LocalTimestamp Utc="thread.LastMessageAt" Kind="Auto" />`; delete `FormatListDate`.
- ✓ `ThreadDetailPanel.razor`: `<LocalTimestamp Utc="@(entry.Message.DateReceived ?? entry.Message.CreatedAt)" Kind="DateAndTime" />`; delete `FormatDate`.
- ✓ Tests: formatter (fixed offset → expected text, 12h/24h, today vs older via injected clock), SDK protocol tests for the new payload fields, Email UI-asset guards.
- ☐ Optional 7b: unread marker on the row (needs an `IsRead` aggregation in `ListThreads`) — see Open decisions.

### Step 8 — Verification (must all pass before any commit)

- ✓ `dotnet build DotNetCloud.CI.slnf`
- ✓ `dotnet test tests/DotNetCloud.Modules.Email.Tests` (109/109)
- ✓ `dotnet test tests/DotNetCloud.UI.Shared.Tests` (301/301)
- ✓ `dotnet test tests/DotNetCloud.Core.Server.Tests --filter EmailSyncScheduler` (14/14 with the host-theme guards)
- ✓ `bash scripts/check-blazor-standards.sh`
- ✓ SDK re-pack (`0.7.6`) and module `.dncpkg` publish (`1.2.3`, signed with `store-2027`, live on the store)
- ✓ Live click-through on the deployment (verified 2026-12-01): Drafts icon renders; open message → Back returns to the folder with the list; new mail arrives without a manual refresh (≤ cadence + 30 s); discard returns to the last folder, refreshed; create folder and subfolder appear nested after creation; thread row shows a time for today's mail and a full date+time tooltip in the **viewer's** zone, flipping between 12h and 24h when the profile clock setting changes. Live verification is **required** — unit tests missed 8 defects in a previous module conversion.

---

### Verification log (2026-12-01)

| Check | Result |
| --- | --- |
| `dotnet build DotNetCloud.CI.slnf` | ✓ 0 warnings, 0 errors |
| `dotnet build src/Modules/Email/DotNetCloud.Modules.Email.Host` | ✓ against SDK `0.7.6` |
| `dotnet test tests/DotNetCloud.Modules.Email.Tests` | ✓ 109 passed |
| `dotnet test tests/DotNetCloud.UI.Shared.Tests` | ✓ 301 passed |
| `dotnet test tests/DotNetCloud.Modules.Sdk.Tests` | ✓ 56 passed |
| `dotnet test tests/DotNetCloud.Core.Server.Tests --filter "EmailSyncScheduler|ModuleAppHostTheme"` | ✓ 14 passed |
| `bash scripts/check-blazor-standards.sh` | ✓ no violations |
| SDK re-pack (`pack-module-sdk.ps1 -Version 0.7.6`) + `DotNetCloudSdkVersion` bump | ✓ |
| EF migrations `AddEmailMailboxDepth` (PostgreSQL) and `AddEmailMailboxDepth_SqlServer` | ✓ generated |
| Live click-through on the deployment | ✓ 2026-12-01 on the dev instance — user-confirmed ("working good") |
| Email `.dncpkg` publish | ✓ `1.2.3` packed and signed with `store-2027`; catalogue rebuilt and verified locally, package + index copied to the store host, and the live index hash, package hash and signature bytes verified |

---

## Test plan

| Area                   | Test                                                                             | Where                              |
| ---------------------- | -------------------------------------------------------------------------------- | ---------------------------------- |
| Icon                   | `GetPath_IconUsedByEmailSidebar_ReturnsPathData` (`[DataRow]` for all 27 names)  | `DotNetCloud.UI.Shared.Tests`      |
| Back                   | `CloseThreadAsync_ClearsThread_RaisesChangedAndReturnsToMailbox`                 | `EmailStateTests` (new harness)    |
| Discard                | `DiscardComposeAsync_KeepsSelectedMailbox_RefreshesThreads_RaisesChanged`        | `EmailStateTests`                  |
| Refresh                | `RefreshVisibleFolderAsync_NewThreadFromHost_ReplacesListAndNotifies`            | `EmailStateTests`                  |
| Refresh                | `RefreshVisibleFolderAsync_NoChange_DoesNotNotify`                               | `EmailStateTests`                  |
| Refresh                | `RefreshVisibleFolderAsync_WhileBusy_IsSkipped`                                  | `EmailStateTests`                  |
| Create folder (client) | `CreateMailboxAsync_PostsNameAndParentToTheMailboxPath`                          | `EmailApiTests`                    |
| Create folder (server) | valid → 201 + row; duplicate → 409; foreign parent → 404; empty/slash name → 400 | `EmailApiTests` / controller suite |
| Sync cadence           | options defaults; bound interval used for scan + min age                         | `EmailSyncSchedulerTests`          |
| Sync bookkeeping       | `LastSyncedAt` set on success, untouched on failure                              | `EmailSyncServiceTests`            |

**Timestamp tests**

| Area              | Test                                                                                 | Where                             |
| ----------------- | ------------------------------------------------------------------------------------ | --------------------------------- |
| Thread row format | `FormatThreadTimestamp_TodayShowsTime_OlderShowsDate_WithInjectedClock`              | `DotNetCloud.UI.Shared.Tests`     |
| Clock preference  | `FormatTime_Hour12Preference_UsesAmPm` / `_Hour24Preference_UsesTwentyFourHour`      | `DotNetCloud.UI.Shared.Tests`     |
| Zone conversion   | `Format_UsesTheOffsetSuppliedForThatInstant` (DST boundary: 15:00Z winter vs summer) | `DotNetCloud.UI.Shared.Tests`     |
| Frame context     | `Init_PayloadCarriesTimeZoneAndClockPreference`; bridge exposes both afterwards      | `DotNetCloud.Modules.Sdk.Tests`   |
| Email assets      | `ThreadList_ShowsCountLabelAndLocalTimestamp_NotFormatListDate`                      | `DotNetCloud.Modules.Email.Tests` |

**`EmailState` test harness** (new, small): real `ModuleApiClient` over `StubHttpMessageHandler` (already in the project, path-routed responder) + real `EmailApi` + a stub `IJSRuntime` for `ModuleFrameBridge` + a `NavigationManager` stub for `BaseUri`; subscribe to `Changed` and count notifications. No timers, no sleeps.

---

## Risks & gotchas

1. **`MaterialIcon` lives in the SDK NuGet package.** `DotNetCloud.UI.Shared` reaches `Email.Web` through `DotNetCloud.Modules.Sdk` (`DotNetCloudSdkVersion` in `Directory.Packages.props:197`, currently `0.7.5`, restored from `.sdk-feed`). The icon fix is **not visible** until `scripts/pack-module-sdk.ps1` re-packs and the version is bumped — the same applies to any icon added later. Re-pack the Email `.dncpkg` and re-deploy afterwards.
2. **Blazor re-render semantics** are the actual bug class here: a child component's event handler never re-renders its parent. Any future panel must call an `EmailState` method, never assign fields. Consider making the setters of `View`/`SelectedThread`/`Compose` private to enforce this at compile time.
3. **Polling must not fight the user**: skip while `Busy` or composing; do not clear the banner; do not touch `SelectedThread`; replace lists only on real change (otherwise the thread list re-renders every 30 s and can reset scroll position).
4. **IMAP login budget**: lowering the scan interval multiplies logins (currently N+1 per sync). Land the single-session refactor (4b) before recommending anything below ~2 min, or providers will throttle.
5. **Timestamps**: `LastSyncedAt`, `DateReceived` and `CreatedAt` are UTC; keep `DateTimeKind.Utc`. The module frame **must not** use `DateTime.ToLocalTime()` or `TimeZoneInfo`: `Email.Web` builds with `InvariantGlobalization=true`, so `TimeZoneInfo.Local` is UTC and IANA ids cannot be resolved. The offset has to come from the browser (Step 7).
6. **Two migration providers**: PostgreSQL and SQL Server both need the `Depth` migration; the SQL Server project has its own `Migrations/` folder and design-time factory.
7. **Gmail labels ≠ folders**: no true hierarchy, no rename semantics identical to IMAP; document instead of pretending.
8. **Sync endpoint is synchronous** (`POST …/sync` awaits the full sync). A "sync on open" call from the UI must therefore be fire-and-forget with a couple of short refreshes, not blocking the first paint; also keep it under the reverse-proxy timeout.
9. **No commit/push without explicit approval** (repo rule #1), and the branch is `fix/email-module`.
10. **Frame storage is empty by design**: the iframe is sandboxed without `allow-same-origin`, so no cookie, no `localStorage` and no `dotnetcloud.getTimezone` helper. The clock preference therefore has to arrive in the `dnc:init`/`dnc:theme` payload — extending those payloads is an SDK + shell change and needs the same SDK re-pack as Step 1.

---

## Open decisions (recommended defaults in bold)

1. **Sync interval default** — keep **5 min** (matches Nextcloud) and make it configurable; only lower it after 4b. Alternatives: 2 min now (more logins), IMAP IDLE (bigger change).
2. **UI refresh interval** — **30 s** while the mailbox view is visible; no background polling in other views.
3. **Sync-on-open threshold** — **2 min** (`LastSyncedAt` older than this triggers a background sync).
4. **Folder creation scope** — **create only** in this batch (rename/delete/move as a follow-up).
5. **Unread indicators** — defer (`IsRead` is stored but never surfaced).
6. **Count badge** — **decided: hide it when `MessageCount` is 1**; multi-message threads show the number with a "N messages" tooltip.
7. **Clock preference source** — **the frame payload** (the shell's loaded `timeFormat` setting, which already drives the main app); the `Intl` locale default is only a fallback because a user can choose the opposite clock in their profile.
