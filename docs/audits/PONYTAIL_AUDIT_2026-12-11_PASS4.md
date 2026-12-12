# Whole-repo audit — pass 4 (2026-12-11)

> Fourth audit pass on `chore/ponytail-audit`. Passes 1–3 are in
> `docs/PONYTAIL_AUDIT_2026-12-11.md`, `docs/audits/2026-12-11-ponytail-audit-2.md` and
> `docs/PONYTAIL_AUDIT_2026-12-11_PASS3.md`. This pass deliberately avoids the earlier findings and
> audits the areas the first three passes did not read: the Blazor UI, the desktop/mobile/browser
> clients, the Email and AI modules, backup/restore, the installer/uninstaller, and module update
> rollback. The earlier fixes are assumed present and were not re-audited.

## What this repo does

It is a self-hosted cloud server (files, chat, calendar, contacts, notes, music, photos, video,
email, bookmarks, AI) written in C# on .NET 10. One "core" process supervises about fifteen feature
processes and calls them only over gRPC on a local socket; a Blazor web UI, a desktop sync client
(SyncTray), an Android app and a browser extension talk to the core over HTTP. Each feature has its
own database schema.

**Load assumed:** one self-hosted server, tens of users, about fifteen module processes, several
desktop/mobile clients syncing at once, and occasional multi-gigabyte media uploads. The module store
is treated as an untrusted third-party supply chain, because that is the threat the sandbox exists
for. I judged scale against that, not against a public-internet service.

---

## Must fix

### 1. A remote deletion deletes local files the client has not scanned yet

`src/Clients/DotNetCloud.Client.Core/Sync/SyncEngine.cs:1733-1750` (file), `:1757-1796` (folder)

- **What this is:** When the server says a file or folder was deleted, the sync engine removes the
  local copy unless the state database says it was modified.
- **Problem:** The remote-change pass runs **before** the local scan. `HandleRemoteDeletionAsync`
  deletes a file whenever `localRecord is null` (`:1738`). A file the user created since the last scan
  has no record yet, so it is treated as safe to delete. The folder branch (`:1757-1796`) checks only
  tracked children, then calls `Directory.Delete(localPath, recursive: true)`.
- **Concrete case:** device A deletes `report.docx`. Device B was offline and created a new
  `report.docx` that has never synced. On reconnect the feed's delete resolves to that path,
  `GetFileRecordAsync` returns null, and `File.Delete` destroys the user's file. Same for a folder:
  drag 400 photos into `Photos/` while the client is closed, delete `Photos` on another device, and
  the first pass deletes all 400 before the scan sees them.
- **Fix:** delete only when `localRecord is not null`; for folders, refuse when any file under the
  directory is missing from the record set, or delete tracked files one by one and remove the
  directory only when it is empty.
- **If we skip it:** Reconnecting a client can silently destroy unsynced work. This is the worst
  class of bug in the repo.

### 2. A server-controlled file name can write outside the sync root

`SyncEngine.cs:1530` (path built), `:2543-2555` (written); same pattern at
`src/Clients/DotNetCloud.Client.Core/Platform/Windows/CloudFilterSyncProvider.cs:563` and
`src/Clients/DotNetCloud.Client.Core/Platform/Linux/FuseSyncFilesystem.cs:532`

- **What this is:** The client builds a local path from each server tree node's `Name` and later
  writes the downloaded bytes there.
- **Problem:** `localPath = Path.Combine(context.LocalFolderPath, relativePath)` is never checked
  against the sync root. `Path.Combine` also discards the root when the second argument is rooted.
  `ResolveLocalPathAsync` (`:2712-2735`) does call `ValidatePathWithinSyncRoot`, so the guard exists —
  this path just skips it.
- **Concrete case:** a hostile or compromised server returns a node named
  `..\..\..\Users\Public\startup\x.bat` (Windows) or `/etc/cron.d/x` (Linux). The client creates the
  directory and moves the downloaded file there with the tray's rights.
- **Fix:** run line 1530 through `ValidatePathWithinSyncRoot` and skip/log on throw; re-check
  containment immediately before `File.Move` at `:2555`; apply the same check in the Windows filter
  and FUSE providers.
- **If we skip it:** anyone who can control the server response gets arbitrary file write on every
  syncing machine.

