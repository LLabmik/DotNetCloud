# Whole-repo audit — pass 3 (2026-12-11)

> Third audit pass on `chore/ponytail-audit`. The first pass and its resolution table are in
> `docs/PONYTAIL_AUDIT_2026-12-11.md`; a second pass is in the git history
> (`7812cd93`, `93f95efa`, `1aa89e73`). This pass found different problems — the earlier fixes are
> assumed present and were not re-audited.

## What this repo does

It is a self-hosted cloud server (files, chat, calendar, contacts, notes, music, photos, video,
email, bookmarks, AI) written in C# on .NET 10. One "core" process supervises about fifteen feature
processes and calls them only over gRPC on a local socket; a Blazor web UI, a desktop sync client
(SyncTray) and an Android app talk to the core over HTTP. Each feature has its own database schema.

**Load assumed:** one self-hosted server, tens of users, about fifteen module processes, several
desktop/mobile clients syncing at once, and occasional multi-gigabyte media uploads. I judged scale
against that, not against a public-internet service.

---

## Must fix

### 1. A module that crashes on every start restarts forever

`src/Core/DotNetCloud.Core.Server/Supervisor/ProcessSupervisor.cs:430-441`, `:1244-1300`

- **What this is:** After a crash the supervisor counts restart attempts, waits with a growing delay,
  then starts the module again.
- **Problem:** `HandleCrashedModuleAsync` increments the counter on the _old_ handle, then calls
  `StartModuleCoreAsync`, which builds a **new** `ModuleProcessHandle` (`:430-441`) and stores it in
  `_modules`. The new handle has `ConsecutiveRestarts = 0`, so the cap check (`:1272`) never fires
  and the backoff always computes `2^0`. A module with a missing native library or a bad schema
  restarts roughly every second, forever, instead of ending in `Failed`.
- **Fix:** Keep the restart count outside the handle (a `ConcurrentDictionary<string,int>` keyed by
  module id), or reuse the existing handle when its status is `Crashed`/`WaitingForRestart`.
- **If we skip it:** A broken module becomes a permanent spawn / DB-connect / crash loop that nobody
  is told about, and `MaxRestartAttempts` / `MaxRestartDelay` stay decorative.

### 2. A 45-second database outage restarts every module in a loop

`ProcessSupervisor.cs:1048-1073`

- **What this is:** The supervisor probes each module every 15 seconds and force-kills it after three
  failed probes.
- **Problem:** A module health check includes its database probe (for example
  `src/Modules/Chat/DotNetCloud.Modules.Chat.Host/Services/ChatHealthCheck.cs:53-56`). During a
  Postgres/SQL Server restart every module reports `Unhealthy`, is killed, is restarted, fails again
  and is killed again. `docs/DB_OUTAGE_RESILIENCE_PLAN.md` says the supervisor restarts only when a
  process _exits_; a database blip currently restarts the whole fleet.
- **Fix:** While the core's `DatabaseConnectivityState.IsAvailable` is false, reset the failure
  counter instead of killing; kill only on process exit or transport failure.
- **If we skip it:** Routine database maintenance becomes a fleet-wide restart storm and a log flood.

### 3. The hourly chunk cleaner deletes chunks of uploads still in progress

`src/Modules/Files/DotNetCloud.Modules.Files.Data/Services/Background/UploadSessionCleanupService.cs:112-145`

- **What this is:** Uploaded chunks are stored with `ReferenceCount = 0`
  (`ChunkedUploadService.cs:257-263`) and only counted when the upload completes. An hourly job
  deletes every chunk with `ReferenceCount <= 0` and no version link.
- **Problem:** A 16 GB upload is about 4,100 chunks and takes longer than an hour. Every chunk sent
  before the hourly pass is deleted; `CompleteUploadAsync` then fails with "Missing N chunk(s)" and
  the client must resend the whole file. A second race in the same block: between deleting the row
  and deleting the blob, a concurrent upload of the same content recreates both at the same
  content-addressed path, and the cleaner unlinks the fresh blob. Downloads then fail even though the
  database says the chunk exists.
- **Fix:** Skip chunks named in an active (in-progress, not expired) session's `ChunkManifest`, and
  re-check `FileChunks.AnyAsync(...)` immediately before deleting the blob. `TrashCleanupService.cs:200-240`
  has the same block and needs the same fix.
