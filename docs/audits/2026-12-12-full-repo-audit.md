# DotNetCloud — full repository audit

**Date:** 2026-12-12
**Scope:** whole repository (`src/`, `tests/`, build and deploy config)
**Type:** one-shot read-only audit. No code was changed.

---

**What this repo does:** DotNetCloud is a self-hosted cloud server (files, chat, photos, email, calendar, notes, video and more) written in .NET 10. The core process owns the database, login and web API, and runs each feature as a separate child process ("module") that talks to the core over gRPC. Desktop, Android and browser clients sync files and use the REST API.

**Load assumed:** one self-hosted server with many users and many files, not one person running a script. Several clients sync at once, files reach gigabytes, and module hosts serve requests in parallel. I judged scale against that.

---

## Must fix

### 1. A file created by a sharee is invisible to the folder owner
**`src/Modules/Files/DotNetCloud.Modules.Files.Data/Services/PermissionService.cs:37-90`**, `FileService.cs:82-120`, `ChunkedUploadService.cs:474`

- **What this is:** Permission is decided from the node's `OwnerId` and from share rows on the node and its `MaterializedPath` (a text path of parent ids). Ownership of a parent folder is never considered.
- **Problem:** Alice shares folder `F` with Bob as ReadWrite. Bob uploads `report.docx` into `F`; the new row gets `OwnerId = Bob` (`ChunkedUploadService.cs:474`). Alice owns `F` but not the file, and no share row points to Alice, so `GetNodeAsync` returns null and the file is a 404 for her (`FileService.cs:169-172`). Download is 403, delete needs Full and is 403. If Bob's account is erased, his file is deleted out of Alice's folder.
- **Fix:** treat "caller owns any id in `idsToCheck`" as Full (one extra `OwnerId IN (...)` predicate), or give a new child the parent folder's owner instead of the caller.
- **If we skip it:** every shared folder breaks for its owner as soon as someone else adds a file, and erasure can delete data the owner never owned.

### 2. A one-download public link can be downloaded forever
**`src/Modules/Files/DotNetCloud.Modules.Files.Host/Controllers/PublicShareController.cs:85-104`**

- **What this is:** The download counter only increments when the request starts at byte 0 (`StartsNewTransfer`: no `Range` header, or `bytes=0-`). Any other `Range` is treated as "already counted".
- **Problem:** A link with `MaxDownloads = 1`. Send `GET .../download` with `Range: bytes=1-`. The limit check sees `DownloadCount = 0 < 1`, the counter is not incremented, and the whole file is served from byte 1. Repeat forever; the one-download link is unlimited. `PublicShareControllerTests` asserts this bypass as correct behaviour.
- **Fix:** count one transfer per server-set transfer id (short-lived cookie) or require continuations to present the `If-Range`/`ETag` of a transfer that was already counted.
- **If we skip it:** download limits, a paid/private sharing control, do not exist.

### 3. WOPI proof-key checking is skipped when the headers are missing
**`src/Modules/Files/DotNetCloud.Modules.Files.Host/Controllers/WopiController.cs:246-263`**

- **What this is:** WOPI is the protocol Collabora/Office uses to read and save a file. With `EnableProofKeyValidation = true` (the default), `ValidateProofAsync` returns `true` when both `X-WOPI-Proof` and `X-WOPI-TimeStamp` are absent, "to allow non-Collabora clients".
- **Problem:** The WOPI `access_token` is sent in the query string, so it leaks into browser history, `Referer` and proxy logs. Anyone who gets that URL can call `GET`/`PUT /api/v1/wopi/files/{id}/contents?access_token=...` with no proof headers and read or silently overwrite the file, while the admin page still says proof validation is on.
- **Fix:** when validation is enabled, return `false` if the proof headers are missing. Put the non-Collabora escape hatch behind a separate option that defaults to off.
- **If we skip it:** a security setting that looks on is really off, and one leaked editor URL means read/write access to that file.

### 4. Collabora saves ignore quota and load the whole document into memory
**`src/Modules/Files/DotNetCloud.Modules.Files.Data/Services/WopiService.cs:145-250`**

- **What this is:** `PutFileAsync` reads the whole save with `ContentHasher.ChunkAndHashAsync`, keeps every chunk as a `byte[]` in a list, then writes a new version. No `IQuotaService` is used and `UsedBytes` never changes.
- **Problem:** A user at 100% of quota keeps growing a document through Collabora; the quota still reports free space. A 1.5 GiB `.ods` save allocates more than 1.5 GiB of byte arrays in the module host. A few concurrent saves can run the process out of memory, taking down every other user's uploads.
- **Fix:** inject `IQuotaService` and adjust `UsedBytes` by the size delta, mirroring `CompleteUploadAsync`; stream chunks to storage instead of materialising the whole document.
- **If we skip it:** quota is unenforced for all document editing, and large documents can crash the Files host.

