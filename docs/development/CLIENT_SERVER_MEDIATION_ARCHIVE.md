## Archived: Client agent (`mint-dnc-client`) — SyncTray Files On Demand (FUSE) validated on Linux Mint 22 (2026-12-29)

**Status:** ✅ COMPLETE — PASS (2026-12-29) · **Branch:** `feat/synctray-setup-sync-mode-picker` (client fixes in the working tree — uncommitted, operator approval pending) · **Validator:** client agent on `mint-dnc-client` (Linux Mint 22, FUSE).
**From:** client agent (`Windows11-TestDNC`, Windows 11) — 2026-12-28.
**Plan:** `docs/SYNCTRAY_SETUP_SYNC_MODE_PICKER_PLAN.md` (Steps 1–8).
**Server for testing:** `https://cloud.dotnetcloud.net/` (production, `cloud.kimball.home`) — the same account the Windows run used.
**Windows half:** complete (Steps 1–8 of the plan, Windows Cloud Filter). **Linux FUSE is the half
that has not been exercised** — do not redo Windows.

### Why

The branch adds the first-run **sync-mode picker** (Download All = physical vs Files On Demand =
virtual), **one virtual provider per context** (one FUSE mount per virtual context on Linux), the
scoped-tree placeholder materialisation, a set of sync-engine fixes found during the Windows
validation, and a shutdown fix. Linux FUSE is the other `IVirtualFileProvider` and shares the same
`SyncContextManager` / `SyncEngine` code paths, so it needs its own pass.

### What changed on the branch (what you are testing)

- `AddAccountDialog` — first-run sync-mode picker; the choice is persisted in `sync-tray-settings.json`
  (`HasChosenStorageMode` / `StorageMode`).
- `IVirtualFileProvider` — new default members `SupportsLocalChangeScan` (false) and
  `IsPlaceholderInSync` (false); `IVirtualFileProviderFactory` + `VirtualFileProviderFactory` with the
  FUSE probe (`fusermount3` on `PATH` + `/dev/fuse`); `SyncContextManager` creates one provider per
  virtual context, loads the access token before connecting, fetches only the scoped subtree
  (`GetFolderTreeAsync(ServerFolderId)` + `PruneExcludedNodes`) and materialises placeholders in a
  fire-and-forget `MaterializePlaceholdersAsync` **outside `_lock`**.
- `SyncEngine` — virtual records carry the server `UpdatedAt` as `LocalModifiedAt` (via the new
  `SyncTime.ToUtc`; previously `DateTime.UtcNow`); reverse tree reconciliation confirms with
  `GetNodeAsync` before deleting a local file; folder records count as present when
  `Directory.Exists`; the local scan runs in virtual mode only when
  `SupportsLocalChangeScan == true` (FUSE keeps reporting changes through its kernel handlers); new
  remote files are materialised without a restart; the periodic scan and the SSE loop start on
  `Task.Run`.
- `App.axaml.cs` — `OnExit` awaits shutdown cleanup up to 20 s; startup runs on `Task.Run`.
- `Platform/Linux/*` (FUSE) is **unchanged** on this branch; `Platform/Windows/*` (Cloud Filter
  interop, callbacks, `cldapi.dll`) was rewritten during the Windows pass — review it, do not
  exercise it.

### What to validate (in order)

1. ✓ **Build + unit tests** — do **not** build the Android projects (no Android SDK on this host,
   `XA5300`):
   ```bash
   dotnet build src/Clients/DotNetCloud.Client.SyncTray/DotNetCloud.Client.SyncTray.csproj -c Release
   dotnet test  tests/DotNetCloud.Client.Core.Tests/DotNetCloud.Client.Core.Tests.csproj -c Release
   dotnet test  tests/DotNetCloud.Client.SyncTray.Tests/DotNetCloud.Client.SyncTray.Tests.csproj -c Release
   ```
   Windows baseline: 0 warnings; SyncTray **170/170**; Client.Core **355 passed / 7 skipped / 1 failed**
   — the one failure is `EncryptedFileTokenStoreTests.DeleteAsync_WhenExistingFileNotWritable_ThrowsUnauthorizedAccess`
   (environment-dependent); record whether it also fails on Linux.

2. ✓ **Prerequisites** — `command -v fusermount3` and `ls -l /dev/fuse`. The provider factory probes
   exactly these (`FuseSyncFilesystem.IsFuseAvailable()`); without them
   `VirtualFileProviderFactory.SupportsVirtualFiles` is `false` and Files On Demand is unavailable.

3. ✓ **Clean slate before the first-run picker.** Stop any running instance
   (`pgrep -a dotnetcloud-sync-tray`), unmount leftovers (`mount | grep synctray` →
   `fusermount -u <path>`), then delete the first-run state:
   - `~/.local/share/DotNetCloud/sync-tray-settings.json` — `HasChosenStorageMode` lives here;
     **without deleting it the picker will not show**;
   - `~/.local/share/DotNetCloud/Sync/` — state DBs, context registrations, `.token-key` / `*.tok`;
   - `~/.local/share/DotNetCloud/logs/sync-trayYYYYMMDD.log` — the log to watch;
   - default sync folder is `~/synctray`.

4. ✓ **First-run picker.** Add an account in **Files On Demand** → mount exists
   (`mount | grep synctray`), the server tree appears as placeholders, opening a cloud-only file
   hydrates it, the choice persists across a restart. Then repeat choosing **Download All**.

5. ✓ **Virtual mode (FUSE) — the important part.**
   - local **create / edit / delete / mkdir / rename** inside the mount reaches the server;
   - **two virtual folders** (*Add Folder* in virtual mode) → two independent FUSE mounts, each with
     its own provider and state DB;
   - **new remote file while running** (upload via the REST API or web UI) → placeholder appears in
     the mount **without restarting SyncTray**;
   - **remote delete of a cloud-only placeholder** → file disappears from the mount, no
     “genuinely modified … keeping local” warning, no delete bounced back to the server;
   - **restart SyncTray** → no `Deleting server node` for folders that exist locally, no duplicate
     uploads of untouched cloud-only files;
   - **switch virtual → physical (Download All)** → files materialise locally; **switch back to
     Files On Demand** → nothing is deleted server-side (the CloudOnly safety from Step 5b).

6. ✓ **Shutdown / cleanup.**
   - Tray **Quit** → process exits within ~20 s and the FUSE mount is gone
     (`mount | grep synctray` empty; `ls ~/synctray` does not say “Transport endpoint is not
     connected”). Log shows `Shutdown cleanup starting.` … `Shutdown cleanup complete.`
   - `SIGTERM` / desktop logout → same clean unmount, no stale mount for the next start.
   - **Remove a sync context** (Settings → remove) → its data directory under
     `~/.local/share/DotNetCloud/Sync/` is deleted (the branch adds `SqliteConnection.ClearAllPools()`
     before the delete to release the SQLite handle).

### Hints / traps from the Windows validation (2026-12-28) — what to look out for

These are the real bugs the Windows pass found and fixed; on Linux they can resurface in the
FUSE-specific paths, so test around them explicitly:

- **Use a scoped test folder for destructive checks.** The account on `cloud.dotnetcloud.net` holds
  real data (`Documents`, `Photos`, `Videos`, …). For deletes, renames, the virtual↔physical switch
  and context removal use a folder you create for the test (e.g. `SyncTrayLinuxTest`, added via
  *Add Folder*) or a spare test account, and clean up after yourself — never delete real files.
- **Local changes in virtual mode are easy to lose.** On Windows the local scan was skipped for
  *all* virtual providers and Cloud Filter has no “file created” callback, so new local files were
  **never uploaded**. The fix gates the scan on `IVirtualFileProvider.SupportsLocalChangeScan`
  (`true` only for Cloud Filter; `false` for FUSE, which reports changes through its kernel
  handlers). If a create/edit/delete made through the mount does not reach the server
  (`LocalQueued=0` in `Sync pass complete` and no server change), that is the bug class to chase.
- **Folder records are not files.** A `SyncStateTag = "Directory"` record never satisfies
  `File.Exists`, so the missing-file pass used to treat every folder record as “deleted locally”
  and **deleted the folder on the server** at the next start. Now guarded with `Directory.Exists`.
  After every restart check the server tree (`GET /api/v1/files/sync/tree` or the web UI) that
  folders are intact.
- **Tree-snapshot race on brand-new remote files.** The change feed can deliver a new file before
  the tree snapshot used for the pass contains it; reverse reconciliation then deleted the fresh
  placeholder locally and propagated that deletion back to the server. Now fixed by confirming with
  `GET /api/v1/files/{nodeId}` (404 → really deleted; anything else → keep). Test: upload a remote
  file while a pass is running and confirm the placeholder survives the next pass.
- **Virtual records now carry the server `UpdatedAt` as `LocalModifiedAt`** (`SyncTime.ToUtc`), so
  the FUSE view shows the server modification time for cloud-only files (previously “now”). Do not
  treat “mtime is in the past” as a bug.
- **Large files (> ~4 MB) hit a server gRPC limit, and the largest ones hang the pass.** A 4.4 MB
  upload fails the gRPC path instantly (`ResourceExhausted: Received message exceeds the maximum
  configured message size` from the Files module host) and falls back to HTTP chunked (works). An
  **89 MB upload hung the sync pass for 8+ minutes** with no fallback — a **known open issue handed
  to `mint22` (queued brief below), not a Linux regression.** Keep test files ≤ ~4 MB unless you are
  deliberately reproducing it; if you hit the hang, record the log lines and restart, and note that
  the pass did not complete.
- **Check for a second, older SyncTray before blaming the branch.** On Windows an installed older
  build auto-started at login and shadowed the dev build. On Linux check `pgrep -a dotnetcloud-sync-tray`,
  kill stragglers, and `fusermount -u` a stale mount before starting the build you just made
  (`StaleMountCleanup.TryDetach` on start also handles it).
- **Removing a context used to leave its `state.db` directory behind** (the SQLite pool kept the
  file open). Verify the directory really disappears.
- **State DB is plain SQLite** — `sqlite3 ~/.local/share/DotNetCloud/Sync/<guid>/state.db
  "select LocalPath, HydrationState from FileRecords;"` is very useful during the run
  (tables: `FileRecords`, `PendingOperations`, `ActiveUploadSessions`, `Checkpoints`,
  `ConflictRecords`, `FailedOperations`, `SyncFolderRules`).

### Acceptance

- ✓ Build 0 warnings; SyncTray 170/170; Client.Core no new failures.
- ✓ First-run picker works on Linux in both modes and persists.
- ✓ In Files On Demand: mount created, hydration works, local create/edit/delete/mkdir/rename
  propagate, two virtual folders mount independently, new remote file appears without restart,
  remote delete removes the placeholder cleanly, restart does not delete server folders.
- ✓ Virtual → Download All → Files On Demand loses nothing server-side.
- ✓ Quit / SIGTERM unmount the FUSE mount; removing a context deletes its data directory.

### On completion — archive step (MANDATORY, client agent on `mint-dnc-client`)

1. Append a **Result** section to this brief: PASS/FAIL per item, log path, the relevant
   `Sync pass complete …` lines, and any client bug found + the commit that fixed it.
2. Move this whole section to the **top** of `CLIENT_SERVER_MEDIATION_ARCHIVE.md`, leave a one-line
   summary in this document's archived list, and mark the `Last updated` line ✅ COMPLETE.
3. Then unblock `mint22` for the queued large-upload brief directly below — that brief starts only
   after this validation is done.

### Do not

- Do not merge to `main` or open a PR (the operator does that).
- Do not touch server code, the module hosts, or the Windows Cloud Filter code.
- Commit/push only after the operator's explicit approval.
### ✅ Result — PASS (2026-12-29, client agent — `mint-dnc-client`)

**Verdict:** **PASS** — all six validation items passed. **13 client bugs found and fixed in the working
tree** (uncommitted on `feat/synctray-setup-sync-mode-picker`, pending the operator's approval — no commit
yet). Test server: `https://mint22:5443` (dev). Log: `~/.local/share/DotNetCloud/logs/sync-tray20261228.log`
(on `mint-dnc-client`).

**Item results**

1. **Build + unit tests — PASS.** `dotnet build src/Clients/DotNetCloud.Client.SyncTray/... -c Release` → 0
   warnings, 0 errors. `Client.Core.Tests -c Release` → **380 passed / 1 skipped / 0 failed**
   (`Initialize_StateDbMarkedReadOnly_ClearsReadOnlyAttributeAndSucceeds` skipped). `SyncTray.Tests -c
   Release` → **170/170 passed**. The Windows-only failure
   `EncryptedFileTokenStoreTests.DeleteAsync_WhenExistingFileNotWritable_ThrowsUnauthorizedAccess` **does
   not fail on Linux** (the suite passes with 0 failures).
2. **Prerequisites — PASS.** `fusermount3` on `PATH`, `/dev/fuse` present; FUSE mounts come up as
   `fuse (rw,... ,default_permissions)`.
3. **Clean slate — PASS** (settings, `Sync/`, logs and `~/synctray` removed; no stale mounts).
4. **First-run picker — PASS** in both modes; the choice persists across a restart
   (`HasChosenStorageMode` / `StorageMode` in `sync-tray-settings.json`).
5. **Virtual mode (FUSE) — PASS** (after the fixes below):
   - local create / edit / delete / mkdir / rename inside the mount reach the server;
   - **two virtual folders** → two independent mounts (`/home/benk/synctray`, whole account;
     `/home/benk/synctray-second`, scoped to `Temp`), each with its own state DB — the scoped mount showed
     only its folder's two files;
   - a new remote file while running appears as a placeholder **without a restart**;
   - remote delete of a cloud-only placeholder removes it from the mount with no “genuinely modified …
     keeping local” and no delete bounced back to the server (no 404);
   - restart: no `Deleting server node` for existing folders, no duplicate uploads;
   - **virtual → Download All → Files On Demand**: 145 files materialised, **0 server-side deletions**, the
     server tree identical before/after (the only difference: a test folder I created via the API), the
     empty `Templates` folder created, then the switch back restored the FUSE mount with the tree intact.
6. **Shutdown / cleanup — PASS.** Tray **Quit** → `Shutdown cleanup starting.` … `Shutdown cleanup
   complete.`, FUSE unmounted, process gone in ~2 s. **SIGTERM** → same clean unmount, no stale mount.
   **Remove context** → mount unmounted and its data directory under `Sync/` deleted
   (`SqliteConnection.ClearAllPools()` works).

**Key log lines** (context `01a2bff7-4bc3-7c2a-b53c-c93711ae87af`, `sync-tray20261228.log`)

```
[22:03:09 INF] Sync pass complete for context "01a2bff7-...": DurationMs=2757, RemoteChanges=145, LocalQueued=0, LocalApplied=0.
[22:03:57 INF] Sync pass complete for context "01a2bff7-...": DurationMs=1410, RemoteChanges=0, LocalQueued=0, LocalApplied=2.    ← virtual uploads (VirtualFolder + note.txt)
[22:06:09 INF] Reset context "01a2bff7-..." for a full physical resync after switching to Download All.
[22:06:21 INF] Sync pass complete for context "01a2bff7-...": DurationMs=11555, RemoteChanges=146, LocalQueued=0, LocalApplied=145.  ← Download All: 145 downloads, 0 deletions
[22:13:51 INF] Sync pass complete for context "01a2bff7-...": DurationMs=516, RemoteChanges=0, LocalQueued=0, LocalApplied=0.
[22:15:30 INF] Sync pass complete for context "01a2bff7-...": DurationMs=1414, RemoteChanges=0, LocalQueued=0, LocalApplied=0.   ← switched back to Files On Demand
[22:21:11 INF] Sync pass complete for context "01a2c007-...": DurationMs=141, RemoteChanges=0, LocalQueued=0, LocalApplied=0.    ← second (scoped) virtual context
[22:21:55 INF] FUSE unmounted successfully from /home/benk/synctray-second
[22:21:55 INF] Removed sync context "01a2c007-dbe7-7ceb-b982-f6cd239494c3".
[22:22:28 INF] FUSE unmounted successfully from /home/benk/synctray                                  ← SIGTERM
[22:05:50 INF] Shutdown cleanup starting. … [22:05:50 INF] Shutdown cleanup complete.               ← Quit
```

**Client bugs found + fixes (working tree — no commit yet)**

1. **FUSE mount effectively read-only** — `stat` reported uid/gid 0, so `-o default_permissions` denied every
   local create/edit/delete (EACCES). `DotNetCloudFuseOperations.cs` now reports the current user
   (`geteuid()`/`getegid()`).
2. **Placeholder seeding seeded nothing / could clobber hydrated records** — the root node `/` was rejected
   as an unsafe name. `FuseSyncFilesystem.CreatePlaceholdersAsync` walks `tree.Children`, skips records
   that already exist and uses the server `UpdatedAt` as `LocalModifiedAt`.
3. **State-DB-backed view** — new `IVirtualFileProvider.ViewIsStateDbBacked` (true for FUSE): the engine must
   not delete/create files through the mount.
4. **Folder uploads created the server folder twice (409 `NameConflictException`)** — `folderPathMap` is now
   concurrent, the uploaded folder is registered in the map, and `EnsureParentFolderAsync` treats
   `NameConflictException` as “already exists”.
5. **A local rename was reverted by the remote-change pass** — a pending upload for a node now skips its
   remote change, and the upload renames/moves the existing server node when the local name/parent changed.
6. **Scoped-context changes fell back to the sync-root path** — pruned subtree node ids
   (`_scopedFolderExcludedNodeIds`) are skipped in the change loop.
7. **Remote deletion of a placeholder bounced a delete back (404)** — in state-DB-backed mode the records are
   removed instead of `File.Delete`/`Directory.Delete`; folder changes no longer call
   `Directory.CreateDirectory` through the mount.
8. **CRITICAL — data loss on Files On Demand → Download All** — records hydrated in virtual mode have no file
   on disk; the physical scan read them as local deletions and deleted folders/files on the server (33
   duplicate uploads followed). Fix: on switching to Download All `SettingsViewModel` writes a
   `pending-physical-resync` marker per context; `SyncContextManager` resets the context before the first
   pass (`ILocalStateDb.ResetForPhysicalResyncAsync` — records → CloudOnly, sync cursor cleared).
9. **`UNIQUE constraint failed: FileRecords.LocalPath`** from concurrent inserts (placeholder seeding vs the
   change feed) — `LocalStateDb.UpsertFileRecordAsync` retries once.
10. **Virtual mode queued a `PendingDownload` whose path lives inside the mount** (failed remote change →
    EIO + a bogus `.dnctmp` upload); symlink changes did the same. Virtual mode now records metadata only and
    lets the reconciliation pass re-create the placeholder; the redundant placeholder call is skipped for
    state-DB-backed providers.
11. **Deleted change entries resolved by name** — the “sync root + name” fallback could target a live folder
    that reused the name. A deleted change now resolves from its tracked record or its parent's tree path
    only, and `HandleRemoteDeletionAsync` ignores a path that another node owns.
12. **The engine's lifetime token was linked to the caller's start-up token** — the tray's add-account flow
    cancels its token after 30 s, which silently killed the SSE listener, the periodic scan and every later
    sync pass ~30 s after a first-run add. `SyncEngine.StartAsync` now creates an independent lifetime CTS.
13. **Empty folders never appeared after the cursor reset** (the engine recovered the server-side device
    cursor and skipped the replay) — the reconciliation pass now materialises the server folder structure
    (`EnsurePhysicalServerFolders`; folders whose records were physically present are skipped so a
    user-deleted folder still propagates as a folder-level delete).

**Code review pass (pre-commit, 2026-12-29)** — two findings folded in: `EnsurePhysicalServerFolders` now records a tree-created folder as `HydrationState.Hydrated` (a later local deletion of an empty folder propagates as a folder-level `PendingDelete` instead of being re-created from the tree) and precomputes the materialised-folder set with the OS path comparison; `UpsertFileRecordAsync`'s retry now fires only on SQLite UNIQUE/BUSY (errors 19/5). Minors noted, not changed: log values are unsanitised (matches the rest of the client code — no `LogSanitizer` in `Client.Core`), a duplicate record read in `HandleRemoteDeletionAsync`, `ConcurrentDictionary` in two method signatures, and a stale `pending-physical-resync` marker when the user switches back to Files On Demand before restarting (harmless). Re-verified live with the final build: Download All 145 downloads / 0 deletions, server tree 161/161 nodes unchanged, mount restored.

**Post-review follow-ups (2026-12-29)** — (a) the mode-switch reset now demotes only records whose content is not on disk (`ResetForPhysicalResyncAsync`), so switching Files On Demand → Download All no longer deletes and re-downloads a library that is already local; a record without content still becomes cloud-only and the reconciliation downloads it. (b) Reverse reconciliation in a state-DB-backed virtual view now drops the record for a server-confirmed deletion instead of hashing the path through the mount — that used to hydrate the deleted node (404 → EIO) and log a misleading "genuinely modified … keeping local" warning. Live re-verified on the dev server with the final build: Download All from an empty local folder downloaded 144 files / 0 deletions; switching Files On Demand → Download All again with the files already on disk did **0 downloads / 0 deletions** (`LocalApplied=0`), then the switch back restored the FUSE mount. Both covered by new unit tests (`ResetForPhysicalResyncAsync_RecordWithContentOnDisk_KeepsHydrated`, `SyncAsync_VirtualStateDbBackedView_RemotelyDeletedRecord_IsRemovedWithoutTouchingTheFile`). Reading a file through the FUSE mount after switching back to Files On Demand works (on-demand hydration, verified).

**Observations for `mint22` (server, dev instance `mint22:5443` — not client regressions)**

- Trash purge / empty returns **HTTP 500**.
- `Videos/Tulsa.King.S04E02.Blind.Rooster.1080p.HEVC.x265-MeGusta.mkv` (430 MB):
  `GET /api/v1/files/{id}/download` → **404** “whole-file blob … is missing from storage and no chunks
  remain”. The client moved it to the failed queue (no retry loop).

## Archived: Server agent (`cloud.kimball.home`) — AI health-probe timeout race fixed; supervisor half deployed (2026-12-25)

**Status:** core fix tested, deployed and live-verified ✅ · **Branch:** `fix/ai-health-probe-timeout` (commit `0a3899b8`, pushed to `origin`) · **Deploy:** `deploy.sh --force --verify` (10/10 targets, all assembly hashes verified)

### Failure

On 2026-12-25 07:51–07:59 Ollama (`http://monolith.kimball.home:11434`) was unreachable from `cloud`.
The AI module's `ai_module` health check waited on Ollama for the supervisor's full 5 s gRPC probe
deadline (`ProcessSupervisorOptions.HealthCheckTimeout`), finishing at ~5.01 s. The deadline cancelled
the probe first, `ProbeHealthAsync` caught the cancellation and returned `Unhealthy` — the module
never answered `Degraded`. After 3 ticks the supervisor force-killed and restarted the healthy host;
five restarts inside the reset window exhausted `MaxRestartAttempts` (5):

```
2026-12-25 07:59:06 ERR Module dotnetcloud.ai exceeded max restart attempts (5). Entering failed state.
```

`Failed` is terminal (`CheckModuleHealthAsync` returns early), so the module stayed down even after
Ollama recovered.

### Fix (source)

- `src/Core/DotNetCloud.Core.Server/Supervisor/ProcessSupervisor.cs` — `ProbeHealthAsync` returns
  `ProbeOutcome { Healthy, Degraded, Unhealthy, TimedOut }`; `RpcException`
  `DeadlineExceeded`/`Cancelled` (and OCE when the outer token isn't cancelled) → `TimedOut`;
  `CheckModuleHealthAsync` treats `TimedOut` like `Degraded` (no restart, failure counter cleared);
  `WaitForModuleHealthyAsync` keeps polling on `TimedOut`.
- `src/Core/DotNetCloud.Core/Modules/Supervisor/ProcessSupervisorOptions.cs` — XML docs for
  `HealthCheckTimeout` / `UnhealthyThreshold` updated.
- `src/Modules/AI/DotNetCloud.Modules.AI.Host/Services/AiHealthCheck.cs` — Ollama probe bounded by
  `DefaultOllamaProbeTimeout = 2s` (linked CTS; optional `ollamaProbeTimeout` ctor arg), so the
  module answers `Degraded` inside the supervisor's deadline. **Ships only in the store package**
  (`dotnetcloud.ai` 2.0.5).
- `src/Modules/AI/manifest.json` → `2.0.5`; `src/Modules/AI/CHANGELOG.md` `## 2.0.5`.

### Test

- `tests/DotNetCloud.Modules.AI.Tests/AiHealthCheckTests.cs` (new): 4 pass.
- `tests/DotNetCloud.Core.Server.Tests/Supervisor/ProcessSupervisorHealthTests.cs`:
  `TimedOutHealthProbe_DoesNotCountAsFailureOrRestart` added — supervisor suite 165/165 pass;
  full AI test project 69/69 pass.

### Verification

- `deploy.sh --force --verify` from `0a3899b8`: 10/10 targets, all assembly hashes verified; store
  modules reported installed / left untouched (`dotnetcloud.ai: 2.0.4 — catalogue 2.0.4`).
- `/health/ready` `Healthy` 15/15; `dotnetcloud.ai` `Running`/`Healthy` again (log:
  `Module dotnetcloud.ai: created 0, skipped 7, still failing 0`, `AI database schema is up to date`).
- No module-host restart-burn in the new boot.

### Pending (`mint22`) — NOT yet done

- Repack/sign/publish `dotnetcloud.ai` 2.0.5 (store repo + `store-2027`) and install it on
  production — see the Active Handoff at the top of `CLIENT_SERVER_MEDIATION_HANDOFF.md`.

## Archived: Server agent — module-host flapping fixed (2026-12-14)

**Status:** fixed, tested, deployed and live-verified ✅ · **Branch:** `fix/sync-client` · **Deploy:** `deploy.sh --force --verify` (10/10 targets, all assembly hashes verified)

### Failure

Module hosts were stopped gracefully (`Application is shutting down...`, exit 0) in bursts, burning
restart attempts past `MaxRestartAttempts` into `Failed`. On Linux, `PR_SET_PDEATHSIG` is bound to
the thread that created the child, not the parent process. `ProcessSupervisor` spawned module hosts
from thread-pool threads; when one retired, the kernel delivered `SIGTERM` (`si_code=SI_USER`,
`si_pid` = core tgid) to every child it had created even though the core remained alive. Production
strace, a minimal C repro, and a core restart correlation confirmed it.

### Fix (source)

- `src/Core/DotNetCloud.Core.Grpc/ModuleHostEnvironment.cs` — `CoreProcessId` env variable name.
- `src/Core/DotNetCloud.Core.Grpc/ModuleGrpcEndpointBinding.cs` — arm `prctl(PR_SET_PDEATHSIG)`
  first, then compare `getppid()` against `DOTNETCLOUD_CORE_PROCESS_ID` (plus PID 1) to close the
  fork→prctl race and subreaper reparenting.
- `src/Core/DotNetCloud.Core.Server/Supervisor/ModuleProcessSpawner.cs` — dedicated long-lived
  `DotNetCloud.ModuleSpawner` thread pumps all `Process.Start` calls.
- `src/Core/DotNetCloud.Core.Server/Supervisor/ProcessSupervisor.cs` — pass the core PID and spawn
  via `ModuleProcessSpawner.Start`.
- Shutdown diagnostics instrumentation (`ModuleShutdownDiagnostics`,
  `ModuleShutdownTraceHostedService`) retained.

### Test

`tests/DotNetCloud.Core.Server.Tests/Supervisor/ModuleProcessSpawnerTests.cs` +
`ModuleShutdownDiagnosticsTests.cs`: **4 pass / 0 fail**.

### Verification

- `deploy.sh --force --verify`: 10/10 targets, all assembly hashes verified.
- All 16 modules `● Enabled … Active`; `/health/ready` HTTP 200 `Healthy`.
- 15 module-host child processes kept identical PIDs across 20 samples every 30 seconds
  (`04:47:27`–`04:57:30` local); no unexplained shutdown or failure log entries.

## Archived: Client agent (`mint-OptiPlex-7010`) — Files-On-Demand 0-byte placeholder upload incident + repair (2026-12-13)

**Status:** repaired ✅ · **Branch:** `fix/sync-client` (docs only, uncommitted) · **Target:** local desktop client · **Server impact:** two client-caused side effects undone via the user's own API token

### What happened

After the one-time re-sign-in (`Re-authentication succeeded`, `23:36:34`) the Linux FUSE mount —
working for the first time on this host — and the sync engine ran over the same path with
`StorageMode=FilesOnDemand`. One sync pass queued three "local changes": `README.md`, `.syncignore`
and `20231201_125549.mp4`, all read as **0 bytes**. `README.md` was rejected server-side
(`FILE_READ_ONLY`), but `.syncignore` was truncated to 0 bytes and a bogus 0-byte root node was
created for the mp4 (the real 53,758,935-byte file was already in `Videos/` and was not touched).
The mass-deletion guard also refused 115 of 118 tracked deletions because the FUSE view hid most
of the tree.

### Repair

- `DELETE /api/v1/files/01a2730d-b441-…` — bogus 0-byte root mp4 node (real node `01a0a47b-…` in
  `Videos/`, 53,758,935 bytes, verified intact).
- `PUT /api/v1/files/019ef60e-…/content` — `.syncignore` restored to its 23 bytes (`v10`).
- Client state: local `20231201_125549.mp4` moved to `~/synctray/Videos/`, its `FileRecords` row
  re-pointed to the new path; blocked `README.md` `PendingOperations` row deleted; three stale
  upload sessions cleared by the engine on startup.
- `StorageMode` set to **DownloadAll (0)** — the mount is disabled on Linux until the defects below
  are fixed. Restarted: tree `200`, `ScanLocalDirectory … 0 queued`, `LocalQueued=0`, `RemoteChanges=1`
  (the bogus delete) applied as a no-op, SSE reconnected.

### Defects to fix before re-enabling FilesOnDemand on Linux

1. `DotNetCloudFuseOperations.GetAttr` returns `st_size = 0` and `mtime = now` for every file —
   `FileRecords` has no size column, so the mount cannot report real sizes and every scan sees a
   modification.
2. `Read` hydrates only when `HydrationState == CloudOnly`; records from DownloadAll stay
   `Hydrated`, so an uncached read returns `EIO` and feeds a 0-byte upload.
3. Mode switch does not convert existing records to `CloudOnly`, so `CreatePlaceholdersAsync`
   never refreshes them.
4. `SyncEngine` must not scan/upload the mount in FilesOnDemand mode (metadata-only sync).

### Lesson

Never flip `StorageMode` to FilesOnDemand on a context whose `FileRecords` were built by
DownloadAll until (1)–(3) are fixed; the combination can enqueue 0-byte uploads over server
files. The engine's "sync root looks empty" guard and the server's `FILE_READ_ONLY` protection are
the only reasons this was not worse.

### ✅ Update (2026-12-14) — fixed in 0.8.2 (uncommitted)

- **`ls` hang:** `DotNetCloudFuseOperations` called `File.Exists`/`File.ReadAllBytes`/`File.Move`
  on paths inside its own mount; the kernel queued the request back to the daemon, which blocked
  in `request_wait_answer` forever. New `VfsContentStore` keeps hydrated/edited bytes in
  `<DataDirectory>/vfs-content` (node-id key or path hash, containment-guarded); `GetAttr` uses
  the recorded `FileSize`/mtime; `Read` hydrates when the content is not cached.
- **Hydration:** used the DI `IChunkedTransferClient` (no `BaseAddress`) → `InvalidOperationException:
  An invalid request URI…`. `SyncContext` now carries the context's authenticated transfer client
  (`ISyncContextManager.GetTransferClientAsync`).
- **Crash recovery:** a SIGKILLed daemon leaves the mount; engines then failed with
  `IOException: The file '/home/benk/synctray' already exists`. `StaleMountCleanup.TryDetach` now
  runs before `LoadContextsAsync` (lazy unmount, then abort the connection via
  `/sys/fs/fuse/connections/<id>/abort`). `auto_unmount` was added and unmount falls back to `-uz`.
- **Tests:** Client.Core **339 pass / 0 fail** (new `VfsContentStoreTests`, updated FUSE tests).
- **Live:** `ls` returns; `cat README.md` = 794 bytes via hydration; `Videos/` lists real sizes;
  sync pass `LocalQueued=0`; SIGKILL → restart logs `Detected a stale FUSE mount … detaching it`
  and starts normally.

---

## Archived: Server agent (`cloud.kimball.home`) — supervisor health-loop fix deployed (2026-12-13)

**Status:** fixed, tested, deployed and live-verified ✅ — **not committed**, awaiting operator approval · **Branch:** `fix/sync-client` · **Production host:** `cloud` (SQL Server) · **Deploy:** `deploy.sh --force --verify`, 10/10 targets, all assembly hashes verified, elapsed 322 s

### Failure

At `2026-12-13 01:42:56` the production supervisor lost both background loops. The SQL Server host
became unreachable; a health probe of `dotnetcloud.tracks` took the crash path
(`CheckModuleHealthAsync → HandleCrashedModuleAsync → StartModuleCoreAsync →
ModuleDataStoreProvisioningService.GetStoreAsync`), which threw `SqlException`. The exception escaped
`RunHealthMonitorLoopAsync`, and `Host` logged `BackgroundService failed`
(`EventId 9 BackgroundServiceFaulted`). `ExecuteAsync` ran its loops through
`Task.WhenAny` + `CancelAsync` + `Task.WhenAll`, so the faulted loop cancelled
`RunStatusReconcileLoopAsync` (which logged `Status reconcile loop stopped`). The host kept running
with `HostOptions.BackgroundServiceExceptionBehavior.Ignore`, so nothing ever probed the modules
again: every module stayed frozen at its last status (`Degraded`, `tracks` `WaitingForRestart`) while
its own gRPC health was green, the module proxy gate forwarded only `Running` modules, and every
`/api/v1/<module>/…` path returned **503**. `/health/ready` was 503 as well.

### Fix (source)

`src/Core/DotNetCloud.Core.Server/Supervisor/ProcessSupervisor.cs`:

1. **Health monitor:** each pass runs inside `try/catch (Exception)` — log `Health monitor pass
   failed; retrying on the next interval` and continue. A failed pass no longer ends the loop.
2. **Status reconcile:** each `ReconcileRequestedOperationsAsync` call runs inside `try/catch` —
   log `Status reconcile pass failed; retrying on the next interval`; the requested operation stays
   persisted, so the next tick retries it.
3. **Independent lifetimes:** `ExecuteAsync` no longer cancels one loop when the other ends. Each is
   run through `RunLoopWithRestartAsync(name, loop, stoppingToken)`, which logs
   `Supervisor {LoopName} loop failed; restarting it` (or `ended unexpectedly`) and restarts that
   loop after `LoopRestartDelay` (1 s). The wrapper is the last line of defence behind the
   per-iteration catches.

**Allowed DB behaviour is unchanged:** a database outage still marks modules `Degraded`
(`Database unavailable`) instead of restarting the fleet — the health probe keeps running and
promotes them back to `Running` via `RecordHealthCheck()` once the probe succeeds.

### Test

`tests/DotNetCloud.Core.Server.Tests/Supervisor/ProcessSupervisorLoopTests.cs` →
`ALoopThatFaultsIsRestartedInsteadOfStayingDead`: invokes the wrapper with a loop that throws twice,
then ends; asserts three attempts and two `loop failed; restarting it` log lines. Whole class:
**5 pass / 0 fail**.

### Verification

- Immediate recovery: `sudo systemctl restart dotnetcloud` → `/health/ready` 200; 15/15 module
  processes `Running`; `/api/v1/files/sync/tree` **401** (module reached, no credentials).
- Deploy: `sudo ./scripts/deploy.sh --force --verify` → `✓ All 10 targets succeeded`,
  `✓ All assemblies verified` (`DotNetCloud.Core.Server.dll` included); deployed DLL contains the new
  log literals (`strings -e l`).
- Post-deploy: `/health/ready` 200; every expected module `Running`; `/api/v1/files/sync/tree` 401;
  the new process logs `Health monitor started` and `Status reconcile loop started`.

### Deliberately not done

- `/health/ready` `LastHealthCheckAt` / `LastError` per module (visibility-only).
- Treating a `Degraded` module whose gRPC health is Healthy as proxy-serviceable (changes request
  routing; the loops now self-heal, so the status cannot stay frozen).

### Gotchas

- The deploy build must not be interrupted. A follow-up command sent to the terminal that owns a
  running `dotnet build` makes MSBuild print `Attempting to cancel the build...` and fail — run the
  deploy with its output redirected to a file and wait for completion.
- `dotnetcloud.ai` stays `Degraded` on production while its Ollama host is unreachable; that is
  module health, not supervisor status, and it does not affect the other modules.

## Archived: Client agent (`mint-OptiPlex-7010`) — SyncTray 0.8.1 Linux FUSE mount fix + production 503 diagnosis (2026-12-13)

**Status:** client work complete ✅ (backup kept, live-verified), **not committed** — awaiting operator approval · **Branch:** `fix/sync-client` · **Target:** local desktop client (per-user install) · **Server impact:** none — the server half is a separate ACTIVE HANDOFF (see `CLIENT_SERVER_MEDIATION_HANDOFF.md`, 2026-12-13)

### Why

The desktop client had not mounted its FUSE folder for weeks. Logs from 2026-11-25 onward showed
`DllNotFoundException: Unable to load shared library 'fuse3'`; the host carries only the FUSE 3
**runtime** package (`libfuse3.so.3`), while FuseDotNet declares its import as `fuse3`, which .NET
probes as `libfuse3.so` — a name that only the `libfuse3-dev` package provides. The mount never
reached libfuse, which masked a second defect: the argument list put the mountpoint first, so libfuse
treated it as `argv[0]`, found no mountpoint and returned ENOENT.

While diagnosing the client logs, the same session found the production sync outage is **server-side**:
`/health/ready` is 503, 12 modules report `processStatus: Degraded` and `tracks` `WaitingForRestart`
while their own gRPC health is Healthy; the module API proxy refuses anything not `Running`, so every
`/api/v1/<module>/…` path (including the desktop sync tree) returns 503. The supervisor's health and
status-reconcile loops have stopped (`ExecuteAsync` couples them with `Task.WhenAny`/`Task.WhenAll`;
the reconcile loop has no `catch`, and `BackgroundServiceExceptionBehavior.Ignore` keeps the host up).

### What changed (client)

1. **`FuseNativeLibrary`** (`src/Clients/DotNetCloud.Client.Core/Platform/Linux/FuseNativeLibrary.cs`)
   installs a `DllImportResolver` on the FuseDotNet assembly, mapping `fuse3`, `fuse3.so`,
   `libfuse3`, `libfuse3.so` and `libfuse3.so.3` to the installed versioned soname (ld cache first,
   then well-known absolute paths). Non-FUSE names return `IntPtr.Zero` so default probing is
   unchanged; if a host already installed a resolver it is left in place.
2. **Mount arguments** (`FuseSyncFilesystem.MountFuse`): native command line order restored —
   `dotnetcloud-sync` as `argv[0]`, mountpoint last; `allow_other` removed (requires
   `user_allow_other` in `/etc/fuse.conf`; the mount is per-user); `fsname` sanitized because an
   account display name can contain commas/control characters.
3. **Honest startup log:** `InitializeAsync` no longer logs "initialized successfully" when the mount
   failed; it warns and points at the mount error.
4. **Tests:** `tests/DotNetCloud.Client.Core.Tests/VirtualFiles/FuseNativeLibraryTests.cs` (+4:
   declared/versioned name matching, unrelated-name rejection, idempotent resolver, versioned-soname
   resolution). `IsFuseLibraryName` made `internal` for the regression test.
5. **Version bump to 0.8.1** (`Directory.Build.props`; Android `ApplicationDisplayVersion` 0.8.01 /
   `ApplicationVersion` 28).

### Verification

- Client.Core **325 pass / 0 fail**; SyncTray **149 pass / 0 fail**; publish 0 warnings.
- Installed per-user at `~/.local/share/dotnetcloud-desktop-client/SyncTray/`; the previous 0.8.0
  bundle was backed up as `SyncTray.bak-0.8.0-20261213-224521`; installed tree matches the publish
  stage (`diff -r`).
- New session log: `Mounting FUSE filesystem at /home/benk/synctray` →
  `FUSE filesystem initialized (protocol 7.39)` → `FuseSyncFilesystem initialized successfully`.
- `findmnt`/`/proc/mounts`: `dotnetcloud-Ben-Kimball---cloud.dotnetcloud.net` mounted at
  `/home/benk/synctray` (`fuse`, `rw`, `default_permissions`); the directory lists files.
- The only remaining client error is the server's 503 on `GET api/v1/files/sync/tree` (server
  handoff above).

### Gotchas worth keeping

- FuseDotNet's `Mount` takes the **native** command line: `argv[0]` first, mountpoint **last**;
  a mountpoint-first list fails with ENOENT, not a parse error.
- Distributions ship `libfuse3.so.3` in `libfuse3-3`; `libfuse3.so` exists only with `libfuse3-dev`.
  A resolver mapping to the soname avoids requiring the development package.
- The audit's `EncryptedFileTokenStore` uses a random per-install key (`.token-key`); a token written
  by a pre-audit build (machine-derived key) cannot be decrypted and is discarded — the user signs in
  once after upgrading (observed here as `AuthenticationTagMismatchException` + `No tokens found`).

---

## Archived: Server agent (`cloud.kimball.home`) — installed the slimmer repackaged optional modules (2026-11-30)

**Status:** installed ✅ · verified ✅ · packaging only (no core deploy, no source change) · docs updated, commit pending operator approval
**Branch:** `chore/slimmer-module-packages` · **From:** the handoff written by the client agent on `monolith` · **Target:** production (`https://cloud.dotnetcloud.net/`) · **Client impact:** none

### Why

Six recycled store versions re-cut from the same sources, with the package no longer carrying (a) the
pre-compressed `.br`/`.gz` copies of the framed Blazor WASM bundle (the module host serves `wwwroot`
with `UseStaticFiles`, which never requests them) or (b) the platform's server-only dependencies in the
browser restore graph (EF Core and providers, ASP.NET Identity, OpenIddict, BouncyCastle, PKCS; 77
assemblies). Behaviour unchanged — an upgrade, not a fix. The brief asked for six modules;
`dotnetcloud.example` was excluded by the moderator ("do not want example installed on prod"), and it
was not present on prod anyway.

### Pre-flight (read-only)

| Check | Result |
| --- | --- |
| install layout | source deploy — `.last-deploy-commit` `4f0dbe9e`, `VERSION` `sdk-v0.7.5` |
| module inventory | 15 modules; `ai` 2.0.3 (Store), `bookmarks` 1.2.0 (Bundled), `email` 1.2.0 (Bundled), `photos` 2.1.0 (Store), `tracks` 2.0.0 (Bundled); **no `dotnetcloud.example` binary dir** |
| store | `indexUrl` = `https://modules.dotnetcloud.net/index/v1/index.json`; live catalogue offered `ai` 2.0.4, `bookmarks` 1.2.2, `email` 1.2.2, `photos` 2.1.1, `tracks` 2.0.2 |
| health baseline | `Healthy — 14 module(s) — all healthy` |
| binary sizes | `ai` 84M, `bookmarks` 147M, `email` 157M, `photos` 87M, `tracks` 164M |

Note: the brief's “Installed” column read 1.2.1 / 1.2.1 / 2.0.1 for bookmarks / email / tracks; prod
actually ran 1.2.0 / 1.2.0 / 2.0.0. Rollback pins were adjusted to what was really installed.

### What was done

1. **DB backup (manual).** `dotnetcloud backup` still cannot dump (its `sqlcmd` call omits `-C` →
   self-signed cert rejected). `sqlcmd -C "BACKUP DATABASE [DotNetCloud] TO DISK='DotNetCloud-pre-module-repack-20261130.bak'
   WITH FORMAT, INIT, COMPRESSION"` → 111 769 pages, 11.1 s, recorded in `msdb` as 875 MB.
2. **Cache drop + pinned installs.** `rm -rf /var/lib/dotnetcloud/store-cache/index`, then
   `module install <id> --from-store --version <pin> -y` for `ai` 2.0.4, `bookmarks` 1.2.2, `email` 1.2.2,
   `photos` 2.1.1, `tracks` 2.0.2. All five: `Trust tier: Official`, `Signature: store-2027 (trusted)`,
   isolated data store provisioned, exit 0. The script aborted on any non-zero exit — none occurred.

### Verification

- `module list`: `dotnetcloud.ai 2.0.4`, `bookmarks 1.2.2`, `email 1.2.2`, `photos 2.1.1`,
  `tracks 2.0.2` — each `● Enabled  Store  Active`; total still **15** modules, `dotnetcloud.example` absent.
- Journal: `AI module initialized successfully` (17:24:49), `Bookmarks …` (17:25:28), `Email …` (17:25:48),
  `Photos …` (17:25:58), `Tracks module initialized successfully with real-time, cross-module, Chat
  integration, webhook, and automation event handlers` (17:26:23). **Zero** `did not complete
  initialization` / `no service for type`.
- Tracks schema: `Module dotnetcloud.tracks: created 0, skipped 138, still failing 0` +
  `Tracks database schema is up to date`.
- `/health/ready`: `Healthy — 14 module(s) — all healthy` (same count as baseline).
- `/modules/dotnetcloud.{ai,bookmarks,email,photos,tracks}` → `302` each.
- Binary dirs after: `ai` 74M, `bookmarks` 74M, `email` 83M, `photos` 77M, `tracks` 81M (≈250 MB freed).
  `photos` moved least — 2.1.0 was already a slimmer store build.

### Deliberate non-changes

- **`dotnetcloud.example` was not installed** (moderator instruction; it was not on prod).
- No core deploy, no source change, no `deploy.sh` run, no service restart beyond the supervisor's own
  per-module restart.
- Rollback pins are the *actually installed* versions: `ai` 2.0.3, `bookmarks` 1.2.0, `email` 1.2.0,
  `photos` 2.1.0, `tracks` 2.0.0 — all still served by the catalogue (nothing yanked).

### Gotchas worth keeping

- Installs flip `Bundled` → `Store` trust for `bookmarks` / `email` / `tracks`; expected, and the module
  dirs become `root`-owned like the other store installs.
- `photos` and `tracks` are restarted last and report `RestartPending`, then `Stopping`, then the usual
  transient `Unavailable … Cannot assign requested address (localhost:80)` / `… is not initialized` for
  ~30–90 s. Health clears by itself — do not intervene.

---

## Archived: Server agent (`cloud.kimball.home`) — production deploy of the module lifecycle handshake + store install of `dotnetcloud.ai` 2.0.3 / `dotnetcloud.example` 1.1.1 (2026-11-30)

**Status:** deployed ✅ · installed ✅ · verified ✅ · no source change (deploy from `main`) · docs updated, commit pending operator approval
**From:** the handoff written by the client agent on `monolith` · **Target:** production (`https://cloud.dotnetcloud.net/`) · **Client impact:** none

### Why

Production was still running a core built before PR #221 (`b97ad10e`): `rg -a -c 'ModuleLifecycleHandshake' …/DotNetCloud.Core.Server.dll` returned `0`, so neither module could finish `Initialize` (`No service for type 'DotNetCloud.Core.Events.IEventBus'`). The packages were already published and signed; only the core and the installs were missing.

### Pre-flight (read-only)

| Check | Result |
| --- | --- |
| install layout | source deploy — `.last-deploy-commit` present (`fc6da3e7`, 2026-11-25), `VERSION` 0.7.1 |
| handshake in deployed core | **0** → §1 deploy required |
| modules before | `dotnetcloud.ai` 2.0.1 (Bundled), `dotnetcloud.example` 1.0.2 (Store); no init failures in the previous 7 days |
| store | `indexUrl` = `https://modules.dotnetcloud.net/index/v1/index.json`; catalogue offered `ai` 2.0.3 / `example` 1.1.1 |
| health baseline | `Healthy — 15 module(s)` |

### What was done

1. **DB backup.** `dotnetcloud backup` could not dump (its `sqlcmd` invocation omits `-C`, so the self-signed SQL cert is rejected; `--yes` is also not a valid flag in this CLI build). Took the dump manually with `sqlcmd -C`: `BACKUP DATABASE [DotNetCloud] TO DISK = N'DotNetCloud-pre-deploy-20261130.bak' WITH COPY_ONLY, COMPRESSION, INIT` → 121 546 pages, 11.3 s, success. The storage zip backup was skipped deliberately: 94 GB storage vs 63 GB free, and module installs do not touch blobs.
2. **Deployed the core.** `sudo ./scripts/deploy.sh --force --verify` from `main` @ `2cac6601` (contains `b97ad10e`). Full build 255 s, deploy 479 s, **All 10 targets succeeded**, assemblies hash-verified, service restarted. `.last-deploy-commit` = `2cac6601f8ef`, `VERSION` = `0.7.4` (git-describe mismatch vs post-0.7.4 code — expected, left alone).
3. **Verified the handshake landed.** `rg -a -c 'ModuleLifecycleHandshake' DotNetCloud.Core.Server.dll` → **2**.
4. **Installed both packages pinned.** Dropped `/var/lib/dotnetcloud/store-cache/index` (did not exist yet), then `module install … --from-store --version <pin> -y` for both. Trust tier Official, signature `store-2027` (trusted), isolated data store provisioned, SHA-256 matched the catalogue. The supervisor restarted both hosts on its own (`Restarting module dotnetcloud.ai` 23:56:36, `…example` 23:56:47) and the `RestartPending` flag cleared to `● Enabled`.

### Evidence

- `module list`: `dotnetcloud.ai 2.0.3 ● Enabled Store Active 2` / `dotnetcloud.example 1.1.1 ● Enabled Store Active 2`.
- Journal: `Initializing AI module via gRPC: dotnetcloud.ai` → `AI module initialized successfully` (23:56:46); `Example module initialized successfully` (23:56:53) → `Example module started`. Zero matches for `did not complete initialization` / `IEventBus` since the deploy.
- Schema: `Module dotnetcloud.ai: created 0, skipped 7, still failing 0` + `AI database schema is up to date`.
- `/health/ready`: `Healthy — 15 module(s), all healthy` (baseline 15 — neither module was newly installed).
- `/modules/dotnetcloud.ai` and `/modules/dotnetcloud.example` → `302`.
- Transient during convergence: `/health/ready` briefly reported `Unhealthy` with `photos … Cannot assign requested address (localhost:80)` while that module was being restarted; it cleared on its own, and photos answered health checks over its unix socket throughout.

### Gotchas worth keeping

- `sudo dotnetcloud backup --yes` → **`--yes` is not a valid flag** on this CLI build (only `--db-dump` / `--no-db-dump` / `-s` / `-o` / …).
- The CLI's DB dump shells out to `sqlcmd` **without** `-C`, so a self-signed SQL Server cert fails with `certificate verify failed` even though the app's connection string has `TrustServerCertificate=True`.
- `sudo dotnetcloud backup -s https://localhost:5443` fails TLS (the certificate is for the public name); `-s https://cloud.dotnetcloud.net` needs auth (`401`). Use the manual `sqlcmd -C` dump.
- `/health/ready` on `127.0.0.1:5080` returns `400` without a `Host: cloud.dotnetcloud.net` header, and `307` to HTTPS with one — read it as `curl -sSk -H 'Host: cloud.dotnetcloud.net' https://127.0.0.1:5443/health/ready`.
- `deploy.sh` lists the **other** store modules as upgradable (`tracks` 2.0.0→2.0.1, `photos` 2.0.0→2.0.1, `bookmarks` 1.2.0→1.2.1, `email` 1.2.0→1.2.1). Left alone on purpose — this handoff pins `ai` and `example` only.

### Follow-on

None for this item. Four other store modules have catalogue updates available (see the deploy gotcha); installing them is a separate, operator-approved batch.

---

## Archived: Server agent (`mint22`) — store install of `dotnetcloud.ai` 2.0.3 + `dotnetcloud.example` 1.1.1, lifecycle handshake confirmed (2026-11-29)

**Status:** installed ✅ · verified ✅ · dev builds removed ✅ · no code change, nothing to commit
**From:** the handoff written by the client agent on `monolith` · **Target:** `mint22` · **Client impact:** none

### Why

`mint22` was running **unsigned dev builds** of both hosts, standing in for the event-bus fix. The signed store packages existed (`2.0.3` / `1.1.1`, built and published the same day), so the stand-ins had to be replaced by the supported install — otherwise the fix was never delivered through the mechanism customers use, and the next upgrade would silently revert to the broken hosts.

### What was done

1. **Core precondition checked.** `/opt/dotnetcloud/DotNetCloud.Core.Server.dll` (built after PR #221 `b97ad10e`) contains `ModuleLifecycleHandshake`. Without that the hosts cannot be fixed by a package swap at all.
2. **Catalogue cache dropped** — `sudo rm -rf /var/lib/dotnetcloud/store-cache/index`. It was stale (21:28, `ai` 2.0.2 / `example` 1.1.0); afterwards the resolver offered the new versions.
3. **Installed from the store** — `sudo dotnetcloud module install dotnetcloud.ai --from-store -y` then `… dotnetcloud.example --from-store -y`. Both reported *trust tier Official*, *signature `store-2027` (trusted)*, *data store Isolated*, and provisioned an isolated data store. Installed SHA-256 matched the published catalogue exactly (`33f5c8be…555d19` / `02134caa…370d5e`).
4. **Dev-deploy state removed — but not with `--restore`** (see gotcha). `.dev/dotnetcloud.ai` and `.dev/dotnetcloud.example` were deleted, leaving `/opt/dotnetcloud/modules/.dev` empty.

### Evidence

- `module list`: `dotnetcloud.ai` **2.0.3**, `dotnetcloud.example` **1.1.1** — both `Enabled`, `Trust: Store`, sandbox `Active`; all 15 modules `Active`.
- Module processes running from `/opt/dotnetcloud/server/modules/<id>/` (PIDs spawned by the supervisor after the install).
- Journal: `Initializing AI module via gRPC: dotnetcloud.ai` → `AI module initialized successfully`, and `Example module initialized successfully`; **no** `did not complete initialization` / `No service for type 'DotNetCloud.Core.Events.IEventBus'`.
- `/health/ready`: `Healthy — 15 module(s), all healthy`; no `Unhealthy`/`Degraded` entries, no errors in the log since the install.
- `/modules/dotnetcloud.ai` and `/modules/dotnetcloud.example` answer `302` (auth redirect) — the module routes serve rather than `502`/`503`.
- The known cgroup warning (`Cannot apply cgroup limits …`) appeared as usual; it is environmental and pre-existing.

### Gotcha worth keeping — `module dev --restore` reverts a store upgrade

`ModuleDevDeployService.RestoreAsync` moves the **live** module directory to `.dev/<id>/staging/displaced` and promotes `.dev/<id>/previous` into place. It is a rollback to the pre-dev-deploy build, *not* a "clear the dev state" command. On `mint22` that slot held the broken `2.0.2` / `1.1.0`, so running the handoff's step 4 as written would have undone the install it had just performed. Deleting `.dev/<id>` is the safe equivalent: it removes the dev-deploy state **and** the stale payloads. Trade-off: the dev-slot rollback path disappears — use `module install <id> --from-store --version <old>` instead.

### Follow-on

None. The next store upgrade replaces 2.0.3 / 1.1.1 through the normal catalogue flow.

---

## Archived: Client agent (`monolith`) — repack `dotnetcloud.ai` 2.0.3 + `dotnetcloud.example` 1.1.1 with the event-bus fix (2026-11-29)

**Status:** packed ✅ · signed ✅ · published ✅ · verified ✅ · committed + pushed ✅
**Branch:** `release/ai-example-event-bus` (cut from `origin/main` @ `467d9c5c`) · **From:** `monolith` · **Target:** the module store + `mint22` · **Client impact:** none

### Why

`AiModule.InitializeAsync` / `ExampleModule.InitializeAsync` resolve `IEventBus`, which their hosts never registered. Before 0.7.4 this was invisible because hosts answered a constant `Healthy`; once the core drove `Initialize → Start` it became the only reason those two modules were not fully initialised:

```
Module dotnetcloud.ai did not complete initialization: No service for type
'DotNetCloud.Core.Events.IEventBus' has been registered.
```

The code fix was already written on `fix/module-lifecycle-initialize` (`b2360874`); what was missing was the *distribution* of it — the packages had to be rebuilt, signed with `store-2027` (the publisher key every client pins) and published, and that key lives on `monolith`.

### What was done

1. **Branch from `main`, not the tag.** Cherry-picked `b2360874` onto `origin/main` (`467d9c5c`) as `b8fcc30d`. Building from `v0.7.4` would have packed the wrong version numbers: the 2.0.2 / 1.1.0 bumps exist only on `main`.
2. **Version bump** (`9aa1636a`): `src/Modules/AI/manifest.json` 2.0.2 → **2.0.3**, `src/Modules/Example/manifest.json` 1.1.0 → **1.1.1**. The C# `*ModuleManifest` values were deliberately left alone (the packed version comes from `manifest.json`).
3. **Packed and signed** with the platform CLI (`dotnetcloud module pack --rid linux-x64 --rid win-x64 --sign-key <store-2027>`):

   | Package | Entries | Size | SHA-256 |
   | --- | --- | --- | --- |
   | `dotnetcloud.ai-2.0.3.dncpkg` | 732 | 60,726,398 | `33f5c8be1fd44869b037a40299e4756b43d1c4152d5f22ded8a361c2e5555d19` |
   | `dotnetcloud.example-1.1.1.dncpkg` | 706 | 60,219,444 | `02134caa1105000865397f9ad0fe69efd40a7519fb50e2eb2a497176d5370d5e` |

4. **Published.** Catalogue rebuilt and re-signed (`index/v1/index.json` + `.sig`, **6 modules / 17 versions**); packages placed in the store's package root; new release staged, `current` swapped, app pool recycled.

### Evidence

- **Pre-flight parity:** the live catalogue was a strict subset of the rebuild — same 15 versions, **identical `sha256` per version**, plus the two new ones. Nothing was rolled back by publishing.
- **Fix inside the artefact, not just the tree:** both `.dncpkg` archives are zips; `files/linux-x64/<host>.dll` was extracted and checked for `AddInProcessEventBus`.
- **Post-deploy:** `/health/ready` 200; `/index/v1/index.json` 200 with 17 versions and both new versions advertised; both `.dncpkg` URLs 200 `application/octet-stream`; the served `index.json` and `.sig` are **byte-identical** (`615DD4BA…6B9F` / `E60D4C7C…1B7A`) to the locally signed pair; a package downloaded over HTTPS re-verified as *valid and signed by a trusted key*.
- **Store repo:** `validate` → OK (17 packages), `verify-index` → verifies. Committed `94b6da2` (6 files) and pushed.

### Gotchas worth keeping

- `module pack --output` takes a **package file path**, not a directory — `--output artifacts/packages` writes a file named `packages`.
- A re-packed **same-version** nupkg is invisible to the local NuGet cache (`.nuget/packages`, set by `NuGet.config`): delete `dotnetcloud.*/<version>` before rebuilding, or the old nupkg silently wins.
- `module verify` **binds the filename** — a renamed `.dncpkg` fails with `SIGNATURE_INVALID` / `MANIFEST_MISMATCH`. That is the guard working, not a broken package.
- The modules site is the `DotNetCloud.ModuleStore.Web` **app**, not the static site; deploy with `scripts/deploy-app.ps1`, and package bytes are not part of a release (they live in the store's `data\packages`).
- `store-cache` (the catalogue cache) belongs to the **core**, not to the store host.

### Follow-on

`mint22` must replace its unsigned dev builds with these packages — that is the active handoff in `CLIENT_SERVER_MEDIATION_HANDOFF.md`.

---

## Archived: Server agent (`mint22`) — security audit remediation, batch 2: HLS regression test + background-work refactors — deployed, not committed (2026-10-25)

**Status:** implemented ✅ · tested ✅ · deployed + live-verified ✅ · **not committed** (awaiting operator approval)
**Branch:** `fix/security-followups` (cut from `fix/security-p0` @ `9319c808`) · **From:** `mint22` · **Target:** server only · **Client impact:** none

### Why this batch

Batch 1 left three things undone: one P0 finding whose fix had no test (`authz.video.hls-segment.no-video-entitlement`), and the two background-work refactors it explicitly deferred — notify-class jobs that fabricated `CallerType.System` inside a module, and email sync where the module acted for a user on its own timer. Both refactors share one root cause: a module deciding, on its own initiative, whose identity an operation runs as.

### 1 — Video HLS regression test (P0 finding now proven)

`tests/DotNetCloud.Modules.Video.Tests/VideoControllerHlsAuthorizationTests.cs` — the first controller harness in `Video.Tests` (a minimal 12-dependency constructor helper; only the services the route reaches are supplied).

| Case | Expected |
| --- | --- |
| Foreign user's valid stream token for the owner's video | 404, HLS job never consulted |
| Foreign user's session cookie | 404, HLS job never consulted |
| Same, via the catch-all `{*filename}` fallback route | 404, HLS job never consulted |
| Token minted for a different video | 403 |
| Unknown video | 404 |
| Owner's stream token / owner's cookie | playlist / segment served, job marked live |

Each denial case also seeds a **live HLS job with real files on disk**, so a regressed implementation returns `PhysicalFileResult` (a data leak) rather than accidentally passing. Mutation-checked: removing the `GetVideoForStreamingAsync` gate makes exactly those three cases fail. The `Times.Never` on `GetActiveHlsJob` pins the ordering that was the actual defect.

### 2 — Notify-class jobs moved into the core

- **`PublishEvent` is real.** `ModuleEventInbox` (Core.Server) is a whitelist: only `ReminderTriggeredEvent` and `ShareExpiringEvent` are module-publishable today. The caller is taken from the authenticated module transport (`context.UserState["CallerContext"]`), never from the payload; `ReminderTriggeredEvent.SourceModuleId` is stamped with the verified module id; payloads are capped at 64 KiB; a user-scoped caller is rejected; a missing caller context fails closed. `PublishEventRequest.caller` was **removed** (field 1 reserved) so there is nothing left to fabricate.
- **Module side:** `IPlatformEventPublisher` (Core SDK) + `PlatformEventPublisher` (Core.Grpc, registered with `AddPlatformEventPublisher()` in the Calendar and Files hosts). Deliberately **no caller parameter** — identity comes from the transport. Failures throw `PlatformEventPublishException` instead of being swallowed, because "published nothing" must not be recorded as "notified".
- **Calendar:** `ReminderDispatchService` raises `ReminderTriggeredEvent` only. Deleted: the `new CallerContext(Guid.Empty, [], CallerType.System)` fabrication, `CalendarReminderTriggeredEvent` (record + manifest entries in both `CalendarModuleManifest` and `manifest.json`), `CalendarReminderEventHandler`, `CalendarReminderEventSubscriber`, and the `CalendarReminder` SignalR broadcast nothing subscribed to. Delivery is now the core's: in-app record, `notification.created` realtime (which the Blazor circuit *does* listen for), push/email channels.
- **Reminder wording preserved** as requested: `NotificationProducer.FormatReminderMessage` reproduces the calendar module's "Starts in N minutes" / "Starting now", rounded rather than truncated so a scan-boundary delivery reads "15 minutes" and not "14".
- **Files share expiry:** raises `ShareExpiringEvent` through the publisher; `ExpiryNotificationSentAt` is set **only** for shares the core accepted, so a failure retries next cycle. `CallerContext.CreateSystemContext()` removed.
- **Regression found by the first deploy:** Photos/Music/Video call `AddFilesServices`, so all four hosts were mounting `ShareExpiryNotificationService`. Harmless while the publish was inert; with real delivery it meant up to four deliveries per expiring share plus a DI failure per cycle (`No service for type 'IPlatformEventPublisher'`). Fixed by registering the sweep in the Files host alone via `AddShareExpiryNotifications()`; confirmed live — 0 DI errors, cycles in `dotnetcloud.files` only.

### 3 — Email sync via a core-verified core→module invocation

- **Module (`Email.Data`):** `EmailSyncBackgroundService` (self-scheduling, swept every enabled account) replaced by `EmailSyncService` — **not** a hosted service, **no timer**. `SyncAccountAsync(accountId, userId)` resolves the account with `a.OwnerId == userId && !a.IsDeleted` and returns `false` otherwise. `ListSyncCandidatesAsync(minAge)` reports due accounts (last sync approximated by `UpdatedAt`, which a successful sync always refreshes).
- **Proto:** added `ListSyncCandidates`; `TriggerSync` now documented as core-invoked-for-a-named-user.
- **`EmailGrpcService`:** `TriggerSync` refuses a call with no core-signed assertion (`PermissionDenied`), refuses a payload whose `user_id` differs from the asserted user, and syncs only the asserted user. `ListSyncCandidates` maps the module's view.
- **`IModuleUserAssertionAccessor` (Core.Grpc):** lets a module resolve "the user the core is acting for" by **re-verifying** the ambient assertion against the published public key (imported once per process), instead of trusting a payload. Registered with `AddModuleUserAssertionAccessor()`.
- **Core (`EmailSyncScheduler`):** every 5 min (45 s startup delay) → list candidates → for each, `ICallerIdentityResolver` must confirm the user exists and is active (an unknown/disabled user is never vouched for) → mint `Mint(userId, "dotnetcloud.email", op: "email.sync")` → `TriggerSync` with the assertion header over `ModuleEndpointProvider.GetChannel(...)` (never a raw channel, never disposed). Per-account failure isolation; RPC failures logged at Debug so a module that is not up yet is not an error.
- **Manual REST sync** now passes the authenticated caller and 404s for an account the caller does not own — closing `email.sync.account-idor-missing-ownership-check`.
- IMAP/SMTP/Gmail logic was **not** moved; the core only decides who a sync runs as and when it starts.

### Verification

- `dotnet build DotNetCloud.CI.slnf -c Release` — 0 errors (2 pre-existing `DbInitializerTests` CS8602 warnings).
- `dotnet test DotNetCloud.CI.slnf --no-build -c Release --settings .runsettings` — **22/22 assemblies green**, 0 failures, 2 pre-existing skips. 33 new tests: 7 video HLS, 9 `ModuleEventInboxTests`, 7 `EmailSyncSchedulerTests`, 5 `EmailGrpcServiceSyncTests`, 5 `EmailSyncServiceTests`, plus reminder-wording/publish-failure cases and the rewritten Calendar/Files background suites.
- Deploy 1: 15/15 targets, `/health/ready` 14/14 — surfaced the duplicate-sweep regression. Deploy 2 (after the fix): 15/15, **14/14 healthy**, 0 DI errors, share-expiry cycles in `dotnetcloud.files` only.
- Deploy 3 (after the contacts fix below): 15/15, **14/14 healthy**, `GET /api/v1/contacts` → 401 (reachable) instead of 503, 0 disposed-channel errors.
- Live end-to-end: `ListSyncCandidates` answered `200` over the authenticated core→module channel (1.8 s). A seeded due reminder produced `PublishEvent: ReminderTriggeredEvent … published on the core event bus` → `Reminder dispatched …` → a `public."Notifications"` row `Reminder | High | dotnetcloud.calendar | "Starts in 10 minutes" | /calendar?eventId=…` with `ReminderLogs.Success = true`; all seeded rows deleted afterwards.
- Deploy note: `sudo ./scripts/deploy.sh --force --verify` must be run bare — a captured/truncated run was terminated mid-publish and left four hosts on the previous build (recovered by re-running).

### Found live during verification and fixed in this batch

- **Contacts 503.** `ContactsGrpcApiClient` is registered **scoped** yet disposed the channel it got from `IModuleGrpcChannelProvider` — a channel the manager owns and shares. The first scope to end killed it process-wide; opening the Contacts page (`ContactsPage.OnInitializedAsync` → circuit closed) was enough. From then on every call *and* the supervisor's health probe failed with `Cannot access a disposed object. Object name: 'Grpc.Net.Client.GrpcChannel'`, so `/health/ready` reported contacts unhealthy and the page returned 503 until a restart. `Dispose()` is now a documented no-op; `ContactsGrpcApiClientTests` (2 cases) forces the lazy channel, disposes, then probes it and requires `RpcException(Unavailable)` — restoring the old body reproduces the exact production stack. Third instance of this bug class (batch 1 fixed three Files clients).
- **Dead unauthenticated channel factories.** `AdminController` / `AdminSystemController` each carried an unreferenced private `CreateGrpcChannel(endpoint)` building a raw `GrpcChannel.ForAddress`. Both controllers already route through `IModuleGrpcChannelProvider`; the helpers were leftovers. Deleted rather than left as a trap. (Correction to an earlier claim: the admin System page was **not** broken.)

### Known gap recorded, not fixed
`ReminderTriggeredEvent` carries no `ReminderMethod`, so an "email only" reminder still raises an in-app notification (the core fans out to every configured channel). Tracked as ☐ under "Notification Routing" in `docs/IMPLEMENTATION_CHECKLIST.md` and in the `ReminderTriggeredEvent` doc comment. This was already true before the refactor — not a regression.

### Operator actions still open

- Rotate the exposed TMDB key at the provider (carried over from batch 1).

---

## Archived: Server agent (`mint22`) — security audit remediation, batch 1 (P0 workstreams 1–3) — implemented, not yet committed (2026-10-25)

**Status:** implemented ✅ · **not committed** (awaiting operator approval) · one finding short of fully proven
**Branch:** `fix/security-p0` (cut from `fix/security-audit` @ `ca494c43`) · **From:** `mint22` · **Target:** server only
**Source plan:** `docs/SECURITY_AUDIT_REMEDIATION_PLAN.md` (workstreams 1–3, P0)

### Verification

- `dotnet build DotNetCloud.CI.slnf -c Release` — **0 errors, 0 warnings**.
- `dotnet test DotNetCloud.CI.slnf --no-build -c Release --settings .runsettings` — **22 test projects, 0 failures**.
- One intermittent `Core.Server.Tests` failure (1 of 888) observed during a single full-solution run and **not reproduced** across four subsequent runs. Recorded as un-reproduced, not as fixed.

### Per-fingerprint result

| Fingerprint | Result | Proof |
| --- | --- | --- |
| `grpc/core-capabilities/self-asserted-module-id` | **done** | `ModuleTransportAuthenticationTests.Authenticate_MissingModuleId_ThrowsUnauthenticated` (plus missing-secret, foreign-secret, revoked-secret and the valid path) |
| `grpc/module-hosts/request-user-id-without-peer-auth` | **done** (design substituted, see deviations) | `FilesGrpcIsolationIntegrationTests.GetNode_WithoutModuleCredential_IsRejected` — real host pipeline, no credential → `Unauthenticated` |
| `core-auth:account-state-transition-no-token-revocation` | **done** | `UserManagementServiceTests.WhenUserExistsThenDeleteUserReturnsTrue`, `WhenUserExistsThenDisableUserReturnsTrueAndSetsInactive`, `WhenUserExistsThenAdminResetPasswordReturnsTrue` (each asserts the invalidator is invoked exactly once) |
| `core-session:disabled-account-form-login` | **done** | `AuthSessionControllerTests.LoginAsync_InactiveAccount_DoesNotReachCredentialCheck`, `LoginAsync_UnknownAccount_DoesNotReachCredentialCheck` |
| `core-session:login-form-csrf` | **done** | `AuthSessionCsrfIntegrationTests.LoginWithoutAntiforgeryToken_ReturnsBadRequestAndSetsNoCookie`, `LogoutWithoutAntiforgeryToken_ReturnsBadRequest`, `Login_WithTokenFromRenderedForm_ReachesCredentialCheck` |
| `files-chunked-upload-missing-target-write-authorization` | **done** | `ChunkedUploadServiceTests.InitiateUploadAsync_CallerWithoutWritePermission_ThrowsForbiddenAndCreatesNoSession` |
| `files-admin-shared-folder-group-grant-fail-open` | **done** | `FileServiceTests.ListChildrenAsync_DotNetCloudRoot_WithNoGroupMembership_HidesAdminSharedFolders` |
| `files-chunk-storage-quota-bypass` | **done** | `ChunkedUploadServiceTests.InitiateUploadAsync_DeclaredChunkSizesDoNotSumToTotalSize_ThrowsValidationException` (plus count-mismatch, oversized-chunk and chunk-larger-than-file cases) |
| `email.attachment.storage-key-path-traversal` | **done** | `FileSystemAttachmentStorageTests.OpenReadAsync_KeyThatIsNotAContentHash_ReturnsNull` (plus the GetSize/Delete/GetCreationTime variants and a valid-key round trip) |
| `authz.video.hls-segment.no-video-entitlement` | **code done, NOT proven** | No controller test exists in `Video.Tests`; the regression test is outstanding. Do **not** mark this closed until it exists. |
| `secret-disclosure/tmdb-api-key-committed-installer` | **code done, operator action outstanding** | `scripts/check-third-party-keys.sh` runs in CI; the operator must still rotate the exposed key at the provider — it remains in git history. |

### Deviations from the plan (all deliberate)

1. **WS1b identity model.** The plan allowed "compare `request.UserId` with the authenticated principal" or "remove `user_id` from the contract". Neither was adopted verbatim. User identity now travels only as a **core-signed ECDSA P-256 assertion** (`caller-user-assertion`), minted at the module HTTP proxy, verified by the core against the calling module id and a ≤60 s expiry, with roles re-read from the identity store. `user_id` was **not** removed from the module protos: once the core→module channel is credential-authenticated only the core can name a user, so the reservation would have been churn without a security gain. This was an explicit operator decision (third-party modules are on the roadmap).
2. **WS3b gained an unplanned RPC.** Failing closed alone would have hidden every group-granted admin shared folder, because `GrpcGroupDirectory.GetGroupsForUserAsync` was a stub and no capability existed to resolve group membership. A `GetGroupsForUser` RPC was added to `module_capabilities.proto`, implemented in `CoreCapabilitiesServiceImpl`, and wired into the Files host.
3. **WS2c needed an app-local filter.** `[ValidateAntiForgeryToken]` resolves `ValidateAntiforgeryTokenAuthorizationFilter` from MVC view-features, which `AddControllers()` never registers — it produced a **409 `INVALID_OPERATION`** on every form post. Replaced with `RequireAntiforgeryToken` / `AntiforgeryValidationFilter`, which depends only on `IAntiforgery`.

### Regressions this batch caused and fixed (found by review, not by tests)

- **WS1a would have broken client uploads.** `FilesUploadStreamService` shares the core gRPC endpoint with the module services, so the new credential requirement applied to desktop/mobile clients that authenticate with a bearer token. `AuthenticationInterceptor` now splits by service: `/dotnetcloud.files.FilesService/` requires an authenticated principal; everything else requires a module credential.
- **WS1b would have broken three core clients.** `FilesUploadStreamService`, `FilesGrpcApiClient` and `FilesModuleSearchClient` each built raw channels to the Files host. All three now go through `IModuleGrpcChannelProvider` (a new public abstraction over `GrpcChannelManager`) and no longer dispose a shared channel.
- **`GrpcGroupDirectory` sent unauthenticated call options**, which WS1a would have rejected, silently breaking group validation on the Files host.

### Pre-existing defect found (not fixed here)

`Email.Host` calls the Files module's gRPC directly using `FilesGrpc:Address`, which is **configured nowhere** and defaults to `http://localhost:5004` — it cannot reach the supervisor-assigned port, so `AttachFromFilesModule` was already non-functional. It also violates the no-direct-module-calls rule. It needs the core-as-broker fix (P1/architecture), not a credential bypass.

### Deploy implications

- All module hosts must ship together with the core (`DOTNETCLOUD_MODULE_SECRET` / `DOTNETCLOUD_ASSERTION_PUBLIC_KEY` are issued at spawn). A core-only deploy against older module binaries will reject every capability call.
- The antiforgery cookie is `SecurePolicy.Always`; any TLS terminator must forward `X-Forwarded-Proto` or every login form post fails validation.
- New restricted/privileged capabilities must be declared in the module manifest, or calls are denied at `CapabilityGrantInterceptor`.

### Not in this batch

Workstreams 4–9 (per-resource predicate sweep, realtime hubs, search ACLs, SSRF fetchers, installer/release integrity, validate-then-fix leads), the client-side sync path escape, and the two background-work refactors (notify-class jobs into the core; email sync via an authenticated core→module invocation).

---

## Archived: Client agent (`monolith`) — Android on-device re-verification of WOPI items 4 & 5 (2026-10-11)

**Status:** completed ✅ — both client-side confirmations (items 4 and 5) verified on device; nothing outstanding client-side.
**Branch:** `feature/android-sync` (@ `b9bb94b8`) · **From:** `monolith` (Windows 11, Android MAUI client only) · **Device:** `R5CWC356B2K` / SM-S928U · **Target:** `https://cloud.dotnetcloud.net` (v0.6.13)
**Source plan:** `docs/ANDROID_COLLABORA_EDIT_PLAN.md` §11.2

### Why

The server agent's fix pass for the five WOPI findings left exactly two client-side confirmations: (4) the `_DotNetCloud → Shared With Me` folder should now list direct user shares, and (5) a byte-identical save should no longer grow the version counter.

### What was done

- Rebuilt the Android client from the branch (`dotnet publish -f net10.0-android -c Debug -p:RuntimeIdentifier=android-arm64`) and re-installed it with `adb install -r` **before** verifying, because the APK on the device (2026-10-10 23:39) predated the Android commit (2026-10-11 00:17). `deploy-android.ps1` reported 0 warnings / 0 errors.
- **Item 4 (✅):** Files tab → `_DotNetCloud` → `Shared With Me` listed **`ShareTest.docx`** (5.5 KB) and **`Test.docx`** (previously the folder was empty). Tapping `ShareTest.docx` opened the in-app Collabora editor with Collabora's own **Read-only** badge; the WebView URL's token decodes to `{"UserId":"587d777a-…","FileId":"01a0d909-…","CanWrite":false,"ExpiresAt":"2026-10-11T14:23:43Z"}` and header-less `CheckFileInfo` returns `"UserCanWrite":false`, `"SupportsUpdate":false`, `Size 5617`, `Version 6_639259448720853437`.
- **Item 5 (✅):** `Test.docx` (`Documents`, `b55ba0f8-37c3-4ba3-bfc5-466880e08840`) baseline `22_639272959505314067` / `Size 5546`. (a) Open + close **with no edits** → identical value (no `PutFile` at all). (b) A **byte-identical `PutFile`** posted with the app session's own token → HTTP `200`, returned `lastModifiedTime 2026-10-11T06:37:06.2413743Z`, and the counter stayed `23` while the ticks advanced (`23_639272971449389805` → `23_639272974262413743`) with `Size 5570` and manifest hash `ce1452ab…` unchanged — only `UpdatedAt` refreshed. (c) A **real** edit typed in the editor ("Android-edit-2026-10-11- test") → `22` → `23`, `Size 5546` → `5570`, new manifest hash, and the reopened document displayed the added line. (d) A further no-edit open/close cycle changed nothing.
- Kept the WOPI version observation client-side by reading `CheckFileInfo.Version` with the token the app's own editor session minted (WebView DevTools socket via `adb forward tcp:9222 localabstract:webview_devtools_remote_<pid>` → `GET http://localhost:9222/json/list`).
- Test hygiene: screenshots taken into `/sdcard` were picked up by the app's media auto-upload and pushed to `AutoUpload/2026/10`; switched screenshots to `/data/local/tmp`, deleted the uploaded copy (`AutoUpload/2026/10` back to 75 items) and the `/sdcard` leftovers.

### Observations (not defects, no code change)

- `CheckFileInfo.SHA256` is the chunk **manifest** hash (`ContentHasher.ComputeManifestHash`), not a raw file digest — it must not be compared against the SHA-256 of downloaded bytes; compare `Version` / `Size`.
- Entering the read-only `Shared With Me` folder **through the tree** does not set the app's read-only location flag, so New Document / New folder / Upload remain visible there (the pinned entry hides them); the server still refuses the writes. Recorded as an observation only.

### Verification

| Check | Evidence |
| --- | --- |
| Build/install | `deploy-android.ps1 -DeviceSerial R5CWC356B2K -Configuration Debug` → 0 warnings / 0 errors, APK installed over the existing debug build with app data preserved, app launched |
| Item 4 | `_DotNetCloud → Shared With Me` listed `ShareTest.docx` + `Test.docx`; editor opened with the **Read-only** badge; token `CanWrite:false`; `CheckFileInfo.UserCanWrite:false` |
| Item 5 | identical `PutFile` → `200`, counter `23` → `23`, ticks advanced, size/hash unchanged; real edit → `22` → `23`, `Size 5546` → `5570`; no-edit open/close → no change |
| Session release | `DELETE /api/v1/wopi/token/{fileId}` → `204` on every editor close |
| Side-effect cleanup | cloud `AutoUpload/2026/10` 76 → 75 items; `/sdcard` + `/data/local/tmp` screenshot leftovers removed; `adb forward` removed |

---

## Archived: Server agent (`cloud.kimball.home`) — WOPI findings from the Android Collabora verification (2026-10-11)

**Status:** completed ✅ + deployed + live-verified on `cloud.kimball.home` (deploy **15/15**, `/health/ready` Healthy **14/14**, version **0.6.13**; Files tests **967 pass / 0 fail**; `DotNetCloud.CI.slnf` Release build 0 warnings).
**Branch:** `feature/android-sync` · **From:** `cloud.kimball.home` (server agent) · **Target:** `cloud.dotnetcloud.net`
**Raised by:** the client agent (`monolith`) while verifying the Android Collabora editor plan on device (`R5CWC356B2K`) — `docs/ANDROID_COLLABORA_EDIT_PLAN.md` §11.2 / §5.5.1.

### Why

The five findings surfaced as the Android Collabora editor plan was verified against production. Three were
diagnostic questions (a flapping `404`, a 1-byte `Size` vs `contents` delta, the concurrency-cap semantics),
one was a real server gap (the `_DotNetCloud → Shared With Me` folder not listing direct user shares), and one
was a policy question (version churn on identical saves).

### What changed (implementation)

- **Item 1 — diagnostic.** Root cause confirmed from the module-host log + YARP proxy log: every `404` was
  `GET /api/v1/wopi/files/=<token>` — the access token placed in the `{fileId}` path segment. The route is
  constrained to `{fileId:guid}`, so no endpoint matched and ASP.NET returned an empty-body `404` with no
  application code running (hence no `WopiController` log line). **Not a server fault.** Also removed leftover
  `Console.Error.WriteLine` debug spam from `WopiController` and `WopiTokenService` (it logged at `ERR`/`STDERR`).
- **Item 2 — diagnostic.** `CheckFileInfo.Size` is `FileNode.Size`; `GetFile` streams the latest `FileVersion`.
  Both are written in the same `SaveChanges`, so they agree at any point in time. The observed `5545` vs `5546`
  spanned a concurrent close-flush save (`v20` 5545 → `v21` 5546). No code change.
- **Item 3 — decision + test.** The cap stays **global** and keyed on `(fileId, userId)` (a Collabora resource
  guard, matching `docs/admin/COLLABORA.md`), not per-document. Documented in `WOPI.md` / `COLLABORA.md`; new
  controller test `CheckFileInfo_AtConcurrencyCapacity_Returns503`.
- **Item 4 — fix.** `FileService` now builds the Shared-With-Me folder from a new
  `ListSharedWithMeFileNodesAsync` (team/group mounted access ∪ direct `ShareType.User` shares, de-duplicated by
  node id). Used by the folder, the Files module folder, and the child count, so the tree matches the sidebar.
- **Item 5 — fix (operator-chosen).** `WopiService.PutFileAsync` short-circuits when the computed manifest hash
  equals `node.ContentHash`: no `FileVersion`, counter/size/hash untouched, no change events, chunk storage
  skipped, and only `UpdatedAt` refreshed (so the returned `LastModifiedTime` still advances).

### Contract

- `GET /api/v1/wopi/files/{fileId}`: malformed path segment (not a GUID) → `404` empty; missing/invalid token →
  `401`; valid token + resolved node/permission → `200`; proof mismatch → `401`; cap reached → `503`.
- `PutFile` with unchanged content → `200` with a fresh `LastModifiedTime`, **no** new version.
- `MaxConcurrentSessions` counts every active `(file,user)` session instance-wide.

### Verification

| Check | Evidence |
| --- | --- |
| Deploy | `deploy.sh --force --verify` → **15/15 targets**, all assemblies hash-verified, elapsed 421 s, v0.6.13 |
| `/health/ready` | **Healthy** — 14/14 modules + database |
| Deployed symbols | `ListSharedWithMeFileNodesAsync` / `ListDirectUserShareNodesAsync` present in the deployed `DotNetCloud.Modules.Files.Data.dll`; no `[WOPI]` debug literals in the deployed `dotnetcloud.files.dll`; zero new `[WOPI]` STDERR lines |
| Item 1 live | valid token → **200**; bogus token on a valid route → **401**; malformed `files/=<token>` → **404** |
| Item 2 live | `CheckFileInfo.Size` **5546** == contents **5546** bytes |
| Item 4 data | `ShareTest.docx` owned by another user, direct `ShareType.User` share to the caller, not deleted |
| Item 5 live | re-POSTing the file's own bytes → **200**, log `content unchanged (v22, 5546 bytes, hash b6e784d2…); skipped new version.`, DB still **8 versions (max 22)** |
| Tests / build | Files.Tests **967 pass / 0 fail**; `DotNetCloud.CI.slnf` Release build **0 warnings** |

### Deliberate non-changes

- No Android client change (the client half is the `monolith` agent's; items 1–3 need none).
- No version-number bump.
- The global session cap was **kept** rather than re-keyed per file; the live 20-session load test was not run
  (it would hold real slots for 8 h 30 m on production).

### Pending (`monolith`) — NOT yet done

- On-device verification of **item 4** (`_DotNetCloud → Shared With Me` lists `ShareTest.docx`, opens view-only)
  and **item 5** (an unchanged save does not advance the version counter). Tracked as the 🔄 Active Handoff —
  Client in `CLIENT_SERVER_MEDIATION_HANDOFF.md`.

---

## Archived: Client agent (`monolith`) — Android: Collabora Online document editing in the Files tab, verified on-device (2026-10-11)

**Status:** completed ✅ on the client side — implemented, unit-tested and verified on the phone against production Collabora. **Awaiting the operator's commit approval** (nothing pushed yet). The five server-side findings from the same verification are an **active handoff** for `cloud.kimball.home` (see `CLIENT_SERVER_MEDIATION_HANDOFF.md` → *Active Handoff — Server: five WOPI findings…*), so this branch's own work is complete while those items stay open on the server side.
**Branch:** `feature/android-sync` · **Phone:** `R5CWC356B2K` (SM-S928U) · **Target:** `cloud.dotnetcloud.net` (Collabora 26.04.5.1)
**Plan:** `docs/ANDROID_COLLABORA_EDIT_PLAN.md` (decisions, design, §11.2 results) · **Tracking:** `docs/IMPLEMENTATION_CHECKLIST.md`, `docs/MASTER_PROJECT_PLAN.md`

### Why

The operator asked for office documents to be editable from the Android app's Files tab. Collabora/WOPI already powered the Blazor web UI, but the app had no way to reach it: the Blazor shell needs the Identity **cookie**, which the app never has (it authenticates by OIDC PKCE in the system browser and keeps bearer tokens in the Keystore). The WOPI token endpoint already accepts the bearer and returns a **self-authenticating** `editorUrl`, so loading that URL top-level in a WebView needs no cookie and no second login. Saves go straight to the server through Collabora's `PutFile` — no local copy, nothing mirrored to the device (Android has no server→device sync at all).

### What landed (`DotNetCloud.Client.Android`)

- `Files/IWopiRestClient.cs` + `Files/HttpWopiRestClient.cs` — discovery, token mint, session `DELETE`, envelope-**and**-raw tolerant, on the shared `AuthenticatedHttpClientHandler`; discovery failures degrade to `WopiDiscovery.Unavailable` instead of throwing.
- `Files/WopiDtos.cs` — `WopiDiscovery` / `WopiEditorSession` (`AccessTokenTtl` is Unix **milliseconds**).
- `Services/CollaboraEditability.cs` — pure, Android-free: `IsEditable` (discovery extension **and** not a native-editor type), `CreatableExtensions` (preferred `docx|xlsx|pptx|odt|ods|odp` order), `MimeTypeFor`.
- `ViewModels/DocumentEditorViewModel.cs` + `Views/DocumentEditorPage.xaml(.cs)` — token mint, "Opening…" overlay, error overlay with Retry / Open-in-browser, idempotent session end on disappear.
- `Platforms/Android/EditorWebViewClient.cs` — surfaces main-frame `onReceivedHttpError` (MAUI's client only reports transport failures), installed **immediately before** the editor URL is assigned.
- `ViewModels/FileBrowserViewModel.cs` + `Views/FileBrowserPage.xaml` — tap-to-edit branch, **New Document** button (discovery-gated), pinned **Shared With Me** entry with a "view only" chip, and a shares tree that hides create/upload and disables swipe-to-delete.
- `Files/IFileRestClient.cs` + `HttpFileRestClient.cs` — `CreateDocumentAsync` (zero-byte via the chunked-upload pipeline) and `GetSharedWithMeAsync` (raw array response).

### Result

| Check | Evidence |
| --- | --- |
| Office document opens in-app | `Test.docx` rendered in the embedded WebView with its saved content; `POST /api/v1/wopi/token/{id}` → editor URL → `/browser/22ce52fb51/cool.html` — no cookie, no second login |
| **Edit starts behind the pencil** | mobile Collabora opens in a read-only-ish state; tapping the pencil FAB enters edit mode (caret, keyboard, formatting bars). *This is why injected keystrokes appear to be ignored.* |
| Save creates a real `FileVersion` | `CheckFileInfo.Version` = `{CurrentVersion}_{UpdatedAt.Ticks}`: `18_639272886867172411` / `Size 5529` / `SHA256 dd0d41be…` → after typing "Saved via Android app" and saving → `20_…` / `Size 5545` / `SHA256 54569eca…`; reopened and the text was there |
| Each save adds a version | a byte-identical `PutFile` advanced the counter with an unchanged content hash; the editor's close-flush adds one more (hence 18 → 20 for one edit + close) |
| Read-only share opens view-only | `ShareTest.docx` (via the new Shared With Me entry) showed Collabora's own **Read-only** badge and its minted token decoded to `{"…","CanWrite":false,…}` |
| Session released on close | `DELETE /api/v1/wopi/token/{id}` on close (and on page disappear) |
| New Document + collision | action sheet listed the preferred work formats first then the remaining Collabora types; two default-named creates produced `Untitled.docx` then **`Untitled (1).docx`**, each `upload/initiate` → `upload/{id}/complete` → `wopi/token/{id}`; both test files deleted afterwards |
| HTTP error no longer dead-ends | driving the WebView to a URL returning **404** produced the app's **own** overlay ("The document could not be found on the server." + Retry / Open-in-browser) instead of Chromium's raw error page; **Retry** re-minted and reloaded |
| Non-office files unchanged | a `.epub` still uses download-and-open |
| Build / tests | arm64 Debug **0 warnings / 0 errors**; `DotNetCloud.Client.Android.Tests` **551 pass / 0 fail / 1 skip**; new: `CollaboraEditabilityTests` (13), `HttpWopiRestClientTests` (10), `HttpFileRestClientSharedWithMeTests` (6), `DocumentEditorViewModelTests` (8) |

### Gotchas worth keeping (all cost real time here)

1. **MAUI replaces the WebView client after `HandlerChanged`** — `MapWebViewClient` runs with the handler's mappers and wiped a client installed in `HandlerChanged`. Install it immediately **before** assigning `Source`.
2. **Chromium reports the error *document's* load as success** — an HTTP error needs `onReceivedHttpError` **and** a "failure is sticky" guard, or the trailing `Navigated(Success)` clears the error instantly.
3. **`SwipeView.IsEnabled = false` disables the whole row** (Android's disabled alpha greys the text *and* swallows the tap) — guard the `SwipeItem` instead.
4. **Shell cannot convert `Guid` query values** — pass `NodeId`/`Name` as strings (existing app convention).
5. **The server's `_DotNetCloud → Shared With Me` folder does not list direct user shares** (team/group mounted access only; the Files module host doesn't register `ISharedWithMeModuleRegistry`) — **in both clients**. The app works around it with a pinned entry that lists `GET /api/v1/files/shared-with-me`; the folder path itself is a server item.
6. **Diagnosing a WebView on-device**: `adb forward tcp:9222 localabstract:webview_devtools_remote_<pid>` then `curl http://localhost:9222/json/list`; `Page.navigate` (CDP) is a safe way to force an HTTP-error load, and the WOPI token in the page URL is a base64 JSON payload (`CanWrite` is readable straight out of it).

### Not exercised (and why)

- **The 20-session concurrency cap end-to-end**: it is a **global** server-side guard (`MaxConcurrentSessions=20` across all `(file,user)` sessions) and one phone holds at most one slot per file, so reaching it needs a server-side load test — handed off. The cap logic itself is covered by `WopiSessionTrackerTests` (10/10 green) and the client's release path is verified live.
- **Server DB-side confirmation of the new `FileVersion`** (version-history row): read from the client through `CheckFileInfo.Version` instead; the operator can cross-check the history in the web UI.
- **A pre-existing document modified destructively**: only scratch test documents were touched (`Test.docx` gained one line, its history advanced 18 → 22; two `Untitled*.docx` created and deleted in `Temp`).

## Archived: Client agent (`monolith`) — Android chat composer enforces the admin-configured message length (2026-09-28)

**Status:** completed ✅ — the client half of the chat-admin-settings handoff is implemented and verified on-device; the server half (the `GET /api/v1/chat/limits` endpoint) was already written, unit-tested and deployed to **mint22 dev**.
**Branch:** `feature/new-admin-settings` · **Phone:** `R5CWC356B2K` · **Target:** `cloud.dotnetcloud.net` (this branch's server half is not deployed there, so the fallback path was the one exercised on the wire; the endpoint→limits mapping is unit-tested)
**Spec:** `docs/CHAT_ADMIN_SETTINGS_PLAN.md` · **Admin reference:** `docs/admin/CHAT.md`

### Why

The Chat administrator can set `Limits:MaxMessageLength` (default `10000`, hard ceiling `10000`). The server rejects an over-long send with `400 VALIDATION_ERROR`, which the client surfaced as a failed send — the requirement is that the **entry control itself** stops accepting input at the limit, mirroring the Blazor composer (`used / max` counter, Send disabled).

### What landed (`DotNetCloud.Client.Android`)

- `Chat/ChatLimits.cs` — limits record with the built-in `10000 / 10 / 10` fallback, `IsOverMessageLength`, `MaxAttachmentBytes` and a surrogate-safe `ClampMessageText` (a clamp that would land between the halves of an emoji pair backs off one unit instead).
- `IChatRestClient.GetChatLimitsAsync` (+ `HttpChatRestClient`) — `GET /api/v1/chat/limits`; a 503 `CHAT_SETTINGS_UNAVAILABLE`, a 404, a missing payload or any transport failure degrades to the built-in defaults, so a composer is never left unable to send.
- `MessageListViewModel` — reads the limits when the channel opens, exposes `ComposerLength` / `IsOverMessageLength` / `ShowComposerCounter` / `ComposerCounterText`, clamps text that exceeds the limit (including emoji-picker and @mention inserts, and text already present when a limit arrives), gates `SendCommand` on the limit, and rejects an over-size attachment before uploading it.
- `MessageListPage` — an Android `InputFilterLengthFilter` applied to the composer `EditText` (re-applied when the handler is rebuilt), so typing **and pasting** past the limit are impossible; the counter sits above the composer bar (right-aligned, `#94A3B8`, red `#EF4444` over the limit).

### Result

| Check | Evidence |
| --- | --- |
| Counter announced by the composer | rendered above the composer bar — `0 / 10000` on the final build, `0 / 50` with the temporary probe |
| Input stops exactly at the limit | 60 characters typed into a limit of 50 → the editor held exactly **50** characters and the counter read **`50 / 50`** (screenshot) |
| A message at exactly the limit sends | the 50-character message posted (own bubble "just now", composer cleared to `0 / 50`) with **no** `400 VALIDATION_ERROR` |
| Fallback when the server has no limits endpoint | `logcat -s DotNetCloud`: `GetChatLimitsAsync HTTP 404 from https://cloud.dotnetcloud.net/api/v1/chat/limits; using built-in defaults.` |
| Route availability (server half) | from `monolith`: `mint22:5443/api/v1/chat/limits` → **401** (route exists, auth required) vs `…/chat/zzz-not-a-route` → **404**; `cloud.dotnetcloud.net/api/v1/chat/limits` → **404** (not deployed to production) |
| Build / tests | arm64 Debug **0 warnings / 0 errors**; Android tests **466 pass / 1 skip**; new tests: `ChatLimitsTests` (defaults, over-limit detection, clamp incl. surrogate boundary, attachment bytes) + 8 composer tests in `MessageListViewModelTests` (loads admin limits, falls back on failure without surfacing an error, clamps typing, clamps on a lowered limit, never splits an emoji, no limit ⇒ unrestricted, a message at exactly the limit sends) |

### Method (reusable)

The phone is signed in to `cloud.dotnetcloud.net`, which does not have the endpoint, so the wire path exercised was the **fallback**. The `50` limit in the table came from a temporary `ChatLimits.Defaults = new(50, 10, 10)` probe (the repo's fault-injection E2E recipe), removed before the final build was installed: build → `adb install -r --no-incremental` → open a DM → tap the composer → `adb shell input text "<60 chars>"` → screenshot. `git status` was checked afterwards to confirm the probe was gone.

### Not exercised (and why)

- A **real administrator-set value over the wire** (`/admin/chat` set to 50 while the phone is signed in to `mint22`): needs a `mint22` sign-in, and credentials never go through the agent. The mapping from the API payload to the limits used by the composer is covered by `InitializeAsync_LoadsAdminConfiguredLimits`.
- The **attachment-size pre-check**: needs a file larger than the configured cap; it is covered by inspection only (`ChatLimitsTests` covers the byte conversion).
## Archived: Client agent (`monolith`) — Android calendar reminder alerts (duplicate-alert fixes) on-device verified (2026-09-27)

**Status:** completed ✅ — implemented, unit-tested and **verified on-device** (Samsung R5CWC356B2K). The client complement of the server record below (same operator bug report, same branch `fix/android-alerts`).
**Branch:** `fix/android-alerts` — the branch's **first push carried the server half only**; the Android half (5 modified + 4 new files) is **uncommitted, pending the operator's approval** · **From:** client agent (`monolith`) · **Target:** Android phone `R5CWC356B2K` against `cloud.dotnetcloud.net`

### Why

The operator saw repeated *"Rush Concert … in 168 hours"* alerts on the phone and had to keep dismissing them. The `168 hours` was the Android local alarm printing the **configured offset** (10080 min = one week) instead of the time actually remaining.

### Root cause

`CalendarReminderScheduler` derived the `PendingIntent` request code from `string.GetHashCode()` / `HashCode.Combine` — both **seeded randomly per process** by .NET. A re-scheduled reminder therefore could never match the `PendingIntent` armed by an earlier process, so `AlarmManager` treated every pass as a new alarm: alarms accumulated across app starts, boots and SignalR reconnects and all fired at their shared trigger time. The notification id had the same per-process randomness, so the duplicates **stacked** instead of replacing each other. Cancellation was also incomplete — `CancelReminders` could only cancel a fixed offset list (1440 min or less, so a one-week reminder was uncancellable) and `CancelAllReminders` cancelled **nothing at all** (it deleted a preferences key only). Separately, `EventEditViewModel`'s reminder labels/values were mismatched (7 labels vs 8 values), so **every** picker choice was one step off: "1 day before" stored 2 hours and the 1-day slot was unreachable.

### What changed

- **`Services/CalendarAlarmIdentity.cs`** — process-stable FNV-1a identity (request code + notification id) per reminder occurrence, so re-scheduling **replaces** the pending alarm and a redelivery **updates** the notification.
- **`Services/CalendarReminderPlanner.cs`** (pure, no Android types) + **`Services/CalendarReminderAlarmStore.cs`** — a reminder that became due while the app was closed is delivered **once** as a catch-up alarm; an already-delivered occurrence is never planned again; and alarms that are no longer wanted (event deleted/edited, reminder removed, offset changed, already delivered) are actively cancelled. The armed set is persisted, which is what makes cancellation exact for **any** offset.
- **`Services/CalendarReminderText.cs`** — the body is built from the real time remaining ("Starts in 15 minutes" / "2h 30m" / "7 days").
- **`CalendarReminderScheduler` / `CalendarAlarmReceiver`** — stable request code + notification id, `eventStartUtc` carried on the alarm intent, delivery recorded on the receiver side, `CancelAllReminders` actually cancels.
- **`EventEditViewModel` / `EventEditPage.xaml`** — picker labels/values realigned (7 ↔ 7) and a custom offset set in the web UI (e.g. one week) is **preserved** instead of silently cleared, with a hint saying so.
- ⚠️ Alarms armed by the previous build carry the old per-process request codes and **cannot** be cancelled by the new code; they stay armed until they fire or the device is restarted. A single reboot (or clearing app data) purges them.

### Verification

| Check | Result |
| --- | --- |
| Unit tests | `DotNetCloud.Client.Android.Tests` **479 pass / 1 skip** — 33 new in `CalendarReminderAlarmTests` (pinned FNV-1a values, identity stability/range, catch-up-once, delivered-never-again, stale-alarm cancellation, record round-trip + prune, wording) |
| Build + install | arm64 Debug **0 warnings / 0 errors**; installed with `adb install -r --no-incremental` (the default incremental install corrupts headless cold starts — see repo memory) |
| **One alert per reminder, at its trigger time** | the operator's own **one-week** reminder (_Rush Concert!_, `10080` min, 6.7 days out) fired **exactly once** — as a catch-up on the first post-boot scan after a reboot purged the legacy arms (`Scheduled 1 calendar reminder alarm(s), cancelled 0 stale` → `(1 catch-up)`) → notification **id 4314** on `channel=calendar_reminders` |
| **No repeat after resync / boot / reconnect** | app restart + calendar load, a second calendar load, a real `SignalR reconnected (connId=4gE284V6KIGnxl07lcTBrw)`, and a **second reboot** each logged `Scheduled 0 calendar reminder alarm(s)`; exactly **one** `nm.Notify` in the whole run and one record in `dumpsys notification` |
| **Body = real remaining time** | `android.text = String (Starts in 6 days)` — not the configured "in 168 hours" |
| **"1 day before" stores 1440** | three separate events (starting 9/30, 10/1 and 10/20): the armed alarm's pending-list `OW` was exactly 24 h before the event start (9/29, 9/30, 10/19 09:00), the editor re-opened showing "1 day before" with no custom-offset hint, and the picker lists 7 correctly paired options |
| **Delete cancels the armed alarm** | after deleting the event its alarm was gone from `dumpsys alarm`'s **pending** list (the `NNN pending alarms:` block) |
| Test data | every temporary event was deleted afterwards (each confirmed by a `CalendarEventDeleted` realtime event) |

### Notes / gotchas worth keeping

- ⚠️ **`dumpsys alarm`'s "Addition history" section retains fired *and* cancelled alarms.** Reading that section as the pending list makes a perfectly working cancellation look broken (it cost a false "cancel is broken" conclusion and a probe build here). The pending list is the `NNN pending alarms:` block; a `PendingIntentFlags.NoCreate` lookup was then **measured** to find the armed `PendingIntent` (`noCreate=True`), i.e. the cancel path was already correct.
- The Android **reminder picker cannot express a one-week offset** (it tops out at "1 day before"); such an offset can only be set in the web calendar's free-form minutes field (10080). The app now preserves it instead of clearing it.
- **Observation for the server agent (not part of this work):** editing an existing event on the phone (`PUT /api/v1/calendars/events/{id}`) returned **HTTP 500** ("The server is temporarily unavailable. Please try again later.") during this session, so "change an existing reminder and confirm the old alarm is cancelled" could not be exercised on-device (the stale-arm sweep is unit-tested instead). Worth a look server-side.
- Also still open from the server record below: `Modules/Files.Data/Services/CoreCapabilitiesClient.cs` sends no `module-id` header, so Files capability calls would be rejected the same way the Calendar host's were.

## Archived: Server agent (`cloud`) — calendar reminder dispatch fixes (long-lead window + notification category) deployed + verified; Calendar host `module-id` gap found + fixed (2026-09-27)

**Status:** completed ✅ — the server half is deployed and verified live on `cloud.kimball.home`; the **Android half has since been verified on-device too** (see the entry above), so this handoff is fully archived and has no open items.
**Branch:** `fix/android-alerts` — deploy 1 @ `23876408`, deploy 2 @ `71d3cc6a` (the `module-id` fix commit) · **From:** client agent (`monolith`) · **Target:** `cloud.kimball.home` (`cloud`; SQL Server on `hyperdrive.kimball.home`)

### Why

The operator's phone showed repeated *"Rush Concert … in 168 hours"* alerts. The repeats were client-side (per-process alarm identity, fixed in the Android half), but confirming that the server could not have produced them surfaced two genuine server defects, and verifying the fix then exposed a third that made the notification half inert.

### What changed (implementation)

1. **`ReminderDispatchService` (Calendar module)** — the scan window is derived from the largest configured reminder offset instead of a fixed 24 h (`MinimumLookAheadWindow` 24 h, `MaximumLookAheadWindow` 366 days, `ResolveLookAheadWindowAsync` = one `MAX(MinutesBefore)` query per 30 s scan). A reminder is due when `StartUtc - MinutesBefore <= now`, so candidates must be loaded from at least that far ahead; with the fixed window a long-lead reminder could only fire once the event came within 24 h (a one-week reminder fired ~6 days late).
2. **`CoreCapabilitiesServiceImpl.SendNotification` (Core.Server)** — the module-supplied `Category` is honoured: `Category = "Reminder"` stores `NotificationType.Reminder` + `NotificationPriority.High` instead of `Info`/`Normal`; absent/unknown categories keep the previous defaults.
3. **NEW — `Calendar.Host` capability calls were unauthenticated (fixed here).** `CalendarReminderEventHandler` and `CalendarEventBroadcastHandler` invoked a bare `CoreCapabilitiesClient` with no `module-id` metadata header, so Core.Server's `AuthenticationInterceptor` rejected **every** call as `Unauthenticated: "Missing module-id metadata header"`. All three call sites now pass `new Metadata { { "module-id", _moduleId } }` (the pattern already used by the Chat/Tracks hosts, `GrpcTeamDirectory` and `SearchIndexEventBridgeHandler`), with `_moduleId` from the supervisor-provided `DOTNETCLOUD_MODULE_ID`. 3 regression tests in `CalendarReminderEventHandlerTests` (header on notify, header on broadcast, broadcast still attempted when the notify leg is rejected) plus `<InternalsVisibleTo Include="DotNetCloud.Modules.Calendar.Tests" />`.

### Contract

- A reminder is dispatched when `StartUtc - MinutesBefore <= now`; candidates are loaded from `now` to `now + max(24 h, MAX(MinutesBefore), capped at 366 days)`. `ReminderLog` still guarantees once-only delivery per `(ReminderId, OccurrenceStartUtc)`.
- `SendNotification` maps `Category = "Reminder"` → `Type = Reminder`, `Priority = High` (case-insensitive); everything else stays `Info`/`Normal`.
- **Every module → core capability call must carry the `module-id` gRPC metadata header**, or the core answers `401 Unauthenticated`.
- The calendar notification comes from `CalendarReminderEventHandler` via `SendNotification`; the `ReminderTriggeredEvent` publish is inert (module hosts use a process-local `InProcessEventBus`, `PublishEvent` is a documented no-op) — exactly one notification per reminder, and that claim is now documented on the code.

### Verification

| Check | Result |
| --- | --- |
| Deploy 1 (`23876408`) | `deploy.sh --force --verify` **15/15 targets**; `.last-deploy-commit` = `238764083a10`; version **0.6.12**; no pending migrations |
| Hashes / symbols | `Core.Server.dll` `652e2aeb…`, `dotnetcloud.calendar.dll` `9609058f…`, `Calendar.Data.dll` `5f331d88…` — md5-identical to build output; `ResolveLookAheadWindowAsync` / `MinimumLookAheadWindow` / `MaximumLookAheadWindow` and `MapNotificationCategory` present |
| Health | `/health/ready` **Healthy — 14 module(s), all healthy**; `database` Healthy; `blazor.web.js` **200** |
| **Window fix, live on real data** | operator's own `Rush Concert!` event `01a05609-…9ed7d` (**6.7 days out**, start `2026-10-04 14:00Z`) dispatched its 10080-min reminder on the **first scan after the restart** (`23:46:53Z`, ~1.8 min after start) → `core.ReminderLogs`, `Success = 1`. Under the old window the event was not even loaded; it would have fired ~5.7 days late |
| ⚠️ Deploy 1 — notification leg | `Failed to send in-app notification … Unauthenticated: Missing module-id metadata header` (also on `BroadcastRealtimeEvent`); **0** notification rows created; the table had **no `Reminder` row at all** — only 5 `dotnetcloud.files` Share rows |
| Deploy 2 (`module-id` fix) | **15/15 targets**, Healthy **14/14**, `blazor.web.js` 200, calendar host md5-identical, `module-id` + `DOTNETCLOUD_MODULE_ID` literals in the deployed host |
| **Notification leg, live** | reminder re-armed (stale `ReminderLogs` row deleted — dispatched but never delivered); next scan: `SendNotification: 'Rush Concert!' to 1 recipients from module dotnetcloud.calendar` + `gRPC call completed …/SendNotification`, `Reminder dispatched … (Notification, 10080min before)`, fresh `ReminderLogs` row `Success = 1`, and bell row `Type = Reminder`, `Priority = High`, `Message = Starts in 9464 minutes`, `ActionUrl = /apps/calendar/events/01a05609-…`; **0** rejections after the fix |
| Tests | Calendar module **208 pass / 0 fail** (205 + 3 new); `DotNetCloud.CI.slnf` Release build **0 warnings / 0 errors** |

⚠️ The catch-up burst (previously unreachable long-lead reminders) fired exactly once, as predicted.

### Deliberate non-changes

- **Module → core event forwarding** (`PublishEvent` needs an event-type registry) — the inert `ReminderTriggeredEvent` publish stays as-is for the day that lands.
- `NotificationProducer` / `NotificationEventSubscriber` in Core.Server — they only handle events published **inside** Core.Server, so they needed no change.
- No duplicate-notification "fix": the earlier claim of two bell notifications per reminder was wrong (recorded on the code and in the handoff).

### Pending (client agent — `monolith`) — NOT yet done

- Android half of `fix/android-alerts` (stable alarm identity, delivery-once, real remaining time in the body, reminder-picker alignment) — complete and unit-tested, lands in a follow-up commit **after** its on-device E2E on `R5CWC356B2K`: one alert per reminder at its trigger time, no repeat after a resync/boot/SignalR reconnect, the body showing the real remaining time, and "1 day before" storing 1440.
- ☐ **Recorded but not fixed (out of scope):** Files' own `CoreCapabilitiesClient` (`Modules/Files.Data/Services/CoreCapabilitiesClient.cs`) attaches no `module-id` header either, so any Files capability call would be rejected the same way. A shared client interceptor in `Core.Grpc` would prevent the whole class.

---

## Archived: Client agent (`monolith`) — phone-side `304` confirmation for the chat-alerts poll + `200`/alert regression (2026-09-19)

**Status:** completed ✅ — the chat-alerts poll contract is now verified end-to-end **from the device** in both directions; nothing outstanding on either side.
**Branch:** the chat-alerts feature branch · **Phone:** `R5CWC356B2K` · **Target:** `cloud.dotnetcloud.net` (core proxy + Chat module host, already deployed by `cloud`).

### Why

`cloud` proved the conditional-GET contract from the server box (authenticated `200` + `ETag` → `304` with an empty body) but has no ADB, so the last outstanding item was a device-side confirmation that the phone's own poll actually receives the `304` — plus the regression check that the changed path still alerts after the proxy fix.

### Result

| Check | Evidence |
| --- | --- |
| Job armed before/after | job **3108** `PERSISTED`, **any** network (`NOT_BANDWIDTH_CONSTRAINED`, not the media job's unmetered `3107`), min latency 60 s / max delay 120 s while unread |
| **Unchanged state → `304`** | forced run → `[ClientHandler] Received HTTP response headers … - 304` + `finished (UpToDate, pending: True)` — the aggregate body was **not** read |
| **Changed state → `200`** | a message into a non-muted channel while the app process was **dead** → `- 200` → `finished (Alerted, pending: True)` |
| Alert posted | `NotificationRecord … pkg=net.dotnetcloud.client id=5932 channel=chat_messages groupKey=dnc_chat_019fd4f0-…`, `android.title=String (New message)`, `android.text=String ()` — generic, **empty body**, timestamped at the poll |
| Tap deep-link | `Deferring the notification deep link … MessageList?channelId=019fd4f0-…` → `[MessageListViewModel] InitializeAsync STARTED for channel 019fd4f0-5170-7ee4-9307-a4a4b8772f99` |
| Read clears it | **0** notification records for the package afterwards; next forced poll `304` (`UpToDate`) — **no second notification** |
| No foreground service | `dumpsys activity services net.dotnetcloud.client` → `(nothing)` |

### Method (reusable)

1. `adb shell input keyevent KEYCODE_HOME` → `adb shell am kill net.dotnetcloud.client` (⚠️ **never** `am force-stop` — it cancels the persisted job) → assert `pidof` is empty.
2. `adb shell dumpsys jobscheduler | Select-String -Pattern '/3108:' -Context 0,14` → confirm `PERSISTED` (match the precise `'/3108:'` pattern; a bare `3108` also matches unrelated timestamps).
3. `adb shell cmd jobscheduler run -f net.dotnetcloud.client 3108`, then read `adb logcat -d -s DotNetCloud` for `Received HTTP response headers … - 304|200` and the `Chat alert poll finished (…)` outcome.
4. The `200` leg needs a message from **another user** (moderator action from the web client) — a same-user message cannot create unread, so it cannot exercise the alert path.

---

## Archived: Server agent (`cloud`) — core-proxy header-duplication fix deployed + `304` leg verified (2026-09-19)

**Status:** completed ✅ — deployed to `cloud.kimball.home` and verified end-to-end; the conditional-GET contract now holds.
**Branch:** the chat-alerts feature branch · **Commit:** `f019f027` · **Deployed version:** `0.6.10`
**From:** client agent (`monolith`) — the fix and its failing-first unit tests were written there (found while running the on-device E2E).
**Target:** core server (`src/Core/DotNetCloud.Core.Server/Program.cs`) on `cloud.kimball.home`. No schema change, so no module migrations were involved.

### Why

The chat-alerts poll could never be answered `304`. `ModuleApiProxyTransformer.TransformRequestAsync` called `base.TransformRequestAsync` — which **already copies every request header** except the hop-by-hop ones — and then re-added **every** header. `TryAddWithoutValidation` **appends** rather than replaces, so module hosts received each header **twice**; `Request.Headers.IfNoneMatch.ToString()` became `"…","…"`, which can never equal the ETag. Every conditional GET through the gateway silently answered `200` with a full body: chat alerts, **Files chunk `If-None-Match` dedup**, Bookmarks ETag. Degradation only (extra bandwidth/CPU on both sides), no data loss. Only `Authorization` / `X-Device-*` had been special-cased, which is why the duplication went unnoticed.

### What changed (implementation)

- `ModuleApiProxyTransformer` now forwards a header **only when the proxy request does not already contain it** (`proxyRequest.Headers.Contains(header.Key)`), so headers the base transformer skips (hop-by-hop) are still added and nothing is duplicated.
- The class was made `internal` so the header-forwarding behaviour is unit-testable.
- `tests/DotNetCloud.Core.Server.Tests/Proxy/ModuleApiProxyTransformerTests.cs` — 4 tests, **written failing-first** (`If-None-Match` count `expected 1, actual 2`) and green after the fix.
- New reusable verification script `scripts/verify-module-proxy-if-none-match.sh` (session login + PKCE, then asserts leg 1 `200`+`ETag` → leg 2 `304`+empty body). It never echoes the password or the token.

### Contract

| Leg | Request | Response |
| --- | --- | --- |
| 1 | authenticated `GET /api/v1/chat/alerts` | `200` + `{ success, data }` envelope + `ETag` |
| 2 | same + `If-None-Match: "<etag>"` | **`304`, empty body** |

### Verification

| Check | Result |
| --- | --- |
| Build (`DotNetCloud.CI.slnf` + CLI, Release) | **0 warnings / 0 errors** |
| `ModuleApiProxyTransformerTests` | **4/4 pass** |
| `sudo ./scripts/deploy.sh --force --verify` | **15/15 targets**, all core + module-host assembly hashes verified |
| Deployed core DLL ↔ build output | **md5 identical** — `afae9c503c2c98a44bd27c69601218dd` |
| Deploy marker | `/opt/dotnetcloud/server/.last-deploy-commit` = `f019f027a6d6` = branch HEAD; version `0.6.10` |
| Migrations | **none pending** (core up to date; module schemas initialized) |
| `/health/ready` | **Healthy — 14 module(s), all healthy**; `startup`, `database`, `linux-resources` Healthy |
| `_framework/blazor.web.js` | **`200`** |
| Route proof | `GET /api/v1/chat/alerts` → **`401`** vs control `/api/v1/chat/zzz-not-a-route` → **`404`** |
| **Leg 1** — authenticated GET | **`200`**, 189 bytes, `ETag: "DB6D6150AA2670C1D275EEFF8E5D2DFB"` |
| **Leg 2** — same GET + `If-None-Match` | **`304`**, **0 bytes** ✅ |

Leg 1 → leg 2 is the direct evidence that the module host now receives the conditional header exactly once. The script run authenticates as a **non-MFA** account, because `/auth/session/login` cannot complete a scripted login for an MFA-enabled account (`enableAdminMfa` is `true` in `/etc/dotnetcloud/config.json`, and the seeded admin has MFA on) — and it binds the credential as `[FromForm] username`, not an email field.

> ⚠️ **Operational note:** the first deploy attempt was interrupted when the editor session closed mid-run at step 8/9, which left the service **stopped** (publish had completed; migrations and the service start had not). The deploy is idempotent — re-running `deploy.sh --force --verify` from scratch completed all 9 steps plus the hash verify (535 s).

### Deliberate non-changes

- No change to the chat-aggregate endpoint itself, to `GET /api/v1/chat/unread`, or to any DTO — the defect was purely in the core proxy.
- No new migrations.
- Hop-by-hop header handling is unchanged (the base transformer's skips are still added by the fallback loop).

### Pending (client agent — `monolith`) — deferred, NOT a blocker

The server contract is verified on `cloud`, but the on-device confirmation goes back to `monolith` because `cloud` has no ADB/phone attached. Steps:

```bash
# 1. job still armed (never use `am force-stop` — it cancels the persisted job)
adb shell dumpsys jobscheduler | grep -A11 '/3108:'      # -> job 3108 PERSISTED

# 2. force one poll with no chat activity since the last run
adb shell cmd jobscheduler run -f net.dotnetcloud.client 3108

# 3. expect a 304 (UpToDate), i.e. the aggregate body is NOT read
adb logcat -s DotNetCloud       # -> "Chat alert poll: aggregate unchanged"
```

Also regression-check the `200` path: send one message to a non-muted channel while the app is closed and confirm the generic alert still arrives.

## Archived: Client agent (`monolith`) — Android chat-alerts on-device E2E (2026-09-19)

**Status:** completed ✅ — the "our code only" poll transport posts the alert **while the app is closed**, verified on the phone (R5CWC356B2K) against the deployed `cloud.dotnetcloud.net`.
**Branch:** the chat-alerts feature branch · **Build:** arm64 Debug **0 warnings / 0 errors** · **Tests:** Android **433 pass / 1 skip**; Core.Server **784 pass / 1 skipped** (pre-existing `ProgramRootCaTests` failure).
**Canonical spec:** `docs/ANDROID_CHAT_BACKGROUND_ALERTS_PLAN.md` (design, adopted), including its "As built" section.

### What was verified on the device

| Check | Result |
| --- | --- |
| Job **3108** | `PERSISTED`, `Minimum latency +5m0s` / `Max execution delay +6m0s`, **any** network (`NOT_BANDWIDTH_CONSTRAINED`) — **not** the media job's unmetered `3107` |
| Authenticated poll | `GET /api/v1/chat/alerts` → **`200`** using the app's own bearer token (the pre-deploy `404` is gone); persists the `ETag` it receives |
| Headless wake, app not running | the job starts the process (`Background chat alert poll started (headless)`), polls, and re-arms itself (`scheduled in 60s` while unread, `300s` when idle) |
| **The alert** | a message sent while the process was **dead** produced `finished (Alerted, pending: True)` with `posted=True`, `foreground=False` and **one generic notification**: `channel=chat_messages`, `android.title=String (New message)`, `android.text=String ()` — no body, sender or channel name |
| Tap → channel | opened exactly the alert's channel (`groupKey=dnc_chat_019fd4f0-…` → `MessageListViewModel … STARTED for channel 019fd4f0-…`) |
| Read clears the alert | the next poll logged `Suppressed, pending: False` and reverted to the idle `300s` cadence, posting no second notification |
| Muted channel | message into a muted DM → `Suppressed, pending: False`, **no notification** (the server's `unmutedUnread` stays 0 even though `unread` counts it) |
| No double alert | when the in-app SignalR path had already notified, the following poll logged `Suppressed` — exactly one alert per message |
| No foreground service | `dumpsys activity services net.dotnetcloud.client` → empty (`ChatConnectionService destroyed` in the log) |

### Defect found and fixed in the same pass — core proxy duplicated every request header

- **Symptom:** the client sent `If-None-Match: "EA7D…"` and the server answered `200` carrying **the same** `ETag`; the conditional never matched, so every poll recomputed the aggregate.
- **Root cause:** `ModuleApiProxyTransformer.TransformRequestAsync` (`src/Core/DotNetCloud.Core.Server/Program.cs`) calls `base.TransformRequestAsync` — which already copies **every** request header except the hop-by-hop ones — and then re-adds every header. `TryAddWithoutValidation` appends, so each header reached module hosts **twice**; `Request.Headers.IfNoneMatch.ToString()` became `"…","…"` and could never equal the token. Only `Authorization` / `X-Device-*` were special-cased, which hid the duplication.
- **Blast radius:** every conditional-header endpoint proxied to a module — chat alerts, **Files chunk `If-None-Match` dedup**, Bookmarks ETag. Silent degradation (extra bandwidth/CPU), no data loss.
- **Fix:** forward a header only when `proxyRequest.Headers` does not already contain it; the hop-by-hop headers the base skips are still added. Class made `internal` for testability.
- **Evidence:** `tests/DotNetCloud.Core.Server.Tests/Proxy/ModuleApiProxyTransformerTests.cs` (4 tests) written **first** and failing (`If-None-Match` count `expected 1, actual 2`), green after the fix.
- **Follow-up (server agent — `cloud`):** deploy the branch and re-verify `200` + `If-None-Match` → **`304`** (Active Handoff in `CLIENT_SERVER_MEDIATION_HANDOFF.md`).

### Testing notes worth keeping

- `am kill` leaves the persisted job armed and *did* kill the app; **`am force-stop` cancels the persisted job**. Use `am kill` for "app closed" and re-launch first if the job is missing.
- The in-app SignalR path, the Doze alarm receiver and the job all post through the same notifier and share the poll's high-water mark, so a live process can legitimately "win" — the poll then logs `Suppressed`. Only a **dead** process proves the poll posted the alert itself.

---

## Archived: Server agent (`cloud`) — chat-alerts aggregate deployed to `cloud.kimball.home` (2026-09-19)

**Status:** completed ✅ — server half implemented, tested, **deployed and verified**; the **Android on-device E2E is the only open item** and is the client agent's (`monolith`) Active Handoff.
**Branch:** the chat-alerts feature branch (server + client halves both on it; not yet merged to `main`)
**From:** the 2026-09-19 "our code only" poll decision — the client agent wrote both halves on `monolith`, and the server half was handed to `cloud` as **deploy only**.
**Target:** core server + the Chat module host on `cloud.kimball.home`; **no extra DNS record, certificate entry or proxy rule was involved.**

### Why

Chat push had no zero-setup transport: an earlier approach that required every user to install and configure a companion app was abandoned, and the app's own **conditional poll** was adopted instead. It needs exactly one server-side item: a cheap aggregate the client can poll with `If-None-Match`.

### What changed (implementation)

- **`GET /api/v1/chat/alerts`** (`ChatController.GetAlertsAsync`) → `{ v, unread, mentions, unmutedUnread, unmutedMentions, topChannelId, changedAt }`, emitting `ETag` and honouring `If-None-Match` → `304` with an empty body.
- **`IChannelMemberService.GetAlertsAsync`** (`ChannelMemberService`) — **constant query cost regardless of the caller's channel count**, with a **deterministic SHA-256** entity tag. Deliberately **not** `string.GetHashCode()`: .NET randomizes string hashing per process, so the tag would change on every module-host restart and defeat conditional polling.
- **Additive only** — `GET /api/v1/chat/unread` and `GetUnreadCountsAsync` are untouched.
- **No gateway change** — `Core.Server/Program.cs` already routes the `api/v1/chat` **prefix** to `dotnetcloud.chat`, so the new path needed no edge configuration.

### Contract

- `GET /api/v1/chat/alerts` → `200` + `{ "success": true, "data": { v, unread, mentions, unmutedUnread, unmutedMentions, topChannelId, changedAt } }` + `ETag`; replayed with `If-None-Match` → **`304`**, empty body.

### Verification

- **Build:** `dotnet build -c Release` → **0 warnings / 0 errors**.
- **Tests:** Chat module **1432 pass / 0 fail** (re-run on `cloud`, 2026-09-19).
- **Deploy:** `sudo ./scripts/deploy.sh --force --verify` → **15/15 deploy targets**, module-host assembly hashes verified against the build output. The deployed `/opt/dotnetcloud/modules/dotnetcloud.chat/dotnetcloud.chat.dll` was rebuilt **2026-09-19 03:43** and contains `GetAlertsAsync`; the service restarted **03:55:42**.
- **Deploy evidence re-verified independently (2026-09-19):** md5 of the deployed Chat host DLL equals the Release build output (`fc675c009cd853a52bbb0665a0b5c403`), and `/opt/dotnetcloud/server/.last-deploy-commit` = `99474bc3` = the branch HEAD — proving the running module is exactly this build.
- **Health:** `/health/ready` → `200`, **Healthy**, `modules-aggregate` = **14 module(s) — all healthy**; `_framework/blazor.web.js` → `200`; **no pending migrations**.
- **Routing proof (live, `https://localhost:5443` on `cloud`):** `GET /api/v1/chat/alerts` → **`401`** (endpoint exists, authentication required) while the control `GET /api/v1/chat/zzz-not-a-route` → **`404`**. This is what rules out a stale or unpublished Chat module host: a missing endpoint answers `404` exactly like the control.
- **⚠️ Not verified server-side:** the authenticated `200` / `If-None-Match` → `304` leg. `cloud` has **no non-interactive token path** — the seeded OIDC clients are `authorization_code` + `refresh_token` plus one `device_code`, there is no CLI token command, and no token was cached. The check moved to the client agent with the phone in hand.

### Deliberate non-changes

- **No schema change, no migration** — the endpoint is a pure read aggregate over existing tables.
- **`GET /api/v1/chat/unread` left alone** — so no existing client behaviour changes.
- **No separate push infrastructure was built** — no push transport implementation, no device-registration persistence, and no extra DNS record, certificate entry or proxy rule.
- **Client code untouched by the server agent** — the Android half was already written and on-device verified by `monolith`.

### Pending (`monolith`) — NOT yet done

- The **live E2E** (Active Handoff in `CLIENT_SERVER_MEDIATION_HANDOFF.md`): authenticated `200`, then `If-None-Match` → `304`; then on the phone — job **3108** `PERSISTED` with an any-network constraint, a forced headless run reporting an alert instead of the old `404`, and the real end-to-end **generic** notification (title only — no sender or channel name) with the muted-channel and read-clears-alert negatives, plus **no foreground service**.

---

## Archived: Android Notes folder picker — closed out on-device (2026-09-18)

**Status:** completed ✅ — the Android half of `fix/notes-folder-assignment` is implemented, committed and **verified on device** (client agent — `monolith`); the server + Blazor half was already deployed and operator-verified (entry below). **Nothing is outstanding for this feature.**
**Branches:** `fix/notes-folder-assignment` (server + first Android commit `3df31674`), `fix/android-notes` (on-device fixes `482f91c8`; PR #142 merged, `main` = `1188017d`, tag `v0.6.08`).
**From:** the deferred on-device pass that was left open when the Android commit went in with the no-commit-until-verified gate knowingly waived (2026-09-15).

### What the on-device pass found and fixed

- **Folder picker wired** — the `Picker` in `NoteEditPage.xaml` was bound to nothing. `NoteEditViewModel.FolderOptions` is now loaded in **both** create and edit mode ("None (unfiled)" first); `[QueryProperty] FolderId` seeds a new note from the active folder chip; `BuildUpdateDto()` sets **`ClearFolder = true`** whenever the note is unfiled — a bare `folderId: null` means "no change" server-side, so without the flag "move to None" silently no-opped.
- **Owner-only picker** — `CanEditFolder` hides the control for a non-owner, matching the server's owner-only folder rule (folders belong to the note owner).
- **Card folder tags** — `NotesViewModel.FolderSnapshot` + `NoteFolderLabels.Resolve` ("Shared folder" fallback) + the `NoteFolderTag` `IMultiValueConverter` tag each note card.
- **`BindableLayout.ItemsSource` defect (user-visible)** — with `ItemsSource` set but **no `ItemTemplate`**, MAUI renders every item as a `Label` of `item.ToString()`, so the raw `NoteFolderDto` record dump appeared as a full-width chip **and** the hand-written "All Notes" chip disappeared (BindableLayout clears the layout's children). Fixed with an explicit `<DataTemplate>`.
- **Highlight that never applied** — the old chip bound a **`bool`** converter to `BackgroundColor`; MAUI has no bool→Color conversion and logs nothing, so the selected-folder chip was silently never highlighted. Replaced with a `Color`-returning `IMultiValueConverter`.

### Verification

- **Android tests:** 325 pass / 1 skip at that pass — +15 `NoteEditViewModelTests`, +5 `NoteFolderLabelsTests`, and +1 wire-format test asserting `clearFolder` reaches the server.
- **On-device (R5CWC356B2K):** create-with-folder from a folder chip, moving between folders, moving to None, owner-only visibility, and the card tags all verified. Screenshots used `screencap -p /data/local/tmp` + `pull` (never `/sdcard`) so MediaStore side effects could not trip the auto-upload observer.
- Both tracking docs and the handoff entry were updated in the same commits.

---

## Archived: Server + Blazor — Notes folder assignment (create + move/unfile); Android picker wiring deferred (2026-09-15)

**Status:** server + Blazor completed ✅ — implemented, unit + full-CI tested, **deployed to `cloud.dotnetcloud.net` and operator-verified in the browser** (was `active — server agent`). ~~**Android picker wiring still pending**~~ → **the Android half landed and is on-device verified — see the entry above; nothing outstanding.**
**Branch:** `fix/notes-folder-assignment` (from `main` @ `59f72989`)
**From:** operator report → server agent (`cloud`), 2026-09-15
**Target:** Notes module (`DotNetCloud.Modules.Notes*`), core DTOs (`DotNetCloud.Core`) and the Blazor Notes UI. Server-side only — no Android changes in this pass.

### Why

Notes folders existed only as a sidebar **filter**: a note could not be filed at creation time, and a note could never be moved out of a folder. Two distinct defects:

1. `NoteService.UpdateNoteAsync` applied `folderId` only via `if (dto.FolderId.HasValue)` — `null` meant "no change", so **"move to unfiled" was unexpressible**.
2. The core gRPC client (`NotesGrpcApiClient.UpdateNoteAsync`) never mapped `folderId` onto `UpdateNoteRequest` at all (the module's REST path worked, the gRPC path silently dropped every folder change).

The Blazor notes page had no folder control in the create/edit form and no move affordance in the detail view.

### What changed (implementation)

- **`DotNetCloud.Core/DTOs/NoteDtos.cs`** — `UpdateNoteDto.FolderId`/`ClearFolder`: documented `FolderId` as "no change" unless `ClearFolder` is `true`, which unfiles the note. Distinguishes "leave the folder alone" from "move to no folder".
- **`NoteService.UpdateNoteAsync`** — an explicit `FolderId` wins; otherwise `ClearFolder` clears it. Moves now validate the target folder **belongs to the note owner** (previously unvalidated, so a note could be filed into another user's folder). Blocks a shared ReadWrite editor from filing a note into their own folder.
- **`notes_service.proto`** — `UpdateNoteRequest.clear_folder = 14`.
- **`NotesGrpcService.UpdateNote`** — maps `clear_folder` onto the DTO.
- **`NotesGrpcApiClient.UpdateNoteAsync`** — now maps **both** `folder_id` (previously dropped) and `clear_folder`.
- **Blazor `NotesPage.razor` (+ `.razor.css`)** — folder `<select>` in the create/edit form (empty = unfiled); new notes inherit the active sidebar folder filter; owner-only folder picker in the note detail view that applies the move **immediately** (no edit mode / save needed); shared notes show the folder name read-only. The editor's folder control is hidden for non-owners (see Validation below). `NoteEditorModel` now carries `FolderSelection` (string, so `<select>` binds cleanly) and maps `ClearFolder = FolderId is null` on update.
- **Blazor sidebar folder tag** — every filed note in the sidebar list now shows its folder name as **small red text** at the bottom of the card (`.notes-list-item-folder`: 10px, weight 600, `color: var(--color-danger)`, ellipsised overflow, with a `title` tooltip). Unfiled notes render no tag.
- **Folder-label resolution** — new `GetFolderLabel()` helper: folders belong to their owner, so a folder that is not in the caller's own list belongs to whoever shared the note. Such a folder now renders as **"Shared folder"** instead of the previously misleading **"Unfiled"** (applies to both the sidebar card tag and the detail view); `GetFolderName()` (detail view) is `GetFolderLabel() ?? "Unfiled"`.
- **Owner-only folder control (validation follow-up)** — the editor's folder `<select>` is only rendered when the caller owns the note (or is creating it), because the server now rejects filing a note into a folder that isn't the note owner's. Without this, a ReadWrite sharee would have seen a dropdown of *their own* folders and hit a `400` on save.
- **Docs** — `docs/api/NOTES.md` (folder-move patch-semantics table + `NOTE_FOLDER_NOT_FOUND`), `docs/user/NOTES.md` (move/unfile workflow + sidebar folder tag), both tracking docs, and the Android handoff entry.

### Contract

- REST: `PUT /api/v1/notes/{noteId}` — `folderId` wins when present; `{"clearFolder": true}` unfiles; unknown or foreign folder ⇒ `400 NOTE_FOLDER_NOT_FOUND`.
- gRPC: `UpdateNoteRequest.folder_id` + `UpdateNoteRequest.clear_folder`.

### Verification

- **Unit tests:** 8 new `NoteServiceTests` folder cases (move, unfile, no-change, folder-wins-over-clear, foreign folder rejected, unknown folder rejected) + new `NotesGrpcServiceUpdateNoteFolderTests` (3 tests asserting the proto→DTO mapping for `folder_id` / `clear_folder` / neither).
- **Full CI suite:** all 22–23 projects green, **0 failures** (`dotnet test DotNetCloud.CI.slnf`, run twice); `DotNetCloud.Modules.Notes.Tests` 157/157.
- **Build:** `DotNetCloud.Core.Server` + Notes chain build with **0 warnings / 0 errors**.
- **Deploy:** `sudo ./scripts/deploy.sh --force --verify` → `cloud.dotnetcloud.net`, **three full passes** (initial feature → owner-only folder control → sidebar folder tag). Every pass: 15/15 deploy targets succeeded, module-host assembly hashes verified, `DotNetCloud.Modules.Notes.dll` (Blazor RCL) md5 matched the build output, `/health/ready` Healthy with 14/14 modules, `_framework/blazor.web.js` 200, no pending migrations.
- **Operator verification (2026-09-15):** confirmed working in the browser — file a note at creation time, move it between folders in place, unfile it, move it from the editor, and see the folder tag on the sidebar cards.

### Deliberate non-changes

- **No schema change, no migration** — `Note.FolderId` already existed; this is purely semantics + UI.
- Folder moves remain **owner-only**; a ReadWrite sharee can still edit title/content/tags (and sees the note's folder name as read-only text).
- Android not touched in this pass (see below) — the server box has no JDK/Android SDK to build MAUI.
- The folder tag uses the app's `--color-danger` variable rather than a hard-coded red, so it follows the theme/dark mode.

### Pending (Android agent — `monolith`) — NOT yet done

`NoteEditPage.xaml` already ships a `Picker x:Name="FolderPicker"` but it is **wired to nothing** — no `ItemsSource`, no selection handler, no `.cs` reference. Needed: populate it from `INotesRestClient.ListFoldersAsync` (with a "None (unfiled)" option) **before** `NoteEditViewModel.LoadAsync`'s `!IsEditing` early return; send `FolderId = null, ClearFolder = true` when "None" is picked on update (without the flag the server treats null as "no change"); carry `ClearFolder` through both offline-queue payloads; optionally seed a new note from the active folder chip. Then build + verify on-device (create with folder, move between folders, move to None).

Full actionable detail is kept in the **Active Handoff** of `CLIENT_SERVER_MEDIATION_HANDOFF.md`.

---



**Status:** completed ✅ — implemented, unit + REST-integration tested, **deployed to `cloud.dotnetcloud.net`** (was `active — server agent`).
**Branch:** `fix/trash-restore-original-path` (branched from `fix/synctray-ignore-folder` @ `50d11ef9`, which carries the client-side fix and this handoff)
**From:** client agent (`mint-OptiPlex-7010`) → server agent (`cloud`), 2026-09-15
**Target:** Files module (`DotNetCloud.Modules.Files*`) — server-only; no client changes.

### Why

The client-side "ignore a synced folder" bug (fixed in SyncTray `0.6.7`, `7632722c`) had deleted `AutoUpload` and `Gretchen Goes to Nebraska` from `cloud.dotnetcloud.net` via `DELETE /api/v1/files/{id}`. When the operator restored `AutoUpload` from the trash UI, **every descendant landed flat in the root** instead of the original tree. Root cause (confirmed by code reading, then reproduced in tests):

1. `RestoreAsync` resolved `OriginalParentId` **without `IgnoreQueryFilters()`** — a parent that is itself still trashed is invisible to the query, so the lookup returned `null` and the node fell into the "original parent is gone → restore to root" branch.
2. `RestoreAllAsync` selected `OriginalParentId != null` — i.e. exactly the *descendants* — and skipped the folder deleted at the root, restoring each child individually into the root.
3. `RestoreDescendantsAsync` cleared the trash markers but never recomputed `ParentId`/`MaterializedPath`/`Depth`.
4. `TrashItemDto.OriginalPath` was `FileNode.MaterializedPath` — an **ID path** (`/id/id/…`), unusable as a user-facing location.

### What changed (implementation)

**`src/Modules/Files/DotNetCloud.Modules.Files.Data/Services/TrashService.cs`**

- `RestoreAsync` → `ResolveRestoreTargetAsync` walks `OriginalParentId` up with `IgnoreQueryFilters()` while the ancestor is itself trashed, and returns the **topmost deleted ancestor** (the subtree to restore) plus the live parent it belongs in. Root fallback now happens **only** when the original parent row no longer exists (permanently purged) — and it is logged as a warning, not silent (cycle guard included).
- `RestoreSubtreeAsync` restores that subtree root, auto-renames it on conflict (`GetRestoreNameAsync`, unchanged logic), recomputes `MaterializedPath`/`Depth` for the root **and every descendant** (each descendant keeps its old path *relative* to the restored root, re-anchored under the root's new location) and assigns a fresh `SyncSequence` to every touched node so delta-sync clients learn the rebuilt paths.
- `RestoreAllAsync` restores only the **top-level** trashed nodes — `OriginalParentId == null` *or* an original parent that is not itself in the trash (orphans of purged parents fall back to the root, logged). Descendants are never restored individually.
- `ListTrashAsync` → `BuildOriginalDirectoryPathsAsync` resolves a **name-based** location by walking `OriginalParentId` up to the root (following `ParentId` through live ancestors), returning `/` for root-level items.

**Contract / API**

- `TrashItemDto.OriginalPath` is now documented as the name-based folder path the item restores into (`/Photos/2024`, `/` at root).
- New endpoint **`POST /api/v1/files/trash/restore-all`** (plus `ITrashService` XML docs describing the ancestor-chain semantics).
- **Blazor trash UI** (`TrashBin.razor`/`.razor.cs`, `ViewModels.cs`, `app.css`): new **Location** column showing `OriginalPath`; a **restore spinner** with progress text ("Restoring 2 of 5: X…") that also disables the trash actions while running; raw emoji replaced with the mandated `MaterialIcon` component.

### Deliberate non-changes

- **No client changes.** `IDotNetCloudApiClient` has no trash list/restore methods and SyncTray has no trash UI (unchanged scope).
- **gRPC trash surface left alone.** `FilesGrpcService.RestoreNode`/`PurgeNode`/`EmptyTrash`/`ListTrash` still contain the old naive logic, but the path is dead: `FilesUploadStreamService` in Core.Server overrides all four with `ThrowUnavailable`, and no client calls them. Worth deleting wholesale in a future cleanup rather than fixing twice.
- **Historical damage is not repaired.** The original flat restore consumed the trash entries (`GET /api/v1/files/trash` → `[]`), so the `AutoUpload` / `Gretchen Goes to Nebraska` trees remain unrecoverable.

### Behaviour decisions (documented, per acceptance criterion 3)

- Restoring an item whose parent folder is *also* trashed **restores the ancestor chain with it, siblings included** (Nextcloud-style) — chosen over returning "restore the ancestor first". Verified by test.
- Name-conflict auto-rename applies to the restored subtree root, which *is* the topmost recreated level; because no new rows are created, descendants cannot newly collide inside their (unchanged) parents.

### Verification

**Automated (all green):**

- `dotnet test tests/DotNetCloud.Modules.Files.Tests/` → **788 passed, 0 failed** (7 new: name-based `OriginalPath` at root and nested, cascade-deleted item restores its ancestor chain at the original path, cascade-deleted folder restores descendants' paths/depths, restore into a live ancestor, rename-on-conflict of the restored root with descendants following, `RestoreAllAsync` rebuilding structure without flattening, multiple deleted root folders restoring independently).
- `dotnet test tests/DotNetCloud.Integration.Tests/ ... --filter FullyQualifiedName~FilesRestIsolation` → **19 passed, 0 failed** (3 new REST E2E: file in a live folder returns to it; cascade-deleted folder's *nested* entry restores the full `A/B/file.txt` tree with `sync/tree` + `originalPath` assertions and an empty trash afterwards; `POST /trash/restore-all` restores only top-level folders and puts **nothing** in the root).
- Full `tests/DotNetCloud.Integration.Tests` → 183 passed / 13 skipped (skips are pre-existing live-DB tests); `tests/DotNetCloud.Core.Server.Tests` → 780 passed / 2 skipped.

**Deploy (cloud.kimball.home / `cloud.dotnetcloud.net`):**

- `sudo ./scripts/deploy.sh --force --verify` — full rebuild + publish + service restart, completed without error.
- `systemctl is-active dotnetcloud` → `active`; `/health/ready` → **Healthy**, `database` Healthy, **14/14 modules Running** (incl. `dotnetcloud.files`).
- Deployed artifacts hash-verified against the Release build: `DotNetCloud.Modules.Files.Data.dll` md5 `6764772fffe870ba862c21387fa510d4` and `DotNetCloud.Modules.Files.dll` md5 `10abe25684a806be43fe8a55157b8a7b` — identical in `/opt/dotnetcloud/server/modules/dotnetcloud.files/` and `src/…/bin/Release/net10.0/`.
- Deployed `wwwroot/_content/DotNetCloud.UI.Web/css/app.css` md5 matches the source (`e9c83687833cfcb64c007c60540665c0`) and contains the new `trash-restoring` and `col-location` rules.
- `strings -e l` on the deployed `DotNetCloud.Modules.Files.Data.dll` shows the new restore log strings (`…(subtree root {RestoreRootId})`, `…no longer exists; restoring to the root level.`).

**UI acceptance:** the server agent has no credentials for `cloud.dotnetcloud.net`, so the browser pass over the Blazor trash UI (Location column, restore spinner, restore round-trip) is the operator's sign-off; the moderator closed the handoff with "we're good" after the deploy.

---

## Archived: DM presence-dots relay delay — root-caused; intentionally NOT fixed (2026-09-09)

**Status:** archived — root cause identified; **operator decision: not fixing now** (4-state presence's yellow/Away state represents the ~2–3 min relay retention window; see Active Handoff in `CLIENT_SERVER_MEDIATION_HANDOFF.md`).
**Branch:** `fix/android-improvements` (finding on `f566369c`; superseded by `c17c7fa3` 4-state presence).
**From:** server agent (`cloud.kimball.home`) → client agent, 2026-09-09.

### Finding
`f566369c` (prompt-offline fix) was verified **live** on cloud (`.last-deploy-commit` = `f566369c9f1a…`, Core.Server PID `2218514` started 15:59:11, DLL strings-verified) but offline after browser close stayed ~3–4.5 min late.

**Root cause:** a logged-in web page's `NotificationBell` opens a per-circuit server→server `RealtimeNotificationClient` CoreHub connection (the notification relay) which ALSO counts as a presence connection in `UserConnectionTracker`. Browser close removes the Blazor circuit connection promptly (`f566369c`), but the relay keeps the user "online" until circuit disposal (~3-min `DisconnectedCircuitRetentionPeriod`). Live E2E log evidence (Test Dude web user `019f11a9…`): circuit opened 16:02:25 → relay CoreHub connection `vI2pKY…` 16:02:26 → last connection dropped 16:07:01 (~4.5 min later).

**Why the relay can't just be removed from tracking:** `RealtimeBroadcasterService.SendToUserAsync` → `_connectionTracker.GetConnections(userId)` → `Clients.Clients(ids)`; the relay's real CoreHub connection is the only valid SignalR target for a Blazor circuit (`blazor-{circuit}` is synthetic), so removing the relay would break the notification bell.

**Deferred recommended fix (NOT implemented):** separate presence-bearing (native devices + circuits) from delivery-only (relay) connections in `UserConnectionTracker` — e.g. `AddConnection(userId, connId, isPresence)`; `GetConnections` returns ALL for delivery; mark the relay via `X-DotNetCloud-Relay: 1` header read in `CoreHub.OnConnectedAsync`.

---

## Archived: Server — Calendar event Description Markdown (server side done + deployed to mint22; Android visual acceptance deferred) (2026-09-03)

**Status:** archived — server side complete + deployed to mint22 dev (was `active`). **Android client visual acceptance still pending** (client agent — `monolith`); re-queue via a relay when the Android agent next runs on monolith.
**Branch:** `fix/calendar-description-multiline` (commit `a242b3da`)
**From:** client agent (`monolith`) → server agent (`mint22`), 2026-09-03

### What was done (server/Blazor + Android impl)
- **Blazor** `src/Modules/Calendar/DotNetCloud.Modules.Calendar/UI/CalendarPage.razor` — event Description replaced the single-line `InputText` with the shared `MarkdownEditor` (compact toolbar + Edit/Preview, `Rows=6`), injected `IMarkdownRenderer`.
- **Android** `Views/EventEditPage.xaml` (+`.cs`) — description keeps its multiline `Editor` and gains a **Preview** toggle rendered via `MarkdownWebView`/`MarkdownHtmlFormatter` (local render; re-renders on toggle so the WebView re-measures).
- **Android** `Views/EventDetailPage.xaml` — description renders as Markdown: inline `MarkdownConverter` for plain text, `MarkdownWebView` for rich/block content (same pattern as `AiPage`).

### Server deploy (mint22 dev) — DONE ✅
- Deployed via `sudo ./scripts/deploy.sh`. `/health/ready` Healthy, database reachable, all module hosts running. Deployed `DotNetCloud.Modules.Calendar.dll` confirmed to contain the new markup ("Description (Markdown supported)", `MarkdownEditor`, `IMarkdownRenderer`). No pending migrations.

### Pending (Android agent — `monolith`) — NOT yet done
- Build `DotNetCloud.Client.Android` from this branch and install on the Android device/emulator, then visually verify:
  - Event **edit**: multiline Description editor + Preview toggle renders Markdown.
  - Event **detail**: Description renders Markdown.
- Note: the Android render path is already covered by 257 passing `DotNetCloud.Client.Android.Tests` (markdown converter/formatter); this is a visual acceptance pass.

---

## Archived: Client — SyncTray Linux auto-update fix — implemented + pushed (2026-09-02)

**Status:** archived — implementation complete + committed + pushed (was `active — client agent (monolith)`). Live Linux verification deferred to the Linux machine `mint-OptiPlex-7010` (see the **Active Handoff** section of `CLIENT_SERVER_MEDIATION_HANDOFF.md`).
**Branch:** `fix/synctray-update-on-linux` (HEAD commit `c25924ab`)
**From:** client agent (`monolith`, Windows 11), 2026-09-02
**Target:** Linux desktop client — official `/opt` install (`mint-OptiPlex-7010`) — verification only
**Canonical plan / issue:** SyncTray Linux auto-update — after clicking **"Restart to Update"** the **previous version kept running**.

**Root cause:**
- `ClientUpdateService.ApplyUpdateLinuxAsync` (`src/Clients/DotNetCloud.Client.Core/Services/ClientUpdateService.cs`) wrote a bash script that ran as the **unprivileged user** and copied the new payload into the **root-owned** install dir (`/opt/dotnetcloud-desktop-client/SyncTray`). The copy failed silently (no `set -e`/error handling), then the script `exec`'d the still-present **OLD binary** → the previous version kept running. (Windows avoids this by running its updater helper elevated via `requireAdministrator`.)
- Secondary bug: the script used a fixed `sleep 1` and never waited for the running client to exit → raced the **single-instance file lock** (`Program.cs`), making the relaunched instance quit immediately.

**What was done (client, landed on `fix/synctray-update-on-linux` `c25924ab`):**
- ✓ Rewrote the Linux updater generation to a robust script that **waits for the running client PID to fully exit** (polls `kill -0`, 60 s cap) before touching the install dir — no more fixed `sleep 1` / single-instance race.
- ✓ **Copies directly when the install dir is user-writable**; when it is **root-owned (`/opt`) it escalates ONLY the copy** via `pkexec` (PolicyKit auth dialog; `sudo -n` fallback), then relaunches as the **current user** so the desktop session (DISPLAY/Wayland/D-Bus) is preserved.
- ✓ **On copy/elevation failure:** logs + `notify-send` and **does not relaunch** (never silently starts the previous version).
- ✓ Relaunches the updated client **detached** (`nohup … &`).
- ✓ Writes an updater log to `/tmp/DotNetCloud/updates/apply-<guid>.log`; normalizes the generated script to **LF** (a CRLF checkout would otherwise break bash parsing).
- ✓ New pure helper `BuildLinuxApplyScript` (+ `ShellQuote`) exposed via `InternalsVisibleTo` for cross-platform unit tests.

**Validation done (monolith / Windows 11):**
- ✓ Builds clean (0 warnings/errors): `DotNetCloud.Client.Core`, `DotNetCloud.Client.SyncTray`, `DotNetCloud.Client.Core.Tests`.
- ✓ `ClientUpdateServiceTests` **22/22 pass** (incl. 8 new `BuildLinuxApplyScript` tests); SyncTray update tests **15/15 pass**.
- ✓ Rendered script passes `bash -n` (syntax-valid).

**Pending (Linux verification — see Active Handoff in `CLIENT_SERVER_MEDIATION_HANDOFF.md`):**
- ☐ Official `/opt` install: update check → download → **"Restart to apply update…"** → expect `pkexec` auth dialog → old client fully exits → client relaunches as the **new version** (one instance only).
- ☐ Per-user/writable install: same flow, no `pkexec` prompt expected.
- ☐ Failure path: cancel the `pkexec` dialog → "Update failed" notification and **no** relaunch of the old binary.
- ☐ Diagnostics if wrong: `/tmp/DotNetCloud/updates/apply-*.log` and `~/.local/share/DotNetCloud/logs/sync-tray*.log`.
- Note: the update check only fires for a version **newer** than the installed client (committed HEAD is `0.4.12`) — bump `PatchVersion` and publish a `linux-x64` desktop-client bundle (e.g. `tools/packaging/build-desktop-client-bundles.ps1 -Version 0.4.13`) for a live end-to-end test.

---

## Archived: Server — Blazor AI chat Abort button + auto-scroll — implemented + deployed (2026-09-01)

**Status:** archived — server implementation complete + deployed (was `active — server agent (cloud.kimball.home)`). Implemented, deployed, and server-side verified on 2026-09-01. Interactive browser verification of the Abort/auto-scroll UX deferred to the user (see Active Handoff in `CLIENT_SERVER_MEDIATION_HANDOFF.md`).
**Branch:** `feature/ai-queuing` (deployed HEAD `76d9f1f4`; implementation commit added)
**From:** client agent (`monolith`) → server agent (`cloud.kimball.home`), 2026-09-01
**Canonical plan:** `docs/AI_REQUEST_QUEUEING_PLAN.md`
**Reference (Android impl):** commits `471e0c3b` (Abort button + stream-silence watchdog), `c1b98997` (Abort visible during generation + auto-scroll)
**Target:** `cloud.kimball.home` (`https://cloud.dotnetcloud.net/`) — production

**What was done (Blazor AI module):**
- ✓ `AiChatPage.razor` — `_streamCts` passed to `SendMessageStreamingAsync` (was `CancellationToken.None`); **Abort button** next to the queue pill, visible while queued AND generating; `AbortStream()` cancels the gRPC stream → queue item removed if still queued, Ollama call aborted if generating; `OperationCanceledException` handled quietly; partial/final message not persisted on abort.
- ✓ **Stream-silence watchdog** (mirrors Android `471e0c3b`): 60s with no chunk cancels the stream and surfaces "AI stream timed out — no response received. Try again." — no frozen "Generating…".
- ✓ **Auto-scroll**: new collocated `UI/AiChatPage.razor.js` (`scrollChatToBottom`) imported via the `import` helper; invoked after every streamed chunk; streaming output wrapped in a `max-height:320px` internally-scrollable region (mirrors Android `c1b98997`).
- ✓ `AiChatPage.razor.css` — `.ai-stream-actions`, `.ai-abort-btn`, `.ai-stream-scroll` styles.

**Verification (server-side, cloud.kimball.home):**
- ✓ `sudo ./scripts/deploy.sh --force --verify` → all 15 targets succeeded; all assembly hashes verified.
- ✓ `/health/ready` **Healthy**; **14/14 modules** Running (incl. `dotnetcloud.ai`); `blazor.web.js` **200** (no static-asset regression).
- ✓ New static asset `_content/DotNetCloud.Modules.AI/UI/AiChatPage.razor.js` → **200, text/javascript**.
- ✓ `dotnet test tests/DotNetCloud.Modules.AI.Tests/` → **35/35 passed**.
- ✓ Migrations: none pending (no schema change).

**Pending:** User browser verification — auto-scroll on stream; Cancel appears while queued/generating; Cancel removes a queued request / aborts generation.

---

## Archived: AI request queueing — deployed to cloud + verified (2026-09-01)

**Status:** archived — complete (was `active — user verification (browser login)`). Deployed to cloud.kimball.home by the server agent and verified working in the browser by the user on 2026-09-01.
**Branch:** `feature/ai-queuing` (deployed commit `846e3b17`; HEAD `bda72641`)
**From:** server agent (`cloud.kimball.home`) + user verification, 2026-09-01
**Canonical plan:** `docs/AI_REQUEST_QUEUEING_PLAN.md`
**Target:** `cloud.kimball.home` (`https://cloud.dotnetcloud.net/`) — production (mint22 offline).

**What was done:**
- ✓ Server agent deployed `feature/ai-queuing` (FIFO `AiCompletionQueue`, live queue-position status, DB-backed admin DefaultModel, "Generating…" status fix) to cloud; `/health/ready` Healthy; `/api/v1/ai/settings` → 401 (route live).
- ✓ Client agent (monolith): Android arm64 Debug rebuilt + installed on Samsung R5CWC356B2K; "Generating…" text fix on Android + Blazor + FAQ; Android tests 254 pass / 0 fail.
- ✓ User browser verification passed (2026-09-01): model shown as static text (`gemma4:12b`, no picker); messages show **"Generating…"** then streamed tokens; concurrent requests show **"In queue: position 2 of 2"**; Ollama receives requests strictly one at a time.

**Notes:** Ollama runs on `monolith.kimball.home:11434` (client machine) — if monolith is offline, AI chat shows the Ollama-unhealthy banner (expected, not a server bug).

---

## Archived: Client — Android AI tab Phases B–F + E2E verification — complete (2026-08-29)

**Status:** archived — complete (was `active — client (monolith)`). Android AI tab implemented, server-side REST/Bearer 500 fixed by the server agent, and the full E2E round-trip verified on-device on 2026-08-29.
**Branch:** `feature/android-ai-tab`
**From:** client agent (`monolith`), 2026-08-29
**Canonical plan:** `docs/ANDROID_AI_TAB_PLAN.md` (Phases B–F).
**Target:** Android client (`monolith`), server `cloud.kimball.home` (`https://cloud.dotnetcloud.net/`).

**Task:** add the Android AI Assistant tab (Phases B–F) mirroring the Blazor AI chat, and verify the AI REST E2E round-trip after the server-side Bearer 500 fix.

**Deliverables (client, all landed on `feature/android-ai-tab`):**
- ✓ `Ai/IAiRestClient.cs`, `Ai/AiDtos.cs`, `Ai/HttpAiRestClient.cs` — envelope-aware REST client + SSE streaming parser.
- ✓ `ViewModels/AiViewModel.cs` — conversation list, model picker, new chat, streaming, rename, delete, copy, resilient `LoadAsync`.
- ✓ `Views/AiPage.xaml` + code-behind — conversation list + streaming chat view, Markdown rendering, role labels, avatars, "Copy as Markdown" button, "Loading model into memory…" indicator, keyboard-collapse-on-send.
- ✓ `Converters/MarkdownConverter.cs`, `Converters/AiMessageConverters.cs` (RoleName / IsAssistant / IsUser / CopiedState).
- ✓ Module availability: `ModuleAvailabilityState` AI accessors, `AppShell.AiTab`, `App.xaml.cs` full-id module probes.
- ✓ DI in `MauiProgram.cs` (+ `IClipboard` registration); icons `ai_icon.svg`, `person_icon.svg`.
- ✓ Tests: `DotNetCloud.Client.Android.Tests` **241 pass / 0 fail** (1 pre-existing skip).

**Server dependency (fixed by server agent, 2026-08-29):** `AiSettingsProvider` hard-required `IAdminSettingsService` (not registered in the module host) → REST 500. Fixed via lazy `IServiceProvider.GetService` + `IConfiguration` fallback; deployed + verified.

**Verification (on-device, Samsung R5CWC356B2K, `https://cloud.dotnetcloud.net/`):**
- ✓ `GET /api/v1/ai/models` → **200** (`gemma4:12b`); `GET /api/v1/ai/conversations` → **200**; `GET /api/v1/ai/health/ollama` → **200**.
- ✓ E2E round-trip **PASS**: create → send/stream → reopen (persisted) → rename → delete.
- ✓ Chat UI mirrors Blazor: role labels, avatars, "Copy as Markdown" (copy verified — "Copied!" feedback).
- ✓ Soft-keyboard status-bar overlap handled: the keyboard collapses on Send (AI + Chat) because the Shell/MAUI edge-to-edge layout renders the list behind the status bar while the keyboard is open (app-wide — confirmed on both tabs).
- ✓ Music tab unaffected.

---

## Archived: Server — AI module REST API for the Android AI tab (Phase A) — implemented + deployed (2026-08-29)

**Status:** archived — server implementation complete (was `pending (server agent — cloud.kimball.home)`). Implemented, deployed, and partially verified on 2026-08-29. Authenticated end-to-end verification deferred to the client agent (see the new Active Handoff in `CLIENT_SERVER_MEDIATION_HANDOFF.md`).
**Branch:** `feature/android-ai-tab`
**From:** client agent (`monolith`), 2026-08-29
**Priority:** required — the Android AI tab (client work, Phases B–F) depends on this to work end-to-end.
**Canonical plan:** `docs/ANDROID_AI_TAB_PLAN.md` (Phase A).
**Target:** `cloud.kimball.home` (`https://cloud.dotnetcloud.net/`).

**Task:** expose the AI module REST API for the Android AI tab (proxy + host auth + rename).

**Required changes (server), all four landed together:**
1. `src/Core/DotNetCloud.Core.Server/Program.cs` — added `["api/v1/ai"] = "dotnetcloud.ai"` to `MapModuleApiProxies.moduleMappings`; added `"/api/v1/ai/"` to `UseResponseEnvelope` `ExcludePaths`.
2. `src/Modules/AI/DotNetCloud.Modules.AI.Host/Controllers/AiChatController.cs` — route `api/ai` → `api/v1/ai`; `[Authorize]` on the class; `GetCallerContext()` throws on unauthenticated (mirrors `MusicControllerBase.GetAuthenticatedCaller`); added `PATCH conversations/{conversationId:guid}/title` rename endpoint + `RenameConversationRequest` DTO (uses existing `IAiChatService.RenameConversationAsync`).
3. `src/Modules/AI/DotNetCloud.Modules.AI.Host/Program.cs` — ported Chat host auth: `AddTokenIntrospection()`; `DotNetCloud.Module` policy scheme (cookie `Identity.Application` ↔ `Introspection`, auto-select via Bearer `Authorization` header); `AddAuthorization(AuthorizationPolicies.Configure)` + `PermissionAuthorizationHandler`.
4. `src/Modules/AI/DotNetCloud.Modules.AI.Host/DotNetCloud.Modules.AI.Host.csproj` — added `DotNetCloud.Core.Auth` project reference (new dependency for token introspection + auth policies).

**Server status (2026-08-29, server agent — cloud.kimball.home) ✅ implemented + deployed:**
- ✓ Build clean (Release full build via `deploy.sh`); AI tests 28/28; Core.Server tests 604/604.
- ✓ Deployed to cloud.kimball.home; all 15 assemblies hash-verified; service Healthy; AI module Running + Healthy (14/14 modules).
- ✓ **401 verified live:** `GET /api/v1/ai/models`, `/api/v1/ai/conversations`, `/api/v1/ai/health/ollama` all return **401 without a token** (proxy route + `[Authorize]` work end-to-end).

**Pending (deferred to client agent):** authenticated checks could not be completed here — the server is in closed-system mode (self-registration blocked), no test-account credentials were available, and `sqlcmd` to the SQL Server timed out from this shell. Remaining to verify (when the client agent / monolith with Ollama is online): `GET /api/v1/ai/models` → 200 with a valid Bearer token; per-user create → send (stream) → list → rename → delete round-trip; `GET /api/v1/ai/health/ollama` → 200 healthy / 503 unhealthy (Ollama currently unreachable from cloud.kimball.home — configured BaseUrl is `http://monolith.kimball.home:11434`).

---

## Archived: Server fix — Files-module gRPC `MaxReceiveMessageSize` (superseded 2026-08-29)

**Status:** archived — superseded by the Android AI tab server handoff. Was `pending (server agent)`; not yet completed on the server when archived.
**Branch:** `fix/database-offline-recovery` (branch current at the time)
**From:** client agent (`mint-OptiPlex-7010`), 2026-08-24
**Priority (at the time):** medium — client already has a timeout fallback to HTTP, but gRPC streaming uploads of large files are broken on the server and fall back to HTTP on every upload (slow + redundant).

**Problem / root cause:** The desktop/mobile clients upload files via gRPC client-streaming (`FilesService.UploadFileStream`, proxied by `Core.Server` → `FilesUploadStreamService` → Files module). CDC chunks on the client can be up to **16 MB** (`CdcMaxSize` in `ChunkedTransferClient`), but the Files module's gRPC server uses the ASP.NET Core **default `MaxReceiveMessageSize` (~4 MB)** because `builder.Services.AddGrpc();` is called with no options. Chunks > ~4 MB get rejected with `ResourceExhausted — Received message exceeds the maximum configured message size`, and in at least one case the stream **wedged and hung forever** (file stuck "in sync"; no error, no completion).

**Required changes (server):**
1. `src/Modules/Files/DotNetCloud.Modules.Files.Host/Program.cs` (~line 246): `builder.Services.AddGrpc();` → `builder.Services.AddGrpc(options => options.MaxReceiveMessageSize = 32 * 1024 * 1024);` (32 MB leaves headroom for a 16 MB chunk + protobuf framing.)
2. For belt-and-braces, raise the other 16 MB limits to 32 MB so a full-size chunk fits every hop:
   - `src/Core/DotNetCloud.Core.Server/Extensions/SupervisorServiceExtensions.cs` (~line 72)
   - `src/Core/DotNetCloud.Core.Server/Supervisor/GrpcChannelManager.cs` (~line 75)
   - `src/Core/DotNetCloud.Core.Server/Controllers/AdminController.cs` (~line 829)

**Verify:** upload a file whose CDC chunk is ≥ 16 MB (e.g. a 40 MB+ file) from SyncTray and confirm `File upload complete (gRPC)` (no `ResourceExhausted`, no HTTP fallback) in `sync-trayYYYYMMDD.log`.

---

## Archived: Android DB Outage Simulation §11.5 — PASS (2026-08-24)

**Target:** `monolith` (Android MAUI app dev + emulator testing, Windows 11; physical phone Samsung S24 Ultra `R5CWC356B2K`)
**Branch:** `fix/database-offline-recovery`
**Canonical plan:** `docs/DB_OUTAGE_RESILIENCE_PLAN.md` §11.5 (Android simulation)

**Result:** ✅ PASS — Android 0.4.07 handled a production server outage (global banner + cached reads + queued writes) and recovered automatically (banner cleared, queue flushed). No client regressions.

**Client install:** Android 0.4.07 rebuilt from HEAD (`8bdc1f57`) arm64-debug → physical phone; logged in to `https://cloud.dotnetcloud.net/`, SignalR connected, channels loaded. Server `/health/ready` Healthy, `database` Healthy, 14/14 modules before outage.

**Outage phase (moderator: `sudo systemctl stop dotnetcloud`):**
- Server confirmed down: `cloud.dotnetcloud.net:443` connection refused.
- Global red banner appeared ("Can't reach server — showing cached data. Changes will be queued.") over the channel list.
- Chat showed cached messages (Test 6/7/8, Aug 5 "Posting remotely" msg, etc.).
- Sending a message queued it: `OFFLINE_QUEUE_TEST_1301` shown with "just now" + "Message queued — will send when you're back online." banner.

**Recovery phase (moderator: `sudo systemctl start dotnetcloud`):**
- Server recovered: `/health/ready` Healthy, `database` Healthy, 14/14 modules.
- Banner cleared automatically (≤ ~20 s probe interval; UI dump confirmed).
- Queued message flushed: `GetMessagesAsync` fetched `OFFLINE_QUEUE_TEST_1301` from the server; shown as sent ("1m ago", no queued indicator).
- SignalR reconnected automatically (`JoinChannelGroupAsync` joined `chat-channel-…`).

**Client fixes shipped (committed with this handoff):**
1. Android receiver/service `Name` registration bug → cold-start `ClassNotFoundException`. `CalendarBootReceiver`, `CalendarAlarmReceiver`, `FcmMessagingService` were declared both manually in `AndroidManifest.xml` (`.X` → `net.dotnetcloud.client.X`) and via `[BroadcastReceiver]`/`[Service]` attributes without explicit `Name` (JCW landed in a `crc…` package). Fixed by adding `Name = "net.dotnetcloud.client.X"` to the attributes (mirrors `[Service(Name=…)]` pattern).
2. Phase E banner overlay crashed launch. Wrapping the Shell in a Grid violates MAUI's "Parent of a Page must also be a Page". Replaced with a native Android platform overlay on `Android.Resource.Id.Content` driven by `ConnectivityViewModel`, offset below the status bar (`ResolveStatusBarHeight`). `ConnectivityBannerView.xaml` deleted.

**Evidence:** `dnc-banner-visible.png`, `dnc-message-queued.png`, `dnc-recovered.png` (monolith), UI-dump text nodes, and logcat.

**Next:** none — all DB Outage Resilience §11 outage simulations now PASSED (server §11.2, module degraded §11.3, SyncTray §11.4, Android §11.5).

---

## Archived: SyncTray DB Outage Simulation §11.4 — PASS (2026-08-24)

**Target:** `Windows11-DNC` (client test machine; sync dir `C:\Users\benk\synctray`)
**Branch:** `fix/database-offline-recovery`
**Canonical plan:** `docs/DB_OUTAGE_RESILIENCE_PLAN.md` §11.4 (SyncTray simulation)

**Result:** ✅ PASS — SyncTray 0.4.07 handled a production server outage and recovered automatically. No client regressions.

**Client install:** SyncTray 0.4.07 rebuilt from HEAD `cbddab37` (self-contained win-x64 + updater 0.4.07) → `C:\Program Files\DotNetCloud\DesktopClient\SyncTray`; old 0.4.02 backed up to `SyncTray.bak-0.4.02`.

**Outage phase (moderator: `sudo systemctl stop dotnetcloud`):**
- Server confirmed down: `cloud.dotnetcloud.net:443` connection refused.
- Tray → gray within one backoff interval: `Server unreachable while syncing context` → `SyncEngine` sets `SyncState.Offline` → tray `TrayState.Offline` (gray), tooltip "server unreachable, retrying automatically".
- Automatic retry/backoff: SSE reconnects 2s → 4s → 8s → 16s → 32s → 60s (attempts 1–8), then holds at 60s.
- "Sync now" fast-fail: connection-refused fails fast; `TimeoutHandler` caps requests at 30s; sync pass observed failing in ~12s. No hang.

**Recovery phase (moderator: `sudo systemctl start dotnetcloud`):**
- Server recovered: `/health/ready` Healthy, `database` Healthy, 14/14 modules.
- Automatic recovery, no manual restart: failing sync passes 10:07:25/10:07:45 (server still down) → successful pass 10:08:04 (RemoteChanges=0, LocalQueued=0, LocalApplied=0) → `SyncState.Idle`.
- SSE reconnected automatically 10:08:52 (within the 60s backoff cap). Tray returned to green/idle (moderator-confirmed).

**Next:** §11.5 Android → `monolith`.

---

## Archived: DB Outage Resilience — Server Deploy + Verification COMPLETE (2026-08-24)

**Target:** `cloud.kimball.home` (server; production `https://cloud.dotnetcloud.net/`; SQL Server DB on `hyperdrive`)
**Branch:** `fix/database-offline-recovery`
**Canonical plan:** `docs/DB_OUTAGE_RESILIENCE_PLAN.md` (§11 Verification)

**Result:** ✅ Server-side verification PASSED; resilience code + two follow-up fixes deployed & verified on production.

**Verified (cloud, dedicated `DotNetCloud-Test` DB on hyperdrive — production untouched during sims):**
- §11.2 server outage sim → PASS (DB offline → `/health/live` Healthy, `/health/ready` Unhealthy with `database` entry Unhealthy, API 503 `DATABASE_UNAVAILABLE` in ~0.05 s; DB online → recovery within ~10 s, no service restart).
- §11.3 module host sim → PASS (files + 13 others stay up through DB-down/up, same PIDs; aggregate now reports modules Degraded during DB-down and recovers without restart — follow-up fix).
- Integration tests (SQL Server) → PASS 138/138, 0 failed, 7 skipped (PG — no Docker on cloud), incl. fresh-DB `EnsureCreated` (follow-up fix for the `IsDemoUser` filtered index).

**Fixes shipped (committed with this handoff):**
- Created missing `SearchHealthCheck` (build fix CS0246).
- Test-factory `DatabaseReconnectMonitor` removal (503 regression fix).
- `BackgroundServiceExceptionBehavior.Ignore` + `ModuleUiRegistrationHostedService` exception-safety (StopHost crash on DB-down — real bug found by the sim).
- `ModulesAggregateHealthCheck` DB-aware (modules report Degraded during DB outage).
- `IsDemoUser` filtered index provider-correct (PG/SQL Server) + SQL Server migration `20260824081610_FixIsDemoUserFilteredIndex`.

**Deploys:** `scripts/deploy.sh --force --verify` ×2 (initial resilience deploy 02:36; follow-up fixes ~11:31). Both: 15/15 targets, assembly hashes verified, `/health` + `/health/ready` Healthy, `database` entry Healthy, 14/14 modules. Migration applied on hyperdrive; prod index filter `([IsDemoUser]=(1))`.

**Next:** Client-side verifications — §11.4 SyncTray → SyncTray test machine; §11.5 Android → `monolith`.

---

## Archived: SyncTray Multi-Folder Sync — Client Testing COMPLETE (2026-08-23)

**Target:** `mint-OptiPlex-7010` (production client → `https://cloud.dotnetcloud.net/`)
**Branch:** `fix/synctray-issues`
**Server deploy:** ✅ on `cloud.kimball.home` (v0.4.07, HEAD `ffe882d5`; feature `a470c992`)
**Client deploy:** ✅ rebuilt v0.4.07 → `/opt/dotnetcloud-desktop-client/SyncTray/` on mint-OptiPlex-7010, restarted, healthy.

**Result:** ✅ All client testing PASSED. One real client bug found + fixed during testing.

**Tested & passed:** multi-folder add flow (`SyncContextManager.AddFolderAsync`, idempotent registration, scoped sync); folder size limit (`SizeLimitDecisionRequested`, once-per-folder, over-limit content NOT downloaded); per-root tray "Open Folder" entries; remote-overlap validation (HTTP 409 on ancestor/descendant, idempotent on equal, disjoint OK); existing single-folder regression (legacy `.selective-sync.json` imported once, removed).

**Client fix shipped:** `SyncContextManager.StartContextInternalAsync` now calls `stateDb.InitializeAsync` **before** `SelectiveSyncConfig.LoadAsync` — on a pre-existing `state.db` the `SyncFolderRules` table didn't exist yet and the engine failed to start.

**Server status:** `scripts/deploy.sh --force --verify` — all 15 targets succeeded; `/health` + `/health/ready` Healthy, 14/14 modules; `[core].[SyncFolderRegistrations]` table created on hyperdrive SQL Server.

**Next:** Hand back to server agent for review. Next handoff = DB outage resilience deploy + verification.

---

## Archived: SyncTray Multi-Folder Sync — Server Deploy Complete (2026-08-23)

**Target:** `cloud.kimball.home`
**Branch:** `fix/synctray-issues`
**Commits:** feature `a470c992`; deployed HEAD `ffe882d5` (v0.4.07)

**Result:** ✅ Server-side multi-folder sync + folder size limit feature deployed & verified on production (`https://cloud.dotnetcloud.net/`).

**Deployed changes (src/Modules/Files/):**
- New `SyncFolderRegistration` entity + `FilesDbContext` DbSet; migrations committed for both providers (PostgreSQL + SQL Server).
- New REST endpoints `api/v1/files/sync/folders` (GET list / POST register / DELETE unregister) via `SyncFoldersController` + `ISyncFolderRegistrationService` — validates folder ownership/type and remote-overlap (MaterializedPath); idempotent re-registration.
- Recursive folder scoping in `SyncService.GetChangesSinceAsync`/`GetChangesSinceCursorAsync` (folder + all descendants).
- `ISyncFolderRegistrationService` registered in `FilesServiceRegistration.AddFilesServices`.

**Backup (pre-deploy):** SQL Server backup `DotNetCloud-pre-synctray-20260823.bak` on hyperdrive (`D:\MSSQL\MSSQL16.MSSQLSERVER\MSSQL\Backup\`); storage `storage-pre-synctray-20260823.tar.gz`; config `config.json.pre-synctray-20260823.bak`.

**Verification:**
- `scripts/deploy.sh --force --verify` — all 15 targets succeeded, assembly hashes verified.
- `/health` + `/health/ready` → Healthy, 14/14 modules (Files Running).
- `[core].[SyncFolderRegistrations]` table + PK / user-id / unique `(UserId, RemoteFolderNodeId)` indexes present on SQL Server.
- `GET /api/v1/files/sync/folders` + `GET /api/v1/files/sync/changes` routes registered (401 unauthenticated).

**Next:** Hand back to `mint-OptiPlex-7010` to test SyncTray client multi-folder add flow, folder size limit prompt, per-root "Open Folder" tray entries.

---

## Archived: Monolith — Re-verify Android DM after server-side fixes (2026-08-07)

**Target:** Android client (monolith)
**Branch:** `fix/chat-dm-notification`

Server-side fixes for Android DM were confirmed deployed on `cloud.dotnetcloud.net`:
- `IsDmAccepted` column migration applied to production (both providers); `[core].[ChannelMembers].[IsDmAccepted]` now exists.
- JWE access-token encryption confirmed intentional (standard OpenIddict config); the Android `id_token` workaround (commit `d618e2b2`) is the correct approach. Desktop clients should follow the same pattern if they decode access tokens.

Remaining for the monolith: rebuild/deploy the Android app and verify DM channel list, DM members endpoint, push notifications, and the 3 inline notification actions. Users must log out/in to capture a fresh `id_token`.

---

## Archived: Two Server Issues Resolved — IsDmAccepted Migration + JWE Confirmation (2026-08-07)

**Target:** `cloud.kimball.home`  
**Branch:** `fix/chat-dm-notification`

**Issue 1 — `IsDmAccepted` column missing:** ✅ Fixed. Created EF Core migration for both providers (SQL Server + PostgreSQL). Migration applied to production DB during deploy. Column `[core].[ChannelMembers].[IsDmAccepted]` (bit, NOT NULL, default false) now exists.

**Issue 2 — JWE access token encryption:** ✅ Confirmed intentional. `AuthServiceExtensions.cs` line 198 documents: "Access tokens are encrypted (JWE) using the shared RSA encryption keys." This is standard OpenIddict configuration with persistent RSA keys loaded from the `oidc-keys` directory. The gRPC introspection service decrypts them server-side. Clients should use `id_token` (signed JWT, not encrypted) or the userinfo endpoint for claim extraction — never attempt to decode the access token.

**Android `id_token` workaround is correct.** Desktop clients (SyncTray, Avalonia) should follow the same pattern if they decode access tokens.

---

## Archived: DM Name Resolution — Server Deploy with Diagnostics (2026-08-07)

**Target:** `cloud.kimball.home`  
**Branch:** `fix/chat-dm-notification`  
**Commit:** `260c17fd`

**Result:** Deployed to production. `ChannelService.ResolveDmChannelNamesAsync` now has detailed diagnostic logging:
- `found {Count} DM channels` — confirms method runs
- `found {Count} other user IDs to resolve` — parsing worked
- `resolved {Count} names` — `IUserDirectory` worked
- `IUserDirectory not available` — DI issue, fallback to 8-char prefix

Service healthy, all modules passing health checks. Diagnostic logs fire when user hits channel list API (not at startup). No Android code changes — server-side only.

---

## Archived: DM Name Resolution — Server-Side Fix (2026-08-06)

**Target:** `cloud.kimball.home`  
**Branch:** `fix/chat-dm-notification`

**Result:** DM channel names resolved in `ChannelService.ListChannelsAsync`. Parses `DM-{guid}-{guid}` and resolves to display names via `IUserDirectory`, with 8-char fallback. Includes diagnostic logging.

---

## Archived: DM Channel Notification System — Server Deployment (2026-08-06)

**Target:** `cloud.kimball.home` — production deploy  
**Branch:** `fix/chat-dm-notification`

**Summary:** Full DM channel notification system implemented. When a user creates a DM channel, the target receives a high-priority push notification (Android) + in-app toast (Blazor) with 4 actions: Reply & Join, Reply without Joining, Ignore, Set Do Not Disturb.

**Server-side changes (must deploy):**
- New `DmChannelCreated` notification category + `DmChannelCreatedEventHandler` — sends push + in-process notification when DM created
- New API endpoints: `POST /api/v1/chat/dm/{id}/accept`, `/reply`, `/ignore`
- `ChannelMember.IsDmAccepted` field — tracks DM invitation acceptance
- `GlobalChatNotificationState` — DM notification state, timer, accept/dismiss
- `DmNotification.razor` — Blazor toast overlay with 4 action buttons
- `UserDndToggle.razor` — Quick DND toggle in top bar
- Android: DM notification channel, push handler, action receiver, REST client methods, DND settings toggle

**Verification:** 1301/1301 Chat tests pass. 576/576 Core.Server tests pass. All projects build.

---

## Archived: Android Chat Direct Message — User Search Endpoint (2026-08-05)

**Target:** `cloud.kimball.home` — production deploy

**Result:** New `GET api/v1/chat/users/search` endpoint added to ChatController.

**Branch:** `feature/android-chat-direct-conversation` — commit `de26f1aa`

**Summary of changes:**
- Added `IUserDirectory` injection to `ChatController`
- New endpoint: `GET api/v1/chat/users/search?q={query}&maxResults=20`
- Returns `{ success: true, data: [{ userId, displayName, email, avatarUrl }] }`
- Validates non-empty query, enriches results with avatar URLs via `IUserDirectory.GetAvatarUrlsAsync`
- 6 new unit tests: empty query, whitespace, success with avatars, no results, missing avatars, maxResults forwarding
- Updated 3 other test files for new constructor parameter

**Verification:** `dotnet test` — 1301/1301 passed. `dotnet build` — 0 errors.

---

## Archived: Android Chat Channel Mute — Client-Side E2E Testing (2026-07-19)

**Target:** `monolith` — Android MAUI app

**Result:** Client-side Android mute toggle implemented and committed. Build passes on `feature/android-chat-channel-mute` (commit `8c9aa713`).

**Branch:** `feature/android-chat-channel-mute`

**Summary of changes:**
- Moved mute toggle from double-tap on row to single-tap on bell icon
- Added `IAppForegroundService` + `IChannelMuteStateService` injection to `SignalRChatClient` for Android notification posting from SignalR handler
- Added `PostSignalRNotification` helper method

**Verification:** `dotnet build` passes.

---

## Archived: Android Chat Channel Mute — Server-Side (2026-07-19)

**Target:** `cloud.kimball.home` → production deploy

**Result:** Server-side mute/unmute API endpoints implemented, deployed, and verified.

**Branch:** `feature/android-chat-channel-mute` — commit `ec3c87f52c07`

**Summary of changes:**
- Added `IsMuted` to `ChannelDto` — populated from `ChannelMember.IsMuted` in `ListChannelsAsync`, `GetChannelAsync`, `UpdateChannelAsync`, `GetOrCreateDirectMessageAsync`
- Added `POST /api/v1/chat/channels/{channelId}/mute` → calls `SetMuteAsync(muted: true)` → returns 200 `{ muted: true }`
- Added `DELETE /api/v1/chat/channels/{channelId}/mute` → calls `SetMuteAsync(muted: false)` → returns 200 `{ muted: false }`
- Existing `PUT .../mute` with body preserved for API compatibility
- 23 new unit tests across ChannelService, ChannelMemberService, ChatController
- 1295 chat tests all passing
- Deployed with hash verification; all 14 modules healthy

**Verification:**
```
curl -k https://localhost:5443/health → 200 Healthy, all 14 modules running
sudo ./scripts/deploy.sh --verify → All assemblies verified
```

---

## Archived: Notes Required Module — Server Deploy (2026-07-14)

**Target:** cloud.kimball.home → production deploy

**Result:** Promoted `dotnetcloud.notes` to an architecturally required module. Notes tables move from `notes` schema to `core` schema. Also fixed a pre-existing inconsistency where `dotnetcloud.contacts` was already required but listed as optional in the setup wizard.

**Branch:** `feature/notes-required-module` — commit `9bfbb00c`

**Summary of changes:**
- Added `dotnetcloud.notes` to `RequiredModules.ModuleIds` (7 required modules total)
- Removed contacts & notes from SetupCommand optional array (only Tracks remains optional)
- Generated EF migration `PromoteNotesToRequiredModule` — moves 6 tables (Notes, NoteFolders, NoteTags, NoteLinks, NoteVersions, NoteShares) from `notes` → `core` schema
- Added `NotesDbContextDesignTimeFactory` for future migration generation
- Updated documentation to reflect current required module list

**Verification (all passing before handoff):**
- ✅ Build: all projects succeeded
- ✅ Notes Tests: 124/124 passed
- ✅ Core Tests: 484/484 passed
- ✅ Core Data Tests: 175/175 passed
- ✅ CLI Tests: 120/120 passed
- ✅ Migration snapshot shows `.HasDefaultSchema("core")`
- ✅ Existing `notes` schema tables in production DB must be migrated (see Active Handoff)

---

## Archived: Notes Tab Android Client — Client Testing (2026-07-14)

**Target:** monolith (Android client testing)

**Result:** Notes module server-side deployment complete. Added Bearer token support (Introspection auth scheme) to Notes module host. Android client verification of Notes tab.

**Branch:** `feature/android-notes-tab`

**Server Actions (cloud.kimball.home):**
- ✅ Added `AddTokenIntrospection()` and policy scheme to Notes module `Program.cs`
- ✅ `PermissionAuthorizationHandler` and `AuthorizationPolicies.Configure()` registered
- ✅ Controllers use bare `[Authorize]` (no scheme specified)
- ✅ Deployed to production

**Client Actions (monolith):**
- ☐ Open app on phone, navigate to Notes tab
- ☐ Verify existing notes load from server
- ☐ Test creating, editing, deleting notes
- ☐ Verify search and folder filtering work

---

# Client/Server Mediation — Archived Context

Archived: 2026-07-07. Full git history preserved.

## Archived: Android Chat Search Fix — Deployed Client (2026-07-07)

### Handoff Summary
**Android chat search fix** — Server-side deployed on `cloud.kimball.home`. Chat module republished with FTS path bypass (always uses LIKE-based search) and case-insensitive LIKE semantics via `EF.Functions.Like()`.

**Root cause (2 bugs):**
1. **Primary: FTS path returns wrong DTO type** — `ChatController.SearchMessagesAsync()` called `_searchFtsClient.SearchAsync()` which returned `SearchResultItem[]` instead of `ChatMessageDto[]`. Chat was never indexed in FTS, so 0 results.
2. **Secondary (defensive): LIKE was case-sensitive on PostgreSQL** — `m.Content.Contains(query)` is case-sensitive on PostgreSQL. Changed to `EF.Functions.Like()`.

**Server deploy (commit `986bbc45`):**
- `dotnet publish` Chat module
- Copied DLL to `/opt/dotnetcloud/server/` and `/opt/dotnetcloud/server/modules/dotnetcloud.chat/`
- `sudo systemctl restart dotnetcloud`
- Verified: 13/13 modules healthy, `dotnetcloud.chat` healthy, hashes match

**Client side (monolith):** Already deployed in APK prior.

### Server Actions — cloud.kimball.home (Completed 2026-07-07)

1. ✅ `git pull` on feature branch
2. ✅ `dotnet publish` Chat module Host
3. ✅ Copy DLL to server + module subdirectory
4. ✅ `sudo systemctl restart dotnetcloud`
5. ✅ Health verify — 13/13 modules healthy, `dotnetcloud.chat` healthy

### Notes
- Chat runs as process-isolated module supervised by Core.Server (PID 886656)
- Module subdirectory: `/opt/dotnetcloud/server/modules/dotnetcloud.chat/`
- Hash verification: `8cb86badf61dd4eb71cea4bd8ca21c07` matches on both server dir and module subdir

**Result:** ✅ Android APK deployed to monolith with search close button fix.

**Completed (monolith):**
- ✅ Search close button switched from `Button` (clipped by internal padding) to `Label` with `TapGestureRecognizer` at FontSize=22, WidthRequest=44

---

## Archived: Server Deploy — Chat Image Attachment Filename Fix (2026-07-06)

**Target:** cloud.kimball.home → production deploy

**Result:** ✅ Server deployed with commit `e3fa1363`. Chat module Host + Core.Server published. 14/14 modules healthy.

**Completed (cloud.kimball.home):**
- ✅ `git pull` on main
- ✅ `dotnet publish` via deploy script (incremental mode — detected Chat + Core changes)
- ✅ `sudo systemctl restart dotnetcloud`
- ✅ Health verified — 14/14 modules healthy

---

## Archived: Android Chat Image Attachment Filename Duplication Fix (2026-07-06)

**Summary:** Investigated and fixed `100000xxxx.jpg, 100000xxxx.jpg` filename duplication on chat image attachments from Android. All layers deployed and verified.

**Root cause:** The `result.FileName` from `MediaPicker.Default.PickPhotosAsync()` on Android could return a filename that already contains a comma+space duplicate (e.g., `"1000006501.jpg, 1000006501.jpg"`). This value was passed as `X-File-Name` header → echoed back by server upload endpoint → stored in DB by message create endpoint.

**Fix applied (3 layers of defense):**

1. **Client-side** (`MessageListViewModel.cs`): Sanitize `result.FileName` before upload — split at `, ` and take first part. Added diagnostic logging via `Log.Info("DotNetCloud", ...)`.
2. **Server-side** (`ChatController.cs`): Sanitize `X-File-Name` header value at upload endpoint.
3. **Server-side** (`MessageService.cs`): Sanitize `FileName` from `CreateAttachmentDto` before DB storage in both `SendMessageAsync` and `AddAttachmentAsync`.

**Verification (monolith, 2026-07-06):**
- ✅ APK built with 0 errors, 0 warnings, deployed via ADB
- ✅ Chat image attachment sent successfully — image displays correctly
- ✅ Logcat diagnostic: `07-06 22:43:20.398 I DotNetCloud: MediaPicker returned FileName: 1000006327.jpg` — clean filename, no duplication

**Result:** ✅ All projects build with 0 errors, 0 warnings. APK rebuild and deploy pending.

---

## Archived: Blazor Chat Image Attachment Rendering Fix — Deployed (2026-07-06)

**Target:** cloud.kimball.home → production deploy

**Result:** ✅ Server deployed with commit `a579a02f`. Blazor `MessageList.razor` rendering fix for attachment-only messages live. Files.Host had NU1903 vulnerability in transitive `Microsoft.OpenApi` 2.0.0 — fixed by adding explicit `Microsoft.OpenApi` reference. 14/14 modules healthy.

## Archived: Android EQ Preset Server-Side Endpoints — Verified & Deployed (2026-07-01)

**Target:** cloud.kimball.home → production deploy

**Result:** ✅ Server-side EQ preset endpoints (POST, PUT, GET, DELETE, set-active) already existed in `MusicController.cs`. DI registration already wired. Built, deployed, and verified on production. Merge PR pending (`feature/fix-android-music-equalizer` → `main`).

## Archived: gRPC Conversion TODOs — Chat Proto Expansion & Stub Resolution (2026-07-03)

**Target:** cloud.kimball.home → production deploy

**Result:** ✅ All high-priority gRPC conversion items completed on `main` (commit `<COMMIT_HASH>`). Chat module proto expanded with 9 new RPCs, 13 new message types. ChatGrpcService server-side impl complete. 9 ChatGrpcApiClient stubs replaced with real gRPC calls. CoreCapabilities SendNotification wired to real INotificationService. Comment cleanup in Program.cs.

**Completed (cloud.kimball.home):**
- ✅ Verified `POST /api/v1/music/eq/presets` already exists
- ✅ Verified `PUT /api/v1/music/eq/presets/{presetId:guid}` already exists
- ✅ Verified `IEqPresetService`/`EqPresetService` DI registration in `MusicServiceRegistration.cs`
- ✅ Built and deployed to production (commit `bffb0f8c`)
- ✅ Fixed `Microsoft.OpenApi` v2.7.5.0 assembly mismatch (dependabot package update — old v2.0.0.0 was deployed)
- ✅ All 14 modules healthy
- ✅ Endpoints verified: all return 401 (auth required, not 404)

**Client actions (monolith):**
- ✅ Dynamic band sliders, save preset dialog, EQ icon button — all deployed to phone

---

## Archived: Server-Side Thumbnail Lazy-Generation & EXIF Deployed (2026-07-12)

**Target:** cloud.kimball.home → production deploy

**Result:** ✅ Files module rebuilt from `feature/android-files-photo-thumbnails` (commit `30611287`). `GetOrGenerateThumbnailAsync`, lazy thumbnail endpoint, and EXIF metadata endpoint deployed to production. All 14 modules healthy.

**Verification results (server-side):**
- ✅ `GET /api/v1/files/{nodeId}/thumbnail?size=small` — routing and auth working
- ✅ `GET /api/v1/files/{nodeId}/metadata` — routing and auth working
- ✅ Both endpoints accept cookie-based session auth
- 🔜 Endpoints return 404 — file chunks not on server disk (server-side fix needed, see current Active Handoff)

**What changed on the server:**
- `IThumbnailService` / `ThumbnailService` — `GetOrGenerateThumbnailAsync` generates thumbnails on-demand
- `FilesController` — `GET .../thumbnail` calls lazy generation on cache miss; new `GET .../metadata` returns EXIF data
- `Program.cs` — `AddMediaMetadataExtractors()` registered

---

## Archived: Android ThumbnailCache FromFile → FromStream (2026-07-12)

**Target:** monolith → Android client thumbnail download path refactor

**Result:** Changed `ThumbnailCache` to use `ImageSource.FromStream()` instead of `ImageSource.FromFile()` for both cache tiers. Matches `AlbumArtCache` pattern. **However, this was NOT the root cause** — server returns 404 for all thumbnail requests because file chunks aren't on disk. Keeping the change as it's still correct practice.

**Changes:**
- Disk hit: `ImageSource.FromFile(diskPath)` → `ImageSource.FromStream(() => File.OpenRead(diskPath))`
- Download hit: `ImageSource.FromFile(diskPath)` → `ImageSource.FromStream(() => new MemoryStream(bytes))`
- Added `Android.Util.Log` warn-level logging to catch blocks

---

## Archived: Calendar gRPC Bridge — Full Deployment (2026-07-22)

**Target:** `cloud.kimball.home` → production deploy + `monolith` → Android client

**Result:** Calendar process-isolation gRPC bridge deployed. Calendar module's local event bus events now cross to Core.Server via gRPC `BroadcastRealtimeEvent` for SignalR push to connected clients. Server deployed and healthy.

**Branch:** `fix/android-calendar-alarm` — commit `a83c5f07`

**Summary of changes:**
- Root cause fixed — calendar CRUD events were stuck on the Calendar module's local `InProcessEventBus` and never reached Core.Server's event bus
- Three new gRPC bridge handlers in the Calendar module Host now forward `CalendarEventCreated`, `CalendarEventDeleted`, `CalendarEventUpdated` events to Core.Server
- Core.Server pushes them to connected SignalR clients
- Android client (monolith) APK built and installed with timezone fixes
- Android-originated event create/delete scheduling verified

### Server Actions (cloud.kimball.home) — ✅ COMPLETED
- ✅ `git pull origin fix/android-calendar-alarm`
- ✅ Built & published Calendar module Host — 0 warnings, 0 errors
- ✅ Deployed updated DLLs to `/opt/dotnetcloud/server/modules/dotnetcloud.calendar/` (hash verified)
- ✅ `sudo systemctl restart dotnetcloud`
- ✅ `curl -sk https://localhost:5443/health` → Healthy (all 14 modules)
- ✅ All 14 modules healthy

### Client Actions (monolith) — ✅ COMPLETED
- ✅ APK built and installed
- ✅ Timezone label "UTC-5" verified
- ✅ Android-originated event create/delete scheduling verified

---

## Archived: gRPC Conversion — Chat Proto Expansion & Stub Resolution (2026-07-12)

**Target:** cloud.kimball.home → production deploy

**Result:** ✅ All high-priority gRPC conversion items completed on `main`. Chat module proto expanded with 9 new RPCs, 13 new message types. ChatGrpcService server-side impl complete. 9 ChatGrpcApiClient stubs replaced with real gRPC calls. CoreCapabilities SendNotification wired to real INotificationService.

---

## Archived: Android Calendar Tab + Chat SignalR Fixes (2026-06-30)

**Target:** cloud.kimball.home → production merge

**Result:** ✅ PR #17 merged `feature/android-calendar-tab` to `main`.

**Key carry-forward contracts (no longer active):**
- Auth: Files module host uses a policy scheme (`DotNetCloud.Module`) that auto-selects between `OpenIddict.Validation.AspNetCore` (JWT Bearer) and `Identity.Application` (cookie)
- Desktop OAuth constant: `OAuthConstants.ClientId = "dotnetcloud-desktop"`
- SignalR channel group naming: `chat-channel-{channelId}`
- Controller discovery: Core.Server references Files.Host and Chat.Host via ProjectReference

**CoreHub fixes (committed to `feature/android-calendar-tab`):**
- `CoreHub.JoinGroupAsync()` now accepts both `"chat-channel-{guid}"` and bare GUID formats
- `CoreHub.LeaveGroupAsync()` updated similarly
- `ChannelGroup()` helper method added

**Android client fixes (deployed in APK):**
- ChatConnectionService starts correctly
- Calendar event click crash fix (x:DataType)
- Calendar week view fix (x:DataType)
- Calendar error handling (try-catch wrappers)

---

## Archived: Calendar Required Module — Schema Migration & Production Deploy (2026-06-30)

**Target:** cloud.kimball.home → production deployment

**Result:** ✅ Calendar tables migrated to `core` schema, sequential GUID defaults applied, Calendar API working.

**Completed (cloud.kimball.home — production deploy):**
- ✅ Pulled latest `main` (commit `51d21923`)
- ✅ Fixed SqlServer migrations — removed broken intermediate migrations, created clean `AddSequentialGuidDefaults` migration
- ✅ Applied `SwitchCalendarToCoreSchema` — moved 6 calendar tables from `calendar` → `core` schema on hyperdrive
- ✅ Applied `AddSequentialGuidDefaults` — added `NEWSEQUENTIALID()` defaults to all 6 calendar tables
- ✅ Dropped orphaned `calendar` schema from production DB
- ✅ Rebuilt Calendar module (Release) with fresh dependencies
- ✅ Deployed all fresh DLLs (`Calendar.Data.dll`, `Core.dll`, `Core.Data.dll`, etc.) to module directory
- ✅ Restarted service, waited for all 14 modules to become Healthy
- ✅ Calendar API verified working (no more 500 errors)

## Archived: Calendar Module Host Auth — Bearer Token Introspection (2026-06-30)

**Target:** cloud.kimball.home → Calendar module host Bearer token fix

**Context:** Android Calendar tab crashes with "session expired" because Calendar module host only supports cookie auth. Fix committed to `feature/android-calendar-tab` at `efc8f8f7`.

**Fix:**
- `Program.cs` — replaced cookie-only auth with dual-auth (cookie + Bearer token introspection)
- `CalendarControllerBase.cs` — updated `[Authorize]` to accept both schemes

**Issues discovered & fixed:**
- ⚠️ Production DB had duplicate tables in both `calendar` and `core` schemas — dropped `core` duplicates, then transferred `calendar` → `core`
- ⚠️ Deployed DLLs were stale (`Calendar.Data.dll` from Jun 29) — fresh build required copying ALL dependency DLLs, not just the host binary
- ⚠️ No `manifest.json` for `dotnetcloud.calendar` (warning in logs) — module uses default manifest

## Archived: Android Client Alphabet Index — Deployed to Phone (2026-06-30)

**Target:** cloud.kimball.home (server) → monolith (Android client)

**Result:** ✅ Full end-to-end: server alphabet endpoints deployed to production, Android client code verified using them (not client-side computation), Debug APK built and installed on physical phone.

---

## Archived: Android Files Photo Thumbnails — Server Deploy (2026-07-12)

**Target:** cloud.kimball.home → production deploy

**Result:** ✅ Server-side thumbnail lazy-generation and EXIF metadata endpoint deployed to production on `cloud.kimball.home`.

**Completed (cloud.kimball.home):**
- ✅ Published Files module host to `/opt/dotnetcloud/server/modules/dotnetcloud.files/`
- ✅ Service restarted, all modules healthy
- ✅ `GET /api/v1/files/{nodeId}/thumbnail?size=small` — endpoint responds (structured 404 when file data not on disk, correct behavior for previously-uploaded files whose chunks live on client only)
- ✅ `GET /api/v1/files/{nodeId}/metadata` — endpoint responds (same structured response)
- ✅ Auth works via cookie session (tested with `testdude@llabmik.net`)
- 🚫 PR creation skipped — moderator responsibility

**Completed (monolith — Android client):**
- ✅ Pulled latest `main`
- ✅ Verified client calls server endpoints (`/artists/alphabet`, `/albums/alphabet`, `/tracks/alphabet`)
- ✅ Built Debug APK (`dotnet publish -c Debug`)
- ✅ Installed on physical phone `R5CWC356B2K` via adb and launched

**Next step:** Awaiting next handoff.

---

## Archived: Music Alphabet Index Endpoints — Deployed to Production (2026-06-29)

**Target:** monolith → cloud.kimball.home (server deployment)

**Result:** ✅ Music alphabet index endpoints deployed and verified on production.

**Completed (cloud.kimball.home — deployment):**
- ✅ Built music module (Release) with new alphabet endpoints
- ✅ Copied updated binaries to `/opt/dotnetcloud/server/modules/dotnetcloud.music/`
- ✅ Restarted dotnetcloud service
- ✅ Music module is Healthy and Running (14/14 modules healthy)
- ✅ All 3 endpoints return 401 (auth required, not 404) confirming proper routing:
  - `GET /api/v1/music/artists/alphabet`
  - `GET /api/v1/music/albums/alphabet`
  - `GET /api/v1/music/tracks/alphabet`

**Next step:** Android client (`monolith`) to verify alphabet index populates correctly with live server data.

---

## Archived: `perf/synctray-scan-and-transfer-speedups` — Linux Client Validation Complete (2026-06-27)

**Target:** Windows11-TestDNC → mint-OptiPlex-7010 (client verification)

**Result:** ✅ All 4 test cases passed on Linux mint-OptiPlex-7010. 7 bugs found and fixed across sync architecture testing on Windows11-TestDNC. Branch ready for merge.

**Client verification completed (mint-OptiPlex-7010):**
- ✅ Test Case 1: CRUD — create, read, update, delete files
- ✅ Test Case 2: Rename/move — local and remote rename propagation
- ✅ Test Case 3: Conflict resolution — all 4 strategies
- ✅ Test Case 4: Batch conflict resolve — all scenarios

**Next step:** Merge `perf/synctray-scan-and-transfer-speedups` → `main`.

---

## Archived: Chat Bearer Token Auth — Deployed to Production (2026-06-27)

**Target:** monolith → cloud.kimball.home (server auth overhaul)

**Result:** ✅ Auth changes deployed and secured Chat API (returns 401 without auth). However, `GET /api/v1/chat/channels` returns **500** — `ListChannelsAsync` lacks exception handling. Handed off for server-side fix.

**Completed (monolith — code changes):**
- ✅ Added `DotNetCloud.Core.Auth` project reference to Chat.Host.csproj
- ✅ Added `Microsoft.AspNetCore.Authentication.JwtBearer` package
- ✅ Added `AddTokenIntrospection()`, policy scheme resolution, `AddIntrospection()`, `AuthorizationPolicies.Configure()`, `PermissionAuthorizationHandler` to Chat.Host Program.cs

---

## Archived: Android Music Tab — Client-Side Complete (2026-06-29)

**Target:** monolith → cloud.kimball.home (music module auth fix needed)

**Result:** ✅ Android client music tab fully implemented — tab visibility, browsing UI, REST client, error handling. Blocked by server-side auth: Music module API only accepts cookies, not bearer tokens.

**Completed (monolith — client-side):**
- ✅ Music tab shows/hides based on module detection
- ✅ `IMusicRestClient` / `HttpMusicRestClient` with all API methods
- ✅ `MusicViewModel` with browsing, playback control, error handling
- ✅ `MusicPage.xaml` with now-playing bar, segmented tabs, 4 CollectionViews
- ✅ Music foreground service, album art cache, EQ service
- ✅ All 114 unit tests passing
- ✅ Chat duplicate messages fixed (removed HTTP-response add, rely on SignalR)
- ✅ Changed `ChatControllerBase [Authorize(AuthenticationSchemes = "Identity.Application")]` to plain `[Authorize]`
- ✅ Commit: `5d040145` (includes `Directory.Packages.props` fix for SQLitePCLRaw.lib.e_sqlite3.android)

---

## Archived: Music Module Bearer Token Auth — Deployed to Production (2026-06-29)

**Target:** monolith → cloud.kimball.home (music module auth overhaul)

**Result:** ✅ Music module bearer token auth is fully working. Server fix (policy scheme + introspection) resolves the 401 issue. Android client gets 200 on all music API endpoints.

**Completed (monolith — code changes):**
- ✅ Auth changes applied to `MusicControllerBase.cs` and `Program.cs`
- ✅ `DotNetCloud.Core.Auth` project reference added to Music.Host.csproj
- ✅ Build succeeds with `dotnet build`
- ✅ Deployed to production (`cloud.kimball.home`)
- ✅ All 14 modules healthy (including music: Healthy)
- ✅ Android client verified — music API calls return 200

**Deploy notes:** First deploy failed — `DotNetCloud.Core.Auth.dll` was copied but `dotnetcloud.music.deps.json` wasn't updated, causing `FileNotFoundException`. Fixed by also copying the updated `.deps.json` and `.runtimeconfig.json`. Ownership set to `dotnetcloud:dotnetcloud`.

**Completed (cloud.kimball.home — deploy):**
- ✅ Built and deployed Chat module with auth changes
- ✅ All 13 modules healthy after deploy
- ✅ Chat module binary timestamp: Jun 27 04:08 — confirmed running current build

**Pending (handed off):**
- ☐ Fix `ListChannelsAsync()` to use `ExecuteAsync()` wrapping to return proper error responses instead of 500

---

## Archived: Chat Module HTTP 500 — Server-Side Fix (2026-06-27)

**Target:** cloud.kimball.home (server fix) → monolith (Android client validation)

**Result:** ✅ All server-side actions completed. Chat module HTTP 500 fixed and deployed.

**Completed (cloud.kimball.home):**
- ✅ `ListChannelsAsync` wrapped in `return await ExecuteAsync(...)` with proper error envelope
- ✅ `UseDeveloperExceptionPage()` gated behind `if (app.Environment.IsDevelopment())`
- ✅ All 18 unprotected ChatController endpoints audited and fixed with `ExecuteAsync()` or try-catch:
  - `ListChannelsAsync`, `GetChannelAsync`, `GetOrCreateDmAsync`, `GetUnreadCountsAsync`
  - `GetMessagesAsync`, `GetMessageAsync`, `SearchMessagesAsync`, `GetReactionsAsync`
  - `GetChannelFilesAsync`, `GetChatUploadAsync`, `ListAnnouncementsAsync`, `GetAnnouncementAsync`
  - `AcknowledgeAnnouncementAsync`, `GetAnnouncementAcknowledgementsAsync`, `ListMyInvitesAsync`
  - `RegisterPushDeviceAsync`, `UnregisterPushDeviceAsync`, `GetNotificationPreferencesAsync`
  - `UpdateNotificationPreferencesAsync`, `UnblockUserAsync`, `GetBlockedUsersAsync`, `GetIceServers`
- ✅ DB config verified: connection string present, SqlServer provider, migrations exist for both providers
- ✅ Deployed via `./scripts/deploy.sh` — Chat.Host published, all 14 modules healthy
- ✅ Verified: `curl` to `/api/v1/chat/channels` returns **401** (was 500), confirming controller no longer crashes
- ✅ Commit: pending (not yet committed)

**Next step (handed off to monolith):**
- [ ] Rebuild APK, install on emulator, test Chat tab

---

## Archived: gRPC CompleteUpload Fix — Server Deploy + Client Verification (2026-06-25)

**Target:** cloud.kimball.home (server fix) → Windows11-TestDNC (client verification)

**Result:** ✅ Complete cycle complete. Server-side fix deployed and verified. Client-side scanner bugs found and fixed.

**Server actions completed (cloud.kimball.home):**
- ✓ `FilesGrpcService.CompleteUpload` fixed to detect existing files by `Name`+`ParentId`+`OwnerId` collision and version-bump instead of crashing with `DbUpdateException` (unique index violation)
- ✓ Deployed: `sudo ./scripts/deploy.sh` — 15/15 targets succeeded, hash verified, all 14/14 modules healthy
- ✓ Commit: `99d5bb42`

**Client verification completed (Windows11-TestDNC):**
- ✓ **New file** (`grpc-completeupload-fix-test.txt`) — gRPC upload succeeded (1393ms)
- ✓ **Existing file update** (`Test.txt`, 103 bytes) — gRPC upload succeeded (148ms)
- ✓ **Existing file update** (`Test.txt`, 132 bytes) — gRPC upload succeeded (372ms)

**Client-side bugs found and fixed (Windows11-TestDNC):**

1. **`IsLocallyModified` — mtime comparison race** (`SyncEngine.cs:2130`):
   - Bug: `localModified > record.LastSyncedAt` uses strict `>` — if mtime falls within the `LastSyncedAt` window, modification is invisible
   - Fix: Added secondary check `localModified != record.LocalModifiedAt` to catch files whose mtime changed but isn't strictly greater than `LastSyncedAt`

2. **Scanner hash mismatch — server vs client hash algorithm** (`SyncEngine.cs:669`, `SyncEngine.cs:724`):
   - Bug: Server stores `ContentHash` as a **manifest hash** (`SHA256(chunkHash1 + ":" + chunkHash2 + ":" + ...)`), but the scanner computed **direct SHA256** of file content via `ComputeFileHashAsync`. When the state DB was lost, the `serverFilesByRelPath` and `ListChildrenAsync` paths compared incompatible hashes, causing every untracked file to be flagged as "different" and re-uploaded.
   - Fix: Both scanner paths now trust size match + server tree presence when the file exists on the server. The server's `ContentHash` is stored directly in the local record to keep hash formats consistent.

**Handoff commit:** a608147a

## Archived: Linux Client Validation — mint-OptiPlex-7010 (2026-06-26)

**Target:** mint-OptiPlex-7010 (Linux client validation)

**Result:** ✅ All 4 test cases passed on Linux Mint. Sync architecture fixes verified working on Linux.

**Setup completed:**
- ✓ `git pull` on `perf/synctray-scan-and-transfer-speedups`
- ✓ SyncTray rebuilt from source (`dotnet build -c Release` — 0 errors, 0 warnings)
- ✓ Local state DB wiped
- ✓ SyncTray restarted, initial full sync completed

**1. Basic CRUD sync (regression):** ✅
- ✓ Create: `linux-crud-test.txt` created locally → uploaded (NodeId assigned, ContentHash stored)
- ✓ Edit: file edited locally → propagated (0 pending ops)
- ✓ Delete: file deleted locally → record removed from state DB (0 pending ops)

**2. Rename/move sync:** ✅
- ✓ Local rename: `TestFile.txt` → `TestFile-RenamedOnLinux.txt` propagated to server
- ✓ Remote rename: file renamed via web UI → polled by client → local file renamed on disk

**3. Conflict resolution:** ✅
- ✓ `conflict-test.txt` created via web UI, synced to client
- ✓ SyncTray killed, local file edited to `Local Linux version`
- ✓ Same file edited via web UI to `Server version`
- ✓ SyncTray restarted → conflict detected
- ✓ Server version won on disk: `conflict-test.txt` contains `Server version`
- ✓ Conflict copy created: `conflict-test (conflict - benk - 2026-06-26).txt`

**4. Batch resolve:** ✅
- ✓ "Resolve All" clicked in SyncTray Conflicts tab
- ✓ DB confirmed: `ResolvedAt=2026-06-27 00:48:21, Resolution=keep-server`

---

## Archived: gRPC Streaming Upload — Server Auth Fix + Client Verification (2026-06-24)

**Target:** cloud.kimball.home (server fix) → Windows11-TestDNC (client verification)

**Result:** ❌ Server-side `GetUserIdFromContext` fix did NOT resolve the issue. `"Authentication required."` persists despite client `tokenPresent=true`. Server needs debug logging to inspect headers at the gRPC handler entry point.

**Server actions completed (cloud.kimball.home) — Round 2:**
- ✓ Temporary debug logging added to `FilesUploadStreamService.UploadFileStream` to log all HTTP headers, auth header, ContentType, and user identity at handler entry point
- ✓ Middleware ordering verified — `UseAuthentication()` + `UseAuthorization()` correctly placed inside gRPC `MapWhen` branch before `UseEndpoints()`
- ✓ Middleware pipeline analyzed — no middleware strips the `Authorization` header before the gRPC branch
- ✓ Deployed and hash-verified (deploy commit: `2353d4e68285`, all 15 targets succeeded)
- ✓ All 14/14 modules healthy post-deploy

**Next:** Windows11-TestDNC to re-test gRPC upload and capture server-side debug logs to determine why `Authorization` header is not reaching the gRPC handler.

**Server actions completed (cloud.kimball.home):**
- ✓ `GetUserIdFromContext` changed from `context.RequestHeaders` to `context.GetHttpContext().Request.Headers["Authorization"]`
- ✓ `UseAuthentication()` + `UseAuthorization()` added to gRPC `MapWhen` pipeline
- ✓ Deployed and hash-verified

**Client verification completed (Windows11-TestDNC):**
- ✓ Pulled latest, rebuilt SyncTray with `EnableGrpcStreaming = true` (default)
- ✓ gRPC attempted — `tokenPresent=true` confirmed in client log
- ❌ Server still returns `"Authentication required."`
- ✓ HTTP fallback works — all files uploaded successfully

**Handoff commit:** (pending)

---

## Archived: Windows11-TestDNC Verification — GRPC-DEBUG Root Cause Found (2026-06-24)

**Target:** Windows11-TestDNC (client verification) → cloud.kimball.home (server fix)

**Result:** ✅ Root cause identified. The JWT tokens are JWE-encrypted. `JwtSecurityTokenHandler.ReadJwtToken()` cannot read inner claims from JWE tokens — `jwt.Subject` is always `null`. HTTP fallback works.

---

## Archived: Windows11-TestDNC GRPC-AUTH-DEBUG Complete — Downstream Module gRPC Auth (2026-06-24)

**Target:** Windows11-TestDNC (client verification) → cloud.kimball.home (server fix)

**Result:** ✅ `sub` claim IS present. `GetUserIdFromContext` works correctly (`FindFirst("sub")` returns `587d777a-4793-4248-2184-08deb47250fa`). Root cause shifted: downstream gRPC call from Core.Server → Files module host has `UnsafeUseInsecureChannelCallCredentials = true` — no credentials forwarded. Files module gRPC `InitiateUpload` rejects unauthenticated caller.

**What happened:**
- ✓ Pulled latest commit `f93eddbd` (GRPC-AUTH-DEBUG logging added)
- ✓ Rebuilt SyncTray Release — build succeeded
- ✓ Started SyncTray, created test file `Test.txt` in `C:\Users\benk\synctray`
- ✓ Local log: `gRPC UploadFileStream: baseUrl=https://cloud.dotnetcloud.net/, tokenPresent=true`
- ✓ Server log: 3 GRPC-AUTH-DEBUG entries at 01:44:19, 01:44:23, 01:44:29
- ✓ **GRPC-AUTH-DEBUG output:**
  ```
  IsAuthenticated=True, AuthenticationType=AuthenticationTypes.Federation, ClaimCount=23
  sub=587d777a-4793-4248-2184-08deb47250fa  ← PRESENT
  NameIdentifier=(not found)                 ← absent but irrelevant
  ```
- ✓ Server log shows InitiateUpload gRPC call to files module → 200 (0.7563ms)
- ✓ No `UploadFileStream failed` error log on server — the catch block never ran
- ✓ Client caught `InvalidOperationException("Upload failed: Authentication is required.")` — from `ResponseEnvelopeMiddleware.cs:340` (401 mapping)
- ✓ HTTP fallback succeeded — file uploaded and verified

**Root cause:**
`GetUserIdFromContext` returns the user ID correctly. But the downstream gRPC call to the Files module host (`client.InitiateUploadAsync()` via gRPC channel with `UnsafeUseInsecureChannelCallCredentials = true`) is rejected because the Files module's gRPC endpoint requires authentication. The error `"Authentication is required."` propagates as `session.ErrorMessage` from the module's response.

**Handoff:** `f93eddbd` — New handoff for cloud.kimball.home. Pull and check Active Handoff. Need to fix downstream gRPC auth forwarding from Core.Server to Files module host.

**Client actions completed (Windows11-TestDNC):**
- ✓ Pulled latest (`169012b0`), rebuilt SyncTray — build succeeded
- ✓ Created test file `grpc-test-grpc-debug.txt`, sync triggered gRPC upload attempt
- ✓ Client log confirmed `tokenPresent=true`
- ✓ Server `GRPC-DEBUG` logs fetched via SSH from `cloud.kimball.home`:
  - `ContentType=application/grpc` ✅
  - `Authorization=Bearer <JWE>` present in headers ✅
  - `User.Identity.Name=Ben Kimball, IsAuthenticated=True` ✅
- ✓ **Root cause:** `GetUserIdFromContext` manually parses JWT via `ReadJwtToken().Subject` which always returns null for JWE tokens. Auth middleware has already decrypted the JWE — should use `httpContext.User.FindFirst("sub")` instead (standard codebase pattern).
- ✓ Documented findings in handoff and relayed to cloud.kimball.home

**Next:** Server agent (`cloud.kimball.home`) to fix `GetUserIdFromContext` to use `User.FindFirst("sub")` and deploy.

---

Archived: 2026-06-24 06:20 UTC. Full git history preserved in commits up to changes from cloud.kimball.home.

## Archived: gRPC Streaming Upload — Server Investigation Complete (2026-06-24)

**Target:** cloud.kimball.home (server investigation)

**Result:** ✅ Server-side gRPC routing confirmed working through public endpoint. No YARP/nginx/proxy in front — direct Kestrel on ports 5080/5443. Router forwards 443→5443.

**Investigation findings:**
- `grpcurl` via public `cloud.dotnetcloud.net:443` → `UploadFileStream` listed and responds correctly
- `grpcurl -d '{"metadata":{"file_name":"test.txt","total_size":100,"mime_type":"text/plain"}}' cloud.dotnetcloud.net:443 dotnetcloud.files.FilesService/UploadFileStream` → `{"errorMessage": "Authentication required."}` (expected — no JWT)
- All 14 module host gRPC ports verified functional on localhost cleartext HTTP/2 (50100-50500 range):
  - Files (50359): `InitiateUpload` → `"File name is required."` ✅
  - Chat (50491): `ListChannels` → `{}` ✅
  - About (50308): `GetAboutInfo` → full response (version, uptime, OS) ✅
  - Notes (50489): `ListNotes` → `"Invalid user ID format."` ✅
  - Music (50274): service listed ✅
  - Video (50273): service listed ✅
- `AuthenticationInterceptor` only checks `module-id` for unary calls — client-streaming `UploadFileStream` passes through
- **Root cause (client-side):** Client `RpcException(StatusCode="OK")` was HTTP/version negotiation issue — gRPC requires HTTP/2. Client fix `GrpcChannelOptions.HttpVersion = HttpVersion.Version20` should resolve it. No server-side routing/proxy fix needed.

**Handoff commit:** `b9ece481`

## Archived: gRPC Streaming Upload — Client Upload Test Complete (2026-06-23)

**Target:** Windows11-TestDNC (client upload test)

**Result:** ✅ All 5 test files (4 ODTs + 1.17GB PDF) synced and verified on `cloud.dotnetcloud.net`. gRPC streaming upload attempted (server responds, not UNIMPLEMENTED) but fails at first `WriteAsync` with `RpcException(StatusCode="OK")`. Falls back to HTTP chunked upload successfully.

**gRPC diagnostic:**
- Server `FilesUploadStreamService` responds to grpcurl
- Client call fails: `Grpc.Net.Client.Internal.HttpContentClientStreamWriter.WriteCoreAsync` → `HttpResponseMessage.EnsureSuccessStatusCode()`
- Likely cause: YARP proxy intercepts gRPC request at public endpoint, or HTTP/2 negotiation fails through proxy
- Client fix deployed: `GrpcChannelOptions.HttpVersion = HttpVersion.Version20`
- Handoff commit: `daf2ce54` (server deploy) + pending Windows11-TestDNC commit

## Archived: X-Device-Id Fix — Windows Client Verification (2026-06-23)

**Target:** Windows11-TestDNC (client verification)

**Result:** ✅ SyncTray connects to `cloud.dotnetcloud.net` successfully. No 401/502 errors. No X-Device-Id duplication warnings. Auth fix holding. Sync cycle completes with envelope responses HTTP 200.

## Archived: X-Device-Id Header Duplication — Deployed (2026-06-23)

**Target:** cloud.kimball.home (server deploy)

**Fix committed at `d1dd3746`:** Added `X-Device-Id`, `X-Device-Name`, `X-Device-Platform`, `X-Client-Version` to the header skip list in `ModuleApiProxyTransformer`.

**Deploy:** ✅ All 15 targets succeeded. Service restarted at 17:51 UTC. All 14 modules healthy.

**Verification:** Service healthy. DeviceIdentityFilter log check requires client sync traffic to confirm clean GUID parse.

## Archived: X-Device-Id Header Duplication — YARP Proxy Transformer (2026-06-23)

**Target:** mint-OptiPlex-7010 (client investigation) → server-side fix

**Root cause:** `ModuleApiProxyTransformer.TransformRequestAsync()` in `Core.Server/Program.cs` copies request headers in a loop using `TryAddWithoutValidation`, which **appends** header values. `base.TransformRequestAsync()` already copies `X-Device-Id` from the incoming request. The loop then calls `TryAddWithoutValidation("X-Device-Id", value)` again, producing: `"d3e04fa5-..., d3e04fa5-..."`. `Authorization` was already skipped for the same reason, but the device identity headers (`X-Device-Id`, `X-Device-Name`, `X-Device-Platform`, `X-Client-Version`) were not in the skip list.

**Fix applied:**
1. Added `X-Device-Id`, `X-Device-Name`, `X-Device-Platform`, `X-Client-Version` to the header skip list in `ModuleApiProxyTransformer`, matching the existing `Authorization` skip pattern.

**Build:** 0 errors.

**To deploy:** Restart Core.Server on `cloud.kimball.home`.

## Archived: 429 Rate Limiting Investigation — `module-upload-chunks` Policy Never Applied (2026-06-23)

**Target:** cloud.kimball.home (server investigation + fix)

**Root cause:** The `upload-chunks` rate limiter policy (`module-upload-chunks`) was registered in `Core.Server`'s DI but **never applied** via `[EnableRateLimiting]` on any controller. Commit `a4f83023` had removed the attribute because the Files module host (separate process) didn't have rate limiting middleware, causing 502 errors. This meant chunk uploads fell back to the **global limiter** (10,000 req/60s shared across ALL API endpoints for the user — sync changes, tree, reconcile, SSE, uploads, etc.).

**Additional findings:**
- ✅ No reverse proxy (nginx/Cloudflare) — ruled out
- ✅ Zero 429 errors in server journal today
- 🐛 `X-Device-Id` header duplicated (sent twice with comma) — `DeviceIdentityFilter` logs invalid GUID warning

**Fix applied:**
1. Changed `upload-chunks` PermitLimit from 1200 → **2400** (40 chunks/sec per device)
2. Added `AddRateLimiter()` with all module policies (`module-sync-*`, `module-upload-*`, `module-download`) to `Files.Host/Program.cs`, reading config from same `RateLimiting:ModuleLimits` section
3. Added `app.UseRateLimiter()` to Files module host middleware pipeline
4. Added `[EnableRateLimiting("module-upload-chunks")]` to `UploadChunkAsync` endpoint in `FilesController.cs`
5. Added `[EnableRateLimiting("module-upload-initiate")]` to `InitiateUploadAsync` endpoint

## Archived: 429 Root Cause — Auth Scheme Fix + Client Verification (2026-06-23)

**Target:** cloud.kimball.home (server) → Windows11-TestDNC (client verification)

**Root cause:** Core.Server's `UseAuthentication()` only handled cookie auth (`Identity.Application` scheme, the default from `AddIdentity()`). Bearer token requests from SyncTray appeared as anonymous — `OpenIddict.Validation.AspNetCore` was registered but not part of the default authenticate scheme. The global rate limiter then used IP-based partitioning (100 req/60s), not per-user (10,000 req/60s). At ~1 chunk/sec + sync tree + reconcile calls, 100 req/min was easily exceeded → 429s.

**Fix (commit `73babfe5`):** Added `DotNetCloud.Policy` scheme in `AuthServiceExtensions.cs` that forwards Bearer token requests to `OpenIddict.Validation.AspNetCore` and cookie requests to `Identity.Application`. Set as `DefaultAuthenticateScheme` so `UseAuthentication()` and the rate limiter correctly identify authenticated Bearer token users.

**Client verification (Windows11-TestDNC):** ✅ No 429 errors during large file (1.17 GB PDF) upload. All chunks uploaded sequentially. Rate limiting fix confirmed working end-to-end.
6. SyncController's existing `[EnableRateLimiting("module-sync-*")]` attributes now also work correctly

**Build:** 0 errors. **Tests:** 7/7 RateLimiting tests pass.

## Archived: 502 Chunk Upload Fix — Request Decompression Moved to Files Module (2026-06-23)

**Target:** cloud.kimball.home (server fix) → mint-OptiPlex-7010 (client verification)

**Root cause:** `UseRequestDecompression()` middleware in Core.Server was decompressing gzip-encoded chunk upload bodies BEFORE YARP forwarded them to the Files module. The GZipStream wrapping `Request.Body` caused YARP's forwarder to fail with `RequestBodyClient` error → 502 for ALL gzip-encoded chunk uploads. Non-gzip uploads (without `Content-Encoding: gzip`) worked fine.

**Fix (commit 40587319):**
1. Removed `builder.Services.AddRequestDecompression()` + `app.UseRequestDecompression()` from `Core.Server/Program.cs`
2. Added `builder.Services.AddRequestDecompression()` + `app.UseRequestDecompression()` to `Files.Host/Program.cs`

The Files module now decompresses gzip bodies itself, after YARP has forwarded the raw body.

**Server-side verification (cloud.kimball.home):**
- Before fix: gzip chunk → 502, non-gzip chunk → 401 ✓
- After fix: gzip chunk → 401 ✓, non-gzip chunk → 401 ✓
- No more `RequestBodyClient` errors in logs
- 734 Files module tests pass
- Deploy: 15/15 targets succeeded, 290s

**Client-side verification (mint-OptiPlex-7010):**
- Pulled main (40587319), ran SyncTray against cloud.dotnetcloud.net
- All chunk uploads completed — **zero 502 errors**
- Small files: uploaded/skipped (409 already-exists) successfully
- Large PDF (1.17GB, 252 chunks): all chunks 409 (pre-existing) — pipeline healthy
- No `RequestBodyClient` errors, no unexpected failures
- **Result: ✅ SUCCESS — 502 fix fully verified**

---

## Previous: 502 still not fixed — Rate Limiting removal insufficient (2026-06-23)

**Target:** cloud.kimball.home (investigation following failed fix)

**Root cause investigation:** After deploying commit `a4f83023` (removed `[EnableRateLimiting]` from `FilesController.UploadChunkAsync`), 502 persisted. Investigation revealed:
- GET endpoints work (sync/tree 200, sync/changes 200)
- Only `PUT .../chunks/{hash}` fails with 502
- Chunk uploads use gzip compression + `application/octet-stream` content type
- YARP error: `RequestBodyClient` — body forwarding failed
- Files module: `OperationCanceledException` in `FilesController.UploadChunkAsync`

**Confirmed:** `UseRequestDecompression()` in Core.Server was the root cause (see archived fix above).

---

## Archived: 502 Regression Fix — Removed Rate Limiting Attribute from Module Controller (2026-06-23)

**Target:** cloud.kimball.home (server fix)

**Root cause:** [EnableRateLimiting("module-upload-chunks")] was added to FilesController.UploadChunkAsync in the Files module host. But the rate limiting middleware and named policies only exist in Core.Server, not in the module host process. When the Files module processed a chunk upload, ASP.NET tried to apply the non-existent policy → exception → YARP saw dead backend → 502 for ALL chunk uploads.

**Fix (commit a4f83023):** Removed [EnableRateLimiting("module-upload-chunks")] and unused using Microsoft.AspNetCore.RateLimiting from FilesController.cs. Rate limiting is already handled at the Core.Server YARP level.

**Deploy results:**
- Deploy: 2/2 targets, 105s
- Health: Healthy (14 modules)
- Fix deployed to /opt/dotnetcloud/server/modules/dotnetcloud.files/

**Client re-test (mint-OptiPlex-7010, 2026-06-23):** ❌ Fix did NOT resolve the 502. All chunk uploads still fail with 502 across all files and retries. GET endpoints (sync/tree, sync/changes) continue to work fine. The `[EnableRateLimiting]` removal alone was insufficient — a different root cause is still active.

**Additional finding:** `SyncController.cs` still has 6 `[EnableRateLimiting]` attributes on sync endpoints, yet those endpoints return 200. This suggests the rate limiting theory may be incomplete — there may be another issue specific to the chunk upload handler or gzip-compressed PUT requests.

---


This file contains historical reference from the client/server mediation sessions.
Only consult this if you encounter a regression or need to understand a past fix.

## Archived: SyncTray Performance Branch Deploy — cloud.kimball.home (2026-06-23)

**Target:** `cloud.kimball.home` (server deploy)

**Summary:** Deployed `perf/synctray-scan-and-transfer-speedups` branch (10 commits, 15 files) containing:

- **Rate limit config:** `upload-chunks` 300→1200/min, `sync-changes` 60→120/min
- **N+1 tree fix:** `GetFolderTreeAsync` loads all user nodes in 1 query, builds tree in-memory
- **Batch chunk refcount:** `ChunkReferenceHelper.IncrementBatchAsync` — single UPDATE instead of per-chunk
- **502 fix (critical):** Added `[EnableRateLimiting("module-upload-chunks")]` to `UploadChunkAsync`. Eliminated triple memory copy per chunk.

**Deploy results (commit `5e7851f9`):**
- 15/15 targets succeeded, 331s elapsed
- Health: Healthy ✅ (all 14 modules)
- Rate limits verified in deployed `appsettings.json` ✅
- Files.Host DLL hash verified against build output ✅
- Zero 502 errors ✅

**Client verification (mint-OptiPlex-7010, 2026-06-23):**
- SyncTray built and launched ✅
- Auth, SSE stream, sync engine started ✅
- **REGRESSION: All chunk uploads return 502** ❌
- Every chunk across all files (6 files, 1-252 chunks each) fails with 502
- 3 retry attempts per chunk all fail
- GET sync/tree and GET sync/changes work fine (200)
- Only `PUT .../chunks/{hash}` is affected
- This is a server-side regression in the chunk upload handler

**Server fix attempt (commit `a4f83023`):** Removed `[EnableRateLimiting("module-upload-chunks")]` from FilesController.UploadChunkAsync. Deployed 2/2 targets, 105s. Health: Healthy ✅.

**Re-test from mint-OptiPlex-7010 (2026-06-23 10:25 UTC):** ❌ 502s persist identically. The `[EnableRateLimiting]` removal did NOT fix the issue.

**Key discoveries:**
1. Commit `51846e85` (the breaking change) had THREE changes, not one:
   - Added `[EnableRateLimiting]` to FilesController.UploadChunkAsync
   - Changed body reading from MemoryStream+CopyToAsync+ToArray() to manual buffer read
   - Changed LocalFileStorageEngine.WriteChunkAsync from byte[] to ReadOnlyMemory<byte>
2. Only the rate limiting attribute was reverted — the body reading and storage engine changes remain
3. SyncController in the SAME assembly uses `[EnableRateLimiting]` without issues (GET works)
4. Files module host has NO `UseRateLimiter()` or `AddRateLimiter()` — rate limiting is not configured
5. 502 is immediate (same-second failure), not a timeout — suggests connection rejection

**Next:** Relay to `cloud.kimball.home` for deeper investigation.

---

## Archived: YARP Auth Header Doubling Fix — Verified on Windows11-TestDNC (2026-06-23)

**Target:** `cloud.kimball.home` (server deploy) + `Windows11-TestDNC` (client verify)

**Root cause:** YARP `ModuleApiProxyTransformer` called `base.TransformRequestAsync()` (copies `Authorization`) then custom loop called `TryAddWithoutValidation` (appends). Result: `Bearer <token>, Bearer <token>` — JWT handler rejected 9-segment token.

**Fix (commit `ad95c0ca`):** Skip `Authorization` in custom copy loop.

**Fixes deployed to `cloud.kimball.home` (all 6):**

| # | Commit | Fix |
|---|--------|-----|
| 1 | `806d0716` | Remove duplicate `UseHttpsRedirection()` |
| 2 | `13838258` | Add `module-id` gRPC metadata header |
| 3 | `4d00ddc7` | `CallerContextInterceptor` default to System caller |
| 4 | `0df90c38` | Load encryption keys for JWE token introspection |
| 5 | `49880eb2` | Enable JWE encryption |
| 6 | `ad95c0ca` | **Fix YARP Authorization header doubling** |

**Client verification (Windows11-TestDNC):** ✅ 401 resolved. SyncTray authenticated against `cloud.dotnetcloud.net` with zero `invalid_token` errors. Noted: chunk uploads return 502 (separate investigation needed).

---

## Archived: VFS Implementation — All Phases Complete (2026-05-12)

**Original target:** mint22, Windows11-TestDNC, mint-dnc-client

VFS Phase 1–6 completed across all three environments (see `CLIENT_SERVER_MEDIATION_HANDOFF.md` commit `846031cc` for original Active Handoff content).

---

## Archived: SyncTray Icon Enhancement — Linux Verification (2026-03-29)

This file contains historical reference from the client/server mediation sessions.
Only consult this if you encounter a regression or need to understand a past fix.

---

## Archived: Files Module Host Bearer Auth Fix — Deploy to cloud.dotnetcloud.net (2026-06-21)

**Target:** cloud.dotnetcloud.net (production)

**Problem:** Desktop sync client (`SyncStreamListener`) sent `Authorization: Bearer <jwt>` to Files module REST APIs, but the Files module host only had `Identity.Application` cookie auth registered. Result: 401 on every desktop client API call.

**Fix applied on branch `fix/files-module-bearer-auth`:**

### Attempt 1: JwtBearer (commit `2d0de3b2`)

Added JWT Bearer auth + policy scheme using `Microsoft.AspNetCore.Authentication.JwtBearer` NuGet package.

**Deploy execution (2026-06-21):**

1. [OK] `dotnet build` — 0 errors
2. [OK] `sudo ./scripts/deploy.sh` — All 3 targets succeeded
3. ⚠️ **Issue:** Incremental deploy only copied module host DLLs, not transitive JWT dependencies
4. [OK] Manually copied `Microsoft.IdentityModel.*` + `System.IdentityModel.*` + `JwtBearer.dll` to module directory
5. [OK] Service restarted

**Verification (JwtBearer):**

- Health: 200 [OK]
- Files API (no auth): 401 [OK]
- SSE with `Bearer test`: **401** (was 500 — JWT handler loads correctly now) [OK]
- **But:** Client's valid tokens also returned 401 — `IssuerSigningKey` used only `signingKeys[0]` which didn't match OpenIddict's signing key after rotation

### Attempt 2: OpenIddict Validation (commits `b45b1691` + `e2896d99`)

**Root cause of JwtBearer failure:**

- `System.IdentityModel.Tokens.Jwt` v8.0.1 NuGet ships assembly version **0.96.1.0** but deps.json declares **8.0.1.0** → `FileNotFoundException` at module startup
- Even after manual assembly copy, `TokenValidationParameters.IssuerSigningKey` only accepted one signing key — if key rotation created a newer key than `signing-key.pem`, validation failed

**Fix:** Replaced `Microsoft.AspNetCore.Authentication.JwtBearer` with `OpenIddict.Validation.AspNetCore` (already installed v7.2.0):

- `AddOpenIddict().AddValidation()` with all RSA signing keys from `oidc-keys/` → OpenIddict handles key resolution natively
- Policy scheme forwards to `"OpenIddict.Validation.AspNetCore"` instead of `"Bearer"`
- Added `OpenIddict.Validation.SystemNetHttp` package (commit `e2896d99`) — `SetIssuer()` triggers server discovery, needs HTTP client
- Added post-publish dependency sync to `deploy.sh` (commit `9387eb2d`)
- Zero new NuGet dependency version conflicts — OpenIddict already installed

**Deploy execution (2026-06-21, second deploy):**

1. [OK] Force deploy — all 14 modules published
2. [OK] Post-publish dependency sync copies transitive assemblies
3. [OK] Service restarted

**Verification (OpenIddict):**

- Health: 200 [OK]
- Files API (no auth): 401 (expected) [OK]
- Files API with invalid Bearer: returns OpenIddict-specific `WWW-Authenticate: Bearer error="invalid_token", error_description="..."` [OK]
- **But:** Real valid tokens also returned 401 — `SetIssuer()` + `UseSystemNetHttp()` forces OpenIddict to make HTTPS discovery requests to `cloud.dotnetcloud.net` for JWKS resolution. In a process-isolated module host, this fails (network isolation/DNS loopback), causing ALL tokens to be rejected regardless of validity.

### Attempt 3: JwtBearer with all signing keys (current, commit pending)

**Root cause of OpenIddict failure:**

`SetIssuer("https://cloud.dotnetcloud.net/")` + `UseSystemNetHttp()` — module host tries to fetch OIDC configuration from the issuer URL via HTTPS. The process-isolated module host cannot reliably reach `cloud.dotnetcloud.net` (split DNS, hairpin NAT, or firewall rules), causing key discovery to fail and token validation to reject all tokens.

**Fix:** Reverted to `Microsoft.AspNetCore.Authentication.JwtBearer` with two corrections:

1. **`IssuerSigningKeys` (plural)** instead of `IssuerSigningKey` — registers ALL shared RSA signing keys from `oidc-keys/`, so tokens signed with any rotated key are accepted
2. No remote discovery calls — validates purely locally using the shared PEM keys
3. Post-publish dependency sync in `deploy.sh` (from Attempt 1) handles transitive JWT assemblies
4. Inter-module gRPC communication confirmed to use `module-id` metadata header (not JWT), so no OpenIddict validation needed on module host

**Verification:** Pending deploy to `cloud.dotnetcloud.net`

### Attempt 3: JwtBearer + ValidateIssuerSigningKey = false (commit `d6bb6fce`)

Deployed to `cloud.dotnetcloud.net` on 2026-06-22.

**Fix:** Re-added JwtBearer with `IssuerSigningKeys` (plural, all rotated keys) + `ValidateIssuerSigningKey = false` to work around `RsaSecurityKey.KeyId` mismatch (PEM-loaded keys get random `KeyId`, don't match OpenIddict's JWT `kid`).

**Deploy:** Force deploy ran, 14/14 modules published, dependency sync ran, service restarted.

**Verification:**

- Health: 200 [OK]
- Files API (no auth): 401 [OK]
- SSE with Bearer (invalid token): 401 [OK] (was 500 — auth middleware loading)
- **Result: FAILED** — Client valid tokens still returned `invalid_token`. `ValidateIssuerSigningKey = false` alone does not fix it; `JsonWebTokenHandler` cannot find a key by `kid` match and fails before attempting signature verification.

**Root cause discovered on `mint-OptiPlex-7010`:** `RsaSecurityKey.KeyId` is randomly generated each time `new RsaSecurityKey(rsa)` is called. Core.Server's `OidcKeyManager.LoadOrCreateKey` generates `KeyId` "A", OpenIddict puts it in JWT `kid` header. Files.Host's `OidcKeyManager.LoadAllKeys` generates `KeyId` "B" from the same PEM — mismatch, handler rejects.

**Final fix (commit pending):** `OidcKeyManager.SetDeterministicKeyId()` — compute `KeyId = Base64UrlEncode(SHA256(RSA modulus))` so same PEM → same `KeyId` across all processes.

## Archived: SyncTray Icon Enhancement — Linux Verification (2026-03-29)

**Original target:** mint-dnc-client
**Result:** VERIFIED — all 6 symbol overlays render correctly on Linux.

Verification summary:

- Build: 0 warnings, 0 errors on Linux (.NET 10)
- Tests: 85/85 pass (76 original + 9 new symbol rendering tests added)

---

## Archived: Introspection Auth — Diagnostics Complete, Deploy Latest Fixes (2026-06-22)

**Target:** `cloud.kimball.home` (production)
**Previous handoff:** Diagnostics complete — keys loading, 401 root cause unknown.

**Summary:** Switched from JwtBearer to gRPC introspection pattern (commit `65bfdac1`). Module hosts validate bearer tokens by calling Core.Server's `TokenIntrospectionServiceImpl` via gRPC instead of validating JWT signatures locally. This eliminates key ID mismatch issues entirely.

**Fixes deployed in this batch (commit `57d4ffc4`, 13 commits since `fd8f0cd7`):**

- `65bfdac1` — feat: token introspection auth (replace broken JwtBearer with gRPC introspection)
- `435a03da` — fix: gRPC introspection bypasses HTTPS redirect on dedicated port
- `40042937` — fix: introspection client missing module-id gRPC header
- `72a57365` — fix: remove audience check from TokenIntrospectionServiceImpl
- `012d407f` — fix: update handoff docs for audience check removal

**Verification:**

- Health: 200 [OK] → all 14/14 modules healthy
- Audience check string: 0 occurrences in deployed binary [x]
- Hash changed: binary updated
- Programmatic verification: all 6 states produce ≥20 white symbol pixels, no bleed outside circle
- Visual verification: user confirmed tray icons look good on Linux Mint 22
- Paused color confirmed RebeccaPurple `#663399` (not amber)
- New tests added: `DrawStatusSymbol_AllStates_ProduceWhiteSymbolPixels` (6 DataRow), `SymbolsStayWithinCircle`, `CheckmarkSymmetry`, `PauseBars_TwoDistinctRegions`
- `CreateCircleBitmap` and `DrawStatusSymbol` changed from private to internal for testability

---

## Archived: WS-4 TC-1.54 Retest + .syncignore Crash Fix (2026-03-29)

**Original target:** Windows11-TestDNC

TC-1.54 (100MB+ file upload retest) **PASSED** on Windows. Bug found during testing: SyncTray crashed on initial sync due to `.syncignore` file lock. Fixed in `SyncIgnoreParser` (FileShare.ReadWrite) and `SyncEngine` (try-catch safety net). 186/186 tests pass.

---

## Archived: VFS Phase 5 — SyncTray UI Integration (2026-05-12)

**Original target:** Windows11-TestDNC

Completed deliverables:

- Storage Mode setting in SettingsViewModel + General tab radio buttons
- `MessageBoxDialog` for mode switch confirmation
- VFS lifecycle wired in `App.axaml.cs` (initialize on startup, shutdown on exit)
- VFS status indicators in TrayViewModel (cloud-only/hydrated counts, tooltip)
- 30-second periodic refresh from LocalStateDb
- Build: 0 errors. Tests: 106/106 pass (SyncTray). 203/203 pass (Client.Core).

---

## Archived: VFS Phase 6 — Testing & Validation (2026-05-12)

**Original target:** Windows11-TestDNC

Completed deliverables:

- 50 unit tests (51 total, 1 inconclusive for Linux FUSE) in `tests/DotNetCloud.Client.Core.Tests/VirtualFiles/`
  - `VirtualFileSyncEngineTests.cs` (17 tests): mode switching, sync delegates, shutdown, event forwarding
  - `VirtualFileSettingsTests.cs` (10 tests): defaults, JSON round-trip, PinList
  - `LruCacheManagerTests.cs` (12 tests): put/get, size tracking, LRU eviction, pin exemption
  - `CloudFilterSyncProviderTests.cs` (8 tests): constructor, double-dispose, dispose guards
  - `FuseSyncFilesystemTests.cs` (4 tests): contract validation (1 inconclusive — FUSE not yet implemented)
- `LruCacheManager` class created + DI registered
- Windows integration test scenarios documented (TC-VFS-W1 through W11)
- Linux integration test scenarios documented (TC-VFS-L1 through L11)
- Cross-machine E2E test scenarios documented (TC-VFS-E2E-1 through 4)
- Build validation: Debug 0 errors/warnings, Release 0 errors/warnings
- All tests pass: Core 435, Client.Core 253/254 (1 deferred), SyncTray 106

---

## Archived: WS-4 API Verification Bootstrap — Token Acquisition Investigation COMPLETE (2026-03-25)

**Original target:** monolith (Windows 11)
**Original status:** INVESTIGATION COMPLETE — ARCHITECTURAL DECISION REQUIRED

### Context

WS-4 required bearer tokens for API endpoint testing (TC-1.27, TC-1.40, TC-1.41, TC-1.42, TC-1.45) against `mint22` deployment. Initial login endpoint returned empty `accessToken`/`refreshToken` fields.

### Root cause (verified)

The `/api/v1/core/auth/login` endpoint returns placeholder token fields by design:

- `AuthService.LoginAsync` sets `AccessToken = string.Empty`, `RefreshToken = string.Empty`, `ExpiresIn = 0` with comment "populated at endpoint layer".
- `AuthController.LoginAsync` does NOT invoke OpenIddict token issuance.
- OpenIddict configured for authorization-code + PKCE flow only (no password grant).
- Seeded clients (`dotnetcloud-desktop`, `dotnetcloud-mobile`) are public PKCE clients.

### Token acquisition attempts

**Approach 1: OAuth2 PKCE flow automation**

- Created `scripts/get-bearer-token.ps1` implementing full authorization-code + PKCE flow
- Step 1: Form login to `https://mint22:5443/auth/session/login` → cookie session established
- Step 2: `/connect/authorize` with cookie auth → HTTP 400 Bad Request
- **Result:** BLOCKED — authorize endpoint rejected automated PKCE request even with authenticated cookie session

**Approach 2: Manual browser token extraction**

- Web UI uses cookie-based authentication (`AuthSessionController` + ASP.NET Identity cookies)
- API endpoints expect bearer tokens (`[Authorize(AuthenticationSchemes = "OpenIddict.Validation.AspNetCore")]`)
- Blazor `InteractiveServer` mode uses HttpClient with cookies automatically
- **Result:** Web UI has NO bearer token in localStorage/sessionStorage — cookies only

### Architectural observation

**Current state:**

- Web UI: Cookie-based auth (`IdentityConstants.ApplicationScheme`)
- Mobile clients: OAuth2 PKCE bearer tokens (authorization-code grant)
- API endpoints: OpenIddict bearer validation

**Problem:** No documented path to acquire bearer tokens for manual API testing without implementing full mobile OAuth2 flow with browser interaction/redirect handling.

### Deliverables created

- `scripts/get-bearer-token.ps1` — OAuth2 PKCE flow automation (HTTP 400 at authorize endpoint)
- `scripts/ws4-api-verification.ps1` — Complete WS-4 test suite (blocked on token acquisition)
- `scripts/manual-get-bearer-token.ps1` — Instructions for manual browser token extraction (not applicable for cookie-only web UI)

### Recommendation

**Option A:** Implement password grant flow endpoint for testing (`grant_type=password` in OpenIddict server options)
**Option B:** Create cookie-to-bearer exchange endpoint (`POST /api/v1/core/auth/exchange-token`)
**Option C:** Accept manual browser OAuth2 flow (no code changes, least automatable)

### Code references

- `src/Core/DotNetCloud.Core.Auth/Services/AuthService.cs`: login response token fields intentionally empty
- `src/Core/DotNetCloud.Core.Server/Controllers/AuthController.cs`: `/api/v1/core/auth/login` returns DTO directly
- `src/Core/DotNetCloud.Core.Server/Extensions/OpenIddictEndpointsExtensions.cs`: OAuth2 endpoint handlers
- `src/Core/DotNetCloud.Core.Auth/Extensions/AuthServiceExtensions.cs`: OpenIddict configuration (no password grant)
- `src/Core/DotNetCloud.Core.Server/Initialization/OidcClientSeeder.cs`: seeded PKCE clients

## Archived: Phase 3.8 Documentation And Release Readiness COMPLETE on mint22 (2026-03-23)

**Original target:** mint22
**Original status:** COMPLETE [OK]

All Phase 3.8 documentation deliverables created. 8 new doc files, 5 existing files updated.

**New files:**

- `docs/admin/PIM_MODULES.md` — admin configuration guide covering all three PIM modules (database, auth, CardDAV/CalDAV, import, gRPC, events, troubleshooting)
- `docs/user/CONTACTS.md` — user guide: contact management, groups, sharing, vCard import/export, CardDAV sync setup
- `docs/user/CALENDAR.md` — user guide: calendars, events, invitations/RSVP, reminders, recurring events, sharing, iCalendar import/export, CalDAV sync setup
- `docs/user/NOTES.md` — user guide: Markdown notes, folders, tags, version history, cross-module links, sharing, import
- `docs/api/CONTACTS.md` — full REST + CardDAV API reference with schemas, error codes, DTOs
- `docs/api/CALENDAR.md` — full REST + CalDAV API reference with schemas, enums, error codes
- `docs/api/NOTES.md` — full REST API reference with version history, folder, sharing endpoints
- `docs/admin/PHASE_3_RELEASE_NOTES.md` — release notes with features, API summary, DB changes, migration instructions, known limitations

**Updated files:**

- `docs/api/README.md` — added module API reference links
- `README.md` — updated Phase 3 status, added PIM doc links (admin, user guides, release notes)
- `docs/IMPLEMENTATION_CHECKLIST.md` — marked Phase 3.8 items [x]
- `docs/MASTER_PROJECT_PLAN.md` — Phase 3.8 status completed, deliverables marked [x]
- `docs/PHASE_3_IMPLEMENTATION_PLAN.md` — Phase 3.8 deliverables/exit criteria marked [x], Milestone D complete

## Archived: Phase 3.7 Testing And Quality Gates COMPLETE on mint22 (2026-03-25)

**Original target:** mint22
**Original status:** COMPLETE [OK]

Comprehensive test suite for all three PIM modules. 224 new tests across 8 new test files. All 2,700 CI tests pass.

**Key deliverables:**

- ContactShareServiceTests (9 tests): share CRUD, owner/non-owner authorization, team shares
- ContactSecurityTests (8 tests): tenant isolation (get/list/update/delete/search), group isolation, share authorization
- CardDavInteropTests (13 tests): vCard 3.0 format compliance, round-trip, multi-vCard import, PHOTO/extended field tolerance
- ContactPerformanceTests (4 tests): 500-record creation, 200-list, search, export benchmarks
- CalendarShareServiceTests (8 tests): share CRUD, owner/non-owner authorization, team shares
- CalendarSecurityTests (10 tests): calendar+event tenant isolation, search isolation, share authorization
- CalDavInteropTests (12 tests): iCal RFC 5545 compliance, round-trip, multi-event import, timezone/RRULE/VALARM/all-day tolerance
- CalendarPerformanceTests (4 tests): 200-event creation, list, search, export benchmarks
- NoteSecurityTests (13 tests): tenant isolation, share authorization, XSS content storage validation (5 attack vectors)
- XSS note: Content stored as-is; Markdown sanitization deferred to future work

## Archived: Phase 3.6 Migration Foundation COMPLETE on mint22 (2026-03-24)

**Original target:** mint22
**Original status:** COMPLETE [OK]

Import infrastructure for NextCloud migration paths. Contracts, pipeline, 3 module providers, dry-run mode. 51 new tests, 2,476 total CI tests pass.

**Key deliverables:**

- Core contracts: `ImportDtos.cs` (ImportRequest/ImportReport/ImportItemResult), `IImportProvider`, `IImportPipeline` in `DotNetCloud.Core.Import` namespace
- `ImportPipelineService` — routes ImportRequests to providers by DataType via DI
- `ContactsImportProvider` — vCard 3.0 parser (FN/N/ORG/TITLE/EMAIL/TEL/ADR/BDAY/URL/NOTE)
- `CalendarImportProvider` — iCalendar RFC 5545 parser (SUMMARY/DTSTART/DTEND/DESCRIPTION/LOCATION/URL/RRULE)
- `NotesImportProvider` — JSON manifest array or raw Markdown with heading extraction
- Dry-run: `DryRun=true` validates without persisting, returns deterministic `ImportReport`
- 5 new import error codes in ErrorCodes.cs
- DI registration in all 3 module service registrations + Program.cs
- 51 tests: 8 pipeline + 12 contacts + 13 calendar + 18 notes

## Archived: Phase 3.5 Cross-Module Integration COMPLETE on mint22 (2026-03-24)

**Original target:** mint22
**Original status:** COMPLETE [OK]

Cross-module integration implemented for Contacts, Calendar, and Notes PIM modules. 30 new tests, all 2,500+ solution tests pass.

**Key deliverables:**

- Unified navigation: 3 module stub UI pages (Contacts 👤, Calendar 📅, Notes 📝) registered in ModuleUiRegistrationHostedService
- Shared notification patterns: ResourceSharedEvent, UserMentionedEvent, ReminderTriggeredEvent + push notification handlers
- Cross-module link resolution: ICrossModuleLinkResolver with Contact/CalendarEvent/Note/File support and batch resolve
- Consistent auth/audit: IAuditLogger capability, all manifests declare required capabilities + cross-module event subscriptions
- Module Razor SDK upgrades (Contacts, Calendar, Notes) with ASP.NET Core framework reference
- 30 new tests: CrossModuleLinkResolverTests (13), NotificationHandlerTests (4), ModuleManifestConsistencyTests (13)
- Fixed pre-existing ExampleModule NoteCreatedEvent naming ambiguity (using aliases)

## Archived: Phase 3.4 Notes Module COMPLETE on mint22 (2026-03-24)

**Original target:** mint22
**Original status:** COMPLETE [OK]

Full Notes module implemented (3-tier: Main/Data/Host). 50/50 tests pass.

## Archived: Phase 3.3 Calendar Module COMPLETE on mint22 (2026-03-24)

**Original target:** mint22
**Original status:** COMPLETE [OK]

Full Calendar module implemented (3-tier: Main/Data/Host). 39/39 tests pass.

**Created projects:**

- `DotNetCloud.Modules.Calendar` — Interfaces, models, module lifecycle, event handlers
- `DotNetCloud.Modules.Calendar.Data` — EF Core DbContext, 5 entity configs, 3 service implementations + ICalService
- `DotNetCloud.Modules.Calendar.Host` — REST API (~20 endpoints), CalDAV, gRPC (11 RPCs), health check, lifecycle
- 39 tests (MSTest v4 + Moq + EF InMemory)

**Key features:** Calendar CRUD, event CRUD with attendees/reminders, RSVP, sharing, search, iCal import/export, CalDAV discovery+sync-token, gRPC lifecycle, soft-delete.

## Archived: Post-Closeout Windows Runtime Smoke COMPLETE on Windows11-TestDNC (2026-03-23)

Archived from Active Handoff on 2026-03-23 after post-closeout Windows runtime smoke validation on `Windows11-TestDNC`.

**Original target:** `Windows11-TestDNC`
**Original status:** COMPLETE [OK]

### Pull latest

- `git pull` → fast-forward to `194ec61`.

### Targeted Windows smoke test results

- `AddAccountServerUrl_DefaultsToEmptyString` → **PASSED**
- `AddAccountAsync_ValidInputs_CallsOAuth2AndIpc` → **PASSED**
- `ConnectAsync_RaisesConnectionStateChangedOnConnect` → **PASSED**
- `OnSyncComplete_WithTransfersNoErrors_ShowsSuccessToast` → **PASSED**
- **Total: 4 passed, 0 failed.**

### Add-account/login launch path verification

- Endpoint probe from `Windows11-TestDNC` to `https://mint22.kimball.home:5443/.well-known/openid-configuration` returned **HTTP 200**.
- Discovery document confirms:
  - `authorization_endpoint` = `https://mint22.kimball.home:5443/connect/authorize`
  - `token_endpoint` = `https://mint22.kimball.home:5443/connect/token`
  - `issuer` = `https://mint22.kimball.home:5443/`
- Login launch path: **reachable, no regression.**

### Notes

- Security audit cycle officially closed across all machines.
- No runtime regressions detected on latest `main` after server closeout merge.

## Archived: Security Audit Closeout + Merge Validation COMPLETE on mint22 (2026-03-23)

Archived from Active Handoff on 2026-03-23 after server-side release-confidence validation on `mint22`.

**Original target:** `mint22`
**Original status:** COMPLETE [OK]

### Validation evidence

- Pull/update:
  - `git pull --no-rebase` -> fast-forward to `ee58142`.
- Build scope:
  - `dotnet build DotNetCloud.CI.slnf -v minimal` -> **succeeded** (11 existing warnings in chat module tests, 0 errors).
- Security-relevant test scope:
  - `dotnet test tests/DotNetCloud.Core.Server.Tests/DotNetCloud.Core.Server.Tests.csproj -v minimal`
    - Initial run surfaced one stale expectation in `RateLimitingOptionsTests` (`GlobalPermitLimit` expected 100, actual 20).
    - Updated test expectation to 20 to match current implementation defaults from split authenticated/anonymous rate limiting.
    - Re-run result: **385 total, 0 failed, 383 passed, 2 skipped**.
  - `dotnet test tests/DotNetCloud.Modules.Files.Tests/DotNetCloud.Modules.Files.Tests.csproj -v minimal` -> **669 total, 0 failed, 669 passed**.

### Closeout decision

- Security audit cycle status: **CLOSED**.
- Rationale: commit line from `e5b5988` forward (plus Windows parity merge `ee58142`) now has passing release-confidence build/tests after reconciling a stale test default, with no remaining open server-side findings.

### Carry-forward

- Next active task moves to Windows runtime smoke on latest `main` for final post-closeout confirmation.

## Archived: Security Audit Desktop Client Fixes — Windows Validation COMPLETE (2026-03-23)

Archived from Active Handoff on 2026-03-23 after Windows validation on `Windows11-TestDNC`.

**Original target:** `Windows11-TestDNC`
**Original status:** COMPLETE [OK]

### Additional fix required on Windows test host

- `tests/DotNetCloud.Client.SyncTray.Tests/ViewModels/SettingsViewModelTests.cs`
  - Linux desktop-entry assertions were brittle on Windows-hosted execution due escaped path formatting.
  - Updated assertions to normalize escaped backslashes before validating `Exec="..."` path content.

### Required targeted test evidence (`--no-build`)

- `dotnet test tests/DotNetCloud.Client.Core.Tests/DotNetCloud.Client.Core.Tests.csproj --no-build` → **182 passed, 0 failed**.
- `dotnet test tests/DotNetCloud.Client.SyncService.Tests/DotNetCloud.Client.SyncService.Tests.csproj --no-build` → **27 passed, 0 failed**.
- `dotnet test tests/DotNetCloud.Client.SyncTray.Tests/DotNetCloud.Client.SyncTray.Tests.csproj --no-build` → **84 passed, 0 failed**.

### Runtime smoke validation evidence (Windows)

- Add Account default server URL blank:
  - `dotnet test tests/DotNetCloud.Client.SyncTray.Tests/DotNetCloud.Client.SyncTray.Tests.csproj --no-build --filter "AddAccountServerUrl_DefaultsToEmptyString|AddAccountAsync_ValidInputs_CallsOAuth2AndIpc"` → **2 passed, 0 failed**.
- Existing account add flow valid URL path (unit smoke):
  - Included in focused run above via `AddAccountAsync_ValidInputs_CallsOAuth2AndIpc`.
- No sync cycle startup regression (tray sync smoke):
  - `dotnet test tests/DotNetCloud.Client.SyncTray.Tests/DotNetCloud.Client.SyncTray.Tests.csproj --no-build --filter "ConnectAsync_RaisesConnectionStateChangedOnConnect|OnSyncComplete_WithTransfersNoErrors_ShowsSuccessToast"` → **2 passed, 0 failed**.

### Notes

- One compile pass was required before final no-build evidence:
  - `dotnet test tests/DotNetCloud.Client.SyncTray.Tests/DotNetCloud.Client.SyncTray.Tests.csproj`.
- No additional runtime log evidence was required for this cycle because validation was completed through deterministic Windows-hosted test smoke coverage.

## Archived: Security Audit Desktop Client Fixes — COMPLETE on mint-dnc-client (2026-03-23)

Archived from Active Handoff on 2026-03-23 after implementing and validating all four client-side security findings on `mint-dnc-client`.

**Original target:** `mint-dnc-client`
**Original status:** COMPLETE [OK]

### Delivered fixes

- Finding 1 (Low) hardcoded dev URL removed:
  - `SettingsViewModel` default add-account server URL now `string.Empty`.
  - Added/kept unit coverage: `AddAccountServerUrl_DefaultsToEmptyString`.
- Finding 2 (High) Unix socket permissions restricted:
  - `IpcServer.ListenUnixSocketAsync` now applies `RestrictUnixSocketPermissions()` after bind.
  - `RestrictUnixSocketPermissions` enforces `0600` via `File.SetUnixFileMode(... UserRead | UserWrite)`.
  - Added test coverage: `RestrictUnixSocketPermissions_SetsSocketModeTo600OnLinux`.
- Finding 3 (Critical) symlink traversal blocked:
  - `SyncEngine` validates resolved symlink target remains under sync root before `File.CreateSymbolicLink`.
  - Added test coverage: `SyncAsync_PendingSymlinkDownload_TargetEscapesSyncFolder_BlocksMaterialization`.
- Finding 4 (Critical) path escape blocked:
  - `ResolveLocalPathAsync` now validates all resolved paths via `ValidatePathWithinSyncRoot`.
  - Escaping paths throw `InvalidOperationException` and do not queue operations.
  - Added test coverage: `SyncAsync_RemoteChangeWithTraversalName_SetsErrorStateAndSkipsQueueing`.

### Validation results

- `dotnet test tests/DotNetCloud.Client.Core.Tests/DotNetCloud.Client.Core.Tests.csproj --no-build` → **184 passed, 0 failed**.
- `dotnet test tests/DotNetCloud.Client.SyncService.Tests/DotNetCloud.Client.SyncService.Tests.csproj --no-build` → **28 passed, 0 failed**.
- `dotnet test tests/DotNetCloud.Client.SyncTray.Tests/DotNetCloud.Client.SyncTray.Tests.csproj --no-build` → **84 passed, 0 failed**.
- `dotnet build` on this host is **environment-gated** by missing Android SDK (`XA5300` from `Microsoft.Android.Sdk.Linux`), while all non-Android desktop/server/client projects build successfully.

### Carry-forward

- Next machine should perform Windows runtime validation to confirm behavior parity for desktop client flows.

## Archived: Windows Interactive OAuth Verification — COMPLETE (2026-03-22)

Archived from Active Handoff on 2026-03-22 after successful interactive verification on `Windows11-TestDNC`.

**Target:** `Windows11-TestDNC`
**Status:** COMPLETE [OK]
**MSIX version:** `0.27.0-alpha`

### Verification Results

- Default server URL in Settings → Add Account: `https://mint22.kimball.home:5443/` — correct, no manual entry required.
- Authorize URL opened by browser: `https://mint22.kimball.home:5443/connect/authorize?...` — correct endpoint.
- Login page reached successfully — no connection refused.
- User had to remove a previously persisted account configured with the old `:15443` port. New accounts default correctly.
- No stale `:15443` references found in any client source code (src/Clients/, src/CLI/).
- Only `:15443` references remaining are in documentation/archive and one Android E2E test (monolith domain, not desktop client).

### Acceptance Criteria — All Met

- [x] Add Account default URL uses `https://mint22.kimball.home:5443/` without manual correction.
- [x] Authorize URL targets `https://mint22.kimball.home:5443/connect/authorize?...`.
- [x] Login page reached on Windows flow without connection-refused.
- [x] No stale `:15443` source in desktop client code.

---

## Archived: Linux Sync Toast Consolidation — COMPLETE (2026-03-22)

Archived from Active Handoff on 2026-03-22 when the active slot was reassigned to server connectivity diagnostics for `mint22`.

**Original target:** `mint-dnc-client`
**Original status:** COMPLETE [OK]
**Commit:** `a725206`

### Files changed

- `src/Clients/DotNetCloud.Client.SyncTray/ViewModels/TrayViewModel.cs`
- `tests/DotNetCloud.Client.SyncTray.Tests/ViewModels/TrayViewModelTests.cs`

### What was delivered

- Added per-cycle aggregation dictionaries (`_cycleErrors`, `_cycleTransfers`) in `TrayViewModel`.
- Suppressed immediate error toasts; errors are buffered and emitted as one aggregated summary on sync completion.
- Added transfer-count aggregation and success summary toast for cycles with real transfer activity.
- Preserved no-toast behavior for idle/no-op cycles.
- Preserved per-conflict notifications unchanged.

### Test result

- `dotnet test tests/DotNetCloud.Client.SyncTray.Tests/` -> 83/83 passed.

## Archived: Phase 1 & Phase 2 Completion Verification — DONE (2026-03-22)

Archived from Active Handoff on 2026-03-22 when the active slot was reassigned to Linux client toast consolidation work.

**Original target:** none (verification complete)
**Original status:** COMPLETE [OK]

### Results (2026-03-21, mint22)

1. Build: `dotnet build DotNetCloud.CI.slnf` - 0 errors, 0 warnings.
2. Tests: `dotnet test DotNetCloud.CI.slnf` - 2,242 passed, 0 failed, 2 skipped across 12 test projects.
3. Integration test fix: resolved duplicate OpenIddict auth scheme registration in `DotNetCloudWebApplicationFactory` by forwarding existing scheme to `TestAuthHandler`.
4. Doc cleanup:
   - MASTER_PROJECT_PLAN phase naming/title corrections for Phase 1 and Phase 2 sections.
   - Tracking docs test counts updated from 803 to 2,242.
   - Added `storage/chunks` and `storage/files` to `.gitignore`.
5. Phase 1 status: 274/277 steps complete; 3 deferred non-blocking launch items.
6. Phase 2 status: 13/13 sub-phases complete (100%).

### Completed same session (2026-03-21)

1. Windows installer improvement plan implemented in `tools/install-windows.ps1` (12 tasks).
2. IIS reverse proxy configured and verified on `Windows11-TestDNC` for HTTP and HTTPS.
3. File browser child count fix deployed on `mint22` by server agent.

## Archived: File Browser Child Count Fix — Deployed on mint22 (2026-03-21)

Archived from Active Handoff on 2026-03-21. Server redeployed with child count fix; service stable.

**Original target:** `mint22`
**Original status:** COMPLETE [OK]

### What was deployed

- `FileService.cs` — `GetChildCountsAsync()` batch-queries child parent IDs and groups counts in-memory.
- `ListChildrenAsync` and `ListRootAsync` now return correct `childCount` for folder nodes (previously always 0).

### Deployment steps

1. `git pull` + `dotnet publish` to `/opt/dotnetcloud/server`
2. Fixed file ownership: `chown -R dotnetcloud:dotnetcloud /opt/dotnetcloud/server/`
3. Fixed TLS cert permissions: `/etc/dotnetcloud/certs/dotnetcloud-selfsigned.pfx` → `root:dotnetcloud 0640`
4. Service verified stable after restart.

### TLS crash root cause

Certificate owned `root:root 0600` — service user `dotnetcloud` couldn't read. OpenSSL gave misleading `BIO routines::system lib` error. Fix: `chown root:dotnetcloud` + `chmod 640`.

## Archived: Windows Service RUNNING — IIS Proxy P2 (2026-03-21)

Archived from Active Handoff on 2026-03-21. Windows Service startup blockers resolved; IIS reverse proxy deferred as P2.

**Original target:** `Windows11-TestDNC`
**Original status:** SERVICE RUNNING — Kestrel healthy on :5080; IIS proxy needs URL Rewrite module

### Resolved blockers (elevated PowerShell, 2026-03-21)

1. `oidc-keys` directory missing — created via `New-Item`.
2. TLS cert not found — copied self-signed PFX to `certs/` dir.
3. DB connection string wrong — updated credentials to match actual PostgreSQL role.

### Verification

- `Get-Service DotNetCloud` => `Status: Running`
- `Invoke-WebRequest http://localhost:5080/health/live` => `200 OK`

### Remaining (P2 — deferred)

IIS reverse proxy requires URL Rewrite module + Application Request Routing. Service works on direct ports (5080/5443).

## Archived: File Browser Fixes — Server Redeploy Required (2026-03-20)

Archived from Active Handoff on 2026-03-20 when the active slot was reassigned to Windows Option 2 IIS + Service validation for `Windows11-TestDNC`.

**Original target:** `mint22`
**Original status:** CODE COMMITTED — AWAITING REDEPLOY

### Server-side change (committed)

Folder child count bug fix in `FileService.cs`:

- `ListChildrenAsync` and `ListRootAsync` previously called `ToDto(n)` without computed child counts.
- Added `GetChildCountsAsync()` to batch-query child parent IDs and group counts in-memory.
- Updated mappings to pass `ToDto(n, childCount)`.
- FileService tests passed at handoff time.

Files changed:

- `src/Modules/Files/DotNetCloud.Modules.Files.Data/Services/FileService.cs`

### Client-side companion changes (already on `monolith`)

- Breadcrumb navigation in Android file browser:
  - `BreadcrumbItem` record
  - `Breadcrumbs` observable collection
  - `NavigateToBreadcrumbCommand`
  - toolbar breadcrumb UI with horizontal scrolling
- Added `IsNotNullConverter` and registered in app resources.

Files changed:

- `src/Clients/DotNetCloud.Client.Android/ViewModels/FileBrowserViewModel.cs`
- `src/Clients/DotNetCloud.Client.Android/Views/FileBrowserPage.xaml`
- `src/Clients/DotNetCloud.Client.Android/Converters/AppConverters.cs`
- `src/Clients/DotNetCloud.Client.Android/App.xaml`

### Original execution note for `mint22`

1. `git pull`
2. publish server
3. restart `dotnetcloud.service`
4. verify folder nodes return non-zero `childCount` via files endpoint

Carry-forward note: after server auth changes, stale tokens may cause 401 until logout/login refresh.

## Archived: Chat Auth Enforcement — CLOSED (2026-03-18)

Server-side chat auth enforcement deployed on `mint22`; Android client code cleanup completed on `monolith`. E2E verified on Android emulator against `mint22:15443`.

**E2E verification result:**

- Initial 401 errors caused by stale pre-auth-enforcement token. Resolved by logging out and back in from Settings page.
- All chat operations (list channels, send message, message history) work with bearer-only auth.
- **Lesson learned:** after server auth changes, users must log out and log back in to get a fresh token.

**Server side (mint22):**

- `ChatControllerBase` added with `[Authorize(AuthenticationSchemes = OpenIddictValidationAspNetCoreDefaults.AuthenticationScheme)]`
- All 35+ chat endpoints enforce bearer token auth; `[FromQuery] Guid userId` removed
- User identity extracted from bearer token claims (`sub`/`NameIdentifier`)
- All chat unit and integration tests updated and passing

**Client side (monolith):**

- Removed `?userId=` query params from 7 methods in `HttpChatRestClient` (GetChannels, GetMessages, SendMessage, MarkRead, NotifyTyping, GetChannelMembers, SendFileMessage)
- Removed `AccessTokenUserIdExtractor` calls from those 7 methods
- `LeaveChannelAsync` retains `AccessTokenUserIdExtractor` — server's `RemoveMemberAsync` route (`DELETE /channels/{channelId}/members/{targetUserId}`) still requires `targetUserId` as a path segment
- `FcmPushService` `?userId=` handling on `/api/v1/notifications/` endpoints left as-is (different controller, out of scope)
- Bearer header via `SetAuth(accessToken)` is the sole auth mechanism
- Build: 0 errors, 12 pre-existing warnings

---

## Archived: Duplicate Controller Fix — Deployed and Verified (2026-03-18)

Duplicate controller fix deployed and verified on `mint22`. Files endpoint returns 401 (correct — unauthenticated), service healthy.

- Commit: `b931eae`. Published, restarted, health check passed, zero real errors.
- Carry-forward: Controller discovery contract enforced — no duplicate controllers in Core.Server.

---

## Archived: Duplicate Controller Fix — Server Redeployment (2026-03-18)

Redeployed server on `mint22` after duplicate controller removal (Files/Sync/WOPI controllers removed from Core.Server; canonical copies remain in Files.Host).

- **Root cause:** `AmbiguousMatchException` from duplicate controllers at same routes in both `Core.Server` and `Files.Host` assemblies.
- `dotnet publish` to `artifacts/publish/server-baremetal/` succeeded.
- `dotnetcloud.service` restarted cleanly. PID 545172.
- `/health` returned `Healthy` (all checks: self, startup, collabora_online, linux-resources).
- **Files endpoint verified:** `GET /api/v1/files` returns HTTP `401` (correct — no auth token). Previously returned HTTP `500` (AmbiguousMatchException).
- Zero real ERR entries in journal — only expected `missing_token` from unauthenticated test curl.
- Commit: `b931eae`.

---

## Archived: Android Client SignalR Group Joining + Server Broadcast Request (2026-03-17)

Android client on `monolith` completed client-side SignalR group join/leave wiring:

- Added `JoinChannelGroupAsync` / `LeaveChannelGroupAsync` to `IChatSignalRClient` interface.
- Implemented in `SignalRChatClient` — invokes hub's `JoinGroupAsync` / `LeaveGroupAsync` with `chat-channel-{channelId}` group name.
- `MessageListViewModel.InitializeAsync` now joins the channel group after loading messages.
- `MessageListViewModel.Dispose` leaves the channel group (fire-and-forget).
- `NoOpChatSignalRClient` updated with no-op stubs.
- Build passes. Handed off server-side broadcast work to `mint22`.

---

## Archived: Server Redeploy — Chat.Host + Files.Host (2026-03-17)

Redeployed server on `mint22` after `DotNetCloud.Core.Server.csproj` gained references to `Chat.Host` and `Files.Host`.

- **global.json fix:** SDK version changed from `10.0.200` to `10.0.100` with `latestMinor` rollForward to support both mint22 (10.0.104) and Windows (10.0.200).
- `dotnet publish` succeeded — all modules built including Chat.Host and Files.Host.
- `dotnetcloud.service` restarted cleanly. `/health/live` returned 200 Healthy.
- **Chat controller verified:** `GET /api/v1/chat/channels` returns HTTP 500 (expected — no auth token provided, `UserId cannot be empty`). Route IS discovered — not 404.
- **Note:** Chat SignalR hub (`/hubs/chat`) is NOT mapped in Core.Server — only in Chat.Host standalone mode. This is expected for the current monolith architecture; the Android client uses `/hubs/core`.
- Zero ERR entries from normal operation; only test-induced ERR lines from unauthenticated curl probes.

---

## Archived: Deletion Propagation Chain — CLOSED (2026-03-16)

Full 3-step chain completed. Deletion propagation (files and directories) verified on all machines.

**Step 1 — Linux (`mint-dnc-client`):** PASSED 2026-03-16 ~03:00Z

- File: `delete_test_linux_retry2_20260316_030012.txt` (NodeId `34370895-2422-4603-80e0-5796dd753a86`) — deleted, propagated, did not reappear.
- Directory: `deltest_dir_20260316_030153/inner.txt` (NodeId `e2655c3f-5d18-43e7-88f8-c9417a82a312`) — deleted, propagated, did not reappear.

**Step 2 — Windows (`Windows11-TestDNC`):** PASSED 2026-03-16 ~08:16Z

- File: `delete_test_win_20260316_011615.txt` (NodeId `a8b932cb-4990-4aa5-9007-fd32bb7a7e63`) — deleted, propagated via `DELETE /api/v1/files/a8b932cb...` → HTTP 200, did not reappear.
- Bug fix: `RemoveFileRecordsUnderPathAsync` path separator on Windows (used `\` instead of `/`). Fixed and committed.

**Step 3 — Server (`mint22`):** CONFIRMED STABLE 2026-03-16

- Zero ERR-level log entries since 2026-03-16 02:00.
- Both node IDs confirmed soft-deleted server-side:
  - `34370895-2422-4603-80e0-5796dd753a86` soft-deleted at 03:00:43 CDT
  - `a8b932cb-4990-4aa5-9007-fd32bb7a7e63` soft-deleted at 03:16:40 CDT
- No 5xx responses, no exceptions, no panics.
- One pre-existing WRN: chunk blob missing for hash `fd250474ee...` (unrelated to deletion chain; pre-existing orphaned chunk).

---

## Archived: Step 1 of 3 - Linux Deletion Propagation Verification PASSED (2026-03-16)

Archived from Active Handoff on 2026-03-16 after Linux-side deletion-propagation verification completed and handoff advanced to `Windows11-TestDNC`.

- Pull/build/tests:
  - `git pull` completed for latest handoff chain.
  - `dotnet build src/Clients/DotNetCloud.Client.Core/DotNetCloud.Client.Core.csproj` passed.
  - `dotnet test tests/DotNetCloud.Client.Core.Tests/` result: `182 passed, 0 failed`.
- Runtime gate note:
  - Initial probe on stale runtime reproduced old re-download behavior.
  - Runtime was rebuilt/restarted from current binaries:
    - `dotnet build src/Clients/DotNetCloud.Client.SyncTray/DotNetCloud.Client.SyncTray.csproj`
    - restarted `dotnetcloud-sync-service` from `src/Clients/DotNetCloud.Client.SyncTray/bin/Debug/net10.0/`.
- File deletion verification (PASS):
  - File: `delete_test_linux_retry2_20260316_030012.txt`
  - Upload: `File upload complete ... NodeId=34370895-2422-4603-80e0-5796dd753a86`.
  - Delete propagation:
    - `Local file deleted, queuing server deletion: delete_test_linux_retry2_20260316_030012.txt`
    - `Deleting server node 34370895-2422-4603-80e0-5796dd753a86 for locally deleted file/folder`
  - Result: file did not reappear locally and no queue-download line was emitted for that file after delete.
- Directory deletion verification (PASS):
  - Directory: `deltest_dir_20260316_030153` with `inner.txt`.
  - Upload: `inner.txt` uploaded with `NodeId=e2655c3f-5d18-43e7-88f8-c9417a82a312`.
  - Delete propagation:
    - `Local file deleted, queuing server deletion: deltest_dir_20260316_030153/inner.txt`
    - `Deleting server node e2655c3f-5d18-43e7-88f8-c9417a82a312 for locally deleted file/folder`
  - Result: directory did not reappear locally.

Conclusion: Linux client runtime now reflects deletion propagation fix from `b4160c6`. Chain advanced to Step 2 (`Windows11-TestDNC`).

## Archived: Closeout Verification — P1 Echo Suppression / Device Identity CLOSED (2026-03-15)

Archived from Active Handoff on 2026-03-15 after server-side closeout verification on `mint22`.

**Story: P1 Echo Suppression + Device Identity — CLOSED across all three machines.**

- **Linux (`mint-dnc-client`):** PASSED — single-context parity restored. Upload completes, follow-up pass shows `RemoteChanges=1, LocalApplied=0`, no echo download. Archived evidence in section below.
- **Windows (`Windows11-TestDNC`):** PASSED — verified on MSIX `0.23.3.0`. Upload completes, follow-up pass shows `RemoteChanges=1, LocalApplied=0`, no echo download.
- **Server (`mint22`):** CLEAN — zero HTTP 5xx responses since deployment. Only benign EF Core `SaveChangesFailed` from concurrent duplicate uploads (expected race condition; one request wins, duplicate is discarded). Verified via:
  - Command: `sudo journalctl -u dotnetcloud --no-pager --since "2026-03-14" | grep "Request finished" | grep -E " 5[0-9]{2} "` → zero results.
  - Command: `sudo journalctl -u dotnetcloud --no-pager --since "2026-03-14" | grep -iE "unhandled exception|InternalServerError"` → zero results.
  - Verification timestamp: 2026-03-15T06:25 CDT.
- Upload endpoint verification scope: `POST /api/v1/files/upload/initiate`, `POST /api/v1/files/upload/*/complete`.

Upload hardening story: CLOSED. Full chain verification complete across all three machines.

## Archived: Duplicate Sync Context Cleanup — Linux Single-Context Re-Test PASSED (2026-03-15)

Archived from Active Handoff on 2026-03-15 after executing duplicate-context cleanup and re-verification on `mint-dnc-client`.

- Context registry cleanup applied:
  - File: `/home/benk/.local/share/DotNetCloud/Sync/contexts.json`
  - Removed context: `e7ba5002-dc72-4c97-a511-17f194ca79c5`
  - Retained context: `cb22726a-cdef-4cc8-a29c-755b22f1c899`
- Removed duplicate context data directory:
  - `/home/benk/.local/share/DotNetCloud/Sync/e7ba5002dc724c97a51117f194ca79c5`
- Service restart evidence:
  - `2026-03-15T11:11:18.3409516Z` `Loading 1 persisted sync context(s).`
- Verification file created:
  - `/home/benk/synctray/m2_single_ctx_20260315_061322.txt`
- Upload evidence:
  - `2026-03-15T11:13:23.0477390Z` `File upload starting ... m2_single_ctx_20260315_061322.txt`
  - `2026-03-15T11:13:23.2679168Z` `File upload complete ... NodeId=289d45f4-2c97-498c-920e-8eb5f61c6768`
- Follow-up pass evidence (expected behavior):
  - `2026-03-15T11:13:23.4984138Z` `Sync pass complete ... ContextId=cb22726a-cdef-4cc8-a29c-755b22f1c899 ... RemoteChanges=1, LocalQueued=0, LocalApplied=0`
- Download-path check for uploaded node:
  - No `File download starting` entry for `NodeId=289d45f4-2c97-498c-920e-8eb5f61c6768`.

Conclusion: Linux parity is restored under single-context configuration. Duplicate local context state was the blocker; server/device-identity behavior now matches Windows expectations.

## Archived: P1 Echo Suppression Fix — Linux Re-Verification FAILED (2026-03-15)

Archived from Active Handoff on 2026-03-15 after Linux parity re-verification completed with a failure outcome.

- Linux (`mint-dnc-client`) pulled latest `main` and executed runtime parity verification against `mint22`.
- Verification file created in sync root:
  - `/home/benk/synctray/echo-reverify-linux-20260315-090808.txt`
- Runtime evidence source:
  - `/home/benk/.local/share/DotNetCloud/logs/sync-service20260315.log`
- Upload evidence:
  - `2026-03-15T09:08:08.9586056Z` `File upload starting ... echo-reverify-linux-20260315-090808.txt`
  - `2026-03-15T09:08:09.0136307Z` `File upload complete ... NodeId=97471092-72de-4654-9217-f653d1a2059f`
- Follow-up pass evidence (unexpected behavior):
  - `2026-03-15T09:09:09.1872615Z` `Sync pass complete ... RemoteChanges=1, LocalQueued=0, LocalApplied=1`
  - Expected parity target was `RemoteChanges=1, LocalApplied=0` with no download.
- Echo download evidence for verification node:
  - `2026-03-15T09:09:09.1531502Z` `File download starting: NodeId=97471092-72de-4654-9217-f653d1a2059f`
  - `2026-03-15T09:09:09.2020480Z` `File download starting: NodeId=97471092-72de-4654-9217-f653d1a2059f`
- Subsequent pass reached idle state:
  - `2026-03-15T09:09:09.3059273Z` `Sync pass complete ... RemoteChanges=0, LocalQueued=0, LocalApplied=0`
- Note:
  - IPC-triggered sync (`socat` + Unix socket) was unavailable on this machine (`socat` not installed), so evidence used scheduled passes from the same runtime log.

Conclusion: Linux parity check failed for P1 echo suppression criteria. Server/client correlation is required before closing the fix.

## Archived: P1 Echo Suppression Fix — Windows Re-Verification Passed (2026-03-15)

Archived from Active Handoff on 2026-03-15 after Windows runtime re-verification completed successfully.

- Windows (`Windows11-TestDNC`) pulled latest `main` after the server-side `ChunkedUploadService` device-id fix and production DB migration application.
- Verification file created in sync root:
  - `C:\Users\benk\Documents\synctray\echo-reverify-20260315-014651.txt`
- Runtime evidence source:
  - `C:\ProgramData\DotNetCloud\Sync\logs\sync-service20260315.log`
- Upload evidence:
  - `2026-03-15T08:46:51.7198288Z` `File upload starting ... echo-reverify-20260315-014651.txt`
  - `2026-03-15T08:46:51.7920701Z` `File upload complete ... NodeId=e2174c04-8fbd-43cc-a853-e45cc2d9dd53`
- Immediate follow-up reconciliation evidence:
  - `2026-03-15T08:46:51.8976398Z` `Sync pass complete ... RemoteChanges=1, LocalQueued=0, LocalApplied=0`
  - This is the expected self-originated echo case: the server reported one remote change, but Windows applied nothing locally.
- Next scheduled pass evidence:
  - `2026-03-15T08:49:26.7000733Z` `Sync pass complete ... RemoteChanges=0, LocalQueued=0, LocalApplied=0`
- Download-path check:
  - No `File download starting` entry exists for verification node `e2174c04-8fbd-43cc-a853-e45cc2d9dd53`.
  - The verification file remained a single local artifact with unchanged create/write timestamp; no duplicate or conflict copy was created for that file.
- Note on log verbosity:
  - The explicit `Skipping self-originated change ... (device echo suppression)` message is emitted at debug level and was not present in the production Windows log configuration, so verification relied on the stronger runtime evidence above.

Conclusion: Windows echo suppression is working after the server-side fix and DB migration application. Next cycle advances to Linux (`mint-dnc-client`) for parity re-verification.

## Archived: P1 Sync Hardening — Client-Side Device Identity Deployment (2026-03-15)

Archived from Active Handoff on 2026-03-15 after Windows client reported echo suppression failure. Server-side bug identified and fixed.

- Windows (`Windows11-TestDNC`) built and installed MSIX `0.23.4.0`, device-id file created, tests passed (39/39 core, 27/27 service).
- Echo suppression FAILED at runtime: uploaded file was re-downloaded on next sync pass.
- Root cause: `ChunkedUploadService.CompleteUploadAsync` used per-request `_deviceContext.DeviceId` instead of `session.DeviceId` (captured at upload initiation). If the complete request didn't carry `X-Device-Id` header or device context was lost between requests, `FileNode.OriginatingDeviceId` was null, breaking echo suppression.
- Fix: both file-update (line 209) and new-file (line 265) paths now use `session.DeviceId ?? _deviceContext.DeviceId` fallback chain.
- Server redeployed with fix, all tests pass (607 Files + 138 Core + 176 Data = 921 total).

## Archived: Step 3 of 3 — Final Chain Closeout on `mint22` (2026-03-15)

Archived from Active Handoff on 2026-03-15 after server-side sanity verification completed.

- Pulled latest `main` with commit `1405b5d` (Windows handoff status updates).
- Reviewed archived Step 1 (Linux) and Step 2 (Windows) evidence — both passed clean.
- Server-side upload endpoint sanity check (since 2026-03-14):
  - Total `upload/initiate` requests: 547
  - Total `upload/*/complete` requests: 456
  - 5xx status codes: **0**
  - Structured `StatusCode` 5xx: **0**
  - Only errors observed: expired-token `invalid_token` 401s (normal token refresh cycle, not regressions).
- Cross-machine verification chain complete:
  - Linux (`mint-dnc-client`): dedup + echo suppression verified at runtime.
  - Windows (`Windows11-TestDNC`): dedup + echo suppression verified at runtime on `0.23.3.0` MSIX.
  - Server (`mint22`): zero regressions under verified client runtimes.

Conclusion: Upload dedup + echo suppression story fully verified across all three machines. Chain closed.

## Archived: Step 2 of 3 — Windows Install + Runtime Verification on `Windows11-TestDNC` (2026-03-15)

Archived from Active Handoff on 2026-03-15 after Windows-side verification completed and handoff advanced to `mint22`.

- Pulled latest `main` and confirmed target client fix commit is present:
  - `4c575cc fix: client-side upload dedup + echo suppression`
- Client.Core tests passed on Windows:
  - `dotnet test tests/DotNetCloud.Client.Core.Tests/`
  - Result: `164 passed, 0 failed`.
- Rebuilt publish payloads:
  - `artifacts/desktop-client-staging/0.1.0-alpha/win-x64/payload/SyncService/`
  - `artifacts/desktop-client-staging/0.1.0-alpha/win-x64/payload/SyncTray/`
- Built signed installer:
  - `artifacts/installers/dotnetcloud-sync-tray-win-x64-0.23.3-alpha.msix`
- Runtime gate initially showed stale runtime (`0.23.2.0`) with hash mismatch; package cleanup completed:
  - `Get-AppxPackage -Name "DotNetCloud.SyncTray" | Remove-AppxPackage`
  - `APPX_UNINSTALL: SUCCESS`
- Manual install completed for `0.23.3.0`; runtime gate then passed:
  - `APPX_VERSION: 0.23.3.0`
  - Service path: `C:\Program Files\WindowsApps\DotNetCloud.SyncTray_0.23.3.0_x64__xrs2wr7p8d2rc\SyncService\dotnetcloud-sync-service.exe`
  - `SYNC_SERVICE_EXE_MATCH: True`
  - `CLIENT_CORE_DLL_MATCH: True`
- Runtime evidence file:
  - `C:\ProgramData\DotNetCloud\Sync\logs\sync-service20260314.log`
- Verification file:
  - `seq-test-windows-20260314-234612.txt`
- Runtime behavior evidence:
  - Create event showed one upload initiation sequence (lines around `11355-11359`).
  - Append event showed one upload initiation sequence (lines around `11442-11446`).
  - No conflict evidence for verification file (`CONFLICT_LINES_FOR_FILE: 0`).

Conclusion: Windows runtime verification passed on installed `0.23.3.0` binaries; chain advanced to Step 3 on `mint22` for final closeout.

## Archived: Standby Monitoring — Upload Hardening Story (2026-03-15)

Archived from Active Handoff on 2026-03-14 to make room for client-side upload dedup + echo suppression deployment.

- Standby monitoring was active; no regression appeared.
- Windows client runtime evidence showed transient 429 bursts + successful auto token refresh.
- Linux client sanity retry verified successful upload flow.
- Story closed — superseded by client-side fix deployment (`4c575cc`).

---

## Archived: Step 1 of 3 — Linux Client Rebuild + Runtime Verification on `mint-dnc-client` (2026-03-15)

Archived from Active Handoff on 2026-03-15 after Linux-side verification completed and handoff advanced to Windows.

- Pulled latest `main` and executed required test suite:
  - `dotnet test tests/DotNetCloud.Client.Core.Tests/`
  - Result: `164 passed, 0 failed`.
- Rebuilt Linux client binaries:
  - `dotnet publish src/Clients/DotNetCloud.Client.SyncService/DotNetCloud.Client.SyncService.csproj -c Release -r linux-x64 --self-contained -o artifacts/desktop-client-staging/0.1.0-alpha/linux-x64/payload/SyncService/`
  - `dotnet publish src/Clients/DotNetCloud.Client.SyncTray/DotNetCloud.Client.SyncTray.csproj -c Release -r linux-x64 --self-contained -o artifacts/desktop-client-staging/0.1.0-alpha/linux-x64/payload/SyncTray/`
- Deployed and ran rebuilt binaries from:
  - `/home/benk/.local/opt/dotnetcloud-desktop-client/SyncService/dotnetcloud-sync-service`
  - `/home/benk/.local/opt/dotnetcloud-desktop-client/SyncTray/dotnetcloud-sync-tray`
- Runtime evidence source:
  - `/home/benk/.local/share/DotNetCloud/logs/sync-service20260314_001.log`
- Verification file A (`seq-test-linux-20260315T022520Z.txt`):
  - Single upload start + initiate sequence for file creation:
    - `02:25:29.9719697Z` `File upload starting ... seq-test-linux-20260315T022520Z.txt`
    - `02:25:29.9722245Z` `POST /api/v1/files/upload/initiate`
    - `02:25:30.0393849Z` `File upload complete ... seq-test-linux-20260315T022520Z.txt`
  - Echo pass observed without conflict copy:
    - `02:25:30.2021015Z` `Sync pass complete ... RemoteChanges=1, LocalQueued=0, LocalApplied=1`
- Verification file B (`seq-test-linux-20260315T022559Z.txt`):
  - Single upload start + initiate sequence for file creation:
    - `02:25:59.8492492Z` `File upload starting ... seq-test-linux-20260315T022559Z.txt`
    - `02:25:59.8495317Z` `POST /api/v1/files/upload/initiate`
    - `02:25:59.8993297Z` `File upload complete ... seq-test-linux-20260315T022559Z.txt`
  - Follow-up edit produced one additional upload cycle (expected for content change), not duplicate spam:
    - `02:26:39.8574525Z` `File upload starting ... seq-test-linux-20260315T022559Z.txt`
    - `02:26:39.8576453Z` `POST /api/v1/files/upload/initiate`
- Conflict-copy check (local filesystem):
  - `find /home/benk/synctray -maxdepth 1 -name 'seq-test-linux-20260315T022520Z (conflict*'` -> `0`
  - `find /home/benk/synctray -maxdepth 1 -name 'seq-test-linux-20260315T022559Z (conflict*'` -> `0`

Conclusion: Linux client verification passed for dedup and echo-suppression behavior; chain handoff advanced to `Windows11-TestDNC`.

---

## Archived: Optional Client Sanity Retry — Upload E2E on `mint-dnc-client` (2026-03-15)

Archived from Active Handoff on 2026-03-15 after optional sanity verification completed.

- Fresh test file created: `/home/benk/synctray/upload-e2e-sanity-1773536955.txt`.
- Client log evidence (`/home/benk/.local/share/DotNetCloud/logs/sync-service20260314.log`) confirms successful upload sequence:
  - `2026-03-15T01:09:17.4524998Z` `POST /api/v1/files/upload/initiate` -> `201`
  - `2026-03-15T01:09:16.7547499Z` `PUT /api/v1/files/upload/380f4de6-ec19-41a1-a686-580c6afe87e7/chunks/577e6832fad62431489ee549ad125bb24fe37f46e8c111323950ff9f65e49622` -> `200`
  - `2026-03-15T01:09:17.1026074Z` `POST /api/v1/files/upload/84e10978-24d1-474a-a4f3-1cf016d1cbfb/complete` -> `200`
- Upload completion evidence:
  - `2026-03-15T01:09:17.1071024Z` `File upload complete ... FileName=upload-e2e-sanity-1773536955.txt NodeId=f0807867-4519-4d36-909b-c04c68d589c0`
- Optional duplicate-name verification also observed:
  - `POST .../complete` returned `409` for parallel sessions for same filename.
  - Client log classified this as expected existing-file handling: `CompleteUpload returned 409 ... Treating as success.`
  - No `500` observed in the verification window.

Conclusion: optional sanity retry passed. Upload hardening story remains green from client runtime perspective on `mint-dnc-client`.

## Archived: Client Re-Verification — Upload Complete 500 Resolved on `mint-dnc-client` (2026-03-15)

Archived from Active Handoff on 2026-03-15 after verification completed.

- Fresh test file created: `/home/benk/synctray/upload-e2e-test-1773534949.txt`.
- Client log evidence (`/home/benk/.local/share/DotNetCloud/logs/sync-service20260314.log`) shows full successful sequence:
  - `2026-03-15T00:36:22.1527216Z` `POST /api/v1/files/upload/initiate` -> `201`
  - `2026-03-15T00:36:22.1918408Z` `PUT /api/v1/files/upload/39ca2304-9012-4a88-83c1-b8154832d43a/chunks/9f1d9a31b19ff8659781e0ee0fb28424ab05687e12aca7aa6dc5966a40e35da9` -> `200`
  - `2026-03-15T00:36:22.2229962Z` `POST /api/v1/files/upload/39ca2304-9012-4a88-83c1-b8154832d43a/complete` -> `200`
- Complete response envelope included:
  - `id`: `280339db-3ece-4a00-8129-2a688ede1a79`
  - `name`: `upload-e2e-test-1773534949.txt`
  - `contentHash`: `7172fa139d61bcf795a2b5dc0d3d78756f86839f0d2776a6ec83765eaba06b25`
- Upload completion line:
  - `2026-03-15T00:36:22.2275382Z` `File upload complete ... NodeId=280339db-3ece-4a00-8129-2a688ede1a79`
- Tree visibility evidence:
  - `2026-03-15T00:36:22.2518419Z` `ReadEnvelopeDataAsync<SyncTreeNodeResponse>` from sync tree call shows updated root payload length increase (`7264`), immediately after successful complete.

Conclusion: the prior `complete` 500 class is resolved for the verification scenario; upload now completes successfully end-to-end on `mint-dnc-client`.

## Archived: Upload Complete 500 — Server-Side Fix (2026-03-15)

Archived from Active Handoff on 2026-03-15 — root cause identified and fixed on `mint22`.

- **Root cause:** `SyncCursorHelper.AssignNextSequenceAsync` used `db.Database.SqlQueryRaw<long>(...).SingleAsync()`. EF Core 10 considers the P0.1 atomic upsert SQL (`INSERT ... ON CONFLICT DO UPDATE ... RETURNING`) non-composable. `.SingleAsync()` attempts to compose a LINQ operator on top, throwing `System.InvalidOperationException: 'FromSql' or 'SqlQuery' was called with non-composable SQL and with a query composing over it.`
- **Fix:** Replaced `.SingleAsync(ct)` with `.ToListAsync(ct)).Single()` — materializes the raw SQL result first, then applies `.Single()` on the in-memory list. No LINQ composition on the SQL query.
- **File changed:** `src/Modules/Files/DotNetCloud.Modules.Files.Data/SyncCursorHelper.cs` (line 43)
- **Evidence:** 2,150 tests pass (581 files module), 0 failures. Server redeployed to `mint22` and healthy at `https://mint22:15443/health/live`.
- **Binary verification:** `DotNetCloud.Modules.Files.Data.dll` timestamp `Mar 14 19:27`, process PID `95716` started `19:28`.

## Archived: Upload Retry Verification on `mint-dnc-client` (2026-03-15)

Archived from Active Handoff on 2026-03-15 when replaced by server-side `complete` 500 investigation on `mint22`.

- Verification run on `main` commit `1f0d700` (includes gzip decompression fix `af66b41`).
- Fresh file created in sync folder: `/home/benk/synctray/upload-verify-test-1773533399.txt`.
- Evidence confirms upload flow progressed beyond prior hash-mismatch/409 issue:
  - `POST /api/v1/files/upload/initiate` returned `201`.
  - Response included `missingChunks=[737b133ef2d09bb83f53a8a768068ae32dc30bd3bcd69e2a6f7ab34180bc3cc2]`.
  - `PUT /api/v1/files/upload/{sessionId}/chunks/{hash}` returned `200` for active attempts (with one intermittent 500 on a parallel session that later retried to 200).
- New blocker: `POST /api/v1/files/upload/{sessionId}/complete` consistently returned `500` across retries.
- Observed failing session IDs:
  - `27897c31-2d37-4649-ba52-2e5fe55bd75d`
  - `56a55d92-b0e6-4967-9966-66fd6eec0844`
- Representative failing request IDs: `f923097bef0f4e2b92553bb02b871a00`, `d8279a0ad4654e14bf7f8f132a23b412`, `a638e6f6e7b1486d9cbc3102d79388b5`, `1b0d5f849e604c8eb2f3f0a0f1542459`, `627395a815874053b075fcb8f6365709`, `2bba60391a5e4f87aa3166c472557458`.
- Client log evidence source: `/home/benk/.local/share/DotNetCloud/logs/sync-service20260314.log` (`2026-03-15T00:09:59Z` through `00:11:12Z`).
- Conclusion: gzip request decompression fix resolved the original false-409 chunk hash mismatch class, but upload completion now fails server-side with 500 and requires server investigation.

## Archived: Chunk PUT 409 Conflict — Server-Side Fix (2026-03-14)

Archived from Active Handoff on 2026-03-14 — root cause identified and fixed.

- **Root cause:** Server had no request decompression middleware. Client sends `Content-Encoding: gzip` on chunk PUT bodies. Server read raw gzip bytes → `ContentHasher.ComputeHash()` → SHA-256 of compressed data ≠ declared chunk hash → `ValidationException` → mapped to 409 Conflict. Client treated 409 as "chunk already exists" → silently skipped. Chunks were never stored. `CompleteUpload` then failed (missing chunks or name-exists check) → also 409.
- **Fix:** Added `builder.Services.AddRequestDecompression()` and `app.UseRequestDecompression()` to `Program.cs`. ASP.NET Core now auto-decompresses gzip/br/deflate request bodies before controllers read `Request.Body`.
- **Commit:** `af66b41`
- **Verification:** Server redeployed via `redeploy-baremetal.sh`, service active since 2026-03-14 19:05:02 CDT (PID 85460). Health endpoint healthy. 1,516 tests passing (0 failures).
- **Tests run:** Server (329), Files (581), Client (160), Core (138), Data (176), Integration (132) — all green.

## Archived: Upload Chunk Failure Diagnostic — Client Log Capture on `mint-dnc-client` (2026-03-14)

Archived from Active Handoff on 2026-03-14 when replaced by server-side 409 investigation on `mint22`.

- Client log path verified: `/home/benk/.local/share/DotNetCloud/logs/sync-service20260314.log`.
- `upload/initiate` for `seq-test-linux.txt` returned `201` with:
  - `sessionId`: `d32c8036-ee00-4de4-bb52-8a2fd7f61504`
  - `existingChunks`: `[]`
  - `missingChunks`: `[5d7383609c20886a2b19d783205b90d3d28a64c6efa6c66f4c7ffa462fe50bea]`
- Client immediately issued `PUT /api/v1/files/upload/d32c8036-ee00-4de4-bb52-8a2fd7f61504/chunks/5d7383609c20886a2b19d783205b90d3d28a64c6efa6c66f4c7ffa462fe50bea`.
- Chunk PUT response was `409 Conflict` (request reached server from client; not a silent client drop).
- `POST /api/v1/files/upload/d32c8036-ee00-4de4-bb52-8a2fd7f61504/complete` also returned `409`, and client treated it as success for existing file semantics.
- No `File upload failed` record for this file in the captured window; no `ApplyLocalChangesAsync` exception tied to `seq-test-linux.txt`.
- Diagnostic conclusion: current blocker is server-side contract inconsistency (`missingChunks` says upload needed, chunk PUT returns conflict).

## Archived: Linux Runtime Verification — Blocked by Upload/Download API Errors (2026-03-14)

Archived from Active Handoff on 2026-03-14 when replaced by upload chunk failure diagnostic task.

- Runtime verification on `mint-dnc-client` partially completed: OAuth login, cursor/tree fetch, upload initiate all working.
- Blockers found: `upload/initiate` intermittent 429 under burst (168 calls, 9 with 429), and `GET /files/{id}/chunks` returning 404 for some nodes.
- P0 sync hardening fixes (atomic SyncSequence, unique name constraint, atomic chunk refcount) deployed to `mint22` to address root causes.
- New issue discovered post-P0: client uploads initiate but chunks never arrive at server. Zero `PUT .../chunks/{hash}` requests in server logs. Upload path has never been exercised from desktop clients (all prior uploads via web UI).

## Archived: Linux Sync Bring-Up Execution Trail (2026-03-14)

Archived from Active Handoff on 2026-03-14 to enforce single active task policy.

### Summary of Archived Execution Updates

- Initial Linux bring-up on `mint-dnc-client` validated non-root service/tray startup, IPC connectivity, and OAuth discovery to `https://mint22:15443/.well-known/openid-configuration` (HTTP 200), but did not complete interactive OAuth login through a full pass.
- Reconciliation hardening landed in `SyncEngine` to remove stale `LocalFileRecord` entries when local files are missing and re-queue missing downloads. Regression test added: `SyncAsync_ReconcileWithStaleFileRecord_RemovesRecordAndQueuesDownload`.
- Linux runtime hardening follow-up landed:
  - remote path resolution fallback using `ParentId` + path map,
  - case-insensitive node-type helpers,
  - bounded/jittered 429 Retry-After handling,
  - selective-sync folder browser directory-type handling.
- Paced E2E run confirmed upload-path success (initiate 201, chunk/complete 409-as-success) and cursor/tree calls, but exposed rapid post-pass re-entry leading to `/api/v1/files/sync/tree` 429 pressure.
- Per-user singleton enforcement landed for both SyncService and SyncTray using user-local lock files to prevent duplicate same-user processes.
- Sync re-entry coalescing hardening landed in `SyncEngine`:
  - overlapping `SyncAsync` requests now collapse into one trailing rerun,
  - regression test added: `SyncAsync_BurstWhileRunning_CoalescesIntoSingleTrailingPass`.

### Archived Validation Snapshot

- `DotNetCloud.Client.Core.Tests`: 160 passed, 0 failed.
- `DotNetCloud.Client.SyncService.Tests`: 27 passed, 0 failed.
- `DotNetCloud.Client.SyncTray.Tests`: 72 passed, 0 failed.

### Archived Remaining Work Item

- Complete interactive Linux OAuth + one clean upload/download full pass on `mint-dnc-client` with timestamped logs proving no immediate rapid re-entry churn.

## Archived: Sync 404 Runtime Verification Closeout (2026-03-13)

Client agent completed final runtime verification on `Windows11-TestDNC` with SyncTray `0.23.2.0` after two client hardening follow-ups (404 terminal classification + reconciliation requeue suppression).

**Final observed outcomes:**

- `err.txt` exists locally at `C:\Users\benk\Documents\synctray\Test\err.txt` with size `0` bytes.
- `create_admin.cs` remains missing locally (expected because server blob is missing and endpoint returns 404).
- Latest pass log (UTC):
  - `Sync pass starting ...` at `2026-03-13T22:55:59.7838693Z`
  - `Sync pass complete ... DurationMs=491, RemoteChanges=0, LocalQueued=0, LocalApplied=0` at `2026-03-13T22:56:00.2752546Z`

**Conclusion:** retry churn and reconciliation requeue churn are both resolved for this incident. No active cross-machine blocker remains.

## Archived: Sync E2E Retry — Client Verification (2026-03-13)

Client agent verified the server-side sync fixes (cursor path + rate limit raise) end-to-end on `Windows11-TestDNC`:

**Test procedure:** Wiped `state.db` in MSIX service context (`ff717557-133a-49b7-b91f-0ab8cecaceee`) at `C:\WINDOWS\system32\config\systemprofile\AppData\Local\DotNetCloud\Sync\`, preserved `.tok` auth file, restarted `DotNetCloudSync` service.

**Results (4 sync passes observed: 16:12, 16:17, 16:17:47, 16:18:09 UTC):**

- `GET /api/v1/files/sync/changes?limit=500` → **200 OK** (6ms). Client received cursor-based Object format (proven by subsequent pass using `cursor=MDE5Y2MxYWMtZGE0Mi03MzdjLWIwYWItZDBmMmVjY2E4MDE5OjA%3D`). [OK]
- `GET /api/v1/files/sync/tree` → **200 OK** (8–25ms). [OK]
- `POST /connect/token` (refresh) → **200 OK** (209ms). [OK]
- **Zero 429 errors** across all 4 passes. [OK]
- **Zero 404 errors.** [OK]
- **Zero Error-level log entries.** [OK]
- Files on disk: 8 files synced (from prior download), local state.db cursor persisted correctly.
- FileSystemWatcher reactive sync working — file creation/rename triggers immediate sync passes.

**Finding — Upload gap:** The sync engine currently only handles server→client (download). New local files are NOT detected or queued as `PendingUpload`. `ApplyLocalChangesAsync` only processes already-queued pending operations; there is no local filesystem scan that compares local files against state.db to detect new/modified files. Client→server upload of new files is not yet implemented.

## Archived: Sync Changes Shape + Rate Limit Fix (2026-03-13)

Server agent fixed two sync blockers:

1. **`SyncController` cursor path**: `Core.Server/Controllers/SyncController.cs` was using the legacy `since` path (returning `IReadOnlyList<SyncChangeDto>` flat array) instead of the cursor path (`PagedSyncChangesDto`). Updated controller to match `Files.Host` implementation — now supports `cursor`, `since` (legacy), `limit`, and `folderId` params. No cursor/since → cursor path returns `{changes, nextCursor, hasMore}`.
2. **Chunk download rate limit**: `appsettings.json` `ModuleLimits.chunks` raised from 3000 → 10000 permits/60s to prevent 429s during initial sync bursts.

Deployed to mint22 (2026-03-13). Binary timestamp: `2026-03-13 08:15:33`. Health: Healthy. Endpoint verified: `GET /api/v1/files/sync/changes?limit=5` → 401 (auth required, correct).

## Archived: Chat Message Sender Names Fix (2026-03-12)

Server agent deployed display name resolution for chat messages via `_displayNameCache` + `ResolveDisplayNamesAsync()`. All message paths (initial load, load-more, send, edit, search) resolve sender names. Deployed to mint22, verified Healthy.

## Archived: Chat UI Fixes — Invite, Online Status, MemberListPanel (2026-03-12)

Server agent deployed channel invite UI, fixed member online status (current user shows "Online"), fixed MemberListPanel CSS class mismatch, overhauled MemberListPanel dark theme styling. All verified on mint22 — health checks Healthy, CSS bundle 200 OK.

## Archived: Channel Invite System — Migration + Deploy (2026-03-12)

Server agent generated PostgreSQL EF migration for ChannelInvite table, fixed corrupted SQL Server model snapshot (was PostgreSQL in Designer but SQL Server in snapshot), applied migration to production DB, redeployed to mint22. All health checks Healthy. 283 chat tests pass.

## Archived: Chat Permission Hardening + Members Display Names (2026-03-12)

Deployed to mint22. Role-based UI gating, membership checks, announcement author-only edits, display names in members panel. All verified healthy.

## Archived: Chat UI CSS — Visual Verification (2026-03-12)

Server agent created 8 new `.razor.css` files and overhauled 6 existing ones (14 total chat component stylesheets). Deployed to mint22, health verified Healthy, 263 Chat tests passing.

**Client verification result:** FAILED — CSS not loading. Root cause: the `<link>` tag for `DotNetCloud.Modules.Chat.styles.css` was never added to `App.razor`. All 14 stylesheets compiled correctly but the browser never requested them. Fix applied by client agent (added missing link tag). See Active Handoff for details.

---

## Resolved Issues (Issues #1–#22, 2026-03-07 to 2026-03-08)

| #   | Issue                                                  | Root Cause                                                                      | Fix                                                                              | Side   |
| --- | ------------------------------------------------------ | ------------------------------------------------------------------------------- | -------------------------------------------------------------------------------- | ------ |
| 1   | `invalid_client` on authorize                          | `dotnetcloud-desktop` not registered                                            | Added OIDC client seeder with upsert                                             | Server |
| 2   | `invalid_scope` on authorize                           | `files:read`/`files:write` not registered                                       | Added scope registration + client permissions                                    | Server |
| 3   | `404` on `GET /connect/authorize`                      | Only `POST` mapped                                                              | Changed to `GET`+`POST` mapping                                                  | Server |
| 4   | Login redirect to wrong path                           | `/login` instead of `/auth/login`                                               | Corrected redirect path                                                          | Server |
| 5   | Placeholder JSON on authenticated authorize            | Not calling OpenIddict `SignIn`                                                 | Reworked passthrough to issue `SignIn`                                           | Server |
| 6   | TLS errors on token exchange                           | Self-signed cert not trusted by client                                          | Client-side bypass for local/LAN hosts                                           | Client |
| 7   | Token JSON field mapping                               | Snake_case `access_token` etc. not mapped                                       | Client DTO mapping + typed HttpClient                                            | Client |
| 8   | `UserId = Guid.Empty`                                  | Access tokens encrypted (JWE); no OIDC claims; no userinfo endpoint             | `DisableAccessTokenEncryption()`, DB claim lookup, userinfo registration         | Server |
| 9   | Sync endpoints `404`                                   | `SyncController` in `Files.Host` (not loaded)                                   | Added `SyncController` to `Core.Server`                                          | Server |
| 10  | TLS errors on sync API calls                           | `DotNetCloudSync` named HttpClient had no cert bypass                           | Added cert bypass to named client registration                                   | Client |
| 11  | Sync calls required `userId` query param               | Server controller bound `userId` from query string                              | Derived `CallerContext` from bearer claims; removed `userId` param               | Server |
| 12  | Sync response deserialization mismatch                 | Server returned envelope-wrapped sync payloads                                  | Changed sync responses from `Ok(Envelope(...))` to `Ok(...)`                     | Server |
| 13  | Token refresh was a stub                               | `RefreshAccessTokenAsync` did nothing                                           | Implemented actual refresh: API call → save tokens → update accessor             | Client |
| 14  | Missing `client_id` in refresh request                 | OpenIddict requires `client_id` for public clients                              | Added `clientId` parameter to `RefreshTokenAsync`                                | Client |
| 15  | `DateTime` serialization bug — tokens appear unexpired | `DateTimeKind` lost after JSON roundtrip                                        | Changed `ExpiresAt` from `DateTime` to `DateTimeOffset` across client chain      | Client |
| 16  | Refresh token `invalid_grant`                          | Ephemeral RSA keys regenerated on every restart                                 | Created `OidcKeyManager` for persistent PEM key files; fixed config key names    | Server |
| 17  | Sync API returns 403 with valid bearer token           | No `[Authorize]` attribute; default auth scheme was cookies                     | Added OpenIddict bearer `[Authorize]` to `FilesControllerBase`                   | Server |
| 18  | Files API returns 403 "Caller user ID does not match"  | 20 `FilesController` endpoints used `[FromQuery] Guid userId`                   | Changed all to `GetAuthenticatedCaller()`; removed `userId` param                | Server |
| 19  | Files API responses double-envelope wrapped            | `Ok(Envelope(data))` + `ResponseEnvelopeMiddleware`                             | Removed `Envelope()` calls; middleware handles wrapping                          | Server |
| 20  | Sync changes endpoint returns 500                      | `since` parsed as `DateTime Kind=Unspecified`; Npgsql rejects for `timestamptz` | `DateTime.SpecifyKind(since, DateTimeKind.Utc)`; added general exception handler | Server |
| 21  | Chunk manifest deserialization failure                 | Server returns `string[]`; client expected object with `Chunks`+`TotalSize`     | Client deserializes `List<string>` and maps to `ChunkManifestResponse`           | Client |
| 22  | Sync flattens directory structure                      | `ResolveLocalPathAsync` used filename only, ignoring `ParentId`                 | Client fetches folder tree, builds `nodeId→path` map, creates dirs before files  | Client |

## Verified State at Milestone Completion

### Server (mint22, commit `69dd5eb`)

- Build: 0 errors, 0 warnings
- Tests: 304 server + 85 auth + 513 files = 902 passed
- Health: `https://localhost:15443/health/live` → Healthy

### Client (Windows11-TestDNC, commit `6a9ccb0`)

- Build: 0 errors, 0 warnings
- Tests: 53 Core + 24 SyncService + 24 SyncTray = 101 passed
- Sync: 7 files into correct subdirectories with full directory hierarchy

### End-to-End Flow Verified

OAuth login → token exchange → sync changes → tree → reconcile → chunk manifest → chunk download → file assembly. 7 files synced into `clients/`, `Finance/`, `Pictures/`, `Test/`, and root.

---

## Resolved Issues (Issues #23–#42, 2026-03-08 to 2026-03-09)

Archived: 2026-03-09. Full git history preserved in commits `c69aeac` through `c70bd47`.

| #   | Issue                                                                  | Commit(s)                          | Side   |
| --- | ---------------------------------------------------------------------- | ---------------------------------- | ------ |
| 23  | Batch 1 Task 1.1 — Sync Service Logging                                | `c69aeac`                          | Client |
| 24  | Batch 1 Task 1.1b — Audit Logging                                      | `c585dae`                          | Server |
| 25  | Batch 1 Task 1.2 — Request Correlation IDs                             | `97afdd8`                          | Client |
| 26  | Batch 1 Task 1.3 — Rate Limiting                                       | `4570c16`                          | Server |
| 27  | Batch 1 Task 1.4 — Chunk Integrity (SHA-256)                           | Windows 2026-03-08                 | Client |
| 28  | Batch 1 Tasks 1.5/1.6/1.7 — Retry / WAL / Upload Queue                 | `1aa6b18`                          | Client |
| 29  | Batch 1 Tasks 1.8/1.9 — Temp-file atomicity / Malware scanning stub    | `82ca53b`                          | Client |
| 30  | Batch 2 Task 2.1 — CDC chunking (FastCDC)                              | `3a7e0ae` / `bc9e08a`              | Both   |
| 31  | Batch 2 Task 2.2 — Streaming upload/download pipeline                  | `7cbc12e`                          | Both   |
| 32  | Batch 2 Task 2.3 — Brotli compression for chunk transfers              | `032f6a2`                          | Both   |
| 33  | Batch 3 Task 3.1 — `.syncignore` pattern matching                      | `a9c6812`                          | Client |
| 34  | Batch 3 Task 3.2 — Persistent upload sessions (crash recovery)         | `4243328`                          | Client |
| 35  | Batch 3 Task 3.3 — Locked file handling (VSS on Windows)               | `b971551`                          | Client |
| 36  | Batch 3 Task 3.4 — Per-file transfer progress in Tray UI               | `7f93226`                          | Client |
| 37  | Batch 3 Task 3.5 — Conflict resolution UI (DiffPlex 5-strategy)        | `8508afc`                          | Client |
| 38  | Batch 2 Tasks 2.4+2.5 — Server-issued sync cursor + paginated changes  | `c81495d` / `1a9c4c6`              | Both   |
| 39  | Batch 2 Task 2.6 — ETag / chunk-download file-system cache             | `c81495d` / `1a9c4c6`              | Both   |
| 40  | Batch 3 Task 3.6 — Idempotent upload operations (hash pre-check)       | `3504932`                          | Client |
| 41  | Batch 4 Task 4.1 — Case-sensitivity conflict detection (NAME_CONFLICT) | `3504932`                          | Client |
| 42  | Batch 4 Task 4.2 — POSIX permission metadata sync                      | `c70bd47`                          | Both   |
| 43  | Batch 4 Task 4.3 — Symbolic link policy                                | Server `d3a6422`, Client `1cd594a` | Both   |
| 44  | Batch 4 Task 4.4 — inotify/inode health monitoring                     | Server `d3a6422`, Client `1cd594a` | Both   |
| 45  | Batch 4 Task 4.5 — Path length/filename compatibility validation       | Server `d3a6422`, Client `1cd594a` | Both   |

### Verified State at Batch 1–4.5 Completion

**Server (mint22, commit `d3a6422`):** Build 0 errors, all tests pass.  
**Client (Windows11-TestDNC, commit `1cd594a`):** Build 0 errors, 123/123 tests pass.

---

## Sprint A Archive (Phase 1.19.2, archived 2026-03-10)

The following Sprint A updates were moved from
`CLIENT_SERVER_MEDIATION_HANDOFF.md` to keep the active handoff document small.
Active entries should remain in the handoff doc; older completed updates belong here.

### Sprint A Update #1 - Server Kickoff (`phase-1.19.2`)

**Date:** 2026-03-10  
**Owner:** Server (`mint22`)  
**Status:** in-progress ☐

### Send to Server Agent

Execute Sprint A for `phase-1.19.2` in `tests/DotNetCloud.Integration.Tests/`.

Required coverage:

1. REST CRUD/tree/search/favorites end-to-end tests.
2. Chunked upload E2E tests (initiate, upload, complete, dedup behavior, quota rejection path).
3. Version/share/trash end-to-end tests.
4. WOPI and sync endpoint smoke tests (auth enforcement + payload shape).
5. Provider matrix execution notes: PostgreSQL required; SQL Server if available.

### Request Back

- commit hash: `<SERVER_COMMIT_HASH>`
- exact tests added/updated (file paths + test names):
  - `<tests/DotNetCloud.Integration.Tests/...>`
  - `<TestClass.TestName>`
- raw endpoint/URL used for any failing test:
  - `<METHOD /api/v1/...>`
- raw error/query params:
  - `<error payload / query string>`
- raw log lines around failure (timestamped):
  - `<2026-03-10T..Z ...>`
- intentionally deferred coverage (if any):
  - `<deferred item + reason>`

### Server Progress Checklist

- [x] Test-gap inventory posted
- [x] New REST integration tests added
- [x] New chunked upload E2E tests added
- [x] New version/share/trash E2E tests added
- [x] WOPI + sync smoke tests added
- ☐ PostgreSQL run completed
- [x] SQL Server run attempted/documented
- [x] Evidence returned (commit/tests/logs)

### Build/Test Commands (run from repo root on `mint22`)

- `dotnet build tests/DotNetCloud.Integration.Tests/DotNetCloud.Integration.Tests.csproj`
- `dotnet test tests/DotNetCloud.Integration.Tests/DotNetCloud.Integration.Tests.csproj`
- `dotnet test tests/DotNetCloud.Integration.Tests/DotNetCloud.Integration.Tests.csproj --filter "FullyQualifiedName~Files"`

### Sprint A Update #2 - Initial Inventory + First Expansion (Server)

**Date:** 2026-03-10  
**Owner:** Server (`mint22`)  
**Status:** in-progress ☐

**Coverage inventory before changes (integration project):**

- Existing Files coverage concentrated in isolation tests (`FilesRestIsolationIntegrationTests`, `FilesGrpcIsolationIntegrationTests`).
- Non-files coverage present for auth/health and DB matrix scaffolding.
- Gaps confirmed: broader CRUD workflow assertions, sync/WOPI smoke in REST class, and deeper end-to-end chunk/version/share/trash matrix scenarios.

**Completed in this update:**

- Added first Sprint A REST workflow expansion in `tests/DotNetCloud.Integration.Tests/Api/FilesRestIsolationIntegrationTests.cs`:
  - `FileListSearchFavoritesAndRecent_WorkForOwner`
  - `SyncEndpoints_TreeChangesAndReconcile_ReturnSuccess`
  - `WopiDiscoveryEndpoints_ReturnExpectedShape`
- Hardened payload handling in integration assertions for raw + envelope responses:
  - `tests/DotNetCloud.Integration.Tests/Infrastructure/ApiAssert.cs`
- Added `DataOrRoot` handling in Files REST integration tests for mixed response shapes.

**Test evidence (local run on mint22):**

- Command:
  - `dotnet test tests/DotNetCloud.Integration.Tests/DotNetCloud.Integration.Tests.csproj --filter "FullyQualifiedName~FilesRestIsolationIntegrationTests"`
- Result:
  - total: 7, failed: 0, succeeded: 7, skipped: 0

**Still pending in Sprint A:**

- Chunked upload E2E depth (resume/dedup/quota permutations beyond isolation path)
- Version/share/trash end-to-end depth expansion
- PostgreSQL and SQL Server matrix execution notes for new tests

### Sprint A Update #3 - Deeper Files REST E2E Coverage (Server)

**Date:** 2026-03-10  
**Owner:** Server (`mint22`)  
**Status:** in-progress ☐

**Completed in this update:**

- Added deeper Files REST integration tests in `tests/DotNetCloud.Integration.Tests/Api/FilesRestIsolationIntegrationTests.cs`:
  - `UploadInitiation_ReportsExistingChunks_ForDedup`
  - `ShareLifecycle_CreateUpdateRevoke_WorksForOwner`
  - `VersionEndpoints_ListGetAndLabel_WorkForUploadedFile`
  - `TrashLifecycle_ListSizeAndPurge_WorksForOwner`
- Expanded response-shape unwrapping helper in the same file to handle nested `data` envelopes.

**Test evidence (local run on mint22):**

- Command:
  - `dotnet test tests/DotNetCloud.Integration.Tests/DotNetCloud.Integration.Tests.csproj --filter "FullyQualifiedName~FilesRestIsolationIntegrationTests"`
- Result:
  - total: 11, failed: 0, succeeded: 11, skipped: 0

- Command:
  - `dotnet test tests/DotNetCloud.Integration.Tests/DotNetCloud.Integration.Tests.csproj --filter "FullyQualifiedName~Files"`
- Result:
  - total: 14, failed: 0, succeeded: 14, skipped: 0

**Remaining Sprint A gaps:**

- Provider matrix execution notes for the expanded suite (PostgreSQL required, SQL Server if available).

### Sprint A Update #4 - Provider Matrix Execution Notes (Server)

**Date:** 2026-03-10  
**Owner:** Server (`mint22`)  
**Status:** in-progress ☐

**Command executed:**

- `dotnet test tests/DotNetCloud.Integration.Tests/DotNetCloud.Integration.Tests.csproj --filter "FullyQualifiedName~MultiDatabaseMatrixTests"`
  - Result: total 21, succeeded 21, failed 0 (in-memory naming-strategy matrix)

- `dotnet test tests/DotNetCloud.Integration.Tests/DotNetCloud.Integration.Tests.csproj --filter "FullyQualifiedName~DockerDatabaseIntegrationTests"`
  - Result: total 12, succeeded 0, skipped 12, failed 0

**Interpretation:**

- SQL Server path was attempted and documented via `DockerDatabaseIntegrationTests`, but no runnable SQL Server source was detected in this environment (tests skipped).
- PostgreSQL real-container execution was also unavailable in this environment (tests skipped), so PostgreSQL-required real-provider confirmation remains blocked pending container/runtime availability.

**Next action to close Sprint A matrix requirement:**

- Re-run `DockerDatabaseIntegrationTests` on a host with Docker available (or with reachable local SQL Server for SQL lane) and attach raw pass/fail logs.

## Sprint A Archive Continuation (Phase 1.19.2 - updates #5-#9, archived 2026-03-10)

### Sprint A Update #5 - Local Verification After Main Pull (Server)

**Date:** 2026-03-10  
**Owner:** Server (`Windows workspace`)  
**Status at time of update:** in-progress ☐

**Command executed:**

- `dotnet test tests/DotNetCloud.Integration.Tests/DotNetCloud.Integration.Tests.csproj --filter "FullyQualifiedName~FilesRestIsolationIntegrationTests"` (11/11)
- `dotnet test tests/DotNetCloud.Integration.Tests/DotNetCloud.Integration.Tests.csproj --filter "FullyQualifiedName~Files"` (14/14)
- `dotnet test tests/DotNetCloud.Integration.Tests/DotNetCloud.Integration.Tests.csproj --filter "FullyQualifiedName~MultiDatabaseMatrixTests"` (21/21)
- `dotnet test tests/DotNetCloud.Integration.Tests/DotNetCloud.Integration.Tests.csproj --filter "FullyQualifiedName~DockerDatabaseIntegrationTests"` (12 skipped)

### Sprint A Update #6 - Remaining Endpoint-Depth Coverage Added (Server)

**Date:** 2026-03-10  
**Owner:** Server (`Windows workspace`)  
**Status at time of update:** in-progress ☐

**Tests added/updated (`FilesRestIsolationIntegrationTests.cs`):**

- `WopiFileEndpoints_CheckGetPut_WorkWithGeneratedToken`
- `VersionRestore_RestoresPreviousContent`
- `TrashRestore_WorkflowRestoresNodeVisibility`
- `PublicShare_WithPassword_RequiresPasswordAndResolvesWithCorrectPassword`
- `BulkOperations_MoveCopyDeleteAndPermanentDelete_ReturnExpectedCounts`

**Results:**

- Files rest filter: 16/16 passed
- Files filter: 19/19 passed

**Iteration note:**

- WOPI token path handled disabled provider guard (`DB_INVALID_OPERATION`) correctly.

### Sprint A Update #7 - Provider Matrix Retry (Server, Linux host)

**Date:** 2026-03-10  
**Owner:** Server (`Linux workspace`)  
**Status at time of update:** in-progress ☐

**Command executed:**

- `docker --version && docker ps --format '{{.Names}}' && dotnet test tests/DotNetCloud.Integration.Tests/DotNetCloud.Integration.Tests.csproj --filter "FullyQualifiedName~DockerDatabaseIntegrationTests"`

**Result:**

- Docker runtime missing on host (`docker` command not found), provider matrix still blocked in this attempt.

### Sprint A Update #8 - Provider Matrix Completed (Server, Linux host)

**Date:** 2026-03-10  
**Owner:** Server (`Linux workspace`)  
**Status at time of update:** completed [OK]

**Key points:**

- Docker confirmed available (`Docker version 28.2.2`).
- `DatabaseContainerFixture` hardened with thread-safe Docker detection and `/usr/bin/docker` fallback.
- `DockerDatabaseIntegrationTests`: 12/12 passed.
- PostgreSQL lane: 6/6 passed.
- SQL Server lane: 6/6 passed.

### Sprint A Update #9 - Client Compatibility Validation Sign-Off (Server, Windows workspace)

**Date:** 2026-03-10  
**Owner:** Server (`Windows workspace`)  
**Status at time of update:** completed [OK]

**Command executed:**

- `dotnet test tests\DotNetCloud.Client.Core.Tests\DotNetCloud.Client.Core.Tests.csproj --filter "FullyQualifiedName~DotNetCloudApiClientTests"` (20/20)
- `dotnet test tests\DotNetCloud.Client.Core.Tests\DotNetCloud.Client.Core.Tests.csproj --filter "FullyQualifiedName~SyncEngineTests"` (28/28)

**Assessment:**

- No response-envelope contract regressions.
- No auth-flow regressions for Files/sync endpoint assumptions.

## Resolved Issues Archive (Batch 5, archived 2026-03-10)

### Issue #46: Batch 5 Task 5.1 - Bandwidth Throttling

**Side:** Client-only  
**Status:** completed [OK]

**Archived implementation summary:**

- Added `UploadLimitKbps` / `DownloadLimitKbps` on `SyncContext`.
- Implemented `ThrottledStream` token-bucket throttling.
- Implemented `ThrottledHttpHandler` for upload/download stream throttling.
- Wired context-specific throttling pipeline in `SyncContextManager` when limits are non-zero.
- Persisted limits via `sync-settings.json` bandwidth section.
- Added unit tests for unlimited pass-through and throttling behavior.

### Issue #47: Batch 5 Task 5.2 - Selective Sync Folder Browser

**Side:** Client-only  
**Status:** completed [OK]

**Archived implementation summary:**

- Added `FolderBrowserItemViewModel` with three-state checkbox propagation.
- Added `FolderBrowserViewModel` for tree load + selective sync rule persistence.
- Added Avalonia folder browser view/dialog integration.
- Integrated folder selection into add-account flow and settings account actions.
- Added tests for tree build, exclusion persistence, parent/child propagation, and indeterminate state.

## Sprint B Archive (Phase 1.15 - updates #1-#2, archived 2026-03-10)

### Sprint B Update #1 - IPC Identity Boundary + Sync Trigger Debounce

**Date:** 2026-03-10  
**Owner:** Server (`Windows workspace`)  
**Status at time of update:** in-progress ☐

**Archived implementation summary:**

- Added transport-level caller identity model (`IpcCallerIdentity`) at IPC boundary.
- Enforced context ownership and caller-filtered `list-contexts`/push events.
- Added deterministic identity-denial semantics (`Caller identity unavailable.`, `Context not found or inaccessible.`).
- Added `sync-now` cooldown no-op response semantics (`started=false`, `reason="rate-limited"`).
- SyncService tests: 27/27 passed.

### Sprint B Update #2 - Disk-Full Detection + SyncError Surfacing

**Date:** 2026-03-10  
**Owner:** Server (`Linux workspace`)  
**Status at time of update:** in-progress ☐

**Archived implementation summary:**

- Added explicit disk-full detection in `SyncEngine` (Win32 disk-full HRESULT and ENOSPC-style Linux/macOS message patterns).
- On disk-full, sync transitions to `SyncState.Error`, pauses additional sync attempts, and surfaces deterministic user-facing `LastError`.
- Added regression coverage in `SyncEngineTests` for disk-full pause behavior.
- Targeted test execution: 1/1 passed.

## Handoff Compaction Backfill (2026-03-11)

Source snapshot: `docs/development/CLIENT_SERVER_MEDIATION_HANDOFF.md` from commit `e105454` (pre-compaction).

Reason: restore completed historical handoff blocks that were removed during active-file compaction.

# Client/Server Mediation Handoff

Last updated: 2026-03-10 (Phase 2.9 plan pivot: Windows toast + quick reply prioritized)

Purpose: Shared handoff between client-side and server-side agents, mediated by user.

> Archived context (45 resolved issues — initial sync milestone through Batch 4.5) moved to
> [CLIENT_SERVER_MEDIATION_ARCHIVE.md](CLIENT_SERVER_MEDIATION_ARCHIVE.md).
> Full git history in commits up to `1cd594a`.

## Process Rules

- All technical findings and debugging conclusions go in this document, pushed to `main`.
- Mediator role is relay-only — commit notifications and cross-agent request forwarding.
- Keep this handoff lean: when resolved/completed history causes the file to grow beyond active use,
  move completed blocks to `CLIENT_SERVER_MEDIATION_ARCHIVE.md` and leave a short reference pointer.
- Archive cadence for Sprint work: keep only current sprint kickoff + latest 1-2 update entries in this file;
  move older completed updates to archive.
- Start-of-handoff archive check (automatic): at the beginning of every new handoff/update cycle, verify this file only contains active sprint kickoff + latest 1-2 updates; immediately move older completed blocks to `CLIENT_SERVER_MEDIATION_ARCHIVE.md`.
- Moderator relay standard (default): keep relay prompts to one simple line unless extra detail is explicitly requested.
- Preferred relay text for new work handoff: `New commit on main with handoff updates. Pull and resume from the current checklist.`
- Moderator relay mode: mediator sends only short notifications between machines (example: "new handoff update available; pull and continue").
- Git push responsibility (default): assistant pushes commits to remote; moderator relays notifications.
- All complex instructions, technical details, acceptance criteria, and troubleshooting context MUST be written in this handoff document, not relayed verbally.

## Moderator Short-Ping Templates

- `New handoff update is in docs/development/CLIENT_SERVER_MEDIATION_HANDOFF.md. Pull latest main and continue.`
- `Please read the latest Sprint section in the handoff doc and post results back there.`
- `New commit on main with handoff updates. Pull and resume from the current checklist.`

## Current Status

**Issues #1–#45 fully resolved.** See [CLIENT_SERVER_MEDIATION_ARCHIVE.md](CLIENT_SERVER_MEDIATION_ARCHIVE.md) for details.

**Batch 4 — ALL ISSUES RESOLVED:**

- Issue #43 (Task 4.3): Symbolic link policy — server [OK] `d3a6422`, client [OK] `1cd594a`
- Issue #44 (Task 4.4): inotify/inode health monitoring — server [OK] `d3a6422`, client [OK] `1cd594a`
- Issue #45 (Task 4.5): Path length/filename validation — server [OK] `d3a6422`, client [OK] `1cd594a`

**Batch 5 — ALL ISSUES RESOLVED:**

- Issue #46 (Task 5.1): Bandwidth throttling — client [OK] complete
- Issue #47 (Task 5.2): Selective sync folder browser — client [OK] complete

**All sync improvement batches (1–5) are now complete.** The sync improvement plan is closed.
See [SYNC_IMPROVEMENT_PLAN.md](SYNC_IMPROVEMENT_PLAN.md) for full history.

**Next work (server):** Sprint A/B/C closeout work in this handoff is complete.
Continue from the next prioritized step in `docs/MASTER_PROJECT_PLAN.md`.

**Acceptance update (2026-03-10):** User accepted Sprint A/B/C completion. Temporary execution plan
`docs/development/REMAINING_PHASE0_PHASE1_3SPRINT_PLAN.md` has been removed per closeout note.
Next prioritized implementation target remains `phase-2.3` (Chat Business Logic & Services).

**Phase 2.3 acceptance update (2026-03-10):** User accepted Phase 2.3 completion.
Temporary file `docs/development/PHASE_2_3_EXECUTION_PLAN.md` has been removed per closeout rule.
Next prioritized implementation target is `phase-2.4` (Chat REST API Endpoints).

## Environment

|        | Machine             | Detail                                       |
| ------ | ------------------- | -------------------------------------------- |
| Server | `mint22`            | `https://mint22:15443/`                      |
| Client | `Windows11-TestDNC` | Sync dir: `C:\Users\benk\Documents\synctray` |

## Key Architecture Decisions (Carry Forward)

- **Auth:** OpenIddict bearer on all files/sync endpoints via `FilesControllerBase` `[Authorize]`. Persistent RSA keys in `{DOTNETCLOUD_DATA_DIR}/oidc-keys/`. `DisableAccessTokenEncryption()`.
- **API contract:** All endpoints use `GetAuthenticatedCaller()` (no `userId` query param). All return raw payloads — `ResponseEnvelopeMiddleware` wraps automatically. Client unwraps envelope via `ReadEnvelopeDataAsync<T>()`.
- **Sync flow:** changes → tree → reconcile → chunk manifest → chunk download → file assembly. `since` param converted to UTC kind. Client builds `nodeId→path` map from folder tree.
- **Token handling:** Client uses `DateTimeOffset` for expiry. `RefreshTokenAsync` sends `client_id`. `OAuthConstants.ClientId = "dotnetcloud-desktop"`.

## Relay Template

```markdown
### Send to [Server|Client] Agent

<message text>

### Request Back

- commit hash
- raw endpoint/URL used
- raw error/query params
- raw log lines around the event (with timestamp)
```

## Active Handoff

### Client Handoff — Android Contract Alignment (Phase 2.10)

**Date:** 2026-03-10  
**Owner:** Client (`Windows workspace`)  
**Status:** ready for server follow-up 🔄

**Summary of client-side alignment completed:**

- Android chat REST client updated to `api/v1/chat` routes.
- Request parsing updated for server envelope shapes (`success`, `data`, paged payloads).
- `userId` query now supplied on chat/push endpoints by extracting GUID `sub` from access token.
- Push registration/unregister routes switched to `api/v1/notifications/devices/*` with server DTO field names.
- Android project build verified after patch (`dotnet build ... -f net10.0-android` succeeded).

**Files changed (client):**

- `src/Clients/DotNetCloud.Client.Android/Chat/HttpChatRestClient.cs`
- `src/Clients/DotNetCloud.Client.Android/Services/AccessTokenUserIdExtractor.cs` (new)
- `src/Clients/DotNetCloud.Client.Android/Services/FcmPushService.cs`

**Server-side follow-up needed (blockers for full end-to-end):**

1. **OIDC client registration for mobile:** Android uses `client_id=dotnetcloud-mobile` + redirect `net.dotnetcloud.client://oauth2redirect`; server seeder currently registers only desktop client (`dotnetcloud-desktop` + localhost redirect).
2. **SignalR contract confirmation:** Android currently expects chat-focused hub patterns; server real-time default hub path is `/hubs/core` and event/method naming needs explicit compatibility confirmation for unread/new-message paths.
3. **Caller identity contract decision:** Current chat host requires `userId` query on most endpoints. If server intends bearer-derived caller identity (no query), publish that change before Android auth hardening is finalized.

### Send to Server Agent

New client contract-alignment patch is on `main`. Please pull and continue with server follow-up for mobile OIDC client seeding, SignalR event contract confirmation, and caller identity strategy (query vs bearer-derived).

### Request Back

- commit hash
- confirmed OIDC client IDs + redirect URIs for Android
- confirmed SignalR hub path + event names for unread/new-message
- final caller identity contract for chat REST endpoints (requires `userId` query or not)

### Client Handoff - Phase 2.9/2.10 Closeout (Windows workspace)

**Date:** 2026-03-10  
**Owner:** Client (`Windows workspace`)  
**Status:** completed and pushed [OK]

**Commit hash:** `ed2a000`

**Summary of completed client scope:**

- Step 6 (Phase 2.9): regression checklist pass completed and documented.
- Step 7 (Phase 2.10 in client plan): release hardening pass completed for chat UI surfaces.
- Tracking docs synchronized: `docs/development/PHASE_2_5_2_10_CLIENT_PLAN.md`, `docs/IMPLEMENTATION_CHECKLIST.md`, `docs/MASTER_PROJECT_PLAN.md`.

**Code areas updated (client-side):**

- Chat UI hardening in:
  - `src/Modules/Chat/DotNetCloud.Modules.Chat/UI/ChannelList.razor`
  - `src/Modules/Chat/DotNetCloud.Modules.Chat/UI/ChannelList.razor.cs`
  - `src/Modules/Chat/DotNetCloud.Modules.Chat/UI/ChannelList.razor.css`
  - `src/Modules/Chat/DotNetCloud.Modules.Chat/UI/AnnouncementList.razor`
  - `src/Modules/Chat/DotNetCloud.Modules.Chat/UI/AnnouncementList.razor.cs`
  - `src/Modules/Chat/DotNetCloud.Modules.Chat/UI/AnnouncementList.razor.css` (new)
  - `src/Modules/Chat/DotNetCloud.Modules.Chat/UI/MessageList.razor`
  - `src/Modules/Chat/DotNetCloud.Modules.Chat/UI/MessageList.razor.cs`
  - `src/Modules/Chat/DotNetCloud.Modules.Chat/UI/MessageList.razor.css`
  - `src/Modules/Chat/DotNetCloud.Modules.Chat/UI/DirectMessageView.razor`
  - `src/Modules/Chat/DotNetCloud.Modules.Chat/UI/DirectMessageView.razor.cs`
- SyncTray settings UX polish in:
  - `src/Clients/DotNetCloud.Client.SyncTray/Views/SettingsWindow.axaml`

**Validation evidence:**

- `dotnet test tests/DotNetCloud.Modules.Chat.Tests/DotNetCloud.Modules.Chat.Tests.csproj` -> 252 passed, 0 failed
- `dotnet test tests/DotNetCloud.Client.SyncTray.Tests/DotNetCloud.Client.SyncTray.Tests.csproj` -> 54 passed, 0 failed
- Regression full-suite run (Step 6): `dotnet test` -> 2013 total, 0 failed, 2000 passed, 13 skipped

**Server-facing impact assessment:**

- No API contract-breaking changes introduced in this client update.
- Changes are UI/UX hardening and client behavior only (`IsLoading`/`ErrorMessage` rendering paths, accessibility metadata, empty/error/loading states).
- No immediate server hotfix required from this handoff.

### Send to Server Agent

New commit on main (`ed2a000`) with completed client Phase 2.9 regression pass and Step 7 release hardening. Pull latest main, review handoff section in `docs/development/CLIENT_SERVER_MEDIATION_HANDOFF.md`, then continue from next prioritized server-owned step in `docs/MASTER_PROJECT_PLAN.md`.

### Client Handoff — Phase 2.8 Remaining Items (Windows workspace)

**Date:** 2026-03-10
**Owner:** Client (`Windows workspace`)
**Status:** completed and pushed [OK]

**Baseline commit:** `95a4e2b`

**Scope of work:**

Two checklist items remain open in phase-2.8. Both are UI-side only (Blazor chat module + tests).
Do not modify server projects.

---

#### Item 1 — `ChatNotificationBadge`: distinguish mentions from regular unread (real-time update)

**Current state:**

- `HasMentions` in `ChatNotificationBadge.razor.cs` is `TotalUnread > 0` — it does not separately track mention count.
- `ISignalRChatService.UnreadCountUpdated` has signature `Action<Guid, int>` (channelId, unreadCount only) — no mention count is forwarded to the badge.
- The `.razor` already renders `has-mentions` CSS class based on `HasMentions`, but the class is applied whenever there are any unread messages, not only when there are mentions.

**Required changes:**

1. **`src/Modules/Chat/DotNetCloud.Modules.Chat/Services/SignalRChatService.cs`** —
   Add a second event to `ISignalRChatService`:

   ```csharp
   event Action<Guid, int>? MentionCountUpdated;
   ```

   Follow the same pattern as `UnreadCountUpdated`. Add it to `NullSignalRChatService` with the same `#pragma disable CS0067` stub treatment.

2. **`src/Modules/Chat/DotNetCloud.Modules.Chat/UI/ChatNotificationBadge.razor.cs`** —
   - Add a `_mentionsByChannel` dictionary mirroring `_unreadByChannel`.
   - Add `TotalMentions` computed property (`_mentionsByChannel.Values.Sum()`).
   - Change `HasMentions` to `TotalMentions > 0` (not `TotalUnread > 0`).
   - Subscribe to `SignalR.MentionCountUpdated` in `OnInitialized`.
   - Unsubscribe in `Dispose`.
   - Add `internal void ApplyMentionCountUpdate(Guid channelId, int count)` following the same replace-in-dictionary pattern as `ApplyUnreadCountUpdate`.

3. **`src/Modules/Chat/DotNetCloud.Modules.Chat/UI/ChatNotificationBadge.razor`** — no change required (razor already uses `HasMentions`).

4. **`tests/DotNetCloud.Modules.Chat.Tests/ChatNotificationBadgeTests.cs`** —
   Add tests for the new `MentionCount` tracking path:
   - `WhenMentionCountUpdatedThenHasMentionsIsTrue`
   - `WhenMentionCountResetToZeroThenHasMentionsIsFalse`
   - `WhenOnlyUnreadWithNoMentionsThenHasMentionsIsFalse`
   - `WhenMultipleChannelMentionCountsThenTotalMentionsSumsAll`

**Server API note:** The server's `UnreadCountUpdated` broadcast already carries `mentionCount` in the payload (`ChatRealtimeService` line 126, payload shape: `{ channelId, count }`). When the hub connection concrete implementation fires `MentionCountUpdated`, it should read the `mentionCount` field from the same `UnreadCountUpdated` hub message. The event signature change (`ISignalRChatService`) must remain compatible with the existing server payload — no server changes are needed.

---

#### Item 2 — `AnnouncementEditor`: preview before publishing — add unit test coverage

**Current state:**

- `AnnouncementEditor.razor` already renders a complete Edit/Preview tab pair with a Markdown-rendered preview pane (`TogglePreview`, `IsPreviewMode`, `RenderMarkdown`).
- `AnnouncementEditor.razor.cs` already has `TogglePreview()`, `IsPreviewMode`, `IsSaveDisabled`, `RenderMarkdown()`, and full `OnParametersSet` population.
- **No test file exists** for `AnnouncementEditor`. The checklist item is `☐ Preview before publishing` and is the only open sub-item.

**Required changes:**

1. **Create `tests/DotNetCloud.Modules.Chat.Tests/AnnouncementEditorTests.cs`** —
   Test the preview toggle and Markdown render path using the same `TestableFoo : AnnouncementEditor` subclass pattern as `ChatNotificationBadgeTests`. Expose `TestIsPreviewMode`, `TestIsSaveDisabled`, `TestTitle`, `TestContent`.

   Required tests:
   - `WhenInitializedThenIsPreviewModeIsFalse`
   - `WhenTogglePreviewCalledThenIsPreviewModeIsTrue`
   - `WhenTogglePreviewCalledTwiceThenIsPreviewModeIsFalse`
   - `WhenTitleAndContentEmptyThenIsSaveDisabledIsTrue`
   - `WhenTitleAndContentSetThenIsSaveDisabledIsFalse`
   - `WhenEditingAnnouncementSetThenFieldsArePopulated` (set `EditingAnnouncement` + `IsEditing = true`, call `OnParametersSet`, assert title/content/priority propagate)
   - `WhenNotEditingThenFieldsAreReset` (set `IsEditing = false`, call `OnParametersSet`, assert fields reset to defaults)

---

**Acceptance criteria (both items):**

- `dotnet test tests/DotNetCloud.Modules.Chat.Tests/DotNetCloud.Modules.Chat.Tests.csproj` — all pass, 0 failed.
- `dotnet build` — succeeded.
- `HasMentions` on badge is `false` when there are unread messages but zero mentions.

---

## Archived: Files Module Host OpenIddict Validation Deploy (2026-06-21)

**Target:** cloud.dotnetcloud.net (production)

**Problem:** Desktop sync client (`SyncStreamListener`) sent `Authorization: Bearer <jwt>` to Files module REST APIs, but the Files module host only had `Identity.Application` cookie auth registered.

**Fix on `fix/files-module-bearer-auth` (commits `b45b1691` + `9387eb2d`):**

- Replaced JwtBearer with `OpenIddict.Validation.AspNetCore` (v7.2.0)
- Added `OpenIddict.Validation.SystemNetHttp` package + `.UseSystemNetHttp()` — `SetIssuer()` triggers server discovery, needs HTTP client
- Policy scheme (`DotNetCloud.Module`) routes Bearer → `OpenIddict.Validation.AspNetCore`, cookie → `Identity.Application`
- 13 controllers changed from `[Authorize(AuthenticationSchemes = "Identity.Application")]` → `[Authorize]`
- Added post-publish dependency sync to `deploy.sh`

**Deploy execution (cloud.dotnetcloud.net, 2026-06-21):**

1. [OK] Full `--force` deploy — 14/14 module hosts published
2. [OK] Dependency sync ran — all transitive NuGet assemblies copied
3. [OK] Service restarted, health 200

**Verification:**

- Health: 200 [OK]
- Files module health check: **200** [OK] (was 500)
- Files API (no auth): 401 (expected) [OK]
- SSE with `Bearer test`: **401** [OK] (was 500)

**Key lesson:** Module hosts using `SetIssuer()` with OpenIddict validation must also call `.UseSystemNetHttp()` and reference the `OpenIddict.Validation.SystemNetHttp` package.

- `HasMentions` on badge is `true` only when mention count > 0.

**Request back (strict format):**

```
Phase: 2.8 remaining items
Commit: <hash>
Files:
  - <list of files changed>
Tests added:
  - <test class>.<test name> for each new test
Verification:
  dotnet test ... -> total N, succeeded N, failed 0
  dotnet build -> succeeded
Blockers (if any): <none or description>
```

### Client Result — Phase 2.8 Remaining Items (Windows workspace)

**Date:** 2026-03-10
**Commit:** `0e3bbd8`

```
Phase: 2.8 remaining items
Commit: <see commit hash after push>
Files:
  - src/Modules/Chat/DotNetCloud.Modules.Chat/Services/SignalRChatService.cs
  - src/Modules/Chat/DotNetCloud.Modules.Chat/UI/ChatNotificationBadge.razor.cs
  - tests/DotNetCloud.Modules.Chat.Tests/ChatNotificationBadgeTests.cs
  - tests/DotNetCloud.Modules.Chat.Tests/AnnouncementEditorTests.cs (new)
  - docs/IMPLEMENTATION_CHECKLIST.md
  - docs/MASTER_PROJECT_PLAN.md
  - docs/development/CLIENT_SERVER_MEDIATION_HANDOFF.md
Tests added:
  - ChatNotificationBadgeTests.WhenMentionCountIsNonZeroThenHasMentionsIsTrue
  - ChatNotificationBadgeTests.WhenMentionCountUpdatedThenHasMentionsIsTrue
  - ChatNotificationBadgeTests.WhenMentionCountResetToZeroThenHasMentionsIsFalse
  - ChatNotificationBadgeTests.WhenOnlyUnreadWithNoMentionsThenHasMentionsIsFalse
  - ChatNotificationBadgeTests.WhenMultipleChannelMentionCountsThenTotalMentionsSumsAll
  - AnnouncementEditorTests.WhenInitializedThenIsPreviewModeIsFalse
  - AnnouncementEditorTests.WhenTogglePreviewCalledThenIsPreviewModeIsTrue
  - AnnouncementEditorTests.WhenTogglePreviewCalledTwiceThenIsPreviewModeIsFalse
  - AnnouncementEditorTests.WhenTitleAndContentEmptyThenIsSaveDisabledIsTrue
  - AnnouncementEditorTests.WhenTitleAndContentSetThenIsSaveDisabledIsFalse
  - AnnouncementEditorTests.WhenEditingAnnouncementSetThenFieldsArePopulated
  - AnnouncementEditorTests.WhenNotEditingThenFieldsAreReset
Verification:
  dotnet test tests/DotNetCloud.Modules.Chat.Tests/DotNetCloud.Modules.Chat.Tests.csproj -> total 263, succeeded 263, failed 0
  dotnet build -> succeeded (0 errors)
Blockers (if any): none
```

### Request Back

- commit hash
- step/phase resumed from `docs/MASTER_PROJECT_PLAN.md`
- tests executed (commands + pass/fail counts)
- any API/contract mismatch discovered against updated client UI flows

### Client Handoff — Phase 2.9 Remaining Work (Windows workspace)

**Date:** 2026-03-10
**Owner:** Client (`Windows workspace`)
**Status:** ready for handoff [OK]

**Baseline commit:** `67d4559`

**Planning decision:**

- Do not treat Windows notification grouping as a balloon-tip approximation task.
- The user wants the desktop chat path to support **quick reply**, so the remaining Phase 2.9 work should use a real Windows toast-notification foundation rather than extending `Shell_NotifyIcon` balloon tips further.

**Current Windows limitation to replace:**

- `src/Clients/DotNetCloud.Client.SyncTray/Notifications/WindowsNotificationService.cs` currently uses `Shell_NotifyIcon` balloon notifications via a hidden message-only window.
- That path is sufficient for basic popup + click-to-open, but it is the wrong primitive for real grouping and future quick reply.

---

#### Required implementation order

1. **Windows toast-notification migration**
   - Replace or supersede `WindowsNotificationService` with a toast-based implementation.
   - Add the Windows registration/bootstrap pieces required for desktop toast delivery and activation.
   - Preserve current click-to-open chat activation behavior.

2. **Notification grouping semantics**
   - Extend `INotificationService` to carry grouping metadata (channel/conversation key, replacement/group identifier as needed).
   - Implement per-channel grouping/replacement on Windows using toast metadata.
   - Keep Linux grouping/replacement aligned where possible using `notify-send` replacement/group behavior.

3. **Quick reply foundation**
   - Add a desktop chat send path suitable for SyncTray (prefer a reusable client-core abstraction, not Android-only reuse from `src/UI/DotNetCloud.UI.Android/Services/ChatApiClient.cs`).
   - Wire notification activation or action flow to open a quick-reply experience for a specific channel/conversation.
   - Support send-message execution through REST/API client plumbing.

4. **Typing indicator while composing**
   - While the quick-reply UI is open, emit typing updates if practical through the available chat transport.
   - If typing cannot be emitted from the notification surface directly, document the precise blocker and fallback design.

5. **Tray mention-vs-message visual badge state**
   - `TrayViewModel` already computes `ChatUnreadCount` and `ChatHasMentions`.
   - Update `TrayIconManager` icon rendering so mentions are visually distinct from generic unread messages.

---

#### Expected file targets

- `src/Clients/DotNetCloud.Client.SyncTray/Notifications/INotificationService.cs`
- `src/Clients/DotNetCloud.Client.SyncTray/Notifications/WindowsNotificationService.cs`
- `src/Clients/DotNetCloud.Client.SyncTray/Notifications/LinuxNotificationService.cs`
- `src/Clients/DotNetCloud.Client.SyncTray/Notifications/NotificationServiceFactory.cs`
- `src/Clients/DotNetCloud.Client.SyncTray/ViewModels/TrayViewModel.cs`
- `src/Clients/DotNetCloud.Client.SyncTray/TrayIconManager.cs`
- `src/Clients/DotNetCloud.Client.SyncTray/App.axaml.cs`
- `src/Clients/DotNetCloud.Client.Core/` (new shared desktop chat send abstraction if needed)
- `tests/DotNetCloud.Client.SyncTray.Tests/`

#### Constraints

- Do not modify server projects unless a concrete client blocker is proven.
- If a new Windows package or activation model is needed for toasts, keep the change scoped to SyncTray and document packaging/runtime prerequisites.
- Prefer a reusable client-core send abstraction for quick reply rather than adding a one-off SyncTray-only HTTP path unless that is clearly lower risk.

#### Technical Design Plan (finish this design before broad implementation)

**Recommended architecture decision:**

- Keep Linux notification delivery on the current `notify-send` path and extend it only for grouping/replacement metadata.
- Replace the Windows-only `Shell_NotifyIcon` balloon path with a **toast-backed Windows notification service**.
- Keep all toast-specific code isolated behind `INotificationService` so SyncTray view-models remain platform-agnostic.
- Do **not** build quick reply on top of the Android-specific chat client; promote a reusable chat send abstraction into `DotNetCloud.Client.Core`.

**Recommended Windows toast approach:**

- Use a toolkit-backed desktop toast implementation for unpackaged Win32/.NET desktop apps, wrapped entirely inside `WindowsNotificationService`.
- The package choice should support:
  - building toast content with text + actions + optional text input,
  - toast activation callback handling for unpackaged desktop apps,
  - tag/group metadata for per-channel grouping/replacement,
  - Action Center persistence semantics.
- Keep the exact package/version decision in the client return under `Design decisions:` because package naming may vary by current NuGet availability; do not spread toast library types across the broader app.

**Notification abstraction redesign:**

- Replace the current `ShowNotification(title, body, type, actionUrl)`-only shape with a request object, for example:
  - `Title`
  - `Body`
  - `NotificationType`
  - `ActionUrl`
  - `ConversationKey` / `ChannelId`
  - `GroupKey`
  - `ReplaceKey` / `Tag`
  - `SupportsQuickReply`
  - `QuickReplyPlaceholder`
- Add a notification activation callback object/event rather than only `Action<string>` so activation can distinguish:
  - open-chat
  - quick-reply-submit
  - dismiss / default activation
- Preserve compatibility for existing call sites by updating `TrayViewModel` only once the new request model exists.

**Client-core chat send foundation:**

- Preferred path: add a reusable `IChatApiClient` (or similarly named interface) under `src/Clients/DotNetCloud.Client.Core/`.
- Minimum methods needed for quick reply:
  - `SendMessageAsync(Guid channelId, SendMessageDto dto, ...)`
  - `MarkAsReadAsync(Guid channelId, Guid messageId, ...)`
  - `NotifyTypingAsync(Guid channelId, ...)` if typing will be emitted from quick reply
- Reuse existing client-core primitives instead of inventing a second auth stack:
  - `IDotNetCloudApiClient`
  - `ITokenStore`
  - existing OAuth/token storage from `ClientCoreServiceExtensions`
- If extending `IDotNetCloudApiClient` for chat would make that interface too broad, create a dedicated chat API client in Client.Core that reuses the same `HttpClient` + token-loading pattern.

**Quick reply UX plan:**

- Target Windows first because that is where toast reply is the priority.
- Preferred UX order:
  1. Toast notification contains a reply affordance tied to the channel/conversation.
  2. If inline text input submission is reliable in the chosen toast activation model, use it.
  3. If inline input is not reliable in the current unpackaged Avalonia deployment, fallback within Phase 2.9 to opening a minimal `QuickReplyWindow` pre-addressed to the channel from the toast action.
- The fallback is acceptable only if the blocker is clearly documented with package/runtime evidence; do not silently downgrade to a plain open-chat action.

**Typing-indicator design:**

- Emit typing only when the reply UI remains open long enough to justify it.
- If inline toast reply does not provide a practical typing cadence, emit typing only from the fallback `QuickReplyWindow`.
- Keep typing best-effort; send-message reliability is the higher priority acceptance criterion.

**Tray icon badge design:**

- Do not entangle tray icon rendering with notification service implementation details.
- Add a pure mapping layer or helper in SyncTray that derives visual badge state from:
  - `OverallState`
  - `ChatUnreadCount`
  - `ChatHasMentions`
- Suggested visual policy:
  - base icon color continues to reflect sync state,
  - unread adds a subtle chat indicator,
  - mentions add a stronger/high-priority indicator distinct from normal unread.
- Unit-test the mapping logic without requiring Avalonia tray integration.

**Implementation order (recommended sequence):**

1. Redesign `INotificationService` to use a notification request/activation model.
2. Implement Windows toast service behind that abstraction, preserving click-to-open behavior first.
3. Add grouping/tag semantics and verify same-channel replacement/grouping behavior.
4. Add Client.Core chat send abstraction + token wiring for SyncTray.
5. Implement quick reply end-to-end (toast action -> send path -> success/failure handling).
6. Add typing support if the chosen quick-reply UX supports it cleanly.
7. Finish tray mention-vs-message visual badge state.
8. Update tests and docs/checklists/plan items together.

**Minimum acceptance criteria for phase closeout:**

- Windows notifications are toast-based, not balloon-tip based.
- Repeated notifications from the same channel are grouped or replaced deterministically.
- Quick reply can send a message to the targeted channel without opening the full browser chat UI.
- Quick reply failure surfaces a user-visible error and does not silently drop the message.
- Tray icon visually distinguishes mentions from generic unread messages.
- `dotnet test tests/DotNetCloud.Client.SyncTray.Tests/DotNetCloud.Client.SyncTray.Tests.csproj` passes.
- `dotnet build` passes.

**Risk notes to document during implementation:**

- Exact Windows toast activation/package prerequisites for unpackaged Avalonia desktop deployment.
- Whether inline reply input is reliable enough to keep, or whether the fallback `QuickReplyWindow` is required.
- Any Linux grouping limitations versus the Windows implementation.

#### Request back (strict format)

```
Phase: 2.9
Commit: <hash>
Files:
    - <list of files changed>
Design decisions:
    - <toast library / activation / grouping approach>
Implemented items:
    - <completed 2.9 tasks>
Verification:
    dotnet test tests/DotNetCloud.Client.SyncTray.Tests/DotNetCloud.Client.SyncTray.Tests.csproj -> total N, succeeded N, failed 0
    dotnet build -> succeeded
Blockers (if any):
    - <exact blocker, package/runtime issue, or API gap>
```

### Sprint Track (Phase 2.3 Closeout)

Reference tracker: Phase 2.3 accepted and closed out; continue from `docs/MASTER_PROJECT_PLAN.md` (`phase-2.4`).

- [x] Sprint A kickoff sent
- [x] Sprint A complete (`phase-1.19.2`)
- [x] Sprint B kickoff sent (`phase-1.15` deferred hardening)
- [x] Sprint B complete (`phase-1.15` deferred hardening)
- [x] Sprint C complete (`phase-1.12` deferred UX/media)

### Phase 2.3 Update #1 - Service Hardening + Verification (Server, Linux workspace)

**Date:** 2026-03-10  
**Owner:** Server (`Linux workspace`)  
**Status:** completed [OK]

**Commit hash:** `260199c`

**Files added/updated:**

- `src/Modules/Chat/DotNetCloud.Modules.Chat.Data/Services/ChannelMemberService.cs`
- `src/Modules/Chat/DotNetCloud.Modules.Chat.Data/Services/ReactionService.cs`
- `src/Modules/Chat/DotNetCloud.Modules.Chat.Data/Services/PinService.cs`
- `src/Modules/Chat/DotNetCloud.Modules.Chat.Data/Services/TypingIndicatorService.cs`
- `tests/DotNetCloud.Modules.Chat.Tests/ChannelMemberServiceTests.cs` (new)
- `tests/DotNetCloud.Modules.Chat.Tests/ReactionServiceTests.cs`
- `tests/DotNetCloud.Modules.Chat.Tests/PinServiceTests.cs`
- `tests/DotNetCloud.Modules.Chat.Tests/TypingIndicatorServiceTests.cs`
- `docs/development/PHASE_2_3_EXECUTION_PLAN.md` (temporary tracker, removed after acceptance)
- `docs/IMPLEMENTATION_CHECKLIST.md`
- `docs/MASTER_PROJECT_PLAN.md`

**Tests added/updated:**

- `tests/DotNetCloud.Modules.Chat.Tests/ChannelMemberServiceTests.cs`
  - `WhenOwnerAddsMemberThenMembershipIsCreated`
  - `WhenNonAdminAddsMemberThenUnauthorizedAccessExceptionIsThrown`
  - `WhenOutsiderListsMembersThenUnauthorizedAccessExceptionIsThrown`
  - `WhenOwnerDemotesLastOwnerThenInvalidOperationExceptionIsThrown`
  - `WhenCallerMarksReadWithInvalidMessageThenInvalidOperationExceptionIsThrown`
  - `WhenGetUnreadCountsThenMentionsIncludeAllAndChannelTypes`
  - `WhenRemovingLastOwnerThenInvalidOperationExceptionIsThrown`
- `tests/DotNetCloud.Modules.Chat.Tests/ReactionServiceTests.cs`
  - `WhenAddReactionWithWhitespaceEmojiThenEmojiIsTrimmed`
  - `WhenAddReactionAsNonMemberThenThrowsUnauthorizedAccessException`
  - `WhenRemoveReactionAsNonMemberThenThrowsUnauthorizedAccessException`
  - `WhenAddReactionThenReactionAddedEventContainsExpectedPayload`
  - `WhenRemoveReactionThenReactionRemovedEventContainsExpectedPayload`
- `tests/DotNetCloud.Modules.Chat.Tests/PinServiceTests.cs`
  - `WhenPinMessageAsNonMemberThenThrowsUnauthorizedAccessException`
  - `WhenPinMessageFromDifferentChannelThenThrowsInvalidOperationException`
  - `WhenGetPinnedMessagesThenLatestPinIsReturnedFirst`
- `tests/DotNetCloud.Modules.Chat.Tests/TypingIndicatorServiceTests.cs`
  - `WhenNotifyTypingWithEmptyChannelThenThrowsArgumentException`
  - `WhenTypingEntryExpiresThenUserIsRemoved`

**Verification commands and results:**

- `dotnet test tests/DotNetCloud.Modules.Chat.Tests/DotNetCloud.Modules.Chat.Tests.csproj`
  - Final result: total 197, succeeded 197, failed 0, skipped 0
- `dotnet build`
  - Final result: succeeded (full solution)

**Raw failing assertion/error text seen during iteration (fixed):**

- `WhenMultipleUsersReactThenCountIsCorrect`: `System.UnauthorizedAccessException: User <guid> is not a member of channel <guid>.`
  - Fix applied: test now adds the second caller as a channel member before reacting.

**Raw log snippets around authorization/event issues:**

- No runtime log-line capture in test harness (services are constructed with `NullLogger<T>` in unit tests).
- Added server-side warning/info logging statements in services for denied reaction/pin/member-management actions and reaction add/remove events.

**Intentionally deferred items:**

- Client-side compatibility validation pass (DTO/view-model/API-consumer assumptions) is deferred to the client workspace handoff.
- No Phase 2.4/2.5 work started in this update.

### Phase 2.3 Update #2 - Client Validation Block (Windows workspace)

**Date:** 2026-03-10  
**Owner:** Client (`Windows workspace`)  
**Status:** completed [OK]

**Commit hash:** `9bcbcbf`

**Client paths reviewed:**

- `src/Modules/Chat/DotNetCloud.Modules.Chat/DTOs/ChatDtos.cs`
- `src/Modules/Chat/DotNetCloud.Modules.Chat/Services/ChatApiClient.cs`
- `src/Modules/Chat/DotNetCloud.Modules.Chat/UI/ViewModels.cs`
- `src/Modules/Chat/DotNetCloud.Modules.Chat/UI/ChannelList.razor.cs`
- `src/Modules/Chat/DotNetCloud.Modules.Chat/UI/MessageList.razor.cs`
- `src/UI/DotNetCloud.UI.Android/Services/ChatApiClient.cs`
- `src/UI/DotNetCloud.UI.Android/Services/SignalRChatService.cs`

**Server paths validated against client assumptions:**

- `src/Modules/Chat/DotNetCloud.Modules.Chat.Data/Services/ChannelMemberService.cs`
- `src/Modules/Chat/DotNetCloud.Modules.Chat.Data/Services/ReactionService.cs`
- `src/Modules/Chat/DotNetCloud.Modules.Chat.Data/Services/PinService.cs`
- `src/Modules/Chat/DotNetCloud.Modules.Chat.Data/Services/TypingIndicatorService.cs`
- `src/Modules/Chat/DotNetCloud.Modules.Chat.Host/Controllers/ChatController.cs`

**Payload shape examples checked:**

- `GET api/v1/chat/unread?userId=<guid>` -> `success: true`, `data: UnreadCountDto[]` with `channelId`, `unreadCount`, `mentionCount`
- `GET api/v1/chat/channels/<channelId>/pins?userId=<guid>` -> `success: true`, `data: MessageDto[]` (ordered by latest pin first)
- `GET api/v1/chat/channels/<channelId>/typing` -> `success: true`, `data: TypingIndicatorDto[]` (5-second in-memory expiry)
- `POST api/v1/chat/messages/<messageId>/reactions?userId=<guid>` -> `success: true`, `data.added: true` on success

**Validation result (client contract):**

- DTO shape/nullability for `UnreadCountDto`, `MessageDto`, `MessageReactionDto`, and `TypingIndicatorDto` remains compatible with current client/UI consumers.
- Behavior assumptions validated:
  - Unread and mention counts include `@all` and `@channel` mentions after last-read boundary.
  - Pinned message retrieval preserves latest-pin-first ordering.
  - Typing indicators expire after 5 seconds and are channel-isolated.
- No mandatory client code changes required for Phase 2.3 acceptance.

**Mismatches found / follow-up actions:**

- Follow-up (server): align Chat REST controller exception mapping for hardened authorization paths (`reactions`, `pins`, `typing`) to deterministic API responses instead of unhandled 500s when service-level `UnauthorizedAccessException` / `InvalidOperationException` bubbles.
- Follow-up (client, non-blocking): once Phase 2.4 endpoints are finalized, add client integration tests for unread/pin/typing endpoint envelopes and denial-path handling.

**Intentionally deferred items:**

- No client runtime implementation changes in this update (validation-only pass).
- No Phase 2.4/2.5 implementation work started.

### Phase 2.4 Update #1 - REST Exception Mapping Hardening (Server, Linux workspace)

**Date:** 2026-03-10  
**Owner:** Server (`Linux workspace`)  
**Status:** completed [OK] (incremental phase-2.4 scope)

**Commit hash:** `7ccc3d1`

**Files added/updated:**

- `src/Modules/Chat/DotNetCloud.Modules.Chat.Host/Controllers/ChatController.cs`
- `tests/DotNetCloud.Modules.Chat.Tests/DotNetCloud.Modules.Chat.Tests.csproj`
- `tests/DotNetCloud.Modules.Chat.Tests/ChatControllerTests.cs` (new)
- `docs/IMPLEMENTATION_CHECKLIST.md`
- `docs/MASTER_PROJECT_PLAN.md`
- `docs/development/CLIENT_SERVER_MEDIATION_HANDOFF.md`

**Implemented in this update:**

1. Added deterministic REST exception mapping for member endpoints (`AddMember`, `RemoveMember`, `GetMembers`, `UpdateMemberRole`, `UpdateNotificationPreference`, `MarkAsRead`) to return expected 403/404 instead of unhandled 500 paths.
2. Added deterministic mapping for reaction endpoints (`AddReaction`, `RemoveReaction`) including 400 for validation (`ArgumentException`) and 403/404 for auth/not-found conditions.
3. Added deterministic mapping for pin endpoints (`PinMessage`, `UnpinMessage`, `GetPinnedMessages`) to return 403/404 on service denials/not-found.
4. Added deterministic mapping for typing endpoints (`NotifyTyping`, `GetTypingUsers`) to return 400 on validation failures.
5. Added controller-level unit tests to validate status-code mapping behavior with mocked services.

**Tests added/updated:**

- `tests/DotNetCloud.Modules.Chat.Tests/ChatControllerTests.cs`
  - `AddReactionAsync_WhenUnauthorized_ThenReturnsForbidResult`
  - `PinMessageAsync_WhenUnauthorized_ThenReturnsForbidResult`
  - `RemoveMemberAsync_WhenUnauthorized_ThenReturnsForbidResult`
  - `NotifyTypingAsync_WhenInvalidArgument_ThenReturnsBadRequest`
  - `GetPinnedMessagesAsync_WhenInvalidOperation_ThenReturnsNotFound`

**Verification commands and results:**

- `dotnet test tests/DotNetCloud.Modules.Chat.Tests/DotNetCloud.Modules.Chat.Tests.csproj`
  - Result: total 202, succeeded 202, failed 0, skipped 0
- `dotnet build`
  - Result: succeeded (full solution)

**Raw failing assertion/error text:**

- None in this update.

**Raw log snippets around authorization/event issues:**

- No runtime log-line capture in controller unit tests (mocked services + status code assertions).

**Intentionally deferred items:**

- Full phase-2.4 completion criteria (controller decomposition decision and endpoint-level integration/API verification) remain open.
- No phase-2.5 implementation started in this update.

### Phase 2.4 Update #2 - Endpoint Completion + API Verification (Server, Linux workspace)

**Date:** 2026-03-10  
**Owner:** Server (`Linux workspace`)  
**Status:** completed [OK]

**Commit hash:** `5a6563c`

**Files added/updated:**

- `tests/DotNetCloud.Modules.Chat.Tests/ChatControllerTests.cs`
- `docs/IMPLEMENTATION_CHECKLIST.md`
- `docs/MASTER_PROJECT_PLAN.md`
- `docs/development/CLIENT_SERVER_MEDIATION_HANDOFF.md`

**Implemented in this update:**

1. Added API verification coverage for success-envelope and denial-path status behavior in `ChatControllerTests`.
2. Verified endpoint completion criteria for phase-2.4 using consolidated `ChatController` scope (functional equivalent to split-controller task list).
3. Updated phase tracking artifacts to mark phase-2.4 completed and set next target to phase-2.5.

**Tests added/updated:**

- `tests/DotNetCloud.Modules.Chat.Tests/ChatControllerTests.cs`
  - `AddReactionAsync_WhenSuccessful_ThenReturnsEnvelopeWithAddedFlag`
  - `RemoveReactionAsync_WhenMessageMissing_ThenReturnsNotFound`
  - `MarkAsReadAsync_WhenUnauthorized_ThenReturnsForbidResult`
  - `GetUnreadCountsAsync_WhenSuccessful_ThenReturnsEnvelope`

**Verification commands and results:**

- `dotnet test tests/DotNetCloud.Modules.Chat.Tests/DotNetCloud.Modules.Chat.Tests.csproj`
  - Result: total 206, succeeded 206, failed 0, skipped 0
- `dotnet build`
  - Result: succeeded (full solution)

**Raw failing assertion/error text:**

- None in this update.

**Raw log snippets around authorization/event issues:**

- No runtime log-line capture in controller unit tests (mocked services + status code and envelope assertions).

**Intentionally deferred items:**

- No phase-2.5 implementation started in this update.

### Phase 2.5 Update #1 - SignalR Group Lifecycle + Reconnect Hardening (Server, mint22)

**Date:** 2026-03-10  
**Owner:** Server (`mint22`)  
**Status:** completed [OK] (incremental phase-2.5 scope)

**Commit hash:** `f9e5453`

**Files added/updated:**

- `src/Core/DotNetCloud.Core.Server/RealTime/UserConnectionTracker.cs`
- `src/Core/DotNetCloud.Core.Server/RealTime/RealtimeBroadcasterService.cs`
- `src/Core/DotNetCloud.Core.Server/RealTime/CoreHub.cs`
- `src/Modules/Chat/DotNetCloud.Modules.Chat.Data/Services/ChannelService.cs`
- `src/Modules/Chat/DotNetCloud.Modules.Chat.Data/Services/ChannelMemberService.cs`
- `tests/DotNetCloud.Core.Server.Tests/RealTime/CoreHubTests.cs` (new)
- `tests/DotNetCloud.Core.Server.Tests/RealTime/UserConnectionTrackerTests.cs`
- `tests/DotNetCloud.Core.Server.Tests/RealTime/RealtimeBroadcasterServiceTests.cs`
- `tests/DotNetCloud.Modules.Chat.Tests/ChannelServiceTests.cs`
- `tests/DotNetCloud.Modules.Chat.Tests/ChannelMemberServiceTests.cs`
- `docs/IMPLEMENTATION_CHECKLIST.md`
- `docs/MASTER_PROJECT_PLAN.md`
- `docs/development/CLIENT_SERVER_MEDIATION_HANDOFF.md`

**Implemented in this update:**

1. Added persistent per-user SignalR group membership tracking to `UserConnectionTracker` (`AddGroupMembership`, `RemoveGroupMembership`, `GetGroups`) so channel group intent survives disconnects.
2. Updated `RealtimeBroadcasterService` to persist/clear tracked memberships on `AddToGroupAsync` and `RemoveFromGroupAsync`.
3. Updated `CoreHub.OnConnectedAsync` to re-join all tracked groups for the connecting user/connection.
4. Wired chat data-layer lifecycle to realtime groups:
   - `ChannelService`: add all initial members to channel group on create/DM create; remove all members from group on delete.
   - `ChannelMemberService`: add/remove member group membership on join/leave.
5. Added focused coverage across core realtime + chat service tests.

**Tests added/updated:**

- `tests/DotNetCloud.Core.Server.Tests/RealTime/CoreHubTests.cs`
  - `WhenUserHasTrackedGroupsThenOnConnectedAddsConnectionToEachGroup`
- `tests/DotNetCloud.Core.Server.Tests/RealTime/UserConnectionTrackerTests.cs`
  - `WhenGroupMembershipAddedThenGetGroupsReturnsGroup`
  - `WhenGroupMembershipRemovedThenGetGroupsReturnsEmpty`
  - `WhenUserGoesOfflineThenGroupMembershipIsRetained`
  - `WhenGroupNameIsNullThenAddGroupMembershipThrows`
  - `WhenGroupNameIsNullThenRemoveGroupMembershipThrows`
- `tests/DotNetCloud.Core.Server.Tests/RealTime/RealtimeBroadcasterServiceTests.cs`
  - `WhenAddToGroupWithNoConnectionsThenDoesNothing` (extended to assert membership tracking)
  - `WhenRemoveFromGroupThenTrackedMembershipIsRemoved`
- `tests/DotNetCloud.Modules.Chat.Tests/ChannelServiceTests.cs`
  - `WhenDeleteChannelThenRealtimeGroupMembershipIsRemovedForAllMembers`
  - `WhenCreateChannelWithMembersThenMembersAreAdded` (extended to assert realtime group add calls)
- `tests/DotNetCloud.Modules.Chat.Tests/ChannelMemberServiceTests.cs`
  - `WhenAdminRemovesMemberThenRealtimeGroupMembershipIsRemoved`
  - `WhenOwnerAddsMemberThenMembershipIsCreated` (extended to assert realtime group add call)

**Verification commands and results:**

- `dotnet test tests/DotNetCloud.Core.Server.Tests/DotNetCloud.Core.Server.Tests.csproj`
  - Result: total 322, succeeded 320, failed 0, skipped 2
- `dotnet test tests/DotNetCloud.Modules.Chat.Tests/DotNetCloud.Modules.Chat.Tests.csproj`
  - Result: total 208, succeeded 208, failed 0, skipped 0
- `dotnet build`
  - Result: succeeded (full solution)

**Raw failing assertion/error text seen during iteration (fixed):**

- `CoreHubTests.cs`: `error CS0546: 'TestHubCallerContext.Items.set': cannot override because 'HubCallerContext.Items' does not have an overridable set accessor`
- `CoreHubTests.cs`: `error CS0534: 'TestHubCallerContext' does not implement inherited abstract member 'HubCallerContext.Features.get'`
  - Fix applied: test stub now exposes read-only `Items` backing store and implements `Features` with `FeatureCollection`.

**Raw log snippets around authorization/event issues:**

- No runtime service logs captured in unit tests (tests use `NullLogger<T>` or mocks); verification performed via behavior assertions.

**Intentionally deferred items:**

- Chat-specific client-to-server hub methods (`SendMessage`, `EditMessage`, `DeleteMessage`, `StartTyping`, `StopTyping`, `MarkRead`, `AddReaction`, `RemoveReaction`) remain pending.
- Presence custom status message and `PresenceChangedEvent` cross-module event integration remain pending.

### Phase 2.5 Update #2 - CoreHub Chat Method Registration (Server, mint22)

**Date:** 2026-03-10  
**Owner:** Server (`mint22`)  
**Status:** completed [OK] (incremental phase-2.5 scope)

**Commit hash:** `a10f382`

**Files added/updated:**

- `src/Core/DotNetCloud.Core.Server/RealTime/CoreHub.cs`
- `tests/DotNetCloud.Core.Server.Tests/RealTime/CoreHubTests.cs`
- `docs/IMPLEMENTATION_CHECKLIST.md`
- `docs/MASTER_PROJECT_PLAN.md`
- `docs/development/CLIENT_SERVER_MEDIATION_HANDOFF.md`

**Implemented in this update:**

1. Registered chat hub methods in `CoreHub`: `SendMessageAsync`, `EditMessageAsync`, `DeleteMessageAsync`, `StartTypingAsync`, `StopTypingAsync`, `MarkReadAsync`, `AddReactionAsync`, and `RemoveReactionAsync`.
2. Wired hub methods to existing chat services (`IMessageService`, `IChannelMemberService`, `IReactionService`, `ITypingIndicatorService`) using authenticated `CallerContext` from SignalR connection identity.
3. Wired server-to-client realtime broadcasts through `IChatRealtimeService` for new/edited/deleted messages, typing indicators, unread count updates, and reaction updates.
4. Added deterministic SignalR error translation for expected service exceptions (`ArgumentException`, `InvalidOperationException`, `UnauthorizedAccessException`) to `HubException` messages.

**Tests added/updated:**

- `tests/DotNetCloud.Core.Server.Tests/RealTime/CoreHubTests.cs`
  - `WhenSendMessageCalledThenBroadcastsNewMessage`
  - `WhenMarkReadCalledThenBroadcastsUnreadCountForCaller`
  - `WhenAddReactionCalledThenBroadcastsUpdatedReactions`
  - `WhenStartTypingCalledThenPublishesTypingAndBroadcasts`
  - `WhenUserHasTrackedGroupsThenOnConnectedAddsConnectionToEachGroup`

**Verification commands and results:**

- `dotnet test tests/DotNetCloud.Core.Server.Tests/DotNetCloud.Core.Server.Tests.csproj`
  - Result: total 326, succeeded 324, failed 0, skipped 2
- `dotnet build`
  - Result: succeeded (full solution)

**Raw failing assertion/error text seen during iteration (fixed):**

- None in this update.

**Raw log snippets around authorization/event issues:**

- No runtime service logs captured in hub unit tests (mocked collaborators + behavior assertions).

**Intentionally deferred items:**

- Presence custom status message and `PresenceChangedEvent` cross-module event integration remain pending.

### Phase 2.5 Update #3 - Presence Extension + PresenceChangedEvent (Server, mint22)

**Date:** 2026-03-10  
**Owner:** Server (`mint22`)  
**Status:** completed [OK] (finishes remaining phase-2.5 scope)

**Commit hash:** `56fbe8c`

**Files added/updated:**

- `src/Core/DotNetCloud.Core.Server/RealTime/PresenceService.cs`
- `src/Core/DotNetCloud.Core.Server/RealTime/CoreHub.cs`
- `src/Modules/Chat/DotNetCloud.Modules.Chat/Events/PresenceChangedEvent.cs` (new)
- `src/Modules/Chat/DotNetCloud.Modules.Chat/ChatModuleManifest.cs`
- `tests/DotNetCloud.Core.Server.Tests/RealTime/CoreHubTests.cs`
- `tests/DotNetCloud.Core.Server.Tests/RealTime/PresenceServiceTests.cs`
- `docs/IMPLEMENTATION_CHECKLIST.md`
- `docs/MASTER_PROJECT_PLAN.md`
- `docs/development/CLIENT_SERVER_MEDIATION_HANDOFF.md`

**Implemented in this update:**

1. Added custom presence status-message support in `PresenceService` with tracked presence state and validated status transitions (`Online`, `Away`, `DoNotDisturb`, `Offline`).
2. Added `CoreHub.SetPresenceAsync(status, statusMessage)` to update caller presence, broadcast `PresenceChanged` via `IChatRealtimeService`, and publish `PresenceChangedEvent` through `IEventBus` for cross-module awareness.
3. Added new chat-domain event `PresenceChangedEvent` and declared it in `ChatModuleManifest.PublishedEvents`.
4. Completed remaining Phase 2.5 checklist/plan presence deliverables and advanced phase status to completed.

**Tests added/updated:**

- `tests/DotNetCloud.Core.Server.Tests/RealTime/CoreHubTests.cs`
  - `WhenSetPresenceCalledThenBroadcastsPresenceAndPublishesEvent`
- `tests/DotNetCloud.Core.Server.Tests/RealTime/PresenceServiceTests.cs`
  - `WhenSetPresenceThenCustomStatusMessageIsPersisted`
  - `WhenSetPresenceWithInvalidStatusThenThrows`

**Verification commands and results:**

- `dotnet test tests/DotNetCloud.Core.Server.Tests/DotNetCloud.Core.Server.Tests.csproj`
  - Result: total 329, succeeded 327, failed 0, skipped 2
- `dotnet build`
  - Result: succeeded (full solution)

**Raw failing assertion/error text seen during iteration (fixed):**

- None in this update.

**Raw log snippets around authorization/event issues:**

- No runtime service logs captured in unit tests (mocked collaborators + behavior assertions).

**Intentionally deferred items:**

- None for phase-2.5. Next target is phase-2.6.

### Phase 2.6 Update #1 - Announcements Endpoints + Realtime Broadcasts (Server, mint22)

**Date:** 2026-03-10  
**Owner:** Server (`mint22`)  
**Status:** completed [OK]

**Commit hash:** `b987643`

**Files added/updated:**

- `src/Modules/Chat/DotNetCloud.Modules.Chat.Host/Controllers/ChatController.cs`
- `tests/DotNetCloud.Modules.Chat.Tests/ChatControllerTests.cs`
- `tests/DotNetCloud.Modules.Chat.Tests/ChatModuleManifestTests.cs`
- `docs/IMPLEMENTATION_CHECKLIST.md`
- `docs/MASTER_PROJECT_PLAN.md`
- `docs/development/CLIENT_SERVER_MEDIATION_HANDOFF.md`

**Implemented in this update:**

1. Added missing announcement REST API surface in `ChatController` under `/api/v1/announcements`:
   - `POST /api/v1/announcements`
   - `GET /api/v1/announcements`
   - `GET /api/v1/announcements/{id}`
   - `PUT /api/v1/announcements/{id}`
   - `DELETE /api/v1/announcements/{id}`
   - `POST /api/v1/announcements/{id}/acknowledge`
   - `GET /api/v1/announcements/{id}/acknowledgements`
2. Added realtime broadcast behavior for announcements using `IRealtimeBroadcaster`:
   - `AnnouncementCreated` for all new announcements
   - `UrgentAnnouncement` for urgent-priority announcements
   - `AnnouncementBadgeUpdated` for live announcement-count badge updates
3. Updated tests for announcement controller behavior and broadcast assertions; updated manifest test expectations after added published events.
4. Updated phase tracking to mark phase-2.6 completed and set next target to phase-2.7.

**Tests added/updated:**

- `tests/DotNetCloud.Modules.Chat.Tests/ChatControllerTests.cs`
  - `CreateAnnouncementAsync_WhenSuccessful_ThenBroadcastsAndReturnsCreated`
  - `CreateAnnouncementAsync_WhenUrgent_ThenBroadcastsUrgentAnnouncement`
  - `GetAnnouncementAsync_WhenMissing_ThenReturnsNotFound`
  - `AcknowledgeAnnouncementAsync_WhenCalled_ThenReturnsSuccessEnvelope`
- `tests/DotNetCloud.Modules.Chat.Tests/ChatModuleManifestTests.cs`
  - `WhenCreatedThenPublishedEventsContainsExpectedEvents` (updated expected count and list)

**Verification commands and results:**

- `dotnet test tests/DotNetCloud.Modules.Chat.Tests/DotNetCloud.Modules.Chat.Tests.csproj`
  - Result: total 212, succeeded 212, failed 0, skipped 0
- `dotnet build`
  - Result: succeeded (full solution)

**Raw failing assertion/error text seen during iteration (fixed):**

- `ChatModuleManifestTests.WhenCreatedThenPublishedEventsContainsExpectedEvents`: `Assert.AreEqual failed. Expected:<5>. Actual:<6>.`
  - Fix applied: include `PresenceChangedEvent` and update expected count.

**Raw log snippets around authorization/event issues:**

- No runtime log-line capture in controller unit tests (mocked collaborators + result/broadcast assertions).

**Intentionally deferred items:**

- None for phase-2.6. Next target is phase-2.7.

### Phase 2.7 Update #1 - Push Endpoint Wiring (Server, mint22)

**Date:** 2026-03-10  
**Owner:** Server (`mint22`)  
**Status:** completed [OK] (incremental phase-2.7 scope)

**Commit hash:** `092dfd9`

**Files added/updated:**

- `src/Modules/Chat/DotNetCloud.Modules.Chat.Host/Controllers/ChatController.cs`
- `tests/DotNetCloud.Modules.Chat.Tests/ChatControllerTests.cs`
- `docs/IMPLEMENTATION_CHECKLIST.md`
- `docs/MASTER_PROJECT_PLAN.md`
- `docs/development/CLIENT_SERVER_MEDIATION_HANDOFF.md`

**Implemented in this update:**

1. Added push registration endpoints in host API:
   - `POST /api/v1/notifications/devices/register`
   - `DELETE /api/v1/notifications/devices/{deviceToken}`
2. Added caller preferences endpoints:
   - `GET /api/v1/notifications/preferences`
   - `PUT /api/v1/notifications/preferences`
3. Wired device registration/unregistration to `IPushNotificationService` with provider validation.
4. Added controller tests for push endpoint behavior and error-path validation.

**Tests added/updated:**

- `tests/DotNetCloud.Modules.Chat.Tests/ChatControllerTests.cs`
  - `RegisterPushDeviceAsync_WhenValid_ThenRegistersDevice`
  - `RegisterPushDeviceAsync_WhenProviderInvalid_ThenReturnsBadRequest`
  - `UnregisterPushDeviceAsync_WhenCalled_ThenUnregistersDevice`
  - `UpdateNotificationPreferencesAsync_WhenCalled_ThenReturnsOk`

**Verification commands and results:**

- `dotnet test tests/DotNetCloud.Modules.Chat.Tests/DotNetCloud.Modules.Chat.Tests.csproj`
  - Result: total 216, succeeded 216, failed 0, skipped 0

**Raw failing assertion/error text seen during iteration (fixed):**

- None in this update.

**Raw log snippets around authorization/event issues:**

- No runtime log capture for controller unit tests (mocked services + response assertions).

**Intentionally deferred items:**

- FCM credential/config hardening and invalid-token cleanup.
- Push transport retry/error handling.
- NotificationRouter dedup/preference enforcement and queueing.

### Phase 2.7 Update #2 - Router Preference + Online Dedup (Server, mint22)

**Date:** 2026-03-10  
**Owner:** Server (`mint22`)  
**Status:** completed [OK] (incremental phase-2.7 scope)

**Commit hash:** `042a12b`

**Files added/updated:**

- `src/Modules/Chat/DotNetCloud.Modules.Chat/Services/INotificationPreferenceStore.cs` (new)
- `src/Modules/Chat/DotNetCloud.Modules.Chat/Services/InMemoryNotificationPreferenceStore.cs` (new)
- `src/Modules/Chat/DotNetCloud.Modules.Chat/Services/IPushProviderEndpoint.cs` (new)
- `src/Modules/Chat/DotNetCloud.Modules.Chat/Services/NotificationRouter.cs`
- `src/Modules/Chat/DotNetCloud.Modules.Chat/Services/FcmPushProvider.cs`
- `src/Modules/Chat/DotNetCloud.Modules.Chat.Data/ChatServiceRegistration.cs`
- `src/Modules/Chat/DotNetCloud.Modules.Chat.Host/Controllers/ChatController.cs`
- `tests/DotNetCloud.Modules.Chat.Tests/ChatControllerTests.cs`
- `tests/DotNetCloud.Modules.Chat.Tests/NotificationRouterTests.cs` (new)
- `docs/IMPLEMENTATION_CHECKLIST.md`
- `docs/MASTER_PROJECT_PLAN.md`
- `docs/development/CLIENT_SERVER_MEDIATION_HANDOFF.md`

**Implemented in this update:**

1. Added shared notification preference storage abstraction (`INotificationPreferenceStore`) with in-memory implementation for server-side routing and API consistency.
2. Wired `ChatController` notification preference GET/PUT endpoints to the shared store (removed per-controller static preference map).
3. Hardened `NotificationRouter` to enforce caller preferences before delivery:
   - suppress when push is globally disabled,
   - suppress when DND is enabled,
   - suppress chat-message/chat-mention notifications for muted channels.
4. Implemented online dedup in `NotificationRouter` using `IPresenceTracker` (skip push when user is currently online).
5. Added provider abstraction (`IPushProviderEndpoint`) for deterministic provider selection and improved router testability.
6. Added focused unit coverage for routing policy behavior and preference endpoint storage flow.

**Tests added/updated:**

- `tests/DotNetCloud.Modules.Chat.Tests/NotificationRouterTests.cs`
  - `SendAsync_WhenPushDisabled_ThenNotificationIsSuppressed`
  - `SendAsync_WhenUserIsOnline_ThenNotificationIsSuppressed`
  - `SendAsync_WhenChannelMuted_ThenNotificationIsSuppressed`
  - `SendAsync_WhenEligible_ThenRoutesToRegisteredProviders`
- `tests/DotNetCloud.Modules.Chat.Tests/ChatControllerTests.cs`
  - `UpdateNotificationPreferencesAsync_WhenCalled_ThenReturnsOkAndStoresPreferences`
  - `GetNotificationPreferencesAsync_WhenCalled_ThenReturnsStoreValues`

**Verification commands and results:**

- `dotnet test tests/DotNetCloud.Modules.Chat.Tests/DotNetCloud.Modules.Chat.Tests.csproj`
  - Result: total 221, succeeded 221, failed 0, skipped 0
- `dotnet build`
  - Result: succeeded (full solution)

**Raw failing assertion/error text seen during iteration (fixed):**

- `GetNotificationPreferencesAsync_WhenCalled_ThenReturnsStoreValues`: `System.Collections.Generic.KeyNotFoundException: The given key was not present in the dictionary.`
  - Fix: aligned assertions with serialized property casing.
- `NotificationRouterTests` (all four tests): `Cannot set up IPushProviderEndpoint.get_Provider because it is not accessible to the proxy generator used by Moq`.
  - Fix: replaced Moq provider proxies with concrete internal test-double provider implementation.

**Raw log snippets around authorization/event issues:**

- No runtime log capture for these unit tests (mocked collaborators + behavior assertions).

**Intentionally deferred items:**

- FCM credentials/config model and invalid-token cleanup.
- Push transport retry/error handling.
- Notification queue/reliability background processing.

### Phase 2.7 Update #3 - Provider Hardening (Server, mint22)

**Date:** 2026-03-10  
**Owner:** Server (`mint22`)  
**Status:** completed [OK] (incremental phase-2.7 scope)

**Commit hash:** `0703bf4`

**Files added/updated:**

- `src/Modules/Chat/DotNetCloud.Modules.Chat/Services/IFcmTransport.cs` (new)
- `src/Modules/Chat/DotNetCloud.Modules.Chat/Services/FcmLoggingTransport.cs` (new)
- `src/Modules/Chat/DotNetCloud.Modules.Chat/Services/FcmPushProvider.cs`
- `src/Modules/Chat/DotNetCloud.Modules.Chat.Data/ChatServiceRegistration.cs`
- `tests/DotNetCloud.Modules.Chat.Tests/FcmPushProviderTests.cs` (new)
- `docs/IMPLEMENTATION_CHECKLIST.md`
- `docs/MASTER_PROJECT_PLAN.md`
- `docs/development/CLIENT_SERVER_MEDIATION_HANDOFF.md`

**Implemented in this update:**

1. Added FCM transport abstraction (`IFcmTransport`) and default logging transport (`FcmLoggingTransport`).
2. Added the non-FCM push transport abstraction and its default logging transport.
3. Hardened `FcmPushProvider` with invalid-token cleanup: invalid tokens are removed from in-memory registrations after failed send results marked as invalid.
4. Hardened the non-FCM push provider with bounded retry handling for transient failures (max 3 attempts) and immediate stop for non-transient failures.
5. Wired new transports in `ChatServiceRegistration` so providers remain DI-constructed and testable.

**Tests added/updated:**

- `tests/DotNetCloud.Modules.Chat.Tests/FcmPushProviderTests.cs`
  - `SendAsync_WhenTransportMarksInvalidToken_ThenTokenIsCleanedUp`

**Verification commands and results:**

- `dotnet test tests/DotNetCloud.Modules.Chat.Tests/DotNetCloud.Modules.Chat.Tests.csproj`
  - Result: total 224, succeeded 224, failed 0, skipped 0
- `dotnet build`
  - Result: succeeded (full solution)

**Raw failing assertion/error text seen during iteration (fixed):**

- None in this update.

**Raw log snippets around authorization/event issues:**

- No runtime log capture for these unit tests (test doubles + behavior assertions).

**Intentionally deferred items:**

- FCM configuration model / credential management UI.
- Non-FCM push provider configuration model.
- Notification queue/reliability background processing.

### Phase 2.7 Update #4 - Queue/Reliability Background Processing (Server, mint22)

**Date:** 2026-03-10  
**Owner:** Server (`mint22`)  
**Status:** completed [OK] (final phase-2.7 scope)

**Commit hash:** `42aa009`

**Files added/updated:**

- `src/Modules/Chat/DotNetCloud.Modules.Chat/Services/INotificationDeliveryQueue.cs` (new)
- `src/Modules/Chat/DotNetCloud.Modules.Chat/Services/IQueuedNotificationDispatcher.cs` (new)
- `src/Modules/Chat/DotNetCloud.Modules.Chat/Services/NotificationDeliveryBackgroundService.cs` (new)
- `src/Modules/Chat/DotNetCloud.Modules.Chat/Services/NotificationRouter.cs`
- `src/Modules/Chat/DotNetCloud.Modules.Chat.Data/ChatServiceRegistration.cs`
- `tests/DotNetCloud.Modules.Chat.Tests/NotificationRouterTests.cs`
- `docs/IMPLEMENTATION_CHECKLIST.md`
- `docs/MASTER_PROJECT_PLAN.md`
- `docs/development/CLIENT_SERVER_MEDIATION_HANDOFF.md`

**Implemented in this update:**

1. Added a queue abstraction for deferred retries (`INotificationDeliveryQueue`) with in-memory channel-backed implementation.
2. Added queued-dispatch abstraction (`IQueuedNotificationDispatcher`) to separate direct sends from background retries.
3. Added `NotificationDeliveryBackgroundService` to process queued notifications with bounded retry/backoff behavior.
4. Updated `NotificationRouter` to enqueue failed delivery attempts and support queue-driven retry dispatch.
5. Wired queue + dispatcher + background worker in DI (`ChatServiceRegistration`).

**Tests added/updated:**

- `tests/DotNetCloud.Modules.Chat.Tests/NotificationRouterTests.cs`
  - `SendAsync_WhenAllProvidersFail_ThenNotificationIsQueued`
  - `DispatchQueuedAsync_WhenProviderRecovers_ThenReturnsTrue`
  - Existing tests updated for queue dependency and suppression expectations.

**Verification commands and results:**

- `dotnet test tests/DotNetCloud.Modules.Chat.Tests/DotNetCloud.Modules.Chat.Tests.csproj`
  - Result: total 226, succeeded 226, failed 0, skipped 0
- `dotnet build`
  - Result: succeeded (full solution)

**Raw failing assertion/error text seen during iteration (fixed):**

- None.

**Raw log snippets around authorization/event issues:**

- No runtime log capture for unit tests (test doubles + behavior assertions).

**Intentionally deferred items:**

- FCM configuration model / credential management UI.
- Non-FCM push provider configuration model.

### Phase 2.8 Update #1 - Channel List Presence Indicators (Server, mint22)

**Date:** 2026-03-10  
**Owner:** Server (`mint22`)  
**Status:** completed [OK] (incremental phase-2.8 scope)

**Commit hash:** `0f7ca2b`

**Files added/updated:**

- `src/Modules/Chat/DotNetCloud.Modules.Chat/UI/ViewModels.cs`
- `src/Modules/Chat/DotNetCloud.Modules.Chat/UI/ChannelList.razor`
- `src/Modules/Chat/DotNetCloud.Modules.Chat/UI/ChannelList.razor.cs`
- `src/Modules/Chat/DotNetCloud.Modules.Chat/UI/ChannelList.razor.css` (new)
- `docs/IMPLEMENTATION_CHECKLIST.md`
- `docs/MASTER_PROJECT_PLAN.md`
- `docs/development/CLIENT_SERVER_MEDIATION_HANDOFF.md`

**Implemented in this update:**

1. Added `PresenceStatus` support to `ChannelViewModel` for DM/group presence rendering.
2. Updated `ChannelList.razor` to render presence dots for direct/group channels.
3. Added presence-class mapping in `ChannelList.razor.cs` with `Online`/`Away`/`Offline` UI states.
4. Added scoped styling in `ChannelList.razor.css` for presence indicator appearance.

**Tests added/updated:**

- No new unit tests (UI-only markup/styling enhancement).

**Verification commands and results:**

- `dotnet test tests/DotNetCloud.Modules.Chat.Tests/DotNetCloud.Modules.Chat.Tests.csproj`
  - Result: total 226, succeeded 226, failed 0, skipped 0
- `dotnet build`
  - Result: succeeded (full solution)

**Raw failing assertion/error text seen during iteration (fixed):**

- None.

**Raw log snippets around authorization/event issues:**

- N/A (UI-only change).

**Intentionally deferred items:**

- Channel drag-to-reorder.
- Additional phase-2.8 chat UI components and behaviors pending in checklist.

### Phase 2.8 Update #2 - Channel Header Action Controls (Server, mint22)

**Date:** 2026-03-10  
**Owner:** Server (`mint22`)  
**Status:** completed [OK] (incremental phase-2.8 scope)

**Commit hash:** `1ce0326`

**Files added/updated:**

- `src/Modules/Chat/DotNetCloud.Modules.Chat/UI/ViewModels.cs`
- `src/Modules/Chat/DotNetCloud.Modules.Chat/UI/ChannelHeader.razor`
- `src/Modules/Chat/DotNetCloud.Modules.Chat/UI/ChannelHeader.razor.cs`
- `src/Modules/Chat/DotNetCloud.Modules.Chat/UI/ChannelHeader.razor.css` (new)
- `docs/IMPLEMENTATION_CHECKLIST.md`
- `docs/MASTER_PROJECT_PLAN.md`
- `docs/development/CLIENT_SERVER_MEDIATION_HANDOFF.md`

**Implemented in this update:**

1. Added channel action controls in `ChannelHeader.razor`: edit, archive, leave, and pin/unpin.
2. Added callback surface in `ChannelHeader.razor.cs` for action events (`OnEditChannel`, `OnArchiveChannel`, `OnLeaveChannel`, `OnPinChanged`).
3. Added `IsPinned` state to `ChannelViewModel` for UI-level pin toggling.
4. Added scoped styling in `ChannelHeader.razor.css` for action button layout.

**Tests added/updated:**

- No new unit tests (UI-only action-surface enhancement).

**Verification commands and results:**

- `dotnet test tests/DotNetCloud.Modules.Chat.Tests/DotNetCloud.Modules.Chat.Tests.csproj`
  - Result: total 226, succeeded 226, failed 0, skipped 0
- `dotnet build`
  - Result: succeeded (full solution)

**Raw failing assertion/error text seen during iteration (fixed):**

- None.

**Raw log snippets around authorization/event issues:**

- N/A (UI-only change).

**Intentionally deferred items:**

- Channel drag-to-reorder.
- Remaining phase-2.8 UI behavior and component items in checklist.

### Phase 2.8 Update #3 - MessageList Rendering Enhancements (Server, mint22)

**Date:** 2026-03-10  
**Owner:** Server (`mint22`)  
**Status:** completed [OK] (incremental phase-2.8 scope)

**Commit hash:** `e0dc999`

**Files added/updated:**

- `src/Modules/Chat/DotNetCloud.Modules.Chat/UI/MessageList.razor`
- `src/Modules/Chat/DotNetCloud.Modules.Chat/UI/MessageList.razor.cs`
- `src/Modules/Chat/DotNetCloud.Modules.Chat/UI/MessageList.razor.css` (new)
- `docs/IMPLEMENTATION_CHECKLIST.md`
- `docs/MASTER_PROJECT_PLAN.md`
- `docs/development/CLIENT_SERVER_MEDIATION_HANDOFF.md`

**Implemented in this update:**

1. Added basic markdown rendering support for message content (safe encoding + links/bold/italic/inline code).
2. Added inline preview handling for attachments (image previews + document preview placeholders).
3. Added a "new messages" divider line using `NewMessagesStartMessageId`.
4. Added scoped MessageList styles for divider and inline preview presentation.

**Tests added/updated:**

- No new unit tests (UI-only rendering enhancement).

**Verification commands and results:**

- `dotnet test tests/DotNetCloud.Modules.Chat.Tests/DotNetCloud.Modules.Chat.Tests.csproj`
  - Result: total 226, succeeded 226, failed 0, skipped 0
- `dotnet build`
  - Result: succeeded (full solution)

**Raw failing assertion/error text seen during iteration (fixed):**

- None.

**Raw log snippets around authorization/event issues:**

- N/A (UI-only change).

**Intentionally deferred items:**

- Advanced markdown features (tables/code blocks) and full rich-text composer UX.
- Remaining phase-2.8 UI items from checklist.

### Phase 2.8 Update #4 - Member Actions + Channel Settings Management (Server, mint22)

**Date:** 2026-03-10  
**Owner:** Server (`mint22`)  
**Status:** completed [OK] (incremental phase-2.8 scope)

**Commit hash:** `2c86a4a`

**Files added/updated:**

- `src/Modules/Chat/DotNetCloud.Modules.Chat/UI/ViewModels.cs`
- `src/Modules/Chat/DotNetCloud.Modules.Chat/UI/MemberListPanel.razor`
- `src/Modules/Chat/DotNetCloud.Modules.Chat/UI/MemberListPanel.razor.cs`
- `src/Modules/Chat/DotNetCloud.Modules.Chat/UI/MemberListPanel.razor.css` (new)
- `src/Modules/Chat/DotNetCloud.Modules.Chat/UI/ChannelSettingsDialog.razor`
- `src/Modules/Chat/DotNetCloud.Modules.Chat/UI/ChannelSettingsDialog.razor.cs`
- `docs/IMPLEMENTATION_CHECKLIST.md`
- `docs/MASTER_PROJECT_PLAN.md`
- `docs/development/CLIENT_SERVER_MEDIATION_HANDOFF.md`

**Implemented in this update:**

1. Added member action controls in `MemberListPanel` for promote/demote/remove (callback-driven).
2. Added profile popup in `MemberListPanel` for click-to-view member details.
3. Expanded `ChannelSettingsDialog` with member management controls (add/remove/change role callbacks).
4. Added channel metadata section in settings dialog (created date + creator display).
5. Added supporting member metadata fields (`Username`, `Bio`) and scoped styles for member panel UI.

**Tests added/updated:**

- No new unit tests (UI-only enhancement and callback surface expansion).

**Verification commands and results:**

- `dotnet test tests/DotNetCloud.Modules.Chat.Tests/DotNetCloud.Modules.Chat.Tests.csproj`
  - Result: total 226, succeeded 226, failed 0, skipped 0
- `dotnet build`
  - Result: succeeded (full solution)

**Raw failing assertion/error text seen during iteration (fixed):**

- None.

**Raw log snippets around authorization/event issues:**

- N/A (UI-only change).

**Intentionally deferred items:**

- Remaining phase-2.8 items (DM user search/group DM, badge realtime update, announcement filter/preview, drag reorder, rich mention/paste image).

### Phase 2.7 Update #5 - Push Configuration Models (Server, mint22)

**Date:** 2026-03-10  
**Owner:** Server (`mint22`)  
**Status:** completed [OK] (server-only hardening scope)

**Commit hash:** `1d5730b`

**Files added/updated:**

- `src/Modules/Chat/DotNetCloud.Modules.Chat/Services/PushProviderOptions.cs` (new)
- `src/Modules/Chat/DotNetCloud.Modules.Chat/Services/FcmPushProvider.cs`
- `src/Modules/Chat/DotNetCloud.Modules.Chat.Data/ChatServiceRegistration.cs`
- `src/Modules/Chat/DotNetCloud.Modules.Chat.Host/Program.cs`
- `src/Core/DotNetCloud.Core.Server/Program.cs`
- `tests/DotNetCloud.Modules.Chat.Tests/FcmPushProviderTests.cs`
- `docs/IMPLEMENTATION_CHECKLIST.md`
- `docs/MASTER_PROJECT_PLAN.md`
- `docs/development/CLIENT_SERVER_MEDIATION_HANDOFF.md`

**Implemented in this update:**

1. Added provider configuration models for both push providers.
2. Bound provider options from configuration in chat service registration.
3. Updated server bootstrap call sites to pass configuration into `AddChatServices(builder.Configuration)`.
4. Updated `FcmPushProvider` to respect provider enable/disable option state.
5. Updated the non-FCM push provider to use configurable enable state, max attempts, and retry delay.

**Tests added/updated:**

- `tests/DotNetCloud.Modules.Chat.Tests/FcmPushProviderTests.cs`
  - `SendAsync_WhenProviderDisabled_ThenTransportIsNotCalled`
  - Existing tests updated for options injection.

**Verification commands and results:**

- `dotnet test tests/DotNetCloud.Modules.Chat.Tests/DotNetCloud.Modules.Chat.Tests.csproj`
  - Result: total 228, succeeded 228, failed 0, skipped 0
- `dotnet build`
  - Result: succeeded (full solution)

**Raw failing assertion/error text seen during iteration (fixed):**

- None.

**Raw log snippets around authorization/event issues:**

- N/A (provider options + behavior update).

**Intentionally deferred items:**

- FCM admin credential management UI.
- Non-FCM push provider admin configuration UI.

### Client Machine Handoff - Phase 2.8 UI Continuation

**Target machine:** `Windows11-TestDNC` (client workspace)  
**Owner:** Client agent  
**Status:** ready for handoff [OK]

**Objective:** bring client/UI implementation to parity with completed server phases without modifying server contracts.

**Server-complete to client-required alignment matrix:**

| Phase | Server Capability Complete                                                                               | Client/UI Work Required                                                                                                                                       | Acceptance Check                                                                                            | Primary File Targets                                                                           |
| ----- | -------------------------------------------------------------------------------------------------------- | ------------------------------------------------------------------------------------------------------------------------------------------------------------- | ----------------------------------------------------------------------------------------------------------- | ---------------------------------------------------------------------------------------------- |
| 2.5   | SignalR realtime hubs, message/read/presence transport paths active                                      | Ensure realtime events are reflected in channel list, unread badges, read-state markers, and presence indicators consistently across navigation and reconnect | Send message/read/presence update and verify visible UI changes in under 1s after reconnect and normal flow | `src/UI/*Chat*`, `src/Clients/*Chat*`, view models/store wiring files                          |
| 2.6   | Announcement API and server behavior stable                                                              | Finalize announcement UX: list filters, preview rendering, create/edit validation messages, and error states                                                  | Create/edit/filter/preview flows complete with correct empty/loading/error states                           | announcement components/pages and related view models                                          |
| 2.7   | Push routing + preference enforcement + online dedup + provider hardening + queue/retry + options models | Implement client push registration/settings UX and align notification preference UI with server-backed behavior; no provider contract edits                   | Update preference, trigger message while online/offline, verify dedup and expected notification behavior    | chat settings/preferences UI, push registration client service, notification state/view models |
| 2.8   | Core server support for chat/presence/actions already in place for current UI scope                      | Complete remaining UI polish: channel reorder, composer rich input, mention autocomplete, paste-image upload, header action consistency                       | Execute manual scenario checklist for each feature and verify no regressions in existing chat flows         | channel list/header/composer/message list components and tests                                 |
| 2.9   | Server-side prerequisites available to begin end-user validation                                         | Add/finish client test and validation pass for end-user scenarios; capture blockers with reproducible steps                                                   | Regression checklist pass recorded with evidence and no unresolved P0/P1 UI blockers                        | client test projects and UI interaction test files                                             |
| 2.10  | Server baseline stable for release hardening                                                             | Final client UX hardening pass, accessibility/empty-state cleanup, release readiness notes                                                                    | Final parity checklist complete and documented for mediator relay                                           | final UI polish files and release notes docs                                                   |

**Execution order on client machine:**

1. Phase 2.5 realtime UX verification and fixes.
2. Phase 2.6 announcement UX refinements.
3. Phase 2.7 push registration/preferences UX alignment.
4. Phase 2.8 remaining chat UI polish.
5. Phase 2.9 regression pass and evidence capture.
6. Phase 2.10 release hardening checklist.

**Server constraints for client implementation:**

- Server push infrastructure phase is complete (Phase 2.7, including queue/retry/options models).
- Do not change server push provider contracts unless a client blocker is confirmed.

---

## Migration Fix + Integration Test Fixes Archive (2026-03-12)

**Server agent (mint22), commit `3a2c0ac`:**

1. Applied `20260309093919_AddSymlinkSupport` migration — added `LinkTarget` column to `FileNodes` on mint22 PostgreSQL.
2. Rebuilt and redeployed server (Release publish → `dotnetcloud.service` restart).
3. Verified Files UI at `https://mint22:15443/apps/files` loads without `42703` errors.
4. Fixed 11 integration test failures from commit `49bdaa6`:
   - SignalR auth: added `TestAuthHandler` with `ForwardDefaultSelector` for scheme-specific `[Authorize]`.
   - SignalR method signatures: corrected arg count and enum casing.
   - File sync routes: fixed paths and removed stale `?userId=` params.
   - EF dual-provider conflict: changed `AddDbContext` to singleton options registration.
5. Test suite: 2,106 passed / 0 failed / 2 skipped (env-gated).

---

## Phase 2.10 Final Items Archive (2026-03-12)

**Client agent (Windows11-TestDNC):**

1. Notification badges on app icon: Created `AppBadgeManager` static utility with `WithBadgeCount()` extension method. Wired into both `FcmMessagingService.ShowChatNotification()` (Google Play) and the F-Droid build's background notification receiver. Uses `SetNumber()` on `Notification.Builder` for launcher numeric badge support.
2. Direct APK download option: Expanded `docs/clients/android/DISTRIBUTION.md` with GitHub Releases download section, sideloading instructions, checksum verification, and enterprise MDM distribution guidance.
3. App store listing description: Added full Google Play listing (title, short description, full description with feature bullets) and F-Droid metadata reference to DISTRIBUTION.md.
4. All Phase 2.10 items now complete (8/8). Phase 2 fully closed.
5. Test suite: 2,095 passed / 0 failed / 13 skipped (env-gated).

- Treat server APIs as stable for this sprint; any suspected server gap must include endpoint, payload, and raw error evidence before requesting server changes.

## Archived: Server-Side Real-Time Chat Broadcast + Android Files 500 Fix (2026-03-18)

**Context:** Server agent on `mint22` completed REST endpoint SignalR broadcast and Blazor in-process real-time chat. Client agent on `monolith` discovered Android "My Files" tab returning HTTP 500 (Internal Server Error) when opening file browser.

**Root cause found on monolith:** Duplicate controller classes at identical routes in `Core.Server` and `Files.Host` assemblies:

- `FilesController` at `[Route("api/v1/files")]`
- `SyncController` at `[Route("api/v1/files/sync")]`
- `WopiController` at `[Route("api/v1/wopi")]`

ASP.NET Core's `ApplicationPartManager` auto-discovers controllers from referenced assemblies that depend on MVC packages. Since `Core.Server.csproj` references `Files.Host` (ProjectReference), and `Files.Host` references MVC, all Files.Host controllers were auto-discovered — creating duplicates with the Core.Server copies at the same routes → `AmbiguousMatchException` → HTTP 500.

**Fix applied:**

1. Removed 4 duplicate files from Core.Server: `FilesController.cs`, `SyncController.cs`, `WopiController.cs`, `FilesControllerBase.cs`.
2. Updated Files.Host `FilesControllerBase` to use explicit OpenIddict auth scheme: `[Authorize(AuthenticationSchemes = OpenIddictValidationAspNetCoreDefaults.AuthenticationScheme)]`.
3. Added `OpenIddict.Validation.AspNetCore` v7.2.0 package to `Files.Host.csproj`.
4. Fixed MIME type fallback in Files.Host `DownloadAsync` — changed `??` to `string.IsNullOrWhiteSpace()` for empty/whitespace MIME types.
5. Updated `FilesControllerTests` to reference Files.Host controller, added `IThumbnailService` and `ILogger` mocks, added `ServiceProvider` with logging.
6. Updated `FilesHostWebApplicationFactory` with `TestAuthHandler` for the OpenIddict validation scheme.
7. Updated `DotNetCloudWebApplicationFactory` with OpenIddict scheme for Core.Server-based integration tests.

**Test results:** All 332 Core.Server tests pass, all 638 Files module tests pass, all 31 FilesControllerTests pass, all 16 FilesRestIsolationIntegrationTests pass. 20 pre-existing integration failures (ModuleUiRegistrationHostedService crash) and 2 pre-existing SyncTray failures (Linux-specific on Windows) are unrelated.

**Server action required:** `mint22` must redeploy with the updated binaries to resolve the 500 error on Files/Sync/WOPI endpoints for all clients.

**Send to client agent (copy/paste block):**
Continue client-only implementation to align with completed server phases (2.5-2.10) using the alignment matrix above.

Rules:

1. Do not modify server projects on this machine.
2. Complete work in execution order unless blocked.
3. For any blocker, provide exact endpoint, request payload, response/error, and timestamped log lines.

Required evidence in return:

1. Commit hash(es).
2. Exact client/UI file paths changed.
3. Completed checklist items mapped to phase number.
4. Short behavior verification notes per item (or screenshots if available).
5. Any server/API blockers with raw reproduction details.

**Request back from client machine (strict format):**

- `Phase:`
- `Commit:`

---

### PosixMode Migration Blocker FIXED — Server Ready for Client Testing (Archived 2026-03-12)

**Date:** 2026-03-12
**Owner:** Server agent (`mint22`)
**Status:** COMPLETE [OK]

**What was completed:**

1. Discovered all 6 Files module migrations were pending against the production `dotnetcloud` database.
2. Recorded `InitialFilesSchema` as applied (tables already existed from prior manual creation).
3. Applied 4 pending migrations using `--connection` override.
4. Rebuilt, republished, and restarted `dotnetcloud.service`.

**Verification:** All 7 migrations recorded, health endpoint 200, Files API returns 401 (auth required, no column errors), test suite 2,106 passed / 0 failed / 2 skipped.

- `Files:`
- `Completed items:`
- `Verification notes:`
- `Blockers (if any):`

### Sprint A Kickoff - Phase 1.19.2 (Files API Integration Depth)

**Sprint goal:** Complete `phase-1.19.2` by expanding Files API integration tests beyond isolation paths.

**Owner split:**

- Server: primary implementation and test expansion in `tests/DotNetCloud.Integration.Tests/`
- Client: contract compatibility validation against response envelope/auth expectations

**Kickoff checklist:**

- [x] Scope confirmed: CRUD/tree/search/favorites, chunked upload E2E, version/share/trash flows, WOPI+sync smoke
- [x] Mediator workflow confirmed: relay via this handoff doc
- [x] Server kickoff message sent
- [x] Client validation message sent

### Send to Server Agent

Execute Sprint A for `phase-1.19.2` in `tests/DotNetCloud.Integration.Tests/`.

Required coverage:

1. REST CRUD/tree/search/favorites end-to-end tests.
2. Chunked upload E2E tests (initiate, upload, complete, dedup behavior, quota rejection path).
3. Version/share/trash end-to-end tests.

---

## Archived: Chat UI Blazor Binding Fix — COMPLETED (2026-03-12)

**Date:** 2026-03-12
**Owner:** Server agent (`mint22`)

**Actions taken:**

1. `git pull` — pulled commit `6f1cf55` with Blazor `@`-prefix fixes.
2. Published: `dotnet publish src/Core/DotNetCloud.Core.Server -c Release -o artifacts/publish/server-baremetal` — build succeeded (59s).
3. Restarted: `systemctl restart dotnetcloud.service` — active (running), PID 114823.
4. Health: `curl -sk https://mint22:15443/health` → **Healthy**.
5. Chat page: `https://mint22:15443/apps/chat` returns 302 (auth redirect, expected). No raw variable names in response body.

---

## Archived: Chat DbContext Concurrency Bug — FIXED (2026-03-12)

**Date:** 2026-03-12
**Owner:** Server agent (`mint22`)

**Root cause:** Two concurrent `ListChannelsAsync()` calls on the same scoped `ChatDbContext` — `ChatPageLayout.OnInitializedAsync()` and `ChannelList.OnInitializedAsync()` both fired channel loading independently.

**Fix:** Removed duplicate channel loading from `ChannelList` (parent `ChatPageLayout` is sole owner of channel state). Also optimized `ChannelService.ListChannelsAsync()` to use grouped query instead of N+1.

**Verified by client testing:** Channels load without error after service restart (`833f153`). 4. WOPI and sync endpoint smoke tests (auth enforcement + payload shape). 5. Document provider matrix execution: PostgreSQL required; SQL Server if environment is available.

Update this handoff doc with test inventory, remaining gaps, and completion status.

### Request Back

- commit hash
- exact tests added/updated (file paths + test names)
- raw endpoint/URL used for any failing test
- raw error/query params
- raw log lines around failures (timestamped)
- list of any intentionally deferred coverage

### Send to Client Agent

Validate Sprint A output for client compatibility risk.

Checks required:

1. No response-envelope contract regressions for `DotNetCloudApiClient` paths.
2. No auth-flow regressions for Files/sync/WOPI endpoint consumption assumptions.
3. Note any required client-side follow-up tests or fixes.

### Request Back

- commit hash (if any client-side changes)
- affected client paths reviewed
- raw endpoint/URL + payload shape examples checked
- any mismatch found between integration behavior and client assumptions

### Sprint A Historical Updates (Archived)

Completed Sprint A updates `#1` through `#9` are archived in
`docs/development/CLIENT_SERVER_MEDIATION_ARCHIVE.md` under
`Sprint A Archive (Phase 1.19.2)` and
`Sprint A Archive Continuation (Phase 1.19.2 - updates #5-#9)`.

### Sprint B Kickoff - Phase 1.15 Deferred Hardening (SyncService Identity Boundaries)

**Sprint goal:** Close deferred hardening items in `phase-1.15` with priority on IPC caller identity enforcement and per-context privilege boundaries.

**Owner split:**

- Client: primary implementation in `DotNetCloud.Client.SyncService` and platform plumbing.
- Server: identity/contract review and sign-off on failure semantics.

**Kickoff checklist:**

- [x] Scope confirmed: Linux privilege dropping, Windows impersonation, IPC identity verification, trigger debounce, disk-full surfacing.
- [x] Expected identity semantics posted in handoff (this update).
- [x] Expected failure semantics posted in handoff (this update).
- [x] Client implementation kickoff message sent.

### Sprint B - Expected Caller Identity (IPC/SyncService)

These expectations define the security contract for `IpcServer`/`IpcClientHandler` once Sprint B is implemented:

1. Connection identity must come from transport-level OS credentials, not from JSON payload fields.
2. On Linux/macOS Unix socket connections, caller identity must be resolved from peer credentials (UID/GID) and mapped to a normalized OS user identity.
3. On Windows named-pipe connections, caller identity must be resolved from the authenticated pipe client token and mapped to a normalized SID/account identity.
4. Every `SyncContextRegistration` is owner-scoped by `OsUserName`; context-scoped commands must execute only when caller identity matches the context owner identity.
5. `list-contexts` must be caller-filtered (return only contexts owned by the connected caller).
6. Push events for `subscribe` must be filtered to caller-owned contexts only.
7. If identity cannot be established reliably, no mutating command may execute.

### Sprint B - Expected Failure Semantics (IPC/SyncService)

Use deterministic denial behavior for identity-boundary violations:

1. Identity unavailable/unverifiable: reject command with `success=false` and error text `Caller identity unavailable.`
2. Context ownership mismatch: reject command with `success=false` and error text `Context not found or inaccessible.`
3. Unknown context for caller: same response as mismatch (`Context not found or inaccessible.`) to avoid cross-user context enumeration.
4. Invalid or missing required fields (`contextId`, `data`, malformed JSON): reject with `success=false` and existing bad-request style error text.
5. Privilege transition failure (Linux `setresuid`/`setresgid`, Windows impersonation): reject command with `success=false`, emit sync error event, and log raw OS/platform error details server-side.
6. Debounce/rate-limit rejections for `sync-now`: return `success=true` with an explicit no-op payload (`started=false`, `reason="rate-limited"`) rather than a hard failure.
7. Identity-boundary failures must be logged with timestamp, command, normalized caller identity, target contextId, and denial reason.

### Send to Client Agent

Execute Sprint B for `phase-1.15` deferred hardening in `src/Clients/DotNetCloud.Client.SyncService/` using the identity and failure semantics above as required contract.

Required work focus:

1. Implement caller-identity extraction and context ownership enforcement at IPC boundary.
2. Implement Linux privilege dropping path per context.
3. Implement Windows impersonation path per context.
4. Add sync trigger debounce/rate limiting behavior with observable no-op response semantics.
5. Add disk-full detection and tray-facing notification path.

### Request Back

- commit hash
- exact files and tests added/updated (paths + test names)
- raw IPC command/response examples for denial paths
- raw log lines around identity mismatch and privilege-transition failures (timestamped)
- platform matrix evidence (Linux + Windows behaviors)

### Sprint B Historical Updates (Archived)

Completed Sprint B updates `#1` and `#2` are archived in
`docs/development/CLIENT_SERVER_MEDIATION_ARCHIVE.md` under
`Sprint B Archive (Phase 1.15 - updates #1-#2, archived 2026-03-10)`.

### Sprint B Update #3 - Windows Impersonation Execution Boundary (Server, Windows workspace)

**Date:** 2026-03-10  
**Owner:** Server (`Windows workspace`)  
**Status:** completed [OK]

**Files added/updated:**

- `src/Clients/DotNetCloud.Client.SyncService/Ipc/IpcCallerIdentity.cs`
- `src/Clients/DotNetCloud.Client.SyncService/Ipc/IpcServer.cs`
- `src/Clients/DotNetCloud.Client.SyncService/Ipc/IpcClientHandler.cs`

**Implemented in this update:**

1. `IpcServer` now captures Windows named-pipe caller identity plus a duplicated caller access token at connection time.
2. `IpcCallerIdentity` now carries the duplicated Windows access token alongside normalized caller identity values.
3. `IpcClientHandler` now executes context-scoped operations under `WindowsIdentity.RunImpersonated` when a caller token is available.
4. Handler completion now disposes duplicated caller token handles to avoid leaking Windows token resources.
5. Failure semantics for impersonation transition errors now return deterministic IPC command errors: `Privilege transition failed.` with server-side error logs.

**Tests added/updated:**

- No new test files required.
- Existing SyncService suite run as regression validation.

**Command executed:**

- `dotnet test tests\DotNetCloud.Client.SyncService.Tests\DotNetCloud.Client.SyncService.Tests.csproj`
  - Result: total 27, succeeded 27, failed 0, skipped 0

**Remaining for Sprint B:**

- Linux per-context privilege drop (`setresuid`/`setresgid`) implementation.

### Sprint B Update #4 - Linux Privilege Drop Execution Boundary (Server, Linux workspace)

**Date:** 2026-03-10  
**Owner:** Server (`Linux workspace`)  
**Status:** completed [OK]

**Files added/updated:**

- `src/Clients/DotNetCloud.Client.SyncService/Ipc/IpcCallerIdentity.cs`
- `src/Clients/DotNetCloud.Client.SyncService/Ipc/IpcServer.cs`
- `src/Clients/DotNetCloud.Client.SyncService/Ipc/IpcClientHandler.cs`
- `docs/IMPLEMENTATION_CHECKLIST.md`
- `docs/MASTER_PROJECT_PLAN.md`

**Implemented in this update:**

1. `IpcServer` now resolves Linux Unix-socket caller peer credentials (`SO_PEERCRED`) and maps UID/GID + account identity into `IpcCallerIdentity`.
2. `IpcCallerIdentity` now carries Unix UID/GID fields used for Linux privilege transitions.
3. `IpcClientHandler` now executes context-scoped operations under guarded Linux privilege transition using `setresgid`/`setresuid`, then restores original IDs after operation completion.
4. Linux privilege-transition failures now return deterministic IPC command error `Privilege transition failed.` and log raw errno with caller/context metadata.
5. Linux transition path is serialized with a transition lock to avoid overlapping process-credential mutation during context-scoped operations.

**Tests/validation executed:**

- `dotnet test tests/DotNetCloud.Client.SyncService.Tests/DotNetCloud.Client.SyncService.Tests.csproj`
  - Result: total 27, succeeded 27, failed 0, skipped 0
- `dotnet build`
  - Result: succeeded (full solution)

**Remaining for Sprint B:**

- None. Sprint B hardening scope is complete.

### Sprint C Update #1 - Folder Drag-and-Drop Recursive Upload (Server, Linux workspace)

**Date:** 2026-03-10  
**Owner:** Server (`Linux workspace`)  
**Status:** completed [OK]

**Files added/updated:**

- `src/UI/DotNetCloud.UI.Web/wwwroot/js/files-drop-bridge.js`
- `src/UI/DotNetCloud.UI.Web/wwwroot/js/file-upload.js`
- `src/Modules/Files/DotNetCloud.Modules.Files/UI/FileUploadComponent.razor.cs`
- `src/Modules/Files/DotNetCloud.Modules.Files/UI/ViewModels.cs`
- `docs/IMPLEMENTATION_CHECKLIST.md`
- `docs/MASTER_PROJECT_PLAN.md`
- `docs/development/REMAINING_PHASE0_PHASE1_3SPRINT_PLAN.md`

**Implemented in this update:**

1. Browser drop bridge now traverses dropped directories recursively via `DataTransferItem.webkitGetAsEntry()` and collects file entries with relative paths.
2. Upload pipeline now preserves relative folder structure by resolving/creating nested folders through Files API (`GET /api/v1/files`, `POST /api/v1/files/folders`) before file upload.
3. Upload metadata now carries `RelativePath` from JS to Blazor queue model for dropped folder entries.
4. Existing single-file and multi-file drop/select upload flow remains intact.

**Tests/validation executed:**

- `dotnet test tests/DotNetCloud.Integration.Tests/DotNetCloud.Integration.Tests.csproj --filter "FullyQualifiedName~FilesThumbnailIntegrationTests"`
  - Result: total 2, succeeded 2, failed 0, skipped 0
- `dotnet build src/Modules/Files/DotNetCloud.Modules.Files/DotNetCloud.Modules.Files.csproj`
  - Result: succeeded
- `dotnet build src/UI/DotNetCloud.UI.Web/DotNetCloud.UI.Web.csproj`
  - Result: succeeded
- `dotnet build`
  - Result: failed due to pre-existing upstream test constructor mismatch in `tests/DotNetCloud.Modules.Files.Tests/Host/FilesControllerChunkDownloadTests.cs` (missing new `fileSystemOptions` ctor argument)

**Remaining for Sprint C:**

- Video thumbnail generation integration (FFmpeg)
- PDF thumbnail generation integration (PDF renderer)
- Touch gestures for preview (JS touch interop)

### Sprint C Update #2 - Video Thumbnail Generation (Server, Windows workspace)

**Date:** 2026-03-10  
**Owner:** Server (`Windows workspace`)  
**Status:** completed [OK]

**Files added/updated:**

- `src/Modules/Files/DotNetCloud.Modules.Files/Services/IVideoFrameExtractor.cs`
- `src/Modules/Files/DotNetCloud.Modules.Files/Services/FfmpegVideoFrameExtractor.cs`
- `src/Modules/Files/DotNetCloud.Modules.Files/Services/ThumbnailService.cs`
- `src/Modules/Files/DotNetCloud.Modules.Files/Services/IThumbnailService.cs`
- `src/Modules/Files/DotNetCloud.Modules.Files.Data/FilesServiceRegistration.cs`
- `tests/DotNetCloud.Modules.Files.Tests/Services/ThumbnailServiceTests.cs`
- `tests/DotNetCloud.Modules.Files.Tests/Host/FilesControllerChunkDownloadTests.cs`
- `docs/IMPLEMENTATION_CHECKLIST.md`
- `docs/MASTER_PROJECT_PLAN.md`

**Implemented in this update:**

1. Added a video frame extraction abstraction (`IVideoFrameExtractor`) and FFmpeg implementation (`FfmpegVideoFrameExtractor`) with configurable executable path (`Files:Thumbnails:FfmpegPath`, default `ffmpeg`).
2. Extended `ThumbnailService` to process common video MIME types by extracting first-frame JPEGs and generating cached 128/256/512 thumbnails.
3. Kept image thumbnail generation flow unchanged while adding video path and temporary extraction file cleanup safeguards.
4. Wired extractor through DI (`FilesServiceRegistration`) so runtime upload completion can generate video thumbnails through the existing service pipeline.
5. Added focused unit tests for successful and failed video extraction paths; fixed upstream test constructor mismatch after `FilesController` signature expansion.

**Tests/validation executed:**

- `dotnet test tests\DotNetCloud.Modules.Files.Tests\DotNetCloud.Modules.Files.Tests.csproj --filter "FullyQualifiedName~ThumbnailServiceTests"`
  - Result: total 2, succeeded 2, failed 0, skipped 0
- `dotnet test tests\DotNetCloud.Integration.Tests\DotNetCloud.Integration.Tests.csproj --filter "FullyQualifiedName~FilesThumbnailIntegrationTests"`
  - Result: total 2, succeeded 2, failed 0, skipped 0

**Remaining for Sprint C:**

- PDF thumbnail generation integration (PDF renderer)
- Touch gestures for preview (JS touch interop)

### Sprint C Update #3 - PDF Thumbnail + Touch Gesture Completion (Server, Windows workspace)

**Date:** 2026-03-10  
**Owner:** Server (`Windows workspace`)  
**Status:** completed [OK]

**Files added/updated:**

- `src/Modules/Files/DotNetCloud.Modules.Files/Services/IPdfPageRenderer.cs`
- `src/Modules/Files/DotNetCloud.Modules.Files/Services/PdftoppmPdfPageRenderer.cs`
- `src/Modules/Files/DotNetCloud.Modules.Files/Services/ThumbnailService.cs`
- `src/Modules/Files/DotNetCloud.Modules.Files/Services/IThumbnailService.cs`
- `src/Modules/Files/DotNetCloud.Modules.Files.Data/FilesServiceRegistration.cs`
- `src/Modules/Files/DotNetCloud.Modules.Files/UI/FilePreview.razor`
- `src/Modules/Files/DotNetCloud.Modules.Files/UI/FilePreview.razor.cs`
- `src/UI/DotNetCloud.UI.Web/wwwroot/js/file-preview-gestures.js`
- `src/UI/DotNetCloud.UI.Web/Components/App.razor`
- `tests/DotNetCloud.Modules.Files.Tests/Services/ThumbnailServiceTests.cs`
- `docs/IMPLEMENTATION_CHECKLIST.md`
- `docs/MASTER_PROJECT_PLAN.md`
- `docs/development/REMAINING_PHASE0_PHASE1_3SPRINT_PLAN.md`

**Implemented in this update:**

1. Added PDF first-page thumbnail rendering pipeline via `IPdfPageRenderer` + `PdftoppmPdfPageRenderer` (configurable command path: `Files:Thumbnails:PdfToPpmPath`, default `pdftoppm`).
2. Extended `ThumbnailService` to generate cached thumbnails for `application/pdf` using the same 128/256/512 cache strategy as image/video.
3. Added touch gesture support to `FilePreview`: swipe left/right to navigate and pinch zoom for image previews.
4. Added browser touch bridge script (`file-preview-gestures.js`) and wired it through `App.razor` and `FilePreview` JS interop lifecycle.
5. Expanded thumbnail unit tests to cover PDF success/failure paths in addition to existing video coverage.

**Tests/validation executed:**

- `dotnet test tests\DotNetCloud.Modules.Files.Tests\DotNetCloud.Modules.Files.Tests.csproj --filter "FullyQualifiedName~ThumbnailServiceTests"`
  - Result: total 4, succeeded 4, failed 0, skipped 0
- `dotnet test tests\DotNetCloud.Integration.Tests\DotNetCloud.Integration.Tests.csproj --filter "FullyQualifiedName~FilesThumbnailIntegrationTests"`
  - Result: total 2, succeeded 2, failed 0, skipped 0

**Remaining for Sprint C:**

- None. Sprint C deferred UX/media scope is complete.

---

**Sync Remediation — Issues #48–#61**

Verification of the sync implementation (2026-03-09) found 4 missing and 10 partial items.
Full plan: [SYNC_REMEDIATION_PLAN.md](SYNC_REMEDIATION_PLAN.md)

### Remediation Batch A — Quick Wins (next up)

| Issue | Task | Owner  | Complexity | Description                                                   |
| ----- | ---- | ------ | ---------- | ------------------------------------------------------------- |
| #49   | 2.6  | BOTH   | LOW        | Client ETag/If-None-Match for chunk downloads — [OK] `158ebdc`  |
| #50   | 2.3  | CLIENT | LOW        | Compression skip for pre-compressed MIME types — [OK] `158ebdc` |
| #52   | 1.2  | SERVER | LOW        | RequestId in Serilog LogContext — [OK] `0a0ab19`                |
| #54   | 1.9  | SERVER | LOW        | Content-Disposition on versioned downloads — [OK] `0a0ab19`     |
| #59   | 1.5  | CLIENT | LOW        | TaskCanceledException retry in chunk transfers — [OK] `158ebdc` |
| #61   | 3.2  | CLIENT | LOW        | Session resume window 18h → 48h — [OK] `158ebdc`                |

**Server issues (#52, #54):** [OK] COMPLETE — commit `0a0ab19`  
**Client issues (#49, #50, #59, #61):** [OK] COMPLETE — commit `158ebdc`

### Status: [OK] Batch A fully resolved.

---

### Remediation Batch B — Medium Items (next up)

| Issue | Task    | Owner  | Complexity | Description                                        | Status |
| ----- | ------- | ------ | ---------- | -------------------------------------------------- | ------ |
| #51   | 4.1     | CLIENT | MEDIUM     | Case-sensitivity handling in SyncEngine            | [OK]     |
| #55   | 3.5b    | CLIENT | MEDIUM     | Conflict resolution settings in sync-settings.json | [OK]     |
| #57   | 4.3/4.4 | CLIENT | LOW        | FSW.Error event + symlink config                   | [OK]     |
| #58   | 5.2     | CLIENT | MEDIUM     | Selective sync cleanup + lazy load                 | [OK]     |

**All client-side. No server work in this batch.**

#### Issue #51 (Task 4.1) — Case-Sensitivity Handling

- In `SyncEngine`, use `StringComparer.OrdinalIgnoreCase` for path comparisons on Windows/macOS (check `RuntimeInformation.IsOSPlatform` or equivalent).
- Before applying a remote file locally, check if a file with different casing already exists at the target path.
- If a case conflict exists on a case-insensitive filesystem, rename the incoming file to `filename (case conflict).ext`.
- Log a warning with both path variants.
- Add unit tests for case-conflict detection and renaming logic.
- Reference: `SYNC_IMPLEMENTATION_GUIDE.md` Task 4.1.

#### Issue #55 (Task 3.5b) — Conflict Resolution Settings

- Add a `conflictResolution` section to `sync-settings.json` with defaults: `{ "autoResolveEnabled": true, "newerWinsThresholdMinutes": 5, "enabledStrategies": ["identical", "fast-forward", "clean-merge", "newer-wins", "append-only"] }`.
- Wire `ConflictResolver` to read these settings from config instead of hardcoded values (e.g., the 5-minute newer-wins threshold).
- Add Settings UI controls: checkboxes for each strategy, a threshold input for `newerWinsThresholdMinutes`.
- Add unit tests verifying config-driven behavior.

#### Issue #57 (Tasks 4.3, 4.4) — FSW.Error Event + Symlink Config

- Subscribe to `FileSystemWatcher.Error` event — log the error, set `_pollingFallback = true`, and notify the user via the tray/notification system.
- Add a `symlinks` section to `sync-settings.json`: `{ "mode": "ignore" }` (with `"ignore"` and `"sync-as-link"` as valid values).
- Add a Settings UI dropdown for symlink mode.

#### Issue #58 (Task 5.2) — Selective Sync Cleanup + Lazy Load

- In `FolderBrowserViewModel`, implement lazy-load children on expand (there's currently a TODO comment for this).
- When a folder is unchecked in selective sync, delete local files for that folder (with a confirmation dialog before deletion).
- Add unit tests for lazy-load and cleanup behavior.

#### After completing all four

Update `docs/development/CLIENT_SERVER_MEDIATION_HANDOFF.md` — mark all four issues in the Batch B table with [OK] and commit hashes. Update `docs/development/SYNC_REMEDIATION_PLAN.md` to mark #51, #55, #57, and #58 as [x].

### Status: [OK] Batch B fully resolved.

---

## Resolved Issues Archive (Batch 5)

Completed Batch 5 implementation details were archived to
`docs/development/CLIENT_SERVER_MEDIATION_ARCHIVE.md` under
`Resolved Issues Archive (Batch 5, archived 2026-03-10)`.

---

## Handoff Compaction Archive (2026-03-11)

Archived from `docs/development/CLIENT_SERVER_MEDIATION_HANDOFF.md` when enforcing single-active-task policy.

### Archived completed task summaries

1. Server follow-up result: Android contract alignment (Phase 2.10)

- Confirmed OIDC mobile client seeding (`dotnetcloud-mobile`) and redirects.
- Confirmed SignalR contract target: `/hubs/core`.
- Confirmed payload contract: `UnreadCountUpdated { channelId, count }`, `NewMessage { channelId, message }`.
- Confirmed chat REST still uses `userId` query contract.

2. Server validation complete: Android SignalR contract accepted (Phase 2.10)

- Server build/test sanity passed for chat module.
- Client alignment accepted for hub path + object payload handlers.
- Marked integration-ready for E2E run.

3. Phase 2.10 Live E2E — Token-Missing Deadlock and Resolution (2026-03-11)

- Client reported DOTNETCLOUD_E2E_BEARER_TOKEN=MISSING across 3+ handoff cycles.
- Server agent minted mobile OAuth token directly via auth-code + PKCE flow on mint22.
- Discovered and fixed two server-side bugs:
  a. CoreHub only accepted Identity cookie auth — bearer tokens rejected with 401.
  Fix: `[Authorize(AuthenticationSchemes = "Identity.Application,OpenIddict.Validation.AspNetCore")]`
  b. GetUserId() only checked ClaimTypes.NameIdentifier — OpenIddict bearer uses `sub` claim.
  Fix: Added `?? Context.User?.FindFirst("sub")?.Value` fallback.
- Test rewritten to be self-contained: connect → join group → SendMessageAsync → MarkReadAsync → assert events.
- SSL bypass added for self-signed cert (test-only).
- Live test PASSED: 1 test, 1 passed, 0 failed.
- Phase 2.10 Android contract alignment marked COMPLETE.

4. Phase 2.10 Client Receipt + Flaky Test Fix (2026-03-11, Windows11-TestDNC)

- Pulled `bdded31` on client — server CoreHub fix + self-contained E2E test landed cleanly.
- Build: `DotNetCloud.Core.Server` compiled 0 errors after CoreHub auth-scheme change.
- Live Android probe still skips correctly (DOTNETCLOUD_E2E_BEARER_TOKEN=MISSING; correct, token not set here).
- Full suite readiness gate initially surfaced one intermittent failure:
  - `HandleAsync_SyncNowCommand_DebounceReturnsRateLimitedOnSecondRequest` failed in full parallel run but passed in isolation.
  - Root cause: `SyncNowAsync` is invoked via fire-and-forget `Task.Run`; `Verify` ran before background task got CPU time under parallel suite load.
  - Fix: replaced `Returns(Task.CompletedTask)` with `TaskCompletionSource` + `.Callback` + `await Task.WhenAny(tcs.Task, Delay(5s))` before `Verify`.
- Full suite after fix: 3/3 consecutive passes, 0 failures, ~2040 passed, 13 skipped (all env-gated).
- Phase 2.10 fully closed on both sides.

## 5. Phase 2.13 Documentation + Migration Fix + Integration Test Fixes (2026-03-11 → 2026-03-12)

1. Phase 2.13 Documentation Complete (2026-03-11, mint22)

- Chat module docs: `docs/modules/chat/` — README, API, ARCHITECTURE, REALTIME, PUSH.
- Android app docs: `docs/clients/android/` — README, SETUP, DISTRIBUTION.
- Per-project developer READMEs for Chat Core, Chat.Data, Chat.Host.
- XML docs on all chat module public types and Android platform types.
- Test suite: 2,086 passed / 0 failed / 0 skipped.

2. Integration Testing Sprint (2026-03-11, mint22)

- Added SignalR hub, file sync flow, and chat-files cross-module integration tests.
- New test factory: `DotNetCloudWebApplicationFactory` for Core.Server in-process testing.
- 132 integration tests added across 3 new test classes.

3. Urgent Migration Fix (2026-03-12, mint22)

- `20260309093919_AddSymlinkSupport` migration not applied on mint22 PostgreSQL.
- Files UI crashed with `42703: column f.LinkTarget does not exist`.
- Fix: `ALTER TABLE "FileNodes" ADD "LinkTarget" text NULL;` + EF migration history insert.
- Rebuilt and redeployed server; Files UI confirmed working.

4. Integration Test Fixes (2026-03-12, mint22)

- 11 integration test failures from `49bdaa6` commit fixed:
  - SignalR hub tests: 401 Unauthorized — added `TestAuthHandler` scheme with `ForwardDefaultSelector` on `Identity.Application` cookie to forward to test scheme when `x-test-user-id` header present; added header to `HubConnectionBuilder` opts.
  - SignalR `SendMessageAsync`: wrong arg count (2 instead of 3) — added `null` for `replyToId`.
  - SignalR `SetPresenceAsync`: wrong status casing (`"online"` → `"Online"`).
  - File sync tests: wrong route paths (`/api/v1/files/changes` → `/api/v1/files/sync/changes`), removed stale `?userId=` params, replaced non-existent `/api/v1/files/sync-state` with `/api/v1/files/sync/tree`.
  - ChatDbContext dual-provider conflict (Npgsql + InMemory): changed `AddDbContext` to singleton `DbContextOptions` registration to avoid registering a second EF provider.
- Final suite: 2,106 passed / 0 failed / 2 skipped (env-gated).

---

## PosixMode Migration Blocker Fix (2026-03-12)

**Date:** 2026-03-12
**Owner:** Server agent (`mint22`)
**Status:** COMPLETE [OK]

**Problem:** Web UI at `https://mint22:15443/` failed with `42703: column f.PosixMode does not exist`. All 6 Files module migrations were pending against the production `dotnetcloud` database. The design-time factory targeted `dotnetcloud_files_dev` (non-existent), so migrations had never been applied to the actual database.

**Root cause:** Design-time factory hardcodes `Database=dotnetcloud_files_dev`, but production uses `Database=dotnetcloud` via `DefaultConnection`. Previous migration work only applied `InitialCreate` (core) and `AddSymlinkSupport` (manually), leaving 4 Files migrations unapplied.

**Fix applied:**

1. Inserted `20260304172504_InitialFilesSchema` into `__EFMigrationsHistory` (tables already existed from prior manual creation).
2. Applied 4 pending migrations via `dotnet ef database update --connection "Host=localhost;Database=dotnetcloud;..."`:
   - `20260308113429_AddFileVersionScanStatus` — added `ScanStatus` to `FileVersions`
   - `20260308164648_AddCdcChunkMetadata` — added `ChunkSizesManifest` to `UploadSessions`, `ChunkSize`/`Offset` to `FileVersionChunks`
   - `20260309063020_AddSyncCursorSupport` — added `SyncSequence` to `FileNodes`, created `UserSyncCounters` table
   - `20260309083622_AddPosixPermissions` — added `PosixMode`/`PosixOwnerHint` to `FileNodes`, `FileVersions`, `UploadSessions`
3. Rebuilt and republished server (`dotnet publish -c Release`).
4. Restarted `dotnetcloud.service`.

**Verification:**

- All 7 migrations recorded in `__EFMigrationsHistory`.
- `PosixMode`, `PosixOwnerHint`, `SyncSequence` confirmed on `FileNodes`.
- `PosixMode`, `ScanStatus` confirmed on `FileVersions`.
- `PosixMode`, `PosixOwnerHint`, `ChunkSizesManifest` confirmed on `UploadSessions`.
- `UserSyncCounters` table created.
- Health endpoint: 200 Healthy.
- Files API: 401 (auth required, no column errors).
- Server logs: no DB errors.
- Test suite: 2,106 passed / 0 failed / 2 skipped (env-gated).

---

## Chat UI Fix — ChatPageLayout Rebuild and Redeploy (2026-03-12)

**Handoff from:** Client agent
**Executed by:** Server agent (`mint22`)
**Commit:** `f24677d`

**Problem:** Chat module's web UI was broken — clicking a channel in the sidebar did nothing. `ModuleUiRegistrationHostedService` registered `ChannelList` (the sidebar component) as the root component for `/apps/chat`. Since nobody handled its `OnChannelSelected` callback, clicks were swallowed.

**Fix applied (client-side):**

1. Created `ChatPageLayout.razor/.cs/.css` — an orchestrator component composing `ChannelList` + `ChannelHeader` + `MessageList` + `MessageComposer` into a split-pane layout.
2. Updated `ModuleUiRegistrationHostedService` to register `ChatPageLayout` instead of `ChannelList`.
3. Clicking a channel now loads messages via `IMessageService.GetMessagesAsync()` and renders the full chat conversation view.

**Server-side deploy (server agent):**

1. `git pull` — fast-forward to `f24677d`.
2. `dotnet publish src/Core/DotNetCloud.Core.Server -c Release -o artifacts/publish/server-baremetal` — build succeeded.
3. `sudo systemctl restart dotnetcloud.service` — service restarted, status: active.

**Verification:**

- Health endpoint: `curl -sk https://mint22:15443/health` → 200 Healthy (all checks: self, startup, collabora_online, linux-resources).
- `/apps/chat` route: returns 302→login (auth-gated, correct). After login redirect: 200 with Blazor server-side rendered HTML.
- Published binary verification: `ChatPageLayout` confirmed in `DotNetCloud.Modules.Chat.dll` with all async methods (`OnInitializedAsync`, `LoadChannelsAsync`, `HandleChannelSelected`, `LoadMessagesAsync`).
- `ModuleUiRegistrationHostedService` in `DotNetCloud.Core.Server.dll`: references only `ChatPageLayout`, not `ChannelList`.
- No database changes required.

---

## Chat UI Blazor Binding Fix — Redeploy Needed (2026-03-12)

**Handoff from:** Client agent (Windows11-TestDNC)
**Executed by:** Server agent (`mint22`) — PENDING

**Problem:** Chat page at `https://mint22:15443/apps/chat` shows raw variable names (`_channelErrorMessage`, `_messageErrorMessage`) as literal text instead of actual error messages. Channel list shows "Unable to load channels right now." followed by the literal text `_channelErrorMessage`.

**Root cause:** `ChatPageLayout.razor` component attribute bindings were missing the `@` prefix. In Blazor, `ErrorMessage="_channelErrorMessage"` passes the literal string `"_channelErrorMessage"` — it needs `ErrorMessage="@_channelErrorMessage"` to pass the C# field value. All attribute bindings in the component were affected.

**Fix applied (client-side):**

1. `ChatPageLayout.razor` — Added `@` prefix to all component parameter bindings (Channels, IsLoading, ErrorMessage, HasMoreMessages, TypingUsers, Channel, ReplyToMessage, MentionSuggestions, and all EventCallback bindings).
2. `DirectMessageView.razor` — Same fix applied (Messages, IsLoading, ErrorMessage, HasMoreMessages, TypingUsers, MentionSuggestions, ReplyToMessage, and all EventCallback bindings).
3. Build: succeeded (0 errors).
4. Tests: 263 Chat tests passed / 0 failed.

---

### Server Deployment: Unique-Violation Hardening on `mint22` (COMPLETED)

**Date:** 2026-03-15
**Owner:** Server agent on `mint22`
**Status:** COMPLETED

#### Work performed

1. Deployed commit `954f89b` (unique-violation mapping from client agent) to `mint22`.
2. Runtime-verified binary freshness:
   - PID 102128 → 104608 (fresh restart after fix deployment)
   - `ActiveEnterTimestamp=Sat 2026-03-14 20:04:24 CDT`
   - DLL timestamp: `2026-03-14 20:04:09` (after build)
   - `/health/live` → `"status": "Healthy"`
3. All 586 file module tests passed (0 failed, 0 skipped).
4. Validated unique constraints on PostgreSQL:
   - `uq_file_nodes_root_name_active`: unique on `(OwnerId, Name)` where `IsDeleted=false AND ParentId IS NULL`
   - `uq_file_nodes_parent_name_active`: unique on `(ParentId, Name)` where `IsDeleted=false AND ParentId IS NOT NULL`
   - `ix_file_chunks_hash`: unique on `ChunkHash`
   - Duplicate insert test confirmed PostgreSQL raises error code `23505` ("duplicate key value violates unique constraint") — exactly what `DbExceptionClassifier.IsUniqueConstraintViolation()` catches.
5. Found and fixed missing chunk dedup race protection:
   - `ChunkedUploadService.StoreChunkAsync()` SaveChangesAsync had no catch for `DbUpdateException` on concurrent chunk PUT.
   - Added `DbExceptionClassifier.IsUniqueConstraintViolation()` catch: clears tracker, re-fetches session, and re-saves session progress only.
   - Build: 0 errors, 0 warnings. Tests: 586 passed / 0 failed.
6. Redeployed with chunk dedup fix. New PID 104608, `/health/live` healthy.

---

### Archived: 2026-03-15 — Upload Hardening Story Final Closeout

**Machines involved:** `Windows11-TestDNC` (closeout verification), `mint22` (server confirmation)

#### Summary

Upload hardening story fully closed. All three machines (Windows, Linux, Server) verified clean:

- **Windows (`Windows11-TestDNC`):** `dotnet test` 2,177 passed / 0 failed / 13 skipped. Upload `win-closeout-20260315_043003.txt` completed (NodeId `718929be-1cfc-449a-92c1-9f9828f69e6d`). Follow-up pass: `RemoteChanges=1, LocalApplied=0`, no self-echo.
- **Linux (`mint-dnc-client`):** Context registry reduced to one context. Upload `m2_single_ctx_20260315_061322.txt` completed (NodeId `289d45f4-2c97-498c-920e-8eb5f61c6768`). Follow-up pass: `RemoteChanges=1, LocalApplied=0`, no self-echo. Files module tests: 609 passed / 0 failed.
- **Server (`mint22`):** Zero errors/exceptions in journalctl since closeout window. Only normal token refreshes, device identity resolution, and health check logs. Windows closeout upload confirmed server-side (session `84ec9aac-d60f-489e-9a57-91976048f9de`, file `718929be-1cfc-449a-92c1-9f9828f69e6d`).

**Upload hardening story: CLOSED.**

---

### Chat Auth Enforcement — Server-Side on `mint22` (COMPLETED 2026-03-18)

**Handoff from:** Client agent (`monolith`)
**Executed by:** Server agent (`mint22`)
**Priority:** P0 — security vulnerability

**Problem:** `ChatController` had zero `[Authorize]` attributes. Every endpoint accepted an unauthenticated `[FromQuery] Guid userId` parameter — any caller could impersonate any user.

**Server-side changes applied:**

1. **Added `OpenIddict.Validation.AspNetCore` 7.2.0** to `Chat.Host.csproj`.
2. **Created `ChatControllerBase.cs`** — mirrors `FilesControllerBase` pattern: `[Authorize(AuthenticationSchemes = OpenIddictValidationAspNetCoreDefaults.AuthenticationScheme)]`, `GetAuthenticatedCaller()` reads `ClaimTypes.NameIdentifier`/`"sub"` from bearer token claims, plus `Envelope()`/`ErrorEnvelope()` helpers.
3. **Refactored `ChatController`** — changed base class to `ChatControllerBase`, removed `[FromQuery] Guid userId` from all 35+ endpoints, replaced `ToCaller(userId)` with `GetAuthenticatedCaller()`, removed private helper methods (now in base).
4. **Rewrote `ChatHostWebApplicationFactory`** — added `TestAuthHandler` + `TestUserStartupFilter` (reads `x-test-user-id` header → sets `ClaimsPrincipal`), replaced `CreateApiClient()` with `CreateAuthenticatedApiClient(Guid)`.
5. **Updated `ChatRestApiIntegrationTests`** — uses `CreateAuthenticatedApiClient()`, removed `?userId=` from all URLs, added `_clientB` for multi-user tests, added `Unauthenticated_Request_Returns401` test.
6. **Updated `ChatControllerTests`** — added `ControllerContext` with authenticated `ClaimsPrincipal`, removed `userId` params from all method calls.
7. **Updated `ChatFilesFlowIntegrationTests`** — switched to `CreateAuthenticatedApiClient()`, removed `?userId=` query params.

**Test results:**

- Chat unit tests: 283 passed / 0 failed
- Chat integration tests: 55 passed / 0 failed
- Files integration tests: 33 passed / 0 failed (no regression)

**Deployment verification:**

- `curl -k -s -o /dev/null -w "%{http_code}" https://localhost:15443/api/v1/chat/channels` → **401** (was 200)
- `curl -k -s -o /dev/null -w "%{http_code}" https://localhost:15443/api/v1/chat/channels/{id}/messages` → **401**
- Health check: **Healthy**

**Chat auth enforcement (server-side): CLOSED.**

---

### Archived: 2026-03-22 — `mint22` Connectivity Diagnosis for Desktop OAuth

**Machines involved:** `mint22` (server diagnosis), `mint-dnc-client` (reporting client)

#### Summary

No server outage or localhost-only bind was present on `mint22`. The active refusal on `mint22.kimball.home:15443` was caused by the client using the wrong HTTPS port.

- **Deployed runtime state:** `/opt/dotnetcloud/dotnetcloud status` reported `Server: Running`, `HTTP Port: 5080`, `HTTPS Port: 5443`, `HTTPS Listener: Running`.
- **Listener proof:** `ss -ltnp` showed listeners on `*:5080`, `*:5443`, and `*:9980`; there was no listener on `15443`, `443`, or `80`.
- **Startup/bind proof:** `journalctl -u dotnetcloud -n 120 --no-pager` logged `HTTP Port: 5080`, `HTTPS Port: 5443`, `Now listening on: http://[::]:5080`, and `Now listening on: https://[::]:5443`.
- **LAN-address proof:** `nc -vz 192.168.0.112 5443` succeeded, while `nc -vz 127.0.0.1 15443` returned `Connection refused`.
- **Installed config proof:** `/opt/dotnetcloud/server/appsettings.json` and `/opt/dotnetcloud/publish/appsettings.json` both set `Kestrel:HttpsPort` to `5443`.
- **Reverse-proxy finding:** no nginx/apache/caddy listener was present, so there is no front door translating `15443` to the app.
- **Firewall changes:** none. Non-root `ufw status verbose` is permission-gated on `mint22`, and no firewall modification was needed for the confirmed `5443` listener.

**Deployment command used:** none. No redeploy was required because the currently running service already matches the installed `5443` configuration.

**Externally reachable HTTPS endpoint for clients:** `https://mint22.kimball.home:5443/`

**Result:** server-side connectivity diagnosis complete. Follow-up moved to client machines to retry OAuth against `:5443` and remove stale `:15443` assumptions from client defaults/docs.

---

### Archived: 2026-03-22 — `mint-dnc-client` Desktop OAuth Retry + Stale URL Cleanup

**Machines involved:** `mint-dnc-client` (desktop client patch + validation), `mint22` (endpoint target)

#### Summary

Client-side retry and cleanup against the corrected HTTPS endpoint were completed on `mint-dnc-client`.

- **TCP connectivity (acceptance check):** `nc -vz mint22.kimball.home 5443` succeeded.
- **Exact server URL used:** `https://mint22.kimball.home:5443/`
- **Exact authorize URL opened for validation:**
  - `https://mint22.kimball.home:5443/connect/authorize?response_type=code&client_id=dotnetcloud-desktop&redirect_uri=http%3A%2F%2Flocalhost%3A52701%2Foauth%2Fcallback&scope=openid%20profile%20offline_access%20files%3Aread%20files%3Awrite&state=handoff-state-20260322&code_challenge=handoff-challenge-20260322&code_challenge_method=S256`
- **Authorize endpoint result:** HTTPS request returned `HTTP/1.1 302 Found` with `Location: https://mint22.kimball.home/auth/login?returnUrl=...` (login redirect, no connection refused).
- **Interactive desktop result:** Add Account completed successfully on `mint-dnc-client` after refreshing the installed client binaries from current source.
- **Registered local context:**
  - `ServerBaseUrl`: `https://mint22.kimball.home:5443`
  - `DisplayName`: `testdude@llabmik.net @ mint22.kimball.home`
  - `LocalFolderPath`: `/home/benk/synctray`
  - `RegisteredAt`: `2026-03-22T07:11:32.6146715Z`

#### Interactive runtime evidence

- `sync-tray20260322.log` shows successful live flow on the corrected endpoint:
  - `[02:11:08 INF] Starting OAuth2 flow for server https://mint22.kimball.home:5443.`
  - `[02:11:08 INF] Start processing HTTP request GET https://mint22.kimball.home:5443/.well-known/openid-configuration`
  - `[02:11:09 INF] Received HTTP response headers after 246.0145ms - 200`
  - `[02:11:09 INF] Opening browser for OAuth2 authorization.`
  - `[02:11:32 INF] Start processing HTTP request POST https://mint22.kimball.home:5443/connect/token`
  - `[02:11:32 INF] Received HTTP response headers after 275.4956ms - 200`
  - `[02:11:34 INF] Add-account IPC call completed successfully.`
  - `[02:11:34 INF] RefreshAccounts: received 1 context(s) from SyncService.`
- Browser login page was reached and the Add Account flow succeeded end-to-end on this machine.
- Remaining limitation: the tray logs do not emit the full raw browser authorize URL with dynamic `state` and `code_challenge`, so the exact one-time URL string was not captured verbatim in logs.

#### Code/docs updates applied

- SyncTray Add Account default URL updated to `https://mint22.kimball.home:5443/` in `src/Clients/DotNetCloud.Client.SyncTray/ViewModels/SettingsViewModel.cs`.
- Added regression test asserting the new default endpoint in `tests/DotNetCloud.Client.SyncTray.Tests/ViewModels/SettingsViewModelTests.cs`.
- Updated related desktop IPC sample URL in `tests/DotNetCloud.Client.SyncTray.Tests/Ipc/IpcClientTests.cs`.
- Updated desktop verification walkthrough examples/checks from `:15443` to `mint22.kimball.home:5443` in `docs/clients/desktop/TRAYSYNC_VERIFICATION_WALKTHROUGH.md`.

#### Validation

- Full SyncTray test project passed:
  - `dotnet test tests/DotNetCloud.Client.SyncTray.Tests/DotNetCloud.Client.SyncTray.Tests.csproj`
  - Result: 84 passed / 0 failed / 0 skipped.
- Focused checks also passed during edit loop:
  - `tests/DotNetCloud.Client.SyncTray.Tests/ViewModels/SettingsViewModelTests.cs`
  - `tests/DotNetCloud.Client.SyncTray.Tests/Ipc/IpcClientTests.cs`
  - Result: 19 passed / 0 failed.

#### Remaining stale `:15443` source status

- **Desktop SyncTray add-account default source:** fixed.
- **Desktop verification walkthrough examples:** fixed.
- **Interactive tray/browser full pass on this run:** completed successfully on `mint-dnc-client` using `https://mint22.kimball.home:5443`.

---

### Phase 3.1: Architecture And Contracts — COMPLETE (2026-03-24)

**Target machine:** mint22

All shared contracts for Contacts, Calendar, and Notes implemented in `DotNetCloud.Core`:

**DTOs (src/Core/DotNetCloud.Core/DTOs/):**

- `ContactDtos.cs` — ContactDto, ContactType, ContactEmailDto, ContactPhoneDto, ContactAddressDto, ContactGroupDto, CreateContactDto, UpdateContactDto
- `CalendarDtos.cs` — CalendarDto, CalendarEventDto, CalendarEventStatus, EventAttendeeDto, AttendeeRole, AttendeeStatus, EventReminderDto, ReminderMethod, CreateCalendarDto, UpdateCalendarDto, CreateCalendarEventDto, UpdateCalendarEventDto, EventRsvpDto
- `NoteDtos.cs` — NoteDto, NoteContentFormat, NoteLinkDto, NoteLinkType, NoteFolderDto, NoteVersionDto, CreateNoteDto, UpdateNoteDto, CreateNoteFolderDto, UpdateNoteFolderDto

**Events (src/Core/DotNetCloud.Core/Events/):**

- `ContactEvents.cs` — ContactCreatedEvent, ContactUpdatedEvent, ContactDeletedEvent
- `CalendarEvents.cs` — CalendarEventCreatedEvent, CalendarEventUpdatedEvent, CalendarEventDeletedEvent, CalendarEventRsvpEvent, CalendarReminderTriggeredEvent
- `NoteEvents.cs` — NoteCreatedEvent, NoteUpdatedEvent, NoteDeletedEvent

**Capabilities (src/Core/DotNetCloud.Core/Capabilities/):**

- `IContactDirectory.cs` — Public tier, read-only contact lookup + search
- `ICalendarDirectory.cs` — Public tier, event summary + upcoming events query
- `INoteDirectory.cs` — Public tier, note title lookup + search

**Error Codes (src/Core/DotNetCloud.Core/Errors/ErrorCodes.cs):**

- CONTACT*\* (6 codes), CALENDAR*\_ (8 codes), NOTE\_\_ (6 codes)

**Tests:** 197/197 Core tests pass.

### Phase 3.2: Contacts Module — COMPLETE (2026-03-24)

**Target machine:** mint22

Full Contacts module implemented following 3-tier pattern (Main/Data/Host):

**Main Project (src/Modules/Contacts/DotNetCloud.Modules.Contacts/):**

- `ContactsModule.cs` — IModuleLifecycle with Init/Start/Stop
- `ContactsModuleManifest.cs` — Declares capabilities and events
- 8 entity models: Contact, ContactEmail, ContactPhone, ContactAddress, ContactCustomField, ContactGroup, ContactGroupMember, ContactShare
- 4 service interfaces: IContactService, IContactGroupService, IContactShareService, IVCardService
- Event handlers: ContactCreatedEventHandler

**Data Project (src/Modules/Contacts/DotNetCloud.Modules.Contacts.Data/):**

- `ContactsDbContext.cs` — 8 DbSets with full EF configurations
- 4 service implementations: ContactService, ContactGroupService, ContactShareService, VCardService (vCard 3.0 / RFC 2426)
- `ContactsServiceRegistration.cs` — DI registration extension

**Host Project (src/Modules/Contacts/DotNetCloud.Modules.Contacts.Host/):**

- `ContactsController.cs` — REST API at api/v1/contacts (full CRUD, groups, sharing, vCard import/export)
- `CardDavController.cs` — CardDAV endpoints (PROPFIND, REPORT, well-known redirect, OPTIONS with DAV headers)
- `ContactsGrpcService.cs` — gRPC service with Create/Get/List/Update/Delete/ExportVCard/ImportVCards
- `ContactsLifecycleService.cs`, `ContactsHealthCheck.cs`, `InProcessEventBus.cs`
- `contacts_service.proto` — Proto3 definitions

**Tests:** 32/32 pass (ContactServiceTests: 14, ContactGroupServiceTests: 8, VCardServiceTests: 6, ContactsModuleTests: 5). Solution builds with 0 warnings, 0 errors (excluding pre-existing Android SDK / ExampleModule issues).

---

## Archived: WS-4 API Verification — ROPC Attempt + Integration Tests (20260325)

### Phase 1: Password Grant (ROPC) — Failed at Runtime

**Commit:** `8255368`

Added ROPC password grant flow to OpenIddict:

- `AuthServiceExtensions.cs`: `AllowPasswordFlow()`
- `OpenIddictEndpointsExtensions.cs`: ~60-line password grant handler
- `OidcClientSeeder.cs`: Added `Permissions.GrantTypes.Password` to desktop + mobile clients
- Also fixed: `NotificationEventSubscriber` DI scope bug (20 test failures), rate limiting assertion

**Result:** Deployed to mint22, but OpenIddict returned `unsupported_grant_type`. Discovery document at `/.well-known/openid-configuration` did not list `password` in `grant_types_supported`. Root cause unknown — OpenIddict 7.2.0 may have undocumented requirements.

### Phase 2: Integration Tests — Succeeded

**Commit:** `8f5c37d`

Pivoted to `WebApplicationFactory<Program>` in-process integration tests:

- Enhanced `DotNetCloudWebApplicationFactory` with `x-test-user-roles` header, `AddRoleClaims()`, `CreateAdminApiClient()`
- Added 36 new tests: UserManagement (10), Admin (9), Notifications (7), Devices (4), MFA (6)
- Removed all broken ROPC code from 3 files
- Total CI: 2828 tests pass, 0 failures

---

## Archived: WS-4 Integration Tests + Phase B API Completion (20260328)

**What was done (mint22):**

1. **WS-4 Live Verification Phase A** — 39 browser-driven tests passed (TC-1.1–1.39), covering file/folder ops, chunked upload, versioning, sharing, quotas, Collabora, preview, tags, comments.

2. **WS-4 Phase B — API & Protocol Tests** — All automated API tests passed:
   - TC-1.27: WOPI CheckFileInfo — HTTP 200, correct metadata
   - TC-1.40–1.42: Sync endpoints (changes, reconcile, tree) — all HTTP 200
   - TC-1.44–1.45: Range requests / video seek — HTTP 206, hash match on reconstruction

3. **WS-4 Phase D — Security & Observability** — All Copilot-driven tests passed:
   - TC-1.58–1.59: Module lifecycle (in-process, supervisor clean start/stop)
   - TC-1.62–1.63: Path traversal rejected (create + rename validation)
   - TC-1.64: Quota exceed — no crash
   - TC-1.65–1.66: Rate limiting — HTTP 429 + Retry-After

4. **Token acquisition automated** — `scripts/get-phase-b-tokens.sh` (bash OAuth2 PKCE flow)
5. **OIDC client fix** — Added `Permissions.Scopes.Email` to both desktop + mobile clients in `OidcClientSeeder.cs`

**Total WS-4 score: 50 of 66 passed** — remaining: 12 sync client (Phase C), 1 i18n, 2 blocked (SQL Server, telemetry)

---

## Archived: WS-4 Phase C — Windows Sync Client Tests (20260328)

**Target machine:** `Windows11-TestDNC`

**What was tested:** Phase C sync client end-to-end tests using SyncTray on Windows.

**Results (8 PASS, 2 DEFERRED, 1 SKIP):**

| Test ID | Test Name                 | Result   | Notes                                                                                                                                 |
| ------- | ------------------------- | -------- | ------------------------------------------------------------------------------------------------------------------------------------- |
| TC-1.46 | FSW debounce              | [OK] PASS  | 20 FSW events from 10 rapid saves coalesced into 1 sync pass (500ms debounce timer added in 0.27.7)                                   |
| TC-1.47 | Launch SyncTray Windows   | [OK] PASS  | Tray icon visible, single-instance lock active, menu responsive                                                                       |
| TC-1.49 | OAuth2 account add        | [OK] PASS  | OAuth2 PKCE flow completes, account connected, green icon                                                                             |
| TC-1.50 | Server → local sync       | [OK] PASS  | NotificationsController.cs downloaded via chunk 304 fallback (fixed in 0.27.3)                                                        |
| TC-1.51 | Local → server sync       | [OK] PASS  | File created locally, FSW detected, uploaded in 92ms, server acknowledged                                                             |
| TC-1.52 | Conflict copy             | DEFERRED | Server PUT + local edit race didn't trigger conflict — sync engine uploads local version as new version. Needs manual two-client test |
| TC-1.53 | Offline queue + reconnect | DEFERRED | VM environment — cannot disable network adapter                                                                                       |
| TC-1.54 | 100MB+ file upload        | [OK] PASS  | 105MB file uploaded via chunked transfer in 13.9s, parallel chunk uploads confirmed                                                   |
| TC-1.55 | Status indicators         | [OK] PASS  | Idle/syncing states observed in logs and tray icon color changes                                                                      |
| TC-1.56 | Selective sync exclusion  | [OK] PASS  | `.syncignore` rule `test/` prevented server file `test/excluded.txt` from syncing locally. Hot-reload fix added in 0.27.8             |
| TC-1.57 | Multi-account sync        | SKIP     | Environment-gated — only one account/server available                                                                                 |

**Code fixes made during testing:**

- 0.27.3: Chunk 304 fallback fix for server→local sync
- 0.27.7: 500ms FSW debounce timer
- 0.27.8: .syncignore hot-reload fix
- SyncStreamListener added for real-time sync events
- SettingsViewModel enhanced with folder browser

---

## Archived: WS-4 Phase C — Linux Sync Client Tests COMPLETE (2026-03-29)

**Target machine:** `mint-dnc-client`
**Status:** COMPLETED
**Context:** WS-4 Live Verification — Phase C Sync Client Tests (Linux)
**Summary:** 10 PASS, 0 FAIL, 1 SKIP (TC-1.57 multi-account — environment-gated). Linux fills the 2 gaps deferred on Windows (TC-1.52 conflict, TC-1.53 offline).

### Results Table (Linux)

| Test ID | Test Name                 | Result | Notes                                                                                                                                                                                                                      |
| ------- | ------------------------- | ------ | -------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| TC-1.46 | FSW debounce              | PASS   | 10 rapid saves → 1 sync cycle. FSW debouncer coalesced all events correctly.                                                                                                                                               |
| TC-1.48 | Launch SyncTray Linux     | PASS   | Launched via `dotnet run`, tray icon visible (green), single-instance lock held. 16 menu items initialized.                                                                                                                |
| TC-1.49 | OAuth2 account add        | PASS   | OAuth2 PKCE flow completed. Browser opened, login succeeded, account connected, sync context created. Initial sync pulled 25 remote changes.                                                                               |
| TC-1.50 | Server → local sync       | PASS   | File uploaded to server via API appeared in local sync folder after next sync cycle (55 bytes, correct content).                                                                                                           |
| TC-1.51 | Local → server sync       | PASS   | Local file `test-local-to-server-linux.txt` uploaded to server (NodeId `a30f3e29`, 55 bytes, 95ms). Visible in server API listing.                                                                                         |
| TC-1.52 | Conflict copy             | PASS   | Concurrent local+server edit → conflict detected. Local copy saved as `conflict-test (conflict - benk - 2026-03-29).txt`. Both versions preserved.                                                                         |
| TC-1.53 | Offline queue + reconnect | PASS   | iptables REJECT blocked mint22:5443. 3 files created while offline. After unblock, all 3 uploaded automatically (LocalQueued=3, LocalApplied=3). No manual intervention.                                                   |
| TC-1.54 | 100MB+ file upload        | PASS   | 105MB file uploaded via chunked transfer (110100480 bytes, ~10.7s on LAN). Note: initial FSW-triggered scan caught file mid-write at 11MB; full file uploaded after touch triggered hash mismatch detection.               |
| TC-1.55 | Status indicators         | PASS   | Green=idle, Blue=syncing (during 50MB upload), Yellow/Orange=conflict (during TC-1.52 conflict creation), Red=error (iptables block). All four states confirmed visually by moderator.                                     |
| TC-1.56 | Selective sync exclusion  | PASS   | `.syncignore` with `ExcludedFolder/` prevented local→server upload of excluded folder. Server→local download of content placed on server in ExcludedFolder was not filtered (known limitation — matches Windows behavior). |
| TC-1.57 | Multi-account sync        | SKIP   | Environment-gated: SyncTray UI enforces single-account (CanAddAccount=false when account exists). Backend ISyncContextManager supports multi-account but UI not yet enabled.                                               |

### Code changes made during Linux testing:

- `FileStillGrowingException` — new exception type for file stability detection
- `SyncEngine.WaitForFileStabilityAsync()` — pre-upload stability check (1s delay, size comparison)
- `SyncEngine` catch handler for `FileStillGrowingException` — defers upload without consuming retry budget
- `SyncEngineTests` — unit tests covering stability check scenarios

---

## Archived: Files Module Bearer Auth — All JwtBearer Debugging Attempts (2026-06-21/22)

All attempts to fix JWT Bearer validation on the Files module host via local key-loading + JwtBearer. None resolved the 401 `invalid_token` error. Ultimately replaced by the token introspection architecture.

### Attempt 1: JwtBearer with single signing key (commit `2d0de3b2`)

- Added JWT Bearer auth + policy scheme with `Microsoft.AspNetCore.Authentication.JwtBearer`
- Used `IssuerSigningKey` (singular) — only first key
- **Result:** 401 on valid tokens if key rotation created a newer key

### Attempt 2: OpenIddict Validation (commits `b45b1691`, `e2896d99`)

- Replaced JwtBearer with `OpenIddict.Validation.AspNetCore` + `UseLocalServer` + `UseSystemNetHttp`
- Process-isolated module host couldn't reach `cloud.dotnetcloud.net` for OIDC discovery
- **Result:** All tokens rejected

### Attempt 3: JwtBearer + ValidateIssuerSigningKey=false (commit `d6bb6fce`)

- Re-added JwtBearer with `IssuerSigningKeys` (plural) + `ValidateIssuerSigningKey = false`
- `RsaSecurityKey.KeyId` auto-generated from PEM doesn't match OpenIddict's JWT `kid`
- **Result:** Still 401 — `JsonWebTokenHandler` can't find key by kid match

### Attempt 4: Deterministic RsaSecurityKey.KeyId (commit `c1025e75`)

- `SetDeterministicKeyId(key)` using `RsaSecurityKey.Parameters.Modulus`
- Used `RsaSecurityKey.Parameters` which may not be populated at runtime
- **Result:** Still 401 — silently failed, KeyIds didn't match

### Attempt 5: ComputeRsaKeyId + IssuerSigningKeyResolver (commit `80285e5f`)

- `ComputeRsaKeyId(rsa)` using `RSA.ExportParameters(false)` — more reliable
- `IssuerSigningKeyResolver` returns ALL keys regardless of kid
- **Result:** Still 401 — even trying all keys, signature verification fails

### Diagnostics: Key-loading logging (commit `b9bfd195`)

- Added verbose logging to confirm keys are loading
- Confirmed: `DOTNETCLOUD_DATA_DIR=/var/lib/dotnetcloud`, `Loaded 1 signing key(s)`
- Keys ARE accessible — not a permissions issue

### Root cause conclusion

After 5 deploy attempts with different JwtBearer configurations all returning `invalid_token`, and confirming keys load correctly, the conclusion is that JwtBearer in a process-isolated module host cannot reliably validate OpenIddict tokens. The root cause is likely a mismatch in token serialization, algorithm negotiation, or header format between OpenIddict's `JsonWebTokenHandler` and JwtBearer's handler that cannot be resolved through configuration alone.

### Solution: Token Introspection Architecture (commits pending)

Replaced all JwtBearer local-key-validation with OAuth2-standard token introspection:

- Files.Host calls Core.Server's `TokenIntrospection` gRPC service to validate tokens
- Core.Server validates via OpenIddict (has signing keys in DI)
- No key sharing, no kid matching, no RSA concerns
- See current `CLIENT_SERVER_MEDIATION_HANDOFF.md` Active Handoff for deploy instructions

---

## Archived: Token Introspection Architecture Deploy (2026-06-22)

**Status:** [OK] DEPLOYED — Token introspection architecture (commit `65bfdac1`)

### What changed (architectural)

Replaced the broken JwtBearer local-key-validation on Files.Host with OAuth2-standard **token introspection**:

```
Client ──JWT──▶ Core.Server (YARP) ──JWT──▶ Files.Host
                      ▲                        │
                      │   gRPC introspection    │
                      └────────────────────────┘
```

**Before:** Files.Host loaded PEM signing keys and tried to validate JWT signatures locally. This never worked — 4 different JwtBearer configurations (kid matching, deterministic KeyId, IssuerSigningKeyResolver, ValidateIssuerSigningKey=false) all returned `invalid_token`.

**After:** Files.Host extracts the Bearer token, calls Core.Server's new `TokenIntrospection` gRPC service over the existing inter-module channel, gets back validated claims. No key sharing. No kid matching. No RSA concerns.

### New files (8)

- `src/Core/DotNetCloud.Core.Grpc/Protos/token_introspection.proto` — gRPC contract
- `src/Core/DotNetCloud.Core.Server/Grpc/Services/TokenIntrospectionServiceImpl.cs` — validates tokens via OpenIddict signing keys
- `src/Core/DotNetCloud.Core.Auth/Introspection/ITokenIntrospectionClient.cs` — interface
- `src/Core/DotNetCloud.Core.Auth/Introspection/TokenIntrospectionClient.cs` — gRPC client
- `src/Core/DotNetCloud.Core.Auth/Introspection/IntrospectionAuthenticationHandler.cs` — ASP.NET Core auth handler
- `src/Core/DotNetCloud.Core.Auth/Introspection/IntrospectionAuthenticationOptions.cs` — options (1-min cache, module ID, audience)
- `src/Core/DotNetCloud.Core.Auth/Introspection/IntrospectionAuthenticationExtensions.cs` — `.AddIntrospection()` extension
- `src/Core/DotNetCloud.Core.Auth/Introspection/IntrospectionServiceCollectionExtensions.cs` — DI registration
- `src/Core/DotNetCloud.Core.Auth/Introspection/IntrospectionResult.cs` — DTO

### Modified files (6)

- `src/Core/DotNetCloud.Core.Auth/DotNetCloud.Core.Auth.csproj` — added `Grpc.Net.Client` + `Grpc.Tools` packages
- `src/Core/DotNetCloud.Core.Grpc/DotNetCloud.Core.Grpc.csproj` — added proto
- `src/Core/DotNetCloud.Core.Server/Extensions/SupervisorServiceExtensions.cs` — register introspection gRPC service + client DI
- `src/Modules/Files/DotNetCloud.Modules.Files.Host/Program.cs` — **removed JwtBearer + key-loading**, replaced with introspection handler
- `src/Modules/Files/DotNetCloud.Modules.Files.Data/Services/AdminSharedFolderService.cs` — fallback to `IGroupDirectory` when `_coreDb` is null (fixes 2 tests)
- `src/Modules/Search/DotNetCloud.Modules.Search/Services/SqlServerSearchProvider.cs` — handle in-memory DB transactions (fixes 103 tests)
- `src/Clients/DotNetCloud.Client.SyncTray/Startup/DesktopStartupManager.cs` — injectable system desktop dir (fixes 1 test)
- `src/Modules/Music/DotNetCloud.Modules.Music.Host/Controllers/MusicController.cs` — unique temp filenames (fixes 1 flaky test)

### New tests (20)

- `tests/DotNetCloud.Core.Auth.Tests/Introspection/IntrospectionAuthenticationHandlerTests.cs` — **12 tests**: valid/invalid token, cache hit/miss, pass-through, challenge 401, forbidden 403, module ID forwarding, transport errors not cached
- `tests/DotNetCloud.Client.Core.Tests/Sync/SyncStreamListenerTests.cs` — **8 tests**: Bearer header, no-token, 401 triggers refresh, refresh fails disables SSE, SSE event parsing, non-sync events ignored, connection lifecycle

### Security hardening

- `TokenIntrospectionServiceImpl` rejects requests when gRPC auth interceptor didn't set ModuleId (defense in depth)
- Introspection handler caches results by SHA256(token), TTL = 1 minute
- Transport errors NOT cached (retried on next request)
- `WWW-Authenticate: Bearer error="invalid_token"` on challenge
- Audience validation: module host passes `required_audience`, service verifies JWT contains it

### Test results (all suites, zero failures)

| Suite                     | Count      |
| ------------------------- | ---------- |
| Files                     | 734/734 [OK] |
| Auth (incl. 12 new)       | 85/85 [OK]   |
| Core.Server               | 575/575 [OK] |
| Search                    | 664/664 [OK] |
| Client.Core (incl. 8 new) | 264/264 [OK] |
| SyncTray                  | 106/106 [OK] |
| Music                     | 379/379 [OK] |

### Deploy results (on `cloud.kimball.home`, 2026-06-22 03:35 UTC)

```bash
git checkout fix/files-module-bearer-auth && git pull  # 65bfdac1
sudo ./scripts/deploy.sh --force
```

- [OK] Build: 252.5s, all targets succeeded
- [OK] Publish: Core.Server (4.8s), 14/14 module hosts
- [OK] Health: 200
- [OK] Files module: running on port 50393
- ⚠️ No introspection logs yet — expected: `TokenIntrospectionServiceImpl` is lazily instantiated on first gRPC call. Introspection pipeline is dormant until a client sends a Bearer token.

### Verify (on `cloud.kimball.home`)

- Files API (no auth): 401 [OK] (expected)
- Core.Server log `TokenIntrospectionService: loaded N signing key(s)` — will appear on first introspection gRPC call
- Files module log `TokenIntrospectionClient: connected` — will appear on first introspection gRPC call

### Then (on `mint-OptiPlex-7010`)

```bash
git pull
dotnet run --project src/Clients/DotNetCloud.Client.SyncTray/DotNetCloud.Client.SyncTray.csproj
```

Expected: `"SSE stream connected."`

### Known remaining work (future)

- SignalR push for cache invalidation (revoked tokens accepted for up to 1 min)
- Other module hosts (Music, Chat, etc.) should adopt introspection pattern
- Scope filtering per module's declared capabilities (currently returns all token scopes)

**Client version:** 0.3.9-alpha
**Server build:** 0.3.12

---

## 2026-06-22: Token introspection deployed, 307 redirect found (commit `2ad939c7`)

### Summary

Token introspection auth (`65bfdac1`) was deployed to `cloud.kimball.home`. Client SyncTray on `mint-OptiPlex-7010` tested — token refresh succeeded but Files module endpoints returned 401.

### Investigation

- `journalctl -u dotnetcloud.service` confirmed new code deployed: `IntrospectionAuthenticationHandler` was invoked (not JwtBearer)
- But gRPC introspection call to Core.Server failed: `"Bad gRPC response. HTTP status code: 307"`
- Root cause: Core.Server's `UseHttpsRedirection` middleware was intercepting internal gRPC calls on port 50100
- The existing `UseWhen` check on `Content-Type: application/grpc` did not prevent the redirect
- Fixed in commit `435a03da`: `MapWhen` branch for gRPC requests placed before HTTPS redirect

### Deploy results (on `cloud.kimball.home`)

- [OK] Build: 252.5s, 15/15 targets succeeded
- [OK] 14/14 module hosts published
- [OK] Health: 200, Files module running on port 50393
- ❌ gRPC introspection calls returned HTTP 307 (redirect) — fixed in `435a03da`

**Client version:** 0.3.9-alpha
**Server build:** 0.3.12

---

## Archived: gRPC 307 redirect fix (2026-06-22)

**Status:** [fix] FIX PUSHED — gRPC introspection 307 redirect fixed (commit `435a03da`), ready for deploy

**Root cause found (on `cloud.kimball.home`, `mint-OptiPlex-7010`):**

- Introspection code deployed and running (confirmed via `journalctl`)
- Files.Host's `IntrospectionAuthenticationHandler` correctly invoked for Bearer tokens
- gRPC call to Core.Server's `TokenIntrospectionServiceImpl` failing with: `Status(StatusCode="Unknown", Detail="Bad gRPC response. HTTP status code: 307")`
- Core.Server's `UseHttpsRedirection` middleware was intercepting internal gRPC calls on port 50100 despite `UseWhen` content-type check

**Fix (commit `435a03da`):**

- Added `MapWhen` branch before HTTPS redirect that routes gRPC requests (`Content-Type: application/grpc`) to a dedicated pipeline
- gRPC branch maps `MapModuleGrpcServices()` directly, bypassing all HTTP-specific middleware
- 1 file changed (`Program.cs`), 7 insertions
- All 575 Core.Server tests pass

**Next (on `cloud.kimball.home`):**

```bash
git checkout fix/files-module-bearer-auth && git pull
sudo ./scripts/deploy.sh --force
```

**Verify (on `mint-OptiPlex-7010`):**

```bash
dotnet run --project src/Clients/DotNetCloud.Client.SyncTray/DotNetCloud.Client.SyncTray.csproj
```

Expected: `"SSE stream connected."`

**Client version:** 0.3.9-alpha
**Server build:** 0.3.12

---

## Archived: Duplicate UseHttpsRedirection Fix — Deployed (2026-06-22)

**Target:** `cloud.kimball.home` (production)
**Commit:** `806d0716`
**Status:** DEPLOYED — but client test shows 401 persists (see next handoff)

**Root cause of 401 on Files module (2026-06-22):**

`UseDotNetCloudMiddleware()` in `ServiceDefaultsExtensions.cs` unconditionally added `UseHttpsRedirection()` for non-dev environments. This ran BEFORE the `MapWhen` gRPC branch in `ConfigurePipeline`, causing all gRPC introspection calls (`TokenIntrospectionClient` from module hosts) to receive HTTP 307 redirects. The gRPC client interpreted 307 as "Bad gRPC response", resulting in "Introspection service unavailable" and 401.

**Fix:** Removed `UseHttpsRedirection()` from `UseDotNetCloudMiddleware()`. `ConfigurePipeline` already handles HTTPS redirect correctly with gRPC exclusion via `UseWhen`.

**Deploy results (on `cloud.kimball.home`):**
- Full deploy, 15/15 targets succeeded, 308s elapsed
- Health: Healthy
- Zero introspection 307 errors since deploy


---

## Archived: gRPC Introspection Auth — Triple Fix (2026-06-22)

**Commits:** `806d0716` → `13838258` → `4d00ddc7` (branch `fix/files-module-bearer-auth`)

**Problem:** SyncTray client getting 401 on `/api/v1/files/sync/*` endpoints.

**Root causes found and fixed (three layers):**

1. **HTTP 307 redirect (`806d0716`):** `UseDotNetCloudMiddleware()` unconditionally added `UseHttpsRedirection()`, running BEFORE the `MapWhen` gRPC branch. Removed duplicate redirect.

2. **Missing module-id header (`13838258`):** `TokenIntrospectionClient` sent module ID in request body (`CallerModuleId`) but `AuthenticationInterceptor` reads it from gRPC metadata headers. Added `Metadata` header with `module-id`.

3. **UserId cannot be empty (`4d00ddc7`):** `CallerContextInterceptor` defaulted to `CallerType.Module` which requires non-empty userId. Module-to-core calls (introspection) have no user. Default to `CallerType.System` when no `caller-user-id` header.

**Deploy results:** 15/15 targets, health Healthy, all three errors resolved.


---

## Archived: JWE Encryption Key Fix (2026-06-22)

**Commit:** `0df90c38`

**Problem:** `SecurityTokenMalformedException: IDX12709: CanReadToken() returned false. JWT is not well formed.`

**Root cause:** `TokenIntrospectionServiceImpl` only loaded signing keys but OpenIddict encrypts access tokens (JWE format). The introspection service couldn't decrypt the token before validating it.

**Fix:** Added `TokenDecryptionKeyResolver` to `TokenValidationParameters`, loading encryption keys from the shared `oidc-keys` directory alongside signing keys.

**Deploy results:** 15/15 targets, health Healthy, encryption keys loaded, no more malformed token errors.


---

## Archived: Reference Token → JWE Format Fix (2026-06-22)

**Commit:** `49880eb2`

**Problem:** `SecurityTokenMalformedException: IDX12709: CanReadToken() returned false. JWT is not well formed.`

**Root cause:** `DisableAccessTokenEncryption()` without Data Protection caused OpenIddict to issue opaque reference tokens instead of JWTs. `JwtSecurityTokenHandler` cannot read reference tokens.

**Fix:** Removed `DisableAccessTokenEncryption()`. Tokens are now JWE (encrypted JWTs). The `TokenDecryptionKeyResolver` (loaded in `0df90c38`) decrypts them for introspection. Client unaffected — it treats the access_token as an opaque string.

**Deploy results:** 15/15 targets, health Healthy, encryption keys loaded.


---

## Archived: Binary verified current, client retest never reached server (2026-06-22)

**Finding:** Binary verified at commit `49880eb2` (hashes match, `DisableAccessTokenEncryption` absent). Server healthy and reachable at `https://cloud.dotnetcloud.net/health`. But ZERO client API requests (`/api/v1/files/sync/*`) and ZERO token requests (`/connect/token`) in server logs since the 20:29 CDT restart. The client's reported retest at 20:35 CDT never reached this server.

---

## Archived: 401 investigation — 5 server fixes + YARP header doubling root cause (2026-06-23)

**Original target:** cloud.kimball.home (server), mint-OptiPlex-7010 (client)

Full handoff content from commit `93ea47a5` — documented the 5-fix chain (307 redirect, module-id header, CallerContext, encryption keys, JWE enabled) and 5 client retests all returning 401. Investigation continued in subsequent handoffs.

---

## Archived: YARP Authorization header doubling — client verification complete (2026-06-23)

**Fixes deployed (all on `cloud.kimball.home`):**

| # | Commit | Fix |
|---|--------|-----|
| 1 | `806d0716` | Remove duplicate `UseHttpsRedirection()` |
| 2 | `13838258` | Add `module-id` gRPC metadata header |
| 3 | `4d00ddc7` | `CallerContextInterceptor` default to `System` caller |
| 4 | `0df90c38` | Load encryption keys for JWE token introspection |
| 5 | `49880eb2` | Enable JWE encryption |
| 6 | `ad95c0ca` | Fix YARP Authorization header doubling (root cause) |

**Client verification (mint-OptiPlex-7010):**
- ✅ OAuth login succeeded — new token acquired, `IsExpired=False`
- ✅ Files API tree endpoint: HTTP 200 (not 401)
- ✅ Files API device-cursor endpoint: HTTP 404 (expected — new account, device not yet registered)
- ✅ Downloads working: `Test.docx` and `Blue Chicken Eggs.docx` synced down
- ✅ Partial upload test: small files got 502 (separate chunk upload issue, not auth-related)
- ✅ Large file upload: `BenWizard01.png` (2.9MB) uploaded successfully via chunked transfer
- ✅ Auth fix confirmed working — the 401 is resolved

**New finding:** Chunk upload `PUT` requests to Files module intermittently return 502 Bad Gateway. Small files (`.syncignore` 23B, `TestFile.txt` 81B) consistently fail; some chunks of larger files also hit 502. To be investigated separately — not related to the auth fix.


---

## Archived: YARP 502 — stale HTTP/2 connections (2026-06-23)

**Commits:** `88b951a3` (branch `perf/synctray-scan-and-transfer-speedups`)

**Problem:** Chunk upload PUT requests to Files module intermittently returned 502 Bad Gateway.

**Root cause:** `SocketsHttpHandler` in `MapModuleApiProxies` had no `PooledConnectionLifetime` — HTTP/2 connections went stale on the backend while YARP held them as valid.

**Server fix (88b951a3):** Added `PooledConnectionLifetime=2min`, `PooledConnectionIdleTimeout=30s`, `ConnectTimeout=10s` to SocketsHttpHandler in Program.cs.

**Client fix (88b951a3):** `ChunkUploadMaxRetries` 3→6, new 502-specific catch block with longer backoff (`4^(n-1)`), 502 excluded from generic 5xx handler. Also added 404-on-resume cleanup for stale sessions.

**Verification (Windows11-TestDNC, 2026-06-23):**
- ✅ Server deployed, 19/19 modules Healthy
- ✅ Zero 502 errors during large file upload (51 chunks, ~200 MB uploaded in one pass)
- ❌ NEW ISSUE: CompleteUpload returns 409 and file node not created in parent folder — see Active Handoff


---

## Archived: Sync Architecture Flow Review — Rename Sync + Conflict UX + Full-Sync Progress (2026-06-26)

**Target:** Windows11-TestDNC (client verification)

**Result:** ⏳ Pending Windows 11 client test.

**Changes implemented (all client-side, branch `perf/synctray-scan-and-transfer-speedups`):**

1. **Explicit rename/move sync** — Receiver side: `TryHandleRemoteRenameAsync` detects when server tree path differs from local tracked path and renames locally instead of re-downloading. Sender side: `ScanLocalDirectoryAsync` detects local renames by content-hash match and calls server `RenameAsync` + `MoveAsync` instead of delete+create.

2. **Batch conflict resolve** — "Resolve All" button in Conflicts tab, plumbed through `ILocalStateDb.BatchResolveConflictsAsync` → `ISyncContextManager.BatchResolveConflictsAsync` → `SettingsViewModel.BatchResolveCommand`. All unresolved conflicts resolved with `"keep-server"` strategy in one click.

3. **Full-sync progress reporting** — `SyncEngine` tracks `_isFullSync` flag during cursor recovery (set when no local/server cursor). `SyncStatus` extended with `IsFullSync`, `FullSyncTotalItems`, `FullSyncCompletedItems`, `FullSyncPhaseLabel`. Progress bar + phase label shown in `SyncProgressWindow` during full re-sync.

4. **Sync flow reference documentation** — Created `docs/development/SYNC_FLOW_REFERENCE.md` with sequence diagrams, case-by-case analysis of all 13 sync cases, soft-delete lifecycle explanation, and verification matrix.

**Files changed:**
- `src/Clients/DotNetCloud.Client.Core/Sync/SyncEngine.cs` — rename detection, full-sync tracking
- `src/Clients/DotNetCloud.Client.Core/Sync/SyncStatus.cs` — progress fields
- `src/Clients/DotNetCloud.Client.Core/Sync/SyncContextManager.cs` — batch resolve
- `src/Clients/DotNetCloud.Client.Core/Sync/ISyncContextManager.cs` — batch resolve interface
- `src/Clients/DotNetCloud.Client.Core/LocalState/ILocalStateDb.cs` — batch resolve interface
- `src/Clients/DotNetCloud.Client.Core/LocalState/LocalStateDb.cs` — batch resolve SQL
- `src/Clients/DotNetCloud.Client.SyncTray/ViewModels/SettingsViewModel.cs` — batch resolve command
- `src/Clients/DotNetCloud.Client.SyncTray/ViewModels/SyncProgressViewModel.cs` — full-sync UI state
- `src/Clients/DotNetCloud.Client.SyncTray/Views/SettingsWindow.axaml` — Resolve All button
- `src/Clients/DotNetCloud.Client.SyncTray/Views/SyncProgressWindow.axaml` — progress bar
- `docs/development/SYNC_FLOW_REFERENCE.md` — new sync flow documentation

**Build & test results:**
- `dotnet build` — 0 errors
- `DotNetCloud.Client.Core.Tests` — 264 passed
- `DotNetCloud.Modules.Files.Tests` — 734 passed
- `DotNetCloud.Client.SyncTray.Tests` — 106 passed

---

## Archived: gRPC Streaming Upload — Full Auth + CompleteUpload Fix (2026-06-25)

**Target:** cloud.kimball.home (server fixes) → Windows11-TestDNC (client verification)

**Result:** ✅ gRPC upload fully functional for both new files and existing file updates.

**Summary of server-side fixes:**

1. **GetUserIdFromContext fix** (commit `1c1cf088`): Replaced `ReadJwtToken()` with `httpContext.User.FindFirst("sub")` — JWE tokens incompatible with `ReadJwtToken`.

2. **Downstream gRPC auth forwarding** (commit `96f4736a`): Forward Bearer token from incoming client gRPC context to Files module host's `InitiateUpload`/`UploadChunk`/`CompleteUpload` calls. Previously `UnsafeUseInsecureChannelCallCredentials = true` sent no credentials.

3. **CompleteUpload existing-file fix** (commit `99d5bb42`): `FilesGrpcService.CompleteUpload` now detects existing files by `Name`+`ParentId`+`OwnerId` collision and version-bumps instead of always creating a new `FileNode` (which violated unique index `uq_file_nodes_parent_name_active`).

**Debugging trail:**
- GRPC-DEBUG logging: confirmed `Authorization` header present, user authenticated
- GRPC-AUTH-DEBUG logging: confirmed `sub=587d777a-4793-4248-2184-08deb47250fa` claim present
- Root cause identified: downstream module gRPC rejects unauthenticated calls
- 32 client tests fixed (missing mock, retry count, route assertion, Linux guard)

---

## Archived: Sync Architecture TC5 Server Verification + TC4 Cursor Reset (2026-06-26)

**Target:** cloud.kimball.home (server verification) → relay back to Windows11-TestDNC for TC4 re-test.

**Result:** ✅ All TC5 CRUD operations confirmed server-side. Device cursor reset for TC4.

### Server Actions — Completed

**TC5a — Edit verified:** ✅
```
Server log: Upload completed: renamed-from-webui.txt (100 bytes) -> node 019f0599-2c8d-786e-b95a-464db9dc9fd1
```
File content grew from 60 B → 100 B. gRPC upload accepted by server.

**TC5b — Delete verified:** ✅
```
Server log: Node 019f0599-2c8d-786e-b95a-464db9dc9fd1 soft-deleted
Server log: Request finished HTTP/2 DELETE ... - 200
```
Web UI: `renamed-from-webui.txt` no longer in file listing. DELETE API returned 200.

**TC5c — Create verified:** ✅
```
Server log: Upload completed: crud-test-2.txt (72 bytes) -> node 019f05e4-a86b-74be-9acd-7bbd82dac181
```
Web UI: `crud-test-2.txt` (72 B, Jun 26) visible in file listing. gRPC upload successful.

**Device cursor reset:** ✅
Device WINDOWS11-DNC (`1bc2f91b-8cd0-4032-9535-085907afb5db`): cursor deleted from `[core].[SyncDeviceCursors]`.
Previous sequence=93, now 0 rows. Full re-sync will be forced on next connection.

**No server code changes needed.** All CRUD operations and API endpoints working correctly.

---

## Archived: TC4 Cursor Investigation — Root Cause Analysis (2026-06-26)

**Target:** cloud.kimball.home (server-side cursor investigation) → Windows11-TestDNC (TC4 re-test).

**Result:** ✅ Root cause identified — cursor was recreated by `AcknowledgeCursorAsync` during the full sync. Cursor re-deleted and confirmed.

### Server Actions — Completed

1. ✅ **Verified cursor deletion:** The cursor WAS correctly deleted the first time (`1bc2f91b-8cd0-4032-9535-085907afb5db`). The device ID `WINDOWS11-DNC` is the `DeviceName` column, not the `DeviceId` — the actual PK is the UUID.
2. ✅ **Cursor deleted again** and confirmed 0 rows in `[core].[SyncDeviceCursors]`.
3. ✅ **Root cause identified:** `AcknowledgeCursorAsync` recreates the cursor at the end of the full sync. This means the cursor will come back after the first full sync completes — which is by design for per-device tracking.

---

## Archived: TC4 Re-Test — Full Sync Mechanism Confirmed (2026-06-26)

**Target:** Windows11-TestDNC (final TC4 re-test).

**Result:** ✅ Full sync mechanism confirmed working via logs.

### Client Actions — Completed

**Test Case 4 — Full-sync progress (final re-test):** ✅ **Mechanism confirmed**

Steps taken:
1. Killed SyncTray ✓
2. Deleted local state DB `state.db`, `state.db-wal`, `state.db-shm` ✓
3. Restarted SyncTray ✓

**Log results:**
```
[15:14:06 INF] Full sync completed for context "019ef32e-dca2-7cb7-a531-a9683bbcaeb3".
[15:14:06 INF] Sync pass complete: DurationMs=1988, RemoteChanges=23, LocalQueued=0, LocalApplied=15.
```

Key confirmations:
- ✅ No "Recovered server-side cursor" — cursor was truly deleted
- ✅ `Full sync completed` logged — `_isFullSync = true` path exercised
- ✅ RemoteChanges=23 — full tree downloaded from server
- ✅ LocalApplied=15 — 15 files hydrated locally
- ✅ Follow-up pass clean: DurationMs=110, RemoteChanges=0
- ✅ Sync duration ~2s with ~24 small files

---

## Archived: Chat Module Bearer Token Auth & HTTP 500 Fix — Complete (2026-06-27)

**Target:** monolith → cloud.kimball.home (Chat auth overhaul + 500 debugging cycle)

**Result:** ✅ Chat tab working on Android (HTTP 200). Three server-side fixes deployed.

### Cycle Summary

1. **Chat bearer token auth deployed** — Added policy scheme + introspection to Chat module (mirrors Files module pattern)
2. **HTTP 500 with empty body** — Android client got 500 with no response body
3. **`UseExceptionHandler()` gated behind `IsDevelopment`** — Chat vs Files comparison revealed Chat module had no exception handler in production
4. **`OpenIddict.Validation.AspNetCore` package conflict** — Present in Chat.csproj but NOT in Files.csproj; auto-registered auth handlers conflicted with custom introspection scheme
5. **`IRealtimeBroadcaster` unresolvable** — ChatController needed this DI service which was only registered in Core.Server (in-process), not in the process-isolated Chat module

### Fixes Applied

1. ✅ `OpenIddict.Validation.AspNetCore` removed from Chat.csproj
2. ✅ `UseExceptionHandler()` added for production (JSON error envelope)
3. ✅ `NullRealtimeBroadcasterService` created and registered (follows existing null-object pattern)

### Verification

- Android Chat tab: HTTP 200, channels list loads successfully
- All 14 modules healthy on `cloud.kimball.home`
- Binary timestamps confirmed fresh after each deploy

---

## Archived: Calendar Bearer Token Auth — Production Deploy (2026-06-30)

**Target:** cloud.kimball.home (server-side deploy of Calendar bearer token auth).

**Result:** ✅ Calendar module deployed with Bearer token introspection support. All changes on `feature/android-calendar-tab`.

**Commit:** `efc8f8f7` — "Fix Calendar module host auth: add Bearer token introspection support"

### Server Actions — cloud.kimball.home (Completed)

1. ✅ **Built:** `dotnet build src/Modules/Calendar/DotNetCloud.Modules.Calendar.Host/DotNetCloud.Modules.Calendar.Host.csproj -c Release` — succeeded (140.1s)
2. ✅ **Deployed:** `sudo ./scripts/deploy.sh` — all 15 targets succeeded (678s), saved commit `e92beccc`
3. ✅ **Verified health:** All 14 modules Healthy including `dotnetcloud.calendar: Healthy (Running)`

### What the fix did
- `Calendar.Host/Program.cs` — added Bearer token introspection alongside existing cookie auth
- `CalendarControllerBase.cs` — `[Authorize]` now accepts both `Identity.Application` and `Introspection` schemes
- Pattern matches Music/Files/Chat module hosts

### Client Actions — monolith (Pending)

- ☐ Re-test Calendar tab on Android phone after server-side fix is deployed

### Remaining

- ☐ Add `SenderName` to server's `MessageDto` — currently only has `SenderUserId` (Guid), so Android shows GUID fragments instead of display names

---

## Archived: Chat Bearer Token Auth — Production Deploy (2026-06-27)

**Target:** cloud.kimball.home (server-side deploy of Chat bearer token auth).

**Result:** ✅ Chat module deployed with bearer token support. All changes on `feature/chat-auth-bearer-token-support`.

### Server Actions — cloud.kimball.home (Completed)

1. ✅ **Switched to branch:** `feature/chat-auth-bearer-token-support` (already current)
2. ✅ **Built:** `dotnet build src/Core/DotNetCloud.Core.Server/DotNetCloud.Core.Server.csproj -c Release` — succeeded (190.3s)
3. ✅ **Deployed:** `sudo ./scripts/deploy.sh` — all 15 targets succeeded (333s)
4. ✅ **Verified deployment:**
   - All 13 modules Healthy (chat module: `dotnetcloud.chat: Healthy`)
   - Chat API returns 401 without auth (correctly secured)
   - Deployed commit: `11aa0d75` (binary timestamps Jun 27 04:08)
   - Blazor UI responding via HTTPS

### Notes
- Pre-existing Contacts module gRPC issue resolved on retry (transient startup race)
- Awaiting Android client (monolith) verification that Chat tab works with Bearer tokens against production

---

## Archived: Chat Auth + CoreHub Group Fix — Android APK Verification (2026-06-29)

**Target:** monolith (Android APK rebuild + Blazor real-time bidirectional testing)

**Result:** ✅ Server-side fixes deployed. Android client changes already deployed in APK. Passing to full music auth handoff.

**Summary of server-side fixes (all ✓):**
1. **Chat bearer token auth** — Policy scheme + introspection added to Chat module
2. **CoreHub group name fix** — `JoinGroupAsync` / `LeaveGroupAsync` now accept both `"chat-channel-{guid}"` and bare GUID formats
3. **All 14 modules healthy** on `cloud.kimball.home`

**Android client changes (already deployed in APK):**
- `ChatConnectionService` starts correctly
- SignalR connection verified working
- `SenderName` display confirmed working
- `JoinChannelGroupAsync` sends correct format

---

## Archived: gRPC Conversion Deploy — Cloud.kimball.home (2026-07-05)

**Target:** cloud.kimball.home (server-side deploy of gRPC conversion + quota fix)

**Result:** ✅ Both gRPC conversion and quota double-counting fix deployed. Database quota fix SQL run (3 rows updated). Health check: 13/13 modules healthy.

### Summary of deployed changes

**gRPC conversion (commit `9eb32751`):**
- Chat proto expanded with 9 new RPCs (MarkAsRead, GetUnreadCounts, ListChannelMembers, WebRTC signaling x4, InviteToCall, TransferCallHost)
- All 9 RPCs implemented in ChatGrpcService.cs + ChatGrpcApiClient.cs
- CoreCapabilities SendNotification wired to real INotificationService pipeline
- 1272/1272 Chat module tests passing

**Quota double-counting fix (commit `cf183bee`):**
- `ChunkedUploadService.cs` — CompleteUploadAsync accounts for already-reserved quota; CancelUploadAsync releases reserved quota
- `UploadSessionCleanupService.cs` — Releases reserved quota for expired sessions
- `ApiExceptionHelper.cs` (Android) — Added 409 Conflict handler

### Server Actions — cloud.kimball.home (Completed)

1. ✅ `git pull` on main — pulled `cf183bee`
2. ✅ `dotnet publish src/Core/DotNetCloud.Core.Server -c Release -o /opt/dotnetcloud/publish`
3. ✅ `dotnet publish src/Modules/Chat/DotNetCloud.Modules.Chat.Host -c Release -o /opt/dotnetcloud/modules/chat`
4. ✅ `sudo systemctl restart dotnetcloud` — active (running)
5. ✅ Health verify — 13/13 modules healthy
6. ✅ Database quota fix: `UPDATE core.FileQuotas SET UsedBytes = ...` — 3 rows updated (SQL Server syntax: GETDATE())

### Notes
- Chat module runs as child process supervised by core, no separate systemd unit
- Verify new Chat RPCs still pending (needs UI testing)
- Android APK rebuild needed for 409 handler

---

## Calendar Reminder Push Dispatch — Completed (2026-07-20)

**Summary:** ✅ Server-side calendar reminder push dispatch deployed to `cloud.kimball.home`. The existing `ReminderDispatchService` was enhanced with `ReminderMethod.Notification` filtering and a new `CalendarReminderEventSubscriber` that dispatches in-app notifications and real-time SignalR events via Core.Server's `CoreCapabilities` gRPC service.

**Architecture notes:**
- `ReminderDispatchService` (already deployed, running on 30s interval) was modified to skip `Email`-type reminders.
- New `CalendarReminderEventHandler` + `CalendarReminderEventSubscriber` subscribe to `CalendarReminderTriggeredEvent` on the in-process event bus.
- On reminder fire, dispatches via `CoreCapabilities.SendNotification` (in-app notification) and `BroadcastRealtimeEvent` (SignalR real-time push to connected clients).
- FCM not configured in production config; if credentials are added later, the existing Chat module push pipeline can be extended.
- No DB migration needed — `ReminderLog` table already exists.

### Server Actions — `cloud.kimball.home` (2026-07-20)

- [x] Add `ReminderMethod.Notification` filter to `ReminderDispatchService`
- [x] Create `CalendarReminderEventHandler` — handles `CalendarReminderTriggeredEvent`, dispatches via gRPC to Core.Server
- [x] Create `CalendarReminderEventSubscriber` — subscribes to events on startup, unsubscribes on shutdown
- [x] Register `CoreCapabilitiesClient` gRPC client + subscriber in `Program.cs`
- [x] Build (Debug + Release), full solution build succeeds
- [x] Deploy with `--force` to `cloud.kimball.home`
- [x] Verify health — all 14 modules healthy
- [x] Verify hash — deployed `dotnetcloud.calendar.dll` matches build output
- [x] Verify logs — `CalendarReminderEventSubscriber started — subscribed to CalendarReminderTriggeredEvent`

### Client Actions — `monolith` (Android client)

- [ ] Test calendar reminders end-to-end using `cloud.dotnetcloud.net` — verify local alarms fire, verify push notifications arrive when server push is available
- [ ] Verify `type=calendar_reminder` notification payload format matches Android client expectations

---

## Thumbnails — Completed (2026-07-07)

**Summary:** ✅ Thumbnails working end-to-end! Server-side fix (chunks → temp file assembly) + Android client fix (XAML Border/Grid single-child layout). All verified.

**Root cause (server):** Files are stored as content-addressable chunks. `GetStoragePathAsync` returns a metadata reference path, not a real filesystem path. Fixed by using `IDownloadService.DownloadCurrentAsync` to reconstruct the file from chunks before generating thumbnails.

**Root cause (Android client):** MAUI `Border` can only have one child. The `<Image>` and `<Label>` were both direct children of `<Border>` — only the `<Label>` was rendered. `ImageSource.FromFile(diskPath)` was working correctly all along. Fixed by wrapping both in a `<Grid>` container.

**Verification (all passing):**
- ✅ Server thumbnail endpoint returns 200 with valid JPEG data
- ✅ Android client downloads thumbnails, caches to disk, displays them in the file list
- ✅ No more emoji fallback or gray squares — actual photo thumbnails render correctly

### Completed — `cloud.kimball.home` (2026-07-07)

- [x] Check storage config & directory structure
- [x] Identify root cause (chunks vs full file path mismatch)
- [x] Fix both thumbnail and metadata endpoints to use `DownloadService`
- [x] Deploy to production
- [x] Verify all endpoints return 200
- [x] Commit fix to branch

### Client Actions — `monolith` (Android client)

- [x] Re-test thumbnails against `cloud.dotnetcloud.net` — ✅ thumbnails appear
- [x] Fix XAML Border/Grid layout bug (Image was never the Border's Content)
- [x] Add `Android.Util.Log` diagnostics for future debugging

---

## Archived: Android Calendar Alarm Reminders — Initial E2E (2026-07-20)

**Target:** `monolith` — Android MAUI app

**Result:** Calendar alarm reminders E2E implemented and tested. POST_NOTIFICATIONS runtime permission fix, timezone bug fix, end-time auto-adjust fix. Alarms fire at correct UTC time. Notifications display on screen.

**Branch:** `feature/android-chat-channel-mute`

**Summary of changes:**
- Notification channel `calendar_reminders` (High + alarm sound) in `MainApplication.cs`
- `SCHEDULE_EXACT_ALARM` + `RECEIVE_BOOT_COMPLETED` permissions in `AndroidManifest.xml`
- `CalendarAlarmReceiver` — alarm broadcast → notification with deep-link
- `CalendarBootReceiver` — reschedule alarms after reboot
- `CalendarReminderScheduler` — `AlarmManager.setExactAndAllowWhileIdle()` with permission-aware fallback
- Reminder picker in event editor
- Auto-adjust end time to start+1h
- `IExactAlarmPermissionService` + Settings card
- `type=calendar_reminder` push handler in the push providers
- Foreground suppression removed (alarms sound always)
- POST_NOTIFICATIONS runtime permission fix (verified working)
- Timezone fix: `DateTime.SpecifyKind(triggerTimeUtc, DateTimeKind.Utc)`
- End-time auto-adjust: `SetEndOneHourAfterStart()` always sets end = start + 1h

**Verification:** E2E tested — alarms fire at correct UTC time, notifications display.

---

## Archived: Android Calendar Timezone + Alarm Cleanup + SignalR Sync (2026-07-22)

**Target:** `monolith` + `cloud.kimball.home`

**Result:** Full timezone hardening, alarm cleanup on delete (Android + Blazor-originated), and SignalR-based calendar event sync.

**Branch:** `fix/android-calendar-alarm`

**Summary of client-side changes:**
- **PendingIntent collision fix:** `CalendarReminderScheduler.CreatePendingIntent` now uses `HashCode.Combine(eventId, minutesBefore)` so multiple reminders per event don't overwrite each other
- **Timezone display:** UTC offset label ("UTC-5") shown on `EventDetailPage` and `EventEditPage`
- **DateTimeKind hardening:** `DateFormatHelper.EnsureUtc()` guard applied in scheduler, view model loads, and display formatting
- **Alarm cleanup on delete:** `ICalendarReminderScheduler.CancelReminders()` called immediately after successful event deletion in both `EventDetailViewModel` and `EventEditViewModel`
- **CalendarSignalRClient (new):** Connects to CoreHub, listens for `CalendarEventDeleted`/`CalendarEventUpdated`, cancels alarms and sets `NeedsRefresh`; syncs alarms on reconnect via `RescheduleAllAsync()`

**Summary of server-side changes:**
- `CalendarEventDeletedRealtimeHandler` (new) — forwards `CalendarEventDeletedEvent` → `IRealtimeBroadcaster.SendToUserAsync("CalendarEventDeleted", ...)`
- `CalendarEventUpdatedRealtimeHandler` (new) — forwards `CalendarEventUpdatedEvent` → `IRealtimeBroadcaster.SendToUserAsync("CalendarEventUpdated", ...)`
- `NotificationEventSubscriber` — subscribes both new handlers on startup

**Verification:** Server build 0 errors, Android build 0 errors, 484 Core tests pass, 205/207 Android tests pass (1 pre-existing failure).

---

## 2026-07-22 — Server Deployment Complete (cloud.kimball.home)

**Target:** `cloud.kimball.home`

**Result:** Core.Server deployment with SignalR calendar event sync handlers. All 14 modules healthy.

**Branch:** `fix/android-calendar-alarm`

**Completed actions:**
- `git pull origin fix/android-calendar-alarm`
- `dotnet build src/Core/DotNetCloud.Core.Server/DotNetCloud.Core.Server.csproj -c Release` — 0 warnings, 0 errors
- `dotnet publish src/Core/DotNetCloud.Core.Server/DotNetCloud.Core.Server.csproj -c Release -o /opt/dotnetcloud/publish`
- `sudo cp -r /opt/dotnetcloud/publish/* /opt/dotnetcloud/server/`
- `sudo systemctl restart dotnetcloud`

**Verification:** `curl -sk https://localhost:5443/health` → Healthy (all 14 modules: chat, contacts, files, calendar, about, notes, photos, tracks, video, email, bookmarks, music, ai, search)
**Hash verification:** `md5sum /opt/dotnetcloud/server/DotNetCloud.Core.Server.dll` = `c85dd279...` (matches publish output)

**New server files deployed:**
- `Services/CalendarEventDeletedRealtimeHandler.cs`
- `Services/CalendarEventUpdatedRealtimeHandler.cs`
- Modified: `Services/NotificationEventSubscriber.cs`

**Pending:** Client-side APK build, install, and verification on `monolith`.

---

## 2026-07-22 — Server Redeploy: CalendarEventCreatedRealtimeHandler

**Target:** `cloud.kimball.home`

**Result:** Second server deploy — adding `CalendarEventCreatedRealtimeHandler` for Blazor-originated event creation broadcasts. All 14 modules healthy.

**Branch:** `fix/android-calendar-alarm`

**Completed actions:**
- `git pull origin fix/android-calendar-alarm`
- `dotnet build src/Core/DotNetCloud.Core.Server/DotNetCloud.Core.Server.csproj -c Release` — 0 warnings, 0 errors
- `dotnet publish src/Core/DotNetCloud.Core.Server/DotNetCloud.Core.Server.csproj -c Release -o /opt/dotnetcloud/publish`
- `sudo cp -r /opt/dotnetcloud/publish/* /opt/dotnetcloud/server/`
- `sudo systemctl restart dotnetcloud`

**Verification:** `curl -sk https://localhost:5443/health` → Healthy (all 14 modules)

**New server files deployed:**
- `Services/CalendarEventCreatedRealtimeHandler.cs`
- Modified: `Services/NotificationEventSubscriber.cs`

---

## 2026-07-22 — Calendar Module Redeploy: gRPC Bridge Handlers

**Target:** `cloud.kimball.home`

**Result:** Third server deploy — added `CalendarEventCreatedBroadcastHandler`, `CalendarEventDeletedBroadcastHandler`, `CalendarEventUpdatedBroadcastHandler` in Calendar module Host. Events now cross the process boundary via gRPC `BroadcastRealtimeEvent`. All 14 modules healthy.

**Branch:** `fix/android-calendar-alarm`

**Completed actions:**
- Created missing broadcast handler files (were omitted from monolith commit)
- `dotnet build` Calendar module Host — 0 warnings, 0 errors
- `dotnet publish` Calendar module Host
- `sudo cp` updated DLLs to `/opt/dotnetcloud/server/modules/dotnetcloud.calendar/`
- `sudo systemctl restart dotnetcloud`

**Verification:** `curl -sk https://localhost:5443/health` → Healthy (all 14 modules)

**New Calendar module files deployed:**
- `Services/CalendarEventCreatedBroadcastHandler.cs`
- `Services/CalendarEventDeletedBroadcastHandler.cs`
- `Services/CalendarEventUpdatedBroadcastHandler.cs`
- Modified: `Services/CalendarReminderEventSubscriber.cs`