- **If we skip it:** Large uploads fail at random, and occasionally an upload "succeeds" with a row
  pointing at a deleted file. The test `CleanupAsync_OrphanedChunk_DeletesFromStorageAndDb` locks in
  the wrong behaviour; there is no test for an in-flight chunk.

### 4. Deleting the newest version leaves the file serving old content

`src/Modules/Files/DotNetCloud.Modules.Files.Data/Services/VersionService.cs:218-252`

- **What this is:** `DELETE /api/v1/files/{nodeId}/versions/{versionId}` deletes a version; the only
  guard is "not the last remaining version".
- **Problem:** With v1, v2, v3 (v3 current), deleting v3 passes the guard. Downloads pick the highest
  remaining version (`DownloadService.cs:83-89`), so the user silently gets v2 while
  `FileNode.CurrentVersion` still says 3. v3's unique chunks lose their last reference and are
  garbage-collected within the hour, so v3 is unrecoverable. `DeleteAllVersionsAsync` and the
  retention enforcer both deliberately keep the newest version; this method is the odd one out. The
  tests cover only "delete an older version" and "delete the only version".
- **Fix:** Reject when `versionId` is the highest `VersionNumber` for that node.
- **If we skip it:** A normal-looking API call destroys the newest content, and nobody notices until
  an old version appears.

### 5. Disabling or deleting an account does not stop its live access tokens

`src/Core/DotNetCloud.Core.Auth/Extensions/AuthServiceExtensions.cs:219`,
`src/Core/DotNetCloud.Core.Auth/Configuration/AuthOptions.cs:20`

- **What this is:** Admin "disable user" / "delete user" revokes refresh tokens and the security
  stamp.
- **Problem:** Token validation is registered without `EnableTokenEntryValidation()`, so OpenIddict
  does not check the token entry on each request; access tokens are trusted until they expire, 60
  minutes by default. `ApplicationUser.IsActive` is only checked at login. A stolen bearer token keeps
  calling `/api/v1/files/*` and everything else for up to an hour after the account is disabled.
- **Fix:** Add `options.EnableTokenEntryValidation();` to the `.AddValidation(...)` block (the token
  store is in the same process), or cut the access-token lifetime to about 5 minutes.
- **If we skip it:** "Disable this compromised account now" does not actually cut the attacker off.

### 6. Some anonymous endpoints have no request limit at all

`src/Core/DotNetCloud.Core.Server/Configuration/RateLimitingConfiguration.cs:322-326`,
`src/Modules/Files/DotNetCloud.Modules.Files.Host/Controllers/PublicShareController.cs:11-14`

- **What this is:** The global limiter only applies to paths starting with `/api/` or
  `/auth/session/`.
- **Problem:** `/connect/token`, `/connect/authorize`, `/connect/device`, `/connect/introspect` and
  `/connect/revoke` are unthrottled. `POST /connect/device` is unauthenticated and writes a row per
  call — a free database-growth denial of service. Separately, the anonymous public-share endpoints
  (`[AllowAnonymous]`, no `[EnableRateLimiting]`, unlike every other Files controller) let anyone
  guess a link password as fast as the network allows.
- **Fix:** Add `"/connect/"` to `RateLimitedPrefixes`, and put `[EnableRateLimiting("module-download")]`
  (or a dedicated policy) on `PublicShareController`.
- **If we skip it:** An unauthenticated attacker can grow the database or attack a share password
  without any throttling.

### 7. Files per-user rate limits are really one bucket for the whole server

`src/Modules/Files/DotNetCloud.Modules.Files.Host/Program.cs:246`,
`src/Core/DotNetCloud.Core.Grpc/ModuleUserAssertionMiddleware.cs:95-105`

- **What this is:** Each Files policy builds its partition key as
  `context.User?.FindFirst("sub") ?? "anonymous"`.
- **Problem:** The module's authenticated principal carries `ClaimTypes.NameIdentifier`, never
  `"sub"`. So every proxied request partitions as `"anonymous"`. `module-upload-chunks` (2,400
  chunks/60 s) and `module-upload-initiate` (100/min) apply once to the whole instance, not once per
  user. One user uploading a big file at full speed exhausts the bucket and every other user gets 429. The limiter also runs before `UseAuthentication()` (`:356` vs `:358`).