### 5. Removing the Administrator role does not stop the user being an admin
**`src/Core/DotNetCloud.Core.Auth/Security/DotNetCloudClaimsTransformation.cs:24,49-63`**, `src/Core/DotNetCloud.Core.Server/Controllers/UserManagementController.cs:282-321`

- **What this is:** Per-user claims, including `role` and `dnc:perm=admin`, are cached in `IMemoryCache` for 5 minutes under `claims:{userId}`. The only eviction in the repo is in `AuthSessionController.cs:209`, on a password change.
- **Problem:** An admin demotes a compromised account. `RemoveFromRolesAsync`/`SetUserRolesAsync` do not evict the cache, so the user's next requests still carry the Administrator role and `dnc:perm=admin` for up to 5 minutes; every `/api/v1/core/admin/*` call still succeeds. The identity cookie can also keep role claims until it is re-issued.
- **Fix:** after a role change, remove `claims:{userId}` from the cache and call the existing `IAccountCredentialInvalidator` (it rolls the security stamp and revokes tokens).
- **If we skip it:** a containment action looks successful while the account keeps admin rights, which is the moment it matters most.

### 6. First start on an empty database creates the schema twice and can never recover
**`src/Core/DotNetCloud.Core.Data/Initialization/DbInitializer.cs:140-172`**

- **What this is:** If `CanConnectAsync` is false, the code calls `Database.EnsureCreatedAsync()`, which builds the whole schema from the model and does **not** write `__EFMigrationsHistory`. It then sees every migration as pending and calls `MigrateAsync()`.
- **Problem:** On the first start against a missing database, the tables already exist but history is empty. `MigrateAsync` replays `InitialCreate` and fails with "relation already exists" (SQL Server: "already an object named ..."). The retry loop can never succeed, so `/health/ready` stays red and the only recovery is dropping the database.
- **Fix:** delete the `EnsureCreatedAsync` branch and call `MigrateAsync` directly (Npgsql can create the database), or baseline the history right after `EnsureCreatedAsync`.
- **If we skip it:** a fresh install on a new database never becomes healthy.

### 7. A failed module migration is recorded as applied
**`src/Core/DotNetCloud.Core.Data/Modules/ModuleSchemaInitializer.cs:59-75,137-148`**

- **What this is:** `MigrateAsync` is wrapped in `catch (Exception ex) when (ex is InvalidOperationException or DbException)`. On any failure it logs a warning and calls `BaselineAsync`, which writes **every pending migration** into `__EFMigrationsHistory`.
- **Problem:** Three pending migrations, migration 2 fails because an existing row is null. Migration 1 stays applied, migrations 2 and 3 are stamped as applied. The module starts against a schema missing a column; every query on it fails, and no restart or redeploy repairs it because history says it is applied. The `IsBenignCreateConflict` matcher also accepts messages containing "duplicate" or "cycles or multiple cascade", so a real SQL Server cascade-path failure is filed as "already satisfied".
- **Fix:** baseline only when the error means "object already exists", and rethrow every other failure so the module goes unhealthy.
- **If we skip it:** a single bad migration permanently and silently leaves the module's schema behind.

### 8. The response envelope buffers photo and email downloads in memory
**`src/Core/DotNetCloud.Core.Server/Middleware/ResponseEnvelopeMiddleware.cs:105-140`**, `Program.cs:1003-1017`

- **What this is:** For `/api/` paths not excluded, the middleware swaps `Response.Body` for a `MemoryStream`, waits for the whole response, then calls `ToArray()` (a second full copy) **before** it checks the content type.
- **Problem:** The exclude list covers files, videos, music and AI, but not `/api/v1/photos/` or `/api/v1/email/`. A 400 MB photo or mail attachment passes through the core and allocates about 800 MB (buffer plus copy) per request. Several concurrent downloads cause an out-of-memory crash and destroy streaming.
- **Fix:** add `"/api/v1/photos/"` and `"/api/v1/email/"` to `options.ExcludePaths` in `Program.cs`.
- **If we skip it:** a few large photo or attachment downloads can kill the core process.

### 9. On Linux, killing the core leaves every module running, then starts a second copy
**`src/Core/DotNetCloud.Core.Server/Supervisor/ModuleRuntimeArtifacts.cs:61-84`**, `ProcessSupervisor.cs:458`

