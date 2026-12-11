# Repository audit (second pass) — 2026-12-11

Run with the `ponytail-audit` skill. One-shot report. No code was changed.

This is the **second** audit on this date. The first (`2026-12-11-ponytail-audit.md`) covered the
server-side Files/share/settings paths and all ten of its findings are fixed. This pass deliberately
went to the areas that were not read then: the desktop sync client, Chat, Email, the extraction
worker, and the authentication/MFA surface. Nothing in this report repeats the first one.

**What this repo does:** DotNetCloud is a self-hosted cloud platform written in C# on .NET 10. A core
server supervises feature modules (Files, Chat, Email, Calendar, Tracks, Photos and others), each a
separate process reached over gRPC, and users reach the whole thing through a Blazor web UI plus
Windows/Linux sync clients and an Android app.

**Load assumed:** a small team or family on one server — tens of concurrent users, a handful of module
processes on one machine, folders of tens of thousands of files on each synced client, and mailboxes of
tens of thousands of messages. Not multi-tenant SaaS scale. "Expected load" below means that.

> **Status (2026-12-11, branch `chore/ponytail-audit`):** all twenty findings addressed. The six
> smaller items listed at the end were not changed. Tests added: chat read authorisation (3), chat SVG
> rejection, MFA secret guard, MFA API policy integration test, copied-file version/chunk reference,
> repeated-chunk upload, folder recursive size, trash-purge quota/event, email rule folder, sync
> mass-delete guard. Suites: Core.Server 1879, Core.Auth 199, Chat 1506, Files 1028, Email 110,
> Client.Core 313, SyncTray 149, MFA integration 8.
> Details in `docs/MASTER_PROJECT_PLAN.md` → "Repository Audit Fixes — second pass (2026-12-11)".

## Must fix

1. **Any signed-in user can read any channel or direct message in Chat**
   (`src/Modules/Chat/DotNetCloud.Modules.Chat.Data/Services/MessageService.cs:322-410`,
   `src/Modules/Chat/DotNetCloud.Modules.Chat.Host/Services/ChatGrpcService.cs:195-228`)
   - **What this is:** A "channel" is a chat room; a direct message (DM) channel is the private
     two-person case. Reading messages is `GetMessagesAsync`, `SearchMessagesAsync` and
     `GetMessageAsync`, exposed by `ChatController.cs:641/663/707/881`.
   - **Problem:** All three read methods filter only by `ChannelId` and never look at
     `ChannelMembers`. `GetMessageAsync` ignores the `caller` argument completely. The controller's
     `[Authorize]` only proves _someone_ is signed in. Sending and deleting are checked; reading is
     not. A user removed from a group keeps full read access, and a leaked channel id exposes an
     entire DM. Notes, Calendar and Bookmarks all check ownership — Chat is the outlier.
   - **Fix:** Add the same membership check that `ReactionService.cs:134-150` already has
     (`EnsureCallerCanAccessChannelAsync`) at the top of the three methods; for `GetMessageAsync`,
     load the message then check its channel. Same check in `ChatGrpcService.GetMessages`.
   - **If we skip it:** One private conversation is one guessed id away from any account.

2. **A sync root that looks empty deletes the entire server copy**
   (`src/Clients/DotNetCloud.Client.Core/Sync/SyncEngine.cs:966-1020`, queue at `1214-1230`,
   execution at `2495`)
   - **What this is:** The desktop client compares its local folder with its own record list; any
     tracked file that `File.Exists` says is missing becomes a pending delete sent to the server.
   - **Problem:** There is no sanity check on how much disappeared. If the sync folder is on an
     external or network drive that is not mounted yet, was restored empty, or became unreadable
     after a permission change, the scan finds zero files and queues a delete for every tracked file
     and folder. Selective-sync exclusions are the only filter.
   - **Fix:** Before queuing deletions, stop if the scan found no local files, or if the missing count
     is above a large share (say half) of all records. Log it and show the user a confirmation.
   - **If we skip it:** One unmounted drive destroys the user's whole library on the server, and the
     client calls it a sync.