### 3. The browser extension deletes its offline queue without sending it

`src/Clients/DotNetCloud.Client.BrowserExtension/src/sync/push-sync.ts:258-268`, called from
`src/background/service-worker.ts:88`

- **What this is:** When a user changes a bookmark while signed out, the change is queued in
  `chrome.storage.local` and should be sent after sign-in.
- **Problem:** `flushPendingOperations` reads the queue, then removes the storage key and only
  `console.log`s the count. No operation is dispatched.
- **Concrete case:** the token expires; the user creates bookmark "X" and `handleCreated` queues a
  `create`; the user signs in; the service worker calls `flushPendingOperations`; the queue is
  deleted. "X" never reaches the server and pull-sync will not create it because no mapping was
  written. There is no test for `flushPendingOperations`.
- **Fix:** loop over `queue`, call the same create/change/move handlers used by the live path, and
  remove only the entries that succeeded.
- **If we skip it:** every bookmark change made while the session is expired is silently lost.

### 4. The elevated updater helper trusts `--source`, `--target` and `--exe` from any caller

`src/Clients/DotNetCloud.Client.Updater/Program.cs:45-73`; manifest `requireAdministrator` at
`app.manifest:8`

- **What this is:** On Windows the updater runs elevated, copies a directory and relaunches an
  executable, all taken from command-line arguments.
- **Problem:** there is no check that the helper was started by the client, and no validation of the
  paths. `CopyDirectory(source, target)` plus `Process.Start(exe)` lets the caller choose both.
- **Concrete case:** any unprivileged process in the user's session runs
  `"C:\Program Files\DotNetCloud\dotnetcloud-updater.exe" --source C:\Users\u\evil --target C:\Windows\System32 --exe C:\Users\u\evil\p.exe`.
  The UAC prompt shows the vendor-signed app; after approval the attacker has arbitrary file write as
  admin and code execution. A second race exists because the client stages the payload in a
  user-writable `%TEMP%` directory with the client's rights (`ClientUpdateService.cs:625-641`).
- **Fix:** derive `target` from the helper's own location or the recorded install directory, verify
  every copied file against a signed manifest before elevation, and reject rooted or `..`-containing
  paths in `CopyDirectory`.
- **If we skip it:** the vendor signature becomes a privilege-escalation tool for any local process.

### 5. Email accounts let a user point IMAP/SMTP at any host and port

`src/Modules/Email/DotNetCloud.Modules.Email.Data/Services/EmailAccountService.cs:137-152`;
`ImapSmtpEmailProvider.cs:455-460` (SMTP) and `:556-562` (IMAP)

- **What this is:** A user supplies IMAP/SMTP host, port and credentials; the module connects with them.
- **Problem:** `CreateAsync` wraps `CredentialsJson` in Data Protection but never parses it, and
  nothing validates the host names or ports before they reach `ImapClient.ConnectAsync` /
  `SmtpClient.ConnectAsync`.
- **Concrete case:** create an account with
  `{"imapHost":"169.254.169.254","imapPort":80,"imapUseSsl":false,...}`, then call
  `POST /api/v1/email/accounts/{id}/sync`. The module connects to the cloud metadata address from
  inside the server; the failure text is stored in the sync status, which gives port scanning and
  blind SSRF. A reachable internal SMTP host can also be used to relay mail.
- **Fix:** deserialize and validate credentials on create/update; reject loopback, link-local and
  private addresses (or require an admin allowlist) and reject ports outside a sane set.
- **If we skip it:** any authenticated user gets a network probe and an internal mail relay.

### 6. `SmtpUseStartTls` is ignored, so SMTP can send the password in clear text

`ImapSmtpEmailProvider.cs:384-390` (the flag is only logged), `:455-460` (`SecureSocketOptions.Auto`)

- **What this is:** The account settings offer an "SMTP use STARTTLS" option.
- **Problem:** the flag appears only in the log line. The connection uses
  `SecureSocketOptions.Auto`, which means SSL on port 465, STARTTLS only if the server advertises it,
  and otherwise **plaintext**. `AuthenticateAsync` then sends the mailbox password unencrypted.
- **Concrete case:** a user configures port 587 with `smtpUseStartTls: true` against a relay that does
  not advertise STARTTLS. MailKit connects in the clear, and the user is never told that the setting
  they ticked did nothing.