- **What this is:** Module hosts have no parent-death watch: a search for `PR_SET_PDEATHSIG` in the repo finds none. `Prepare` deletes `modules/<id>/run/module.sock` before starting a host. On Windows a job object kills children with the parent; on Linux the cgroup is only cleaned in the graceful stop path.
- **Problem:** The core is SIGKILLed or OOM-killed. All module hosts survive with their DB connections and timers. The new core deletes the socket the orphan still listens on and starts a second host for the same module and schema. Two Files hosts run duplicate share-expiry sweeps; two AI hosts run duplicate queues; both write the same tables. The orphan is not tracked in the supervisor and cannot be killed from admin.
- **Fix:** make each host exit when its stdin pipe reaches EOF, or use `prctl(PR_SET_PDEATHSIG, SIGTERM)` at host start.
- **If we skip it:** after one core crash the server can run two writers per module, which is how data gets corrupted.

### 10. "Uninstall and destroy data" leaves the module's files on disk
**`src/Core/DotNetCloud.Core.Server/Services/AdminModuleService.cs:760-825`**, `Sandbox/ModuleDataStoreProvisioningService.cs:296-321`

- **What this is:** `DestroyData` drops the module's database schema and deletes its `ModuleDataStores` row. `RemoveFiles` deletes only the live binaries under the modules directory. Neither deletes `<dataRoot>/modules/<id>` (the sandbox config, data and run directories).
- **Problem:** An admin uninstalls a module with "destroy all data". Its uploaded blobs and module state remain in `<dataRoot>/modules/<id>`. A later module with the same id gets the same path from `ModuleLaunchEnvironment.Resolve` and boots on the previous module's data and `module.json`. Disk is never reclaimed.
- **Fix:** when `DestroyData` is set, delete the sandbox layout directory too (all containment helpers already exist).
- **If we skip it:** a privacy action labelled "destroy data" does not destroy it, and reinstall can bleed old module data into a new module.

---

## Should fix

### 11. One module's restart freezes health checks for every other module
**`src/Core/DotNetCloud.Core.Server/Supervisor/ProcessSupervisor.cs:881-890,1092-1165,1339-1405`**

- **What this is:** The health loop does `foreach (...) await CheckModuleHealthAsync(...)`. On a crash that method awaits `HandleCrashedModuleAsync`, which waits the restart backoff (`Task.Delay`, up to 5 minutes) and then runs the full start, handshake and healthy wait.
- **Problem:** Files crashes and enters a 5-minute backoff. For those 5 minutes the loop never probes Chat, Photos or Email. A second module that really died stays undetected (the 45-second unhealthy threshold becomes many minutes), and the admin health page shows stale state.
- **Fix:** do not await the restart inside the probe loop; hand it to the existing per-module gate/task and return immediately.
- **If we skip it:** one flapping module makes the whole module plane look frozen and delays real failures.

### 12. Upload completion runs one database query per chunk
**`src/Modules/Files/DotNetCloud.Modules.Files.Data/Services/ChunkedUploadService.cs:518-526`**

- **What this is:** Inside the completion transaction, a loop calls `FileChunks.FirstOrDefaultAsync(...)` for each hash in the manifest, even though the chunk sizes were already loaded just above.
- **Problem:** A 20 GiB file at the 4 MiB chunk size (`ContentHasher.DefaultChunkSize`) is 5,120 sequential round trips while the transaction and rows stay open. On a 200 ms database round trip that is about 17 minutes per completion, and concurrent completions pin the connection pool.
- **Fix:** load all chunks once with `Where(c => manifest.Contains(c.ChunkHash)).ToDictionaryAsync(...)` and look up in memory.
- **If we skip it:** large uploads take minutes to finish and starve the database pool.

### 13. Every chunked download rebuilds a full temp copy, behind three global slots
**`src/Modules/Files/DotNetCloud.Modules.Files.Data/Services/DownloadService.cs:23,900-995`**

- **What this is:** `ConcatenateChunksAsync` copies every chunk into a new temp file before the response starts, while holding one of three process-wide `SemaphoreSlim(3,3)` slots. A streaming `ConcatenatedStream` already exists but is only used in its own unit tests.
- **Problem:** Three users downloading a 20 GiB file hold 60 GiB of temp space and all three slots. The fourth downloader, of any size and any user, blocks with no timeout until a slot frees, and the temp file fills the data volume, which also breaks uploads. Time to first byte equals a full copy.
- **Fix:** return `ConcatenatedStream` for the non-ZIP path (it already supports seek, so range requests still work) and drop the slots for that path.
- **If we skip it:** a few large downloads stall every other user and can fill the disk.