3. **An interrupted download is uploaded back over the good server copy**
   (`src/Clients/DotNetCloud.Client.Core/Sync/SyncEngine.cs:2404-2425`)
   - **What this is:** On a download the client opens the destination path with `File.Create`, which
     empties the file first, then streams the new content into it.
   - **Problem:** If the app quit, the network drops or the disk fills mid-download, the file is left
     half-written at that path while the record still holds the old size and hash. On the next start
     the download is discarded, the half-written file looks locally modified, and it is uploaded —
     replacing the intact server version. The good bytes now exist nowhere.
   - **Fix:** Download to `path + ".dnctmp"` and `File.Move(tmp, path, overwrite: true)` only after
     the copy completes. Same directory makes the rename atomic.
   - **If we skip it:** A cancelled download permanently corrupts a server file.

4. **A copied file cannot be opened, and its stored bytes can be freed with the original**
   (`src/Modules/Files/DotNetCloud.Modules.Files.Data/Services/FileService.cs:512-590`,
   download path `DownloadService.cs:78-88` and repair at `598-635`)
   - **What this is:** Copying a file creates a new `FileNode` that reuses the source's `ContentHash`
     and `StoragePath`, with `CurrentVersion = 1`. `FileService.cs` contains no `FileVersion` or
     `FileVersionChunk` code at all.
   - **Problem:** Downloads load the newest `FileVersion`. A copy of a file split into several chunks
     therefore finds no version; the auto-repair fallback only handles whole-file media and
     single-chunk files, so the copy returns 404 "No version found for file" forever. Separately, the
     copy adds no chunk reference, so when the original is permanently deleted its chunk reference
     count reaches zero and the chunk cleaner deletes the shared blobs — the copy loses its bytes.
   - **Fix:** In `CopyAsync` (and `CopyChildrenAsync`, and the duplicate in
     `FilesGrpcService.CopyNode`), create a version from the source's newest version, copy its
     version-chunk rows, and increment each chunk's reference count.
   - **If we skip it:** "Copy" produces an item the user cannot open, and a later cleanup removes the
     bytes behind it.

5. **The MFA setup endpoint hands out the live authenticator secret**
   (`src/Core/DotNetCloud.Core.Server/Controllers/MfaController.cs:51-96`, `MfaService.cs:209-232`)
   - **What this is:** `POST /api/v1/core/auth/mfa/totp/setup` returns the shared key and the
     `otpauth://` QR string for the user's authenticator app.
   - **Problem:** The "is MFA already on" check exists only on the `regenerate=true` branch. With
     `regenerate=false`, an account that already has MFA gets its existing secret back. Anyone with a
     stolen session cookie or bearer token — exactly what MFA is meant to survive — can copy the seed
     into their own authenticator and satisfy MFA forever, including after a password change.
   - **Fix:** Refuse to return an existing key when two-factor is enabled; require disabling first
     (which is the documented flow for `regenerate=true` already).
   - **If we skip it:** MFA adds no protection against stolen sessions, and nothing warns the user.

6. **"MFA required" is enforced only on page loads, not on the API or the token endpoint**
   (`src/Core/DotNetCloud.Core.Server/Middleware/MfaSetupRequiredMiddleware.cs:28-52`,
   `AuthSessionController.cs:71-91`)
   - **What this is:** The middleware sends an un-enrolled user to the setup page. Its allow-list
     includes `/api/` and `/connect/`.
   - **Problem:** Form login issues a full Identity cookie _before_ redirecting to the setup page. An
     un-enrolled user who ignores the page can keep calling every `/api/v1/...` endpoint (the module
     proxy mints assertions from that cookie) and can complete `/connect/authorize` →
     `/connect/token` to get a bearer token plus a 7-day refresh token. The `AdminMfaRequired` setting
     is not checked here at all, so an already signed-in admin is never asked.
   - **Fix:** Allow only the enrolment endpoints (`/api/v1/core/auth/mfa/...`), return `403` — not a
     redirect — for `/api/` and `/connect/` under the policy, and check the admin policy too.
   - **If we skip it:** Turning on "TOTP for all users" changes nothing for anyone using the API.

