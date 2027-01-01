# Changelog

All notable changes to the Email module are documented here.

## 1.2.11

- **Chime plays without a prior click.** The sound element is unlocked (muted) on the first
  interaction inside the frame, and the core host now delegates `allow="autoplay"` to the module
  iframe — a message that arrives while nobody has clicked yet now chimes.

## 1.2.10

- **UI refresh every 5 seconds.** The open frame re-reads the local folder every 5 s instead of 30 s
  (a local database query; IMAP is not polled). A message synced by IDLE now appears in the list
  within seconds without pressing **Sync now**.

## 1.2.9

- **IMAP IDLE (push) for servers that support it.** The module keeps one IDLE connection open per
  IMAP account, watches the INBOX message count and pushes a new-mail hint to the core over the
  `WatchNewMail` gRPC stream; the core still vouches for the owner (signed assertion) and runs the
  sync itself. IDLE-watched accounts are no longer polled — only a 15-minute safety pass remains —
  and the UI's poll-driven sync skips them too (`EmailAccount.IsIdleWatched`). Servers that do not
  advertise IDLE stay on the polling cadence. Reconnects use 5 s → 5 min exponential backoff and
  IDLE is re-issued every 9 minutes per RFC 2177.

## 1.2.8

- **Automatic new mail while the app is open.** The 30-second poll now starts a background sync
  when the open account's newest mailbox sync is older than `SyncIfStaleAfter` (default lowered
  2 min -> 1 min), so a newly arrived message shows up without pressing **Sync now**.
- **New-mail chime on syncs.** A thread list reload that brings a thread or message that was not
  there before (manual **Sync now**, the poll-driven sync, reopening a folder) now plays the chime;
  only the first look at a folder is silent (it sets the baseline).
- **Help page shows the module version.** `api/info` reports the manifest version instead of a
  hard-coded `1.1.0`, and the Help page displays it under **About**.

## 1.2.7

- **New-mail chime.** The Email UI plays `sounds/email_received.mp3` when a new message arrives:
  a new thread or a higher message count in an incoming folder during the 30-second poll, and the
  inbox is polled while another folder, an open thread or the compose view is on screen. Opening a
  folder only sets the baseline, and Sent/Drafts/Trash/Spam/Archive never chime.
- **Sync failures reported.** `SyncAccountAsync` returns `false` when the provider is missing or the
  sync throws, so the core's scheduler counts the account as failed instead of synced. `TriggerSync`
  replies with a generic error and `POST /api/v1/email/accounts/{id}/sync` returns `502
  EMAIL_SYNC_FAILED` for a failed sync (404 stays reserved for a missing account).

## 1.2.6

- **Manifest.** Removed the unused `mail:read` and `mail:write` consent scopes: no declared core
  capability requires them, so the manifest now declares only the `files:read`/`files:write`
  scopes the brokered file capabilities use.
- **Gmail OAuth.** The consent callback uses a named `IHttpClientFactory` client instead of a new
  `HttpClient` per request.
- **Attachment storage.** Directory and file operations use `DirectoryInfo`/`FileInfo` under the
  module data directory.

## 1.2.5

- **Empty Trash / Empty Spam.** A toolbar button in the Trash and Spam folders (behind a confirmation
  dialog) permanently deletes every message in the folder at the provider (IMAP flags `\Deleted` and
  expunges; Gmail uses `messages.delete`) through
  `DELETE /api/v1/email/accounts/{accountId}/mailboxes/{mailboxId}/messages`, then soft-deletes the
  local rows. Other folders are refused with `mailbox_not_emptyable`.
- **Sync on module start.** `EmailSyncScheduler` waits only until the Email module is running instead
  of sitting out the full 45-second startup delay, and runs the first cycle with `MinAgeSeconds = 0`,
  so enabled accounts sync immediately when the module starts or restarts. The module state is polled
  every second; the normal scan interval and minimum age apply afterwards.
- **Sandbox-only configuration.** The host requires `DOTNETCLOUD_MODULE_DATA_DIR` and
  `DOTNETCLOUD_MODULE_DB_CONNECTION_STRING` (with the engine named in `module.json`) and no longer
  reads the core configuration/data directories. Attachment temp files are written under the
  module's data directory. `Email__AllowPrivateEndpoints=1` allows LAN IMAP/SMTP endpoints.
- **Store packaging.** Ships `THIRD-PARTY-NOTICES.md`, declares the Google endpoints in the README,
  and aligns the runtime module manifest with `manifest.json`. Provider logs no longer include
  recipient addresses, subjects or sender addresses.

## 1.2.4

- **Delete to Trash.** A **Delete** action in the thread header and a trashcan on each thread list card
  move the conversation's messages to the account's Trash folder (IMAP move, Gmail `messages.trash`)
  through `DELETE /api/v1/email/threads/{id}`; a message already in Trash, or an account with no
  Trash folder, is soft-deleted.
- **Server-side reconciliation.** IMAP sync reconciles removed UIDs (deleted, expunged, moved,
  `\Deleted`) even when there is no new mail; Gmail sync marks rows no longer in the label deleted;
  messages moved between mailboxes are re-pointed by Message-ID instead of being duplicated.