- **Fix:** Read `FindFirst(ClaimTypes.NameIdentifier) ?? FindFirst("sub")`, and move
  `UseRateLimiter()` after `UseAuthorization()`.
- **If we skip it:** A single large upload locks all other users out of uploads.

### 8. Turning MFA off can be brute-forced without lockout

`src/Core/DotNetCloud.Core.Auth/Services/MfaService.cs:212-231`,
`src/Core/DotNetCloud.Core.Server/Controllers/MfaController.cs:144-190`

- **What this is:** "Disable MFA" and re-authentication accept either the account password or a
  6-digit code.
- **Problem:** `VerifyReauthenticationAsync` calls `_userManager.CheckPasswordAsync` and the TOTP
  check directly. It never calls `IsLockedOutAsync` / `AccessFailedAsync`, so the 5-failures /
  15-minutes lockout that protects login does not apply here. The endpoint is authenticated, and
  authenticated requests are allowed 10,000 per minute. An attacker holding a stolen session cookie
  can guess the password at roughly 600,000 attempts per hour, or brute-force a 6-digit code, with
  no lockout.
- **Fix:** Run the same lockout sequence as `AuthService.LoginAsync` inside
  `VerifyReauthenticationAsync`.
- **If we skip it:** Whoever steals a session can remove the second factor, which defeats its purpose.

### 9. The Files API serves full exception pages in production

`src/Modules/Files/DotNetCloud.Modules.Files.Host/Program.cs:336`

- **What this is:** `app.UseDeveloperExceptionPage();` is called unconditionally (its own comment
  says "remove in production").
- **Problem:** Any exception raised outside the controller's own `ExecuteAsync` wrapper — model
  binding, filters, the device-identity filter — returns a full stack trace with server file paths to
  the caller, through the core's proxy.
- **Fix:** Guard it with `app.Environment.IsDevelopment()`.
- **If we skip it:** Every unexpected error leaks internals to authenticated clients.

### 10. A user-supplied relative path escapes an admin shared folder during media scans

`src/Modules/Files/DotNetCloud.Modules.Files.Host/Services/FilesGrpcService.cs:1952-1961`, `:2013-2025`

- **What this is:** Media library "shared mount" sources carry a `RelativePath`, which is combined
  with the admin shared folder's root:
  `Path.Combine(basePath, NormalizeRelativePath(source.RelativePath))`.
- **Problem:** `NormalizeRelativePath` (`VirtualMountedNodeRegistry.cs:96-113`) only swaps backslashes
  and trims slashes. `RelativePath` comes from a per-user setting
  (`MediaLibrarySource.RelativePath`, saved through user settings) and
  `MediaLibrarySourceSettings.IsValid` only checks that a shared-folder id is present.
  `"../../../../etc"` therefore walks outside the shared root, and there is no check that the user was
  granted that folder. The walk then lists names and sizes of any file the module process can read.
  The same method recurses with no depth limit and follows directory symlinks, so a symlink loop
  recurses until the module process dies.
- **Fix:** Reuse the `GetFullPath` + containment helper the download/copy paths already use, cap
  recursion depth, and skip `FileAttributes.ReparsePoint`.
- **If we skip it:** Any authenticated user can enumerate the server's file names and sizes, and can
  crash the Files module with one symlink.

---

## Should fix

### 11. The SQL Server module schema cannot be created

`src/Modules/Files/DotNetCloud.Modules.Files.Data/Configuration/FileNodeConfiguration.cs:79,87`,
`src/Modules/Files/DotNetCloud.Modules.Files.Data.SqlServer/Migrations/20260517233327_InitialCreate.cs:547,555`

- **What this is:** Unique filtered indexes are declared with a PostgreSQL filter string:
  `"IsDeleted" = false AND "ParentId" IS NOT NULL`.
- **Problem:** `HasFilter(string)` is emitted verbatim. SQL Server has no `false` literal, so
  `CREATE UNIQUE INDEX … WHERE "IsDeleted" = false` fails with "Invalid column name 'false'". The
  core already solved exactly this by choosing the filter per provider
  (`src/Core/DotNetCloud.Core.Data/Context/CoreDbContext.cs:397-406` uses `[IsDemoUser] = 1` for SQL
  Server). The Files model and its SQL Server migrations do not, so installing the Files module on SQL
  Server stops at the first migration. The SQL Server integration tests exercise only the _core_
  context with `EnsureCreated`, so this is not caught.
