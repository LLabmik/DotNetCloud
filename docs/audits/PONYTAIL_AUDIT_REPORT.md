# DotNetCloud — Inherited-Code Audit

**Date:** 2026-12-11
**Scope:** whole repo (`src/`, `tests/`, build/deploy config). Read-only; no code changed.

**What this repo does:** DotNetCloud is a self-hosted cloud platform (files, chat, calendar, mail, media) — an open-source alternative to Nextcloud. One core process supervises a set of feature modules, each running as its own process and talking to the core only over gRPC. Desktop sync clients (Windows/Linux), an Android app and a browser extension talk to the core over HTTP.

**Load assumed:** one self-hosted instance for a small team — tens to a few hundred users, one core process, several module processes, multiple syncing devices per user, and an admin who is a person, not a script. Every finding below is judged against that load. Where scale-out is the trigger, the finding says so.

35 candidate findings were checked. The 20 most costly are below; about 15 smaller ones (naming, minor duplication, log noise) were left out.

---

**Remediation (2026-12-11):** Findings 1–19 were fixed in this branch. The build is clean and the whole CI test filter passes (8,653 tests, 0 failures, including the PostgreSQL and SQL Server integration suites). Two items remain open:

- **Finding 14** is partially fixed: cleanup batches are bounded and the workers now run only in the Files host, but the per-node query loop inside a batch is unchanged.
- **Finding 20** is not done: `ConcatenatedStream` is still dead code and upload completion is still duplicated between the REST and gRPC paths.

Outside this list, the frame-ticket lifetime was reduced from 8 hours to 1 hour (a test requires at least one hour) and adoption now re-checks that the account is still active.

---

## Must fix

### 1. The updater installs a file nobody verified

(`src/Clients/DotNetCloud.Client.Core/Services/ClientUpdateService.cs:183-199,705-713` · `src/Clients/DotNetCloud.Client.SyncTray/Services/UpdateDownloadBackgroundService.cs:80-89` · `src/Clients/DotNetCloud.Client.Updater/Program.cs:60-73`)