7. **TOTP guesses on the API login are never counted, so the account never locks**
   (`src/Core/DotNetCloud.Core.Auth/Services/AuthService.cs:325-356`)
   - **What this is:** API login checks the password, resets the failure counter, then checks the TOTP
     code.
   - **Problem:** A wrong code throws without `AccessFailedAsync`, and every retry re-checking the
     correct password resets the counter again. A 6-digit code with the usual one-step window means
     about three valid codes at any moment. With the anonymous rate limit of 100 requests/minute per
     address, a phished password becomes a full login in days — and the web-form login, which does
     lock after 5 failures, is the only path that is protected.
   - **Fix:** Call `AccessFailedAsync` on a wrong code and do not reset the counter until the TOTP
     step passes.
   - **If we skip it:** The second factor can be brute-forced by anyone who has the first one.

## Should fix

8. **Chunk upload sizes its buffer from the client's `Content-Length` before any check**
   (`src/Modules/Files/DotNetCloud.Modules.Files.Host/Controllers/FilesController.cs:336-347`)
   - **What this is:** The endpoint reads the declared body length and allocates `new byte[length]`,
     then reads the body into it.
   - **Problem:** The real per-chunk ceiling (16 MB) is enforced later, after the whole body is
     already in memory, and there is no early `413`. Anything under the host's body limit is allocated
     per request, so many concurrent uploads multiply memory; raising the limit to allow big uploads
     raises the allocation with it. A length above 2 GB also overflows the `(int)` cast.
   - **Fix:** Reject a declared length above the chunk ceiling with `413` before allocating, and read
     into a pooled buffer capped at that ceiling.
   - **If we skip it:** Memory use per chunk request is set by the caller, not by us.

9. **A file with a repeated chunk can never finish uploading**
   (`src/Modules/Files/DotNetCloud.Modules.Files.Data/Services/ChunkedUploadService.cs:308-322`,
   `src/Modules/Files/DotNetCloud.Modules.Files.Data/ChunkReferenceHelper.cs:45-68`)
   - **What this is:** The client sends the list of chunk hashes; completion checks that each listed
     chunk is stored.
   - **Problem:** The stored list is compared by count: distinct stored hashes vs. the raw list. A file
     with the same block twice (a zero-filled image, padded installer, any repeated 1–16 MB block)
     sends a duplicate hash, the counts never match, and completion always says a chunk is missing —
     retrying cannot help. If the counts ever did match, the reference count would be raised once per
     distinct chunk but lowered once per position, deleting a blob another file still needs.
   - **Fix:** Compare against `manifest.Distinct().Count()`, and increment reference counts by group
     count (`GroupBy` → add `Count()`), keeping one version-chunk row per position.
   - **If we skip it:** Some legitimate files are permanently un-uploadable.

10. **Changing the password in the web UI leaves every OAuth token alive**
    (`src/Core/DotNetCloud.Core.Server/Controllers/AuthSessionController.cs:186-197` vs.
    `Core.Auth/Services/AuthService.cs:566`)
    - **What this is:** The form password change rolls the Identity security stamp (cookies die) and
      then stops. The API path additionally calls `IAccountCredentialInvalidator`.
    - **Problem:** Bearer and refresh tokens are not tied to the security stamp and are not revoked
      here, so an attacker holding a stolen 7-day refresh token keeps minting 60-minute access tokens
      after the victim responds to the incident — which is exactly when a password gets changed.
    - **Fix:** Call the same credential invalidator after a successful form change.
    - **If we skip it:** "Change your password" does not remove the intruder.

11. **Mail rules act on the INBOX for a message id that belongs to another folder**
    (`src/Modules/Email/DotNetCloud.Modules.Email.Data/Services/ImapSmtpEmailProvider.cs:470-500`,
    driven by `EmailRuleService.cs:236-256`)
    - **What this is:** A rule action carries IMAP message ids (UIDs). Those ids are numbered per
      folder, so the same number names a different message in each folder.
    - **Problem:** Rules load the newest 200 unread messages from all folders, but `ApplyActionsAsync`
      always opens `client.Inbox` and applies flags/moves there. A rule matching an archived message
      with UID 412 will move or star an unrelated INBOX message with UID 412. The user sees mail jump
      between folders and the intended message untouched.
    - **Fix:** Carry the folder with each action and open that folder once per batch instead of INBOX
      per message.
    - **If we skip it:** Rule matches silently hit the wrong mail.