- **Fix:** Build the filter per provider (`[IsDeleted] = 0 AND [ParentId] IS NOT NULL` for SQL
  Server) and regenerate the SQL Server migration.
- **If we skip it:** SQL Server — the provider named in the shipped `appsettings.json` — cannot host
  the Files module. I did not run a SQL Server instance to confirm; the generated SQL is invalid by
  inspection.

### 12. Thumbnails are written to the system temp directory and decoded without a size limit

`src/Modules/Files/DotNetCloud.Modules.Files/Services/ThumbnailService.cs:54`, `:160`

- **What this is:** The thumbnail cache root is read from `Files:Storage:RootPath`, falling back to
  `Path.GetTempPath()`.
- **Problem:** The Files host configures storage as `Files:StoragePath`
  (`Files.Host/Program.cs:187-193`); nothing sets the key the service reads. So every deployment
  caches thumbnails in `/tmp`, which is wiped on reboot and often lives in RAM. The unit tests pass
  only because they set the key themselves. Second problem: `Image.LoadAsync` decodes user content
  with no pixel or memory budget, so a small "PNG bomb" can allocate gigabytes inside the API process
  and get it killed.
- **Fix:** Read `Files:StoragePath` (or inject the resolved storage root); call `Image.IdentifyAsync`
  first and reject above a pixel budget.
- **If we skip it:** Thumbnails vanish on reboot, fill RAM on tmpfs systems, and one crafted image can
  take the module down.

### 13. Removing trash over gRPC leaks chunks and quota forever

`src/Modules/Files/DotNetCloud.Modules.Files.Host/Services/FilesGrpcService.cs:642`, `:669`

- **What this is:** The gRPC `PurgeNode` and `EmptyTrash` handlers delete `FileNode` rows directly.
- **Problem:** Cascades remove `FileVersion` / `FileVersionChunk` rows, but `FileChunk.ReferenceCount`
  is never decremented, quota is not released, and whole-file blobs are not deleted. Both garbage
  collectors require `ReferenceCount <= 0` _and_ no version links
  (`UploadSessionCleanupService.cs:112-115`, `TrashCleanupService.cs:200-206`), so those chunks are
  never collected. The REST path (`TrashService.PermanentDeleteAsync`) does all three correctly;
  these two handlers bypass it.
- **Fix:** Delegate to `TrashService`, as `DeleteNode` (`:522`) already delegates to `IFileService`.
- **If we skip it:** Disk and quota leak silently for every module-initiated purge (email attachment
  cleanup, media import, admin tools).

### 14. Uninstalling a module makes `/health/ready` return 503 until the server restarts

`src/Core/DotNetCloud.Core.Server/Services/AdminModuleService.cs:760-819`,
`src/Core/DotNetCloud.Core.Server/HealthChecks/ModulesAggregateHealthCheck.cs:169-182`

- **What this is:** Uninstall stops the process and deletes the install row.
- **Problem:** `IProcessSupervisor` has no remove operation; the supervisor keeps a handle with status
  `Stopped`, and the aggregate health check treats anything other than `Running`/`Degraded` as
  `Unhealthy`. Readiness carries the `module` tag, so the whole server reports unhealthy and
  Docker/systemd restart or flag a perfectly healthy server.
- **Fix:** Add `RemoveModule(moduleId)` and call it at the end of uninstall, or have the health check
  ignore modules that are no longer in `InstalledModules`.
- **If we skip it:** Uninstalling any optional module is a one-way trip to "unhealthy".

### 15. Every wrong TOTP code burns ten password hashes

`src/Core/DotNetCloud.Core.Server/Controllers/MfaController.cs:113-116`,
`src/Core/DotNetCloud.Core.Auth/Services/MfaService.cs:164-190`

- **What this is:** If the 6-digit code fails, the controller tries it as a backup code.
- **Problem:** `UseBackupCodeAsync` loads up to ten rows and runs `PasswordHasher.VerifyHashedPassword`
  (PBKDF2, about 210k iterations) on each. Any authenticated account can loop
  `POST /api/v1/core/auth/mfa/totp/verify` with `{"code":"000000"}` at 10,000 requests per minute,
  burning roughly two billion PBKDF2 iterations per minute on the shared core process.