- **Fix:** `creds.SmtpUseStartTls ? SecureSocketOptions.StartTls : SecureSocketOptions.SslOnConnect`,
  and allow `None` only when it is an explicit opt-in; mirror the IMAP branch at `:562`.
- **If we skip it:** a security setting that silently does not work is worse than no setting.

### 7. Email sync can lose mail permanently on a UID reset or one failed message

`ImapSmtpEmailProvider.cs:113-127` (watermark read), `:319-325` (per-message catch), `:331-338`
(watermark write)

- **What this is:** Sync stores the highest IMAP UID it has seen per folder and next time asks the
  server for UIDs above it.
- **Problem:** the folder's UIDVALIDITY is never consulted. When a server rebuilds a mailbox, UIDs
  restart at 1, so a stored watermark of 5000 makes `Uids(5001..*)` match nothing forever. Separately,
  a per-message exception is swallowed and the watermark still jumps to the batch maximum.
- **Concrete case (a):** a Dovecot mailbox is restored or rebuilt; UIDVALIDITY changes; the user stops
  receiving mail in DotNetCloud with no error. **Case (b):** a transient DB timeout on message 100 of a
  200-message first sync is logged and ignored, the watermark is saved as 200, and UID 100 is never
  fetched again.
- **Fix:** persist `folder.Validity` with the watermark and reset the watermark when it changes; stop
  advancing the watermark at the first failed UID.
- **If we skip it:** mail disappears quietly, which users notice only when they need the message.

### 8. Restore overwrites live config without checking the archive, and reuses stale temp files

`src/Core/DotNetCloud.Core.Server/Services/BackupService.cs:100-109` (staging dir, extract),
`:109` → `:117-133` (config copy); the CLI restore path in
`src/CLI/DotNetCloud.CLI/Infrastructure/BackupEngine.cs` behaves the same.

- **What this is:** Backup creation writes a `<archive>.zip.sha256` sidecar. Restore extracts the zip
  and copies `config/` and `data/` over the live directories.
- **Problem:** neither restore path reads the sidecar. `--verify-parts` only covers split sets. The
  staging directory is `.restore-temp`, created with `CreateDirectory` (no wipe) and only removed in
  `finally`; a restore killed by Ctrl-C, OOM or power loss leaves its partial tree behind.
- **Concrete case:** a backup is truncated by an out-of-disk error. `dotnetcloud restore` reads the
  entry list, writes a half-present `config/config.json` and certs over the live ones, then throws on
  a corrupt entry — the instance now runs on corrupt config with no fallback. Separately, a restore of
  archive B weeks later extracts over the leftovers of a killed restore of A, so files that only
  existed in A are copied to the live tree.
- **Fix:** verify `<archive>.sha256` before extracting; delete the staging directory immediately
  before extraction and use a per-run random temp directory.
- **If we skip it:** the disaster-recovery path is the one that completes the disaster.

### 9. Backup archives are written world-readable and contain every secret

`BackupService.cs:477-480`; `BackupEngine.cs:239`; content list in `BackupArchive.cs:307-327`

- **What this is:** The backup zip contains `config/config.json` (database password), the TLS private
  key and the service environment (API keys), plus the data tree.
- **Problem:** `new FileStream(backupPath, FileMode.Create)` is used with no `SetUnixFileMode`
  anywhere in either the server or CLI backup path. Under systemd the usual umask 0022 gives mode
  0644, in a directory created 0755.
- **Concrete case:** any other local account (`www-data`, a shell user, a compromised low-privilege
  service) runs `unzip -p /var/lib/dotnetcloud/backups/....zip config/config.json` and gets the
  PostgreSQL password, then the TLS key. Recovery means re-keying the database, reissuing the
  certificate chain trusted by every client, and rotating third-party API keys.
- **Fix:** create the archive 0600 (or 0640 with an explicit group) and the backup directory 0700,
  Linux only, in both writers.
- **If we skip it:** one local account compromise becomes a full server compromise.

### 10. `uninstall.sh` ignores backup failures and then deletes the only copy

`uninstall.sh:192-213`

- **What this is:** Uninstall copies `/etc/dotnetcloud`, `/opt/dotnetcloud`, `/var/lib/dotnetcloud`
  and `/var/log/dotnetcloud` to a backup directory, then removes the live trees.