12. **Automatic trash purge frees no quota and tells no client**
    (`src/Modules/Files/DotNetCloud.Modules.Files.Data/Services/Background/TrashCleanupService.cs:116-150`)
    - **What this is:** After the retention period (30 days by default) a background job permanently
      deletes trash.
    - **Problem:** Unlike the interactive empty-trash path, this job never adjusts used bytes and never
      stamps a sync sequence. With the default setting that trashed bytes count against quota, a user
      stays at "9.5 GB of 10 GB used" after 4 GB is purged, is refused uploads, and synced devices
      keep showing the purged files until a full resync.
    - **Fix:** Do what the interactive delete does — adjust the owner's used bytes and stamp a sync
      sequence per purged node.
    - **If we skip it:** Users are locked out of uploads by storage that no longer exists.

13. **Every folder listing runs one size query per subfolder**
    (`src/Modules/Files/DotNetCloud.Modules.Files.Data/Services/FileService.cs:199-201`, `866-886`)
    - **What this is:** When a folder is opened, each child folder's total size is computed by summing
      the sizes of all files below it.
    - **Problem:** The loop issues one `SUM ... WHERE MaterializedPath LIKE 'prefix/%'` per folder. The
      path index is a plain btree, which PostgreSQL does not use for a `LIKE 'prefix%'` without the
      right operator class, so each of, say, 300 subfolders can scan the whole node table.
    - **Fix:** Fetch sizes for the visible level in one grouped query and sum the parts in memory, or
      batch the sums. Drop the per-folder loop.
    - **If we skip it:** Opening a big folder takes seconds and pins a connection.

14. **The module gRPC delete is a second, weaker delete**
    (`src/Modules/Files/DotNetCloud.Modules.Files.Host/Services/FilesGrpcService.cs:498-548` vs.
    `FileService.cs:589-660`)
    - **What this is:** Modules delete files through `DeleteNode`. The UI deletes through
      `FileService.DeleteAsync`.
    - **Problem:** The gRPC path sets four soft-delete fields and saves. It does not clear the parent,
      does not soft-delete a folder's descendants, does not remove shares, does not stamp a sync
      sequence and does not update default-content tracking. Files deleted by a module stay on every
      synced device forever, remain shared, and starter files come back.
    - **Fix:** Have `DeleteNode` call the same code as `FileService.DeleteAsync`.
    - **If we skip it:** Delete means two different things depending on which door you came through.

15. **One remote file name the local OS rejects stops all syncing**
    (`src/Clients/DotNetCloud.Client.Core/Sync/SyncEngine.cs:1279-1280`, `2575-2582`)
    - **What this is:** Remote folder and file names are used directly as local paths.
    - **Problem:** A name that Windows cannot represent (`a:b`, `R&D|x`, trailing dot, `CON`) or that
      escapes the sync root throws inside the change loop, and nothing catches it per change. The page
      cursor is then not saved, so every later pass re-reads the same page and fails at the same node.
      The local scan and upload never run again.
    - **Fix:** Wrap each change's path work in `try/catch` and skip that node with a log line; make the
      containment check skip instead of throwing.
    - **If we skip it:** One odd file name from a phone freezes a desktop client permanently.

16. **In on-demand mode, FUSE writes exist only in memory**
    (`src/Clients/DotNetCloud.Client.Core/Platform/Linux/DotNetCloudFuseOperations.cs:335-372`)
    - **What this is:** "Files on demand" (FUSE) shows server files as local files and keeps edited
      content in a memory cache, queueing an upload for the real path.
    - **Problem:** `Write`/`Truncate`/`Create` only update the cache; nothing writes the bytes to disk.
      If the queued upload is cleared on restart (which it is) or the cache entry is evicted, the file
      on disk — or the re-downloaded server copy — is the old version. The edit is lost silently.
    - **Fix:** After updating the cache, write the buffer to the real path (temp file + rename) so the
      upload and the next start read real bytes.
    - **If we skip it:** In this mode, saving a document can silently lose the edit.