- **Fix:** Only run the backup-code path when the submitted value has the backup-code shape (length
  10, generator alphabet).
- **If we skip it:** One logged-in user can make the whole server sluggish.

### 16. Emails and account identifiers are still written to logs

`src/Core/DotNetCloud.Core.Auth/Services/AuthService.cs:522`,
`src/Core/DotNetCloud.Core.Server/Controllers/AuthController.cs:303`, `:329`

- **What this is:** Password-reset flows log the address/username.
- **Problem:** `AuthService.cs:522` logs `user.Email` raw. `AuthController` logs
  `request.Identifier` and `request.Username`; `LogSanitizer.Sanitize` is applied but it only strips
  control characters, so the address itself is still persisted. The repo's own rule
  (`.github/instructions/csharp-security-static-analysis.instructions.md`) says sanitizing does not
  clear this class — remove the value.
- **Fix:** Drop the arguments; log a constant string and, at most, "account found / not found".
- **If we skip it:** Attacker-supplied input (any address typed into "forgot password") ends up in
  31-day log files and any log sink.

### 17. A plain download can scan a whole table and write a row

`src/Modules/Files/DotNetCloud.Modules.Files.Data/Services/DownloadService.cs:654-703`

- **What this is:** If a file has no version row, `DownloadCurrentAsync` calls
  `TryAutoRepairMissingVersionAsync`.
- **Problem:** The repair loads **every** `FileChunk` whose `Size` equals the file's size (`:654`) and
  SHA-256-hashes a manifest per row. A legacy 1 MB file scans every 1 MB chunk in the instance. It
  then inserts a `FileVersion` from a GET; two concurrent GETs both insert
  `VersionNumber = node.CurrentVersion`, and the unique index makes one of them return 500.
- **Fix:** Don't repair on read; if it must stay, bound it (`Take`, `ReferenceCount > 0`) and treat a
  unique violation as "already repaired".
- **If we skip it:** One old file turns every GET into a multi-second CPU spike, and parallel
  downloads of it intermittently fail.

### 18. The chunk list from the client is unbounded

`src/Modules/Files/DotNetCloud.Modules.Files.Data/Services/ChunkedUploadService.cs:103-160`, `:239`

- **What this is:** Upload initiation accepts an arbitrary number of `ChunkHashes`.
- **Problem:** `TotalSize = 0` with any number of hashes is accepted (only `count == 0 && TotalSize > 0`
  is rejected). The list is serialised into the `ChunkManifest` text column and deserialised on
  _every_ chunk PUT. A client sending one million hashes stores a ~65 MB row and makes each later
  request parse it.
- **Fix:** Reject `ChunkHashes.Count > MaxFileSizeBytes / MinChunkSize`, and reject a manifest with
  more than one hash when `TotalSize == 0`.
- **If we skip it:** One malformed request bloats the database and slows every chunk of that session.

### 19. Start, stop and restart are not serialised

`src/Core/DotNetCloud.Core.Server/Supervisor/ProcessSupervisor.cs:100`, `:172-230`, `:889-971`

- **What this is:** `_startStopLock` is taken by the batch paths only.
- **Problem:** `StartModuleAsync`, `StopModuleAsync`, `RestartModuleAsync`, the reconcile loop and the
  crash handler all run unlocked. If "restart chat" overlaps a crash, both paths pass the `IsRunning`
  check and both spawn. The loser of the socket bind crash-loops, and the second
  `_modules[moduleId] = handle` overwrites the first `Process` object without killing or disposing it
  — an untracked module host holding database connections that no later `stop` will touch.
- **Fix:** Take a per-module `SemaphoreSlim` inside `StartModuleCoreAsync` / `StopModuleCoreAsync`.
- **If we skip it:** Rare but real: orphaned module processes that survive shutdown and keep writing
  to the database.

---

## Nice to have

### 20. Duplicated helpers and dead code (about 350–450 lines)

- **What this is:** The same small jobs are written several times, and some contracts have no
  implementation or consumer.