- **Folders, rules and read state.** Rule actions apply to the message's own folder and are written
  back to the row; rules load attachments and honour the mailbox filter; read state is reconciled
  and `PATCH /api/v1/email/messages/{id}/read` sets it.
- **Sync correctness.** SMTP honours `SmtpUseStartTls`; `Unstar` works; IMAP records `UIDVALIDITY`
  and rewinds the watermark when it changes, advancing it only to the highest contiguously
  committed UID.
- **Security hardening.** IMAP/SMTP endpoints are validated (loopback, link-local/metadata, private,
  CGNAT, multicast and invalid ports rejected) and provider errors are no longer echoed to the
  caller; gRPC message reads are owner-scoped; subject-only thread merging is removed; rule
  regexes have a timeout; Gmail token refresh shares one `HttpClient` with a timeout and the
  caller's cancellation token.

## 1.2.3

- **Drafts icon.** The shared SVG map gains `drafts` (and a `draft` alias), so the sidebar no longer
  renders the word "draft" as fallback text.
- **Navigation.** Back, Discard and the Welcome "Add account" button go through `EmailState`
  transitions that notify the page owning the panel switch; Back no longer hangs on
  "Loading messages…".
- **Live refresh.** The open folder is re-read every 30 seconds with change detection, and opening
  an account syncs it when the newest mailbox sync is older than two minutes.
- **Sync cadence.** The core scheduler's interval, minimum account age, startup delay and call
  timeout are configurable through `Email:Sync`; `LastSyncedAt` is recorded for each mailbox.
- **Folders.** Folders and subfolders can be created from the sidebar on IMAP and Gmail; a `Depth`
  column (with PostgreSQL and SQL Server migrations) drives the sidebar indentation.
- **Timestamps.** Thread and message times render in the viewer's time zone and 12/24-hour clock
  preference (delivered by the shell in the frame payload), and a thread's message count is shown
  only when it is more than one.

## 1.2.2

Packaging only; the module behaves the same. The two-RID `.dncpkg` drops from 69.8 MB to 51.2 MB.

- **No pre-compressed copies.** The Blazor WebAssembly bundle no longer carries the `.br`/`.gz`
  variants of every `_framework` file. The host serves `wwwroot` with `UseStaticFiles`, which asks
  for the originals, so the copies were never requested — and the host re-compressed everything it
  published.
- **No server-only dependencies in a browser build.** The module SDK no longer declares EF Core and
  its providers, ASP.NET Identity, OpenIddict, BouncyCastle and the PKCS package as package
  dependencies: a NuGet dependency group is per target framework, so a WebAssembly consumer restored
  them too. The host and data projects reference what they need themselves.

## 1.2.0

Track C: the module leaves the core and runs as a sandboxed host with its own UI.

- **Data plane.** `EmailDbContext` and both provider migration sets are schema-neutral, and the
  host self-migrates into the schema the core provisions (`dataStore: "isolated"`). The model /
  snapshot drift that hid the JSON columns' `jsonb` mapping is repaired — the columns are mapped
  explicitly and SQL Server swaps them for `nvarchar(max)`.
- **Sandboxed host.** `module.json` topology, a module-private DataProtection ring under
  `DOTNETCLOUD_MODULE_DATA_DIR`, the scoped connection string, no cookie scheme, and
  `EmailExceptionFilter` turning a missing assertion into 401 instead of 500. Attachments live
  under the module data directory.
- **The user's files are a core capability.** `GET /api/v1/email/files`,
  `POST /api/v1/email/attachments/from-file` and
  `POST /api/v1/email/attachments/{id}/save-to-files` reach the user's tree through the core's
  brokered `IFileDirectory`/`IFileWriter` RPCs (scopes `files:read`/`files:write`). The direct
  module→module Files client and its `FilesGrpc:Address` setting are gone.
- **Module-hosted UI.** The module serves `wwwroot/index.html` + `assets/email-ui.js` (accounts,
  IMAP/Gmail setup, folders, threads, compose with uploads, the full rules editor, help) and
  `wwwroot/widget/` for the Home-page card. Message bodies render inside a nested `sandbox=""`
  frame, so injected handlers cannot run in the module's origin.
- **Gmail OAuth for the plane.** The CSRF state is a DataProtection-signed token bound to the
  asserted user (a cookie never round-trips — the proxy strips `Set-Cookie`), redirect targets are
  `/apps/dotnetcloud.email/…`, and an unconfigured server answers `{configured:false}`.
- **In-app consent.** A file operation without consent answers `FILES_CONSENT_REQUIRED` and the UI
  asks the core to prompt; approving the request retries the call.
- **Manifest.** Publisher `dotnetcloud`, `dataStore: "isolated"`, `handlesUserErasure: true`,
  capabilities narrowed to the two the code actually uses, four consent scopes, and a `ui` block
  with a sidebar entry and a widget.
- **Decoupled.** No `Core.Server`, `UI.Web` or CLI reference remains; the in-core pages, help
  component, Blazor components and widget project are deleted.