17. **FUSE rename always fails**
    (`src/Clients/DotNetCloud.Client.Core/Platform/Linux/DotNetCloudFuseOperations.cs:470-490`,
    `LocalState/LocalStateDb.cs:113-120`)
    - **What this is:** FUSE `Rename` updates the row's path and calls `UpsertFileRecordAsync`.
    - **Problem:** Upsert looks the record up by local path, finds nothing at the new path, and inserts
      the row again with its existing primary key. That insert violates the key and the operation
      returns `EIO`. The state helper meant for this case, `UpdateFileRecordPathAsync`, exists and is
      used by the sync engine.
    - **Fix:** Call `UpdateFileRecordPathAsync` and drop the upsert/remove pair.
    - **If we skip it:** `mv` on the mount always fails.

18. **Chat image uploads are served without signing in, and SVG is accepted**
    (`src/Modules/Chat/DotNetCloud.Modules.Chat.Host/Controllers/ChatController.cs:951-961`,
    `LocalChatImageStore.cs:17-21`)
    - **What this is:** Chat images are stored and fetched by file name under
      `/api/v1/chat/uploads/{fileName}`; the fetch endpoint is `[AllowAnonymous]`.
    - **Problem:** Anyone holding the URL gets the image forever — usually a private screenshot.
      The accepted types include `image/svg+xml`, which can carry script; today only the global
      Content-Security-Policy stops it running on the app origin.
    - **Fix:** Send `image/svg+xml` away, and require authentication on the fetch endpoint (the file
      name already has to be unguessable, so a short-lived signed URL is another option).
    - **If we skip it:** Shared chat links leak private images, and one CSP change turns them into
      script hosts.

## Nice to have

19. **Ten controllers each carry their own copy of `TryGetUserId`**
    (`src/Core/DotNetCloud.Core.Server/Controllers/` — `MfaController.cs:294`, `AuthController.cs`,
    `UserManagementController.cs`, `AdminController.cs`, `DeviceController.cs` and five more)
    - **What this is:** Ten identical 12-line helpers that read the user id from the signed-in
      principal.
    - **Problem:** Claim handling is security code. A change to which claim is trusted (or the order
      they are read in) must be made in ten places, and one will be missed.
    - **Fix:** One protected helper in a shared base controller.
    - **If we skip it:** The copies drift, and one of them trusts a different claim.

20. **Four one-off Python repair scripts are committed**
    (`scripts/fix_poker_calls.py` 129 lines, `scripts/fix_sprint_api.py` 77,
    `scripts/fix_sprint_api_v2.py` 69, `scripts/fix_test_names.py` 410)
    - **What this is:** Scripts that rewrote source files once during a refactor.
    - **Problem:** Nothing references them, they are not part of any build, and they encode stale
      assumptions about files that have since changed. They look runnable, which is worse than absent.
    - **Fix:** Delete all four (git history keeps them).
    - **If we skip it:** Someone runs one against today's tree and re-applies an old edit.

## Verdict

Fix 1 to 5 first. Finding 1 is a privacy breach with a one-call exploit, and 2–4 destroy user data
without any error being shown; all five are small, local changes. Finding 5 is a one-line guard.

## Lean

`-800 lines, -0 dependencies` possible: about 120 from the ten duplicated helpers and 685 from the
four committed repair scripts.

## Not checked

- Blazor UI pages and components (about 700 `.razor`/`.razor.cs` files), the SyncTray view models, the
  Android app and the browser extension were not read.
- WOPI/Collabora, module packaging/signing internals, the module store tooling and all database
  migrations were not read.
- Photos/Music/Video indexing and the Tracks module (beyond the first audit's findings) were not
  reviewed; neither was the module supervisor/process sandbox.
- Six smaller findings were left out of the list: the sync rename-detection hash loop that re-hashes
  every new file once per missing file, the conflict resolver reading whole files into strings, the
  chat display-name lookup that runs once per message, the email temp-file cleanup that runs one SQL
  query per file on disk, recovery codes that are issued but cannot be used to sign in, and email
  addresses written to logs and the audit trail.
- No build, no test run and no load test was performed. Load statements are reasoning about the code,
  not measurements.
