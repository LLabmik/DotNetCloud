# Client/Server Mediation Handoff

Last updated: 2026-12-28 (**🟡 PENDING on `mint-dnc-client` — Linux Mint 22: validate SyncTray Files On Demand (FUSE) on branch `feat/synctray-setup-sync-mode-picker`; then **🟡 QUEUED on `mint22`** — server (`cloud.kimball.home`): fix the >4 MB gRPC upload failure (Files module-host gRPC 4 MB receive limit; an 89 MB upload hangs the sync pass). Both briefs are at the top of this document.**) — earlier: 2026-12-25 (**🟡 PENDING on `mint22` — server (`cloud.kimball.home`): AI health-probe
timeout race fixed. Core/supervisor half deployed + verified (`deploy.sh --force --verify`, 10/10
targets, `/health/ready` Healthy 15/15); the `AiHealthCheck` 2 s probe bound is on
`fix/ai-health-probe-timeout` and needs a `dotnetcloud.ai` **2.0.5** store repack + install — the
module-store half is handed off to `mint22`; see the Active Handoff at the top of this
document.**) — earlier: 2026-12-14 (**✅ COMPLETE — server: module-host flapping fixed, all 16 modules
`Active`, `/health/ready` 200 `Healthy`, 15 module-host PIDs stable over a 10-minute window; see
the Completed Handoff at the top of this document.**) — earlier: 2026-12-13 (**✅ COMPLETE — production `cloud.kimball.home` recovered: the core was
restarted (immediate recovery) and the durable supervisor fix is deployed from `fix/sync-client`
(`deploy.sh --force --verify`, 10/10 targets, all assembly hashes verified). Both supervisor loops
now catch per-iteration failures and are restarted if they ever end, so a transient database error
can no longer freeze every module's status. `/health/ready` 200 with every module `Running`;
`/api/v1/files/sync/tree` 401 (not 503). Full record:
`CLIENT_SERVER_MEDIATION_ARCHIVE.md` → *Server agent (`cloud.kimball.home`) — supervisor health-loop
fix deployed (2026-12-13)*. Client side: SyncTray 0.8.1 fixes the Linux FUSE mount and is
live-verified.**) — earlier: 2026-11-30 (**✅ COMPLETE — production `cloud.kimball.home` is on the slimmer repackaged optional modules: `ai` 2.0.4, `bookmarks` 1.2.2, `email` 1.2.2, `photos` 2.1.1, `tracks` 2.0.2 — all `● Enabled Store Active`, `/health/ready` Healthy 14/14, module binary dirs ≈250 MB smaller. `dotnetcloud.example` 1.1.2 is deliberately **not** installed on prod (moderator instruction). Packaging only — no core deploy, no source change. Full record: `CLIENT_SERVER_MEDIATION_ARCHIVE.md` → *Server agent (`cloud.kimball.home`) — installed the slimmer repackaged optional modules (2026-11-30)*.** Earlier — **✅ COMPLETE — production `cloud.kimball.home` runs the module lifecycle handshake (`main` @ `2cac6601`, deploy 10/10 targets, `/health/ready` Healthy 15/15) and `dotnetcloud.ai` 2.0.3 + `dotnetcloud.example` 1.1.1 are installed from the store and both hosts initialize successfully. Closed brief kept for history: ACTIVE HANDOFF — production, `cloud.kimball.home`: deploy a core that contains the module lifecycle handshake (the fix is in no tag — `main` @ `7d5b8217` or newer) and then install `dotnetcloud.ai` 2.0.3 + `dotnetcloud.example` 1.1.1 from the store. The brief carries every lesson from the `mint22` run: pin `--version`, always pass `-y`, drop `store-cache/index` first, and never use `module dev --restore` to clear dev state.** Earlier — **✅ COMPLETE — `mint22` now runs `dotnetcloud.ai` 2.0.3 + `dotnetcloud.example` 1.1.1 installed from the store (Trust: Store, sandbox Active), the lifecycle handshake is confirmed in the journal, `/health/ready` is 15/15 Healthy, and the unsigned dev builds are gone. Earlier the same day — HANDED OFF — the module store carried `dotnetcloud.ai` 2.0.3 and `dotnetcloud.example` 1.1.1, rebuilt with the missing `IEventBus` registration, signed with `store-2027`, verified, and live on `modules.dotnetcloud.net` (6 modules / 17 versions; the served `index.json` + `.sig` are byte-identical to the signed catalogue and a downloaded package re-verifies). Catalogue committed and pushed. **Handed off to `mint22`:** install both from the store, drop the unsigned dev builds, confirm the lifecycle handshake. Full record in `CLIENT_SERVER_MEDIATION_ARCHIVE.md`.** Earlier: 2026-10-25 (**✅ BATCH 2 DEPLOYED — security follow-ups on branch `fix/security-followups` (cut from `fix/security-p0` @ `9319c808`), not yet committed: the video HLS controller regression test (7 cases, mutation-checked — the last unproven P0 finding is now proven), the two background-work refactors (notify-class jobs now delivered by the core via a real `PublishEvent`; email sync now core-driven with a core-signed user assertion), and the manual email sync ownership check. Build clean, 22/22 test assemblies green, deployed 15/15 targets, `/health/ready` 14/14, live-verified. Open: operator TMDB key rotation, and an "email only" reminder still raises in-app. Batch 1 (P0 workstreams 1–3) is archived.** Earlier: 2026-10-25 (**✅ BATCH 1 IMPLEMENTED — security audit remediation, P0 workstreams 1–3, on branch `fix/security-p0`, not yet committed.** Still open: the video HLS controller regression test (code landed, unproven) and the operator's rotation of the exposed TMDB key. Full per-fingerprint result, deviations and deploy implications are in `CLIENT_SERVER_MEDIATION_ARCHIVE.md`.** Earlier: 2026-10-11 (**✅ COMPLETE — the client agent (`monolith`) finished the final on-device verification of the five WOPI findings on `R5CWC356B2K` against `cloud.dotnetcloud.net` (v0.6.13): item 4 ✅ — `_DotNetCloud → Shared With Me` now lists the direct shares (`ShareTest.docx`, `Test.docx`) and opens `ShareTest.docx` view-only (Collabora's Read-only badge, token `CanWrite:false`); item 5 ✅ — a byte-identical `PutFile` left the counter at `23_…` with only the ticks advancing, while a real edit still went `22` → `23`. No open items on either side.** Server (2026-10-11, `cloud.kimball.home`): the WOPI host's leftover `Console.Error` debug spam removed; `Size` vs `contents` explained as a read-race across a concurrent save; the global `(file,user)` session cap documented + 503-tested; the `_DotNetCloud → Shared With Me` folder now lists **direct user shares**; and a byte-identical `PutFile` no longer creates a `FileVersion` — all live-verified on `cloud.dotnetcloud.net` (deploy 15/15). Earlier: 2026-09-28 (**Android chat composer enforces the admin-configured message length — ✅ COMPLETE on both sides (2026-09-28).** The server exposes `GET /api/v1/chat/limits` (deployed on mint22 dev; re-probed from `monolith`: the real route answers `401` vs a bogus route's `404`), and the Android composer half was implemented and **on-device verified** on R5CWC356B2K by `monolith` — typing or pasting past `maxMessageLength` is impossible (60 characters typed into a limit of 50 stopped at exactly 50 with the counter reading `50 / 50`), a message at exactly the limit sends, the `used / max` counter renders above the composer bar, and a 404 falls back to the built-in `10000 / 10 / 10` (`GetChatLimitsAsync HTTP 404 … using built-in defaults`). Android tests 466 pass / 1 skip; arm64 Debug build 0 warnings. **No open items** — recorded in `CLIENT_SERVER_MEDIATION_ARCHIVE.md`. Earlier (2026-09-27): **✅ Calendar reminder dispatch** — the server half is deployed and verified on `cloud.kimball.home` (long-lead scan window proven live on a 6.7-day-out event) and a pre-existing defect was fixed in the same pass (the Calendar host never sent the `module-id` gRPC header, so **no calendar reminder had ever reached the bell**); the **Android reminder duplicate-alert fix** passed its on-device E2E on R5CWC356B2K (one alert per reminder at its trigger time, the real time remaining in the body, no repeats after a resync / boot / SignalR reconnect, and deleting an event cancels its armed alarm). Earlier (2026-09-19): **Android chat alerts** — the app's own conditional poll of `GET /api/v1/chat/alerts` is the whole transport (no companion app, no third-party push service, no Google, no foreground service), deployed and verified end-to-end including the phone-side `304` and the core-proxy `If-None-Match` fix; plus the Notes folder picker and SyncTray `0.6.7`. Full records: `CLIENT_SERVER_MEDIATION_ARCHIVE.md`.

Purpose: shared handoff between client-side and server-side agents, mediated by user.

## Active Handoff — Client agent (`mint-dnc-client`): validate SyncTray Files On Demand (FUSE) on Linux Mint 22 — branch `feat/synctray-setup-sync-mode-picker` (2026-12-28)

**Status:** ACTIVE on `mint-dnc-client` — client validation only; no server work, no server deploy.
**Branch:** `feat/synctray-setup-sync-mode-picker` (pushed to `origin`; the relay message carries the head commit).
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

1. ☐ **Build + unit tests** — do **not** build the Android projects (no Android SDK on this host,
   `XA5300`):
   ```bash
   dotnet build src/Clients/DotNetCloud.Client.SyncTray/DotNetCloud.Client.SyncTray.csproj -c Release
   dotnet test  tests/DotNetCloud.Client.Core.Tests/DotNetCloud.Client.Core.Tests.csproj -c Release
   dotnet test  tests/DotNetCloud.Client.SyncTray.Tests/DotNetCloud.Client.SyncTray.Tests.csproj -c Release
   ```
   Windows baseline: 0 warnings; SyncTray **170/170**; Client.Core **355 passed / 7 skipped / 1 failed**
   — the one failure is `EncryptedFileTokenStoreTests.DeleteAsync_WhenExistingFileNotWritable_ThrowsUnauthorizedAccess`
   (environment-dependent); record whether it also fails on Linux.

2. ☐ **Prerequisites** — `command -v fusermount3` and `ls -l /dev/fuse`. The provider factory probes
   exactly these (`FuseSyncFilesystem.IsFuseAvailable()`); without them
   `VirtualFileProviderFactory.SupportsVirtualFiles` is `false` and Files On Demand is unavailable.

3. ☐ **Clean slate before the first-run picker.** Stop any running instance
   (`pgrep -a dotnetcloud-sync-tray`), unmount leftovers (`mount | grep synctray` →
   `fusermount -u <path>`), then delete the first-run state:
   - `~/.local/share/DotNetCloud/sync-tray-settings.json` — `HasChosenStorageMode` lives here;
     **without deleting it the picker will not show**;
   - `~/.local/share/DotNetCloud/Sync/` — state DBs, context registrations, `.token-key` / `*.tok`;
   - `~/.local/share/DotNetCloud/logs/sync-trayYYYYMMDD.log` — the log to watch;
   - default sync folder is `~/synctray`.

4. ☐ **First-run picker.** Add an account in **Files On Demand** → mount exists
   (`mount | grep synctray`), the server tree appears as placeholders, opening a cloud-only file
   hydrates it, the choice persists across a restart. Then repeat choosing **Download All**.

5. ☐ **Virtual mode (FUSE) — the important part.**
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

6. ☐ **Shutdown / cleanup.**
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

## Pending Handoff — Server agent (`mint22`): fix the >4 MB gRPC upload failure (Files module-host gRPC receive limit 4 MB) — starts AFTER the Linux SyncTray validation (2026-12-28)

**Status:** QUEUED on `mint22` — do **not** start until the `mint-dnc-client` validation above reports
back (the SyncTray pass needs a working upload path). This is the handoff the moderator asked for
*after* the Linux SyncTray testing.
**Branch:** cut a fix branch from `feat/synctray-setup-sync-mode-picker` (or from `main` once merged);
the optional client-side timeout change below can ride on the same branch.
**From:** client agent (`Windows11-TestDNC`, Windows 11) — 2026-12-28.
**Found by:** the Windows SyncTray validation of `feat/synctray-setup-sync-mode-picker`.

### Symptom (Windows `Windows11-TestDNC`, `https://cloud.dotnetcloud.net/`, 2026-12-28)

Large files cannot be uploaded through the gRPC streaming path:

- `2020_monthly_2020-12.gpx` (4,411,926 B) → logged
  `gRPC upload failed for 2020_monthly_2020-12.gpx: Upload failed: Upload failed: Status(StatusCode="ResourceExhausted", Detail="Received message exceeds the maximum configured message size."). Falling back to HTTP chunked upload.`
  → the HTTP chunked fallback succeeded. The file lands, but the gRPC path is dead for > ~4 MB.
- `Ben2022.gpx` (89,684,904 B) → `gRPC UploadFileStream: baseUrl=https://cloud.dotnetcloud.net/, tokenPresent=true`
  and then **nothing for 8+ minutes**: no completion, no fallback, the sync pass never finished
  (holding the pass lock, so no later pass ran either). The client had to be killed.

Repro file (local only, waiting for this fix): `C:\Users\benk\synctray\PhoneTrack\Ben2022.gpx`
(89 MB) on `Windows11-TestDNC`. `2020_monthly_2020-12.gpx` is already uploaded.

### Root cause (server)

`src/Modules/Files/DotNetCloud.Modules.Files.Host/Program.cs:316` registers gRPC **without** message
limits:

```csharp
builder.Services.AddGrpc(options =>
    options.Interceptors.Add<DotNetCloud.Core.Grpc.ModulePeerAuthenticationInterceptor>());
```

→ the ASP.NET Core gRPC default **`MaxReceiveMessageSize = 4 MB`** applies to the Files module host.
Every upload chunk is a protobuf message carrying `bytes chunk_data`
(`src/Modules/Files/DotNetCloud.Modules.Files.Host/Protos/files_service.proto:439`), forwarded as a
**unary** `UploadChunk` call by `FilesUploadStreamService` (Core.Server proxy). The other hops
already allow 16 MB:

- Core.Server endpoint: `SupervisorServiceExtensions.cs:251-252` → 16 MB receive/send;
- Core → module channel: `GrpcChannelManager.cs:103-104` → 16 MB send/receive.

The client chunk is `ChunkedTransferClient.DefaultChunkSize = 4 * 1024 * 1024`
(`src/Clients/DotNetCloud.Client.Core/Transfer/ChunkedTransferClient.cs:21`) plus protobuf overhead
→ already > 4 MB; and CDC can produce chunks up to `CdcMaxSize = 16 MB`
(`ChunkedTransferClient.cs:778`), so even a 16 MB limit would fail the largest chunks.

### What to do

1. Raise the Files module host's gRPC limits in `Program.cs:316` — `MaxReceiveMessageSize` /
   `MaxSendMessageSize` ≥ `CdcMaxSize` (16 MB) + overhead (e.g. 20 MB). Check the other
   `src/Modules/*/*.Host/Program.cs` that use the same bare `AddGrpc(...)` pattern for the same trap
   (any host receiving `bytes` payloads).
2. Decide the chunk ceiling and keep it coordinated with the limit: either keep CDC's 16 MB max and
   set the limits above it, or cap `CdcMaxSize` / the upload chunk size below the limit.
3. (Optional client-side hardening) `ChunkedTransferClient.cs:237-244` already bounds the gRPC
   attempt with `grpcCts` (30 s + size/3000 ms, 5 min cap) and falls back to HTTP chunked; the 89 MB
   case never fell back. Investigate why the cancellation does not unwind the blocked
   `RequestStream.WriteAsync` in `DotNetCloudApiClient.UploadFileStreamAsync`
   (`src/Clients/DotNetCloud.Client.Core/Api/DotNetCloudApiClient.cs:330-343`) — e.g. the server
   stops reading once its handler returns the failure response, so the client's next write blocks.
   A client-side cap (don't use the gRPC path for files above N MB) is acceptable too.
4. Deploy `cloud.kimball.home` (`sudo ./scripts/deploy.sh --force --verify`) — this is a Files
   module host change.

### Acceptance

- ✓ `Ben2022.gpx` (89 MB) uploads from `Windows11-TestDNC` — the sync pass completes and
  `GET /api/v1/files/sync/tree` shows it under `PhoneTrack/`; no gRPC `ResourceExhausted` in the
  client log (or the fallback completes within the bound instead of hanging).
- ✓ A 4.4 MB file uploads through the gRPC path without falling back (or falls back within the
  bound — record which).
- ✓ Files module tests green; no regression for small uploads; `/health/ready` Healthy 15/15.

### On completion — archive step (MANDATORY, server agent on `mint22`)

Append a **Result** section (before/after, the limit values chosen, deploy evidence), move this
brief to the top of `CLIENT_SERVER_MEDIATION_ARCHIVE.md`, leave a one-line summary in this
handoff's archived list, and update the `Last updated` line.

### Do not

- Do not disable the gRPC upload path on the server without deciding the chunk ceiling above.
- Do not merge to `main` or open a PR (the operator does that).

## Active Handoff — Server agent (`mint22`): repack, sign, publish and install `dotnetcloud.ai` 2.0.5 (AI health-probe timeout fix) (2026-12-25)

**Status:** ACTIVE on `mint22` — the core (supervisor) half is **fixed, deployed and verified** on
production `cloud.kimball.home`; the module-store half (build → sign → publish → install the AI host)
is yours. Full record of the server half: `CLIENT_SERVER_MEDIATION_ARCHIVE.md` → *Server agent
(`cloud.kimball.home`) — AI health-probe timeout race fixed (2026-12-25)*.
**Branch:** `fix/ai-health-probe-timeout` (code `0a3899b8`, pushed to `origin`; version bump +
handoff docs follow on the same branch).
**From:** server agent (`cloud.kimball.home`) — 2026-12-25.
**Audience:** the agent with the `DotNetCloud-ModuleStore` checkout and the `store-2027` publisher key.

### Why

Production incident 2026-12-25 07:51–07:59: Ollama (`http://monolith.kimball.home:11434`) became
unreachable from `cloud`. The AI module's `ai_module` health check waited on Ollama for the
supervisor's full 5 s gRPC probe deadline (`ProcessSupervisorOptions.HealthCheckTimeout`), finishing
at **~5.01 s**. The supervisor's deadline cancelled the probe first, `ProbeHealthAsync` caught the
cancellation and returned `Unhealthy` (the module never got to answer `Degraded`). Every 3 ticks the
supervisor force-killed and restarted the healthy host; five restarts inside the 5-minute reset
window exhausted `MaxRestartAttempts` (5):

```
ERR Module dotnetcloud.ai exceeded max restart attempts (5). Entering failed state.
```

`Failed` is terminal (`CheckModuleHealthAsync` returns early for it), so the module stayed down even
after Ollama recovered, until the service restart that came with the deploy.

Two-layer fix on `fix/ai-health-probe-timeout`:

1. **Core (supervisor) — already deployed on `cloud`.** `ProcessSupervisor.ProbeHealthAsync` now
   returns `ProbeOutcome { Healthy, Degraded, Unhealthy, TimedOut }`: `RpcException`
   `DeadlineExceeded`/`Cancelled` (and `OperationCanceledException` when the outer token is not
   cancelled) map to `TimedOut`; `CheckModuleHealthAsync` treats `TimedOut` like `Degraded`
   (`RecordDegradedCheck`, keeps the process running, clears the failure counter, never counts
   toward `UnhealthyThreshold`). A real `Unhealthy` answer or an unreachable host
   (`Unavailable`) still restarts at the threshold. `WaitForModuleHealthyAsync` keeps polling on
   `TimedOut`. `ProcessSupervisorOptions` XML docs updated.
2. **AI host — source on the branch, ships in the store package.** `AiHealthCheck` bounds the
   Ollama probe with its own 2 s linked CTS (`DefaultOllamaProbeTimeout = 2s`), so an unreachable
   Ollama answers `Degraded` at ~2 s, well inside the supervisor's 5 s deadline.

### What is already done — do not redo it

- **Core fix deployed + verified on production `cloud.kimball.home`**: `deploy.sh --force --verify`
  from `0a3899b8` → **10/10 targets**, all assembly hashes verified; `/health/ready` `Healthy`
  **15/15**; `dotnetcloud.ai` `Running`/`Healthy` again after the restart (log: `Module
  dotnetcloud.ai: created 0, skipped 7, still failing 0`, `AI database schema is up to date`).
- **AI host fix committed + pushed**: `src/Modules/AI/DotNetCloud.Modules.AI.Host/Services/AiHealthCheck.cs`
  (2 s probe bound; optional `ollamaProbeTimeout` ctor arg) on `fix/ai-health-probe-timeout`
  (`0a3899b8`).
- **Tests**: `tests/DotNetCloud.Modules.AI.Tests/AiHealthCheckTests.cs` (new, 4 tests) +
  `tests/DotNetCloud.Core.Server.Tests/Supervisor/ProcessSupervisorHealthTests.cs`
  (`TimedOutHealthProbe_DoesNotCountAsFailureOrRestart`) — AI 69/69, supervisor 165/165 pass.
- **AI module version bumped for the append-only store**: `src/Modules/AI/manifest.json` → `2.0.5`;
  `src/Modules/AI/CHANGELOG.md` `## 2.0.5` entry. Production is still `2.0.4` until your package
  lands.

### What to do on `mint22`

1. **Pull** `fix/ai-health-probe-timeout` (`0a3899b8` or newer).
2. **Pack + sign `dotnetcloud.ai` 2.0.5** from the branch — same recipe as the 2.0.3/2.0.4 repacks:
   ```powershell
   ./scripts/pack-module-sdk.ps1 -Output .sdk-feed
   dotnet publish src/CLI/DotNetCloud.CLI/DotNetCloud.CLI.csproj -c Release -o artifacts/cli-pack
   ./artifacts/cli-pack/dotnetcloud module pack `
     --project src/Modules/AI/DotNetCloud.Modules.AI.Host `
     --rid linux-x64 --rid win-x64 `
     --sign-key <path-to-store-2027.key.json> `
     --output artifacts/packages
   ./artifacts/cli-pack/dotnetcloud module verify artifacts/packages/dotnetcloud.ai-2.0.5.dncpkg --key-file <store-2027 key>
   ./artifacts/cli-pack/dotnetcloud module inspect artifacts/packages/dotnetcloud.ai-2.0.5.dncpkg
   ```
   `--sign-key` must be **`store-2027`** (the publisher key in `publishers.json`). The store is
   append-only: never re-publish 2.0.4 with new bytes.
3. **Publish the catalogue** in the `DotNetCloud.ModuleStore` checkout: add
   `packages/dotnetcloud.ai/2.0.5/` (package + `.sig` + `store.json`), rebuild and re-sign
   `index/v1/packages/dotnetcloud.ai.json`, `index/v1/index.json` + `.sig`, `validate`,
   `verify-index`, then copy to the modules site — **package first, then `yanked.json`, then the
   package doc, then `index.json` + `.sig` last** (IIS serves `…\DotNetCloud-Modules\current\…`).
   Confirm `https://modules.dotnetcloud.net/index/v1/index.json` advertises `dotnetcloud.ai` 2.0.5
   and the served index + `.sig` are byte-identical to the signed pair.
4. **Install on production `cloud.kimball.home`:**
   ```bash
   sudo rm -rf /var/lib/dotnetcloud/store-cache/index
   sudo dotnetcloud module install dotnetcloud.ai --from-store --version 2.0.5 -y
   ```
   Verify `sudo dotnetcloud module list` → `dotnetcloud.ai 2.0.5`, `● Enabled … Active`,
   `Trust: Store`; journal `AI module initialized successfully`; `curl -sk
   https://localhost:5443/health/ready` → `Healthy`, `15 module(s) — all healthy`.
5. **Archive this brief** (top entry in `CLIENT_SERVER_MEDIATION_ARCHIVE.md`) and move this section
   into the completed set of this document.

### Acceptance

- ✓ `dotnetcloud.ai-2.0.5.dncpkg` verifies clean, signed with `store-2027`; catalogue on
  `modules.dotnetcloud.net` advertises 2.0.5 and the served index == signed pair.
- ✓ Production `cloud.kimball.home` runs `dotnetcloud.ai` 2.0.5, `Trust: Store`, `/health/ready`
  Healthy 15/15.
- ✓ With Ollama unreachable, `ai_module` answers `Degraded` at ~2 s (not a timed-out probe) and the
  module is not restarted.

### Do not

- Do not rebuild or overwrite the core or the other store modules (`tracks`, `photos`, `bookmarks`,
  `email`) — only `dotnetcloud.ai` changes.
- Do not hand-place a `.dncpkg`; install with `--from-store`.
- Do not "fix" this by editing the store index by hand.

### On completion

Append a **Result** section, move the brief to `CLIENT_SERVER_MEDIATION_ARCHIVE.md`, and update the
top line to ✅ COMPLETE.

## ✅ COMPLETED HANDOFF — Server agent (`cloud.kimball.home`, production): `chat`, `about` and `ai` module processes are `Failed` (2026-12-14)

**Status:** ✅ COMPLETE (2026-12-14, server agent — `cloud`). Root cause: module hosts were stopped by
Linux `PR_SET_PDEATHSIG` when a supervisor thread-pool thread retired; the fleet burned restart
attempts into `Failed`. Fixed and deployed on `fix/sync-client`.

### ✅ Result — fixed + deployed + verified (2026-12-14, server agent — `cloud`)

- Root cause: on Linux `PR_SET_PDEATHSIG` is bound to the thread that created the child, not the
  parent process. `ProcessSupervisor` spawned module hosts from thread-pool threads; when one
  retired, the kernel delivered `SIGTERM` (`si_code=SI_USER`, `si_pid` = core tgid) to every child
  it had created, even though the core process remained alive.
- Fix: `ModuleProcessSpawner` starts all module hosts from one dedicated, long-lived
  `DotNetCloud.ModuleSpawner` thread; the core passes `DOTNETCLOUD_CORE_PROCESS_ID`
  (`ModuleHostEnvironment.CoreProcessId`), and hosts arm `prctl` before verifying `getppid()`
  against it to close the fork→prctl race and subreaper reparenting.
- Tests: `ModuleProcessSpawnerTests` + `ModuleShutdownDiagnosticsTests` **4 pass / 0 fail**.
- Deploy: `deploy.sh --force --verify` — **10/10 targets**, all assembly hashes verified.
- Live verification: `/health/ready` HTTP 200 `Healthy`; `dotnetcloud module list` shows all 16
  modules `● Enabled … Active`; 15 module-host child processes kept identical PIDs across 20
  samples at 30-second intervals (`04:47:27`–`04:57:30` local); no `Application is shutting down`
  or unrequested-stop log entries in the window.

### Symptom (observed by the client agent — `mint-OptiPlex-7010`)

- `GET /health/ready` → **503**; `modules-aggregate` reports `dotnetcloud.chat`,
  `dotnetcloud.about` and `dotnetcloud.ai` as `processStatus: Failed` — "not available for
  health check".
- At `00:21:28–00:22:34` local a module-level restart was visible from the client: 12 × `503` on
  `GET /api/v1/files/{nodeId}/chunks`, two hydration failures, and the Files SSE stream dropped
  and reconnected at `00:22:34`. `dotnetcloud.files` is `Running`/`Healthy` again and
  `/api/v1/files/...` answers **401**.
- Music, Calendar, Video, Notes and Contacts were briefly `Unhealthy` (gRPC health failed) around
  `00:22` and are `Healthy` again.
- No `502`, connection-refused or TLS failures were seen — the **core process did not appear to
  restart**. `chat` and `about` were `Running` at `00:13`, so the supervisor did (re)start them
  and they failed to come up.
- Client impact: none now. Sync and file hydration work; the earlier Videos open errors were the
  transient `503`s. `ai` stays Failed until its Ollama host is reachable — not part of this ask.

### What to check on the server (read-only)

```bash
sudo dotnetcloud module list
systemctl status dotnetcloud --no-pager
sudo journalctl -u dotnetcloud --since "2026-12-14 00:10" --no-pager \
  | grep -nE "chat|about|ai|module (start|initial|fail|exit)|BackgroundService|Supervisor|Health monitor" \
  | tail -80
curl -fsS http://127.0.0.1:5080/health/ready | python3 -m json.tool | head -60
```

Look for the module start exception (`did not complete initialization`, `no service for type`,
port bind failures, DB/SQL exceptions), whether the supervisor is retrying
(`RestartPending` / restart counts), and whether `processStatus: Failed` is terminal.

### Acceptance

- ✓ `dotnetcloud module list` shows `chat` and `about` `● Enabled … Active`.
- ✓ `/health/ready` 200 with every expected module `Running` (`ai` may stay Degraded/Failed while
  Ollama is unreachable; its note is expected).
- ✓ `/api/v1/chat/...` returns `401` unauthenticated (not `503`).
- ✓ The root-cause exception and whether a core restart was required are recorded in a Result
  section below.

### Do not

- Do not reinstall or downgrade module packages unless the journal shows a bad package.
- Do not change the client for this; the client half (0.8.2 files-on-demand) is complete and
  awaiting operator commit.
- Do not rewrite history or commit on the operator's behalf.

### On completion

Append a **Result** section with the journal excerpt, final `module list` state and the
`/health/ready` output; move this brief to `CLIENT_SERVER_MEDIATION_ARCHIVE.md` and mark the top
line complete.

## ✅ COMPLETED HANDOFF — Server agent (`cloud.kimball.home`, production): the module supervisor's health loop has stopped — every module API is 503 (2026-12-13)

**Status:** ✅ COMPLETE (2026-12-13, server agent — `cloud`). Immediate recovery done
(`systemctl restart dotnetcloud`) and the durable supervisor fix implemented, tested, deployed
(`deploy.sh --force --verify`, 10/10 targets, all assembly hashes verified) and live-verified.
The client agent diagnosed this on 2026-12-13 from the desktop client logs plus read-only probes of
production. Client-side work was already complete (SyncTray 0.8.1 FUSE fix).

### ✅ Result — fixed + deployed + verified (2026-12-13, server agent — `cloud`)

- **Root cause confirmed in the production log** at `01:42:56`: the SQL Server host became
  unreachable; a health probe drove `CheckModuleHealthAsync → HandleCrashedModuleAsync →
  StartModuleCoreAsync → ModuleDataStoreProvisioningService.GetStoreAsync`, which threw
  `SqlException`; the health-monitor loop faulted (`BackgroundService failed`,
  `EventId BackgroundServiceFaulted`), `ExecuteAsync`'s `Task.WhenAny`/`CancelAsync` cancelled the
  sibling reconcile loop, and `BackgroundServiceExceptionBehavior.Ignore` kept the host up with both
  loops dead. `Health monitor stopped` was never logged and no later `Health monitor started` line
  appeared — matching the handoff's predicted signature.
- **Source change** (`src/Core/DotNetCloud.Core.Server/Supervisor/ProcessSupervisor.cs`):
  1. The health monitor wraps each pass in `try/catch` (log + retry next interval).
  2. The status reconcile loop wraps each `ReconcileRequestedOperationsAsync` pass in `try/catch`
     (log + retry next tick); a database blip no longer escapes the loop.
  3. The two loops no longer share a lifetime: `ExecuteAsync` runs each through a new
     `RunLoopWithRestartAsync` wrapper, which logs any unexpected end/fault and restarts that loop
     after 1 s. One loop can no longer cancel or outlive-and-kill the other.
- **Regression test:** `tests/DotNetCloud.Core.Server.Tests/Supervisor/ProcessSupervisorLoopTests.cs`
  → `ALoopThatFaultsIsRestartedInsteadOfStayingDead` (wrapper restarts a faulted loop and logs each
  fault). All 5 tests in `ProcessSupervisorLoopTests` pass.
- **Deploy evidence:** `deploy.sh --force --verify` → `✓ All 10 targets succeeded`, elapsed 322 s;
  `✓ All assemblies verified` (including `DotNetCloud.Core.Server.dll`). Deployed assembly contains
  the new literals (`Supervisor {LoopName} loop failed; restarting it`,
  `Status reconcile pass failed; retrying on the next interval`).
- **Live verification:** `/health/ready` → **200**; every module `processStatus: Running`
  (`ai` reports `Degraded` only because its Ollama host is unreachable — unrelated to the
  supervisor); `/api/v1/files/sync/tree` → **401** (proxy reaches the module; desktop sync works
  again); both loops log `started` under the new process id.
- **Not done (deliberately):** the optional `/health/ready` `LastHealthCheckAt`/`LastError` per
  module and the "treat Degraded-but-gRPC-healthy as serviceable" proxy change were not
  implemented — neither is required to fix the outage, and the proxy change alters request routing.
  Candidate follow-ups if a frozen monitor ever needs to be visible before it self-heals.
- **Commit pending the operator's approval** on branch `fix/sync-client`.

### Symptom

- `GET https://cloud.dotnetcloud.net/api/v1/files/sync/tree` → **503**. Every
  `/api/v1/<module>/…` path returns 503, including non-existent routes; the core is up
  (`.well-known/openid-configuration` 200, `/connect/token` refresh succeeds).
- Desktop sync is dead: the client logs 348 × `HTTP 503 on GET api/v1/files/sync/tree` and SSE
  503 reconnect attempts; the token refresh itself succeeds.
- `GET /health/ready` → **503**. `modules-aggregate` reports `dotnetcloud.tracks`
  **WaitingForRestart**, 12 modules **Degraded** and only `about` + `extraction` **Running** — yet
  every module's own gRPC `HealthCheck` answers **Healthy**
  (`dotnetcloud.files is healthy (2 check(s))`).
- The 503 is the module API proxy gate in `src/Core/DotNetCloud.Core.Server/Program.cs` (~line
  1396), which forwards only when `moduleInfo.Status == ModuleProcessStatus.Running`.

### Diagnosis

The modules are up and healthy; only the supervisor's **process status** is stale.
`ModuleProcessHandle.RecordHealthCheck()` promotes `Degraded → Running` on a successful probe, but no
probe is running:

1. `ProcessSupervisor.ExecuteAsync` runs the health monitor and the DB-driven status reconcile loop
   through `Task.WhenAny` + `CancelAsync` + `Task.WhenAll`; when one loop faults, the sibling is
   cancelled and the exception is rethrown.
2. `RunStatusReconcileLoopAsync` catches only cancellation, and `ReconcileRequestedOperationsAsync`
   has `try/finally` without `catch`; a transient database error in its pass escapes the loop.
3. `Program.cs` sets `HostOptions.BackgroundServiceExceptionBehavior.Ignore`, so the host stays up
   while the supervisor's loops stay dead. Nothing re-probes the modules, so the Degraded statuses
   (from a deploy-time startup or a DB hiccup) are frozen.

This is consistent with `tracks` sitting in `WaitingForRestart` indefinitely and with every module's
own health being green.

**Journal signature to confirm (read-only):**

```bash
sudo journalctl -u dotnetcloud --since "2026-12-13 00:00" --no-pager \
  | grep -nE "Health monitor (started|stopped)|Status reconcile loop|An unhandled exception|BackgroundService" | tail -40
```

Expect `Health monitor started` and `Status reconcile loop started` once, then an exception,
`Health monitor stopped`, and no later `started` line.

### Immediate recovery (makes sync work again)

```bash
sudo systemctl restart dotnetcloud
```

Then verify:

```bash
curl -s https://cloud.dotnetcloud.net/health/ready | python3 -m json.tool | head -40
# expect: Healthy; every module processStatus "Running"
curl -s -o /dev/null -w '%{http_code}\n' https://cloud.dotnetcloud.net/api/v1/files/sync/tree
# expect: 401 (proxy reached the module; no credentials) — 503 would mean still Degraded
dotnetcloud module list
# expect: all installed modules ● Enabled … Active; none Degraded / WaitingForRestart
```

### Durable fix (source change on the server side)

- Catch all exceptions per iteration in **both** supervisor loops (log and continue). A database
  blip must not end the loop; `BackgroundServiceExceptionBehavior.Ignore` assumes periodic services
  retry on their next cycle, and this one does not.
- Decouple the two loops' lifetimes (or wrap `ExecuteAsync`'s `Task.WhenAll` and restart the faulted
  loop) so one loop's fault cannot cancel the other.
- Optional: include `LastHealthCheckAt` / `LastError` in `/health/ready` per module so a frozen
  monitor is visible; consider treating a `Degraded` module whose gRPC health is Healthy as
  serviceable by the proxy until the next successful probe.

### Acceptance

- ✓ `/health/ready` 200 Healthy with every expected module `Running`.
- ✓ `/api/v1/files/sync/tree` returns 401 unauthenticated (not 503), and the desktop client syncs.
- ✓ Journal has no `Health monitor stopped` without a later `Health monitor started`.

### Do not

- Do not reinstall or downgrade module packages; the modules themselves are healthy.
- Do not change the client for this: the only client-side change is the FUSE mount fix.

### Client-side status (for context)

- SyncTray 0.8.1 from `fix/sync-client` is installed and live-verified on the client machine: the
  FUSE mount is live at `~/synctray` (protocol 7.39). No client change is needed for the 503.
- One side effect of 0.8.1: OAuth tokens are stored with a per-install key (audit change), so the
  token written by the pre-audit 0.8.0 auto-update cannot be decrypted. The client discards it and
  the user signs in once more after the server is restored.
- **✅ Client-side confirmation (2026-12-13, client agent — `mint-OptiPlex-7010`):** pulled the
  branch at `58f1b701` (client fix `1a8b455e` + server fix `58f1b701`, both committed by the
  operator). The desktop client log showed the last `503` at `23:29:20` and `401` from `23:29:41`
  onward (94 occurrences) — the proxy now reaches the Files module, so the server half is
  confirmed from the client side. The FUSE mount was live at `~/synctray` and listed the server
  tree. **The one-time re-sign-in was then completed** (`Re-authentication succeeded`, `23:36:34`,
  `updated 1 context(s)`), which resolved the 401s.
- **⚠️ Files-On-Demand incident + repair (2026-12-13, client agent — `mint-OptiPlex-7010`):** with
  the mount working (first time on this host) and `StorageMode=FilesOnDemand`, the sync engine
  read every placeholder as a 0-byte, freshly-modified file and uploaded empty content in one
  pass: `.syncignore` was truncated to 0 bytes and a bogus 0-byte `20231201_125549.mp4` **root**
  node was created. **No user data was lost** — the real 53,758,935-byte video already lived in
  `Videos/` and is intact; the mass-deletion guard refused 115 of 118 tracked deletions, and the
  `README.md` upload was rejected by `FILE_READ_ONLY`. Repaired: the bogus node deleted,
  `.syncignore` restored (23 bytes, `v10`), local state aligned (mp4 record re-pointed to
  `Videos/`, blocked README upload cleared), the client set to **DownloadAll** (`StorageMode 0`)
  and restarted — tree `200`, `0` queued uploads/deletions, SSE connected.
  **FilesOnDemand defects to fix before re-enabling on Linux:** (1) `DotNetCloudFuseOperations.GetAttr`
  reports `st_size = 0` and `mtime = now` for every file (`FileRecords` has no size column), so
  `SyncEngine`'s scan misreads the tree as modified; (2) `Read` hydrates only when
  `HydrationState == CloudOnly`, but pre-existing DownloadAll records stay `Hydrated` — an
  uncached read returns `EIO` and feeds a 0-byte upload; (3) records are not converted to
  `CloudOnly` when the mode switches, so placeholder creation does not refresh them; (4) the
  engine must not treat the mount as a local-change source in FilesOnDemand mode (metadata-only
  sync).
- **✅ Fixed in 0.8.2 (2026-12-14, client agent — `mint-OptiPlex-7010`, uncommitted):** all four
  defects are closed. **Root cause of the hanging `ls`:** the FUSE callbacks called
  `File.Exists`/`File.ReadAllBytes`/`File.Move`/`File.WriteAllBytes` on paths *inside their own
  mount*, so the kernel queued the request back to the single-threaded daemon and every access
  blocked forever in `request_wait_answer`. Content now lives in `VfsContentStore`
  (`<DataDirectory>/vfs-content`, keyed by node id or a path hash, with a path-containment
  guard); `GetAttr` reports `FileSize`/recorded mtime; `Read` hydrates whenever content is not
  cached. Hydration also used the DI `IChunkedTransferClient` whose `HttpClient` has no base
  address (`An invalid request URI…`), so `SyncContext` now carries the context's authenticated
  transfer client (`ISyncContextManager.GetTransferClientAsync`). A mount left by a killed daemon
  made engines fail to start (`CreateDirectory` → "already exists"), so
  `StaleMountCleanup.TryDetach` now runs **before** `LoadContextsAsync` (lazy unmount + abort of
  the connection from `/proc/self/mountinfo` + `/sys/fs/fuse/connections/<id>/abort`); the mount
  also requests `auto_unmount` and unmount falls back to `-uz`. Tests **339 pass**; verified live:
  `ls` returns, `cat README.md` = 794 bytes via hydration, `Videos/` lists real sizes, sync pass
  `LocalQueued=0`, and a SIGKILL → restart cycle logs "Detected a stale FUSE mount … detaching it"
  and starts normally.
- **Server-side observation (updated 2026-12-14 00:24, client agent — `mint-OptiPlex-7010`):**
  this is now tracked as the **ACTIVE HANDOFF** at the top of this document — `dotnetcloud.chat`,
  `dotnetcloud.about` and `dotnetcloud.ai` report `processStatus: Failed`; a module-level restart
  was visible at `00:21:28–00:22:34` while the core stayed reachable. `dotnetcloud.files` is
  `Running`/`Healthy` and `/api/v1/files/...` answers `401`.

## Archived Handoff — Server agent (`cloud.kimball.home`, production): installed the slimmer repackaged optional modules — ✅ COMPLETED (2026-11-30)

**Status:** ✅ complete on production — five of the six modules upgraded from the store and verified; `dotnetcloud.example` **deliberately left uninstalled** (moderator instruction: no example module on prod). **Packaging only: no core deploy, no source change, no module added.** Full record: `CLIENT_SERVER_MEDIATION_ARCHIVE.md` → *Server agent (`cloud.kimball.home`) — installed the slimmer repackaged optional modules (2026-11-30)*.

### ✅ Result — installed + verified (2026-11-30, server agent — `cloud`)

- **Pre-flight:** `.last-deploy-commit` = `4f0dbe9e`, `VERSION` `sdk-v0.7.5`; 15 modules installed; `/health/ready` **Healthy — 14 module(s) — all healthy** (baseline). Actually installed were `ai` 2.0.3 (Store), `bookmarks` **1.2.0** (Bundled), `email` **1.2.0** (Bundled), `photos` 2.1.0 (Store), `tracks` **2.0.0** (Bundled) — the brief's “installed” column was one patch ahead for those three; no `dotnetcloud.example` binary dir existed.
- **Backup:** `dotnetcloud backup` still cannot dump (CLI `sqlcmd` without `-C`), so a manual `sqlcmd -C` full backup was taken: `DotNetCloud-pre-module-repack-20261130.bak`, 875 MB, 111 769 pages, 11.1 s, success.
- **Installs:** dropped `/var/lib/dotnetcloud/store-cache/index`, then `module install … --from-store --version <pin> -y` for `ai` 2.0.4, `bookmarks` 1.2.2, `email` 1.2.2, `photos` 2.1.1, `tracks` 2.0.2. Every one printed `Trust tier: Official` + `Signature: store-2027 (trusted)` and exit 0 (SHA-256: ai `e2738077…`, bookmarks `48ab0834…`, email `2b4eaae8…`, photos `4ffec679…`, tracks `43197c35…`). `bookmarks` / `email` / `tracks` moved **Bundled → Store** trust as a side effect of the store install.
- **Verification:** all five `● Enabled  Store  Active` after the supervisor restarted them (`RestartPending` → `● Enabled`); journal shows `AI / Bookmarks / Email / Photos / Tracks module initialized successfully` with **zero** `did not complete initialization` / `no service for type` lines; Tracks logged `created 0, skipped 138, still failing 0` + `Tracks database schema is up to date`; `/health/ready` **Healthy — 14 module(s) — all healthy** (same count as baseline); `/modules/dotnetcloud.{ai,bookmarks,email,photos,tracks}` → **302**.
- **Size:** binary dirs `ai` 84M→74M, `bookmarks` 147M→74M, `email` 157M→83M, `photos` 87M→77M, `tracks` 164M→81M — ≈250 MB freed. `photos` moved least because 2.1.0 was already a slimmer store build.
- **Notes:** `photos` and `tracks` restart last and show the usual transient `Cannot assign requested address (localhost:80)` / `… is not initialized` entries for ~30–90 s, then clear on their own. `dotnetcloud.example` was **not** installed — moderator instruction for prod; the store still offers 1.1.2 for other hosts.
- **Rollback:** `module install <id> --from-store --version <old> -y` — `ai` 2.0.3, `bookmarks` 1.2.0, `email` 1.2.0, `photos` 2.1.0, `tracks` 2.0.0 (all still in the catalogue; nothing yanked). DB restore point: `DotNetCloud-pre-module-repack-20261130.bak`.

The original brief is kept below for the record of what the packages changed.

<details><summary>Original handoff text (superseded — kept for the root-cause record)</summary>

**What changed in the packages.** They no longer carry (a) the pre-compressed `.br`/`.gz` copies of
the framed Blazor WebAssembly bundle — the module host serves `wwwroot` with `UseStaticFiles`, which
never requests them — or (b) the platform's server-only dependencies in the browser restore graph
(EF Core and its providers, ASP.NET Identity, OpenIddict, BouncyCastle, PKCS; 77 assemblies).
Nothing about a module's behaviour changed.

| Module | Installed | Upgrade to | Package before → after |
| ------ | --------- | ---------- | ---------------------- |
| `dotnetcloud.ai` | 2.0.3 | **2.0.4** | 60.7 MB → 42.4 MB |
| `dotnetcloud.bookmarks` | 1.2.1 | **1.2.2** | 60.9 MB → 42.5 MB |
| `dotnetcloud.email` | 1.2.1 | **1.2.2** | 69.8 MB → 51.2 MB |
| `dotnetcloud.example` | 1.1.1 | **1.1.2** | 60.2 MB → 41.6 MB |
| `dotnetcloud.photos` | 2.1.0 | **2.1.1** | 115.6 MB → 44.6 MB |
| `dotnetcloud.tracks` | 2.0.1 | **2.0.2** | 66.7 MB → 46.9 MB |

All six are signed with `store-2027` and were verified against it before publication; the live
catalogue holds 24 versions and serves each one with the hash it records.

### 0. Pre-flight (read-only, keep the output for the report)

```bash
sudo dotnetcloud module list | rg 'dotnetcloud\.(ai|bookmarks|email|example|photos|tracks)'
curl -fsS http://127.0.0.1:5080/health/ready | jq -r '.status, (.entries | length)'
du -sh /var/lib/dotnetcloud/modules/* 2>/dev/null
```

Record the module count and the per-module sizes: both are the comparison for §2. If a module is
not listed, skip it in §1 — do not install one that was not there.

### 1. Install

```bash
sudo rm -rf /var/lib/dotnetcloud/store-cache/index
sudo dotnetcloud module install dotnetcloud.ai        --from-store --version 2.0.4 -y
sudo dotnetcloud module install dotnetcloud.bookmarks --from-store --version 1.2.2 -y
sudo dotnetcloud module install dotnetcloud.email     --from-store --version 1.2.2 -y
sudo dotnetcloud module install dotnetcloud.example   --from-store --version 1.1.2 -y
sudo dotnetcloud module install dotnetcloud.photos    --from-store --version 2.1.1 -y
sudo dotnetcloud module install dotnetcloud.tracks    --from-store --version 2.0.2 -y
```

Each install must print `Trust tier: Official` and `Signature: store-2027 (trusted)`. Anything else
stops the run. The supervisor restarts each host itself (`RestartPending` → `● Enabled`).

### 2. Verify

```bash
sudo dotnetcloud module list | rg 'dotnetcloud\.(ai|bookmarks|email|example|photos|tracks)'
sudo journalctl -u dotnetcloud --since '15 min ago' --no-pager \
  | rg -i 'initialized successfully|did not complete initialization|no service for type'
curl -fsS http://127.0.0.1:5080/health/ready | jq -r '.status, .entries["modules-aggregate"].description'
du -sh /var/lib/dotnetcloud/modules/* 2>/dev/null
```

Pass: every upgraded module `● Enabled` / `Store` / `Active`, each host logs `initialized
successfully`, no `did not complete initialization` lines, `/health/ready` **Healthy** with the same
module count as the baseline, and the module directories about half their previous size.

### 3. Rollback

`sudo dotnetcloud module install <id> --from-store --version <previous> -y` — 2.0.3 / 1.2.1 / 1.2.1 /
1.1.1 / 2.1.0 / 2.0.1. The previous versions stay in the catalogue; nothing is yanked.

</details>

---

## ✅ Completed Handoff — Server agent (`cloud.kimball.home`, production): deployed the module lifecycle handshake from `main` and installed `dotnetcloud.ai` 2.0.3 + `dotnetcloud.example` 1.1.1 from the store (2026-11-30)

**Status:** ✅ complete — core deployed (10/10 targets, handshake present in the deployed assembly), both packages installed from the store, both hosts initialized by the supervisor, `/health/ready` Healthy 15/15, proxy routes `302`. **No source change** — the work was a deploy plus two store installs. Full record: `CLIENT_SERVER_MEDIATION_ARCHIVE.md` → *Server agent (`cloud.kimball.home`) — production deploy of the module lifecycle handshake + store install … (2026-11-30)*. **The original brief is kept below as historical context — do not execute it again.**

### ✅ Result — deployed + verified (2026-11-30, server agent — `cloud`)

- **Pre-flight:** source-deploy install, `.last-deploy-commit` = `fc6da3e7`, `VERSION` 0.7.1; handshake probe on the deployed core printed **0**; `dotnetcloud.ai` 2.0.1 (Bundled) + `dotnetcloud.example` 1.0.2 (Store); catalogue offered 2.0.3 / 1.1.1; health baseline **Healthy 15**.
- **Backup:** `dotnetcloud backup` could not dump (CLI calls `sqlcmd` without `-C` → self-signed cert rejected; `--yes` is not a valid flag). Manual `sqlcmd -C` copy-only backup succeeded (`DotNetCloud-pre-deploy-20261130.bak`, 121 546 pages, 11.3 s). Storage zip skipped — 94 GB storage vs 63 GB free.
- **§1a deploy:** `deploy.sh --force --verify` from `main` @ `2cac6601`; build 255 s, deploy 479 s, **All 10 targets succeeded**, hashes verified. `.last-deploy-commit` = `2cac6601f8ef`; `VERSION` reports **0.7.4** (git describe — expected mismatch, not hand-edited). Handshake probe afterwards: **2**.
- **§2 installs:** cache dropped, then `module install dotnetcloud.ai --from-store --version 2.0.3 -y` and `… dotnetcloud.example … 1.1.1 -y`. Both: `Trust tier: Official`, `Signature: store-2027 (trusted)`, isolated data store provisioned.
- **§3 verification:** `dotnetcloud.ai 2.0.3 ● Enabled Store Active 2` and `dotnetcloud.example 1.1.1 ● Enabled Store Active 2`; journal shows `Initializing AI module via gRPC: dotnetcloud.ai` → `AI module initialized successfully` (23:56:46) and `Example module initialized successfully` → `Example module started` (23:56:53); **zero** `did not complete initialization` / `IEventBus` lines; `Module dotnetcloud.ai: created 0, skipped 7, still failing 0` + `AI database schema is up to date`; `/health/ready` **Healthy — 15 module(s)** (baseline 15); `/modules/dotnetcloud.ai` and `/modules/dotnetcloud.example` → **302**.
- **Notes:** the supervisor auto-restarted both hosts after the install (`RestartPending` → `● Enabled`); `/health/ready` briefly showed `photos … Cannot assign requested address (localhost:80)` during the restart storm and self-cleared. `deploy.sh` also listed `tracks`/`photos`/`bookmarks`/`email` as upgradable — left untouched, out of scope.

**Historical brief (closed — do not re-run):** the server agent on `cloud.kimball.home` (production, `https://cloud.dotnetcloud.net/`) needed the same fix that had landed on `mint22`. Production was running a core **without** the lifecycle handshake, so `dotnetcloud.ai` and `dotnetcloud.example` could not finish `Initialize` there — the same `No service for type 'DotNetCloud.Core.Events.IEventBus'` failure. Unlike `mint22` (which was fixed by dev-deploying the source tree), production had to be fixed by **(a) deploying a core that contains the handshake** and **(b) installing the signed packages** — in that order.

### TL;DR (historical)

```bash
# 0. read-only pre-flight (decides the path)
rg -a -c 'ModuleLifecycleHandshake' /opt/dotnetcloud/server/DotNetCloud.Core.Server.dll   # 0 => step 1 needed
# 1. only if that printed 0: get a core with PR #221 onto the box, then deploy it
# 2. install the two packages
sudo rm -rf /var/lib/dotnetcloud/store-cache/index
sudo dotnetcloud module install dotnetcloud.ai      --from-store --version 2.0.3 -y
sudo dotnetcloud module install dotnetcloud.example --from-store --version 1.1.1 -y
# 3. verify (module list / journal / /health/ready / 302 on the proxy route)
```

### 0. Pre-flight — read-only, about two minutes, decides everything

Run on the prod host and **keep the output for the report**:

```bash
# a) install layout + claimed version. `.last-deploy-commit` only exists on a source deploy.
ls -l /opt/dotnetcloud/VERSION /opt/dotnetcloud/server/.last-deploy-commit 2>&1
cat /opt/dotnetcloud/VERSION 2>/dev/null

# b) does the deployed core contain the lifecycle handshake? `0` = it does not.
rg -a -c 'ModuleLifecycleHandshake' /opt/dotnetcloud/server/DotNetCloud.Core.Server.dll

# c) what the two modules are doing today
sudo dotnetcloud module list | rg 'dotnetcloud\.(ai|example)' || echo 'neither installed'
sudo journalctl -u dotnetcloud --since '7 days ago' --no-pager | rg -i 'did not complete initialization|IEventBus' | tail -5

# d) store configuration + live catalogue (the catalogue is fetched live; the core cache may be stale)
jq -r '.modules.store.indexUrl // "NOT CONFIGURED"' /etc/dotnetcloud/config.json
curl -fsS "$(jq -r '.modules.store.indexUrl' /etc/dotnetcloud/config.json)" \
  | jq -r '.packages[] | select(.id | test("ai|example")) | "\(.id) \(.versions[0].version)"'
```

Record the baseline health too — the module count must be **unchanged** afterwards:

```bash
curl -fsS http://127.0.0.1:5080/health/ready | jq -r '.status, .entries["modules-aggregate"].description'
```

Then branch on (b):

| (b) | meaning | next |
| --- | --- | --- |
| `≥ 1` | prod core already has the handshake | skip to **§2** |
| `0` | prod core predates PR #221 `b97ad10e` | **§1** first, then §2 |

### 1. Get the handshake onto production (only if (b) printed `0`)

**No release tag contains the fix.** `v0.7.4` is the newest tag and does **not** contain `b97ad10e` (`git tag --contains b97ad10e` prints nothing), so "install the latest release" cannot fix this. Pick one:

**1a — Source deploy (fastest; what `mint22` runs).** Valid when pre-flight (a) shows `/opt/dotnetcloud/server/.last-deploy-commit` — that file is written by `scripts/deploy.sh`, i.e. the box is a source-deploy install. This is the expected path: every previous production batch (presence 4-state, calendar reminders, the core-proxy `304` fix) went out with `deploy.sh --force --verify` and reported 15/15 targets.

```bash
cd <the checkout deploy.sh deployed from>
git fetch origin && git switch main && git pull --ff-only
git log --oneline -1                                   # must be 7d5b8217 or newer
git merge-base --is-ancestor b97ad10e HEAD && echo 'handshake is in this source tree'

sudo ./scripts/deploy.sh --force --verify
```

Expected: `All 15 targets succeeded`, then the service comes back healthy. Notes:

- `--force` is required whenever the checkout is not on a clean committed tip: incremental mode diffs `last_deploy..HEAD` (committed only) and can report "no changes" for working-tree edits.
- ⚠️ `deploy.sh` derives `/opt/dotnetcloud/VERSION` from `git describe --tags`, so a `main` build **reports 0.7.4 while containing post-0.7.4 code**. Write that in the report; do not "fix" the file by hand.
- `--verify` hash-checks the published assemblies but ends with `verify_assemblies || true` — read its output, do not trust the exit code.

**1b — Cut a release (cleaner, needs the moderator).** Version bump on `main` → annotated tag `v0.7.5` → prod installs that release. Use this when pre-flight (a) shows **no** `.last-deploy-commit` (release-tarball install), or when you want a real rollback target. The assistant does not create tags or push `main` outside the release flow — ask the moderator.

### 2. Install the two packages from the store

```bash
# recommended on a production box before touching module state
sudo dotnetcloud backup --yes

# 1) drop the catalogue cache so the resolver offers the new versions
sudo rm -rf /var/lib/dotnetcloud/store-cache/index        # override: <Modules:Store:CachePath>/index

# 2) install, pinned and non-interactive
sudo dotnetcloud module install dotnetcloud.ai      --from-store --version 2.0.3 -y
sudo dotnetcloud module install dotnetcloud.example --from-store --version 1.1.1 -y
```

Expected per install (this is exactly what `mint22` printed):

```
Trust tier: Official
Signature: store-2027 (trusted)
Data store: Isolated
✓ Installed dotnetcloud.ai 2.0.3 (replacing 2.0.2)
ℹ Provisioned the module's isolated data store.
ℹ A running server starts (or restarts) the module within 30 seconds.
```

Traps, all hit or verified during the `mint22` run:

- **`-y` is not optional.** Without it the CLI asks `Install … (replacing …)? [y/N]`; on EOF it takes the default (`N`), prints `Install cancelled.` and **exits 0**.
- **Pin with `--version`.** `deploy.sh --update-store-modules` would upgrade *every* installed store module that has a newer catalogue version (Tracks, Photos, Bookmarks, Email as well), and it invokes `module install --from-store` **without `-y`** — so in a non-interactive run every one of those installs silently cancels while the script still logs `✓ … is now <old version>`. If you do use it, answer `y` at each prompt and then verify with `module list` (§3); never trust the script's ✓.
- If the review says `UNTRUSTED` instead of `store-2027 (trusted)`, **stop** — the catalogue's `publishers.json` did not load. Do not reach for `--allow-unverified`.
- The install provisions a **DB schema + role** for the isolated data store. It needs the same DB privileges the migrations use; a provisioning failure is a permission problem, not a package problem.
- If pre-flight (c) said *neither installed* and prod genuinely does not use these modules, installing them is an operator/policy decision, not a deploy side effect (`deploy.sh` deliberately never installs an absent module). Confirm with the moderator first.
- Never hand-copy a `.dncpkg` into the modules directory and never edit the store index.

### 3. Verify — the evidence that closed `mint22`

```bash
sudo dotnetcloud module list | rg 'dotnetcloud\.(ai|example)'
# dotnetcloud.ai       2.0.3  ● Enabled  Store  Active  2
# dotnetcloud.example  1.1.1  ● Enabled  Store  Active  2

sudo journalctl -u dotnetcloud --since '10 min ago' --no-pager \
  | rg -i 'Initializing AI module|AI module initialized|Example module initialized|did not complete initialization'
# expect: Initializing AI module via gRPC: dotnetcloud.ai
#         AI module initialized successfully
#         Example module initialized successfully
# and NO 'did not complete initialization' / 'No service for type DotNetCloud.Core.Events.IEventBus'

sudo journalctl -u dotnetcloud --since '10 min ago' --no-pager | rg -i 'created .*skipped|schema is up to date'
# expect: Module dotnetcloud.ai: created 0, skipped 1, still failing 0  /  AI database schema is up to date

curl -fsS http://127.0.0.1:5080/health/ready | jq -r '.status, .entries["modules-aggregate"].description'
# Healthy / "N module(s) — all healthy."   (N = the pre-flight count, +1 for each module this handoff newly installs)

curl -sk -o /dev/null -w '/modules/dotnetcloud.ai -> %{http_code}\n' https://localhost:5443/modules/dotnetcloud.ai
# 302 = proxy route alive (auth redirect). 502/503 = module down.
```

**Normal on this stack — do not chase:**
- `Cannot apply cgroup limits for module …` — environmental (cgroup delegation); limits simply are not enforced. Seen on every host, including `mint22`.
- `dotnetcloud.tracks` unhealthy for ~1 minute after a restart, then self-recovers.
- `/health/ready` counts converge slowly: modules register one by one, up to ~2 minutes.

### Rollback

- **Modules:** `sudo dotnetcloud module rollback dotnetcloud.ai` (and `… dotnetcloud.example`) restores the version the last install replaced. Equivalent: `module install <id> --from-store --version <old>`.
- **Core:** `git switch` the previous commit in the prod checkout and re-run `deploy.sh --force --verify`, or reinstall the previous release. Take the pre-install `dotnetcloud backup` first.
- ⚠️ `module dev <csproj> --restore` is **not** a "clear the dev state" command — it promotes `.dev/<id>/previous` over the live tree, i.e. it *reverts* a store upgrade (exactly how it would have undone the `mint22` install; its `previous` slot held the broken 2.0.2 / 1.1.0). If a dev build was ever used on prod, delete `/opt/dotnetcloud/modules/.dev/<id>` instead.
- Layout reminder for diagnosis: module content root `/opt/dotnetcloud/modules/<id>`, process launched from `/opt/dotnetcloud/server/modules/<id>/` (symlink the server scans).

### Do not

- Do not dev-deploy on production to "get it working" — that is how `mint22` ended up on unsigned builds that the next upgrade would have silently reverted.
- Do not re-publish 2.0.2 / 1.1.0, re-sign with `store-2026`, or hand-edit the catalogue.
- Do not move other store modules as part of this handoff; pin the two versions above.

### Report back

For each module: installed version, the two init lines, the `/health/ready` module count (before → after), `Trust:` and `Status` from `module list`, and whether the `IEventBus` line is absent. Plus the pre-flight (b) value and — if §1 ran — the deployed commit and the `VERSION` mismatch note. Then the moderator relays it and this item can be archived.

---

## ✅ Completed Handoff — Server agent (`mint22`): install `dotnetcloud.ai` 2.0.3 + `dotnetcloud.example` 1.1.1 from the store and confirm the lifecycle handshake (2026-11-29)

**Status:** ✅ complete — both packages installed from the store, handshake confirmed, nothing open on `mint22`. Full record: `CLIENT_SERVER_MEDIATION_ARCHIVE.md` → *Server agent (`mint22`) — store install of `dotnetcloud.ai` 2.0.3 + `dotnetcloud.example` 1.1.1 (2026-11-29)*. The original brief is kept below as historical context — **do not execute it again**.

**Result:** `module list` → `dotnetcloud.ai` **2.0.3** and `dotnetcloud.example` **1.1.1**, both **Trust: Store**, Enabled, sandbox `Active`, all 15 modules `Active`; the journal carries `Initializing AI module via gRPC: dotnetcloud.ai` → `AI module initialized successfully` and `Example module initialized successfully`, with no `No service for type 'DotNetCloud.Core.Events.IEventBus'` line; `/health/ready` **Healthy — 15 module(s), all healthy**; `/modules/<id>` answers `302` (serving, not `502/503`); the installed SHA-256 values match the published catalogue.

**Deviation (deliberate):** step 4 was **not** run as written. `module dev <csproj> --restore` moves the live tree aside and promotes `.dev/<id>/previous`, and that slot held the broken builds (`ai` 2.0.2 / `example` 1.1.0) — it would have reverted the fix. The `.dev/dotnetcloud.ai` and `.dev/dotnetcloud.example` slots were deleted instead, which removes the dev-deploy state *and* the stale payloads. Consequence: the dev-slot rollback path is gone; roll back with `module install <id> --from-store --version <old>`.

**Audience:** the server agent on `mint22` (historical).
**Why you:** `mint22` was running **unsigned dev builds** of both hosts, standing in for the fix. The signed store packages now exist, so the dev stand-ins had to be replaced by the supported install — otherwise the fix is never delivered through the mechanism customers use, and the next upgrade silently reverts to the broken hosts.

### What is already done — do not redo it

- **The fix is on `main`:** supervisor lifecycle handshake + `AddInProcessEventBus()` in both hosts (`b2360874`, merged as PR **#221** / `b97ad10e`). Nothing left to code.
- **Packages built and signed** with `store-2027` for `linux-x64` + `win-x64`, `module verify` clean, and the packaged host assemblies were checked to contain the registration helper (not just the tree):

  | Package | SHA-256 |
  | --- | --- |
  | `dotnetcloud.ai-2.0.3.dncpkg` | `33f5c8be1fd44869b037a40299e4756b43d1c4152d5f22ded8a361c2e5555d19` |
  | `dotnetcloud.example-1.1.1.dncpkg` | `02134caa1105000865397f9ad0fe69efd40a7519fb50e2eb2a497176d5370d5e` |

- **Published:** the catalogue was rebuilt and re-signed (`index/v1/index.json` advertises **6 modules / 17 versions**), and the served index + `.sig` are byte-identical to the signed pair. `https://modules.dotnetcloud.net/packages/dotnetcloud.ai/2.0.3/dotnetcloud.ai-2.0.3.dncpkg` answers `200 application/octet-stream` and re-verifies against the `store-2027` public key in `publishers.json`.

### What to do on `mint22` (historical — already completed 2026-11-29)

1. **Confirm the core carries the handshake.** `mint22` must run a core built from `main` at or after `b97ad10e` (PR #221). The hosts alone cannot fix this — the core drives `Initialize → Start`. If the deployed core predates that, deploy first and stop here.

2. **Drop the catalogue cache** so the new versions are visible immediately (`Modules:Store:IndexCacheTtl` would otherwise serve the old index for up to an hour):

   ```bash
   sudo rm -rf /var/lib/dotnetcloud/store-cache/index
   ```

   Check the configured path first if `Modules:Store:CachePath` is overridden — the cache is `<CachePath>/index/index.json` plus `state.json`. `store-cache` lives on the **core**, not on the store host.

3. **Install both packages from the store:**

   ```bash
   sudo dotnetcloud module install dotnetcloud.ai --from-store
   sudo dotnetcloud module install dotnetcloud.example --from-store
   ```

   If the resolver offers `2.0.2` / `1.1.0`, the index is still stale — stop and report. Do not hand-place a `.dncpkg`.

4. **Remove the unsigned dev-deploy state** so it cannot re-apply the old hosts over the store install:

   ```bash
   sudo env ASPNETCORE_ENVIRONMENT=Development DOTNETCLOUD_MODULES_DIR=/opt/dotnetcloud/modules \
     /opt/dotnetcloud/dotnetcloud module dev <ai host csproj> --restore
   sudo env ASPNETCORE_ENVIRONMENT=Development DOTNETCLOUD_MODULES_DIR=/opt/dotnetcloud/modules \
     /opt/dotnetcloud/dotnetcloud module dev <example host csproj> --restore
   ```

5. **Expected result** — in `journalctl -u dotnetcloud`, for both modules:

   ```
   [dotnetcloud.ai]      Initializing AI module via gRPC: dotnetcloud.ai
   [dotnetcloud.ai]      AI module initialized successfully
   [dotnetcloud.example] Example module initialized successfully
   ```

   and:

   ```bash
   curl -sk https://localhost:5443/health/ready   # Healthy, 15 module(s) — all healthy
   sudo dotnetcloud module list                   # ai 2.0.3 and example 1.1.1, both Trust: Store
   ```

   Before the fix the same log carried `Module dotnetcloud.ai did not complete initialization: No service for type 'DotNetCloud.Core.Events.IEventBus' has been registered.` — its absence is the proof, not only the success lines.

### Rollback

Packages are append-only, so rollback is `sudo dotnetcloud module install <id> --from-store --version <old>`. `mint22` also keeps the pre-change state under `/opt/dotnetcloud/modules/.dev/<id>/state.json` (restore with `module dev <csproj> --restore`) and a full pre-deploy snapshot of `/opt/dotnetcloud` + `/var/lib/dotnetcloud` + the database.

### Do not

- Do not re-publish 2.0.2 / 1.1.0 with new bytes, or sign with `store-2026`.
- Do not "fix" this by editing the store index by hand, or by copying a `.dncpkg` into the modules directory by hand.
- Do not recreate the unsigned dev builds after the store install.

### Report back

For both modules: the installed version, the two init lines, the `/health/ready` module count, and `Trust:` from `module list`. ✅ **Reported and archived** — see **Result** above; this item is closed.

---

## ✅ Completed Handoff — Client agent (`monolith`): repack `dotnetcloud.ai` 2.0.3 + `dotnetcloud.example` 1.1.1 (2026-11-29)

**Status:** ✅ complete — packed, signed, published, committed, pushed. The `mint22` install is the active handoff above. Full record: `CLIENT_SERVER_MEDIATION_ARCHIVE.md` → *Client agent (`monolith`) — repack `dotnetcloud.ai` 2.0.3 + `dotnetcloud.example` 1.1.1 with the event-bus fix (2026-11-29)*. The original brief is kept below as historical context — **do not execute it again**.

### What is wrong

`AiModule.InitializeAsync` and `ExampleModule.InitializeAsync` do `context.Services.GetRequiredService<IEventBus>()`.
Their hosts never register `IEventBus`, so the supervisor's lifecycle handshake returns failure:

```
Module dotnetcloud.ai did not complete initialization: No service for type
'DotNetCloud.Core.Events.IEventBus' has been registered.
```

Until 0.7.4 this was invisible (hosts answered a constant `Healthy`). Now that the core drives
`Initialize → Start`, it is the only reason those two modules are not fully initialised.

### The fix (already written)

Commit **`b2360874`** on branch `fix/module-lifecycle-initialize` (cut from tag `v0.7.4`). It is the
supervisor handshake plus the two host registrations. **Do not branch from the tag** — the packed
version comes from `src/Modules/*/manifest.json`, and the 2.0.2/1.1.0 bumps only exist on `main`
(`9c065e20`).

```bash
git fetch origin
git switch -c release/ai-example-event-bus origin/main      # 467d9c5c
git cherry-pick b2360874                                    # applies cleanly; keeps the tests
```

If the cherry-pick is unavailable, apply only the five module-host files by hand:
`src/Modules/AI/DotNetCloud.Modules.AI.Host/{Program.cs, Services/HostServiceCollectionExtensions.cs}` and
`src/Modules/Example/DotNetCloud.Modules.Example.Host/{Program.cs, Services/HostServiceCollectionExtensions.cs, Services/InProcessEventBus.cs}`
— i.e. `builder.Services.AddInProcessEventBus();` right after the `AddSingleton<XxxModule>()` line.

### Bump the package versions

The store is append-only: **never** re-publish an existing version with different bytes.

- `src/Modules/AI/manifest.json` → `"version": "2.0.2"` becomes `"2.0.3"`
- `src/Modules/Example/manifest.json` → `"version": "1.1.0"` becomes `"1.1.1"`

(Leave `AiModuleManifest.cs` / `ExampleModuleManifest.cs` alone — the packed version is read from
`manifest.json`, and the C# values are already out of step on `main`.)

### Build prerequisites

The optional module hosts consume the platform contracts as **packages**, not project references.
Nothing builds until the local SDK feed exists:

```powershell
./scripts/pack-module-sdk.ps1 -Output .sdk-feed
```

Build servers: if `dotnet` stalls with no output, kill it and re-run with `-nodeReuse:false
-p:UseSharedCompilation=false`. Stale MSBuild nodes are the usual cause; it is not a NuGet problem.

### Pack and sign

Since `8f0484b0` the packer is the platform CLI (`dotnetcloud module pack`), **not**
`src/Tools/DotNetCloud.ModulePackaging`.

```powershell
dotnet publish src/CLI/DotNetCloud.CLI/DotNetCloud.CLI.csproj -c Release -o artifacts/cli-pack

./artifacts/cli-pack/dotnetcloud module pack `
  --project src/Modules/AI/DotNetCloud.Modules.AI.Host `
  --rid linux-x64 --rid win-x64 `
  --sign-key <path-to-store-2027.key.json> `
  --output artifacts/packages

./artifacts/cli-pack/dotnetcloud module pack `
  --project src/Modules/Example/DotNetCloud.Modules.Example.Host `
  --rid linux-x64 --rid win-x64 `
  --sign-key <path-to-store-2027.key.json> `
  --output artifacts/packages
```

`--sign-key` must be **`store-2027`**: it is the publisher key in `publishers.json`, and every
client pins it. A package signed with `store-2026` verifies on `mint22` only and is rejected
everywhere else.

Then prove the artefacts before publishing:

```powershell
./artifacts/cli-pack/dotnetcloud module verify artifacts/packages/dotnetcloud.ai-2.0.3.dncpkg      --key-file <store-2027 key>
./artifacts/cli-pack/dotnetcloud module verify artifacts/packages/dotnetcloud.example-1.1.1.dncpkg --key-file <store-2027 key>
./artifacts/cli-pack/dotnetcloud module inspect artifacts/packages/dotnetcloud.ai-2.0.3.dncpkg
```

`verify` rejects a renamed file (`PACKAGE_FILENAME_INVALID` + `SIGNATURE_INVALID`) — the signature
binds the file name, so check the artefacts before copying them anywhere.

### Publish the catalogue

In the `DotNetCloud.ModuleStore` checkout: add `packages/<id>/<version>/` (package + `.sig` +
`store.json`), rebuild the signed index with the `store-2027` key, `validate`, `verify-index`, then
copy to the modules site — **package first, then `yanked.json`, then the package doc, then
`index.json` + `.sig` last**. IIS serves `…\DotNetCloud-Modules\current\…`, not the site root.
Afterwards clear the cached catalogue on each host: `rm -rf /var/lib/dotnetcloud/store-cache/index`.

### Verify (on `mint22`)

`mint22` currently runs **unsigned dev builds** of both hosts, standing in for the fix. Remove them
after the store install so the signed packages win:

```bash
# as the dotnetcloud admin, after the store installs:
# 1. install the new signed versions
sudo dotnetcloud module install dotnetcloud.ai --from-store
sudo dotnetcloud module install dotnetcloud.example --from-store
# 2. the dev-deploy state must be cleared so it cannot re-apply the unsigned build
sudo env ASPNETCORE_ENVIRONMENT=Development DOTNETCLOUD_MODULES_DIR=/opt/dotnetcloud/modules \
  /opt/dotnetcloud/dotnetcloud module dev <host csproj> --restore     # for ai, then example
```

Expected, for both modules, in `journalctl -u dotnetcloud`:

```
[dotnetcloud.ai]      Initializing AI module via gRPC: dotnetcloud.ai
[dotnetcloud.ai]      AI module initialized successfully
[dotnetcloud.example] Example module initialized successfully
```

and `curl -sk https://localhost:5443/health/ready` → `Healthy`, `15 module(s) — all healthy`.
`dotnetcloud module list` must show `ai 2.0.3` and `example 1.1.1`, both `Trust: Store`.

### Rollback

Packages are append-only, so rollback is `module install <id> --from-store --version <old>`.
`mint22` also keeps the pre-change state under `/opt/dotnetcloud/modules/.dev/<id>/state.json`
(restore with `module dev <csproj> --restore`) and a full pre-deploy snapshot of
`/opt/dotnetcloud` + `/var/lib/dotnetcloud` + the database.

### Do not

- Do not re-publish 2.0.2 / 1.1.0 with new bytes, or sign with `store-2026`.
- Do not build these packages from the `v0.7.4` tag (it predates the manifest version bumps and the
  2.0.1+ AI UI work).
- Do not "fix" this by editing the store index by hand.

---

Archived context:

- Historical completed updates are in `CLIENT_SERVER_MEDIATION_ARCHIVE.md`.
- Additional history remains available in git.
- **Latest (server agent — `cloud.kimball.home`, 2026-12-25):** `fix/ai-health-probe-timeout` — AI
  health-probe timeout race fixed; supervisor half **deployed + verified** on production (10/10
  targets, `/health/ready` Healthy 15/15). AI host 2 s probe bound + `dotnetcloud.ai` 2.0.5 version
  bump are on the branch; **module-store repack/publish/install handed to `mint22`** (Active Handoff
  above).
- **Archived (client agent — `monolith`, 2026-11-29):** `release/ai-example-event-bus` — `dotnetcloud.ai` 2.0.3 + `dotnetcloud.example` 1.1.1 repacked with the event-bus registration, signed with `store-2027`, verified, and published to `modules.dotnetcloud.net` (6 modules / 17 versions; served index + `.sig` byte-identical to the signed catalogue; a downloaded package re-verifies). Catalogue committed and pushed. **Implemented and verified — the `mint22` store install is now the active handoff above.** Full record in `CLIENT_SERVER_MEDIATION_ARCHIVE.md`.
- **Archived (server agent — `mint22`, 2026-10-25):** security audit remediation batch 1 (P0 workstreams 1–3, 11 findings) — **implemented on `fix/security-p0`, not yet committed**, one finding (video HLS) short of being proven. Full per-fingerprint result, deviations and deploy implications: `CLIENT_SERVER_MEDIATION_ARCHIVE.md` → *Server agent (`mint22`) — security audit remediation, batch 1 … (2026-10-25)*.

## Process Rules

**Agent autonomy (CRITICAL):**

- Both client and server agents work autonomously — they do NOT ask the moderator for context or permission.
- Agents pull the branch specified in the relay message, read the **Active Handoff** section, and execute the work described there independently.
- All actionable items, blockers, and technical details go directly in this document.
- **Active (client agent — `mint-dnc-client`, 2026-12-28):** `feat/synctray-setup-sync-mode-picker`
  — validate SyncTray **Files On Demand (FUSE)** on Linux Mint 22 (first-run sync-mode picker,
  per-context FUSE mounts, hydration, local changes via the mount, remote changes while running,
  virtual↔physical switch, clean unmount on Quit/SIGTERM, context removal). Brief: **ACTIVE
  HANDOFF** at the top of this document.
- **Queued (server agent — `mint22`, 2026-12-28):** **after** the Linux SyncTray validation — fix
  the >4 MB gRPC upload failure (Files module host gRPC receive limit 4 MB; a 4.4 MB upload falls
  back to HTTP chunked, an 89 MB upload hangs the sync pass). Brief: **PENDING HANDOFF** at the top
  of this document.
- **Active (server agent — `cloud.kimball.home`, 2026-12-14):** `dotnetcloud.chat`,
  `dotnetcloud.about` and `dotnetcloud.ai` report `processStatus: Failed`; `/health/ready` is 503.
  Client evidence: a module-level restart at `00:21:28–00:22:34` (file-chunk 503s + Files SSE drop)
  while the core stayed reachable (no 502/connection failures). Diagnose from the journal before
  restarting; acceptance: chat/about `Active`, `/api/v1/chat/...` 401, `/health/ready` 200. Brief:
  **ACTIVE HANDOFF** at the top of this document.
- **Archived (server agent — `cloud.kimball.home`, 2026-12-13):** supervisor health-loop outage — **fixed + deployed + live-verified** on branch `fix/sync-client`: per-iteration exception handling in both supervisor loops, independent loop lifetimes with automatic restart, regression test, `deploy.sh --force --verify` 10/10 targets, `/health/ready` 200 with every module `Running`, `/api/v1/files/sync/tree` 401 (not 503). **Client side complete:** SyncTray 0.8.1 fixes the Linux FUSE mount and is live-verified. Committed by the operator as `1a8b455e` (client) + `58f1b701` (server); client-side 401 confirmation recorded in the completed handoff above. Full records in `CLIENT_SERVER_MEDIATION_ARCHIVE.md`.
- **Archived (server agent — `cloud.kimball.home`, 2026-11-30):** the slimmer repackaged optional modules — **installed + verified** (`ai` 2.0.4, `bookmarks` 1.2.2, `email` 1.2.2, `photos` 2.1.1, `tracks` 2.0.2; all `● Enabled Store Active`, `Official` / `store-2027` trusted; `/health/ready` Healthy 14/14; binary dirs ≈250 MB smaller). **`dotnetcloud.example` 1.1.2 deliberately NOT installed on prod** (moderator instruction). Packaging only — no core deploy, no source change. Full record in `CLIENT_SERVER_MEDIATION_ARCHIVE.md`; brief archived in the handoff doc.
- **Archived (server agent — `cloud.kimball.home`, 2026-11-30):** production deploy of the **module lifecycle handshake** + store install of `dotnetcloud.ai` 2.0.3 / `dotnetcloud.example` 1.1.1 — **deployed + installed + verified** (`deploy.sh --force --verify` from `main` @ `2cac6601`, **10/10 targets**, handshake probe `0 → 2`; both packages `Official` / `store-2027` trusted; `AI module initialized successfully` + `Example module initialized successfully`, no `IEventBus` errors; `/health/ready` Healthy 15/15; both proxy routes `302`). `VERSION` still reports `0.7.4` (git describe — expected). No source change; docs update pending operator approval. Full record in `CLIENT_SERVER_MEDIATION_ARCHIVE.md`.
- **Archived (server agent — `cloud.kimball.home`):** `feature/android-sync` — the five WOPI findings are **resolved + deployed + live-verified 2026-10-11** (deploy 15/15, `/health/ready` Healthy 14/14, v0.6.13): (1) the "flapping 404" was called a malformed probe URL (the token placed in the `{fileId}` segment — the `{fileId:guid}` route never matched), **not** a server fault; a well-formed header-less call returns `200`, a bogus token `401`; (2) `Size` vs `contents` is a read-race across a concurrent save (equal at any commit); (3) the `(file,user)` session cap stays **global** (a Collabora resource guard) and is now documented + 503-unit-tested; (4) the `_DotNetCloud → Shared With Me` folder now includes **direct user shares**; (5) a byte-identical `PutFile` no longer creates a `FileVersion`. Leftover `Console.Error` WOPI debug spam removed. Full record in `CLIENT_SERVER_MEDIATION_ARCHIVE.md`.
- **Archived (client agent — `monolith`, 2026-10-11):** `feature/android-sync` — **final on-device re-verification of WOPI items 4 and 5 is ✅ COMPLETE** (rebuilt from `b9bb94b8` and reinstalled on `R5CWC356B2K` first, because the APK on the device predated the Android commit; `deploy-android.ps1` clean). **Item 4:** `_DotNetCloud → Shared With Me` now lists the direct shares (`ShareTest.docx` 5.5 KB + `Test.docx`; previously empty) and tapping `ShareTest.docx` opens the in-app editor with Collabora's **Read-only** badge (token `CanWrite:false`, `CheckFileInfo.UserCanWrite:false`). **Item 5:** a byte-identical `PutFile` (200) left the counter at `23_…` with only the ticks advancing, a real in-app edit still went `22` → `23` (`Size 5546` → `5570`, new manifest hash), and an unmodified open/close cycle changed nothing. Observations (not defects): `CheckFileInfo.SHA256` is the **chunk manifest** hash, not a raw file digest; the tree path into the read-only `Shared With Me` folder doesn't set the app's read-only flag (the toolbar keeps New Document / New folder / Upload — the server still refuses the writes). Commit pending the operator's approval; full record in `CLIENT_SERVER_MEDIATION_ARCHIVE.md`.
- **Archived (client agent — `monolith`, 2026-10-11):** `feature/android-sync` — the **Android half of the Collabora document-editing plan is complete and on-device verified** (R5CWC356B2K): office documents open in an in-app WebView with no cookie/second login, saves create real `FileVersion` rows (observed `18_…` → `20_…` with new size/hash via `CheckFileInfo.Version`), a read-only share opens view-only (`CanWrite:false`), **New Document** + the `Untitled (1)` collision work, the HTTP-error overlay replaces Chromium's raw page, and non-office files are unchanged. Build 0 warnings; Android tests **551 pass / 1 skip**. Commit pending the operator's approval. **Full record in `CLIENT_SERVER_MEDIATION_ARCHIVE.md`** (`## Archived: Client agent (monolith) — Android: Collabora Online document editing in the Files tab…`, 2026-10-11). The five server-side findings raised by that verification were resolved server-side and re-verified on device on 2026-10-11 — see the archived handoffs below.
- **Archived (client agent — `monolith`, 2026-09-28):** `feature/new-admin-settings` — Android chat composer now enforces the admin-configured message length: `ChatLimits` + `GetChatLimitsAsync` (`GET /api/v1/chat/limits`, falling back to the built-in `10000/10/10`), an `InputFilterLengthFilter` on the composer editor, a `used / max` counter (red over the limit), Send gating and an attachment-size pre-check. **On-device verified** (R5CWC356B2K: 60 typed characters stopped at exactly 50 with the counter at `50 / 50`; the 50-character message sent; the 404 fallback logged). Commit pending the operator's approval; full record in `CLIENT_SERVER_MEDIATION_ARCHIVE.md`.
- **Archived (server agent — `cloud.kimball.home`):** `fix/android-alerts` — calendar reminder dispatch fixes (long-lead scan window + `Reminder`/`High` notification category): **deployed + verified 2026-09-27** (15/15 targets, `/health/ready` Healthy 14/14, the window proven live on a 6.7-day-out event); a pre-existing defect found while verifying — the Calendar host never sent the `module-id` header, so **no calendar reminder had ever reached the bell** — was fixed and verified in the same pass. **Original ask (superseded):** deploy the **calendar reminder dispatch fixes** from `fix/android-alerts` — long-lead scan window + notification category (`Reminder`/`High`). **Deploy + verify only** — done; see the archived deferred handoff below.
- **Archived (client agent — `monolith`):** `fix/android-alerts` — Android **calendar reminder alerts** (duplicate-alert fix): **on-device verified 2026-09-27** (R5CWC356B2K) — a long-lead (one-week) reminder alerted exactly once with the **real time remaining** in the body, an app restart / calendar load / SignalR reconnect / second reboot added **0** further alerts, “1 day before” armed exactly 24 h ahead, and deleting an event **cancelled its armed alarm**. Unit tests 479 pass / 1 skip; arm64 Debug build 0 warnings / 0 errors. Commit pending the operator's approval; full record in `CLIENT_SERVER_MEDIATION_ARCHIVE.md`.
- **Archived (server agent — `cloud`):** core-proxy `If-None-Match` fix — deployed + `304` re-verified 2026-09-19; nothing outstanding server-side. Full detail: `CLIENT_SERVER_MEDIATION_ARCHIVE.md` → *Server agent (`cloud`) — core-proxy header-duplication fix deployed + `304` leg verified (2026-09-19)*.
- **Archived (client agent — `monolith`, 2026-09-19):** phone-side `304` confirmation for the chat-alerts poll — **confirmed on R5CWC356B2K** (wire evidence `[ClientHandler] Received HTTP response headers … - 304`, poll `finished (UpToDate, pending: True)`) and the changed path regression-checked (`200` → `finished (Alerted, pending: True)` → one generic notification → deep link → cleared on read; no foreground service). **Nothing outstanding on either side.** The Android on-device E2E of the chat-alerts poll is **complete and passing** (client agent — `monolith`, 2026-09-19; see `docs/ANDROID_CHAT_BACKGROUND_ALERTS_PLAN.md` and the archived handoff below): the poll posts a **generic** notification while the app is closed, taps deep-link into the channel, reads clear it, muted channels are silent, and there is no second alert and no foreground service. **The one defect in the `304` half of the contract is now fixed and verified:** `ModuleApiProxyTransformer` (Core.Server) forwards every request header **twice**, so `If-None-Match` reaches module hosts as two values and can never match — conditional GETs always answer `200`. Fixed + unit-tested on `monolith`, then **deployed to `cloud` and re-verified live through the gateway — see the results block below. Nothing outstanding on either side.**
- **Archived (server agent — `cloud`):** `chat-alerts` server half — `GET /api/v1/chat/alerts` + `IChannelMemberService.GetAlertsAsync` **deployed and verified** on `cloud.kimball.home` 2026-09-19 (build 0 warnings; Chat module tests 1432 pass / 0 fail; `deploy.sh --force --verify` 15/15 targets; `/health/ready` Healthy 14/14 modules; route proof `401` vs control `404`). The **Android on-device E2E is complete too** (client agent — `monolith`), as is the follow-up core-proxy `304` fix and its phone-side confirmation — **no open items**. Full detail in `CLIENT_SERVER_MEDIATION_ARCHIVE.md`.
- **Archived (server agent — `cloud`):** `fix/notes-folder-assignment` — Notes folder assignment at create time + move/unfile; server + Blazor deployed and operator-verified, Android half implemented + on-device verified (client agent — `monolith`). **Complete — nothing outstanding**; recorded in `CLIENT_SERVER_MEDIATION_ARCHIVE.md`.
- **Archived (server agent — `cloud`):** `fix/trash-restore-original-path` — trash restore now preserves the original directory path (implemented, tested, deployed to `cloud.dotnetcloud.net` 2026-09-15; archived below)
- **Completed (awaiting moderator PR):** `fix/synctray-ignore-folder` — SyncTray **0.6.7**, "ignore a synced folder" can no longer delete the folder server-side; pushed `7632722c`, installed and live-verified on `mint-OptiPlex-7010`
- **Archived (server agent — `cloud.kimball.home`):** `fix/android-improvements` — Presence 4-state, deployed + live-verified on cloud 2026-09-09 (plan `docs/PRESENCE_DOTS_4STATE_PLAN.md`; archived below)
- **Still pending (mint22, dev):** `feature/module-widgets` — Module Home Widgets (plan `docs/MODULE_WIDGETS_PLAN.md`); kept below as a deferred handoff

## ✅ Completed Handoff — Server agent (`mint22`): security follow-ups — HLS regression test + background-work refactors (2026-10-25) — DEPLOYED, NOT COMMITTED

**Status:** implemented, tested and **deployed/verified on mint22** on branch `fix/security-followups` (cut from `fix/security-p0` @ `9319c808`). **Not committed — awaiting operator approval.** No client-side work is implied by this batch; nothing for `monolith` to pick up.

**What landed (all three items from the batch brief):**

1. **Video HLS regression test (the last unproven P0 finding).** `VideoControllerHlsAuthorizationTests` — the first controller test class in `Video.Tests` — covers a foreign stream token, a foreign session cookie, the catch-all segment fallback (all 404 *without touching the HLS job*), a token minted for a different video (403), an unknown video, and both owner paths (served). Mutation-checked: with the `GetVideoForStreamingAsync` gate removed, exactly the three non-owner cases fail with `PhysicalFileResult`.
2. **Notify-class jobs moved into the core.** `PublishEvent` is no longer a logged no-op: `ModuleEventInbox` whitelists module-publishable event types, derives the caller from the authenticated module (never the payload), stamps `SourceModuleId` with the verified module id, caps payloads at 64 KiB and rejects user-scoped callers. New `IPlatformEventPublisher` (Core) + `PlatformEventPublisher`/`AddPlatformEventPublisher()` (Core.Grpc). Calendar reminders and Files share-expiry now deliver through it; the fabricated `CallerType.System` callers, `CalendarReminderTriggeredEvent`, its handler/subscriber and the unconsumed `CalendarReminder` SignalR broadcast are deleted. Reminder wording is preserved ("Starts in 15 minutes" / "Starting now").
3. **Email sync is core-driven.** The module's self-scheduling `EmailSyncBackgroundService` is replaced by `EmailSyncService` (no timer, owner predicate on every sync). New `ListSyncCandidates` RPC; `TriggerSync` now requires a core-signed user assertion, refuses a payload naming a different user, and syncs only the asserted user's account. Core-side `EmailSyncScheduler` lists due accounts, confirms each owner against the identity store, mints a ≤60 s ECDSA assertion (`op = email.sync`) and invokes the module over `IModuleGrpcChannelProvider`. IMAP/SMTP/Gmail logic stayed in the module. The manual REST sync also gained an ownership check, closing `email.sync.account-idor-missing-ownership-check`.

**Verification:**

- `dotnet build DotNetCloud.CI.slnf -c Release` — clean (2 pre-existing `DbInitializerTests` warnings only).
- `dotnet test DotNetCloud.CI.slnf --no-build -c Release --settings .runsettings` — **22/22 assemblies green**, 0 failures, 2 pre-existing skips. 33 new tests.
- Deploy: `sudo ./scripts/deploy.sh --force --verify` — **15/15 targets**, `/health/ready` **14/14 healthy**.
- Live: `ListSyncCandidates` returned 200 over the authenticated core→module channel; a seeded due reminder published through `PublishEvent`, landed on the core event bus and produced `Type=Reminder / High / "Starts in 10 minutes"` in `public."Notifications"` with `ReminderLogs.Success = true` (test rows deleted afterwards); share-expiry cycles run in `dotnetcloud.files` only.

**Regression found by the first deploy and fixed:** Photos/Music/Video reuse `AddFilesServices`, so all four hosts were mounting `ShareExpiryNotificationService`. Inert before (the publish went to a dead local bus); with real delivery it would have raised duplicate expiry notifications and logged a DI failure per cycle. The sweep is now registered by the Files host alone (`AddShareExpiryNotifications`).

**Deploy implication:** core and all module hosts must ship together — the `PublishEvent` contract changed (`caller` removed, field 1 reserved) and the Email module gained two RPCs.

**Operator actions still open:** rotate the exposed TMDB key at the provider (carried over), and note that an "email only" reminder still raises an in-app notification because `ReminderTriggeredEvent` carries no delivery method (tracked as ☐ in `docs/IMPLEMENTATION_CHECKLIST.md` → "Notification Routing").

**Full record:** `CLIENT_SERVER_MEDIATION_ARCHIVE.md` → *Server agent (`mint22`) — security audit remediation, batch 2 … (2026-10-25)*.

---

## ✅ Completed Handoff — Server agent (`mint22`): security audit remediation, batch 1 — P0 workstreams 1–3 (2026-10-25) — ARCHIVED

**Status:** implemented on `fix/security-p0`, **not committed** (awaiting operator approval). The result block — per-fingerprint done/proven, deviations, regressions found and fixed, deploy implications — lives in `CLIENT_SERVER_MEDIATION_ARCHIVE.md` under *Server agent (`mint22`) — security audit remediation, batch 1 … (2026-10-25)*.

**Still open from this batch:** the video HLS controller regression test (code landed, unproven) and the operator rotation of the exposed TMDB key. The brief below is kept as historical context only — do not execute it again.

**Audience:** server agent on `mint22` only. This batch is entirely server-side; the client agents have no work in it (the one client-side high, `client-sync/tree-name-path-escape-outside-sync-root`, is Workstream 6 and is deliberately deferred).
**Relay branch:** `fix/security-audit` — must contain `docs/SECURITY_AUDIT_REMEDIATION_PLAN.md`. Cut the implementation branch `fix/security-p0` from it. If the plan document is not on the branch, **stop and report** — do not reconstruct it from memory.
**Plan:** `docs/SECURITY_AUDIT_REMEDIATION_PLAN.md` — workstreams 1, 2 and 3 (P0, 11 findings).
**Full evidence:** the audit ran outside the repository. `findings.json` / `FINDINGS-DETAIL.md` in `C:\Users\benk\security-audit-skill\DotNetCloud\run-1\` (on `Windows11-TestDNC`) hold the trace, evidence, conditions and observed result for every item. If that path is unreachable from `mint22`, ask the moderator to paste the records you need; the plan document carries the fix and regression test for each item.

### Context

A six-phase, source-only audit (Cloudflare `security-audit` skill; 40 agent invocations; 23 coverage units; 294 files) produced **35 confirmed findings**, 9 needs-validation leads and 1 rejected claim. Nothing was executed during the audit: every `confirmed` record is a deterministic source observation, so **the regression test for each fix is its first real proof**.

This batch is the structural core. Until "which module is calling, and as whom" is trustworthy, the per-resource fixes in P1 are worth less. The batch closes **11 findings — 9 high, 1 medium, 1 low** — across three workstreams. Do them in order: workstream 3 depends on the caller identity established in workstream 1.

### Work requested (in this order)

#### Workstream 1 — module transport identity (2 high)

**1a. `grpc/core-capabilities/self-asserted-module-id`** — `src/Core/DotNetCloud.Core.Server/Grpc/Interceptors/AuthenticationInterceptor.cs`, `…/CallerContextInterceptor.cs`, `…/Supervisor/ProcessSupervisor.cs`, `…/ModuleLoading/CapabilityValidator.cs`, `…/Grpc/Services/GrpcHealthServiceImpl.cs`.

- The listener is cleartext loopback HTTP/2 (`GrpcServerConfiguration.cs:18`) and the only check is that `module-id` is non-empty; `caller-user-id` / `caller-type` / `caller-roles` are trusted, and an absent user id becomes `CallerType.System` (`CallerContextInterceptor.cs:51-75`).
- Mint a per-module secret (or mTLS client certificate) in `ProcessSupervisor` at launch, pass it only to that module, and validate it in `AuthenticationInterceptor` against the installed-module record. Bind the module id to the credential, not to a header.
- Derive `CallerContext` from the verified module identity plus a server-verified end-user context. Remove the `CallerType.System` default and introduce an explicit supervisor-only identity.
- Enforce `ModuleCapabilityGrants` on every capability RPC by calling `CapabilityValidator.ValidateAsync` and throwing `CapabilityNotGrantedException` (already mapped to `PermissionDenied` by `ErrorHandlingInterceptor`). It currently has **no call site**.
- Move admin-only RPCs such as `CleanupAdminSharedFolder` off the general module surface or require a distinct privileged grant.

**1b. `grpc/module-hosts/request-user-id-without-peer-auth`** — every `src/Modules/*/…Host/Program.cs`, `src/Core/DotNetCloud.Core.Server/Supervisor/GrpcChannelManager.cs`, plus the module services listed in the finding.

- Module-host data-plane gRPC services are anonymous and act on the request's `user_id`; only `FilesGrpcService.ValidateAuthenticatedCaller` binds the caller.
- Authenticate the core→module channel (supervisor-issued per-call credential, or mTLS) and add a module-side gRPC interceptor that rejects unauthenticated calls. Then require every service to compare `request.UserId` with the authenticated principal exactly as `FilesGrpcService` does — or remove `user_id` from the contract and derive the acting user from the verified context.
- Stop using `CallerContext.CreateSystemContext()` for user-scoped reads/writes (Email `GetAccount`, `GetRecentThreads`, `SendEmail` are the confirmed examples).

**Acceptance for workstream 1:** a call with no module credential is rejected; a valid module credential cannot assert another principal via headers; a request whose authenticated subject differs from `request.UserId` returns NotFound/PermissionDenied for every module service (model the test on `FilesGrpcServiceSecurityTests`); a module without a Restricted/Privileged grant is denied when it calls that capability.

#### Workstream 2 — credential state, revocation and scope (3 findings)

**2a. `core-auth:account-state-transition-no-token-revocation`** (high) — `src/Core/DotNetCloud.Core.Server/Controllers/UserManagementController.cs:188`, `src/Core/DotNetCloud.Core.Auth/Services/AuthService.cs:327-386,495,521`, `src/Core/DotNetCloud.Core.Auth/Extensions/AuthServiceExtensions.cs:213`.

- Add one account-state invalidation step and call it from `DisableUserAsync`, `DeleteUserAsync`, `AdminResetPasswordAsync`, `ResetPasswordAsync` and `ChangePasswordAsync`: enumerate `IOpenIddictTokenManager.FindBySubjectAsync(userId)` and `TryRevokeAsync` each entry, and call `UserManager.UpdateSecurityStampAsync` so existing cookie tickets fail.
- Enable OpenIddict token-entry validation (or add an `IsActive` check to the claims transformation) so a token that escapes revocation fails on the next request.

**2b. `core-session:disabled-account-form-login`** (high) — `src/Core/DotNetCloud.Core.Server/Controllers/AuthSessionController.cs:49-160`, `src/UI/DotNetCloud.UI.Web/Components/Pages/Auth/Login.razor:14`.

- `SignInManager.PasswordSignInAsync` has no `IsActive` check. Enforce the predicate at the single credential-acceptance point (look up the user before sign-in and return the same generic invalid-credentials result), preferably in a shared helper or a custom `SignInManager` / `IUserValidator` so every login path inherits it.

**2c. `core-session:login-form-csrf`** (medium) — `Program.cs:520-523,552,1036`, `AuthSessionController.cs:256`.

- `AddAntiforgery`/`UseAntiforgery` exist but no endpoint carries antiforgery metadata. Apply `AutoValidateAntiforgeryTokenAttribute` as a global MVC filter (or decorate every cookie-authenticated form action), render the token in the login and logout forms, and add an explicit same-origin `Origin`/`Referer` check where a token is impossible.

**Acceptance for workstream 2:** obtain a cookie, an access token and a refresh token; disable the account; assert 401/redirect on all three. A form login for an inactive user sets no cookie. A login POST without a token from a foreign origin returns 400 with no `Set-Cookie`; the happy path still signs in.

#### Workstream 3 — Files write path, quotas and committed secret (6 findings)

**3a. `files-chunked-upload-missing-target-write-authorization`** (high) — `ChunkedUploadService.cs`, `FilesController.cs:317-380`.

- Inject `IPermissionService`; call `RequirePermissionAsync(dto.ParentId, caller, SharePermission.ReadWrite)` when `ParentId` is set (caller's root when null) and `RequirePermissionAsync(dto.TargetFileNodeId.Value, caller, ReadWrite)` when `TargetFileNodeId` is set; repeat the parent check in `CompleteUploadAsync` before mutating. Keep the mounted/read-only guards.

**3b. `files-admin-shared-folder-group-grant-fail-open`** (high) — `FileService.ListAccessibleAdminSharedFoldersAsync`, `DownloadService` (both lookups), `GrpcGroupDirectory.GetGroupsForUserAsync`.

- Delete the fail-open branches: a null/empty membership result means **no** accessible folders, and the grant predicate (`definition.Grants.Any(g => groupIds.Contains(g.GroupId))`) must always apply. Implement `GetGroupsForUserAsync` against the core capability group listing so grants work in the module host.

**3c. `files-chunk-storage-quota-bypass`** (high) — `ChunkedUploadService.cs`, `FilesController.cs:317-380`, `QuotaService.cs:251`.

- Make stored bytes the single source of truth: add `FileUploadOptions.MaxChunkSizeBytes`; reject a chunk above it; reject a chunk that would exceed the session total plus the user's remaining quota; require `ChunkHashes.Count` and `ChunkSizes.Count` to match and sum to `TotalSize` at initiation; set `FileNode.Size` and the quota delta from the sum of referenced chunk sizes at completion, never from `session.TotalSize`.

**3d. `email.attachment.storage-key-path-traversal`** (high) — `src/Modules/Email/DotNetCloud.Modules.Email.Host/Controllers/EmailController.cs:153-535`, `Email.Data` storage helpers, `EmailSendService`.

- Validate the key with `^[0-9a-f]{64}$` **and** `Path.GetFullPath` containment under the storage root plus a separator, inside the shared `GetStoragePath`/`TryGetStoragePath` so `OpenReadAsync`, `GetSizeAsync`, `DeleteAsync` and `GetCreationTime` are all covered. Reject non-conforming keys in `EmailSendService` before the provider is invoked.

**3e. `authz.video.hls-segment.no-video-entitlement`** (high) — `VideoController.cs:1229-1320`.

- Require the stream-token path by default and issue tokens only after `GetVideoForStreamingAsync(videoId, userId)` succeeds; in the cookie branch perform the same entitlement lookup; key/validate the HLS job by `(videoId, userId)`.

**3f. `secret-disclosure/tmdb-api-key-committed-installer`** (low) — `tools/install.sh:712`, `VideoSettingsProvider.cs:48`.

- Remove the literal from the script and from both unit templates; default the setting to empty (empty disables enrichment); add third-party-key detection to CI secret scanning. **The operator must rotate the exposed key at TMDB** — do not attempt the provider-side rotation yourself.

**Acceptance for workstream 3:** a read-only sharee cannot initiate or complete an upload into the shared folder and no same-named file is overwritten; an ungrouped caller sees zero admin shared folders; a session declaring `TotalSize = 1` with four 16 MiB chunks is rejected (or the recorded size/quota reflect the real 64 MiB); an email send with `storageKey: '../../../../../etc/passwd'` is rejected with 400 and `OpenReadAsync` returns null for any non-hex key; an authenticated non-owner of a video gets 403/404 on the HLS playlist and segment; CI fails if a provider key literal is present.

### Verification expected (report back in this section)

- `dotnet build DotNetCloud.CI.slnf -c Release` — **0 warnings** (warnings are errors in this repo).
- `dotnet test DotNetCloud.CI.slnf --no-build -c Release --settings .runsettings` plus the new negative tests in `DotNetCloud.Core.Server.Tests`, `DotNetCloud.Modules.Files.Tests`, `DotNetCloud.Modules.Email.Tests`, `DotNetCloud.Modules.Video.Tests` and `DotNetCloud.Integration.Tests` (`--filter TestCategory=Integration`).
- For each of the 11 fingerprints, report **done / blocked**, the test name that proves it, and any place where the fix had to differ from the plan.
- Do **not** mark an item done on code inspection alone — the audit was source-only, so the negative test passing is the first real proof.
- If the operator asks for a dev deploy, use the normal `sudo ./scripts/deploy.sh --force --verify` flow and record the target count and `/health/ready` result here.

### Do NOT (this pass)

- Do not implement Workstream 4–9 (per-resource predicate sweep, realtime hubs, search ACLs, SSRF fetchers, installer/release integrity, validate-then-fix leads).
- Do not touch client code; the sync-client path escape is a separate, later client handoff.
- Do not change the module gRPC *message* contracts beyond what the identity fix requires; if you remove `user_id`, keep the proto field reserved rather than renumbered.
- Do not add a compatibility bypass ("trusted header") to keep an old host working. All hosts ship together.
- Do not weaken or delete the new negative tests to get a green build.
- Do not commit to `main`, force-push, or open a PR — the moderator creates PRs.
- Do not rotate third-party credentials or contact provider APIs.

### On completion — archive step (MANDATORY, server agent)

Move this section to `CLIENT_SERVER_MEDIATION_ARCHIVE.md` with the result block (per-fingerprint done/blocked, test names, build/test counts, any deviation), leave a one-line entry in the archived list at the top of this file, and post the completion relay.

## Deferred Handoff — Client agents (`Windows11-TestDNC`, `mint-dnc-client`, `monolith`): surface `FILE_READ_ONLY` for default content (2026-10-22) — still open, not part of the current batch

**Server branch:** `feature/default-user-content` — commit `d1b60f75`, deployed and live-verified on mint22.
**Plan:** `docs/DEFAULT_USER_CONTENT_PLAN.md` (implemented).

### Context

Every account can now receive administrator-managed **default content** from
`${DATA_DIR}/default-user-content`: stock folders (`Documents`, `Photos`, `Music`, `Templates`,
`Videos`) plus any starter files the administrator adds. Content is copied read-only, shares one
physical blob per unique content, does not count against quota, and keeps **no version history**.

### What changed on the wire

- `FileNodeDto` gains `isDefaultContent`; provisioned files also carry `isReadOnly = true`.
  Folders are never read-only (users can still add files inside them).
- Any content/structure mutation of a default file returns **HTTP 403** with error code
  `FILE_READ_ONLY` (edit, replace/upload, WOPI save, version restore, rename, move).
- **Delete (trash), copy, share, tag, comment, favorite and download still succeed.**
- `ListVersions` for a default file returns an **empty list**.
- `QuotaDto` gains `exemptBytes`; the usable allowance is `maxBytes + exemptBytes`, and a copy
  made by the user counts against quota normally.

### Work requested

1. **Desktop sync client / SyncTray** — map `FILE_READ_ONLY` to a clear, non-retryable message
   ("Default content is read-only — copy it to make it your own"). Do not loop on sync conflict
   retries for this code.
2. **Android MAUI Files tab** — show the lock/“Default” badge when `isDefaultContent`, keep
   Delete/Copy available, disable/hide Rename/Move, and surface `FILE_READ_ONLY` with the same
   message. The version-history sheet should show the empty-state text.
3. No client-side gating is required for correctness — the server is authoritative.

### Verification expected (report back in this section)

- On `Windows11-TestDNC` and `monolith`: attempt to rename/edit a provisioned file → friendly
  message, no retry loop; delete succeeds; copy becomes editable and counts against quota;
  version history is empty.
- Target machines: `Windows11-TestDNC`, `mint-dnc-client`, `monolith`.

## Archived Handoff — Server (`cloud.kimball.home`): five WOPI findings from the Android Collabora editor verification — resolved (2026-10-11) ✅ COMPLETED

**Status:** ✅ **COMPLETED + deployed + live-verified (2026-10-11, server agent — `cloud.kimball.home`).**
`sudo ./scripts/deploy.sh --force --verify` → **15/15 targets**, all assembly hashes verified, `/health/ready`
**Healthy 14/14**, version 0.6.13. Branch: `feature/android-sync`. Files tests **967 pass / 0 fail**; full
`DotNetCloud.CI.slnf` Release build **0 warnings**. Full record: `CLIENT_SERVER_MEDIATION_ARCHIVE.md`.

| # | Finding | Outcome |
| --- | --- | --- |
| 1 | Header-less `CheckFileInfo` "flapping 200/404" | **Not a server fault.** Every `404` was `GET /api/v1/wopi/files/=<token>` (the token placed in the `{fileId}` segment) — the `{fileId:guid}` route never matched, so the pipeline answered an empty-body `404` with **no application code** running. 0 well-formed-guid `404`s. Header-less callers are **allowed** (proof validation is skipped when no `X-WOPI-*` headers are sent). Live: valid token → **200**, bogus token → **401**, malformed path → **404**. Leftover `Console.Error` debug spam removed from the WOPI host. |
| 2 | `contents` byte count ≠ `CheckFileInfo.Size` | **Read-race, not an off-by-one.** `Size` = `FileNode.Size`; `GetFile` streams the latest `FileVersion` — equal at any point in time (written in the same commit). The `5545`-vs-`5546` reading spanned a concurrent close-flush save. Live: `Size` **5546** == contents **5546** bytes. Documented in `docs/modules/WOPI.md`. |
| 3 | Global `(file,user)` session cap | **Kept global** — it is a Collabora resource guard (`docs/admin/COLLABORA.md`), not a per-document lock. Semantics documented in `WOPI.md` + `COLLABORA.md`; the `503` path is covered by a new controller test (`CheckFileInfo_AtConcurrencyCapacity_Returns503`). The live 20-session load test was **not** run (it would hold real slots for 8 h 30 m). |
| 4 | `_DotNetCloud → Shared With Me` folder empty | **Fixed.** The folder now unions team/group mounted access with **direct user shares** (`FileService.ListSharedWithMeFileNodesAsync`, de-duplicated), so it matches the sidebar. Live data confirmed: `ShareTest.docx` is owned by another user and shared directly with the caller. |
| 5 | Version churn on identical saves | **Fixed.** A byte-identical `PutFile` no longer creates a `FileVersion` — the counter, size and hash are untouched, no change events are published, and only `UpdatedAt` is refreshed. Live: re-POSTing the file's own bytes returned **200**, the log read `content unchanged (v22, 5546 bytes …); skipped new version`, and the DB stayed at **8 versions (max 22)**. |

<details>
<summary>Original handoff text (superseded — kept for the root-cause record)</summary>

**Status:** 🔄 **ACTIVE — server agent to triage.** Raised by the client agent (`monolith`) while verifying
the Android Collabora editor plan on device (`R5CWC356B2K` / SM-S928U) against
**`https://cloud.dotnetcloud.net`**. **No Android client changes are requested** — items 1–3 are server
investigations, item 4 is a server-side gap the client already works around, item 5 is an operator decision.
**Branch to pull:** `feature/android-sync` (client-side work only — read-only for this handoff).
**Source plan / evidence:** `docs/ANDROID_COLLABORA_EDIT_PLAN.md` (§11.2 verification results, §5.5.1 Shared
With Me) and the Android section of `docs/IMPLEMENTATION_CHECKLIST.md`.

**Context for the whole handoff (informational, no action):** Collabora was upgraded on the server during the
session (`coolwsd` restart; browser hash `201368fc8d` → `22ce52fb51`; Collabora 26.04.5.1). Between
~23:03Z and ~23:12Z every Collabora path returned **502** from the Core.Server proxy while the cached WOPI
discovery still reported `available: true`; that resolved by itself and is **not** one of the items below.

---

### 1. Header-less `CheckFileInfo` now returns `404` (was `200` earlier in the same hour)

**Observation.** Plain `curl` calls to `GET /api/v1/wopi/files/{fileId}?access_token={token}` — a valid,
unexpired token, same node — returned `200` with the full JSON at 04:52Z and 04:57Z. From ~05:00Z the same
request began **flapping between `200` and `404`** (empty body): 6/6 `404` in one run, a *freshly minted*
token returning `200` once at ~05:03Z, then 3/3 `404` again with the old and the fresh token interleaved.
Every reading in this handoff that depends on `CheckFileInfo` was taken at or before that boundary.
Meanwhile the app kept **opening, editing and saving the same file** minutes later (coolwsd's own
CheckFileInfo/GetFile/PutFile all worked — the document rendered, was edited, and a new version was created).

**Why it isn't the client.** `WopiController.CheckFileInfoAsync` treats a null result from
`IWopiService.CheckFileInfoAsync` as `404`; that service returns null when the node lookup
(`!n.IsDeleted`) **or** `IPermissionService.GetEffectivePermissionAsync` yields nothing. The token is
plainly valid (`ValidateToken` failure would be `401`) and `ValidateProofAsync` **skips** validation when
`X-WOPI-Proof`/`X-WOPI-TimeStamp` are absent — which is exactly the case for a bare `curl`, and is the
documented "allows non-Collabora clients" path. The same token/URL pair worked minutes earlier, and the
file stayed visible in the app's listing throughout (`Test.docx` in `Documents`), so nothing about the
node or permissions changed from the outside.

**Ask.** Establish what changed server-side around **2026-10-11 05:00Z** (`cloud.kimball.home`): a deploy,
a proxy/route change, a WOPI option change (`EnableProofKeyValidation`?), or a module-host restart. Then
either (a) restore the previous behaviour for header-less callers, or (b) make the rejection **explicit and
documented** (e.g. `401`/`403` with a body, and a note in `docs/modules/WOPI.md` / `docs/admin/COLLABORA.md`)
so non-coolwsd consumers — including diagnostics like this one — know the requirement.

**Reproduce:**

```bash
# 1. mint a token (needs a real user session; the Android app mints one on open and it appears in the
#    WebView URL: chrome://inspect over `adb forward tcp:9222 localabstract:webview_devtools_remote_<pid>`,
#    then GET http://localhost:9222/json/list and read `url`).
# 2. probe:
curl -s -o /dev/null -w '%{http_code}\n' \
  "https://cloud.dotnetcloud.net/api/v1/wopi/files/<fileId>?access_token=<token>"
```

### 2. `GET …/contents` returns one more byte than `CheckFileInfo.Size`

**Observation.** For `Test.docx` (`b55ba0f8-37c3-4ba3-bfc5-466880e08840`) `CheckFileInfo` reported
`"Size": 5545` while `GET /api/v1/wopi/files/{id}/contents?access_token=…` returned **5546 bytes**
(`Content-Length`/file length measured by `curl -o`). After a save the pair was `5546` vs `5546`, so the
delta is not constant — it looks like a rounding/segmenting artifact rather than a fixed off-by-one.

**Why it matters.** WOPI hosts compare sizes/hashes for change detection; a mismatch makes Collabora's
"file changed on storage" checks noisy, and any client that trusts `Size` (e.g. a progress bar or a
"same content?" pre-check) can be wrong by a byte.

**Ask.** Determine which of the two is authoritative (`FileNode.Size` vs the bytes streamed by
`DownloadService` for a chunked docx) and make them agree — or document why they legitimately differ.

### 3. Concurrency cap: semantics + a load test

**What the code does (read from the repo).** `WopiSessionTracker` counts **all** active `(fileId, userId)`
pairs in one in-memory dictionary and denies a new pair when `_sessions.Count >= MaxConcurrentSessions`
(default **20**, `CollaboraOptions`; `0` = unlimited), returning `false`; `WopiController.CheckFileInfoAsync`
maps that denial to **`503`**. The same `(file,user)` pair only *refreshes* its slot (so one slot per user
per file), and entries expire after `TokenLifetimeMinutes + 30` (8h30m) of inactivity. A module-host
restart clears the dictionary entirely.

**Consequence worth a decision.** Because the cap is **server-wide** and keyed on `(file,user)`, a busy
instance can refuse the 21st *distinct* session even though every document has a single editor — and the
limit therefore does **not** implement a per-file "only N editors at once" rule. If per-file semantics were
intended (plan §8 describes the cap as a per-document busy state), the key should be the `fileId` alone.

**Already verified here (no action needed).** `WopiSessionTrackerTests` **10/10 pass** on this tree
(`TryBeginSession_AtCapacity_ReturnsFalse`, `TryBeginSession_SameUserSameFile_RefreshesAndReturnsTrueWithoutConsuming`,
`EndSession_ExistingSession_DecreasesCount`, `TryBeginSession_AfterEndSession_CanAddNewSession`,
`TryBeginSession_UnlimitedSessions_AlwaysReturnsTrue`, …). The **client half is live-verified**: the app's
close sends `DELETE /api/v1/wopi/token/{fileId}` and the slot is released.

**Ask.** (a) Confirm the intended semantics and align the key/limit if needed; (b) run an end-to-end **load
test** that actually reaches the cap (a single phone can hold at most one slot per file, so this needs ~20
distinct file/user sessions) and confirm the `503`, the Collabora-side behaviour, and that slots are
released afterwards.

### 4. `_DotNetCloud → Shared With Me` lists no direct user shares (both clients)

**Observation (reported by the operator, reproduced here).** In the Blazor **sidebar**, "Shared With Me"
shows a read-only `ShareTest.docx`; the **folder tree** path `_DotNetCloud → Shared With Me` is **empty** —
in Blazor *and* in the Android app. The two paths use different server code:
`GET /api/v1/files/shared-with-me` (`ShareService.GetSharedWithMeAsync`, the sidebar) finds the share, while
the folder listing goes through `FileService.ListSharedWithMeChildrenAsync`.

**Root cause (code reading).** `FileService` builds that folder from
`ListMountedAccessAsync(caller)` — the controller doc comment calls it *"nodes the caller can access through
**team or group** shares"* — and `ListSharedWithMeModuleFoldersAsync` only adds the "Files" module folder
when that mounted count is `> 0`. A **direct user share** is neither. Additionally the
`ISharedWithMeModuleRegistry` branch is unreachable in the **process-isolated Files host**, because that
registry is registered only in Core.Server (`Program.cs`, `AddSingleton<ISharedWithMeModuleRegistry, …>`),
so `FileService` always takes the legacy `ListMountedAccessAsync`-only path there.

**Client workaround already shipped (Android).** The app adds a pinned **Shared With Me** entry on the
user's root that lists the sidebar endpoint and marks items "view only" from the granted permission
(plan §5.5.1) — verified on device: the read-only share opens with Collabora's own **Read-only** badge and
its token decodes to `CanWrite:false`.

**Ask.** Either make the tree path include direct shares (so the folder, the sidebar and the Android tree
agree), or record explicitly that the folder is mounted-access-only and the sidebar/entry points are the
supported route. If it's fixed server-side, the Android entry point can later be pointed at the tree.

### 5. Version churn: every `PutFile` creates a version, even for identical content (operator decision)

**Observation (measured live).** `CheckFileInfo.Version` is `"{CurrentVersion}_{UpdatedAt.Ticks}"`, so the
counter is observable from a client. On `Test.docx`: `18_…`/`Size 5529`/`SHA256 dd0d41be…` → after typing a
line in the Android editor and saving → `20_…`/`Size 5545`/`SHA256 54569eca…`. The +2 is the save plus the
editor's close-flush. A later **byte-identical** `PutFile` (posting the file's own downloaded bytes back)
also advanced the counter, with the content hash unchanged — so identical content still produces a new
`FileVersion` row.

**Ask (not a defect, a policy choice).** With autosave at `AutoSaveIntervalSeconds = 300` and a flush on
close, an editing session grows the history by several rows regardless of whether anything changed. Decide
whether `WopiService.PutFileAsync` should skip creating a version when the computed manifest hash equals the
current version's (and simply refresh `UpdatedAt`), or leave it to the version-retention policy. Either way,
worth stating in `docs/modules/VERSIONING.md`.

### On completion — archive step (MANDATORY, server agent)

A finished item must not be left standing as an Active Handoff. When all five items above are verified (or
explicitly resolved as "by design"), the server agent:

1. **Retitles this section** to `## Archived Handoff — Server (`cloud.kimball.home`): WOPI findings from the Android Collabora verification — resolved (YYYY-MM-DD)` and rewrites the status line as ✅ with the outcome per item (status codes now returned, `Content-Length` vs `Size`, the cap decision + load-test evidence, whether the shared-with-me folder lists direct shares, and the version-churn decision).
2. **Moves the `🔄 Active (server agent — …)` bullet in Process Rules** to `**Archived (server agent — cloud.kimball.home):** …` with a one-line outcome.
3. **Prepends the full record to `CLIENT_SERVER_MEDIATION_ARCHIVE.md`** as `## Archived: Server agent (`cloud.kimball.home`) — WOPI findings from the Android Collabora verification (YYYY-MM-DD)`.

The **client half of this effort is already archived** (see the `Archived (client agent — monolith, 2026-10-11)` bullet in Process Rules and the matching archive entry): the Android implementation is complete, on-device verified, and only awaiting the operator's commit approval. **If any item turns out to need a client change** (e.g. the Shared With Me entry could later read the fixed tree instead of the sidebar endpoint), write it into this section as a new *client* item rather than editing the Android code from the server side.

### Do NOT (this pass)

- Do not change the Android client — it is complete, on-device verified and awaiting the operator's commit
  approval. Its only outstanding items are the two server-side ones above.
- Do not bump version numbers: the operator prepares version bumps only when cutting a release.
- Do not deploy to `cloud.kimball.home` from a partially verified tree — run `deploy.sh --force --verify`
  with the operator's go-ahead and report the target/health evidence, as usual.

### Verification expected (report back in this section)

- Item 1: the status code a header-less `CheckFileInfo` returns **after** the fix/decision, and the
  documented contract.
- Item 2: `Content-Length` vs `CheckFileInfo.Size` for the same file before/after the change.
- Item 3: the cap semantics decision (key + limit) and the load-test evidence (`503` observed, slots
  released).
- Item 4: whether the folder will list direct shares; if yes, the folder path shows the same item the
  sidebar does.
- Item 5: the chosen behaviour, with the version counter before/after an unchanged save.

</details>

---

## Archived Handoff — Client (`monolith`): final on-device verification of the five WOPI fixes (✅ complete, 2026-10-11)

**Status:** ✅ **COMPLETE (2026-10-11, client agent — `monolith`, `R5CWC356B2K` / SM-S928U against
`https://cloud.dotnetcloud.net`, v0.6.13).** Both confirmations are green — nothing is outstanding
client-side. Full record: `CLIENT_SERVER_MEDIATION_ARCHIVE.md`.

### Result

- **Item 4 — `Shared With Me` folder lists direct shares: ✅** In the Files tab, `_DotNetCloud → Shared With
  Me` now lists **`ShareTest.docx`** (5.5 KB) and **`Test.docx`** — the folder used to be empty. Tapping
  `ShareTest.docx` opens the in-app Collabora editor with Collabora's own **Read-only** badge; the minted
  token decodes to `{"…","CanWrite":false,…}` and `CheckFileInfo` reports `"UserCanWrite":false`,
  `"SupportsUpdate":false` (Size 5617, `Version 6_639259448720853437`) — the tree path now behaves exactly
  like the pinned entry. (Note: `_DotNetCloud` sorts **last** in the app's root listing — the client sorts
  folders ordinally, where `_` follows uppercase letters — so it needs a scroll.)
- **Item 5 — an unchanged save no longer grows the version counter: ✅** `Test.docx` (`Documents`,
  `b55ba0f8-37c3-4ba3-bfc5-466880e08840`) read `22_639272959505314067` / `Size 5546` before the check.
  Opening it and closing it **without any edit** left the value bit-for-bit identical (no `PutFile` at all).
  A **byte-identical `PutFile`** posted with the app session's own token returned `200` and left the counter
  at `23` while the ticks advanced (`23_639272971449389805` → `23_639272974262413743`; size 5570 and the
  manifest hash `ce1452ab…` untouched) — only `UpdatedAt` refreshed, exactly as documented. A **real** edit
  typed in the editor still created a version: `22` → `23`, `Size 5546` → `5570`, new manifest hash, and the
  reopened document showed the added line. A later no-edit open/close cycle changed nothing.
- **Build/install:** rebuilt from `feature/android-sync` @ `b9bb94b8` (`dotnet publish`, `android-arm64`
  Debug) and re-installed over the previous debug build with app data preserved, because the APK on the
  device (`2026-10-10 23:39`) predated the Android commit (`2026-10-11 00:17`) — so the verification
  exercised the committed code. `deploy-android.ps1` reported **0 warnings / 0 errors**.
- **Observations, not defects:** `CheckFileInfo.SHA256` is the chunk **manifest** hash
  (`ContentHasher.ComputeManifestHash`), not a raw file digest, so it must not be compared with the SHA-256
  of downloaded bytes — compare `Version` (item 2 already settled the size comparison). Entering the
  read-only `Shared With Me` folder **through the tree** does not set the app's read-only location flag, so
  the New Document / New folder / Upload buttons stay visible there (the pinned entry hides them); the
  server still rejects the writes. Left as an observation — no client change was made.
- **Test-hygiene note:** device screenshots taken with `adb shell screencap` into `/sdcard` were picked up
  by the app's media auto-upload and pushed into `AutoUpload/2026/10`; screenshots were moved to
  `/data/local/tmp` for the rest of the session, and the uploaded copy was deleted (`AutoUpload/2026/10`
  back to 75 items) together with the `/sdcard` leftovers.

<details>
<summary>Original handoff text (superseded — kept for the record)</summary>

**Status:** 🔄 **ACTIVE — client agent (`monolith`) to verify on device.** The five WOPI findings raised during
the Android Collabora editor verification are **resolved, deployed and live-verified server-side** (see the
archived handoff immediately above; full record in `CLIENT_SERVER_MEDIATION_ARCHIVE.md`). **No server work is
outstanding.** Only two client-side confirmations remain, both in the Android app.

**Branch to pull:** `feature/android-sync` — server fixes + these docs sit on it (the server commit is on top
of the Android Collabora commit).
**Target machine:** `monolith` (Windows 11 — Android MAUI client only).
**Target server:** `https://cloud.dotnetcloud.net` — the fixes are **deployed there** (version **0.6.13**).
**Source plan:** `docs/ANDROID_COLLABORA_EDIT_PLAN.md`.

### What to verify (Android, on R5CWC356B2K)

1. **Item 4 — `Shared With Me` folder now lists direct shares.** In the Files tab navigate
   `_DotNetCloud → Shared With Me`. It must now list **`ShareTest.docx`** (a direct user share owned by another
   user) — previously the folder was empty and only the sidebar/pinned entry showed it. Tapping it must open
   the Collabora editor **view-only** (Collabora's read-only badge), exactly as the pinned entry does.
   - *Optional follow-up (client change, only if worthwhile):* the pinned **Shared With Me** entry could now
     read the fixed tree instead of `GET /api/v1/files/shared-with-me`, since the tree and the sidebar agree.
     Not required — if any client change is made, record it in this section.
2. **Item 5 — an unchanged save no longer grows the version counter.** In the Android editor open
   `Test.docx`, make **no** edits (or undo back to the same content), let it autosave / close-flush, then
   confirm via `CheckFileInfo.Version` that the **counter did not advance** (the number before the `_`; the
   `UpdatedAt` ticks after it still move) and that the versions list gains no new row. A **real** edit must
   still create a new version.

### Notes / non-changes

- **Item 1 (the "flapping 404") needs no client change** — it was a malformed probe URL on our side, not the
  app. **Item 2** (`Size` vs `contents`) likewise needs no change; keep comparing `Version`.
- The server deliberately keeps the **global** `(file,user)` session cap; a live 20-session load test was
  **not** run (it would hold real slots for 8 h 30 m) — the `503` path is covered by a unit test instead.
- Do **not** bump version numbers; the operator prepares version bumps only when cutting a release.

### Verification expected (report back in this section)

- Item 4: does `_DotNetCloud → Shared With Me` list `ShareTest.docx`, and does it open view-only?
- Item 5: the version counter before/after an unchanged save (must be unchanged), plus a real edit still
  incrementing it.

</details>

## Archived Handoff — Android: enforce the configured chat message length in the composer (✅ complete on both sides, 2026-09-28)

**Status:** ✅ **COMPLETE.** Server half: `GET /api/v1/chat/limits` written, unit-tested and deployed to **mint22 dev** (route proven live: `401` for the real route vs `404` for a bogus one). Client half: **implemented and on-device verified** by `monolith` (2026-09-28) — see _Client half — result_ below.
**Branch:** `feature/new-admin-settings`.
**Target machine:** `monolith` (Windows 11 — Android MAUI client only).
**Canonical spec:** `docs/CHAT_ADMIN_SETTINGS_PLAN.md`; admin reference `docs/admin/CHAT.md`.

### Why

The Chat module admin now configures a **maximum message length** (`Limits:MaxMessageLength`, default `10000`, hard ceiling `10000`). Until now the server simply rejected an over-long send with `400 VALIDATION_ERROR`, which the client surfaced as a failed send. The requirement is that the **message entry control itself** stops accepting input at the limit — the same change has been made in the Blazor composer, which now blocks input past the limit, shows a `used / max` counter and disables Send.

### New endpoint the client needs

`GET /api/v1/chat/limits` — **authenticated (any user, not admin)**, served by the Chat module host and reachable through the core proxy exactly like the other `/api/v1/chat/*` routes.

```json
{ "success": true, "data": { "maxMessageLength": 10000, "maxAttachmentsPerMessage": 10, "maxAttachmentSizeMb": 10 } }
```

- Read it once per session (or cache it briefly) — the values change only when an administrator edits them.
- A `503` with `CHAT_SETTINGS_UNAVAILABLE` means the host has no settings provider: fall back to the built-in defaults (`10000`, `10`, `10`) and leave the composer unrestricted rather than blocking the user.

### Work requested

1. Apply `maxMessageLength` to the Android chat message entry control so input beyond it is rejected, with a subtle `used / max` counter (red at the limit) mirroring the web composer.
2. Keep Send consistent with the limit — an over-limit message must not be submittable.
3. Keep the existing `400 VALIDATION_ERROR` handling as the safety net.

### Verification expected

- At the default `10000`: typing or pasting past the limit is impossible.
- Set the limit to e.g. `50` on `/admin/chat`, then confirm the entry control stops at 50 and the counter reflects it.
- A message at exactly the limit still sends.

### Server-side state (done, for reference)

- `GET /api/v1/chat/limits` added to `ChatController.GetChatLimitsAsync` (class-level `[Authorize]`, module proxy route `api/v1/chat`).
- Blazor enforcement: `MessageComposer.razor(.cs)` + `wysiwyg-editor.js` (`setMaxLength`, length-aware `HandleContentChanged`), limit resolved from `IChatSettingsProvider` in `ChatPageLayout`.
- Chat module tests **1488 pass / 0 fail**.
- Route re-probed from `monolith` 2026-09-28: `https://mint22:5443/api/v1/chat/limits` → **401** (auth required) vs `…/chat/zzz-not-a-route` → **404**; `https://cloud.dotnetcloud.net/api/v1/chat/limits` → **404** (the branch is not deployed to production yet).

### Client half — result: implemented + on-device verified (2026-09-28, client agent — `monolith`, R5CWC356B2K)

What landed (`DotNetCloud.Client.Android`):

- `Chat/ChatLimits.cs` — the limits record (with the built-in `10000 / 10 / 10` fallback and a surrogate-safe clamp) and `IChatRestClient.GetChatLimitsAsync` (+ `HttpChatRestClient`), which degrades to those defaults for a 503 `CHAT_SETTINGS_UNAVAILABLE`, a 404, or any transport failure so the composer is never left unable to send.
- `MessageListViewModel` — reads the limits when the channel opens, exposes `used / max` counter state, clamps text that exceeds the limit (including programmatic emoji/@mention inserts and text already present when a limit arrives), gates `SendCommand` on the limit, and rejects an over-size attachment before uploading it.
- `MessageListPage` — an Android `InputFilterLengthFilter` on the composer `EditText` (re-applied when the handler is rebuilt), so typing or pasting past the limit is impossible; the counter sits above the composer bar and turns red if the text ever exceeds the limit.

| Check | Evidence |
| --- | --- |
| Limits announced by the composer | counter rendered above the composer bar — `0 / 10000` on the real build, `0 / 50` with the temporary probe below |
| Input stops exactly at the limit | 60 characters typed into a limit of 50 → the editor held exactly **50** and the counter read **`50 / 50`** (screenshot) |
| A message at exactly the limit sends | the 50-character message posted (own bubble, "just now", composer cleared back to `0 / 50`), no `400 VALIDATION_ERROR` |
| Fallback path when the server has no limits endpoint | `logcat -s DotNetCloud`: `GetChatLimitsAsync HTTP 404 from https://cloud.dotnetcloud.net/api/v1/chat/limits; using built-in defaults.` |
| Build / tests | arm64 Debug **0 warnings / 0 errors**; Android tests **466 pass / 1 skip** (new `ChatLimitsTests` + 8 composer-limit tests, incl. that a lowered limit clamps text already typed) |

**Method:** the phone is signed in to `cloud.dotnetcloud.net`, which does **not** have the endpoint yet, so the fallback value was the one exercised on the wire. The `50` in the table comes from a temporary `ChatLimits.Defaults = new(50, 10, 10)` probe (per the repo's fault-injection E2E recipe), reverted before the final build was installed; the endpoint→limits mapping itself is covered by the unit test `InitializeAsync_LoadsAdminConfiguredLimits` (50 / 3 / 2 from the API).

⚠️ **Not exercised:** reading a real administrator-set value over the wire (`/admin/chat` = 50 while the phone is signed in to `mint22`), and the attachment-size pre-check (needs a file larger than the configured cap). Both need the operator: credentials for a `mint22` sign-in and/or an admin change. The client paths are otherwise covered as above.
## Archived Handoff — calendar reminder dispatch fixes (server: deployed + verified) + Android reminder alerts (verified on-device) (2026-09-27)

**Status:** ✅ **COMPLETE ON BOTH SIDES (2026-09-27).** Server: deployed + verified on `cloud.kimball.home` (15/15 targets, `/health/ready` Healthy 14/14, the long-lead window proven live on a 6.7-day-out event, `Type = Reminder` / `Priority = High` written once the `module-id` defect was fixed). Client: the **Android on-device E2E passed** on R5CWC356B2K (client agent — `monolith`, 2026-09-27) — see _Client half — E2E result_ below. Both halves' bullets are in Process Rules as **Archived**; the full records live in `CLIENT_SERVER_MEDIATION_ARCHIVE.md`.
**Scope:** deploy and verify (server) + on-device verify the duplicate-alert fixes (Android). The server code was already written, Release-built and unit-tested; verification then **exposed a pre-existing defect in the same path** (the Calendar host never sent the `module-id` gRPC header, so every capability call was rejected as `Unauthenticated`), which was fixed and re-verified in a second deploy — see the result section below.

### What changed (server)

1. **`ReminderDispatchService` — Calendar module** (`src/Modules/Calendar/DotNetCloud.Modules.Calendar.Data/Services/ReminderDispatchService.cs`).
   The scan window is now derived from the largest configured reminder offset instead of a fixed 24 hours. A reminder is due when `StartUtc - MinutesBefore <= now`, so the candidate events must be loaded from at least that far ahead; with the fixed window an event further away was never even loaded and a long-lead reminder could only fire once the event came within 24 hours (a one-week reminder therefore fired roughly six days late). New members: `MinimumLookAheadWindow` (24 h), `MaximumLookAheadWindow` (366 days) and `ResolveLookAheadWindowAsync` (a single `MAX(MinutesBefore)` query per 30 s scan).
2. **`CoreCapabilitiesServiceImpl.SendNotification` — Core.Server** (`src/Core/DotNetCloud.Core.Server/Grpc/Services/GrpcHealthServiceImpl.cs`).
   The `Category` a calling module supplies is now honoured instead of accepted-and-ignored. `Category = "Reminder"` (sent by the calendar's reminder handler) is stored as `NotificationType.Reminder` + `NotificationPriority.High` rather than a generic `Info`/`Normal`; absent or unknown categories keep the previous defaults, so no other module's notifications change (Chat's `ChatMention` / `IncomingCall` / etc. are unaffected).

### Why (context — the operator's bug report)

The operator received repeated *"Rush Concert … in 168 hours"* alerts on the phone at 08:00. The repeats were **client-side** (per-process alarm identity) and are fixed in the Android half of `fix/android-alerts`. Two genuine **server** defects surfaced while confirming that the server could not have produced them:

- the fixed 24-hour window above — the server would have fired that reminder about six days late, at ~36 hours before the event, not at 08:00 seven days out;
- ⚠️ **correction for the record:** an earlier assessment claimed each reminder produced **two** bell notifications. That is **wrong**, and the handoff deliberately records it so nobody "fixes" a non-existent duplicate. Module hosts run their own `InProcessEventBus`, the `PublishEvent` capability is a documented no-op, and nothing in the Calendar host subscribes to `ReminderTriggeredEvent` — so that publish is inert. Exactly **one** notification is produced, by `CalendarReminderEventHandler` through the `SendNotification` capability; the publish is now documented as inert on the code itself and becomes live only if module→core event forwarding is ever implemented.

### Deploy

```bash
git fetch origin && git checkout fix/android-alerts && git pull
sudo ./scripts/deploy.sh --force --verify
```

Expected: **15/15 targets**, `/health/ready` Healthy **14/14**, no pending migrations, release build 0 warnings.

### Verify (server side)

1. **Hosts rebuilt** — the deployed `dotnetcloud.calendar.dll` contains `ResolveLookAheadWindowAsync` and the deployed `DotNetCloud.Core.Server.dll` contains `MapNotificationCategory` (grep the deployed assemblies, or compare md5 against the build output as with previous handoffs).
2. **Window** — optional end-to-end proof: create a temporary event **8 days out** owned by a known user with a **7-day (10080 min)** `Notification` reminder. Within one scan (≤30 s) the reminder must be **dispatched now**, and an in-app notification must appear in that user's bell — previously nothing happened until the event came within 24 hours. **Delete the temporary event afterwards.**
3. **Notification type** — the notification created in step 2 must be `Type = Reminder` and `Priority = High` (previously `Info`/`Normal`).
4. ⚠️ **Expect a one-off catch-up burst.** The first scan after this deploy dispatches every *never-logged, still-due* reminder inside the new window — long-lead reminders that were previously unreachable included. This is intended (`ReminderLog` still guarantees once-only delivery) and must not be mistaken for a regression.
5. **Tests here** — Calendar module **205 pass / 0 fail**; Core.Server **796 pass**, 1 **pre-existing** `ProgramRootCaTests` failure (Windows path separator, unrelated — recorded in `/memories/repo/DotNetCloud.md`), 1 skip; full `DotNetCloud.CI.slnf` Release build 0 warnings / 0 errors.

### ✅ Result — deployed + verified (2026-09-27, server agent — `cloud.kimball.home`)

Two deploys, both `sudo ./scripts/deploy.sh --force --verify`:

| Check | Result |
| --- | --- |
| Deploy 1 (`fix/android-alerts` @ `23876408`) | **15/15 targets**; `.last-deploy-commit` = `238764083a10`; version **0.6.12**; no pending migrations |
| Assembly hashes | `DotNetCloud.Core.Server.dll` `652e2aeb…`, `dotnetcloud.calendar.dll` `9609058f…`, `DotNetCloud.Modules.Calendar.Data.dll` `5f331d88…` — all md5-identical to the build output |
| New members deployed | `ResolveLookAheadWindowAsync` / `MinimumLookAheadWindow` / `MaximumLookAheadWindow` (Calendar.Data), `MapNotificationCategory` (Core.Server) |
| `/health/ready` | **Healthy — 14 module(s), all healthy**; `database` Healthy; `blazor.web.js` **200** |
| **Window fix — live proof (no synthetic data)** | the operator's own live *"Rush Concert!"* event `01a05609-…9ed7d` (start `2026-10-04 14:00Z`, **6.7 days out**) had its 10080-min reminder dispatched **on the first scan after the restart** (`23:46:53Z`, ~1.8 min after start) → `core.ReminderLogs` row with `Success = 1`. The old 24 h window could not have loaded that event at all — it would have fired ~5.7 days late |
| ⚠️ **Notification leg FAILED (deploy 1)** | `Calendar reminder triggered` → `Failed to send in-app notification … Grpc.Core.RpcException: Unauthenticated … "Missing module-id metadata header"`, likewise on `BroadcastRealtimeEvent`. **Zero** notification rows were created — the table contains **no `Reminder` row at all, ever** |
| Deploy 2 (the `module-id` fix) | **15/15 targets**, Healthy **14/14**, `blazor.web.js` 200, calendar host md5-identical to the build output, and the `module-id` / `DOTNETCLOUD_MODULE_ID` literals present in the deployed host |
| **Notification leg — live proof** | the same reminder re-armed (its stale `ReminderLogs` row deleted: it had been dispatched but never delivered); on the next scan the core logged `SendNotification: 'Rush Concert!' to 1 recipients from module dotnetcloud.calendar` and `gRPC call completed …/SendNotification` (accepted, not rejected), the calendar host logged `Reminder dispatched … (Notification, 10080min before)`, a fresh `ReminderLogs` row landed with `Success = 1`, and `dbo.Notifications` gained `Type = Reminder`, `Priority = High`, `Title = Rush Concert!`, `Message = Starts in 9464 minutes`, `ActionUrl = /apps/calendar/events/01a05609-…` |
| Rejections since | **0** `missing module-id metadata` |
| Tests | Calendar module **208 pass / 0 fail** (205 + 3 new header-contract tests); `DotNetCloud.CI.slnf` Release build **0 warnings / 0 errors** |

⚠️ The catch-up burst predicted above arrived exactly as expected — the operator's still-due long-lead reminder was dispatched on the first post-deploy scan. `ReminderLog` still guarantees once-only delivery.

**Newly found + fixed defect (pre-existing on `main` — not introduced by this branch).** `Calendar.Host` built a bare `CoreCapabilitiesClient` and invoked it without the `module-id` metadata header, so Core.Server's `AuthenticationInterceptor` rejected **every** capability call from the Calendar host as `Unauthenticated`. Consequence: **calendar reminders had never reached the bell** (the only rows in the notifications table were 5 `dotnetcloud.files` Share entries), and the `Category = "Reminder"` mapping added by this branch was therefore unreachable. Fixed in `CalendarReminderEventHandler` (2 call sites) and `CalendarEventBroadcastHandler` (1), matching the pattern already used by the Chat/Tracks hosts and by `GrpcTeamDirectory` / `SearchIndexEventBridgeHandler`; `_moduleId` now comes from the supervisor-provided `DOTNETCLOUD_MODULE_ID`. Regression tests added in `CalendarReminderEventHandlerTests` (header on notify, header on broadcast, broadcast still attempted when the notify leg is rejected). **Still open elsewhere:** Files' own `CoreCapabilitiesClient` (`Modules/Files.Data/Services/CoreCapabilitiesClient.cs`) attaches no `module-id` header either, so any Files capability call would be rejected the same way — out of scope for this handoff, recorded for a follow-up.

### Out of scope (do NOT start)

- **Module→core event forwarding** (`PublishEvent` needs an event-type registry). The inert `ReminderTriggeredEvent` publish stays as-is for the day that lands.
- `NotificationProducer` / `NotificationEventSubscriber` in Core.Server — they only handle events published **inside** Core.Server, so they need no change.

### On completion — archive step (MANDATORY, both agents)

> **Both agents' archive steps are DONE (2026-09-27):** this section is retitled, the Process Rules bullets are `Archived` (`server agent — cloud.kimball.home` for the deploy, `client agent — monolith` for the Android E2E), and the full records are prepended to `CLIENT_SERVER_MEDIATION_ARCHIVE.md`. **No open items on this handoff.**

A finished item must not be left standing as an Active Handoff. When the work in this section is verified:

1. **Retitle this section** to `## Archived Handoff — Server: calendar reminder dispatch fixes deployed + verified on cloud.kimball.home (YYYY-MM-DD)` and rewrite the status line as ✅ completed with the deploy evidence (deploy targets, `/health/ready`, assembly md5 vs build output, the `Type = Reminder` / `Priority = High` check, and the catch-up burst actually observed).
2. **Move this item's bullet in Process Rules** from `🔄 Active (server agent — …)` to `**Archived (server agent — cloud.kimball.home):** …` with a one-line outcome.
3. **Append the full record to the top of `CLIENT_SERVER_MEDIATION_ARCHIVE.md`** as `## Archived: Server agent (cloud) — calendar reminder dispatch fixes (long-lead window + notification category) deployed + verified (YYYY-MM-DD)`.
4. The client half (`monolith`) performs the same three steps for the Android side once its on-device E2E passes: bullet → `**Archived (client agent — monolith):** …`, and an archive entry `## Archived: Client agent (monolith) — Android calendar reminder alerts (duplicate-alert fix) on-device verified (YYYY-MM-DD)`.

### Client half — E2E result: PASSED on-device (2026-09-27, client agent — `monolith`, R5CWC356B2K)

The Android fixes for the duplicate phone alerts (stable alarm identity, delivery-once, real remaining time in the body, reminder-picker alignment) were complete and unit-tested but deliberately **not part of the branch's first push** — they landed as a follow-up change once their on-device E2E passed. **It passed (2026-09-27):**

| Check | Evidence |
| --- | --- |
| One alert per reminder, at its trigger time | the operator's own one-week reminder (_Rush Concert!_, 10080 min, 6.7 days out) fired **once**, as a catch-up on the first post-boot scan after a reboot purged the legacy arms (`Scheduled 1 calendar reminder alarm(s), cancelled 0 stale, (1 catch-up)` → notification **id 4314**) |
| No repeat after resync / boot / reconnect | app restart + calendar load, a second calendar load, a real `SignalR reconnected (connId=…)`, and a **second reboot** each logged `Scheduled 0`, with exactly **one** `nm.Notify` for the whole run |
| Body shows the real remaining time | `android.text=String (Starts in 6 days)` — not the configured “in 168 hours” |
| “1 day before” stores 1440 | three times the armed alarm's trigger was exactly 24 h before the event start (for 9/30, 10/1 and 10/20 events), the editor re-opened showing “1 day before” with no custom-offset hint, and the picker lists 7 correctly paired options |
| Deleting an event cancels its armed alarm | after the delete the alarm was gone from `dumpsys alarm`'s pending list (`NNN pending alarms:` block) |

Unit tests **479 pass / 1 skip**; arm64 Debug build **0 warnings / 0 errors**. ⚠️ **Gotcha for the next agent:** `dumpsys alarm`'s **“Addition history”** section keeps fired *and* cancelled alarms — reading it as the pending list makes a working cancel look broken; the pending list is the `NNN pending alarms:` block.

**Test data:** every temporary event used for the E2E was deleted afterwards (the server confirmed each with a `CalendarEventDeleted` realtime event).

### Client half — what landed (commit pending the operator's approval)

`Services/CalendarAlarmIdentity.cs` (process-stable FNV-1a request code + notification id), `Services/CalendarReminderPlanner.cs` (pure planning: catch-up-once, delivered-never-again, stale-alarm cancellation), `Services/CalendarReminderAlarmStore.cs` (persists armed alarms + delivered occurrences), `Services/CalendarReminderText.cs` (body from the real time remaining), plus `CalendarReminderScheduler`, `CalendarAlarmReceiver`, `EventEditViewModel`/`EventEditPage.xaml` and the 33 new `CalendarReminderAlarmTests`.

### Original hand-back relay (executed 2026-09-27)

```
<commit-hash> — Server deploy verified. Handing back to monolith: pull fix/android-alerts and continue from the Active Handoff in docs/development/CLIENT_SERVER_MEDIATION_HANDOFF.md.
```

The phone E2E (client agent — `monolith`) was: one alert per reminder at its trigger time, no repeat after a resync / boot / SignalR reconnect, the body showing the real remaining time, and "1 day before" storing 1440. ✅ **All four passed.**

⚠️ The E2E creates a temporary calendar event, and with the window fixed the server will now legitimately dispatch its reminder too — delete the test event afterwards and ignore/clear any bell entry it produced. (Done: the test events and their alarms were removed; the bell entry came from the server side and was left for the operator to clear.)

## Archived Handoff — core-proxy header-duplication fix + chat-alerts poll `304`: deployed + verified end-to-end (server `cloud` + client `monolith`) (2026-09-19)

**Status:** ✅ **completed on both sides** (2026-09-19) — the header-duplication fix is deployed to `cloud` and the `304` leg is proven live there; the **phone-side `304` confirmation is now done as well** (client agent — `monolith`, on-device, wire evidence in this section). **No open items.** Full detail in `CLIENT_SERVER_MEDIATION_ARCHIVE.md`; the original root-cause analysis is kept below for the record.
**Branch:** the chat-alerts feature branch (server + client halves both on it).
**Canonical spec:** `docs/ANDROID_CHAT_BACKGROUND_ALERTS_PLAN.md` (design, adopted), including its **"As built"** section (file list + findings). Read that first; it supersedes the older drafts throughout the document.

### ✅ Server half — DONE, deployed to `cloud.kimball.home` (2026-09-19, server agent — `cloud`)

The aggregate itself is live and needs no further server work. The deploy shipped `GET /api/v1/chat/alerts` (`ChatController.GetAlertsAsync` → `IChannelMemberService.GetAlertsAsync`): a constant-cost aggregate over `{ v, unread, mentions, unmutedUnread, unmutedMentions, topChannelId, changedAt }`, with a deterministic SHA-256 `ETag` and `If-None-Match` → `304`. Purely additive — `GET /api/v1/chat/unread` and `GetUnreadCountsAsync` are untouched, and there are **no migrations**. No separate push infrastructure was needed or built. **The only server-side item left is the proxy fix below.**

| Check | Result |
| --- | --- |
| `dotnet build -c Release` | **0 warnings / 0 errors** |
| Chat module tests | **1432 pass / 0 fail** |
| `sudo ./scripts/deploy.sh --force --verify` | **15/15 targets**, module-host assembly hashes verified |
| Deployed Chat host | `/opt/dotnetcloud/modules/dotnetcloud.chat/dotnetcloud.chat.dll` rebuilt **03:43**, `GetAlertsAsync` present |
| Deployed DLL ↔ build output | **md5 identical** — `fc675c009cd853a52bbb0665a0b5c403` (deployed == `Modules.Chat.Host/bin/Release/net10.0`) |
| Deploy marker | `/opt/dotnetcloud/server/.last-deploy-commit` = `99474bc3` = branch HEAD |
| `/health/ready` | **Healthy — 14 module(s), all healthy** |
| `_framework/blazor.web.js` | **200** |
| Migrations | **none** (no schema change) |

**Routing proof through the gateway** (live on `cloud`, `https://localhost:5443`):

```bash
curl -sk -o /dev/null -w '%{http_code}\n' https://localhost:5443/api/v1/chat/alerts         # → 401  (route EXISTS; auth required)
curl -sk -o /dev/null -w '%{http_code}\n' https://localhost:5443/api/v1/chat/zzz-not-a-route  # → 404  (control: bogus route)
```

The `401` vs `404` contrast is the evidence: the core server's prefix route (`["api/v1/chat"] = "dotnetcloud.chat"`) matched **and** the Chat module host resolved the `alerts` endpoint. A stale or unpublished module host would answer `404` exactly like the control.

> ⚠️ **Not run on the server: the authenticated `200` / `If-None-Match` → `304` leg.** `cloud` has no non-interactive way to mint a bearer token — the seeded OIDC clients are `authorization_code` + `refresh_token` plus one `device_code`, there is no CLI token command, and no token was cached. That check is now the first item for `monolith` below.

### ✅ Client E2E — DONE, on-device verified (2026-09-19, client agent — `monolith`, phone R5CWC356B2K)

Run with the branch's own arm64 Debug build (`adb install -r --no-incremental`; build **0 warnings / 0 errors**, Android tests **433 pass / 1 skip**), signed in to `cloud.dotnetcloud.net`:

| Check | Result |
| --- | --- |
| Job **3108** (`ChatAlertJobService`) | `PERSISTED`; `Minimum latency +5m0s`, `Max execution delay +6m0s`; **any** network (`NOT_BANDWIDTH_CONSTRAINED`) — **not** the media job's unmetered `3107` |
| Poll through the gateway, authenticated | `GET /api/v1/chat/alerts` → **`200`** with the app's own bearer token (the pre-deploy `404` is gone) |
| Headless wake with the app **not running** | the job starts the process (`Background chat alert poll started (headless)`), polls and re-arms itself (`scheduled in 60s` while unread, `300s` when idle) |
| **The alert itself** | message sent while the app process was **dead** → the poll logged `finished (Alerted, pending: True)`, `posted=True`, `foreground=False`, and posted **one generic notification**: `channel=chat_messages`, `android.title=String (New message)`, `android.text=String ()` — **no body, no sender, no channel name** |
| Tap → channel | the tap opened **exactly** the alert's channel (`groupKey=dnc_chat_019fd4f0-…` → `MessageListViewModel … STARTED for channel 019fd4f0-…`) |
| Read clears the alert | after reading, the next poll logged `Suppressed, pending: False` and fell back to the idle `300s` cadence, posting **no** second notification |
| Muted channel | message into a **muted** DM → `Suppressed, pending: False`, **no notification at all** (mute is absolute — the server's `unmutedUnread` stays 0 while `unread` counts it) |
| No double alert | when the in-app SignalR path had already notified, the following poll logged `Suppressed` — exactly one alert per message |
| No foreground service | `dumpsys activity services net.dotnetcloud.client` → **empty** (log shows `ChatConnectionService destroyed`); no `startForegroundCount` |

### ✅ FIXED + VERIFIED (server agent — `cloud`, 2026-09-19): the core proxy no longer forwards headers twice, so `304` now happens

**Found while running the E2E above; fixed and unit-tested on `monolith` (see the commit), then deployed and re-verified on `cloud`.**

#### Deploy + `304` re-verify results (server agent — `cloud`, 2026-09-19)

| Check | Result |
| --- | --- |
| `dotnet build` (solution filter + CLI) | **0 warnings / 0 errors** |
| `ModuleApiProxyTransformerTests` | **4/4 pass** (written failing-first against the old code) |
| `sudo ./scripts/deploy.sh --force --verify` | **15/15 targets**, all core + module-host hashes verified |
| Deployed core DLL ↔ build output | **md5 identical** — `afae9c503c2c98a44bd27c69601218dd` |
| Deploy marker | `/opt/dotnetcloud/server/.last-deploy-commit` = `f019f027a6d6` = branch HEAD; version `0.6.10` |
| Migrations | **none pending** (core up to date; module schemas initialized) |
| `/health/ready` | **Healthy — 14 module(s), all healthy**; `database` Healthy |
| `_framework/blazor.web.js` | **200** |
| Route proof | `GET /api/v1/chat/alerts` → **`401`** vs control `/api/v1/chat/zzz-not-a-route` → **`404`** |
| **Leg 1** — authenticated GET | **`200`**, 189 bytes, `ETag: "DB6D6150AA2670C1D275EEFF8E5D2DFB"` |
| **Leg 2** — same GET + `If-None-Match` | **`304`**, **0 bytes** ✅ |

Leg 1 → leg 2 is the direct evidence: with the old duplication the module host saw `"…","…"`, could never equal the ETag, and always answered `200` with the full aggregate body.

Reproduce with the new reusable script (it authenticates through `/auth/session/login` + PKCE, so the account must have **no MFA**; note the login binds the credential as `[FromForm] username`, **not** an email field):

```bash
DNC_EMAIL=<username> DNC_TARGET=/api/v1/chat/alerts ./scripts/verify-module-proxy-if-none-match.sh
# → leg 1 200 + ETag, leg 2 304 empty body, "PASS: conditional GET honoured"
```


- **Symptom:** the client sends `If-None-Match: "EA7D5405675524624C3DFFCA9617CCE8"` and the server answers **`200`** carrying **the same** `ETag` — the token matches, yet the conditional still misses, so every poll re-computes and re-sends the aggregate.
- **Root cause:** `ModuleApiProxyTransformer.TransformRequestAsync` (`src/Core/DotNetCloud.Core.Server/Program.cs`) calls `base.TransformRequestAsync` — which **already copies every request header** except the hop-by-hop ones — and then adds **every** header a second time. `TryAddWithoutValidation` appends instead of replacing, so the module host receives two `If-None-Match` values and `Request.Headers.IfNoneMatch.ToString()` becomes `"…","…"`, which can never equal the token. The old code special-cased only `Authorization` / `X-Device-*`, which is why the duplication went unnoticed.
- **Blast radius:** every module REST endpoint that depends on conditional headers — chat alerts, **Files chunk `If-None-Match` dedup**, Bookmarks ETag. Silent degradation only (extra bandwidth/CPU on both sides), no data loss.
- **Fix:** skip any header already present on the proxy request (`proxyRequest.Headers.Contains(header.Key)`); headers the base skips (hop-by-hop) are still forwarded. The class was made `internal` so it is unit-testable.
- **Tests:** `tests/DotNetCloud.Core.Server.Tests/Proxy/ModuleApiProxyTransformerTests.cs` (4 tests) — **written first and failing** against the old code (`If-None-Match` count `expected 1, actual 2`), green after the fix. Core.Server suite **784 pass / 1 skipped**; the single failure is the pre-existing `ProgramRootCaTests.GetRootCaPath_AbsolutePath_ReturnsSiblingRootCa`.

**Done on `cloud`:** deployed the branch (`sudo ./scripts/deploy.sh --force --verify`) and re-ran the two-leg check:

```bash
curl -sS -D- -o- -H "Authorization: Bearer $TOKEN" https://cloud.dotnetcloud.net/api/v1/chat/alerts
# → 200 + the { success, data } envelope + an ETag header

curl -sS -D- -o- -H "Authorization: Bearer $TOKEN" \
     -H 'If-None-Match: "<the etag above>"' https://cloud.dotnetcloud.net/api/v1/chat/alerts
# → 304, empty body
```

**✅ DONE (client agent — `monolith`, 2026-09-19, phone R5CWC356B2K): the `304` is confirmed from the device itself, and the changed path is regression-checked.**

| Check | Evidence |
| --- | --- |
| Job armed | job **3108** `PERSISTED`, **any** network (not the media job's unmetered `3107`), min latency 60 s / max delay 120 s while unread |
| Unchanged state → **`304`** | forced run → `[ClientHandler] Received HTTP response headers … - 304` + `finished (UpToDate, pending: True)` — the aggregate body was **not** read |
| Changed state → **`200`** | a message into a non-muted channel while the app process was **dead** → `- 200` → `finished (Alerted, pending: True)` |
| Alert posted | `NotificationRecord … pkg=net.dotnetcloud.client id=5932 channel=chat_messages groupKey=dnc_chat_019fd4f0-…`, `android.title=String (New message)`, `android.text=String ()` — generic, **empty body**, timestamped at the poll |
| Tap deep-link | `Deferring the notification deep link … MessageList?channelId=019fd4f0-…` → `[MessageListViewModel] InitializeAsync STARTED for channel 019fd4f0-5170-7ee4-9307-a4a4b8772f99` |
| Read clears it | **0** notification records for the package afterwards; the next forced poll returned `304` (`UpToDate`) — **no second notification** |
| No foreground service | `dumpsys activity services net.dotnetcloud.client` → `(nothing)` |

Recipe (kept for reuse — executed on `R5CWC356B2K` 2026-09-19):

1. Confirm the persisted job is still armed (use `am kill`, **never** `am force-stop` — it cancels the job):
   `adb shell dumpsys jobscheduler | grep -A11 '/3108:'` → job **3108** `PERSISTED`
2. With **no** chat activity since the last poll, force one run:
   `adb shell cmd jobscheduler run -f net.dotnetcloud.client 3108`
3. Watch the poll output:
   `adb logcat -s DotNetCloud`
   - ✅ Expected: `Chat alert poll: aggregate unchanged` (`ChatAlertPollOutcome.UpToDate`) — a `304`, and the aggregate body was **not** read.
   - ❌ Regression: the poll takes the full-read path for unchanged state, or the request is answered `200` with a body.
4. ✅ Regression-checked: a message to a **non-muted** channel while the app was closed produced `- 200` → `finished (Alerted, pending: True)` and **one generic notification** (title "New message", empty body) that deep-linked to exactly its channel; it was cleared on read with **no** second notification. The `200` leg needs a message from **another user** (a moderator action from the web client) — a same-user message cannot create unread, so it cannot exercise the alert path.

### Notes / gotchas

- The client is already on the branch and unit-tested (433 pass / 1 skip after the prune); the arm64 Debug build is 0 warnings / 0 errors.
- **The client wake path AND the alert itself are verified on-device** — see the results table above (2026-09-19, R5CWC356B2K). The pre-deploy `404` is gone; the remaining gap is only the `304` optimization, and its cause is the proxy duplication described above (not the Chat endpoint).
- **Whenever `posted` must be observed** (poll-only alert with the app closed), note that the *in-app* SignalR path and the Doze alarm both post through the same notifier: if the process is still alive when a message arrives, one of them wins and the poll then correctly logs `Suppressed`. Kill the process (`adb shell am kill net.dotnetcloud.client`) instead of `am force-stop` — **`am force-stop` cancels the persisted job**, and `am kill` leaves it armed (`dumpsys jobscheduler | grep -A11 '/3108:'`).
- The abandoned push connector was **deleted outright** in this branch: do not be surprised that the app no longer contains a receiver/registration state machine. The notification payload contract + generic renderer remain and are used by both the live SignalR path and the poll.
- The idle poll is **three cheap constant queries** and **zero aggregate queries** (not literally zero queries) — stated accurately in the plan so nobody is surprised by the DB cost.
- The Doze path uses `setExactAndAllowWhileIdle`, which the app already requests for calendar reminders; when the user has not granted it the inexact variant is used and only the latency stretches.

## Archived Handoff — Server: deploy the chat-alerts aggregate to `cloud.kimball.home` (2026-09-19) ✅ COMPLETED

**Status:** completed ✅ (2026-09-19, server agent — `cloud`) — deployed and verified. **The Android on-device E2E was completed by the client agent (`monolith`), and the follow-up core-proxy `304` fix is archived above — nothing outstanding.**
**Branch:** the chat-alerts feature branch · **Target:** core server + the Chat module host on `cloud.kimball.home`. **No extra DNS record, certificate entry, additional service or proxy rule was involved.**

`GET /api/v1/chat/alerts` (`ChatController.GetAlertsAsync` → `IChannelMemberService.GetAlertsAsync`) is live: build **0 warnings**, Chat module tests **1432 pass / 0 fail**, `deploy.sh --force --verify` **15/15 targets** with module-host assembly hashes verified, `/health/ready` **Healthy 14/14 modules**, `blazor.web.js` **200**, **no migrations**. Purely additive — `GET /api/v1/chat/unread` and `GetUnreadCountsAsync` are untouched. Full implementation detail + verification in `CLIENT_SERVER_MEDIATION_ARCHIVE.md`.

<details><summary>Original handoff text (superseded — kept for the root-cause record)</summary>

### What was deployed

- `GET /api/v1/chat/alerts` (`ChatController.GetAlertsAsync`) → `{ v, unread, mentions, unmutedUnread, unmutedMentions, topChannelId, changedAt }`, with `ETag` / `If-None-Match` → `304`.
- `IChannelMemberService.GetAlertsAsync` (`ChannelMemberService`) — constant query cost regardless of the caller's channel count, with a deterministic SHA-256 entity tag (**never** `string.GetHashCode()`: .NET randomizes string hashing per process, which would break conditional polling on every module-host restart).
- **Additive:** `GET /api/v1/chat/unread` and `GetUnreadCountsAsync` are untouched, so nothing else changes behaviour. **No migrations** — no schema change at all.
- **No gateway change is needed:** `Core.Server/Program.cs` routes by *prefix* (`["api/v1/chat"] = "dotnetcloud.chat"`), so `/api/v1/chat/alerts` is matched without any edge configuration.
- ⚠️ **No separate push infrastructure was needed**: no push transport implementation, no device-registration persistence, no extra DNS record or certificate, no proxy route.

### Original deploy steps (executed 2026-09-19)

1. Pull the branch used for the chat-alerts work.
2. `dotnet build -c Release` (expect 0 warnings) and `dotnet test` for the Chat module if you want your own evidence.
3. `sudo ./scripts/deploy.sh --force --verify` on `cloud.kimball.home`.
4. Confirm `/health/ready` Healthy and the usual module count.

</details>

## Archived Handoff — SyncTray test machine: DB Outage SyncTray Simulation (plan §11.4) ✅ PASS

**Status:** completed ✅ (2026-08-24, client agent — `Windows11-DNC`)
**Branch:** `fix/database-offline-recovery`
**Canonical plan:** `docs/DB_OUTAGE_RESILIENCE_PLAN.md` §11.4 (SyncTray simulation)

### Client pre-requisite (done)
- SyncTray **0.4.07** rebuilt from HEAD (`cbddab37`) and installed to `C:\Program Files\DotNetCloud\DesktopClient\SyncTray` (updater 0.4.07 too; old 0.4.02 backed up to `SyncTray.bak-0.4.02`).
- Server verified Healthy before outage: `/health/ready` Healthy, `database` Healthy, 14/14 modules.
- SyncTray running, 1 account, token valid, sync idle (0 changes) → tray green.

### Outage phase (moderator: `sudo systemctl stop dotnetcloud`)
- ✅ Server confirmed down: `cloud.dotnetcloud.net:443` connection refused.
- ✅ **Tray → gray** within one backoff interval: `10:04:40 WRN Server unreachable while syncing context` → `SyncEngine` sets `SyncState.Offline` → tray `TrayState.Offline` (gray); tooltip "DotNetCloud Sync — server unreachable, retrying automatically".
- ✅ **Automatic retry/backoff**: SSE reconnects 2s → 4s → 8s → 16s → 32s → 60s (attempts 1–8), then holds at 60s.
- ✅ **"Sync now" fast-fail**: connection-refused fails fast; `TimeoutHandler` caps requests at 30s; sync pass observed failing in ~12s. No hang.

### Recovery phase (moderator: `sudo systemctl start dotnetcloud`)
- ✅ Server recovered: `/health/ready` Healthy, `database` Healthy, 14/14 modules.
- ✅ **Automatic recovery, no manual restart**: failing sync passes at 10:07:25/10:07:45 (server still down) → successful pass at 10:08:04 (`Sync pass complete, RemoteChanges=0, LocalQueued=0, LocalApplied=0`) → `SyncState.Idle`.
- ✅ SSE reconnected automatically at **10:08:52** (within the 60s backoff cap).
- ✅ Tray returned to **green/idle** (visually confirmed by moderator).

**Result: PASS** — no client regressions observed. Evidence in `%LOCALAPPDATA%\DotNetCloud\logs\sync-tray20260824.log`.

## Archived Handoff — Android test machine: DB Outage Android Simulation (plan §11.5) ✅ PASS

**Status:** completed ✅ (2026-08-24, client agent — `monolith`)
**Branch:** `fix/database-offline-recovery`
**Canonical plan:** `docs/DB_OUTAGE_RESILIENCE_PLAN.md` §11.5 (Android simulation)
**Prerequisite (DONE — server agent):** Server deploy verified on `cloud.kimball.home` (`https://cloud.dotnetcloud.net/`): resilience code live, `/health/ready` Healthy, `database` Healthy, 14/14 modules. §11.2/§11.3 + integration tests passed. SyncTray client simulation §11.4 → PASS (archived above).

### Client pre-requisite (done)
- Android **0.4.07** rebuilt from HEAD (`8bdc1f57`) arm64-debug and installed to physical phone (Samsung S24 Ultra, `R5CWC356B2K`). Logged in to `https://cloud.dotnetcloud.net/`, SignalR connected, channels loaded.
- Server verified Healthy before outage: `/health/ready` Healthy, `database` Healthy, 14/14 modules.

### Outage phase (moderator: `sudo systemctl stop dotnetcloud`)
- ✅ Server confirmed down: `cloud.dotnetcloud.net:443` connection refused.
- ✅ **Global red banner appeared** ("Can't reach server — showing cached data. Changes will be queued.") over the channel list.
- ✅ **Chat showed cached messages** (Test 6/7/8, Aug 5 "Posting remotely" msg, etc.) with the banner still visible.
- ✅ **Sending a message queued it**: `OFFLINE_QUEUE_TEST_1301` appeared in the list with "just now" + the "Message queued — will send when you're back online." banner.

### Recovery phase (moderator: `sudo systemctl start dotnetcloud`)
- ✅ Server recovered: `/health/ready` Healthy, `database` Healthy, 14/14 modules.
- ✅ **Banner cleared automatically** (≤ ~20 s probe interval; confirmed via UI dump — banner gone).
- ✅ **Queued message flushed**: `GetMessagesAsync` fetched `OFFLINE_QUEUE_TEST_1301` from the server; message shows as sent ("1m ago", no queued indicator).
- ✅ SignalR reconnected automatically (`JoinChannelGroupAsync` joined `chat-channel-…`).

### Client bugs found & fixed during the sim (committed on this branch)
1. **Android receiver/service `Name` bug → cold-start crash.** `CalendarBootReceiver`, `CalendarAlarmReceiver`, `FcmMessagingService` were declared both manually in `AndroidManifest.xml` (`.X` → `net.dotnetcloud.client.X`) and via `[BroadcastReceiver]`/`[Service]` attributes without explicit `Name`, so the generated Java class landed in a `crc…` package → `ClassNotFoundException` when Android instantiated it (the sticky `BOOT_COMPLETED` broadcast crashed every cold start). Fixed by adding `Name = "net.dotnetcloud.client.X"` to the attributes (mirrors the working `[Service(Name=…)]` pattern).
2. **Phase E banner overlay crashed launch.** Wrapping the `Shell` in a `Grid` violates MAUI's "Parent of a Page must also be a Page". Replaced with a native Android platform overlay on `Android.Resource.Id.Content` driven by `ConnectivityViewModel`, offset below the status bar (`ResolveStatusBarHeight`). Old `ConnectivityBannerView.xaml` deleted.

**Result: PASS** — no client regressions. Evidence: `dnc-banner-visible.png`, `dnc-message-queued.png`, `dnc-recovered.png` (on monolith), UI-dump text nodes, and logcat (`adb logcat`).

## Archived Handoff — Android AI tab Phases B–F + E2E verification (2026-08-29) ✅ PASS

**Status:** completed ✅ (2026-08-29, client agent — `monolith`; server agent — `cloud.kimball.home`)
**Branch:** `feature/android-ai-tab`
**Canonical plan:** `docs/ANDROID_AI_TAB_PLAN.md`
Android AI tab implemented; server-side REST/Bearer 500 fixed + deployed; full E2E verified on-device (Samsung R5CWC356B2K). Full detail in `CLIENT_SERVER_MEDIATION_ARCHIVE.md`.

## Archived Handoff — AI request queueing: deploy to cloud.kimball.home ✅

**Status:** completed ✅ (2026-09-01, server agent — `cloud.kimball.home`)
**Branch:** `feature/ai-queuing` (deployed HEAD `846e3b17`)
**Canonical plan:** `docs/AI_REQUEST_QUEUEING_PLAN.md`
**From:** client agent (`monolith`), 2026-09-01

### Result (server-side verified on cloud.kimball.home)

- Deployed via `scripts/deploy.sh` (full build, all 15 targets). `dotnetcloud.ai.dll` + `DotNetCloud.Modules.AI.Data.dll` + AI RCL hash-verified in all 3 deploy locations.
- `/health/ready` **Healthy**; **14/14 modules** Running (incl. `dotnetcloud.ai`); `blazor.web.js` 200 (no static-asset regression).
- `dotnet test tests/DotNetCloud.Modules.AI.Tests/` → **35/35 passed** (incl. `AiCompletionQueue`).
- `GET /api/v1/ai/settings` → **401** without token (route live, `[Authorize]`).
- DB-backed settings confirmed in `dbo.SystemSettings`: `DefaultModel=gemma4:12b`, `Provider=ollama`, `ApiBaseUrl=http://monolith.kimball.home:11434/`.
- Ollama on `monolith.kimball.home:11434` reachable and serving `gemma4:12b` (matches DB).
- ⚠️ Token-authenticated settings response + Blazor "Generating…"/queue-position UI checks require a real user session (server agent cannot obtain a token without a password) — **left for user/browser verification** (see Active Handoff).

## Archived Handoff — AI request queueing: deployed to cloud + user-verified (2026-09-01) ✅ PASS

**Status:** completed ✅ (2026-09-01, server agent — `cloud.kimball.home`; user verification)
**Branch:** `feature/ai-queuing` (deployed commit `846e3b17`; HEAD `bda72641`)
**Canonical plan:** `docs/AI_REQUEST_QUEUEING_PLAN.md`
AI request queueing (FIFO `AiCompletionQueue`, live queue-position status, DB-backed DefaultModel, "Generating…" status fix) deployed to cloud and verified working in the browser. Full detail in `CLIENT_SERVER_MEDIATION_ARCHIVE.md`.

## Archived Handoff — Server: Blazor AI chat Abort button + auto-scroll (2026-09-01) ✅

**Status:** completed ✅ (2026-09-01, server agent — `cloud.kimball.home`)
**Branch:** `feature/ai-queuing` (deployed HEAD `76d9f1f4`; + new commit with the implementation)
**From:** client agent (`monolith`), 2026-09-01
**Canonical plan:** `docs/AI_REQUEST_QUEUEING_PLAN.md`
**Reference (Android impl):** commits `471e0c3b` (Abort button + stream-silence watchdog) and `c1b98997` (Abort visible during generating + auto-scroll streaming output)
**Target:** server `cloud.kimball.home` (`https://cloud.dotnetcloud.net/`)

**Task:** add two UX improvements to the Blazor AI chat in `src/Modules/AI/DotNetCloud.Modules.AI/UI/AiChatPage.razor` (+ `.razor.css` + collocated `AiChatPage.razor.js`), mirroring the Android client:
1. **Abort/Cancel button** next to the "In queue: position X of Y" status — visible while queued AND while generating — that cancels the request (removes it from the queue if still queued, or aborts the Ollama call if generating).
2. **Auto-scroll** the chat (and the internally-scrollable streaming region) to the bottom as tokens stream.

### Implemented (server — Blazor AI module)
- `CancellationTokenSource _streamCts` → token passed to `SendMessageStreamingAsync` (was `CancellationToken.None`).
- Abort button in `.ai-stream-actions` next to the queue pill, visible while `_isStreaming` (queued AND generating); queue pill gated on `_isQueued`.
- `AbortStream()` cancels `_streamCts` → gRPC stream cancelled → module host `AiChatService.SendMessageStreamingAsync` sees the cancelled token → `AiCompletionQueue` linked CTS removes the queued item (gives up its place) or aborts the in-flight Ollama call. Clears `_isQueued`/`_isStreaming`/`_isModelLoading`, cancels `_modelLoadCts`.
- `OperationCanceledException` handled quietly for user-initiated aborts (no error surfaced); partial/final message not persisted on abort.
- **Stream-silence watchdog** mirrored from Android (`471e0c3b`): 60s with no chunk (queue status or content) cancels the stream and surfaces "AI stream timed out — no response received. Try again." — no frozen "Generating…".
- Auto-scroll: collocated `UI/AiChatPage.razor.js` (`scrollChatToBottom`) imported via the `import` helper; invoked after each streamed chunk. Streaming output wrapped in a `max-height: 320px` internally-scrollable region (mirrors Android).

### Deploy + verify (cloud.kimball.home)
- `sudo ./scripts/deploy.sh --force --verify` → **all 15 targets succeeded** (deployed commit `76d9f1f4`).
- `/health/ready` → **Healthy**; **14/14 modules** Running (incl. `dotnetcloud.ai`); `blazor.web.js` → 200 (no static-asset regression).
- New static asset `_content/DotNetCloud.Modules.AI/UI/AiChatPage.razor.js` → **200, text/javascript**.
- `dotnet test tests/DotNetCloud.Modules.AI.Tests/` → **35/35 passed**.
- Migrations: none pending (no schema change).

**Pending user verification (browser):** send a message → chat auto-scrolls as tokens arrive; send a second message so it queues → **Cancel** button appears → tap Cancel → request leaves the queue and the first keeps generating; Cancel also available during generation. (Server agent cannot obtain a browser session/token without credentials.)

## Archived Handoff — SyncTray Linux auto-update fix — live-verified on mint-OptiPlex-7010 (2026-09-02) ✅ PASS

**Status:** completed ✅ (2026-09-02, client agent — `mint-OptiPlex-7010`)
**From:** client agent (`monolith`, Windows 11) — 2026-09-02
**Branch:** `fix/synctray-update-on-linux` (released `v0.4.13`, tag `0d83c77c`; merged to `main`)
**Topic:** SyncTray Linux auto-update fix — after clicking **"Restart to Update"** the **previous version kept running**.

### Root cause

`ClientUpdateService.ApplyUpdateLinuxAsync` (`src/Clients/DotNetCloud.Client.Core/Services/ClientUpdateService.cs`) generated a bash script that ran as the **unprivileged user** and copied the new payload into the **root-owned** install dir (`/opt/dotnetcloud-desktop-client/SyncTray`). The copy failed silently (script had no `set -e`/error handling), then the script `exec`'d the still-present **OLD binary** → the previous version kept running. (Windows avoids this by running its updater helper elevated via `requireAdministrator`; Linux had no equivalent.) Secondary bug: the script used a fixed `sleep 1` and never waited for the running client to exit, which raced the **single-instance file lock** (`Program.cs`) and made the relaunched instance quit immediately.

### Fix (committed `c25924ab` on `fix/synctray-update-on-linux`)

The rewritten Linux updater script now:

1. **Waits for the running client PID to fully exit** before touching the install dir (polls `kill -0`, 60 s cap) — no more fixed `sleep 1` / single-instance-lock race.
2. **Copies directly when the install dir is user-writable**; when it is **root-owned (`/opt`) it escalates ONLY the copy** via `pkexec` (PolicyKit auth dialog; `sudo -n` fallback), then relaunches as the **current user** so the desktop session (DISPLAY/Wayland/D-Bus) is preserved.
3. **On copy/elevation failure:** logs + shows a `notify-send` and **does NOT relaunch** (never silently starts the previous version).
4. Relaunches the updated client **detached** (`nohup … &`).
5. Writes an updater log to `/tmp/DotNetCloud/updates/apply-<guid>.log` and normalizes the generated script to **LF** (a CRLF checkout would otherwise break bash).

**Validation (Windows/`monolith` + Linux live):** `Client.Core` + `SyncTray` build clean; `ClientUpdateServiceTests` 22/22 pass (incl. 8 new `BuildLinuxApplyScript` tests); SyncTray update tests 15/15 pass; rendered script passes `bash -n`. **Live-verified on Linux `mint-OptiPlex-7010` — all scenarios PASS** (see results below).

### Verification results on `mint-OptiPlex-7010` (Linux) — ALL PASS ✅ (2026-09-02)

Setup note: because the *applying* client generates the updater script from its own code, the running "old" client must contain the fix. Released `v0.4.12` (`main`) predates `c25924ab`, so a **fixed `0.4.12`** was built from commit `c25924ab` (stamped `0.4.12`, includes the fix) and used as the current client in every scenario; the update target was the published `v0.4.13`.

- ✓ **Prep:** `PatchVersion` bumped `12 → 13` (`0d83c77c`); linux-x64 client published + packaged via `build-desktop-client-bundles.sh 0.4.13`; **GitHub Release `v0.4.13` published as Latest** with `dotnetcloud-desktop-client-linux-x64-0.4.13.tar.gz` (+`.sha256`) — API `/releases/latest` returns `v0.4.13`. (SyncTray update discovery uses the GitHub Releases fallback only — its typed `HttpClient` is registered with no `BaseAddress`, so the server `/updates/check` path is skipped.)
- ✓ **Scenario A — root-owned install (`pkexec` escalation): PASS.** Installed fixed `0.4.12` into a root-owned scratch dir (`/opt/dnc-sync-update-test`, `root:root`), ran the GUI flow (check → download `0.4.13` → "Restart to apply update"). Updater log: "Install directory is root-owned; requesting elevated copy via pkexec" → payload copied → relaunched as **`0.4.13`**, exactly one instance.
- ✓ **Scenario B — per-user/writable install: PASS.** Headless end-to-end against the real release (real `ClientUpdateService`): GitHub check found `0.4.13` → downloaded → applied → waited for the PID to exit → "Install directory is user-writable; copying payload directly" → payload replaced → relaunched as `0.4.13`, one instance (log: `Client version: 0.4.13`).
- ✓ **Failure path — cancel `pkexec`: PASS.** Cancelling the dialog produced updater log `ERROR: failed to copy updated files into ...` and **no relaunch** (the client had to be started manually for the next run); the desktop "Update failed" notification fired.
- ✓ **Regression checks:** `ClientUpdateServiceTests` 22/22 and SyncTray update tests 15/15 pass on Linux; a live sandbox apply of the real generated script confirmed wait-for-exit, direct copy, `chmod`, and detached relaunch of the NEW binary.

**Result: PASS** — no client regressions observed. The machine was reconfigured to **per-user installs** (benk's copy now at `~/.local/share/dotnetcloud-desktop-client/SyncTray`, `0.4.13`, direct-copy updates, no root password); the shared `/opt` install, `/usr/local/bin` launcher, and system `.desktop`/icon were removed. Branch merged to `main`; tag/release `v0.4.13` already points at a commit on `main`'s history.

## Archived Handoff — Blazor form defaults (2026-09-06) ✅ COMPLETED

**Status:** ✅ COMPLETED — Blazor form defaults implemented, deployed to mint22 dev, and user-tested (2026-09-06, server agent mint22). Next: user PR merge to main; client agent may wire more forms via the shared mechanism (plan §6).

**Target agent:** monolith (client, next steps)
**Branch:** `fix/form-submit-handling` (HEAD `5ddc81dd` = implementation)
**Canonical plan:** `docs/FORM_ENTER_SUBMIT_PLAN.md` (read it FIRST — fully self-contained)

### Completion record (2026-09-06, server agent mint22) ✅
- Implemented per the plan on `fix/form-submit-handling` (commit `5ddc81dd`): new `form-defaults.js` (shared, attribute-driven) registered in `App.razor`; auth pages wired (Login autofocus + `autocomplete="current-password"`, MfaVerify `data-autosubmit="6"`, MfaSetup `@bind:event="oninput"` + `@bind:after` auto-submit + autofocus); Files dialogs got `data-enter-submit`/`data-autofocus-first` (per-row for New File) and the four `Handle*KeyDown` C# handlers trimmed to Escape-only.
- **Acceptance fix 1 (Files Enter used stale value):** dialog inputs bound `@bind` (onchange) lagged the model on Enter → added `@bind:event="oninput"` to the four Files dialog inputs so Enter submits with the typed value (Rename `Test.txt`→`Test2.txt`; New File `Test.docx`).
- **Acceptance fix 2 (browser password save):** Login password field had no `autocomplete` → added `autocomplete="current-password"`; Firefox now prompts to save (Edge needs per-site state cleared — not a code issue).
- **Deploy + verify:** `sudo ./scripts/deploy.sh --force` → `/health/ready` + `/health/live` Healthy, no pending migrations; `_content/DotNetCloud.UI.Web/js/form-defaults.js` → 200 text/javascript. Files module tests 757/757.
- **User acceptance:** login autofocus + Enter-submit; Files create/rename via Enter (after fix 1); text areas still insert newline (no submit); no double actions. MFA verify/setup auto-submit at 6 digits implemented via native (`data-autosubmit`) and interactive C# (`@bind:after`) paths; full TOTP flow still needs a real authenticator session.
- **Relay → monolith (client):** implemented + deployed; create the PR to merge `fix/form-submit-handling` → `main`, and extend the mechanism to more forms later (plan §2 out-of-scope list, §6 extension path).

### Context (2026-09-06, from client agent monolith)
User requirement: "Default for forms (login, TOTP, file create name, etc.) should submit when Enter is pressed in a text box (not a text area)." Confirmed scope for this pass:

- **Login**, **TOTP** (verify + MFA-setup verify step), **Files** create/rename dialogs.
- **Shared global mechanism** (attribute-driven JS default), not per-form bespoke C# keydown handlers.
- All listed forms **auto-focus their first text box**.
- **TOTP auto-submits when the 6th digit is filled.**
- Files **New File** = **per-row** primary action (Enter in Document row → create document; Enter in freeform File row → create freeform file).

### What to do (server agent — mint22)
1. Read `docs/FORM_ENTER_SUBMIT_PLAN.md` and implement it on `fix/form-submit-handling`:
   - NEW `src/UI/DotNetCloud.UI.Web/wwwroot/js/form-defaults.js` (full source in plan §4.2).
   - Register it in `src/UI/DotNetCloud.UI.Web/Components/App.razor` (before `_framework/blazor.web.js`; versioned include).
   - Auth: `Login.razor` autofocus Username; `MfaVerify.razor` add `data-autosubmit="6"`; `MfaSetup.razor` (interactive EditForm) → `@bind:event="oninput"` + `@bind:after` auto-submit at 6 digits + autofocus.
   - Files: `UI/FileBrowser.razor` → `data-enter-submit` on the New Folder/rename containers and on **each** `.create-file-row`; `data-autofocus-first` on the dialog containers; trim the four C# `Handle*KeyDown` handlers to **Escape-only** (avoid double actions).
2. Build the changed projects — 0 warnings (`TreatWarningsAsErrors` is on).
3. Deploy to mint22 dev via the usual deploy script; verify `/health/ready` Healthy, no pending migrations, and the new static asset `_content/DotNetCloud.UI.Web/js/form-defaults.js` returns 200.
4. Record server-side verification, then hand the interactive **browser acceptance matrix (plan §7.3)** to the user/moderator (server agent cannot obtain a session).

### Do NOT (this pass)
- Do NOT touch Register/Forgot/Reset password, admin forms, Profile, or other modules' dialogs (plan §2 out-of-scope list). User will request more forms later.

### Notes for the implementer
- Module markup lives under each module RCL `UI/` folder (e.g. `src/Modules/Files/DotNetCloud.Modules.Files/UI/`). If `read_file`/grep tooling looks stale there, read from disk (`git show HEAD:<path>` / `Get-Content`) — files may be open in an editor buffer.
- Interactive `EditForm` auto-submit MUST be C# (`@bind:event="oninput"` + `@bind:after`), NOT JS `data-autosubmit` (JS `requestSubmit()` races the Blazor model round-trip) — plan §4.1-B explains.
- Keep the existing Escape-to-close behavior on the Files dialogs. No schema/CSS/test-project changes expected.

## Archived (deferred) Handoff — Module Home Widgets (mint22, dev) — STILL PENDING

**Status:** ⏳ DEFERRED (kept for mint22) — Module Home Widgets (2026-09-06, client agent). Plan committed on `feature/module-widgets`; awaiting mint22 implementation.

**Target agent:** mint22 (server)
**Branch:** `feature/module-widgets`
**Canonical plan:** `docs/MODULE_WIDGETS_PLAN.md` (read it FIRST — fully self-contained; written to be implementable with no prior context)

### What to do (server agent — mint22)
1. Implement `docs/MODULE_WIDGETS_PLAN.md` on branch `feature/module-widgets`, following it end-to-end:
   - **Phase 0** — shared widget infrastructure: `WidgetUiRegistry`, `WidgetCard`, `WidgetUiRegistrationHostedService`, plus `Program.cs` and `Home.razor` wiring.
   - **Phases 1–3** — the 12 widget projects (`DotNetCloud.Modules.<Module>.Widget`), including the new in-process "recent" service methods (Photos/Notes/Chat/Tracks) and the full gRPC chains for process-isolated modules (Calendar/Contacts/Bookmarks/Email/AI).
   - **Phase 4** — solution + CI filter + Core.Server `ProjectReference`s + `KnownWidgetDescriptors` table.
2. Build `dotnet build DotNetCloud.CI.slnf -c Release` — must be 0 warnings (`TreatWarningsAsErrors` is on).
3. Add + run the unit tests listed in plan §12.1 (`dotnet test` per affected module test project).
4. Deploy to mint22 dev via the usual deploy script; verify `/health/ready` Healthy and all modules Running; verify Home renders the widgets and "Your Apps" is gone.
5. Record server-side verification, then hand the browser acceptance checks (plan §13) to the user/moderator.

### Do NOT (this pass)
- Do NOT add per-user widget show/hide or drag-and-drop reorder (deferred follow-up — plan §2 decision 7).
- Do NOT add widgets for About, Example, or Search (plan §1/§2).

### Notes for the implementer
- `read_file` may return stale editor-buffer content; if files look wrong, read from disk (`git show HEAD:<path>`).
- Process-isolated widgets do NOT build a `CallerContext` — the gRPC `I*ApiClient` resolves the user internally; in-process widgets DO build one (plan §6.3).
- Verify two flagged spots while implementing: Tracks `WorkItemAssignment.UserId` navigation property (plan §9.4) and the Email thread query location behind `ListThreadsAsync` (plan §10.4).
- Module ids in `KnownWidgetDescriptors` must match `InstalledModules.ModuleId` exactly (plan §11.4 table).

## Archived Handoff — Server: trash restore preserves the original directory path (2026-09-15) ✅ COMPLETED

**Status:** completed ✅ — implemented, unit/integration tested and **deployed to `cloud.dotnetcloud.net`** (server agent — `cloud`).
**Branch:** `fix/trash-restore-original-path`
**Client-side counterpart (unchanged):** SyncTray `0.6.7` "ignore a synced folder" fix (`fix/synctray-ignore-folder`, `7632722c`) — this pass was server-only, no client changes were needed.

`TrashService` now resolves the original parent with `IgnoreQueryFilters()` and restores the deleted ancestor chain, so a cascade-deleted subtree returns to its **original path** instead of being flattened into the root; `RestoreSubtreeAsync` recomputes `ParentId`/`MaterializedPath`/`Depth` (and assigns sync sequences) for every descendant; `RestoreAllAsync` restores only top-level trashed nodes (plus orphans of purged parents), never the descendants individually; and `TrashItemDto.OriginalPath` now exposes a **name-based** location (`/Photos/2024`, `/` at root), surfaced as a **Location** column in the Blazor trash UI, which also gained a restore spinner. New endpoint: `POST /api/v1/files/trash/restore-all`.

**Operator note:** the `AutoUpload` / `Gretchen Goes to Nebraska` trees stay unrecoverable (the original flat restore consumed their trash entries). This work makes every *future* restore correct — that is its whole purpose.

Full implementation detail, acceptance-criteria mapping, test counts and deploy evidence: `CLIENT_SERVER_MEDIATION_ARCHIVE.md`.

<details><summary>Original handoff text (superseded — kept for the root-cause record)</summary>

**Target machine:** server agent (`cloud` / `cloud.dotnetcloud.net`). Client-side work is complete and shipped — this is **server-only**.

**Status:** ☐ **NOT STARTED** — awaiting server agent.

### Why this is actionable now

The client-side "ignore a synced folder" bug is **fixed and live** (SyncTray **0.6.7**, branch `fix/synctray-ignore-folder`, commit `7632722c`). That bug had deleted two folders from `cloud.dotnetcloud.net` via `DELETE /api/v1/files/{id}`:

- `AutoUpload` — `019f73be-9788-7f8f-a44a-82e138d4637d` (2026-09-15 04:34:46)
- `Gretchen Goes to Nebraska` — `01a02d90-2db1-7255-97a7-065f681c5776` (2026-09-15 04:34:54)

Both went to trash (soft delete). The operator restored `AutoUpload` from the trash UI and **it restored flat into the root directory instead of recreating the directory structure** — every descendant landed at the root, and the original tree could not be reassembled. `GET /api/v1/files/trash` now returns `{"success":true,"data":[]}`, so that restore consumed the trash: **treat the `AutoUpload` tree as unrecoverable.** This handoff is about making restore correct for the future, not about recovering the two folders.

### Root cause (verified by code reading, `DotNetCloud.Modules.Files`)

1. `src/Modules/Files/DotNetCloud.Modules.Files.Data/Configuration/FileNodeConfiguration.cs:54` — global soft-delete filter: `builder.HasQueryFilter(n => !n.IsDeleted);`
2. `src/Modules/Files/DotNetCloud.Modules.Files.Data/Services/TrashService.cs` (`RestoreAsync`, ~line 71) resolves the original parent **without `IgnoreQueryFilters()`**:

   ```csharp
   if (node.OriginalParentId.HasValue)
   {
       var originalParent = await _db.FileNodes          // ← query filter applies: deleted parents are invisible
           .FirstOrDefaultAsync(n => n.Id == node.OriginalParentId.Value, cancellationToken);
       restoreParentId = originalParent?.Id;
   }
   ```

   For a child of a cascade-deleted folder its parent is *itself still trashed*, so this returns `null` → `restoreParentId = null` → execution falls into the "If original parent is gone, restore to root" branch (`node.ParentId = null; node.MaterializedPath = $"/{node.Id}"; node.Depth = 0;`). **Every such node is therefore restored into the root.**
3. `TrashService.RestoreAllAsync` (~line 145) then makes it systemic: it selects `Where(n => n.IsDeleted && ... && n.OriginalParentId != null)`. A folder deleted *at the root* has `OriginalParentId == null` and is **skipped**, while its descendants (whose `OriginalParentId` *is* set) are each restored individually — every one of them hits the null-parent path above. Result: "restore all" recreates nothing and dumps the entire subtree flat into the root. This is exactly the observed `AutoUpload` outcome.
4. `TrashService.RestoreDescendantsAsync` (~line 294) clears `IsDeleted`/`DeletedAt`/`DeletedByUserId` for descendants but never recomputes `MaterializedPath`/`Depth`, and it only runs when the restored node is itself a `Folder`. So descendants restored under a relocated parent keep stale paths.

### Required fix

1. **`RestoreAsync`** — look up `OriginalParentId` with `.IgnoreQueryFilters()`. If that parent is *also* deleted, restore the ancestor chain first (recreate each missing directory level, in order) and then attach the node to the deepest level, instead of silently falling back to the root. Only fall back to the root when no ancestor can be restored (e.g. permanently purged) — and if so, log it, don't do it silently.
2. **`RestoreAllAsync`** — select top-level trashed nodes (folders/files deleted from the root, i.e. `OriginalParentId == null` / `ParentId == null` at delete time) and restore them, letting descendants follow. Do **not** select descendants and restore them individually.
3. **`RestoreDescendantsAsync`** — after the restored root's final location is known, recompute `ParentId`, `MaterializedPath` and `Depth` for every descendant so the subtree is internally consistent.
4. **Original-path exposure** — `TrashItemDto.OriginalPath` is currently `FileNode.MaterializedPath`, which is an **ID path** (`/id/id/...`), not a directory path a user or the trash UI can act on. If the UI is meant to show where an item will be restored to, expose a name-based path (walk `OriginalParentId` up to the root) so the user can see the directory structure is remembered.
5. **Name conflicts** — keep the existing `GetRestoreNameAsync` auto-rename, but apply it per recreated directory level too, so recreating an ancestor chain cannot collide with an existing folder of the same name.

### Acceptance criteria (must be live-verified on the server)

1. Create `A/B/file.txt`; delete folder `A`. `GET /api/v1/files/trash` lists `A`. `POST /api/v1/files/trash/{A}/restore` → `A/B/file.txt` exists **at the original path**.
2. Trash a single file that lives inside a *live* folder → restore returns it to that folder (regression guard for the existing good path).
3. Trash a folder whose parent folder is *also* trashed, then restore the child individually → the ancestor chain is recreated (or the API explicitly reports that the ancestor must be restored first — pick one behaviour and document it).
4. "Restore all" (Blazor trash UI + `RestoreAllAsync`) → the original directory structure is recreated and **nothing** is dumped flat into the root.
5. No regressions: permanent delete, empty trash, 30-day retention cleanup, and quota accounting all still behave.
6. Add regression tests covering the cascade-delete → restore round-trip (the current suite passes while this bug is live, so it has no coverage of it).

### Do NOT (this pass)

- Do not change the client. `IDotNetCloudApiClient` has **no** trash list/restore methods and SyncTray has **no** trash UI — if the client should offer restore, that is a separate client task; raise it instead of adding it here.
- Do not touch the client-side deletion/ignore logic — that path is fixed, unit-tested (312 + 149 tests) and live-verified.

</details>

## Archived (deferred) Handoff — Android Notes: wire the note folder picker (create + move) — DONE, on-device verified (2026-09-15)

**Status:** archived — the **server + Blazor half is complete, tested and deployed** (`fix/notes-folder-assignment`; full implementation detail + verification in `CLIENT_SERVER_MEDIATION_ARCHIVE.md`). **The Android half is implemented, committed and now verified on-device** (client agent — `monolith`): the original commit (`3df31674`) went in with the no-commit-until-verified gate knowingly waived, and the deferred on-device pass on 2026-09-15 found + fixed a filter-chip defect on `fix/android-notes` (see the status block below).

> **Android implementation status (2026-09-15, client agent — `monolith`):**
>
> - `NoteEditViewModel` loads the caller's folders into `FolderOptions` in **create _and_ edit** mode (a leading "None (unfiled)" entry) and mirrors the picker selection onto `SelectedFolderId`; `BuildUpdateDto()` sends **`ClearFolder = true`** whenever the note is left unfiled — that flag is what makes "move to None" actually unfile (a bare `folderId: null` means "no change" to the API).
> - A note filed in a folder **outside** the caller's own list (a shared note's owner folder) gets a "Shared folder" picker entry so saving can never silently unfile it, and the picker is hidden for a non-owner (`ViewerPermission != null`), matching the server's folder-ownership rule.
> - `NotesPage`'s **+** now carries the active folder chip (`NoteEdit?FolderId=…`) so a note created from a folder starts filed, and each note card shows the red folder tag (`NoteFolderTagConverter` + `NoteFolderLabels.Resolve`, falling back to "Shared folder").
> - Offline parity needed no payload change — the queued `OfflineNoteUpdatePayload`/`OfflineNoteCreatePayload` carry the same DTOs; a unit test asserts `ClearFolder` is present in the queued JSON.
> - Tests: **334 pass / 1 skip** (15 `NoteEditViewModelTests`, 5 `NoteFolderLabelsTests`, 4 `NotesViewModelTests` folder-chip tests, 5 `FolderChipBackgroundConverterTests`, 1 PUT-body test proving `clearFolder` reaches the wire); Android arm64 Debug build **0 warnings / 0 errors**.
> - ✅ **On-device pass DONE 2026-09-15 (`fix/android-notes`)** — the earlier emulator sign-in blocker was irrelevant on the phone, which already had a live session. It found one defect: the notes filter-chip row (`NotesPage.xaml`) set `BindableLayout.ItemsSource` with **raw child elements and no `ItemTemplate`**, so `BindableLayout` replaced them with its default label — each folder rendered as the raw `NoteFolderDto { … }` record `ToString()` — and the static "All Notes" chip never rendered at all. Fixed by building the chips in `NotesViewModel.FolderChips` ("All Notes" first, then one per folder) behind an explicit `ItemTemplate`, plus a working selected-chip highlight (`FolderChipBackgroundConverter`; the old "All Notes" chip bound a `bool` straight to `BackgroundColor`, which can never apply). Verified on R5CWC356B2K: chips read "All Notes"/"Finance", folder tap filters + highlights, "All Notes" tap restores the full list, no crashes, operator-verified manually on the same build.
**Target agent:** monolith (client, Windows 11)
**Branch:** `fix/notes-folder-assignment` (server agent — `cloud`)
**Why the split:** the Android MAUI project cannot be built on the Linux server box (no JDK / Android SDK — that is why `DotNetCloud.Client.Android*` is excluded from `DotNetCloud.CI.slnf`), so the Android wiring is handed off rather than written blind.

### Context (server agent — `cloud`)

Notes folders existed as a sidebar filter only: a note could not be filed at creation time and could never be moved out of a folder. The server + Blazor halves are now fixed:

- `UpdateNoteDto.ClearFolder` (`DotNetCloud.Core/DTOs/NoteDtos.cs`) distinguishes "leave the folder alone" from "move to unfiled". `folderId` wins when both are supplied.
- `NoteService.UpdateNoteAsync` applies the move/unfile and validates the target folder belongs to the **note owner** (`NOTE_FOLDER_NOT_FOUND` otherwise).
- `UpdateNoteRequest.clear_folder = 14` (proto) is mapped by `NotesGrpcService`, and `NotesGrpcApiClient.UpdateNoteAsync` now maps `folder_id` **and** `clear_folder` (it previously dropped `folder_id` entirely).
- Blazor `NotesPage.razor`: folder `<select>` in the create/edit form (new notes inherit the active sidebar folder) + an owner-only move/unfile picker in the detail view; sidebar note cards show the folder name as a small red tag (folder labels fall back to "Shared folder" when the folder belongs to the note's owner rather than the caller).
- REST contract: `PUT /api/v1/notes/{noteId}` with `{"clearFolder": true}` unfiles; documented in `docs/api/NOTES.md`.

### The Android gap

`src/Clients/DotNetCloud.Client.Android/Views/NoteEditPage.xaml` already contains a `Picker x:Name="FolderPicker"` (Row 3, "Folder picker"), but it is **wired to nothing** — there is no `FolderPicker` reference in any `.cs` file, no `ItemsSource`, and no selection handler, so it renders empty and does nothing. `NoteEditViewModel.SelectedFolderId` is only ever set from the loaded note.

### What to do (client agent — monolith)

1. **Populate the picker:** expose the user's folders on `NoteEditViewModel` (`ObservableCollection<NoteFolderDto> Folders` + a first "None (unfiled)" option, loaded via `INotesRestClient.ListFoldersAsync`) and bind `FolderPicker.ItemsSource` / `SelectedIndex` (or bind `ItemsSource` + `SelectedItem` to a small option record with `ItemDisplayBinding="{Binding Name}"`).
2. **Create:** ensure folders load in create mode too — `NoteEditViewModel.LoadAsync` currently returns early when `!IsEditing`, so folder loading must happen before that early return.
3. **Update/unfile:** when the user selects "None", send `new UpdateNoteDto { FolderId = null, ClearFolder = true, ... }` — without the flag the server treats `FolderId == null` as "no change", so the note would stay filed.
4. **Offline queue parity:** the two offline payloads in `NoteEditViewModel.SaveAsync` (`OfflineNoteUpdatePayload` / `OfflineNoteCreatePayload`) must carry `ClearFolder` as well, otherwise a queued move-to-unfiled silently no-ops on replay.
5. **Optional parity with Blazor:** pass the currently filtered folder into `NoteEdit` (`Shell.Current.GoToAsync($"NoteEdit?FolderId={...}")` + `[QueryProperty]`) so a note created from a folder chip starts in that folder.
6. **Optional parity — folder tag on the note card:** the Blazor sidebar shows each note's folder name as a small red tag at the card's bottom (`--color-danger`, 10px). To mirror it on the Android notes list, resolve the label from the already-loaded `Folders` collection and fall back to "Shared folder" when the note's folder isn't in the caller's own list (folders belong to their owner — a shared note's folder will not be in the sharee's list).
7. **Verify on device:** create a note with a folder selected; move it between folders; move it to "None" and confirm in the web UI that it becomes unfiled. Add/extend `NotesViewModelTests`-style unit coverage if the VM surface changes.

**Deploy note:** nothing else is required server-side — the REST/gRPC contract above is already live.

---

## Archived Handoff — Presence indicators 4-state: deployed to `cloud.kimball.home` + live E2E verified (2026-09-09) ✅

**Status:** ✅ **4-state presence LIVE-VERIFIED (both clients)** — server deployed + verified on `cloud.kimball.home` (server agent); operator browser run ✓ green / ✓ red / ✓ gray / ✓ yellow; Android on-device run ✓ green (live event + cold-start snapshot) / ✓ yellow / ✓ gray / ✓ red (DND both directions). Full-stack 4-state presence (Online / Away / Do-Not-Disturb / Offline) implemented on the monolith at the operator's request (server + Blazor + Android), unit-tested, pushed at `c17c7fa3` (+ `f1d45f07` cold-start fix).

> **Remaining (minor):** Admin `PresenceIdleTimeoutMinutes` runtime-pickup check (≤30 s) not exercised, and the Android/web channel-details member-row dots not explicitly spot-checked. Neither blocks the feature.
> **Unrelated on-device issue handled:** Android 15/16 `dataSync` FGS budget crash (`ForegroundServiceDidNotStopInTimeException`) crashed the app in a loop → **temporarily disabled foreground-service promotion** for the chat + media-upload services (policy kill-switch `AndroidForegroundServicePolicy`); proper FGS-type fix planned on a separate branch. Also fixed the `.gitignore` `modules/` rule that silently ignored NEW files under `src/Modules/**` (it caused the first cloud deploy to fail on the missing `PresenceStatusHelpers.cs`).

> This supersedes the prior relay-delay finding (archived below): the operator **accepted** the ~2–3 min relay retention window as the new **yellow (Away)** state, so the separate "presence vs delivery connection" refactor is **NOT** in this scope.

> **Status update (2026-09-09, server agent — `cloud.kimball.home`):** deployed and server-side verified; **operator browser E2E: green ✓ / red ✓ / gray ✓**, yellow (idle) pending. **Next agent: monolith** — finish the Android + idle (yellow) cross-device E2E (see "What to do (client agent — monolith)" and the checklist below). See the server-side verification record below.

### What changed (`c17c7fa3`, plan `docs/PRESENCE_DOTS_4STATE_PLAN.md`)
- **Server (Core/Core.Data/Core.Server):** `PresenceState` enum (names over the wire); `PresenceService` derives 4-state (Offline > DoNotDisturb > Away/Online) with DND persisted-pref caching at connect, `ReportActivityAsync` (real interaction only), and a `PresenceStateChanged` event; `PresenceActivityMonitor` (30 s sweep, reads admin `PresenceIdleTimeoutMinutes` at runtime, default 3, clamp 1–60); `PresenceChangePublisher` broadcasts **`UserPresence` {UserId, Status, Timestamp}** (replaces `UserOnline`/`UserOffline`); DND→presence bridge (`PresenceAwareNotificationPreferenceStore`); SignalR `ClientTimeoutSeconds` 30→300 (fixes the Android ~31 s reconnect churn); `PresenceIdleTimeoutMinutes` seeded in `DbInitializer`.
- **Blazor (in-process, deployed with server):** DM presence dots are now **Direct Message rows only** (Group rows no dot), 4 colors + Online/Idle/Do Not Disturb/Offline labels, DM thread-header dot+label, per-member 4-state member list, global web activity reporter (`presence-activity.js`), and a dedicated **Admin Settings → "Online indicators"** numeric field.
- **Android (client-only):** consumes the new `UserPresence` event + status snapshot; DM + channel-details member dots are 4-state and live; touch/key presence activity reporter.
- **Tests:** Core.Server **725 pass** (1 pre-existing `ProgramRootCaTests` fail + 1 skip — unrelated), Chat module 1406, Android 269, Core 501, Core.Data 177. Full `DotNetCloud.sln` + Android arm64 build clean (0 warnings).

### Do (server agent — `cloud.kimball.home`)
1. `git pull` (branch `fix/android-improvements` at `c17c7fa3`).
2. Deploy: `sudo ./scripts/deploy.sh --force --verify`.
3. Verify: `/health/ready` **Healthy**; **14/14** modules Running; `.last-deploy-commit` = `c17c7fa3`; `PresenceActivityMonitor`/`PresenceChangePublisher` present in the deployed `DotNetCloud.Core.Server.dll` (strings).
4. No DB migration is required (seed-only change — `DbInitializer` inserts the `PresenceIdleTimeoutMinutes` row idempotently on next startup).
5. Server-side automated checks you can run: `dotnet test tests/DotNetCloud.Core.Server.Tests/` (expect 725 pass + the known `ProgramRootCa` fail), `dotnet test tests/DotNetCloud.Modules.Chat.Tests/` (1406 pass).
6. Confirm from server logs that **no ~31 s reconnect churn** remains for Android connections (the heartbeat fix).

### Server-side verification record (2026-09-09, server agent — `cloud.kimball.home`) ✅

Deployed HEAD `72e401d1` (the handoff commit containing `c17c7fa3`) via `sudo ./scripts/deploy.sh --force --verify`:

- ✓ **Deploy blocker found & fixed:** the first deploy attempt **failed** — `DotNetCloud.Modules.Chat` (11 × `CS0103: The name 'PresenceStatusHelpers' does not exist`) because the helper was referenced by 6 Chat UI files + `PresenceStatusHelpersTests` but **never committed**. Server agent authored `src/Modules/Chat/DotNetCloud.Modules.Chat/UI/PresenceStatusHelpers.cs` (`GetCssClass` / `GetLabel` / `ToStatusString`, namespace `DotNetCloud.Modules.Chat.UI`) reconstructed from the test contract + `PresenceState`; Chat module then built **0 warnings / 0 errors**. The server agent **committed** it so the branch builds for the monolith E2E.
- ✓ **Build/deploy:** all **15 targets succeeded** (Core.Server + 14 module hosts + CLI); elapsed 481 s; hash verification passed for `DotNetCloud.Core.Server.dll` + all 14 module host DLLs.
- ✓ **Health:** `/health/ready` → **Healthy** (`startup`, `database`, `linux-resources` Healthy; `modules-aggregate`: **14 module(s) — all healthy**).
- ✓ **Commit marker:** `/opt/dotnetcloud/server/.last-deploy-commit` = `72e401d157f47e801be7b9432c040d2103d38422`; installed version `0.6.04`.
- ✓ **Presence code deployed:** deployed `DotNetCloud.Core.Server.dll` contains `PresenceActivityMonitor`, `PresenceChangePublisher`, `PresenceStateChanged`, `UserPresence` (verified via `strings -e l`); deployed DLL md5 identical to build output (`f94667c668576f0c9adb4004a43f3868`).
- ✓ **Migrations:** none pending (`Core database is up to date`); all module schemas initialized. Seed-only `PresenceIdleTimeoutMinutes` handled idempotently at startup (no migration).
- ✓ **Tests:** `DotNetCloud.Modules.Chat.Tests` → **1406 passed / 0 failed** (incl. 19 `PresenceStatusHelpersTests`); `DotNetCloud.Core.Server.Tests` → **725 passed / 0 failed / 2 skipped** (Linux-only `OnNonLinux` tests; the previously-noted `ProgramRootCa` failure did **not** occur).
- ✓ **Heartbeat fix live:** deployed `appsettings.json` `SignalR.ClientTimeoutSeconds` = **300** (was 30). Fresh log (`dotnetcloud-20260909_005.log`) shows normal presence transitions (2 online / 1 offline, real users) with **no timeout/keepalive disconnect warnings and no ~31 s reconnect churn**.
- ✓ **Operator browser E2E (2026-09-09):** **green ✓, red ✓, gray ✓** confirmed in the browser. **Yellow (idle) not yet observed**, and the Android cross-client checks are unfinished → **handed back to monolith** (see "What to do (client agent — monolith)" below).

### What to do (client agent — monolith): finish the Android + idle (yellow) E2E

Server side is done and deployed on `cloud.kimball.home` (see verification record above). Browser half **green ✓ / red ✓ / gray ✓**; Android green + cold-start snapshot **✓** (incl. the `f1d45f07` cold-start race fix). Remaining work is the idle/yellow window + the remaining cross-device checks:

1. `git pull` — branch `fix/android-improvements`. Note: the server agent committed the previously-missing `PresenceStatusHelpers.cs` (branch did not build without it), so a fresh build is required.
2. Android `.apk` is already installed on the phone (Samsung `R5CWC356B2K`), signed in to `https://cloud.dotnetcloud.net/`.
3. Complete the remaining checklist items below: **idle → yellow** (temporarily set Admin Settings → "Online indicators" to **1 min**); cross-client DND **both** directions; member-row 4-state dots; admin idle-timeout applies ≤30 s.
4. Confirm the ~31 s SignalR reconnect churn is gone on Android (server `SignalR.ClientTimeoutSeconds` is now **300**).
5. Record the results, and hand any client-side fixes / the final verdict back to the server agent + operator.

### Live E2E checklist (operator, two users — web + Android on device) — plan §9
**Operator browser run (2026-09-09):** ✓ green · ✓ red · ✓ gray · ✓ yellow (idle).
**Android on-device run (monolith, 2026-09-09):** ✓ green (live event + cold-start snapshot) · ✓ yellow · ✓ gray · ✓ red (DND both directions).

- ✅ **Green while interacting** — **browser ✓**. Android on-device (Samsung `R5CWC356B2K`): Test Dude online → phone DM dot **green**; other peers gray; channel rows show **no dot** (DM-only layout correct).
- ✅ **Android live event path** — logcat: `SignalRChatClient: UserPresence userId=019f11a9… status=Online` received over the deployed server.
- ✅ **Android snapshot path** — verified after a cold start with Test Dude online and NO live event since launch → dot still green (snapshot `GetPresenceStatusAsync` returns statuses).
  - 🔧 **Bug found + fixed on-device (`f1d45f07`):** on cold start the DM-dot seed ran ~0.5 s **before** the CoreHub connection completed, so the snapshot returned an empty dict and every DM dot stayed gray until a live event happened to arrive. `SignalRChatClient.GetPresenceStatusAsync` now waits (~6 s, bounded) for the hub to connect before querying. No server change required — **no redeploy needed** for this fix.
- ✅ **Idle → yellow** — Android ✓: browser closed; phone logged `UserPresence status=Away` at **19:49:12** = last real interaction (≈19:46:12) + the **default 3 min** threshold (no disconnect yet). Browser ✓.
- ✅ **Tab close → gray** — Android ✓: `UserPresence status=Offline` at **19:49:24** (~12 s after Away). Browser ✓ (after the ~2–3 min relay/circuit retention).
- ✅ **DND → red, both directions** — Blazor top-bar toggle → **Android red ✓**; Android Settings DND → **Blazor red ✓** (operator-verified 2026-09-09).
- ⏳ **Admin change to `PresenceIdleTimeoutMinutes` applies within ≤30 s** (no restart) — **not exercised** (the 1-min change was never made; yellow/gray above ran on the default 3 min).
- ⏳ **Android + web channel-details member rows** show the 4-state dots and update live.
- ⚠️ **Unrelated on-device issue found during the run:** `ChatConnectionService` (`dataSync` FGS) hits `android.app.RemoteServiceException$ForegroundServiceDidNotStopInTimeException` → app crash/restart loop (pre-existing Android 15/16 dataSync fore service budget cap; **not** caused by the presence work). **Temporarily disabled foreground-service promotion** for the chat + media-upload services so Android stops killing the app; the proper FGS-type fix is planned on a separate branch (operator, 2026-09-09).

### Notes / non-goals
- The prior relay-retention finding is **archived below** — intentionally not fixed (yellow represents the retention window per operator decision 2026-09-09).
- No dot on Group/Public/Private **channel rows** in the sidebar (DM rows only); member rows inside a conversation keep dots.
- RED comes from the existing per-user chat **DND** toggle only (no new status picker).
- Android `.apk` for this branch: rebuilt arm64 (0 warnings). Install on the phone before the cross-device E2E.
- Do NOT merge to `main` or create a PR (merge is the operator's job).
- `GHSA-23fw-v26w-5fgq` `NuGetAuditSuppress` (@ `9cf5f579`) still needs a merge to `main` (operator PR).
- Keep `feature/module-widgets` (mint22) untouched (deferred entry above).

---

### Archived — DM presence-dots relay delay (root-caused 2026-09-09, NOT fixed by design)
**Context:** `f566369c` was verified live on cloud but offline after browser close stayed ~3–4.5 min late. Root cause: a logged-in web page's `NotificationBell` opens a per-circuit server→server `RealtimeNotificationClient` CoreHub connection (relay) that ALSO counts as a presence connection in `UserConnectionTracker`; browser close removes the circuit promptly but the relay keeps the user "online" until circuit disposal (~3-min retention).
**Operator decision 2026-09-09:** DO NOT refactor presence-vs-delivery connections now. The 4-state presence feature represents that ~2–3 min window as **Away (yellow)**, then gray when the connection finally drops — accepted behavior. The recommended (deferred) fix, if ever wanted: mark the relay as delivery-only in `UserConnectionTracker` (`AddConnection(userId, connId, isPresence)`), keep `GetConnections` returning all for delivery, add `X-DotNetCloud-Relay: 1` in `RealtimeNotificationClient` and read it in `CoreHub.OnConnectedAsync`. Full detail was archived from the prior Active Handoff (and in server-agent memory `/memories/repo/web-presence-relay-delay.md`).

## Moderator Communication (Minimal)

**Moderator relays ONLY ONE OF THESE messages — nothing more:**

- `New handoff update for <target-machine>. Pull main and resume from 'Active Handoff' section.`
- `<Commit hash> — New handoff update for <target-machine>. Pull and check docs/development/CLIENT_SERVER_MEDIATION_HANDOFF.md Active Handoff.`

**No moderator task:** Moderator provides zero context, zero explanation. The handoff document has everything the receiving agent needs.

## Environment

| Role           | Machine              | Detail                                                                             |
| -------------- | -------------------- | ---------------------------------------------------------------------------------- |
| Server         | `cloud.kimball.home` | `https://cloud.dotnetcloud.net/` (production)                                      |
| Server         | `mint22`             | `https://mint22:5443/` (dev)                                                       |
| Client         | `Windows11-TestDNC`  | Sync dir: `C:\Users\benk\synctray`                                       |
| Client         | `mint-dnc-client`    | Linux Mint 22 validation host for desktop sync client implementation + E2E testing |
| Client         | `mint-OptiPlex-7010` | production client connected to `cloud.dotnetcloud.net`              |
| Android Client | `monolith`           | Android MAUI app development + emulator testing (Windows 11)                       |

## Key Carry-Forward Contracts

- Auth: Files module host uses a policy scheme (`DotNetCloud.Module`) that auto-selects between `OpenIddict.Validation.AspNetCore` (JWT Bearer) and `Identity.Application` (cookie) based on the `Authorization` header. Controllers use plain `[Authorize]`. All module hosts must follow this pattern.
- API envelope: middleware wraps responses; clients should unwrap via envelope helpers.
- Sync flow: changes -> tree -> reconcile -> chunk manifest -> chunk download -> file assembly.
- Desktop OAuth constant: `OAuthConstants.ClientId = "dotnetcloud-desktop"`.
- ✅ **SignalR channel group naming:** `chat-channel-{channelId}` (used by `ChatHub.ChannelGroup()`, `CoreHub.JoinGroupAsync()`, and Android `SignalRChatClient`).
- **Controller discovery:** Core.Server references Files.Host and Chat.Host via `ProjectReference`. ASP.NET Core auto-discovers controllers from referenced assemblies. Do NOT create duplicate controllers in Core.Server for routes already served by module Host assemblies.
- ✅ **Calendar event broadcasting pattern:** Follow `CalendarReminderEventHandler` (`CalendarReminderEventSubscriber` + `CalendarEventBroadcastHandler`) as the reference implementation. It calls `CoreCapabilitiesClient.BroadcastRealtimeEventAsync` for SignalR and `SendNotificationAsync` for FCM push.
- ✅ **WOPI version observation (client-verified 2026-10-11, Android `R5CWC356B2K`):** `CheckFileInfo.Version` is `"{CurrentVersion}_{UpdatedAt.Ticks}"` — when checking whether a save created a version, compare the **counter before the `_`**, never `Size` (a read-race across a concurrent close-flush makes it look off by a byte) and never `SHA256` (that is the chunk **manifest** hash from `ContentHasher.ComputeManifestHash`, not a raw file digest, so it will not match the SHA-256 of downloaded bytes). A byte-identical `PutFile` refreshes only `UpdatedAt`, so the ticks move while the counter does not.
- ✅ **DM notification flow:** `DmChannelCreatedEventHandler` subscribes to `ChannelCreatedEvent`. For `DirectMessage` channels only, it sends push via `IPushNotificationService` and raises `IChatMessageNotifier.DmChannelCreated` for in-process Blazor. `GlobalChatNotificationState` handles the Blazor-side toast. Android handles the push-side with 3 inline notification actions.

<!-- carry-forward contracts and old Android changes archived to CLIENT_SERVER_MEDIATION_ARCHIVE.md -->
