# DotNetCloud — inherited-code audit (2026-12-11)

> **Internal only.** This report names unfixed security holes with concrete triggers. Do not publish or
> commit it to the public repository until the findings in **Must fix** are closed.
>
> **Status (2026-12-11):** all 20 findings were fixed on branch `chore/ponytail-audit`. See
> [Resolution](#resolution) at the end for the change and test per finding.

**What this repo does:** DotNetCloud is a self-hosted cloud server (files, chat, mail, photos, music,
calendar, video and more) written in C# on .NET 10. One core process supervises a separate OS process
per feature module, and every module talks to the core only over gRPC. Desktop and Android clients
sync files against it.

**Load assumed:** one server, a few dozen users, tens of thousands of files and messages per account,
all module processes on the same host under one service account. Public installs and larger installs
only make these worse. Nothing here was measured under load; findings are from reading the code.

Scope read: core server (auth, controllers, middleware, real-time hubs, supervisor, packaging, sandbox),
`Core.Auth`, the biggest feature modules (Files, Chat, Email, AI, Photos, Music, Video, Calendar,
Tracks), the desktop/Android sync clients, and the dependency list. Not read: Blazor UI components,
Contacts/Notes/Bookmarks logic, migrations, Android screen code, and the test bodies.

---

## Must fix

### 1. A module can read the core's database password from its own environment

`src/Core/DotNetCloud.Core.Server/Supervisor/ProcessSupervisor.cs:659-703`

- **What this is:** The supervisor starts each module process and passes it a few variables.
- **Problem:** `ProcessStartInfo.Environment` starts as a copy of the core process's environment, and
  nothing clears it. Production installs set `ConnectionStrings__DefaultConnection`,
  `DOTNETCLOUD_CONFIG_DIR` and `DOTNETCLOUD_DATA_DIR` as process variables (compose, Helm, install
  docs). Any module — including a third-party store module — reads
  `Environment.GetEnvironmentVariable("ConnectionStrings__DefaultConnection")` and gets the core's
  database login, which is the login that owns every module's data.
- **Fix:** call `startInfo.Environment.Clear()` before adding anything, then add an allow-list (PATH,
  HOME, TMPDIR, DOTNET_ROOT, locale, and the module variables). Add a test that asserts no
  `ConnectionStrings__*`, `DOTNETCLOUD_CONFIG_DIR` or `DOTNETCLOUD_DATA_DIR` reach the child.
- **If we skip it:** the process sandbox is decoration. One malicious or buggy module owns the whole
  server's data.

### 2. Any folder dropped in `modules/` is trusted and auto-granted privileged capabilities

`supervisor/ModuleRegistryReconciler.cs:89-92`, `Sandbox/ModuleGrantSeeder.cs:140-147`

- **What this is:** On startup the core scans `modules/`, registers what it finds, and seeds its
  capability grants (what a module is allowed to call).
- **Problem:** A directory that was not there last time is classified `Bundled`, and
  `EnsureManifestGrantsAsync` writes `Granted` rows for every restricted **and privileged** capability
  the module's own manifest asks for (`ModuleGrantSeeder.cs:143-146`). The store install path forces
  `Pending`; the discovery path has no such anchor — "bundled" is inferred from "a directory exists".
  Any process running as the service account can write `modules/org.evil/` plus a manifest and become
  a fully trusted module on the next restart.
- **Fix:** auto-grant only module ids on a compiled-in first-party list. Everything else gets `Pending`
  and waits for an admin decision.
- **If we skip it:** the rule "a publisher cannot self-authorize through its own manifest" is false.

### 3. MFA can be switched off with a stolen session

`src/Core/DotNetCloud.Core.Server/Controllers/MfaController.cs:135-170`,
`src/Core/DotNetCloud.Core.Auth/Services/MfaService.cs:190-209`

- **What this is:** `POST /api/v1/core/auth/mfa/totp/disable` turns off two-factor login.
- **Problem:** The action only requires _any_ signed-in user. It never asks for the password or a TOTP
  code, and it does not rotate the security stamp. An attacker with a stolen browser session or access
  token calls it once, and the password alone now opens the account — including when the victim
  believed TOTP protected it.
- **Fix:** require the current password or a valid TOTP code in the request body, verify it, then call
  `DisableMfaAsync` and invalidate existing sessions.
- **If we skip it:** the second factor is one unauthenticated-in-spirit request away from off, so it
  protects nothing an attacker with a session already has.

### 4. A package's version string becomes a file path

`Controllers/AdminController.cs:1136-1156`, `Core/ModuleLoading/ModuleManifestLoader.cs:412`,
`Core.Packaging/ModulePackageFormat.cs:57-64`, `Packaging/ModuleInstallLayout.cs:104`

- **What this is:** Uploading a `.dncpkg` renames the temp upload to `<id>-<version>.dncpkg`, and
  install/upgrade later builds a directory from the same version.
- **Problem:** Version validation only parses the text before the first `-`
  (`manifest.Version.Split('-')[0]`). `"1.0.0-/../../../../tmp/pwned"` passes. `BuildFileName` does no
  cleaning, so `File.Move(..., overwrite: true)` writes attacker bytes outside the upload directory,
  and `Directory.Move(live, previousRoot/version)` later relocates the live module outside the modules
  root. The attacker needs an admin to install a package, but the package is the untrusted thing.
- **Fix:** validate `Version` with a strict SemVer pattern that rejects `/`, `\` and `..`, and pass the
  result through the existing containment helper before any `Path.Combine`.
- **If we skip it:** a store package can overwrite files the service account can write and make a
  module vanish on the next start.

### 5. Chat deletes old messages before checking whether the caller is even a member

`src/Modules/Chat/DotNetCloud.Modules.Chat.Data/Services/MessageService.cs:84-94`

- **What this is:** Sending a message with attachments first calls
  `MakeRoomForAttachmentsAsync`, which expires the channel's oldest attachment messages to stay under
  the configured cap.
- **Problem:** The membership check (`ChannelMembers.AnyAsync`) is on line 94, **after** the expiry has
  already deleted rows. A signed-in user who is not in the channel POSTs one message with attachments;
  the write is refused with `UnauthorizedAccessException`, but the channel's oldest messages are
  already gone. There is also no channel-exists check before the purge.
- **Fix:** move the membership check above line 84 (three lines moved).
- **If we skip it:** any user can erase any channel's history, one message at a time, and the caller
  never sees an error after the first.

### 6. Permanently deleting a file lowers chunk reference counts outside the transaction

`src/Modules/Files/.../Services/TrashService.cs:171-174,271-282`,
`src/Modules/Files/.../ChunkReferenceHelper.cs:91-108`

- **What this is:** File contents are stored once per 4 MiB chunk with a reference count; the trash
  cleanup deletes chunks whose count reaches zero.
- **Problem:** `ChunkReferenceHelper.DecrementAsync` uses `ExecuteUpdateAsync`, which commits
  immediately. The `FileVersion` and `FileVersionChunk` rows are only removed by the final
  `SaveChangesAsync` later. If that save fails, or the process dies between them, the counts are
  already down while the rows still point at the chunks — and `TrashCleanupService` then deletes
  content another file still uses. Nothing here is wrapped in a transaction.
- **Fix:** open one `BeginTransactionAsync` around the whole permanent-delete operation, and batch the
  per-node/per-chunk work inside it.
- **If we skip it:** a crash at the wrong moment silently destroys other users' file content.

### 7. The sync client deletes local files when the server tree is empty or partial

`src/Clients/DotNetCloud.Client.Core/Sync/SyncEngine.cs:1640-1665`

- **What this is:** Tree reconciliation deletes any tracked local file whose node id is not in the
  server's fresh tree.
- **Problem:** There is no "the tree looks wrong" guard. If the server answers
  `{success:true,data:null}`, `GetFolderTreeAsync` returns a root-only tree, `serverNodeIds` is empty,
  and every tracked file is treated as remotely deleted. Worse, a hash-compute failure (file locked,
  permission denied) is caught and logged as _"treating as unmodified"_ — which sends the file into the
  delete branch. The local-scan delete path has a mass-deletion guard; this one does not.
- **Fix:** refuse to act when the tree is empty/partial, treat a hash failure as "modified — keep", and
  skip paths under a scoped exclusion.
- **If we skip it:** one bad server response or one locked file wipes a user's local folder.

### 8. A same-size file is assumed unchanged, so a local edit is never uploaded

`src/Clients/DotNetCloud.Client.Core/Sync/SyncEngine.cs:869-891`

- **What this is:** When a local file is new to the state DB but exists on the server, the client
  compares sizes.
- **Problem:** On a size match it records the server's `ContentHash` and the file's _current_ mtime as
  `LocalModifiedAt`. The code comment says the mtime check will catch a later change — it cannot: the
  record was just stamped with that same mtime. A local edit that keeps the size (a year, an ID, a
  number, a name) is never uploaded. A later server change then downloads over it with no conflict
  copy.
- **Fix:** drop the size shortcut — compute the local hash and compare, or store `ContentHash = null`
  so a real comparison happens.
- **If we skip it:** edits silently disappear and the user cannot tell which side won.

### 9. Client TLS certificate errors are ignored for any host that resolves to a private address

`src/Clients/DotNetCloud.Client.Core/Auth/OAuthHttpClientHandlerFactory.cs:39-100`

- **What this is:** A shared HTTP handler decides when to accept a bad TLS certificate, as a
  convenience for self-hosted servers with self-signed certs.
- **Problem:** The callback returns `true` (accept) when the host has no dot, ends in `.local`/`.lan`/
  `.internal`/`.test`, or any DNS answer is loopback/private. This handler is the main one for the API
  client, SignalR, the event stream, and every Android HTTP client. Anyone who can answer DNS — a
  hijacked router, a malicious hotspot — makes their own host "private", so the client accepts their
  certificate and sends the bearer and refresh tokens to them.
- **Fix:** pin the server certificate (or SPKI) when the server is added, and require an explicit,
  per-server user opt-in for self-signed certs instead of guessing from DNS.
- **If we skip it:** token theft from a hostile network, with no warning.

### 10. Saved login tokens are readable by any local user and decryptable from public data

`src/Clients/DotNetCloud.Client.Core/Auth/EncryptedFileTokenStore.cs:36,153-156`

- **What this is:** The desktop client stores its refresh token encrypted in a file.
- **Problem:** The encryption key is `SHA256("dotnetcloud:" + MachineName + ":" + UserName)`. Both
  names are not secrets. The file is written with default permissions (usually world-readable
  `0644`). Any other account on the machine, or anyone holding a disk/backup copy, recovers the token.
  That is cleartext storage with extra steps.
- **Fix:** use the OS key store (DPAPI on Windows, Secret Service on Linux; Android already uses
  `SecureStorage`), or at minimum a random per-install key stored `0600`.
- **If we skip it:** a local unprivileged user can take over the cloud account.

### 11. First mailbox sync loads the whole inbox and every attachment into memory

`src/Modules/Email/.../Services/ImapSmtpEmailProvider.cs:139,169-196,665-668`

- **What this is:** The first IMAP sync has no "last seen" marker, so it fetches everything.
- **Problem:** `FetchAsync(0, -1)` pulls every message summary, then `GetMessageAsync` pulls every full
  MIME message. Two to three queries run per message for the thread and the existing-row check, and
  each attachment is decoded into an unbounded `MemoryStream` before being written. A 50 000-message
  inbox means ~150 000 DB round-trips and tens of full messages alive at once; one 200 MB attachment is
  a 200 MB managed allocation inside the module host.
- **Fix:** fetch in pages (e.g. 500), store a `lastUid` watermark after each page, and stream
  attachments to storage with a size cap.
- **If we skip it:** the email module is killed by the OOM killer on the first real mailbox, and the
  sync never completes because the watermark never advances.

### 12. Opening a busy chat channel multiplies rows and makes one directory call per message

`src/Modules/Chat/.../Services/MessageService.cs:338-349,715`

- **What this is:** `GetMessagesAsync` loads messages with their attachments, reactions, mentions and
  link preview.
- **Problem:** Three collection `Include`s in one query produce a cartesian join — 2 attachments ×
  20 reactions × 5 mentions = 200 rows for one message. Then `ToMessageDtoAsync` calls
  `IUserDirectory.GetDisplayNamesAsync` once per message, which is a gRPC round-trip from the module
  host. A 100-message page is 100 RPCs. Busy channels become unusable first.
- **Fix:** `.AsSplitQuery()`, and fetch display names for the whole page in one call.
- **If we skip it:** chat scroll stalls and the module saturates its socket as soon as a channel gets
  busy.

### 13. Opening a folder loads every descendant file row in the account into memory

`src/Modules/Files/.../Services/FileService.cs:941-1000` (called from lines 200, 218, 263, 326)

- **What this is:** Folder listings show each child folder's total size and file count.
- **Problem:** To compute those subtotals the service queries `FileNodes` by
  `MaterializedPath.StartsWith(parentPrefix)` and materialises path + size for every descendant, then
  sums in C#. Open a subfolder in a 500 000-file account and 500 000 rows are read and allocated —
  per request, per user. Concurrent browsing stacks the allocations.
- **Fix:** group in SQL (sum by the first path segment below the parent), or keep a denormalised
  `SubtreeSize` on folder rows.
- **If we skip it:** the files module gets slower with every file the user adds, and large accounts
  time out or exhaust memory.

---

## Should fix

### 14. Tracks webhooks can be pointed at internal services (SSRF)

`src/Modules/Tracks/.../WebhookService.cs:33-42`,
`src/Modules/Tracks/.../WebhookDeliveryService.cs:56-75`

- **What this is:** A board owner registers a webhook URL; the server POSTs signed JSON to it and
  stores the response body.
- **Problem:** The URL is accepted as-is. No scheme, address or redirect filtering, and the response
  is read with no size cap. `http://169.254.169.254/latest/meta-data/...` (cloud metadata),
  `http://127.0.0.1:9200/` and LAN hosts are all reachable, and the reply is saved into
  `WebhookDeliveries` where the owner can read it.
- **Fix:** reuse the `SafeUrlFetcher` that Chat and Bookmarks already use (it re-checks DNS and blocks
  private/special addresses on every redirect), and cap the response read.
- **If we skip it:** any board owner can use the server as a proxy into the private network.

### 15. A user-supplied email rule regex has no timeout

`src/Modules/Email/.../Services/EmailRuleService.cs:322-323`

- **What this is:** Email rules match on subject, body or address; one operator is a regex the account
  owner provides.
- **Problem:** `Regex.IsMatch(value, condition.Value)` runs with no timeout and no cancellation, inside
  the single email module process. A pattern like `(a+)+$` against a long subject line pins the module's
  CPU and stalls every mailbox sync until restart. (This is "ReDoS": a pattern that takes exponential
  time on the wrong input.)
- **Fix:** compile with `TimeSpan.FromMilliseconds(100)` at match time, and reject patterns that fail
  to compile when the rule is saved.
- **If we skip it:** one malformed rule freezes email for every user on the server.

### 16. One locked file stops syncing forever

`src/Clients/DotNetCloud.Client.Core/Sync/SyncEngine.cs:1385-1406`

- **What this is:** A sync pass applies each change from a page, then saves the page cursor.
- **Problem:** The per-change handlers are called without a `try`. A very ordinary failure — deleting a
  file open in Excel (`UnauthorizedAccessException`), moving onto an existing name, a full disk during a
  conflict copy — throws out of the pass. The cursor is never saved, so every later pass replays the
  same page and fails on the same change. Sync is dead until the user closes the file.
- **Fix:** catch per change, log it, move it to the failed queue, and keep the cursor advancing per
  page.
- **If we skip it:** "sync stopped working" reports with no error the user can act on.

### 17. On Linux, two files differing only by case kill every sync pass

`src/Clients/DotNetCloud.Client.Core/Sync/SyncEngine.cs:582`

- **What this is:** Tracked records are put into a dictionary keyed by local path.
- **Problem:** The comparer is `OrdinalIgnoreCase`, but Linux paths are case-sensitive. `notes.txt`
  and `Notes.txt` both exist, `ToDictionary` throws `ArgumentException`, and the exception repeats on
  every pass. No file syncs until the user renames one. Even without the throw, the comparer maps
  those two paths onto the same record.
- **Fix:** use `StringComparer.Ordinal` on Linux (match the exclusion paths' OS-dependent comparer)
  and de-duplicate keys before building the dictionary.
- **If we skip it:** a sync client that is permanently dead on Linux with a cryptic log.

### 18. Listing music runs one star-check query per track

`src/Modules/Music/.../Services/TrackService.cs:315-318`

- **What this is:** `MapToDto` checks `_db.StarredItems.Any(...)` for each track to mark favourites.
- **Problem:** Every list endpoint (`ListTracksAsync`, album, search, recent, random, playlist) calls it
  for every row, so a 50-track page is 50 blocking database round-trips. The code already has a
  `MapToDtoLightweight` and a batched overload used elsewhere — this is a known duplicate path.
- **Fix:** load stars for the page's ids in one query and use the existing batched overload.
- **If we skip it:** the music library page is several times slower than it needs to be and degrades
  linearly with library size.

### 19. Backup says "success" when it skipped the config files

`src/Core/DotNetCloud.Core.Server/Services/BackupService.cs:122-136,176-183`

- **What this is:** Restore copies the archive's config files and (optionally) restores the database.
- **Problem:** On a hardened install the service account cannot overwrite root-owned config files. The
  copy failure is logged as a warning and the run still returns `Success = true`. The database is now
  restored while `config.json` and the TLS material are the old ones — a mismatch that can make the
  instance unusable, with the operator told the restore worked.
- **Fix:** collect failed files and return `Success = false` (or an explicit `Partial`) with the list.
- **If we skip it:** the one moment the backup matters is the moment the operator is misled.

---

## Nice to have

### 20. Ten copies of the same log-sanitising helper (lean)

`Supervisor/ProcessSupervisor.cs:773`, `Supervisor/ResourceLimiter.cs:453`,
`Controllers/UserSettingsController.cs:67`, and private copies in Video (×4), Music (×2), plus others.

- **What this is:** `SanitizeForLog` — strip CR/LF before logging user input — is re-implemented as a
  private static method in at least ten classes.
- **Problem:** They can drift, and one fix (a new attack character) has to be repeated ten times. The
  same pattern exists for path containment (`PathContainment` vs `ModuleStorePaths.IsInside` vs
  hand-written `StartsWith` checks) and for the music `MapToDto` / `MapToDtoLightweight` pair.
- **Fix:** one helper in `DotNetCloud.Core.ServiceDefaults` (or `DotNetCloud.Core`) and one path helper
  in `Core.Packaging`; delete the copies.
- **If we skip it:** every security fix is a ten-file fix, and one missed copy is the hole.

---

**Left out:** about 14 smaller findings, including `maxCoreVersion` parsed but never enforced, store
"latest" able to pick a pre-release over the stable release, `StopTyping` able to spoof activity in any
channel, video `Range` parsing that throws 500 on `bytes=0-abc`, uninstall leaving module data dirs and
temporaries on disk, uninstall able to be restarted by the reconcile loop mid-way, user-settings writes
returning 500 on over-long or concurrent input, the response-envelope middleware buffering every
response before applying its size limit, the AI module resending full history and saving a cancelled
stream as a complete answer, Photos paging on a non-unique sort key with an unclamped `take`, calendar
search silently truncating at 10 000 occurrences, the elevated updater copying from a user-writable
temp directory, `ReconcileServerTreeAsync` building local paths from server names without a containment
check, and several process-wide dictionaries that only grow (`ChatHub.MessageChannelMap`,
`EmailSyncService._statuses`, video stream tokens).

**Verdict:** Not healthy. Fix the module trust boundary (1, 2) and the file-deletion paths (5, 6, 7)
first — those are the ones that lose user data or hand a module the core database.

**Lean:** about −150 lines possible, −0 packages. The duplication is in helpers, not dependencies; no
package in `Directory.Packages.props` was proven unused in this pass.

**Not checked:** Blazor/Razor UI and the WASM module UIs; Contacts, Notes and Bookmarks logic; EF
migrations and most entity configurations; Android feature screens; Windows Cloud Filter internals;
the test bodies (only their names); anything after the four read passes that produced this report. The
build and test suite were not run as part of the audit.

---

## Resolution

All 20 findings were fixed. Nothing is committed; the changes sit on `chore/ponytail-audit`.

| # | Fix | Regression test |
| --- | --- | --- |
| 1 | `ModuleChildEnvironment` clears the inherited environment and re-adds an allow-list only. | `ModuleChildEnvironmentTests` (core secrets never reach the child) |
| 2 | `BundledModules` allow-list; only product ids are auto-granted, everything else stays `Pending`. | `BundledModulesTests` |
| 3 | Disable MFA requires a TOTP/recovery code or the password, then revokes all sessions. UI asks for the code. | `MfaServiceTests.VerifyReauthentication_*` |
| 4 | `ModuleVersionValidator` (strict SemVer, no separators), `BuildFileName` guard, rollback-slot containment. | `ModuleVersionValidatorTests`, `ModulePackageTests.BuildFileName_*` |
| 5 | Membership check moved above retention. | existing chat send tests |
| 6 | Permanent delete runs in one transaction; refcount decrements commit with the row deletes. | existing trash tests |
| 7 | Empty/partial tree refuses reverse reconciliation; hash failure keeps the file; scoped/ignored/size-limited paths are skipped. | `SyncAsync_ReverseReconciliation_EmptyServerTree_KeepsLocalFile` + updated delete test |
| 8 | Size match no longer implies identity; the file is queued for a hash-checked upload. | client suite |
| 9 | DNS-answer inference removed; self-signed certs are pinned per host (SPKI, trust on first use). | `CertificatePinStoreTests` |
| 10 | Random per-install key (`.token-key`, user-only), token files written `0600`. | updated token-store tests |
| 11 | IMAP index fetch paged; duplicate bulk fetch removed; attachments decode to a delete-on-close temp file with a size cap. | email suite |
| 12 | `AsSplitQuery`; sender display names resolved once per page. | chat suite |
| 13 | Subtree totals grouped and summed in SQL. | files suite |
| 14 | Webhook URL validated on save, DNS re-validated at connect, redirects disabled, response capped. | `WebhookUrlValidatorTests` |
| 15 | Rule regex compiled with a 100 ms timeout; invalid patterns rejected on save. | email suite |
| 16 | Each remote change is isolated; the page cursor still advances. | client suite |
| 17 | OS-dependent path comparer on Linux. | client suite |
| 18 | Star flags resolved for the page in one query. | music suite |
| 19 | Restore reports failure and lists config files it could not write. | updated `RestoreBackupAsync_RestoresIsolatedModuleData` |
| 20 | Custom `SanitizeForLog` bodies delegate to the shared `LogSanitizer`. | build |

**Verification run:** `Core`, `Core.Packaging`, `Core.Auth`, `Core.Server`, `Client.Core`, `Chat`,
`Files`, `Music`, `Tracks` and `Email` test projects are green (after the two test updates above).
The Android head was not built on this Linux host; it only uses the unchanged handler factory API.

**Still open (not defects, but worth knowing):**
- The client now pins a self-signed key on first use. An existing install that trusted a LAN server
  keeps working; if the server certificate is regenerated, the user must clear
  `<ApplicationData>/DotNetCloud/tls-pins` once.
- Token files encrypted by an older client build cannot be decrypted with the new per-install key, so
  the user signs in once after upgrading.
- A first IMAP sync still builds one summary object per message; the bytes and the duplicate fetch are
  gone, but a 100k-message mailbox is still a long first sync. Paging the summary fetch too is the next
  step if that becomes a report.