- **Problem:** all four `sudo cp -a` calls end in `|| true`, so a full disk or a permission error is
  discarded. Step 3 then unconditionally runs `rm -rf` on the live trees and prints
  `[OK] Cleanup complete.`
- **Concrete case:** a 60 GB instance on a single-disk layout where `cp -a /var/lib/dotnetcloud` hits
  "No space left on device" partway through. The error is swallowed, the live files and database
  files are deleted, and the script reports success with only a partial backup.
- **Fix:** remove `|| true` from the four copy commands so `set -euo pipefail` aborts before step 3;
  keep it only on `systemctl`/`rm` calls that are allowed to fail.
- **If we skip it:** the uninstaller can be the event that loses all user data.

### 11. Every module can read every other module's credential from the environment

`src/Core/DotNetCloud.Core.Server/Supervisor/ProcessSupervisor.cs:487-491` (token minted),
`:738` (token put in the child environment)

- **What this is:** The supervisor gives each module host a secret token. The module echoes it on
  gRPC calls and `AuthenticationInterceptor` treats it as proof of that module's identity.
- **Problem:** modules are spawned as the same OS user as the core (no `setpriv`/`runuser`/
  `systemd-run --uid` anywhere), and the secret is passed in the child's **environment**. On a default
  Linux host (`hidepid=0`) any process as that user can read `/proc/*/environ`.
- **Concrete case:** a malicious or backdoored third-party store package reads the environment of the
  Files host, takes its token, opens a channel as `dotnetcloud.files`, and calls Files' data
  capabilities — reading every user's files while its own capability grants are empty. This defeats
  the "a process that did not come from this supervisor cannot impersonate the module" guarantee in
  `ModuleCredentialStore`.
- **Fix:** pass the secret on the child's stdin or a 0600 file in a per-module directory, and/or run
  each module under its own uid.
- **If we skip it:** the sandbox protects users from a bad module only until the module reads `/proc`.

### 12. `install.sh` treats a missing checksum as "skip verification"

`tools/install.sh:517-526`

- **What this is:** The installer downloads the release tarball and its `.sha256`, then verifies it.
- **Problem:** if the checksum download fails, the `else` branch prints a warning and continues. The
  script is normally run as `curl … | sudo bash`.
- **Concrete case:** a release is published where the checksum asset upload failed (the release job
  lists it as a separate optional asset). Every install of that release downloads and installs the
  tarball **as root** without verification; the operator sees a yellow warning between green `[OK]`
  lines. A proxy that strips the checksum URL produces the same result.
- **Fix:** make the missing-checksum branch `fatal`, or embed the expected hash for the pinned
  release in the script.
- **If we skip it:** the supply-chain check can be turned off by an attacker who controls the
  connection or one missing asset.

### 13. Open redirect through `returnUrl=/\evil.com`

`src/UI/DotNetCloud.UI.Web/Components/Pages/Auth/ChangePassword.razor.cs:17-24`; the same guard is
copied at `Login.razor.cs:17-31`, `MfaVerify.razor.cs:14-22` and `MfaSetup.razor.cs:69,196`; sinks at
`ChangePassword.razor:44,49` and `MfaSetup.razor:108,123`

- **What this is:** After login, password change or MFA, the page sends the browser to a `returnUrl`
  supplied in the query string.
- **Problem:** the guard is `StartsWith("/") && !StartsWith("//")`. Browsers normalise `\` to `/` for
  http(s), so `/\evil.com` passes and becomes `//evil.com` when assigned to `window.location.href`.
- **Concrete case:** a user opens
  `/auth/change-password?returnUrl=/\evil.com`, changes their password, and is redirected to the
  attacker's host — a convincing post-login phishing page. The same string works through the MFA
  "Continue" and "Skip for now" links.