- **Problem (with evidence):**
  - `SanitizeFileName` is re-implemented in
    `src/Modules/Tracks/DotNetCloud.Modules.Tracks.Host/Controllers/WorkItemsController.cs:919`,
    `src/Modules/Tracks/DotNetCloud.Modules.Tracks.Web/UI/WorkItemListView.razor.cs:398`,
    `src/Modules/Chat/DotNetCloud.Modules.Chat.Data/Services/ChatArchiveExporter.cs:342` and
    `src/Modules/Contacts/DotNetCloud.Modules.Contacts.Data/Services/ContactAvatarService.cs:403`,
    although `IFileValidationService.SanitizeFileName` already exists and is used by the
    Contacts/Email controllers.
  - SHA-256 of a file is written three times: canonical
    `DotNetCloud.Core.Packaging/DeterministicPackageWriter.ComputeSha256Async`, plus private copies in
    `Core.Server/Services/BackupService.cs:844` and `CLI/Infrastructure/BackupEngine.cs:274`.
  - `FormatSize` exists seven times in the Files module with identical bodies
    (`FileBrowser.razor.cs:2560`, `FilePreview.razor.cs:643`, `FileUploadComponent.razor.cs:402`,
    `SharedByMeView.razor.cs:130`, `TrashBin.razor.cs:283`, `VersionHistoryPanel.razor.cs:146`,
    `FilesGrpcService.cs:1848`).
  - `GetNormalizedRelativePath` is byte-identical in
    `AdminSharedFolderPathValidator.cs:126` and `AdminSharedFolderService.cs:683` (same assembly).
  - `IMediaSearchService` has no implementation and no consumer; `MediaSearchResultDto` is used only
    by its own DTO test (the plan marks it done).
  - `IImportPipeline` has one implementation and is registered (`Program.cs:507`) but never resolved;
    the three import providers are therefore dead at runtime.
  - `SignalROptions.MaxConnections` and `PresenceCleanupIntervalSeconds` are declared and configured
    but never read.
- **Fix:** Delete the dead contracts and registrations; move one sanitize/size/hash helper into the
  core and call it.
- **If we skip it:** Every copy has to be read, tested and fixed again, and the dead contracts make
  the architecture look bigger than it is.

---

Verdict: Not healthy. Fix 1–5 first — a restart loop, a database-blip restart storm, two ways to lose
file data, and accounts that stay usable after they are disabled.

Lean: about −350 to −450 lines possible, −0 dependencies.

Not checked: source read only; nothing was built, tested or run against a database. Not read: Blazor
UI (except the duplicated helpers above), Android/SyncTray view models and platform code beyond the
core sync engine and token store, WOPI/Collabora, the module store's signature/trust internals, email
IMAP/SMTP internals, the AI module, backup/restore internals, packaging/CLI beyond the cited helpers,
and deployment scripts. SQL Server behaviour is inferred from the generated migration SQL. Six smaller
findings were left out: `!x?.IsAuthenticated == true` precedence in
`OpenIddictEndpointsExtensions.cs:95,363`; the `/connect/revoke` handler that returns 200 and revokes
nothing; `ChatHub.MessageChannelMap` growing forever; `/health` running a database query on every
poll; empty `catch { }` blocks in several Blazor components; and `appsettings.json` committing private
host names (`mint22`, `monolith.kimball.home`) in `AllowedHosts`, the Ollama URL and a Gmail redirect
URI.

---

## Resolution (same day)

All 20 findings are fixed on `chore/ponytail-audit`. Nothing is committed or pushed.