### 14. Trashing a folder deletes its shares; restoring never brings them back
**`src/Modules/Files/DotNetCloud.Modules.Files.Data/Services/FileService.cs:620-646`**, `TrashService.cs:68-100`

- **What this is:** `DeleteAsync` hard-deletes every `FileShares` row for the node and its descendants ("trashed items should not remain shared"). Restore re-creates nodes, paths and sync entries but not shares.
- **Problem:** Alice shares a folder with 20 people, deletes it by mistake and restores it 30 seconds later. The folder is back but all 19 collaborators silently lost access and the public link token is dead. A sharee with Full permission can also trigger this on the owner's folder.
- **Fix:** keep the share rows in a soft-deleted state (or snapshot them on the trashed root) and re-insert them on restore when the target path is unchanged.
- **If we skip it:** an accidental delete silently wipes the sharing setup, with no warning.

### 15. A deleted organization or group name can never be reused
**`src/Core/DotNetCloud.Core.Data/Configuration/Organizations/OrganizationConfiguration.cs:39-42`**, `GroupConfiguration.cs:46-47`, `TeamConfiguration.cs:42-43`, `Core.Auth/Capabilities/GroupManagerService.cs:34-41`

- **What this is:** The unique indexes on `Name` (and `(OrganizationId, Name)`) have no filter, but every duplicate check runs through the soft-delete query filter (`!IsDeleted`).
- **Problem:** Create group "Team A", delete it (the row stays with `IsDeleted = true`), create "Team A" again. The duplicate check sees nothing, the insert violates the unique index, and the API returns HTTP 500 instead of "name already exists". Only a DBA can fix it.
- **Fix:** add a provider-appropriate `.HasFilter` to the three unique indexes, or make create reactivate the soft-deleted row.
- **If we skip it:** reusing a name after a delete returns a server error forever.

### 16. The admin user list runs one role query per user
**`src/Core/DotNetCloud.Core.Auth/Services/UserManagementService.cs:87-91`**

- **What this is:** After paging users (up to 100 per page), the code loops `GetRolesAsync(user)` for each one.
- **Problem:** `GET /api/v1/core/users?pageSize=100` issues one count, one page query and 100 role queries. The admin Users page degrades linearly with page size.
- **Fix:** one projected query over `UserRoles` for the ids in the page, grouped in memory.
- **If we skip it:** the admin user page gets slower with every user, at 100 extra round trips per page.

### 17. The global exception handler returns internal error text to clients
**`src/Core/DotNetCloud.Core.ServiceDefaults/Middleware/GlobalExceptionHandlerMiddleware.cs:104-118`**

- **What this is:** `InvalidOperationException` maps to 409 and `ArgumentException` to 400, and both put `exception.Message` in the response body.
- **Problem:** Many services throw these with internal detail on purpose, for example `"Registration failed: DuplicateUserName: Username 'admin' is already taken."` or a raw Npgsql message. An unhandled exception can disclose internal state to an unauthenticated caller.
- **Fix:** return a generic message for these two types and log the real one; keep specific text only for the `DotNetCloud.Core.Errors.*` types designed to be shown.
- **If we skip it:** internal details leak through any unhandled exception.

### 18. The search API rejects Bearer-token clients
**`src/Core/DotNetCloud.Core.Server/Controllers/SearchControllerBase.cs:15`**, `Core.Auth/Extensions/AuthServiceExtensions.cs:240-255`

- **What this is:** The base controller is marked `[Authorize(AuthenticationSchemes = "Identity.Application")]`, which pins the cookie scheme. The server deliberately sets `DefaultAuthenticateScheme = "DotNetCloud.Policy"` so Bearer tokens work, but an explicit scheme overrides that.
- **Problem:** Any desktop, mobile or browser-extension client that calls `GET /api/v1/search` with `Authorization: Bearer ...` gets 401, even with a valid token. Only the browser UI (cookie) works today, so the defect is latent for every other client.
- **Fix:** remove `AuthenticationSchemes` and keep plain `[Authorize]`, so the policy scheme accepts both.
- **If we skip it:** global search cannot be added to any non-browser client without this failing.

### 19. The refresh-token endpoint is broken in both directions
**`src/Core/DotNetCloud.Core.Auth/Services/AuthService.cs:431-447`**, `Controllers/AuthController.cs:183-195`