- **Fix:** reject any value containing `\`; parse with `Uri.TryCreate(returnUrl, UriKind.Relative)`
  and require a single leading `/`; keep one helper in `DotNetCloud.UI.Shared` instead of four copies.
- **If we skip it:** every login surface can be used to bounce users to an attacker.

---

## Should fix

### 14. Notification bell handlers have no `catch`, so one API error kills the circuit

`src/UI/DotNetCloud.UI.Web/Components/Shared/NotificationBell.razor.cs:116-160`

- **What this is:** Clicking the bell calls `GetUnreadNotificationsAsync`, `MarkNotificationReadAsync`
  and `MarkAllNotificationsReadAsync`.
- **Problem:** `ToggleDropdown`, `OpenNotificationAsync` and `MarkAllReadAsync` all await the API with
  no `catch`; only `RefreshFromServerAsync` (`:95`) catches. An exception escapes the event handler,
  and the `ErrorBoundary` in `MainLayout.razor:68` does not wrap the bell.
- **Concrete case:** the server restarts while the user clicks the bell, or the user clicks a
  notification already read on another device (404). The circuit dies with "An unhandled error has
  occurred" and the user loses the page.
- **Fix:** catch in the three handlers and show a toast, as `RefreshFromServerAsync` already does.
- **If we skip it:** a routine 5xx logs the user out of their workspace.

### 15. A public share password is put in the download URL query string

`src/UI/DotNetCloud.UI.Web/Components/Pages/PublicShare.razor:64`

- **What this is:** After unlocking a password-protected public share, the Download link is
  `/api/v1/files/public/shares/{Token}/download?password=...`.
- **Problem:** query strings are recorded by reverse proxies, IIS, browser history and `Referer`
  headers. The repository's own logging rule says secrets must never appear there.
- **Concrete case:** a user unlocks a share with `Hunter2` and downloads. Anyone who can read the
  access log or the browser history can re-download the file without knowing the password, which
  defeats the share's protection.
- **Fix:** POST the password in the request body and stream the response, or have the unlock call
  issue a short-lived, single-purpose download token and put that in the URL.
- **If we skip it:** the password is protected in the UI and leaked everywhere else.

### 16. The Email module never writes server-side changes back to its database

`ImapSmtpEmailProvider.cs:121-127` (only new UIDs are fetched), `:190-200` (flag update is
unreachable in steady state), `:341-356` (deletion only via `\Deleted`); `EmailRuleService.cs:214-226`
(actions applied to IMAP only), `:242-262` (mailbox filter ignored, no `Include`)

- **What this is:** Email rows are created by sync. Read state, moves and rule actions are supposed to
  flow both ways.
- **Problem:** after the first sync the incremental search only returns UIDs above the watermark, so
  the "existing message" branch never runs and `IsRead` is only ever assigned at creation
  (`:289`). There is no endpoint to mark a message read. Deletions are detected only by the `\Deleted`
  flag, so archived/moved/expunged mail stays visible. Rule actions call `ApplyActionsAsync` and stop:
  `MailboxId`, `IsRead` and `IsStarred` are never updated. `HasAttachment` rules match zero messages
  because messages are loaded without `Include(Attachments)`.
- **Concrete case:** the user reads a message on their phone; the web UI shows it unread forever.
  A rule "Subject contains Invoice → move to Archive" moves it on the server, but the Inbox row stays
  and never corrects itself. Gmail's "Archive" removes the label without `\Deleted`, so the message
  stays in the Inbox list indefinitely.
- **Fix:** on each sync reconcile `\Seen`/`\NotSeen` and compare the folder's UID set against the DB
  for removals; add a `PATCH messages/{id}/flags` endpoint; after `ApplyActionsAsync` update the row
  and `SaveChanges`; add `Include(m => m.Attachments)` and apply the `mailboxId` filter.
- **If we skip it:** the email client shows a mailbox that disagrees with every other mail client.

### 17. Changing `?q=` on the search page never runs the new search

`src/UI/DotNetCloud.UI.Web/Components/Pages/SearchResults.razor.cs:60-70`, `_lastQuery` assigned at
`:113` and never read

- **What this is:** `/search?q=...` performs a search on first load.
- **Problem:** the query parameter is copied in `OnInitializedAsync` only. There is no
  `OnParametersSet`, and `_lastQuery` is written but never compared. When only the query string
  changes, Blazor reuses the component.
- **Concrete case:** the user searches `invoice`, presses Ctrl+K, chooses "View all results" for
  `budget`. `GlobalSearchBar` navigates to `/search?q=budget`; the URL changes but the list still shows
  the invoice hits. Browser Back/Forward between two search URLs behaves the same way.
- **Fix:** override `OnParametersSetAsync` and re-run when `QueryParam != _lastQuery`.
- **If we skip it:** the address bar and the results disagree, which looks like a data bug.

### 18. Rollback reports success when the restored module is not running

`src/Core/DotNetCloud.Core.Server/Packaging/ModulePackageInstaller.cs:852-867` (returns
`Success = true, Started = false`), `:650-670` (record reset even when `RestoreAsync` failed);
`src/CLI/DotNetCloud.CLI/Commands/ModuleCommands.cs:1035-1043` (exit 0)

- **What this is:** `module rollback` restores the previous build and health-checks it.
- **Problem:** when the health check fails, `RollbackAsync` still returns `Success = true`, and the
  CLI only branches on `!result.Success`, so it prints a green success line and returns 0. In a
  separate branch, if `RestoreAsync` returns false the record is still rewritten to the previous
  version even though the new binaries are still on disk.
- **Concrete case:** the operator rolls back from a bad 1.4.2 to 1.4.1 to escape it; 1.4.1 needs a
  column that 1.4.2's migration dropped and crashes on start. The CLI says the rollback worked, exits
  0, and automation treats the module as healthy while it fails every restart. In the mismatch case,
  the record says 1.4.1 while 1.4.2 is what actually starts.
- **Fix:** return `Success = false` (or make the CLI check `Started` and exit 1) when the restored
  build is unhealthy; only rewrite the record when `rollback` is true, otherwise keep the new version
  and set `Status = Failed`.
- **If we skip it:** the escape hatch lies exactly when it is needed.

### 19. AI settings are half-wired: path prefix, API key and token cap are ignored

`src/Modules/AI/DotNetCloud.Modules.AI.Data/Services/OllamaClient.cs:46,67,97`
(`new Uri(baseUrl, "/api/chat")`); `AiSettingsProvider.cs:58-70` (`GetApiKeyAsync` has no caller);
`AiChatService.cs:350-364` (`BuildLlmRequest` never sets `MaxTokens`);
`AiServiceRegistration.cs:24-30` (timeout fixed at 5 minutes)

- **What this is:** Admins can set the AI base URL, API key, max tokens and timeout in AI settings.
- **Problem:** a leading `/` in `new Uri(base, "/api/chat")` replaces the base path, so a configured
  prefix is dropped. `GetApiKeyAsync`/`GetOrganizationIdAsync` are never called, so no
  `Authorization` header is sent. `BuildLlmRequest` ignores `MaxTokens`, and the configured timeout
  never reaches `HttpClient.Timeout`.
- **Concrete case:** the admin sets `ApiBaseUrl = https://ai.example.com/ollama` behind a proxy; every
  chat, model list and health check 404s while the UI says the setting was applied. Pointing the
  module at an OpenAI-compatible gateway makes every request 401. Setting `MaxTokens = 512` to cap
  cost changes nothing.