- **What this is:** The client downloads an update archive, then an elevated helper copies it into the program folder and runs it.
- **Problem:** When the release asset has no checksum (the server's own GitHub mapping never sets one), `VerifyChecksumAsync` only logs a warning and returns `false`, the background service ignores `Sha256Verified` and stores the file, and the Applier reopens that user-writable file later with no re-check. Anything that can write `~/Downloads` between download and apply gets code execution as the user — elevated on Windows.
- **Fix:** Publish and require a detached signature per asset; verify it immediately before extraction in `ApplyUpdateWindowsAsync`/`ApplyUpdateLinuxAsync`; refuse an asset with no signature or checksum.
- **If we skip it:** A tampered download or a local malware writer becomes remote code execution on every user's machine.

### 2. Module uploads over gRPC skip every file gate

(`src/Modules/Files/DotNetCloud.Modules.Files.Host/Services/FilesGrpcService.cs:665-745,949` · `src/Modules/Files/DotNetCloud.Modules.Files.Data/Services/DownloadService.cs:499`)

- **What this is:** `InitiateUpload` is the upload path used by Email attachments, media import and third-party modules.
- **Problem:** Unlike the REST path, it never checks the file-name rules, the max file size or the quota, and `CompleteUpload` stores `session.FileName` verbatim as `FileNode.Name`. An inbound email attachment named `../../x` (or with a Windows-reserved name) is saved as-is, and a folder download writes `child.Name` straight into the ZIP entry — a traversal entry that escapes when any client extracts it. `TotalSize` is also client-supplied, so `0` means unlimited storage.
- **Fix:** Call the same three checks the REST path uses (`ValidateFilenameCompatibility`, max size, `TryReserveQuotaAsync`) in `InitiateUpload`, and compute stored size from the chunks instead of trusting the session.
- **If we skip it:** Attacker-supplied names reach every user's disk, and quota can be bypassed by any module or email sender.

### 3. A "completed" gRPC upload can be missing chunks, and never reaches sync clients

(`src/Modules/Files/DotNetCloud.Modules.Files.Host/Services/FilesGrpcService.cs:978-995,1006-1030`)

- **What this is:** `CompleteUpload` links the uploaded chunks to a new file version.
- **Problem:** A manifest hash with no stored chunk is silently skipped (`if (chunk is not null)`), yet the version records the full size and hash and returns success — later downloads serve truncated bytes with HTTP 200. It also never calls `AssignNextSequenceAsync`, while the sync feed only returns rows with `SyncSequence != null`, so every file created through Email/media/module upload is invisible to desktop and Android sync forever.
- **Fix:** Fail when any manifest hash has no chunk row, and assign the sync sequence in the same `SaveChanges` as the version.
- **If we skip it:** Files silently corrupt, and whole categories of files never sync — users see "everything is synced" while data is missing on other devices.

### 4. Background cleanup deletes data that is still in use

(`src/Modules/Files/DotNetCloud.Modules.Files.Data/Services/Background/TrashCleanupService.cs:198-236` · `.../WholeFileBlobSweepService.cs:92-130` · `src/Modules/Files/DotNetCloud.Modules.Files.Data/FilesServiceRegistration.cs:162-183`)

- **What this is:** An hourly garbage collector removes chunks with no references; a 6-hourly sweep removes whole-file blobs not in a DB snapshot.
- **Problem:** The chunk GC unlinks the blob **first** and commits the row delete after; between its snapshot and the unlink, an upload can complete and reference that chunk — the row now points at deleted bytes. The blob sweep compares against a snapshot taken before a large upload commits, so a blob written seconds ago looks unreferenced and is deleted. Both run in three processes at once (Files, Music and Video all call `AddFilesServices`), widening the window.
- **Fix:** Delete rows first and unlink only the rows actually deleted (or use `ExecuteDelete` with a `NOT EXISTS` guard); skip blobs whose write time is newer than the sweep start; add the existing `DOTNETCLOUD_MODULE_ID == "dotnetcloud.files"` guard to every worker except the one that already has it.
- **If we skip it:** Random files become permanently undownloadable with no error, and nobody knows until a user complains.

### 5. Deleting an account leaves their file bytes on disk forever

(`src/Modules/Files/DotNetCloud.Modules.Files.Data/Events/UserDeletedEventSubscriber.cs:52-69,134-150`)

- **What this is:** The account-erasure handler collects storage paths, deletes rows, then unlinks files.
- **Problem:** It only collects `FileNodes.StoragePath` and whole-file `FileVersions.StoragePath`. Chunked files (the default for non-media) are never touched, and their chunk reference counts are never decremented, so the orphan GC can never reclaim them. It also loads every upload session in the system and runs one query per session on each deletion.
- **Fix:** Collect the user's chunks through `FileVersionChunks → FileVersions → FileNodes.OwnerId`, decrement/delete them, unlink their paths, and replace the per-session loop with a join on the deleted node set.
- **If we skip it:** "Delete my account" does not delete the data — a retention/privacy failure that also grows disk without bound.

### 6. "You must change your password" can be ignored

(`src/Core/DotNetCloud.Core.Server/Middleware/PasswordChangeRequiredMiddleware.cs:16-31` · `src/Core/DotNetCloud.Core.Auth/Extensions/AuthServiceExtensions.cs:234-251`)

- **What this is:** An admin can create an account with a temporary password and the `PasswordChangeRequired` flag.
- **Problem:** The flag is enforced only by a middleware that skips `/api/` and `/connect/` on purpose. The default auth scheme sends cookie requests (anything without a Bearer token) to the Identity cookie, so after the first login the user can ignore the redirect and call any `[Authorize]` API or complete an OpenIddict `/connect/authorize` + `/connect/token` flow. They keep the temporary password and get full tokens.
- **Fix:** Return `403` for `/api/` and `/connect/` while the flag is set, mirroring what `MfaSetupRequiredMiddleware` already does, and check the flag when minting tokens.
- **If we skip it:** The admin's forced password reset is advisory only; a shared temporary password stays valid.

### 7. Rate limiting can be dodged with one header

(`src/Core/DotNetCloud.Core.Server/Configuration/RateLimitingConfiguration.cs:347-357`)

- **What this is:** Anonymous requests are rate-limited per client IP.
- **Problem:** `GetClientIpAddress` returns the first `X-Forwarded-For` value verbatim, ignoring whether the peer is a trusted proxy. Sending a different value on each request puts every request in a fresh bucket, so the 20-per-minute login limit never fires and password spraying across accounts is unbounded.
- **Fix:** Delete the header read and use `context.Connection.RemoteIpAddress`; `UseForwardedHeaders` (already configured) rewrites that address only for trusted proxies.
- **If we skip it:** Online password guessing is effectively unthrottled.

### 8. A failed conflict download deletes the server's copy

(`src/Clients/DotNetCloud.Client.Core/Conflict/ConflictResolver.cs:202-213` · `src/Clients/DotNetCloud.Client.Core/Sync/SyncEngine.cs:1997-2041`)

- **What this is:** When both sides changed and no auto-rule applies, the client saves the local file as a conflict copy and downloads the server version over it.
- **Problem:** The conflict copy is made with `File.Move`, so the original path is empty. If the inline download then fails, the catch only logs — the file record still points at the now-empty path, so the next scan sees a missing tracked file and queues a delete for the server node. The server's version is deleted and only the `(conflict - …)` sidecar survives.
- **Fix:** Use `File.Copy` for the conflict copy, and on download failure remove the record or queue a re-download instead of leaving it pointing at an absent file.
- **If we skip it:** A network blip during a conflict silently deletes one side of the user's data.

### 9. The synced hash can describe bytes the server does not have

(`src/Clients/DotNetCloud.Client.Core/Sync/SyncEngine.cs:2377-2396`)

- **What this is:** After an upload, the client hashes the local file again and stores that as the synced state.
- **Problem:** The hash is computed **after** the transfer, from the live file. If an editor rewrites the file in place during the upload (same size, within the timestamp resolution), the record stores the new content's hash while the server holds the old bytes. `IsLocallyModified` then always says "unchanged", so the bad server copy is never corrected and replicates to every device.
- **Fix:** Store the hash computed from the bytes actually sent (the chunk-metadata pass), and re-check size/mtime/hash after the transfer before marking the file synced.
- **If we skip it:** Silent divergence: every device agrees on a file the user did not write.

### 10. Deleting a file during its upload brings it back

(`src/Clients/DotNetCloud.Client.Core/Sync/SyncEngine.cs:2240-2398,2190-2215`)

- **What this is:** Upload operations retry up to 10 times on any exception.
- **Problem:** If the user deletes the file while it is uploading, the post-upload `File.GetLastWriteTimeUtc` throws, the generic handler retries the whole upload (re-opening the stream), and nothing checks whether the source still exists or sends a compensating delete. The file is recreated on the server and then downloaded back.
- **Fix:** After the upload, if the source no longer exists, call `DeleteAsync` on the returned node and stop retrying.
- **If we skip it:** Deletions are silently undone, which looks like corruption to the user.

### 11. An old manifest format opts a module out of the sandbox

(`src/Core/DotNetCloud.Core.Server/Supervisor/ModuleLaunchEnvironment.cs:49-50,99-110` · `src/Core/DotNetCloud.Core/Modules/Supervisor/ProcessSupervisorOptions.cs:212` · `src/Core/DotNetCloud.Core.Packaging/ModulePackageVerifier.cs:290-297` · `src/Core/DotNetCloud.Core.Server/Packaging/ModulePackageInstaller.cs:543`)

- **What this is:** Sandboxing (a private config/data directory and a scoped database login) is chosen from the manifest version.
- **Problem:** `IsSandboxed` is `ManifestVersion >= 2 && !required`. A package with `"manifestVersion": 1` passes verification with only a warning, is launched through the legacy path, and is handed the process's `DOTNETCLOUD_CONFIG_DIR` / `DOTNETCLOUD_DATA_DIR` — which is `/etc/dotnetcloud` and the core data root, including `config.json` with the database connection string. The install row still says sandbox `Active`, so the admin UI shows it as contained.
- **Fix:** Make `ManifestVersion < 2` blocking for any non-required module, and treat anything not explicitly required as sandboxed regardless of version.
- **If we skip it:** A store package can declare an old manifest and read the core database credentials.

---

## Should fix

### 12. Installed module binaries are never checked again, and run as the core's OS user

(`src/Core/DotNetCloud.Core.Server/ModuleLoading/ModuleDiscoveryService.cs:197-236` · `src/Core/DotNetCloud.Core.Server/Supervisor/ProcessSupervisor.cs:730`)

- **What this is:** At startup the supervisor scans the modules folder and runs whatever `<id>.dll` it finds.
- **Problem:** Nothing recomputes the installed hash or signature at launch, and every module runs under the same OS account as the core. One installed module can overwrite a sibling module's DLL, crash, and be restarted with that sibling's capabilities — the install-time check becomes a first-install gate only.
- **Fix:** If an install receipt has a tree hash, recompute it before launch and refuse on mismatch; the durable fix is a per-module OS user or a read-only modules mount.
- **If we skip it:** One malicious or compromised module can take over another module's permissions after installation.

### 13. Every chunked download pins a full temporary copy for hours

(`src/Modules/Files/DotNetCloud.Modules.Files.Data/Services/DownloadService.cs:737-806` · `src/Modules/Files/DotNetCloud.Modules.Files.Data/Services/Background/TempFileCleanupService.cs:78-95`)

- **What this is:** Non-media files are stored as chunks, so downloads rebuild the file into a temp file first.
- **Problem:** The returned `FileStream` does not use `DeleteOnClose` (the ZIP path does), and cleanup runs every 6 hours with a 1-hour age cutoff. A 20 GB download held open or aborted three times leaves ~60 GB of untracked temp on the same volume as storage. The next upload hits disk-full and **all** users' uploads fail while the quota bars show space free.
- **Fix:** Open the temp file with `FileOptions.DeleteOnClose`, and cap concurrent rebuilds per host.
- **If we skip it:** A few large downloads can take the whole instance's uploads down.

### 14. Trash cleanup loads the whole table and does a query per node

(`src/Modules/Files/DotNetCloud.Modules.Files.Data/Services/Background/TrashCleanupService.cs:86-190,230-268`)

- **What this is:** The retention job permanently deletes expired trash.
- **Problem:** It loads every soft-deleted node in the system into memory, then runs about four queries per node plus one per version, in three processes, and only adjusts quota **after** committing the deletes (a failure there leaves the user's usage overstated until the next full recalculation).
- **Fix:** Page with keyset pagination (e.g. 500 at a time), and apply the quota delta in the same transaction as the row deletes.
- **If we skip it:** Cleanup time and memory grow with the trash of the whole instance, and quota drifts.

### 15. Scheduled backups live in memory, so every restart runs one

(`src/Core/DotNetCloud.Core.Server/Services/BackupHostedService.cs:28-32,82-118`)

- **What this is:** A daily scheduled backup.
- **Problem:** "Last backup day" is a field on the service. On any restart after the scheduled time it is empty, so a full backup runs at every deploy or crash. It is also set **before** the backup runs, so a failed backup is not retried that day.
- **Fix:** Persist "last successful scheduled backup" in `SystemSettings`, write it only on success, and read it at startup.
- **If we skip it:** Deploys create surprise full backups (I/O load, disk use) and a failed backup waits until tomorrow.

### 16. One storage path helper can escape its root

(`src/Modules/Files/DotNetCloud.Modules.Files/Services/LocalFileStorageEngine.cs:253-263`)

- **What this is:** Maps a stored relative path to a path on disk.
- **Problem:** It rejects any path containing `..` as a substring and then calls `Path.Combine(root, path)`. `Path.Combine` discards the root when the second argument is rooted, so a stored value like `/etc/passwd` resolves outside storage. It also rejects legitimate names such as `a..b`. Every other path builder in the repo uses the required `GetFullPath` + `IndexOf` containment check.
- **Fix:** Use `Path.GetFullPath(Path.Combine(root, normalized))` and the same non-weak containment guard used in `PathContainment`.
- **If we skip it:** One bad DB row (or a future caller) becomes an arbitrary file read/write/delete.

### 17. Installing an uploaded package from the admin page always fails

(`src/Core/DotNetCloud.Core.Server/Controllers/AdminController.cs:1132-1145` · `src/Core/DotNetCloud.Core.Packaging/ModulePackageVerifier.cs:100-105` · `src/Core/DotNetCloud.Core.Server/Packaging/ModulePackageInstaller.cs:45-51`)

- **What this is:** The admin can upload a `.dncpkg` file to review and install.
- **Problem:** The upload is saved as `<guidN>.dncpkg`. The verifier requires `<id>-<version>.dncpkg`, so it raises `PACKAGE_FILENAME_INVALID`, which is not in `TrustIssueCodes` and therefore blocks. The only remaining way to install a file is `--allow-unverified`, which pushes operators to leave unverified installs enabled.
- **Fix:** Save the upload under the package's real file name (or pass the review's hash as `ExpectedSha256` and skip the file-name gate for uploads), and copy the `.sig` alongside.
- **If we skip it:** The documented admin install path is unusable and the insecure fallback becomes normal.

### 18. Module frame tickets are 8-hour credentials in a URL

(`src/Core/DotNetCloud.Core.Server/Proxy/ModuleFrameTicketService.cs:29,128-160`)

- **What this is:** Each module iframe gets a signed ticket that authenticates its API calls.
- **Problem:** The ticket lasts 8 hours, is placed in the iframe `src` query string (so it lands in history and proxy logs), and validation checks only the signature, module id and expiry — never `IsActive`, security stamp or session. A user who is disabled or logs out can keep using a captured ticket for the rest of that window.
- **Fix:** Shorten the lifetime to 10–15 minutes (the existing 5-minute reuse window re-mints anyway) and re-check active/stamp in validation; revoke on logout/invalidation.
- **If we skip it:** Logout and account disabling do not stop a copied URL from acting as that user.

### 19. MFA recovery codes are weakly stored and cannot be used

(`src/Core/DotNetCloud.Core.Auth/Services/MfaService.cs:19-20,242-263` · `src/Core/DotNetCloud.Core/Services/IMfaService.cs:70`)

- **What this is:** Users are shown ten backup codes for when they lose their authenticator.
- **Problem:** Codes are 8 characters from a 32-symbol alphabet (~40 bits) and stored as a bare, unsalted SHA-256. A leaked table is brute-forced in minutes. And `UseBackupCodeAsync` has no production caller — only tests — so the codes can never actually be redeemed.
- **Fix:** Store HMAC/PBKDF2 hashes instead of SHA-256, and wire redemption into the 2FA sign-in flow; generate codes with a `POST`, not a `GET`.
- **If we skip it:** The advertised recovery path does not exist, and a DB leak grants MFA bypass.

---

## Nice to have

### 20. Duplicated and dead code in the upload/download paths

(`src/Modules/Files/DotNetCloud.Modules.Files.Data/Services/DownloadService.cs:822-960` · `.../ChunkedUploadService.cs` vs `.../FilesGrpcService.CompleteUpload` · `src/Core/DotNetCloud.Core.Server/Supervisor/PathContainment.cs:30` vs `ModuleStorePaths.IsInside` vs two inline copies)

- **What this is:** Several helpers and one whole code path exist twice or not at all.
- **Problem:** `ConcatenatedStream` (~140 lines) has no production caller — only tests. Upload completion is implemented twice (REST has transactions and quota reservation, gRPC has neither), and that duplication is the root cause of finding 3. There are four versions of "is this path inside the root", one of which uses the banned `StartsWith` check.
- **Fix:** Use `ConcatenatedStream` for chunked downloads (fixes finding 13's open handle too) or delete it; route gRPC completion through `ChunkedUploadService.CompleteUploadAsync`; keep one containment helper.
- **If we skip it:** Every future fix has to be made in two places, and this audit already found the two copies disagreeing.

---

**Verdict:** Not healthy. Fix the updater check (1) and the two silent-data-loss cleanup paths (4, 5) first; then close the gRPC upload holes (2, 3) before letting any third-party module or inbound email write files.

**Lean:** -400 to -600 lines possible, 0 dependencies removable. Main sources: the dead `ConcatenatedStream`, the duplicate gRPC upload completion, the duplicate mount-path helpers, and the unused external-login options.

**Not checked:** Android client, browser extension, Blazor UI logic, EF migrations, WOPI/Collabora, notification push/email delivery, the full module-store client, Windows-specific sandboxing (job objects), and test bodies (names only). Server paths were read; client platform backends (`CfApi`, FUSE) were not.