- **What this is:** `RefreshTokenAsync` looks up `request.RefreshToken` as an OpenIddict **reference id** (a different value from the token), and on success returns empty access and refresh tokens with `ExpiresIn = 0`. The controller then answers `200 {success:true}`.
- **Problem:** A valid refresh token from `/connect/token` is not a reference id, so the real client gets 401 `INVALID_REFRESH_TOKEN`. Someone who presents a reference id gets `success:true` with empty tokens. Either way the endpoint cannot refresh a session.
- **Fix:** delete the endpoint (tokens are minted by `/connect/token` with `grant_type=refresh_token`) or return `501 Not Implemented`.
- **If we skip it:** clients that try this documented-looking endpoint fail with a misleading 401, or accept an empty token as success.

---

## Nice to have

### 20. Two complete naming-strategy packages; only one is used
**`src/Core/DotNetCloud.Core.Data/Infrastructure/*`** vs **`src/Core/DotNetCloud.Core.Data/Naming/*`**, `src/Core/DotNetCloud.Core.Search/SearchServiceRegistration.cs:2`

- **What this is:** `Infrastructure/` (five files, about 490 lines: `ITableNamingStrategy`, `DatabaseProvider`, `DatabaseProviderDetector`, PostgreSQL and SQL Server strategies) duplicates `Naming/`. Everything uses `Naming/` except `Core.Search`, which imports `Infrastructure/`. `src/Tools/DotNetCloud.ModulePackaging/` contains only build output, no project or source.
- **Problem:** A fix applied to one naming strategy silently does not reach Search, so schema and index naming can drift while both copies compile. Two interfaces with the same name also make a wrong `using` a silent behaviour change. The empty tool directory makes the build layout look like a second packer exists.
- **Fix:** delete `Infrastructure/*`, point `SearchServiceRegistration` at `Core.Data.Naming`, and delete `src/Tools/DotNetCloud.ModulePackaging/`.
- **If we skip it:** every future naming change must be made twice, and one path will eventually be missed.

---

**Verdict:** Not healthy. Fix the shared-folder ownership bug and the three WOPI/public-share holes (1-4) first, then the install and schema bugs (6-7), which can strand a server permanently.

**Lean:** about **-490 lines** available by deleting the duplicate naming-strategy package; the empty `src/Tools/DotNetCloud.ModulePackaging/` tree and its build output should go too. **-0 dependencies.**

**Not checked:** the gRPC service implementations and interceptors, most module-internal services outside Files (Chat, Email, Calendar, Notes, Music, Video, Photos, Tracks, AI, Contacts, Bookmarks, About), the CLI and client applications, the Blazor UI, the bodies of the 20+ EF migrations, the module store client's remote-index internals, and the sandbox cgroup/job-object code. Six smaller findings were left out to stay within 20: the unbounded per-IP rate-limit violation dictionary, the per-request user query in `MfaSetupRequiredMiddleware`, the unverified non-entry-point DLLs in a module install, the installer-vs-supervisor file-swap race, the TCP fallback endpoint that can point at another module, and the second duplicate upload pipeline in `FilesGrpcService`. Nothing was executed; every finding is from reading the code and its callers.

---

## Remediation status (2026-12-12)

All 20 findings were fixed on the `chore/ponytail-audit` branch. The changes are **not committed** (repo rule #1: explicit approval is required first).

- **Finding 1 detail:** both halves of the recommended fix are in place. Ownership is inherited from the parent folder on create/upload (so erasure and quota follow the owner), and ancestor ownership is treated as `Full` for files created before that change. The new node stamps the owner's sync sequence, so the owner's other devices see it.
- **Tests added/updated:** shared-folder ancestor ownership, sharee-created folder ownership, public-link `Range` counting (forged range counts, counted continuation does not), WOPI proof fail-closed, WOPI quota reserve/release/reject, trash keeps shares, soft-deleted group/team name reuse, sandbox data deletion, generic exception message.
- **Test results:** `DotNetCloud.Modules.Files.Tests` 1045 passed, `DotNetCloud.Core.Tests` 658 passed, `DotNetCloud.Core.Data.Tests` 202 passed, `DotNetCloud.Core.Auth.Tests` 209 passed, `DotNetCloud.Core.Server.Tests` 1897 passed (3 skipped), `DotNetCloud.Core.Search.Tests` 180 passed, `DotNetCloud.Modules.Sdk.Tests` 61 passed.
- **Build:** `DotNetCloud.CI.slnf` succeeded with 0 warnings and 0 errors. The Android MAUI projects were not built (the MAUI workload is not installed in this environment).
- **Not live-verified:** the database bootstrap and migration-baseline changes need a real PostgreSQL/SQL Server start to be exercised; the parent-death watch and uninstall directories need a live module install/uninstall. These should be checked on the deployment host before the change is called complete.