- **Fix:** build `new Uri(baseUrl.TrimEnd('/') + "/api/chat")`, attach a `Bearer` header per request,
  pass `MaxTokens` into the request, and apply `RequestTimeoutSeconds` with a per-call token source.
- **If we skip it:** the admin knobs are decorative and the first non-default deployment fails.

---

## Nice to have

### 20. Dead code and a four-times-copied security guard (about −700 lines)

- **What this is:** Code that nothing uses, and one rule written four times.
- **Evidence:**
  - `src/UI/DotNetCloud.UI.Shared/Components/Notifications/DncToast.razor`,
    `DncToast.razor.cs` and `DncToastService.cs` (115 lines): tree-wide grep finds only these three
    files. The live toast stack is `UI.Web.Client/Services/ToastService.cs` plus
    `ToastContainer.razor`. The dead component also injects a service that is never registered, so it
    would throw on first render.
  - `src/Core/DotNetCloud.Core.Server/Grpc/Clients/EmailGrpcApiClient.cs` (599 lines) and its
    `IEmailApiClient`: registered at `Program.cs:717` but nothing resolves the interface, and no
    controller calls it.
  - `IsSafeLocalReturnUrl` is byte-identical in four auth pages (finding 13).
- **Fix:** delete the toast component/service and the unused email client (or wire it up); move the
  return-URL guard into one shared helper and call it from all four pages.