| # | Fix | Regression test / evidence |
| --- | --- | --- |
| 1 | Restart attempts live in a `ConcurrentDictionary` in `ProcessSupervisor`, are seeded into each new handle, drive the backoff exponent and the cap, and reset after a healthy period or an explicit start/restart. | `ModuleProcessHandleTests.RecordRestartAttempt*`, `SeedRestartCount*`; existing supervisor loop tests |
| 2 | The health monitor skips killing a module while `DatabaseConnectivityState.IsAvailable` is false and resets the failure counter. | — (documented in code) |
| 3 | New `ActiveUploadChunks` helper excludes chunks named by in-progress, unexpired sessions in both collectors; the blob is re-checked before it is unlinked. | `CleanupAsync_ChunkNamedByActiveSession_IsNotDeleted` |
| 4 | `DeleteVersionAsync` rejects the highest `VersionNumber`. | `DeleteVersionAsync_NewestVersion_ThrowsInvalidOperationException` |
| 5 | `EnableTokenEntryValidation()` added to OpenIddict validation, so disabled/deleted accounts stop working immediately. | Auth suite green |
| 6 | `/connect/` added to the rate-limited prefixes; anonymous public-share proxy paths get a dedicated per-IP bucket (`RateLimiting:PublicSharePermitLimit`, default 30/60 s). | Server suite green |
| 7 | Files partitions on `ClaimTypes.NameIdentifier` (then `sub`); `UseRateLimiter` moved after `UseAuthentication`/`UseAuthorization`. | Server suite green |
| 8 | `VerifyReauthenticationAsync` now honours and feeds the Identity lockout (`IsLockedOutAsync` / `AccessFailedAsync` / `ResetAccessFailedCountAsync`). | Auth suite green |
| 9 | `UseDeveloperExceptionPage` only in Development. | Files suite green |
| 10 | `RelativePath` is resolved and contained under the shared root with a `GetFullPath` + `IndexOf` guard; the walk caps depth at 64, skips reparse points, and caps candidates at 200k. | `ScanMediaFolders_RelativePathEscapesSharedFolder_ReturnsNoCandidates` |
| 11 | `FilesDbContext` chooses the filtered-index predicate per provider; the SQL Server `InitialCreate` filter is now `[IsDeleted] = 0`. | `FilesDbContextProviderFilterTests` |
| 12 | Thumbnails read `Files:StoragePath` (legacy key still accepted); images above 100 MP are refused before decode. | Existing thumbnail tests green |
| 13 | gRPC `PurgeNode` / `EmptyTrash` delegate to `ITrashService`, which decrements chunk references, releases quota and reaps whole-file blobs. | `PurgeNode_WithTrashService_DelegatesInsteadOfDeletingTheRow` |
| 14 | The aggregate health check ignores handles in `Stopped`, so an uninstalled or deliberately stopped module no longer forces `/health/ready` to 503. | Server suite green |
| 15 | Backup-code redemption only runs when the submitted value has the recovery-code shape (10 chars, generator alphabet, separators normalised). | `MfaBackupCodeShapeTests` |
| 16 | Password-reset flows log no address or username. | Auth suite green |
| 17 | Auto-repair is bounded (`ReferenceCount > 0`, `Take(200)`) and treats a unique-index race as "already repaired" instead of a 500. | Files suite green |
| 18 | Upload initiation rejects a manifest larger than `MaxFileSizeBytes / MinChunkSize`, and a zero-byte upload with more than one chunk. | `InitiateUploadAsync_ManifestExceedsMaximumChunks_Throws` |
| 19 | `StartModuleCoreAsync` / `StopModuleCoreAsync` take a per-module `SemaphoreSlim`, so a CLI restart and the crash path can no longer spawn twice. | Server suite green |
| 20 | One `FileNameSanitizer`, one `FileSizeFormatter`, one SHA-256 helper (`DeterministicPackageWriter`), one `GetNormalizedRelativePath`; `IMediaSearchService`/`MediaSearchResultDto` deleted; import pipeline registration and `IImportPipeline` removed; unused SignalR settings removed. | `FileNameSanitizerTests`; all suites green |

Left-over items from the "Not checked" list that were also fixed: the `!x?.IsAuthenticated == true`
precedence in both handlers, the unbounded `ChatHub.MessageChannelMap` (bounded at 10k and pruned on
delete), and the private host names in the shipped `appsettings.json`.

Still not fixed (unchanged, deliberately): the `/connect/revoke` handler (OpenIddict's own handler
answers first), the `/health` database query on every poll, and the empty `catch { }` blocks in a few
Blazor components.

Known limits of this pass:

- `Tracks.Host` and `Tracks.Web` consume the published `DotNetCloud.Modules.Sdk` package, so they
  cannot see the new `FileNameSanitizer` until the SDK is republished. Their two copies now carry the
  same logic as the shared helper.
- Only the executable SQL Server migration was corrected. The `.Designer.cs` model snapshots still
  contain the old filter text, so the next `dotnet ef migrations add` may propose a no-op index
  change.
- No database was available here: the SQL Server/PostgreSQL integration projects and the Android head
  were not built or run.

Verification run: `dotnet build DotNetCloud.CI.slnf` succeeded with 0 warnings and 0 errors. Test
projects run and green: Files (1,038), Core.Server (1,891, 3 skipped), Core.Auth (207), Core (657),
Chat (1,506), Contacts (159), Tracks (308), CLI (264), Core.Data (202), Core.Packaging (56).