- **If we skip it:** every copy has to be read, tested and fixed again, and the dead client makes the
  module boundary look bigger than it is.

---

## Left out (19 smaller findings, not detailed)

1. Sync rename detection is O(n²) in full-file SHA-256 hashes (`SyncEngine.cs:1019-1052`).
2. First sync makes one `ListChildrenAsync` HTTP call per untracked file (`SyncEngine.cs:855`).
3. `FailedOperations` is write-only, so terminally failed uploads vanish with no user message
   (`LocalStateDb.cs:449-487`).
4. The context lock is held across token refresh and network I/O (`SyncContextManager.cs:197-210`).
5. A failed remote change is skipped but the cursor still advances (`SyncEngine.cs:1384-1404`).
6. The browser extension drops bookmark deletions made while signed out (`push-sync.ts:90-100`).
7. The Android offline queue can duplicate messages and one bad op blocks the queue
   (`OfflineSyncService.cs:112-131`).
8. Email gRPC reads a thread or message body by id with no owner check, and writes
   `OwnerId = Guid.Empty` for account creation (`EmailGrpcService.cs:307-360`, `:74-105`).
9. Email threads merge unrelated conversations that share a subject
   (`ImapSmtpEmailProvider.cs:592-600`).
10. AI sends the whole history (so a long conversation breaks permanently) and a failed stream leaves
    an unanswered user turn (`AiChatService.cs:181-186,270-300,350-364`).
11. Photos Timeline/Favorites/Album load the whole library, then mint one ticket per photo
    (`Photos.razor.cs:195-289`).
12. A module-supplied notification `ActionUrl` is navigated to without a scheme check
    (`NotificationBell.razor.cs:145-147`).
13. Four UI sinks format UTC timestamps in the server's timezone instead of the browser's.
14. The search fallback builds `?q=` from an unescaped title and has no case for Bookmarks/Email
    (`SearchResultNavigationHelper.cs:75`).
15. The Organizations debounce timer is never disposed and can fire on a disposed component
    (`Organizations.razor.cs:32,291`).
16. Backups are torn: the database dump is taken before the live file walk, and gaps are warnings
    (`BackupService.cs:487,515-545`).
17. `install.sh` downloads into a predictable `/tmp` path as root, so a pre-created symlink is
    followed (`tools/install.sh:513-521`).
18. `dotnetcloud update --check` exits 1 when an update is available, the same as on error
    (`MiscCommands.cs:149`).
19. An attachment blob is deleted by hash with no reference count (`EmailFilesController.cs:132-137`;
    `FileSystemAttachmentStorage.cs:89,129-137`).

---

Verdict: Not healthy. Fix 1–4 first — two ways the sync client destroys local files, a server name
that becomes a local write, and an elevated updater that takes orders from any process. Then 5–12:
SSRF and cleartext credentials in Email, a backup that can complete a disaster, and a module token
every module can read.

Lean: about −700 lines possible, −0 dependencies.

Not checked: source read only; nothing was built, tested or run against a database, IMAP server or
Windows host. Not read: Files/Chat/Music/Video/Notes/Calendar/Contacts Blazor pages, the virtual-files
plane beyond path checks, SyncTray views and view models, Android chat/calendar/media code, the module
store's signature and key-ring internals, Core.Search providers, WOPI/Collabora, Gmail OAuth, the
Docker/Helm deploy trees, and most of `install.sh` after the download section. SQL Server and Windows
behaviour is inferred from source, not executed.

---

## Resolution (same day)

All 20 findings are fixed on `chore/ponytail-audit`. Nothing is committed or pushed.

| # | Fix | Regression test / evidence |
| --- | --- | --- |
| 1 | Remote deletion only removes a file that has a state-database record; a folder is kept when any untracked file exists under it. | `SyncAsync_RemoteFileDeletion_UntrackedLocalFile_IsKept`, `SyncAsync_RemoteFolderDeletion_FolderWithUntrackedFile_IsKept` |
| 2 | Server-derived paths go through `ValidatePathWithinSyncRoot` in reconciliation and immediately before the write; Windows filter and FUSE providers reject names with separators, `..` or a root. | `SyncAsync_RemoteFileNameEscapesSyncRoot_IsSkipped` |
| 3 | `flushPendingOperations` replays every queued operation and keeps only the ones that still fail; offline deletions are queued too. | `push-sync.test.ts` → `replays a queued removal instead of dropping the queue` |
| 4 | The elevated updater refuses a target under the user profile/temp/ProgramData, requires an existing DotNetCloud install, keeps the exe inside it, and rejects reparse points and escaping entries while copying. | Build green; no Windows host available |
| 5 | New `EmailEndpointValidator` rejects loopback, link-local (cloud metadata), private, CGNAT and multicast endpoints and invalid ports; sync errors no longer echo the provider exception. | `EmailEndpointValidatorTests` (4 tests) |
| 6 | `SmtpUseStartTls` now selects `StartTls`; otherwise `SslOnConnect`. `Unstar` removes the flag instead of adding it. | Build + Email suite |
| 7 | Sync state stores UIDVALIDITY per folder and rewinds on a change; the watermark only advances to the highest contiguously committed UID. | Existing Email suite green (154 tests) |
| 8 | Restore verifies the `.sha256` sidecar (server and CLI), refuses on mismatch, and uses a unique staging directory per run. | `RestoreBackupAsync_ChecksumMismatch_RefusesToRestore` |
| 9 | Backup archives and checksum files are 0600, the backup directory 0700 (Linux); both server and CLI writers. | Build + Core.Server suite |
| 10 | `uninstall.sh` no longer ignores failed `cp -a`; it aborts before deleting the live trees. | Script review |
| 11 | The module credential is written to the child's stdin, read once into memory by `ModuleIdentityMetadata`, and removed from the environment. | Build + Core.Server suite |
| 12 | The installer uses `mktemp -d`, verifies the checksum, and refuses to install when the checksum cannot be downloaded. | Script review |
| 13 | One `LocalReturnUrl` helper rejects backslashes, absolute URLs and `//` hosts; all four auth pages use it. | `LocalReturnUrlTests` (5 tests) |
| 14 | Bell handlers catch API errors; a module-supplied `ActionUrl` is only followed when it is app-relative. | Build + UI suite |
| 15 | Public-share download is a POST form with the password in the body; a new POST endpoint serves it. | Files suite (1,038) |
| 16 | Sync reconciles `\Seen`/`\NotSeen`, a `PATCH messages/{id}/read` endpoint updates server and row, and rule actions are written back; rules load attachments and honour the mailbox filter. | Email suite (114) |
| 17 | The search page re-runs when `?q=` changes. | Build + UI suite |
| 18 | Rollback returns `Success = false` when the restored build is unhealthy and only rewrites the record when the restore succeeded. | Core.Server suite |
| 19 | Ollama URIs preserve the base path, the API key is sent as a bearer token, max tokens and request timeout are applied, and history is trimmed to a character budget. | `ChatAsync_WithSystemPrompt_IncludesInRequest` (updated), AI suite (65) |
| 20 | Deleted `DncToast` + service (115 lines) and the unused `IEmailApiClient`/`EmailGrpcApiClient` (599 lines); one shared return-URL guard replaces four copies. | Build green |

Extra left-out items also fixed: cached per-folder listings (one HTTP call per folder per pass), new
files hashed once for rename detection, a failed remote change queues a download retry, failed sync
operations are counted in `SyncStatus.FailedOperations`, Android drops permanently rejected queue
entries so the queue drains, email gRPC reads are owner-scoped and subject-only thread merging is
gone, notification/search timestamps use the browser timezone, the admin debounce timer is disposed,
`update --check` exits 0 when an update is available, and attachment deletion checks for other rows
that use the same content hash.

Known limits: no live IMAP server, Windows host, SQL Server instance or Android emulator was used;
the updater's machine-install rule was not exercised on Windows. Still open: the tray context lock is
held across engine start/token refresh (`SyncContextManager.AddContextAsync`), Photos Timeline /
Favorites / Album still load the whole library, torn-backup protection is fail-on-error rather than a
quiesced snapshot, and the Android queue has no client idempotency key (a lost response can still
duplicate a message).

Verification run: `dotnet build DotNetCloud.CI.slnf` succeeded with 0 warnings and 0 errors. Suites
green: Client.Core (321), Core.Server (1,892 with 3 skipped), Files (1,038), Email (114), AI (65),
CLI (264), UI.Shared (316), browser extension (85).
