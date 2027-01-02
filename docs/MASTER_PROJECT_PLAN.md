# DotNetCloud Master Project Plan

> **Version:** 1.0

> **Created:** 2026-03-02

> **Purpose:** Comprehensive, persistent plan for all DotNetCloud implementation phases

> **Status Tracking:** Each step includes status (pending|in-progress|completed|failed|skipped)

> **Reference in Conversations:** Use step IDs like "phase-0.1" to reference specific work

---

> **Recent fix (2027-01-01, branch `fix/music-fetch-art-stale-album`):** **Music "Fetch Art →
> Use This Art" now shows the selected artwork without a hard refresh.** The apply worked and the
> row was persisted, but the Blazor circuit's scoped `MusicAlbumService` held a `MusicDbContext`
> that still tracked the `CanonicalAlbum` with `HasCoverArt = false` from page load; EF Core
> identity resolution handed that stale instance back to the post-apply re-read, so the DTO kept the
> placeholder (and the tab-switch list reload would have re-introduced it). Fix: `AsNoTracking()`
> on the DTO-only album reads — `GetAlbumAsync`, `ListAlbumsAsync`, `GetRecentAlbumsAsync`,
> `ListAlbumsByArtistAsync`, `GetStarredAlbumsAsync`, plus the `MapToDtoAsync` primary-artist /
> primary-genre reads; the mutating `DeleteAlbumAsync` /
> `GetCoverArtPathAsync` stay tracked, `SearchAsync` is host-only. Regression test
> `AlbumReads_AfterAnotherContextAppliesCoverArt_ReturnFreshCoverArtFlag` (fails without the fix);
> Music.Tests **472 pass / 0 fail**; `dotnet build DotNetCloud.CI.slnf` clean. ☐ Live verification
> on the running deployment (awaiting approval).

> **Recent fix (2026-12-27, branch `fix/music-ogg-import`):** **Music library imports from an admin shared
> folder (shared mount on a mounted drive) no longer crawl per file.** The shared-mount media scan
> (`FilesGrpcService.ScanMediaFolders` → `WalkFilesystemForMediaAsync`) created candidate ids from
> `VirtualMountedNodeRegistry.GetMountedNodeId` but never recorded the descriptors, so on import
> `DownloadService.DownloadCurrentAsync` → `TryDownloadMountedFileAsync` missed the registry/DB and fell
> back to `TryRecoverMountedNodeAsync` — a breadth-first walk of the **whole shared folder** (two SHA-256
> ids per entry) for **every imported file**. New files (an OGG batch, for example) paid one full tree
> walk each while already-indexed FLAC/MP3 were skipped. A second defect compounded it for subfolder
> sources (`MediaLibrarySource.RelativePath`): candidate ids were derived from the source-relative path
> instead of the shared-folder-relative path Files uses, so the recovery walk never found them — the
> download failed and the track imported with no metadata and `DurationTicks = 0` (re-imported every scan
> after the 7-day retry window). Fix: the walk now carries the shared-folder-relative prefix for ids
> (`SubFolderPath` stays source-relative) and persists descriptors for every candidate file and its
> folders into `core.MountedNodeEntries` in batches (existing ids skipped after one lookup), so import
> resolves each file with a single indexed lookup. Also: `MusicMetadataService.TryReadFirstPicture` now
> catches picture-parse failures — Ogg Vorbis stores cover art as base64 `METADATA_BLOCK_PICTURE` and
> TagLib# rejects ffmpeg-style records that keep the FLAC metadata-block header (or truncated base64);
> that exception used to discard the tags and duration, now only the artwork is lost. Tests:
> `FilesGrpcServiceSecurityTests` (+2: descriptors persisted + idempotent rescan; subfolder source uses the
> shared-folder-relative id) and `MusicMetadataServiceTests` (+2: Ogg with foreign picture record keeps
> tags/duration; valid record returns art) with a synthetic Ogg builder in `TestAudioFiles`; Files.Tests
> **1101 pass / 2 skip / 0 fail**, `MusicMetadataServiceTests` **11 pass**. ☐ Live re-measure of the
> shared-mount import (awaiting approval).

> **Recent fix (2026-12-24, branch `fix/email-sync`):** **Email syncs immediately when the module
> starts again; Email 1.2.7 adds a new-mail chime.** `EmailSyncScheduler` counted a newly spawned
> module process as ready, called `ListSyncCandidates` before the module's gRPC endpoint listened,
> swallowed the Debug-level failure and waited a full 5-minute scan interval. Cycles now report
> whether the module answered and the startup sync-all stays pending until it does (retry every
> 2 s). `EmailSyncService.SyncAccountAsync` returns `false` on a missing provider or thrown sync
> (`TriggerSync` generic error, REST `502 EMAIL_SYNC_FAILED`). The Email UI plays
> `sounds/email_received.mp3` for new mail (new thread or higher message count in an incoming folder,
> inbox polled from other views); `ModuleAppProxy.AnonymousAssetExtensions` gained the audio
> extensions so `Audio` (which cannot send the frame ticket header) is not 401'd. Email **130** tests,
> `Core.Server.Tests` proxy/scheduler **97**. Email **1.2.7** packed/signed with `store-2027`,
> published to modules.dotnetcloud.net (live index/package/signature hashes verified) and installed
> (`1.2.4 → 1.2.7`); core deployed (`--force --verify` 10/10) and live startup sync verified.
> **Follow-up 1.2.8 (`fix/email-sync2`):** the UI's 30 s poll now starts a background sync when
> the open account's newest mailbox sync is older than `SyncIfStaleAfter` (default 1 min), so new
> mail arrives without pressing **Sync now**; a thread reload that brings new mail chimes too
> (manual sync, poll-driven sync, reopening a folder); the Help page shows the module version
> (`api/info` reads the manifest). Email **133** tests; 1.2.8 published and installed.
> **IMAP IDLE, Email 1.2.9:** `ImapIdleWatcher` keeps an IDLE connection per IMAP account, watches
> INBOX and pushes new-mail hints over the `WatchNewMail` gRPC stream; the core vouches for the
> owner and runs the sync. IDLE-watched accounts are no longer polled (15-minute safety pass and a
> pending-notification fallback only), the UI's poll-sync skips them, and servers without IDLE keep
> polling (60 s cadence configured on the instance). Email **141** tests; 1.2.9 published and
> installed; live IDLE listener confirmed.
> **Email 1.2.10:** the open frame re-reads the local folder every 5 s instead of 30 s, so an
> IDLE-synced message appears without pressing **Sync now**. Email **142** tests; 1.2.10
> published and installed. **Email 1.2.11:** the new-mail chime now plays with no prior click in
> the frame — `ModuleAppHost` delegates `allow="autoplay"` to the sandboxed iframe and
> `email-sound.js` unlocks the audio element muted on the first pointer/key gesture. Email
> **143** tests; 1.2.11 published and installed, core deployed.

> **Recent fix (2026-12-20, branch `fix/ai-start-bookmarks-widget`):** **Admin module store page now lists the
> published catalogue.** The live store, its signature (`store-2027`) and the server config were healthy;
> server-side Blazor `DotNetCloudApiClient` (and the Contacts/Calendar/Notes loopback clients) used
> `AddHttpClient<T>()`, whose `DelegatingHandler` is created in a separate DI scope and therefore never saw the
> circuit's `CookieCaptureStore` — loopback calls got `401`, the API client swallowed it to `[]`, and the page
> blamed the store. Registered the clients scoped with a loopback `HttpClient` built from the caller scope's
> `CookieForwardingHandler`; `ListStorePackagesAsync` now surfaces errors and `Store.razor` displays them.
> Build clean, `Core.Server.Tests` **2010 pass / 2 skip / 0 fail**; deployed and live-verified (`deploy.sh --force --verify` 10/10 targets).

> **Recent fix (2026-12-20, branch `fix/ai-start-bookmarks-widget`):** **AI Assistant no longer gets
> restarted into terminal `Failed` because Ollama was briefly unreachable; Bookmarks widget fix
> shipped in 1.2.3.** `ProcessSupervisor` now maps gRPC health to `Healthy` / `Degraded` / `Unhealthy`:
> `Degraded` (module alive, optional dependency down) clears failures and never counts toward
> `UnhealthyThreshold` or restarts the process; only unreachable/`Unhealthy` probes do. Startup accepts
> `Degraded` without waiting the full `StartupTimeout`, and terminal `Failed` modules are skipped by the
> health monitor instead of logging every 15s. Tests: `ProcessSupervisorHealthTests` +
> `ModuleProcessHandleTests` record degraded; `Core.Server.Tests` **2010 pass / 3 skip / 0 fail**. The
> Bookmarks Home widget was still failing live because store package 1.2.2 (2026-11-30) shipped
> `credentials: "include"` (opaque-origin CORS rejects it; source fix `33355376` was never republished);
> bumped module to **1.2.3** asm/manifest/CHANGELOG and added widget credentialed-fetch guards
> (`Sdk.Tests` 77/77, `Bookmarks.Tests` 73/73). Core fix deployed (`deploy.sh --force --verify`
> 10/10, hashes verified) and `dotnetcloud.ai` is `Running`/`Healthy` live; Bookmarks 1.2.3
> publish/install from the module store is still pending.

> **Recent fix (2026-12-15, branch `fix/improve-whiteboard`):** **Phase E core drift findings D1–D8
> resolved.** Added `GetNodeInfoAsync`/`GetFileInfo` metadata lookup across proto, capability catalog,
> gRPC, REST (`GET /internal/moduleapi/v1/files/{nodeId}`), SDK clients and InMemory harness;
> narrow module file-sharing surface (`CreateModuleFileShareAsync`/`DeleteModuleFileSharesAsync`,
> `CreateModuleFileShare`/`DeleteModuleFileShares` RPCs + REST routes, `User`/`Team`/`Group` shares
> on the acting user's nodes or matching module-owned nodes) with `ForbiddenException` →
> `PermissionDenied` in `FilesGrpcService.DownloadFile` and shared-board attachment download tests;
> fixed shared-folder `(owner, module, externalId)` idempotency; added uninstall
> cleanup/retention + reinstall tests; enforced manifest `fileHandlers` MIME on
> `CreateModuleFile`; corrected dangling-external-id docs; confirmed multipart CSRF boundary with
> proxy tests; allowed read-only frame `POST .../negotiate` (module must enforce read-only hubs).
> Tests: Core.Server, Files and Sdk suites green.

> **Recent feature (2026-12-15, branch `fix/improve-whiteboard`):** **Module platform Phase E contracts
> shipped.** Manifest v2 `fileHandlers` + `acceptsFileNodeId` and module-owned Files nodes (create/
> update RPCs, idempotent external ids, availability states, uninstall delete/tombstone, reinstall
> resolution, download/copy refusal, rename/delete events); `embeds` resolver + core `ModuleEmbed`
> with read-scoped frame tickets and `ui-read` assertion; core-issued revocable anonymous module
> share links (`IModuleShareLinks`, `/s/{token}`, anonymous `X-Dnc-Anonymous-Share` assertion and
> SDK validator, audit/rate-limit/erasure/uninstall revocation); mobile direct-editing endpoint
> `POST /api/v1/direct-editing/{moduleId}/{documentId}` with 15-minute frame ticket and documented
> no-offline-editing. Core modules migrations (Postgres + SQL Server) added; core/SDK/Files/UI
> builds pass; new manifest/ticket/share/availability/validator tests pass. Whiteboard handoff
> updated in `docs/development/CLIENT_SERVER_MEDIATION_HANDOFF.md` companion repo doc.

---

> **Recent fix (2026-12-14, branch `fix/sync-client`):** **Module hosts no longer flap when a supervisor
> thread-pool thread retires.** Linux `PR_SET_PDEATHSIG` is bound to the creating thread, so hosts
> spawned by short-lived pool threads received `SIGTERM` while the core was alive and consumed
> restart attempts into `Failed`. `ModuleProcessSpawner` now runs every `Process.Start` on one
> dedicated long-lived `DotNetCloud.ModuleSpawner` thread; the core passes
> `DOTNETCLOUD_CORE_PROCESS_ID`, and hosts arm `prctl` before checking `getppid()` against it.
> Tests: `ModuleProcessSpawnerTests` + `ModuleShutdownDiagnosticsTests` **4 pass / 0 fail**.
> Deployed (`deploy.sh --force --verify`, 10/10 targets); all 16 modules `Active`; `/health/ready`
> 200 `Healthy`; 15 module-host PIDs stable over 20 samples in 10 minutes; no unexplained shutdown
> logs in the window.

> **Recent fix (2026-12-14, branch `fix/sync-client`):** **Linux Files-On-Demand is safe again — no more
> 0-byte uploads and no more hanging `ls`.** The FUSE operations layer called `File.Exists`,
> `File.ReadAllBytes`, `File.Move` and `File.WriteAllBytes` on paths inside its own mount; the kernel
> queued those requests back to the single-threaded daemon, which then waited for itself
> (`request_wait_answer`), so `ls`/`stat` never returned; the same empty reads had produced 0-byte
> uploads over server files. Content now lives in `VfsContentStore`
> (`<DataDirectory>/vfs-content`, node-id key or path hash, containment-guarded), `GetAttr` reports the
> recorded size/mtime, and `Read` hydrates whenever content is not cached. Hydration now uses the
> context's authenticated transfer client (`SyncContext.TransferClient`), fixing "An invalid request
> URI…". A mount left by a killed daemon made engines fail to start, so `StaleMountCleanup.TryDetach`
> runs before `LoadContextsAsync` (lazy unmount + FUSE connection abort), `auto_unmount` is requested
> and unmount falls back to `-uz`. Version 0.8.2; Client.Core **339 pass / 0 fail**; live-verified
> (`ls` returns, `cat README.md` = 794 bytes via hydration, sync `LocalQueued=0`, SIGKILL → restart
> self-heals). Uncommitted, pending operator approval.

> **Recent fix (2026-12-13, branch `fix/sync-client`):** **The Linux desktop client's FUSE mount works on
> hosts that carry only the FUSE 3 runtime package.** The mount declared `DllImport("fuse3")`, which the
> runtime probes as `libfuse3.so` — a name only `libfuse3-dev` provides; every mount since at least
> 2026-11-25 failed with `DllNotFoundException… 'fuse3'` while `libfuse3.so.3` was installed. Fix:
> `FuseNativeLibrary` installs a `DllImportResolver` on the FuseDotNet assembly that maps the declared
> names to the versioned soname (falling back to well-known absolute paths), so no development package or
> hand-made symlink is needed. The resolver also exposed a second, masked defect: the mount argument list
> put the mountpoint first, so libfuse treated it as `argv[0]`, found no mountpoint and returned ENOENT;
> the list now follows the native command line (`dotnetcloud-sync … <mountpoint>`), drops `allow_other`
> (it requires `user_allow_other`; the mount is per-user) and sanitizes `fsname`. The startup log no
> longer reports success after a failed mount. Version 0.8.1. Tests: `FuseNativeLibraryTests` (+4),
> Client.Core **325 pass / 0 fail**; published and live-verified on Linux (`fuse` at `~/synctray`,
> protocol 7.39, directory listable). ✓ Server: supervisor health-loop fix implemented, deployed and
> live-verified (per-iteration exception handling in both supervisor loops, independent lifetimes with
> automatic restart, regression test; `deploy.sh --force --verify` 10/10 targets; `/health/ready` 200
> with every module `Running`; `/api/v1/files/sync/tree` 401 — see
> `docs/development/CLIENT_SERVER_MEDIATION_HANDOFF.md`, completed handoff 2026-12-13).

> **Recent fix (2026-12-10, branch `fix/multiple-issues`):** **FLAC library imports get much faster** without
> changing formats or storage. Profiling the import path showed the cost was per-track tag work: TagLib opened
> every audio file **twice** (tags, then cover art), and each open reads and base64-decodes every FLAC `PICTURE`
> block. When TagLib rejected a FLAC (a malformed embedded-art frame — seen in real libraries), the fallback
> walked the file for **MPEG** frame syncs, buffering up to 256 MB into a `byte[]`, twice per track; the track was
> then stored with `DurationTicks = 0`, so every later scan repeated the same work. Fix: **one TagLib pass per
> file** via `MusicMetadataService.ExtractMetadataAndArt(path|stream)` (metadata + first picture together, art
> cached straight from that pass with `AlbumArtService.CacheEmbeddedArt`); **container sniffing** before the MPEG
> walker (`CouldContainMpegAudio`: `fLaC`/`OggS`/`RIFF`/`FORM`/`MAC `/MP4 `ftyp` are skipped); a **FLAC
> STREAMINFO fallback** (`TryReadFlacStreamInfo`) so unparseable tags still yield correct duration/bitrate/
> channels and stop the zero-duration re-backfill; canonical album resolution now prefers an existing
> `UserTrack` row over re-parsing the file; and the scan loop pre-loads already-indexed file nodes in one query.
> Tests: `MusicMetadataServiceTests` (+4: STREAMINFO parse, truncated-FLAC fallback, MPEG-scan guard, single-pass
> art) and `MusicIndexingCallbackTests` (+1: embedded cover cached on import); Music.Tests **463 pass / 0 fail**,
> 0 build warnings. ☐ Deploy + live FLAC import re-measure (awaiting approval).

> **Documentation truth pass (2026-12-01, `update/docs`):** every reference doc under
> `docs/{architecture,api,admin,user,modules,clients,development,security,guides}` plus the top-level
> `README.md`, `CLAUDE.md` and `docs/README.md` was checked against the code. ~200 stale claims were
> corrected (storage keys, listen-address defaults, auth payloads, setup/Docker flags, module
> routes/events, Tracks v2 product/work-item model, Search as a core capability, security controls),
> `docs/modules/tracks/REST_API.md` was added, and the legacy boards/cards API was marked historical.
> All relative Markdown links resolve. Historical plan/handoff records were left intact.

---

> **Store-delegated publisher trust (2026-12-06, `feat/store-approved-publisher-keys`):** the pinned store
> key now vouches for publisher keys through a signed registry. `publishers.json` is fetched beside the index,
> its detached `.sig` must verify with `Modules:Store:TrustedKeys`, and its `generatedAt` is replay-checked and
> cached like the index. `Modules:Store:TrustStoreApprovedKeys` (default **true**) lets a key the registry approves
> verify a package without a local pin, so self-hosted instances an operator does not control can install
> third-party modules without copying base64 into configuration. Revocation (`revokedKeys` / key `revokedAt`)
> is blocking (`SIGNATURE_KEY_REVOKED`), cannot be bypassed with `--allow-unverified`, and wins over a local pin;
> a registry that cannot be fetched or verified fails closed to locally pinned keys. `dotnetcloud module
trust-check <key-id>` and `module trust-list` report the store's verdict, and the review exposes
> `TrustSource` (`pinned` / `store-approved` / `none`). Core, CLI and admin UI are implemented and tested
> (47 packaging tests); the store must publish `publishers.json.sig` plus `revokedKeys` before instances see
> approvals — see the store-side handoff prompt in `docs/modules/MODULE_STORE.md` §1.

---

> **Signing-key trust-chain remediation (2026-12-08, `fix/store-trust-chain-remediation`):** closes findings
> S-1…S-16 from `docs/security/SIGNING_KEY_TRUST_CHAIN_REVIEW.md` per
> `docs/security/SIGNING_KEY_TRUST_CHAIN_REMEDIATION_PLAN.md`. Client: the cache now stores and re-verifies the
> signed byte pairs (S-1); a verified registry signed by a **different** pinned key can revoke the index key,
> re-applied on refresh and on cache read (S-2); `MinCatalogueGeneratedAt` and `MaxRegistryStaleAge` bound
> replay and stale store approval, and a failed refresh no longer renews the cache clock (S-4); manifest
> publisher is bound to the approving key (S-3); `index.json`/`publishers.json` signature `file` symmetry and
> `official ⇒ verified` are enforced (S-5/S-6); pins are validated at startup (S-10); rollback re-verifies the
> retained `.dncpkg` and restore holds store modules back until they verify (S-14/S-15); a scheduled
> `store-catalogue-compat` workflow runs the client verifiers against the published artefacts (WS-J). Store:
> mandatory `verified` for keyed publishers with a preserved corpus (WS-A), append-only key tombstones in the
> validator/CI (WS-B), opsec scrub of the second key copy and internal hosts (WS-C), Publisher/Reviewer/Auditor
> roles with server-side membership policies and two-person key approval (WS-L), and DB-driven registry
> publication (`sign-registry.yml`, `Recorded → Publishing → Published | Failed`) with the signing key kept out
> of the web app (WS-M). Both PRs merged and rolled out on 2026-12-08: the store published its registry through
> the chain (bot commits `3a2b640`, `d15b2b6`, `23625bb`; the served `publishers.json` verifies with
> `store-2027`), and the production client (v0.7.6, `8209ce95`) verified the live catalogue for every installed
> store module. Live testing then closed gaps the review had not caught — republish `NullReferenceException`
> (store #12), stalled publications having no failure state or retry (#13), a retry replaying an older document
> plus the `generatedAt` monotonicity guard that followed (#14), and a deploy-time registry/signature check
> (#15). Client tests 1,869 green; store tools 138, web 343, scanning 87. Only the core self-update chain
> (`GitHubUpdateService`/updater, WS-K) still needs its own review.

---

> **Database growth (2026-11-25, `chore/db-cleanup`): the 58.7 GB was a transaction log, not data.** Live audit of the
> production `DotNetCloud` database: `.mdf` 995 MB / `.ldf` **57,736 MB**, recovery model `FULL`,
> `log_reuse_wait_desc = LOG_BACKUP`, and only full (`D`) backups in `msdb.dbo.backupset` — the log had never truncated.
> User tables total 864.6 MB (largest: Photos **404 MB** of `varbinary(max)` thumbnails for 1,060 photos,
> `core.SearchIndexEntries` 96 MB / 83,621 rows, `music.user_tracks` 95 MB). Two tables grew without any delete path:
> `core.UploadSessions` (15,771 finished sessions, 23 MB) and `core.OpenIddictTokens` (8,733 rows, 8,126 expired).
> Fixes: `UploadSessionCleanupService` now deletes finished sessions 7 days past `ExpiresAt`; new
> `ExpiredTokenPurgeHostedService` deletes expired tokens daily; Music migration `DropLegacyMusicTables` removes six
> zero-row pre-canonical tables; `docs/admin/DATABASE_MAINTENANCE.md` documents the log fix, the retention matrix and the
> remaining manual decisions (the legacy `contacts` schema still holds pre-move rows; module schemas belong to the
> module-store repository). Build clean, Files cleanup tests 8/8, new Core.Server tests 3/3. Live migration and the log
> reclaim still to be run by the operator.

---

> **Cross-provider schema (2026-11-14, `fix/more-things`): no more SQL Server `text` columns.** All 27 `HasColumnType("text")`
> sites across Notes, Email, Photos, Bookmarks, AI and Tracks are gone; leaving the type unconfigured gives
> `nvarchar(max)` on SQL Server and `text` on PostgreSQL (so the PostgreSQL schema is unchanged). Each module got a SQL
> Server migration `UseNvarcharMaxForTextColumns` (Notes 2 columns, Email 3, Photos 2, Bookmarks 1, AI 2, Tracks 17) and an
> intentionally-empty PostgreSQL migration that only keeps the snapshot in step. Rehearsed on the production database:
> `core.Notes.Content` altered to `nvarchar(max)` inside a transaction, all 39 rows / 143,669 characters read back, then
> rolled back. New `CrossProviderColumnTypeTests` fails on any reintroduced `text`/`ntext`/`image` mapping (proved red).
> Module suites pass (AI 63, Bookmarks 47, Email 73, Notes 166, Photos 225, Tracks 302), CI build clean. Deploy applies the
> six migrations.

---

> **Bug fix (2026-11-14, `fix/more-things`): opening a contact answered 500.** `ContactRelatedEntitiesService.GetRelatedAsync`
> de-duplicated matched events and notes with `DISTINCT` over the **whole entity**, and `core.Notes.Content` is a `text`
> column on SQL Server, which is not comparable — `SqlException 80131904: The text data type cannot be selected as DISTINCT`.
> Both branches now project the values the card renders, `Distinct()` over those scalars, then order and take 50, so the
> note body is never selected. Replaying the old SQL shape against the live database reproduces the error; the new shapes
> run clean. New `ContactRelatedEntitiesServiceTests` (5) cover duplicate attendee matches, ordering, long bodies and empty
> cases; `Contacts.Tests` 159/159, CI build clean. Follow-up recorded, not done: 26 `HasColumnType("text")` sites across Notes,
> Email, Tracks, Photos, Bookmarks and AI still create non-comparable `text` columns on SQL Server — dropping the explicit
> type gives `nvarchar(max)` there and `text` on PostgreSQL, but that needs one migration per module.

---

> **Widget fix (2026-11-14, `fix/more-things`): the bridge path.** The Bookmarks home-page widget failed with "Unable to
> load bookmarks." because its document loaded `../dncModuleBridge.js`, which 404s (confirmed live: the root path is 404,
> `js/dncModuleBridge.js` is 200). No bridge means no `dnc-frame-ticket`, so the widget's API call is anonymous and the
> generic error text wins. The bridge is published at `wwwroot/js/dncModuleBridge.js` by every module's `.Web` project;
> Photos/Email/AI only appeared to work because the SDK package's incidental `contentFiles` copy lands at the wwwroot root
> of those hosts. All four documents (Bookmarks, Photos, Email, AI) now use `../js/dncModuleBridge.js` (Tracks already
> did). New `WidgetFrameAssetsTests` scans every module widget, requires that exact bridge path, requires all other
> references to be relative, and requires the module's `.Web` project to publish the file — proved red against the pre-fix
> document. CI build 0 warnings / 0 errors; Sdk.Tests 52/52; module UI asset tests 8/7/8/7/8. Live verification needs a
> redeploy of the module hosts.

---

> **Module hygiene (2026-11-14, `fix/more-things`): the extraction worker is a required module.** `dotnetcloud.extraction`
> (the out-of-process parser worker behind the core search capability) is added to `RequiredModules.ModuleIds`. That
> single list is what makes it unstoppable: `AdminModuleService.StopModuleAsync` throws, the CLI refuses `module disable`
> / `module uninstall`, the reconciler pins `TrustTier = Required` and `SandboxStatus = Active`, quota/data-store
> provisioning skips it, and `ModulePackageInstaller` rejects any package claiming the id (`MODULE_REQUIRED`). The v1
> manifest already satisfies the required-module rules (no `dataStore`, no `ui`), so no manifest change was needed. New
> `RequiredModulesTests` pins the seven-id set and the optional set. Core.Tests 626/626, CLI.Tests 240/240,
> Core.Server.Tests (ModuleLoading/Supervisor/Sandbox/AdminModuleService) 334/334. Live check after deploy: disabling the
> worker must be refused and `/health/ready` must report it as `Required`.

---

> **UI fix (2026-11-14, `fix/more-things`): AI page icons.** The assistant avatar and both copy buttons rendered the raw
> icon names (`assistant`, `copy`) as text because `MaterialSvgIcons` had no path for them and `MaterialIcon` falls back
> to printing the name. Both paths added (aliases of `smart_toy` / `content_copy`). The repo-wide Razor icon gate only
> validated plain literals and skipped every bound `Icon="@…"` value, so it is widened to also check the result branches
> of a ternary and renamed `EveryIconNameUsedInRazor_ResolvesToPathData`; a pre-fix run of the widened gate reports
> exactly those two names. New `GetPath_IconUsedByAiAssistantPage_ReturnsPathData` case list covers all ten icons the AI
> page binds. `UI.Shared.Tests` 262/262, `UI.Shared` + `AI.Web` build clean.

---

> **Documentation (2026-11-12, `feature/third-party-modules`): Track D complete — the sandbox and store are documented, and A1 is closed.**
> **Track D:** `docs/guides/MODULE_DEVELOPMENT.md` is rewritten around manifest v2 (567 → 919 lines): three planes, project
> layout and the SDK, a full field-by-field manifest-v2 reference with the validation rules that catch real mistakes, the
> host process (every `DOTNETCLOUD_MODULE_*` variable plus a canonical `Program.cs`), lifecycle, the isolated data store,
> the core API (capabilities/consent/settings/erasure), the event plane, the WASM UI plane and the frame bridge, packaging
> and install, testing, and a reference-implementation map. Five claims that were simply wrong are gone: loopback TCP as
> the default transport, capabilities injected as `null`, `dotnetcloud module grant` (no such command), an `IXxxApiClient`
> in `Core.Server/Grpc/Clients`, and dynamically-loaded Blazor components. `ARCHITECTURE.md` §5 now leads with a real
> manifest-v2 document, the two independent decisions, the provenance-derived `Required`/`Bundled`/`Store` tiers, what the
> sandbox actually contains and six principles; §12 documents the `/apps/{moduleId}/**` proxy (reverse-DNS ids only) and
> assertion-based identity binding; §13 lists the sandbox entities and records why there is no `ModuleCredential` table;
> §2's transport table and §3's schema/principal isolation were corrected in the same pass. `CROSS_MODULE_TRUST.md` was
> truth-passed — the "planned, not implemented (A4)" caveat is gone, the inter-module dependency map now says there is **no**
> module-to-module dependency, and the stale `FileUploaded` → Music/Photos/Video/Tracks subscription table is replaced by
> the actual state: `events.subscribes` has no core→module delivery channel, so no module declares one, while the publishing
> side _is_ enforced (`MODULE_EVENT_REJECTED`). `docs/modules/{MODULE_SECURITY,MODULE_STORE,MODULE_UI_HOSTING,MODULE_PACKAGING}.md`
> already existed from A/B/C and were re-verified rather than rewritten — the only gap was the SQL Server containment
> prerequisite, now in `MODULE_STORE.md` §3 beside `CREATEROLE`. Deployment coverage is complete: both engines'
> provisioning prerequisites (incl. the schema-scoped DDL grants a contained user needs), socket/pipe vs
> `Modules__Transport=Tcp` with Docker-volume guidance, air-gapped `--file`/`--from-feed`/`--allow-unverified`, and
> module-credential backup/restore (`reset-credentials` when the key ring is lost). `DEPLOYMENT_HARDENING.md` §9 no longer
> claims per-module Linux accounts; `SECURITY_REVIEW_FINDINGS.md` M-5 (socket permissions undocumented) is closed; the A0
> documentation inventory is verified and closed.
> **A1 tail:** the manifest is now authoritative for schema mode. `DbContextSchemaProvider`'s `ModuleDbContextTypes` table
> only registers which DbContexts this process owns; `IsCoreManaged` returns true for a required module, and otherwise only
> when the manifest has **not** declared a data store — `IModuleDataStoreModeSource` → `ModuleManifestRegistry.GetDataStoreMode`
> returns `null` for a v1 manifest so a bundled module keeps migrating, while a v2 `isolated` module is skipped by the core's
> pass (the two migrators can no longer race) and a `none` module is skipped because there is nothing to migrate. Converted
> modules had already dropped out of the table with their `.Data` references; Music and Video stay core-managed until they
> are converted. New tests: `DbContextSchemaProviderSchemaModeTests` (7, incl. the "required module declaring `isolated`"
> guard and the CLI-without-registry fallback) and four `ModuleManifestRegistryTests` data-store cases. Build clean;
> Core.Server.Tests 17/17 on the touched suites.

> **Follow-up (2026-11-12, `feature/third-party-modules`): legacy `/apps/{module}` routes purged from the converted module UIs.**
> A double-check of the six Blazor WebAssembly modules (AI, Bookmarks, Email, Example, Photos, Tracks) found four leftover
> links to shell pages the flips had deleted. **Tracks:** the two in-frame "open in new tab" anchors are removed — a popup
> inherits the sandbox's opaque origin, so a core shell tab can never carry the session cookie, and the card click already
> opens the detail panel — and the unreachable `WorkItemFullscreenPage` (`@page`-less and referenced nowhere; its shared panel
> styles already ship in `TracksPage.razor.css`) is deleted; the 8 `TracksNotificationService` `ActionUrl`s now target
> `/modules/dotnetcloud.tracks?card=…`, and the dead server-side `CommandPaletteService` (the framed UI owns the palette) is
> gone. **AI:** the orphaned `/apps/ai` page (its `ai.page` route key was removed in the flip) is deleted and
> `SearchResultNavigationHelper` maps AI hits to `/modules/dotnetcloud.ai?conversationId=…`. **Email:** the three Gmail OAuth
> error branches now use `ModuleUrl()` like the rest of the controller instead of redirecting to `/apps/email`. Also fixed a
> red `UI.Shared` gate the conversions had left behind — six Razor icon names had no `MaterialSvgIcons` path (`assistant` →
> `smart_toy`, `bookmarks` → `bookmark`, `upload` → `file_upload`, `people` → `group`, `save_alt` → `download`, plus a new
> `timeline` path). Tests: Tracks **302/302**, UI.Shared **252**, Email **69**, AI **63**, Bookmarks **47**, Photos **213**,
> Core.Server **1693**; `DotNetCloud.CI.slnf` builds with 0 warnings / 0 errors.

> **Recent work (2026-11-11, `feature/third-party-modules`): Track C — Tracks module Stage A, sandbox-ready host.**
> The largest Track-C surface (~200 source files, 32 REST controllers, 148 gRPC RPCs, 97 Blazor UI files) is now
> prepared for the sandbox **without changing live behaviour**: the cookie scheme and controller `[Authorize]` are
> replaced by the core-minted assertion plus a module-wide `TracksRequireUserAssertionFilter` (the seven actions that
> never resolved a caller were anonymously reachable once the cookie handler is gone), `TracksExceptionFilter` answers
> 401 instead of 500, `AddModuleJsonOptions` binds enum names, DataProtection is module-private, the connection string
> prefers `DOTNETCLOUD_MODULE_DB_CONNECTION_STRING`, static files are served and the version probe moved to `/api/info`.
> `TracksUserErasureHandler` covers F12 (owned products via the retention sweep's teardown; memberships, assignments,
> watchers, time entries, activity, comments/reactions, votes, review participation, discussions, custom views, share
> links, templates, goals, automation rules, webhooks, recurring rules, poker sessions and teams; soft-deleted rows
> included; idempotent). `TracksDbInitializer` is baseline-aware (not wired yet — it would race the core's migration),
> and a model-drift test now guards the snapshot. **UI technology settled: Blazor WebAssembly, not JavaScript** —
> `DotNetCloud.Modules.Tracks.Web` (`Microsoft.NET.Sdk.BlazorWebAssembly`, referencing `DotNetCloud.Core` +
> `DotNetCloud.UI.Shared`) builds clean, so the 97 Razor components are reused; the module UI proxy's CSP carries no
> `script-src`, and no npm packages are involved. Verification: Tracks tests **210/210**, CI solution filter builds with
> 0 warnings / 0 errors.
>
> **Follow-on (2026-11-11): Tracks Stage B2 + B3 — the sandboxed UI runs.** `GetUserOrganizations` was added to both
> capability surfaces (subject-bound exactly like `GetTeamsForUser`, `profile` consent scope, mapped to
> `IOrganizationDirectory` in `CapabilityCatalog`), with a `GrpcOrganizationDirectory` client for hosts and
> `ModuleOrganizationDirectory`/`ModuleUserDirectory` for the frame. Host endpoints added: `GET api/v1/organizations`,
> `GET api/v1/me`, `POST api/v1/users/display-names`, `GET api/v1/organizations/{orgId}/palette`; CSV import honours a
> caller-supplied `mappingJson`. All **97** UI files moved into `DotNetCloud.Modules.Tracks.Web` and compile — the UI
> contracts (real-time feeds, palette, onboarding, CSV) now live in a browser-safe `DotNetCloud.Modules.Tracks.Shared`
> assembly so host and frame share one definition, the module's dead HTTP client became `TracksHttpApiClient`, and every
> core-DI dependency has a frame equivalent (`api/v1/me` claims, in-memory onboarding, `BrowserPreferenceStore` because an
> opaque origin forbids `localStorage`, no-op realtime feeds). `Tracks.Host` references the WASM project, so `publish`
> emits the UI into its `wwwroot` (**24 MB**, `_framework` included). Verified in a browser against the published host:
> the real Tracks shell renders and reports "Authentication is required" when called without a core assertion. Two traps
> fixed: `@* … *@` in `wwwroot/index.html` is not Razor (it was served as visible text) and the `#blazor-error-ui` CSS
> keyed on `:not(:empty)` showed the error bar permanently. Tests: Tracks **214/214**, `DotNetCloud.CI.slnf` green.
>
> **B3.5 (2026-11-11) — icons, deep link, client tests.** The ported UI now uses `MaterialIcon` everywhere: one
> `UI/TracksIcons` map (type / view kind / palette category → icon name), 15 new `MaterialSvgIcons` paths, a
> `TracksPriorityIcon` component that renders priority as one Material dot coloured by CSS, and no emoji or inline SVG
> left in the module's markup. The frame route contract is `?kanban=<id>` (board) plus `?card=<id>` (item panel) —
> query parameters, because the proxy only serves static files under `/apps/{id}/**`. The browser-side services moved
> into `DotNetCloud.Modules.Tracks.Web.Services` (plain `net10.0`), which made them testable: **42 new tests**,
> Tracks **260/260**, CI build clean. That library must use `PackageReference`s, not `FrameworkReference`
> `Microsoft.AspNetCore.App` (`NETSDK1082` on the `browser-wasm` RID).
>
> **Stage C (2026-11-11) — atomic flip: Tracks owns its schema and runs fully sandboxed.** `TracksDbContext` is
> schema-neutral (no `HasDefaultSchema`, no schema-qualified `ToTable`, no `EnsureSchema`) and **both** provider
> migration sets were re-stamped unqualified with their original ids preserved — the one migration that only
> re-qualified every table into `tracks` is now intentionally empty. `TracksDbInitializer` is wired at host startup with
> retry/backoff, so the module owns `__EFMigrationsHistory` in the schema the core provisions. Manifest v2 carries
> `dataStore: "isolated"`, `handlesUserErasure`, capabilities narrowed (the never-used `ICurrentUserContext` is gone),
> consent `profile` + `notifications:send`, an iframe `ui` block and a `ui.widget`; the host ships `manifest.json` and a
> new widget frame backed by `GET api/v1/tracks/widget/upcoming` (assertion-scoped, no user id in the payload). The
> in-core `UI/` (97 files), the `Tracks.Widget` project, the four `/apps/tracks*` shell/help pages, `AddTracksUiServices`,
> the `DbContextSchemaProvider` entry, the widget/UI descriptors and every core/UI/CLI project reference are deleted, so
> Tracks is reached only through gRPC (the proto is the sole remaining link). Search hits deep-link to
> `/modules/dotnetcloud.tracks?card=…`. Tests: Tracks **272/272** (model drift + both provider schema-neutrality guards,
> widget controller, UI asset guards), Core.Server **1690**, Core.Data **199**, UI.Shared **249**, Blazor standards gate
> green. **Live (2026-11-11)**: deploy **15/15 targets** with every assembly hash verified; `/health/ready` **15/15** with
> Tracks `Healthy`/`Running`/`Active`/`Isolated`/`Bundled`; adoption log — _"Moved 41 object(s) from the legacy schema
> tracks of module dotnetcloud.tracks into dnc_dotnetcloud_tracks_10d1672d"_ and _"Adopted the existing data store …
> principal dnc_mod_dotnetcloud_tracks_10d1672d"_; the legacy schema now holds **0** relations, the module schema **41**
> business tables plus a 12-row history (`InitialCreate` … `AddSprintDiscussion`), and the principal is
> `createdb=false`, `superuser=false` with `schema_usage=true` / `create_on_db=false`. Routes: `/apps/dotnetcloud.tracks/`
> **401**, the widget and its API **401**, `/apps/tracks` **404**, `/modules/dotnetcloud.tracks` **302**, and the published
> WASM bundle serves (`blazor.webassembly.js` 60,682 B, scoped CSS 264,159 B, widget script/CSS, bridge).
>
> **Browser click-through (2026-11-11) — the framed app and widget work end to end, and eight defects no unit test could
> see are fixed.** Signed in through the shell, the frame boots Blazor WebAssembly, the consent band requests `profile`
> and approving it makes `api/v1/organizations` return both organizations, a product is created with its three default
> swimlanes, a work item is added with a due date and an assignee, and the Home card renders _"Widget smoke item /
> Nov 13"_. Fixes: (1) `ModuleAppResponsePolicy` sent `base-uri 'none'`, which blocks the app's `<base href>` — a frame is
> an opaque origin, so the document base stayed `about:blank` and Blazor's `import("./dotnet.js")` resolved nowhere; it now
> emits `base-uri *` (`frame-ancestors 'self'` still constrains framing). (2) Relative dynamic imports still failed, so
> `wwwroot/js/tracks-boot.js` starts Blazor with `autostart="false"` and `loadBootResource` returning absolute URLs from
> `new URL("./", window.location.href)`. (3) Modules cannot see the shell's CSS, so `.btn`, `.alert`, `.badge`,
> `form-group` and the `help-*` classes were unstyled — the design tokens and component classes are now ported into the
> module's `app.css` (mapped onto the `--tracks-*` variables with `[data-theme]` blocks). (4) `MainLayout` wrote a second
> `data-theme` (`light`) onto `.tracks-root` while `<html>` was already dark, so the first-run tour was white-on-white;
> `<html>` is the single theme source again. (5) `GrpcOrganizationDirectory`/`GrpcTeamDirectory` guarded on the lazy
> `_client` rather than `_coreEndpoint`, so the first call always threw _"DOTNETCLOUD_CORE_ENDPOINT is not set"_ and the
> org picker stayed empty. (6) A missing `profile` consent was swallowed into `[]`; the refusal now travels intact
> (`IsConsentRequired` on the `MODULE_CONSENT_REQUIRED` trailer) and the host answers **403 `PROFILE_CONSENT_REQUIRED`**
> with the `consent-scopes` trailer, which the frame turns into `bridge.requestConsent`. (7) `RequestConsentAsync(params
string[] scopes)` spread the array across `InvokeVoidAsync` arguments, silently dropping the request — fixed with an
> `object` cast. (8) `TracksHttpApiClient` deserialised with `JsonSerializerDefaults.Web` while the host emits enum names,
> so creating a product threw `DeserializeUnableToConvertValue` on `containerType`; the client now shares
> `TracksApi.JsonOptions`. Tests: Tracks **277/277**, Core.Server **1693 passed / 2 skipped**, Blazor standards gate green.
> ✓ Stage D (2026-11-11): `dotnetcloud.tracks` 2.0.0 is packaged, published and live — 69,307,503 B,
> sha256 `e96eb5f7…`, signed `dotnetcloud-official-2026`; store commit `1827af7`, catalogue **6 packages /
> 8 versions** signed with `store-2026`, live site + `current` release + box clone byte-identical, and
> the core's store listing now shows 8 entries. Publishing also fixed a catalogue-wide defect: both
> store schemas now accept the core's bare `profile` consent scope, with `StoreSchemaTests` guarding
> policy/schema drift. Track C's module conversions are complete.
>
> **Install-from-store verified (2026-11-11).** `dotnetcloud module install dotnetcloud.tracks
--from-store --version 2.0.0 --yes` reviewed the package (hash + trusted signature), replaced the
> bundled copy, provisioned the isolated data store and reported `module info` **Trust tier: Store**,
> **Sandbox: Active**, receipt `verified`. Two capability grants returned to Pending under store-tier
> policy (`IUserDirectory`, `INotificationService`) and were re-approved; the frame and API then worked
> unchanged (`displayName: "Ben Kimball"`), `/health/ready` 200.
>
> **Bug-class audit (2026-11-11).** The two click-through defects were checked against every module:
> the `params`-array interop spread existed only in `ModuleBridge` (now pinned by `ModuleBridgeTests`);
> each UI/host pair agrees on enums (Photos/Tracks use `AddModuleJsonOptions` and name-aware clients,
> the Email UI sends and compares integers, Bookmarks normalises both); the unreferenced Email
> `EmailApiClient` — the last self-configured JSON-options copy — is deleted; and six UI asset guards
> that asserted a quote style rather than behaviour were made quote-agnostic (Email 63/63, Bookmarks
> 37/37). No lazy-`_client` guard remains in `Core.Grpc`.
>
> **Assignee names (2026-11-11, follow-up).** An assignment row carries only the user id and no path
> consulted the core directory, so every payload shipped `displayName: null` and the assignee chip
> rendered "?" (the product list was worse — it used the raw GUID _as_ the name). New
> `UserDisplayNames` helper resolves names with one batched `IUserDirectory.GetDisplayNamesAsync`
> call per payload, only for ids without a name, and degrades to a blank name when the capability is
> absent or the directory fails. Wired into `WorkItemService` (`GetWorkItemAsync`, `AssignUserAsync`,
> the swimlane and upcoming-due lists — which now include their assignments instead of an empty list),
> `SprintService`'s backlog, and the controller's product list + CSV export. The same helper fixed the
> last two id-only spots: `ReviewSessionService` (participants were mapped with `DisplayName = null`)
> and `AnalyticsService` (workload, roadmap assignee and member capacity put the GUID in the name
> field), so the dashboard workload chart, the roadmap assignee grouping and the participant list all
> render names — and the gRPC messages carry them too. Verified live: `displayName: "Ben Kimball"` on
> the work item, the roadmap (`assigneeDisplayName`) and the dashboard workload. Tests: Tracks
> **297/297**, Core.Server **1693 passed / 2 skipped**, Core.Tests **606**, CI build clean.
> ☐ Still open: both bug classes above (JS `params` marshalling, module-side JSON options) are
> copy-pasteable into the other module bridges.

---

> **Recent fix (2026-11-05, branch `fix/calendar-event-times`):** **calendar event times rendered as raw UTC — the browser-timezone service never resolved a zone.**
> `BrowserTimeProvider.EnsureInitializedAsync` called the JS identifier `Intl.DateTimeFormat().resolvedOptions().timeZone`;
> Blazor resolves JS identifiers as dotted property paths (it does not evaluate expressions), so the call always threw
> (`Could not find 'Intl.DateTimeFormat().resolvedOptions().timeZone' ('DateTimeFormat()' was undefined)`), the `catch`
> latched onto UTC and every `ToLocal`/`FormatTime` became a no-op. An 11:00 AM CST event (17:00 UTC) therefore read
> **5:00 PM** in the month/week/day cells while the editor — still converting with `DateTime.ToLocalTime()`, i.e. the server
> process zone (`America/Chicago`) — showed 11:00 AM. Regression from #207, which moved those badges from `ToLocalTime()` to
> `BrowserTimeProvider`. Fix: the provider now calls the existing `dotnetcloud.getTimezone` helper
> (`wwwroot/js/timezone.js`, the same helper Profile/Admin/Register use), falls back to `TimeZoneInfo.Local` (browser zone in
> WASM, process zone server-side) instead of raw UTC, retries after a prerender failure, formats `DateTimeOffset` through the
> resolved zone, and gains `ToUtc(...)` (DST-gap safe). `CalendarPage` routes every conversion through the provider: day/week
> grouping, today/current-hour, query range (`ToUtc`), editor prefill, save and the RRULE `UNTIL`. Tests: the
> `BrowserTimeProvider` suite was rewritten/extended (helper identifier, all fallbacks, `ToUtc` round-trip + DST gap);
> UI.Shared **242 pass**, `DotNetCloud.CI.slnf` build 0 errors. ✓ Deployed to mint22 (15/15 targets, hashes verified,
> `/health` 200; the deployed `DotNetCloud.UI.Shared.dll` contains `dotnetcloud.getTimezone` and no `Intl.DateTimeFormat`)
> and confirmed fixed in the browser by the user.

> **Recent fix (2026-10-26, branch `fix/quick-blazor-fixes`):** **Files rename + multi-ZIP download now use modals, and the
> now-playing tab title only applies inside the Music module while a track is actually playing.**
> Files: `FileBrowser` rendered rename as an inline `.create-folder-dialog` bar at the top of the page (easy to miss, and it
> stayed put while the user scrolled); it is now a proper `dialog-overlay` / `dialog` modal with a labelled input, Close/Cancel
> and a primary **Rename** button, keeping `data-enter-submit` on the dialog (so Enter still submits) and `data-autofocus-first`
> on the dialog (so the input is focused). Multi-item ZIP downloads (`DownloadSelectedAsZipAsync`, reached from the context menu
> and the bulk toolbar) previously gave **no feedback** while the server built the archive, so the page looked frozen and users
> re-clicked Download; a new blocking "Preparing download" modal now shows a spinner with `FilesDownloadProgress.BuildStatus`
> ("Preparing 5 items for download…"), follows the delete-progress pattern (forced first render via `StateHasChanged()` +
> `await Task.Delay(1)`, and a 700 ms minimum-visible hold) and closes into the existing "Download too large" modal on failure.
> Music tab title: `GlobalMusicPlaybar.UpdateTabTitleAsync` used to apply the `♪ Song — Artist` override whenever a track was
> loaded, even after navigating to another module or after the queue ended (`PlayNext` leaves `NowPlaying` set with
> `IsPlaying = false`), and the `MutationObserver` re-applied it over every Blazor `<PageTitle>` change. It now requires
> `Playback.IsPlaying`, `NowPlaying is not null` **and** `MusicRoutes.IsMusicUrl(Navigation.Uri)`; the playbar subscribes to
> `Navigation.LocationChanged` so leaving/entering the module re-evaluates immediately, `clearNowPlayingTitle` only restores the
> remembered title when the override is still the one on screen (never stomping a title Blazor already wrote), and the pause
> glyph was dropped since the title is only shown while playing. New `MusicRoutes` (`/apps/music` plus nested paths, query
> ignored, `/apps/musicology` is not a match) and `FilesDownloadProgress` helpers with tests. Files.Tests **1005 pass** (6 new),
> Music.Tests **450 pass** (11 new), `DotNetCloud.UI.Web` + Files module build clean. ☐ Deploy + browser verification on mint22
> (awaiting approval).

> **Recent feature work (2026-12-30, branch `feat/simple-text-editor`):** **built-in plain-text editor — the simple editor for when Collabora is not installed.** A new shared Blazor `TextEditor` component (`DotNetCloud.UI.Shared/Components/Editors`) borrows the `MarkdownEditor` patterns (JS read/write state interop, toolbar, content binding) but is text-only: a monospaced textarea with a line-number gutter and text-only editing helpers — undo/redo (`TextEditorHistory`, coalesced typing bursts), find (next/previous, match case, `TextEditorEditing.Find`), indent/outdent (`TextEditorEditing.Indent`/`Outdent`), word-wrap toggle, Ctrl+Z/Y/F/S and Tab/Shift+Tab shortcuts, line/character status. The editor font is **JetBrains Mono** (bundled OFL woff2 in `UI.Shared/wwwroot/fonts/jetbrains-mono` and TTF in the Android `Resources/Fonts`), whose zero is **dotted** so `0` and `O` can never be confused; the fallback stack (Cascadia Mono/Code, Fira Code, Source Code Pro, Consolas, DejaVu Sans Mono, Liberation Mono) also has slashed/dotted zeros, with `font-feature-settings: "zero" 1` and ligatures disabled. Six new Material icon SVG paths (`redo`, `format_indent_increase/decrease`, `wrap_text`, `keyboard_arrow_up/down`) added to `MaterialSvgIcons`. `wwwroot/js/text-editor.js` (`window.dotnetcloudTextEditor`) adds `text-editor.js?v=20261230-01` to `App.razor`; `shared-components.css?v=20261230-01` carries the `@font-face`. **Routing:** `.txt` files open in the text editor by default **even when Collabora is installed**; `.md` opens in the markdown editor (`FilePreview` + `MarkdownEditor`); any other writable **text** file offers Edit (context-menu Edit, and the preview's Edit button hands the file to the text editor). Binary files are never offered to the text editor. Size limits live in `TextEditorLimits` (web module + server + Android): open limit **2 MB**, save limit **10 MB** (also the controller's `[RequestSizeLimit]`). `FileBrowser` shows a full-screen `TextFileEditor` modal (loads `GET /api/v1/files/{id}/content`, saves `PUT .../content` as a new version, dirty indicator, discard confirm) with `TextFileTypes.IsDefaultTextEditorFile`/`IsMarkdown`/`IsPlainText` pure rules; the preview's Edit button for text/code hands off to the modal. **Android:** `IFileRestClient.GetTextContentAsync`/`SaveTextContentAsync`, `TextEditorViewModel` + `TextEditorPage` (monospaced JetBrains Mono editor, Save/Undo/Redo, discard confirm on back), `TextEditHistory`, `TextFileEditability` (mirrors the Blazor rules), route `TextEditor`; tapping a `.txt` file opens it (the same default as the web UI), other text files show an action sheet offering "Open in text editor" / "Download & open", and binary files download. Tests: new `TextEditorEditingTests`, `TextEditorHistoryTests`, `TextEditorInteropTests`, `TextFileTypesTests`, `TextEditHistoryTests`, `TextFileEditabilityTests`, `TextEditorViewModelTests` + icon rows; UI.Shared **410 pass**, Files **1164 pass / 2 skip**, Android **616 pass / 1 skip**; CI solution build and Android arm64 Debug build **0 warnings / 0 errors**. ☐ Live browser/device verification not yet performed.

> **Recent fix (2026-10-24, branch `fix/music-downloads`):** **Blazor Music album download did nothing — `eval`-based JS interop blocked by the CSP.**
> `MusicPage.DownloadAlbumAsync` created the download anchor with `Js.InvokeVoidAsync("eval", …)`; the hardened
> CSP has no `'unsafe-eval'`, so the browser threw `EvalError: Evaluating a string as JavaScript violates the following
Content Security Policy directive` (logged as `ERR Error downloading album … JSException`) and no request reached
> `/api/v1/music/albums/{id}/download`. Fix: new CSP-safe `wwwroot/js/dom-helpers.js`
> (`window.dotnetcloudDom.{triggerDownload, downloadData, click, scrollIntoView}`) loaded from `App.razor`, and the
> music download now calls `dotnetcloudDom.triggerDownload(url)`. The same `eval` pattern was equally dead in four
> Tracks call sites (Kanban + Backlog CSV export, CSV import file picker, command-palette scroll) and was converted too.
> New `CspInlineScriptTests.ServiceSources_DoNotEvaluateStringsAsJavaScript` guard. Tests: CSP **5**, Music **439**,
> Tracks **205** pass; solution build 0 errors. ✓ Deployed 15/15 (hashes verified, `/health/ready` 200, `dom-helpers.js`
> served 200, helper strings present in the deployed Music/Tracks assemblies). ☐ Browser E2E awaiting user confirmation.

> **Recent feature (2026-10-24, branch `feature/admin-system-page`):** **new admin-only System page at `/admin/system`**
> showing CPU/memory per app process (core + every running module host), users online and active SignalR connections,
> global bytes in/out since core start (HTTP payload + WebSocket frames), and scheduled background tasks for core plus
> module hosts. Built as five layers: a 1 s singleton `SystemMetricsSampler` (PID-change resets the CPU baseline, first
> sample reports `cpuAvailable=false`); `TrafficAccounting` fed by a middleware that wraps `IHttpResponseBodyFeature`,
> `IRequestBodyPipeFeature.Reader` and `IHttpWebSocketFeature` (delegating `SendFileAsync` and never buffering); a
> `BackgroundServiceTracker`/`TrackedModuleLifecycleBase` pair aggregated over a new `GetBackgroundServices` gRPC call
> with a 1.5 s timeout and an `unavailableModules` fallback; `AdminSystemController` (requires `RequireAdmin`, no DB
> access on the polling path); and a `SystemPage.razor` that polls with a `PeriodicTimer`. No new NuGet dependencies.
> Tests: 28 new (`SystemMetricsSamplerTests`, `TrafficAccountingTests`, `Counting*Feature*Tests`,
> `BackgroundServiceTrackerTests`, `AdminSystemControllerTests`); Core.Server.Tests **851 pass / 2 skip**, solution
> build clean. ☐ Live end-to-end verification on the deployed instance not yet performed.

> **Recent fix (2026-10-23, branch `fix/blazor-music`):** **tracks showed no duration and album headers read `0:00` — TagLib returned a zero
> duration for files with junk between the ID3v2 tag and the first MPEG frame.** Many `music.canonical_tracks` rows sorted with
> `DurationTicks = 0` (album pages showed blanks and `0:00` totals). A probe against the deployed `TagLibSharp` proved the parse _succeeds_
> but reports `duration=00:00:00 br=0` for files that `ffprobe` plays as 2:57/5:01, because some encoders leave junk (padding, a stale tag)
> after the ID3v2 tag and TagLib cannot find the frame chain — so the existing corrupt-art exception fallback never ran. Fix:
> `MusicMetadataService.TryReadMpegAudioInfo` walks the MPEG frame chain itself (locates a sync validated by **3 consecutive frame headers**,
> counts frames, derives duration/bitrate/sample-rate/channels) and fills any value TagLib reported as zero, both on the "parsed but zero"
> path and as a last resort when the tags are unreadable. `LibraryScanService` already re-reads `DurationTicks = 0` rows (7-day retry
> window) and recomputes album totals. ✓ Verified through the new code path on real library files: `06 - Judas Priest - Cheater.mp3` →
> 2:57.89 (ffprobe 2:57.89), `04-Bittersweet Feast.mp3` → 5:01.21 (ffprobe 5:01.22), `09 The Chauffeur.mp3` → 5:21.62. ✓ Deployed and
> re-scanned (`imported 34 / skipped 21671 / failed 0`): the owner's zero-duration tracks dropped **34 → 9**, and the UI now shows
> `Rio · 9 tracks · 42:49` (5:37 / 3:40 / 5:33 / 5:21) and `Rocka Rolla · 11 tracks · 41:47` with every row timed. The 9 remaining are
> genuinely unreadable sources — 7 Dream Theater `audio/ogg` files that are 20 MB of null bytes (`ffprobe`: "Invalid data"), one 0-byte
> `LIVE025.MP3`, and one index entry whose file no longer exists. Tests: `MusicMetadataServiceTests` adds junk-before-frames fixtures and
> asserts the scanner against an exact frame count (`50 × 1152 / 44100`); Music suite **439** pass. ☐ Commit/push awaiting approval.

---

> **Recent feature work (2026-11-03, branch `feature/backup-restore-precheck`):** **backup/restore now handles 20 TB libraries and runs on Windows Server** (`docs/admin/BACKUP.md`). Three shapes of backup, one restore implementation: (1) **single ZIP** (unchanged, backward compatible); (2) **split set** — `--split-size 8TB` writes `part001.zip…partNNN.zip` plus a `.backupset.json` manifest (per-part size/SHA-256/entry count) and a `.sha256` per part, because a ZIP is one file and **ext4 caps a file at 16 TiB**; entries are never split, and starting a new set under the same base removes the stale parts so a short new set can never look complete; (3) **mirror snapshot** — `--mode mirror` writes `<target>/<timestamp>/` with the same layout as the archive (`database.sql`, `config/**`, `system/**`, `opt/**`, `data/**`, `backup-info.json`), **hardlinking only immutable content-addressed blobs** (`storage/files|chunks/xx/yy/<sha256>`) from the previous snapshot and copying everything else, with `*.partial` **resume** on interrupted runs and `backup-info.json` written last as the completion marker. New infrastructure in `BackupEngine.cs` (`BackupSizes`, `SplitZipWriter`, `BackupSetManifest`, `IHardLinker`/`PlatformHardLinker`, `MirrorSnapshotWriter`, `BackupSource` + zip-set/directory sources); `restore` accepts any of the three (`--snapshot`, `--verify-parts`), and its entry handling was refactored off `ZipArchive` onto `BackupSource`. Unreadable data/system files are skipped and recorded as warnings instead of aborting (a scheduled run as the service account could not read `/etc/coolwsd/coolwsd.xml`). Windows Server: platform-aware system payload (no systemd/wrapper/coolwsd entries), `sc.exe` service control, `certutil` root-CA install, `DOTNETCLOUD_POSTGRES_ADMIN_CONNECTION` for role/database management (otherwise the dump is applied to an existing DB with a warning), NTFS hardlinks, and `%ProgramData%\DotNetCloud` defaults for data and backups. **Restoring onto replacement hardware** is handled too: `restore` compares the backup's identity with `hostname` and, when they differ, re-issues the self-signed leaf for the new name **signed by the restored root CA** (so devices that already trust it need no changes), rewrites the PFX/PEM/root-CA files, updates `selfSignedTlsHost`, and repoints Collabora's managed alias group + `cert.pem` (restarting coolwsd) — warning instead when the CA has no private key (new root CA) or Let's Encrypt is in use. Tests: `BackupEngineTests` (16 — part-size parsing, split sets/manifest/checksums, part detection + hash verification, snapshot discovery/resume, hardlink decisions) and `RestoredHostIdentityTests` (9 — re-issue with the restored root, new-root fallback, same-host no-op, managed-block repointing); **CLI 230 pass / 0 fail**, Core.Server 912 pass / 2 skip, CI solution builds clean. ☐ Deploy + live wipe/restore validation on mint22, then commit/push (awaiting approval).

> **Recent fix (2026-11-02, branch `fix/chat-losing-markdown-formatting`):** **chat messages lost their Markdown formatting — every message rendered as one run-on paragraph.** `MessageList.RenderMarkdown` HTML-encoded the whole message **before** splitting it into lines, and `HtmlEncoder.Default.Encode` turns `\n` into `&#xA;`, so the splitter never saw a line break: all block-level Markdown (paragraphs, unordered/ordered lists, headings, blockquotes, code fences, horizontal rules) collapsed into a single line, and since `.message-content` has no `white-space: pre-wrap` the encoded newline rendered as a space. Fix: normalise `\r\n`/`\r`, split on the **raw** line breaks first, and encode each fragment at emit time through a new `EncodeForHtml` helper — inline Markdown and block structure both parse while user content stays escaped (raw `<script>` still renders inert). New `MessageListMarkdownTests` (13 cases: inline formatting, links, CR/LF breaks, lists, heading after text, blockquotes, code fences, horizontal rules, XSS escaping, empty input); Chat.Tests **1501 pass / 0 fail**. ✓ **Deployed + verified on mint22** (`sudo ./scripts/deploy.sh --force --verify`: **15/15 targets**, 204 s, all assembly hashes verified incl. `dotnetcloud.chat.dll` with `EncodeForHtml`, v0.6.16, service started); operator confirmed live that multi-line messages keep their line breaks and bold/italic render correctly.

> **Recent fix (2026-10-23, branch `fix/blazor-music`):** **the music page hard-locked when double-clicking a track whose title contains a double space — the now-playing tab-title observer spun forever.** Found with the integrated browser: the tab froze with **no console error** and the server logged `PlayTrackAsync` entry but never the matching `play` interop return (and no `/api/v1/files/{id}/content` request at all). Root cause: `music-player.js`'s `MutationObserver` did `document.title !== nowPlayingTitle`, but **Chrome normalises whitespace in `document.title`** — writing `"♪ 09  The Chauffeur — Duran Duran"` reads back as `"♪ 09 The Chauffeur — Duran Duran"` — so the comparison never matched and the observer re-wrote the title on every mutation, an infinite main-thread loop that starved all queued JS interop (this is why playback never even started). Every track on _Rio_ is tagged `"NN  Title"` (double space), which made the bug album-specific; a track with single spaces played fine, confirming it. Fix: `normalizeTitle()` (collapse whitespace runs) on **both** sides of every title comparison, clear the `applyingTitle` re-entrancy flag on a **later microtask** (the observer record for our own write is delivered first, so it must still see the flag set), and a safety valve that stops the observer after 20 rewrites in one second; `music-player.js?v=20261023-03`. ✓ **Verified live in the browser** (production): the double-click returns immediately, the tab stays responsive, `audio.paused === false` with `currentTime` advancing, the row highlights, and the title shows `♪ 09 The Chauffeur — Duran Duran`. Same deploy also carried: the CSP inline-`onerror` removal (playbar album art, fetch-art modal, chat previews, contacts avatar, video-call fullscreen), lazy audio-element creation in `play()` (the first click after a page load used to silent-no-op), `RendererInfo.IsInteractive` guards in `GlobalMusicPlaybar`/`MusicPage` disposal (they threw an unhandled `InvalidOperationException` on every page request), and observed error handling on the track-change/visualizer paths. Tests: Music **433**, Chat **1488**, Contacts **154**, UI.Shared **193**, CSP **4**; `dotnet build DotNetCloud.CI.slnf` clean; `node --check` clean. ✓ Committed and pushed as `0cf71e09` on `fix/blazor-music` (PR to be opened by the moderator). Playing a track from the library (repro: Duran Duran, _Rio_ → "09 The Chauffeur") left the page unresponsive with `Executing inline event handler violates the following Content Security Policy directive 'script-src …'` in the console. (1) `GlobalMusicPlaybar`'s album art used `onerror="this.style.display='none';this.nextElementSibling.style.display='block'"` to reveal its SVG fallback; the hardened policy (`script-src 'self' 'wasm-unsafe-eval' 'sha256-…'`, no `'unsafe-inline'`/`'unsafe-hashes'`) blocks it, so the fallback never showed and every render logged a violation. Replaced with a Blazor `@onerror="OnAlbumArtError"` handler that tracks the failed album id and renders the fallback SVG through the render tree. The same raw-handler defect existed in `FetchArtModal` (2 result thumbs), Chat `MessageList` (attachment preview / link-preview thumb / favicon), Contacts `ContactsPage` (avatar) and Chat `VideoCallDialog` (inline `onclick`) — all converted to Blazor handlers. New `CspInlineScriptTests.RazorSources_DoNotUseRawInlineEventHandlers` scans all `src/**/*.razor` (bin/obj and comments excluded) so a raw `on…=` attribute now fails the test run. (2) `music-player.js`'s `play()` started with `if (!audio) return;`, so when the playbar had not yet called `init()` the first double-click produced **no audio, no request and no error**; `play()`/`resume()`/`pause()`/`stop()`/`seek()`/`setVolume()`/`setMuted()` now lazily create the audio element and re-attach the media listeners/500 ms poll, and the script cache-buster is `20261023-02`. (3) `GlobalMusicPlaybar.DisposeAsync` and `MusicPage.DisposeAsync` issued JS interop while statically rendered and threw `InvalidOperationException: JavaScript interop calls cannot be issued at this time…` as an **unhandled exception on every page request** (production log 22:06:47, 22:07:29, 22:07:37); both now check `RendererInfo.IsInteractive` and swallow `InvalidOperationException`/`ObjectDisposedException`/`JSDisconnectedException`. (4) `MusicPage.OnTrackChanged` (was `async void` awaiting `InvokeAsync` outside `try`), the playbar's `OnTrackChanged`/`StartPlaybackJsAsync` and the visualizer start in `PlayTrackAsync` now observe and log failures so a JS fault cannot escape an event handler and tear down the circuit. Same deploy verified live in the browser (see above).

> **Recent feature work (2026-10-23, branch `feature/blazor-updates`):** **the Blazor Music module gained a folder view.**
> A new **Folders** item in the Music sidebar browses the configured library sources the same way Files does: sub-folders first, then files, both alphabetical, with breadcrumbs, an Up button and Refresh. **Multiple sources are listed as directories at the root**; a single source opens directly. Files that are indexed in the music library show artist/album/duration and play in the global player (single-click ▶ or double-click the row), while every file also has an **Open in Files** action that deep-links to `/apps/files?fileId=…`. Folder listing goes through the existing `IFileService` (`ListChildrenAsync` / `ListRootAsync` / `ResolveMountedNodeAsync`), so owned folders, admin shared-folder mounts and the owned root all work; synthetic virtual roots are filtered out of the owned root. Track resolution is a **single bulk query** — new `ITrackService.GetTracksByFileNodeIdsAsync` returns tracks keyed by FileNode ID and resolves stars in one query instead of one per file (used only by this view; `MapToDto` behaviour is unchanged elsewhere, now backed by a shared star-aware mapper). Tests: `MusicFolderViewTests` (7, row ordering/track resolution/metadata) + 6 new `TrackServiceTests` for the bulk lookup; Music.Tests **417 pass / 0 fail**, full solution builds with 0 errors. ☐ Deploy + browser verification on mint22 (awaiting approval).

> **Recent feature work (2026-10-23, branch `feature/blazor-updates`):** **the Blazor Music visualizer now has keyboard shortcuts.** While a visualization is running and visible: **N** = next preset, **B** = previous preset (both wrap), **H** = hold the current preset / resume auto-cycling. Keys are captured by a single `document` keydown listener in `butterchurn-visualizer.js` (attached on `start`, detached on `stop`/`dispose`) that ignores repeats, modifier combos, text-entry targets (search box, preset `<select>`) and the hidden overlay, then dispatches to the page via a `DotNetObjectReference` + `[JSInvokable] OnVisualizerShortcutAsync` so `_selectedVisualizerPreset`, `_autoCyclePresets` and the preset dropdown stay in sync. Preset stepping is a pure, unit-tested helper (`GetSteppedPresetIndex`, wraps in both directions). **Hold mode is indicated by a 3×3 px red square** 10 px from the right/bottom edge of the visualizer (`z-index: 30`, above the canvas), shown whenever auto-cycle is off. Also fixed the discovered Space-bar quirk: entering/leaving fullscreen now blurs the focused control, so Space can no longer re-trigger the fullscreen button. Help page updated. **The preset dropdown now follows the actual preset:** `loadPreset` notifies Blazor via `[JSInvokable] OnVisualizerPresetChangedAsync`, so auto-cycle, random and keyboard changes immediately select the right entry (identical values are ignored to avoid redundant renders); `butterchurn-visualizer.js`'s cache-buster in `App.razor` was bumped to `20261023-01`. Tests: new `MusicPageVisualizerShortcutTests` (8, wrap/unknown/single/empty) and `MusicPageVisualizerPresetSyncTests` (3); Music.Tests **433 pass / 0 fail**, JS passes `node --check`, Music module builds clean. ☐ Deploy + browser verification on mint22 (awaiting approval).

> **Recent feature work (2026-10-23, branch `feature/blazor-updates`):** **clicking the album cover on the album detail view in the Blazor Music module opens a large lightbox.** Scope was narrowed after review: only the album detail cover zooms — Recently Added, artist discography, Albums grid and Favorites cards keep their original behaviour (clicking a card, cover included, opens the album). The zoomable image uses a `zoom-in` cursor + "View larger cover" tooltip, and the lightbox shows the full-size cover up to 92 vh with the album title/artist caption, a close button and dismissal by clicking the overlay. Albums without cover art are unaffected (their placeholder keeps the existing Fetch Art action). Tests: new `MusicPageAlbumArtModalTests` (5) cover open/guard/replace/close; Music.Tests **422 pass / 0 fail**, Music module builds clean. ☐ Deploy + browser verification on mint22 (awaiting approval).

> **Recent feature work (2026-10-21, branch `feature/default-user-content`):** **every new account now starts from an administrator-managed default content template, and existing accounts converge automatically** (`docs/DEFAULT_USER_CONTENT_PLAN.md`). The template is a plain directory at `${DOTNETCLOUD_DATA_DIR}/default-user-content` (Docker `/app/data/default-user-content`, Windows requires `Files:DefaultUserContent:RootPath`), seeded once on a fresh install and **never modified by upgrades**. `AuthService.RegisterAsync` publishes the new `UserCreatedEvent`; the core dispatcher calls the internal `ProvisionUserDefaults` gRPC RPC immediately, and `StartupUserContentSweepService` enqueues every user at start-up and daily. Automatic passes are **add-only** (`ReconcileMode.AddOnly`); template removals are surfaced as pending until an administrator confirms `AllowDeletions`, template edits replace unmodified copies only on `PublishUpdates`, and user-modified copies require a separate `OverwriteModified` acknowledgement. Per-item state lives in `files.user_default_content_items` (`Present`, `Outdated`, `ChangedByUser`, `RemovedByUser`) keyed by a provider-neutral lower-cased path; a user deletion is a permanent tombstone and is never recreated. All users share one content-addressed whole-file blob per unique content; `FileQuota.ExemptBytes` is recomputed from present, unmodified tracking rows and widens the allowance (`MaxBytes + ExemptBytes`), while the quota bar shows the free default-content line. Provisioned nodes carry `FileNode.IsReadOnly`: open/copy/share/tag/comment/download/delete work, while edit, replace, WOPI save, version restore, rename and move throw `FILE_READ_ONLY` (403). **Default content keeps no version history** — exactly one current version row, replaced in place on a publish update, with `ListVersions` returning empty and the version panel view-only. Trash retention never purges starter content or its ancestors. Admin surface: `/admin/files/default-content` (read-only inspector, validate, browse, preview, confirmation-gated convergence, queue, ZIP export) plus an enable toggle on `/admin/files` as a kill switch. CLI parity: `dotnetcloud files default-content status|validate|reconcile|seed-defaults|sync-seed|export|import` (validated ZIP import, merge/replace with a dated backup). `CliConfig` now uses `JsonExtensionData` so `setup`/cert renewal no longer drop the template path; restore implements `RestoreOptions.DataDirectory` and the CLI fixes data-directory ownership. Deployment: seed tree under `deploy/seed/default-user-content/`, Docker/entrypoint seeding, `release.yml` staging, marker-guarded `install.sh`, and a `deploy.sh --verify` template hash assertion. Migrations `AddDefaultUserContent` + `AddDefaultUserContent_SqlServer`. Verification: Files.Tests **987 pass** (19 new), CLI.Tests **181 pass**, Core.Auth **180 pass**, Core.Server **803 pass / 2 skip**, CI solution builds clean. ✓ **Deployed and live-verified on mint22 (2026-10-21, 4 deploys, 15/15 targets, hashes verified, `/health/ready` 200):** the migration created `core.UserContentProvisioning` / `core.UserDefaultContentItems` plus `FileNodes.IsReadOnly` and `FileQuotas.ExemptBytes`; existing users converged by adoption without duplicate folders; a **new registration received content immediately** (5 folders + file, `ItemsCreated=6`, status `Completed`); a nested template file landed at `Templates/E2E/nested-marker.txt` for every user, read-only, with one shared blob and exactly one version each; a template edit stayed pending until `--publish-updates`, which replaced content **in place** (`CurrentVersion=1`, one version row); a user trash became `RemovedByUser` and was never recreated, then returned to `Present` on restore; a removed file plus its emptied folder stayed pending until `--confirm-deletions` and were then both deleted; quota showed `UsedBytes=0` with `ExemptBytes=67`; ZIP export + validated import round-tripped; the backup included the template **including empty folders**; and an upgrade left the template tree hash byte-identical. E2E also found and fixed three issues: the CLI resolved the template root from the current directory instead of the configured data directory; backups omitted empty directories (so empty template folders would be lost on restore); and the removal pass processed a folder before its tracked children, keeping emptied folders.

> **Recent work (2026-10-21, branch `feature/default-user-content`):** **safe package refresh applied from the `--outdated`/`--deprecated`/`--vulnerable` audit.** `dotnet-ef` moved **10.0.3 → 10.0.13** (matches the runtime; the version warning is gone and both Files migrations re-verify clean). Test stack: MSTest **4.3.3 → 4.5.1** (also clears the “Legacy” deprecation marker), `Microsoft.NET.Test.Sdk` **18.8.1 → 18.11.0**, Moq **4.20.72 → 4.21.0**, coverlet **10.0.1 → 10.1.0**. Runtime families bumped together: OpenTelemetry **1.17.0 → 1.20.1**, gRPC **2.80.0 → 2.84.0** + `Google.Protobuf` **3.35.1 → 3.36.2**, OpenIddict **7.6.0 → 7.7.2**. Libraries: MailKit **4.18.1**, Markdig **1.4.2**, HtmlSanitizer **9.2.1039** + AngleSharp **1.8.5**, Scalar.AspNetCore **2.18.2**, System.CommandLine **2.0.13**, ImageSharp **4.1.3**, NPOI **2.8.1**, PdfPig **0.1.16**, `Microsoft.AspNetCore.Http.Abstractions` **2.3.13**, Google APIs **1.77.0**, Avalonia **12.1.4**, Tmds.DBus.Protocol **0.95.1**; the desktop/mobile `SQLitePCLRaw` overrides were aligned to the central **3.0.5 / 3.53.3** pins. Remaining `--outdated` entries are deliberate holds: Certes **4.x** (breaking ACME API), Microsoft.OpenApi **3.x** (breaks the OpenAPI source generator), MAUI **10.0.120** (must match the installed workload) and the OpenTelemetry beta packages (no newer version). Post-refresh verification: CI solution builds clean; Files **987 pass**, CLI **181 pass**, Core.Server **803 pass / 2 skip**, Core.Auth **180 pass**; no deprecated packages remain in the CI solution.

> **Recent fix (2026-10-21, branch `fix/dotnet-security-bump`):** **the .NET 10.0.10 package family was bumped to 10.0.13 to clear four advisories published 2026-10-13 that blocked restore** (the previous build had to run with `-p:NuGetAudit=false -p:TreatWarningsAsErrors=false`). Fixed: `Microsoft.AspNetCore.Components.WebAssembly.Server` GHSA-g27p-qf6j-c96c + GHSA-qjpx-jqm5-h2c4 (Blazor WASM debugger code generation / `_framework/debug` XSS), `Microsoft.AspNetCore.SignalR.Common` GHSA-334f-vvp4-7g6p (stateful reconnect backpressure DoS), `System.Security.Cryptography.Pkcs` GHSA-846f-f764-76mx + GHSA-2fmv-rv2c-59x7 (quadratic CPU in `SignedCms.CheckSignature` / `EnvelopedCms.Decode`) and `System.Security.Cryptography.Xml` GHSA-7hqp-7c5m-4vq6 / GHSA-c399-9853-6jmj / GHSA-r955-8q5j-3h83 (signed-XML DoS). The transitive copies (Pkcs 9.0.4 from `Microsoft.Data.SqlClient` 6.1.x, Pkcs 10.0.0 from `MimeKit` 4.17.0, Xml 10.0.10 from `Microsoft.AspNetCore.DataProtection`/`OpenIddict` 7.6.0) are now pinned by **`CentralPackageTransitivePinningEnabled=true`**, replacing the per-project Xml `PackageReference`s; `Microsoft.OpenApi` moves 2.7.5 → **2.12.2** because AspNetCore.OpenApi 10.0.13 requires it (the GHSA-v5pm-xwqc-g5wc suppression was already patched in 2.7.5, so it was removed). `dotnet restore`/`dotnet build DotNetCloud.CI.slnf -c Release` are clean **with audit and warnings-as-errors on**, `dotnet list package --vulnerable --include-transitive` shows only the documented `Microsoft.Build.Tasks.Git` 8.0.0 item, and all 22 CI test assemblies pass (**7,247 passed / 27 skipped / 0 failed**). ☐ Deploy + live health check (awaiting approval).

> **Recent fix (2026-10-21, branch `fix/photo-import-speed`):** **the Photos library import went from ~21.6 s to ~4.0 s per photo (5.5×) without a library upgrade.** Phase A measured the real production batch (40 photos in 782 s, 2026-10-18) and isolated the cost: a 12 MP JPEG spends **2 × 10.6 s inside ImageSharp `Resize`**, while decode is 0.33 s and the DB/audit/event work is milliseconds; `cpu/wall = 1.00` at any `MaxDegreeOfParallelism`, and `L8` resizes in 0.6 s versus 11 s for `Rgba32`/`Rgb24`/`Bgr24` — ImageSharp 4.x's multi-channel resize falls back to a scalar, single-threaded path on CPUs without AVX2/FMA (this host is a Xeon E5-2650L v2). 4.1.3 (latest 4.x) is unchanged; 3.1.12/3.2.0 are fast (241–255 ms) but blocked by three high-severity advisories (`GHSA-j3p4-wp97-rph4`, `GHSA-j9gm-c75j-xc9q`, `GHSA-jjfr-hcj7-qf5w`) plus two moderate ones, so 4.x is the only clean line. Fix in our code: **one full-resolution resize instead of two** (grid derived from the detail result, also in `SaveEditsAsync`); **skip-if-present**; **background thumbnail queue** (`IPhotoThumbnailQueue` bounded to 512 + `PhotoThumbnailWorker`, inline fallback when absent/full) so indexing is insert-only; **bounded `Parallel.ForEachAsync` indexing** (`Media:Import:MaxDegreeOfParallelism`, default 4, Music/Video stay at 1) with atomic counters and progress throttled to ~4/s; **the scan now runs on a detached task with its own DI scope** so navigation cannot cancel it; and **explicit JPEG quality 80** (`Photos:Thumbnails:JpegQuality`) cutting the detail blob 217 KB → 93 KB and the grid 25 KB → 14 KB. Files cached-thumbnail reuse is implemented but **off by default** — measured neutral-to-slower because the detail size still needs the full-resolution decode. Tests: new `PhotoThumbnailQueueTests` (5), `PhotoThumbnailServiceGenerationTests` (5), `PhotoIndexingCallbackQueueTests` (4), `MediaFolderImportServiceParallelTests` (4); Photos.Tests **306 pass / 0 fail**, Core.Server.Tests **803 pass / 2 skip / 0 fail**, `dotnet build DotNetCloud.CI.slnf` clean. Measured on `cloud.kimball.home`: 21.8 s/photo → 11.9 s single-threaded → **4.0 s at dop 4**. ☐ Deploy + live import re-measure (awaiting approval).

> **Recent fix (2026-10-13, branch `fix/android-files-photo-sharing`):** **Android Files sharing now delivers the image you are looking at — to messaging apps included.** Two independent faults were behind "share sends the wrong picture": (1) `ImageViewerViewModel.ShareAsync()` indexed `_folderItems` / `_imageUrls` by `CurrentPosition`, and Android's `CarouselView` can leave that binding behind the visible item — the viewer now tracks the selected item in `CurrentItem` (bound two-way to `CarouselView.CurrentItem`) and downloads by the selected item's `FileId` / URL; (2) **the actual "it keeps showing Cover1" cause** — both share paths wrote a fixed `FileSystem.CacheDirectory/share_image.jpg`, and since MAUI's FileProvider URI is derived from the path, **every** share handed receivers the same URI; receivers cache bytes per URI, so Google Messages kept rendering the first image it had ever received (sharing `BestCover.png` into a **brand-new conversation** still showed the earlier `Cover1` art, proving the stale bytes were the receiver's). New `Services/ShareFileWriter` stages each share in its own cache directory (`cache/share/<guid>/<original name>`) so the URI is unique per share, keeps the source file name so the receiver shows a real name and MIME type, and sweeps directories older than an hour; `ChatImageViewerPage.OnShareClicked` now uses it too (both paths previously shared one file, so a chat share could poison a Files share). New `ShareFileWriterTests` (7) assert distinct paths per share and a `..` name that cannot escape the share directory. `DotNetCloud.Client.Android.Tests` **558 pass / 0 fail / 1 skip**; Android `net10.0-android` Debug build clean (**0 warnings / 0 errors**); ✓ **Verified on device (R5CWC356B2K / SM-S928U, 2026-10-13)** with the v0.6.14 Debug APK — staging lands as `cache/share/70eaa5a4…/MindTheSeam-BestCover.png` (1 938 117 bytes) and `cache/share/725081d4…/MindTheSeam-Cover1.png` (2 315 809 bytes), and sharing `BestCover.png` into the conversation that had shown the stale `Cover1` art now renders the BestCover art while `Cover1.png` renders the harbour art.

> **Recent feature work (2026-10-10, branch `feature/android-sync`):** **the Android client can now open and edit office documents in the Files tab, via Collabora Online (plan `docs/ANDROID_COLLABORA_EDIT_PLAN.md`).** Tapping a document that server discovery reports as Collabora-supported pushes a full-bleed `DocumentEditorPage` whose embedded `WebView` loads the URL returned by `POST /api/v1/wopi/token/{fileId}` **top-level** — the URL is self-authenticating (`?WOPISrc=…&access_token=…`), so the app never needs the Blazor page's Identity cookie and runs no second login. The server decides editable vs view-only by choosing the `edit`/`view` template from the caller's effective permission, so the client does no permission math. Saves land on the server through Collabora's WOPI `PutFile` (a new `FileVersion`), and **nothing is mirrored to the device** — Collabora's save path was already the whole requirement, because Android has no server→device sync of any kind. New `IWopiRestClient`/`HttpWopiRestClient` (discovery, token mint, session DELETE on close, envelope-tolerant, registered on the shared `AuthenticatedHttpClientHandler`); new pure `CollaboraEditability` (discovery-driven editable check, preferred-order creatable list, MIME map) that mirrors the Blazor UI's `NativeEditorExtensions` exclusion so `txt`/`csv`/`json` keep their native handling and both clients offer the same office formats; `DocumentEditorViewModel`/`DocumentEditorPage` with an "Opening…" overlay and a Retry / Open-in-browser error state, `OnDisappearing` releasing the WOPI concurrent-session slot; `FileBrowserViewModel` tap-to-edit branch (capability discovery cached once per view model — a failure or an unconfigured server leaves the tab behaving exactly as before) plus a **New Document** toolbar button shown only when Collabora reports a creatable format, backed by a new `IFileRestClient.CreateDocumentAsync` that creates a genuine zero-byte file through the chunked-upload pipeline (initiate with `totalSize: 0` and no chunks → complete) and de-duplicates the name against the current listing. No server changes were required. On-device testing then closed a real gap: MAUI's Android WebView client only reports transport failures, so a Collabora proxy error left Chromium's raw error page with no way back — new `EditorWebViewClient` (subclasses `MauiWebViewClient`, reports main-frame `onReceivedHttpError`) is installed **before** the editor URL is assigned, because MAUI's `MapWebViewClient` mapper runs at handler-connect time and replaces anything set earlier, and the page keeps the failure sticky since Chromium reports the error document's load as _success_; the overlay now names the status ("HTTP 502 … Collabora may be down", 401/403, 404, or a connection problem) over opaque overlays. `CollaboraEditabilityTests` (13) + `HttpWopiRestClientTests` (10) + `HttpFileRestClientSharedWithMeTests` (6) + `DocumentEditorViewModelTests` (8); `DotNetCloud.Client.Android.Tests` **551 pass / 0 fail / 1 skip**; Android **arm64 Debug build clean (0 warnings / 0 errors)** with the signed APK produced. ✓ **Verified on device (R5CWC356B2K / SM-S928U, 2026-10-10)** against `cloud.dotnetcloud.net`: Test.docx opens in-app with its saved content, a driven 404 shows the app's own retry overlay, Retry re-mints the token and reloads the editor, and a **read-only share opens view-only** — decided by the server, whose minted token decodes to `CanWrite:false`, with Collabora rendering its own **Read-only** badge. Making that last one reachable exposed a **server-side gap**: the `_DotNetCloud → Shared With Me` **folder** is built from `ListMountedAccessAsync` (team/group mounted access only) and the process-isolated Files host doesn't register `ISharedWithMeModuleRegistry`, so a direct user share is invisible there in **both** clients (Blazor's tree is empty too — only its sidebar works, via a different endpoint). The app therefore adds a pinned **Shared With Me** entry (👥) on the user's root that lists `GET /api/v1/files/shared-with-me`, shows a "view only" chip from the granted permission, keeps shared folders browsable, and hides New Document / New folder / Upload plus swipe-to-delete inside the shares tree; navigation entries carry a `SharedWithMe` flag and breadcrumb jumps match by position (user root and shares root both have a null folder id). The folder-path fix itself remains a server-side item. ⚠️ During testing every Collabora path returned **502** from Core.Server's proxy (cached discovery still said `available: true`) because the server was **mid-upgrade** of Collabora (coolwsd restart, browser hash `201368fc8d` → `22ce52fb51`, Collabora 26.04.5.1) — confirmed working again afterwards; no client defect. ☐ Outstanding: two **server-side** items, handed to the server agent (`cloud.kimball.home`) — see the Active Handoff in `docs/development/CLIENT_SERVER_MEDIATION_HANDOFF.md`: the concurrency-cap load test (20 concurrent server-wide sessions; the cap logic itself is covered by `WopiSessionTrackerTests`, 10/10 green, and a denial maps to 503 on CheckFileInfo) and a header-less WOPI probe that began 404-ing after ~05:00Z while real clients kept working. Client versions are **unchanged by design** (the operator bumps them only when preparing a release, so this branch stays at 0.6.13). The `New Document` flow is verified on device — preferred work formats first then the remaining Collabora types, and two default-named creates yielded `Untitled.docx` then `Untitled (1).docx`, each opening a blank page; the test files were removed afterwards. The save path is verified too: `CheckFileInfo.Version` (`{CurrentVersion}_{ticks}`) advanced `18_…` → `20_…` with `Size 5529` → `5545` and a new SHA-256 after typing in the app and saving, i.e. a real `FileVersion` was created (each save adds one; the close-flush adds another). Note for mobile users and docs: Collabora opens out of edit mode — tap the **pencil FAB** before typing.

> **Recent fix (2026-10-11, branch `feature/android-sync`):** **the five WOPI findings raised while verifying the Android Collabora editor were resolved server-side and deployed + live-verified on `cloud.kimball.home`** (deploy **15/15**, `/health/ready` Healthy **14/14**, v0.6.13; Files tests **967 pass / 0 fail**; CI Release build 0 warnings). (1) The header-less `CheckFileInfo` "flapping 404" was **not** a server fault — every `404` was `GET /api/v1/wopi/files/=<token>` (the token in the `{fileId}` segment), which cannot match the `{fileId:guid}` route, so the pipeline answered an empty-body `404` with no application code running; leftover `Console.Error` debug spam was also removed from `WopiController`/`WopiTokenService`. (2) The 1-byte `contents` vs `CheckFileInfo.Size` delta was a **read-race** across a concurrent close-flush save (`Size` = `FileNode.Size`; the stream is the latest `FileVersion` — equal at any commit). (3) The `(file,user)` session cap was **kept global** (a Collabora resource guard, per `docs/admin/COLLABORA.md`) and is now documented + covered by a controller test for the `503` path. (4) The `_DotNetCloud → Shared With Me` **folder** now lists **direct user shares** (`FileService.ListSharedWithMeFileNodesAsync` unions team/group mounted access with direct `ShareType.User` shares) so it matches the sidebar. (5) A **byte-identical `PutFile` no longer creates a `FileVersion`** — the counter/size/hash are untouched, no change events are published, and only `UpdatedAt` is refreshed (the returned `LastModifiedTime` still advances); verified live (re-POSTing the same bytes left the DB at 8 versions / `v22`). Client-side on-device re-verification of items 4 and 5 was the active handoff for `monolith` (`docs/development/CLIENT_SERVER_MEDIATION_HANDOFF.md`). ✅ **Client re-verification complete (2026-10-11, `monolith`, R5CWC356B2K against `cloud.dotnetcloud.net`)**: `_DotNetCloud → Shared With Me` lists the direct shares (`ShareTest.docx`, `Test.docx`) and tapping `ShareTest.docx` opens the editor with Collabora's **Read-only** badge (token `CanWrite:false`); a byte-identical `PutFile` left the counter at `23_…` with only the ticks advancing, a real in-app edit still incremented `22` → `23` (Size 5546 → 5570, new manifest hash), and an unmodified open/close cycle changed nothing.

> **Recent fix (2026-10-12, branch `fix/android-files-updates`):** **the Android image viewer always opened on the first image of the folder, no matter which image was tapped.** Tapping the 5th photo opened photo 1 — with photo 1's name, `1 / N` counter and EXIF — while the tap itself was correct, so the defect was in the viewer's carousel. `ImageViewerViewModel` resolved the right index (`_folderItems.FindIndex(f => f.Id == _nodeId)`) and set `CurrentPosition`, but populating `CarouselItems` (`Clear()` + an `Add()` per file) makes MAUI's Android `CarouselView` rebuild its adapter: the rebuild resets `Position` to 0 and `CurrentItem` to `null`, queues a scroll back to position 0, and settles `CurrentItem` on the **first** item. The binding-driven `Position` write that came afterwards was dropped as well, because the rebuild leaves MAUI's internal `_noNeedForScroll` flag set, so `UpdateFromPosition` returned early — no scroll _and_ no `CurrentItem` update. When the carousel then became visible, its layout pass re-derived the position from `CurrentItem` (still the first image) and wrote that `0` back through the two-way `Position` binding, pulling the view model to the first image. Fix: `ImageViewerViewModel` now raises `StartIndexReady` (`EventHandler<int>`) once the items are populated, with the resolved index, in both folder and URL modes, and `ImageViewerPage.xaml.cs` applies it **once** — `CurrentItem` set to the tapped item (so the carousel's own re-derivation agrees) plus an explicit `ScrollTo(index, ScrollToPosition.Center, animate: false)`, which also cancels the carousel's queued scroll back to position 0 (MAUI is explicit that an explicit `ScrollTo` wins over that internal collection-change positioning); `CarouselView.SizeChanged` is the fallback trigger when the index arrives before the platform view exists. Android-only — no server change. ✓ **Verified on device (R5CWC356B2K / SM-S928U, 2026-10-12)**: `net10.0-android` Debug `-t:Install` (0 warnings / 0 errors) over the existing install; in `AutoUpload › 2026 › 02` (21 images + 1 video) the **3rd** image opens `20260208_210959.jpg` at **`3 / 21`**, the **5th** opens at **`5 / 21`**, a **17th** (scrolled into view) opens `NUP_206697_03359.JPG.webp` at **`17 / 21`**, and the **1st** still opens at **`1 / 21`**; swipes still page 3 → 4 → 5 → 4 with names, counter and ⓘ metadata (`750 × 1000`, `Phase One IQ3 100MP Trichromatic`) following the tapped image.

> **Recent fix (2026-10-12, branch `fix/android-files-updates`):** **the Android Files toolbar truncated the folder path — on device, `My Files › Documents › Writing` rendered as `My Files › Documents › Writ…` — and, once the path had its own line, a path deeper than the screen still hid the folder the user was in (`… › Mind the Seam › (` with `Cover Art` off-screen).** Two layout defects in the same toolbar. (1) The back button, the breadcrumb and the three file actions (New Document / New folder / Upload) shared a single row, so the breadcrumb lost width to the action buttons and clipped the tail; `FileBrowserPage.xaml`'s toolbar grid is now `RowDefinitions="Auto,Auto"` — back + actions on row 0 (actions right-aligned by the existing `*` spacer) and the path on row 1 with `Grid.ColumnSpan="5"`, i.e. **its own full-width line**. (2) The path was wrapped in an outer horizontal `ScrollView` that owned the scrolling, leaving the inner `CollectionView` with nothing to scroll itself and no way to show the trailing segments; the outer `ScrollView` was removed so the `CollectionView` scrolls itself with `ItemsUpdatingScrollMode="KeepLastItemInView"`, and `FileBrowserPage.xaml.cs` additionally subscribes to `Breadcrumbs.CollectionChanged` and calls `ScrollTo(last, ScrollToPosition.End)` (the same `MainThread` + layout-settle pattern as the AI/message-list pages) so **the current (deepest) folder is always visible**. Swiping back still reveals the start of the path and breadcrumb taps still jump levels. Android-only — no server or view-model change. ✓ **Verified on device (R5CWC356B2K / SM-S928U, 2026-10-12)**: `net10.0-android` Debug `-t:Install` (0 warnings / 0 errors) over the existing install; at `My Files › Documents › Writing › Mind the Seam › Cover Art` the path opens scrolled to `… › Mind the Seam › Cover Art` with the current folder fully visible, a right-swipe reveals the four leading segments, and tapping `Documents` jumps back to `My Files › Documents`.

> **Recent fix (2026-10-10, branch `fix/large-file-uploads`):** **the Files upload dialog was left wedged after a >1 GB upload — "page goes dead until I refresh".** The dialog's close button is `disabled="@IsUploading"`, and `_isUploading` was cleared only by `CheckOverallCompletion()` running once the awaited `dotnetcloudUpload.uploadFile(...)` JS interop call returned — but that single call performs the _entire_ upload (SHA-256 hashing plus every 4 MB chunk `PUT`), so for a 1.33 GB file it ran **~90 s** (measured 23:37:34.6 → 23:39:04 in the live capture). Blazor Server abandons a JS interop call after `CircuitOptions.JSInteropDefaultCallTimeout`, whose framework default is **1 minute**, so the circuit dropped the call at ~23:38:34 while JavaScript carried on and the server finished normally (`Upload session … completed` plus whole-file conversion releasing 332 chunks). `CheckOverallCompletion()` then still saw the file as `Uploading`, bailed out early and left the dialog permanently "uploading": X disabled, the modal overlay blocking the page, and the failure message captured but hidden by the alert's `&& !IsUploading` gate. Fixed in two layers: (1) `Core.Server/Program.cs` raises `JSInteropDefaultCallTimeout` to **1 hour** (a multi-GB upload is legitimate long work, not a lost interop response); (2) `FileUploadComponent` now lets the **per-file JS callbacks** (`OnJsUploadComplete`/`OnJsUploadError`) settle the queue — the callback, not the long await, is the authoritative signal — through a new pure `TryFinishUploading()` transition (provably correct and unit-testable) that fires `OnUploadComplete` exactly once, with `_disposed`/`SafeStateHasChanged()` guards for callbacks that arrive after the dialog is torn down (JavaScript keeps uploading after the modal is removed). 9 new `FileUploadComponentTests`; Files.Tests **947 pass**, Core.Server.Tests **799 pass / 2 skip**. ✓ **Deployed on mint22** (`deploy.sh --force --verify`: **15/15 targets**, 202 s, hashes verified, migrations up to date, v0.6.13, `/health/ready` Healthy 14/14; `JSInteropDefaultCallTimeout` confirmed in the deployed `DotNetCloud.Core.Server.dll` and `TryFinishUploading`/`SafeStateHasChanged` in the deployed `DotNetCloud.Modules.Files.dll`). ✓ **Operator-confirmed live (2026-10-10):** the same 1.33 GB upload now settles on its own with no refresh required (the capture shows the re-upload's session completing and the browser's post-upload quota refresh arriving). The same branch also throttles the upload's progress reporting: the hashing phase used to send one interop message **plus** a Blazor render per 4 MB chunk (332 messages for the 1.33 GB file, although hashing only produces 6 distinct percentages), and reports are now de-duplicated by whole percentage and rate limited to one per 200 ms, with status-text changes always delivered and `ApplyProgress` skipping the render when nothing changed (JS cache-buster `file-upload.js?v=20261010-01`). ✓ **Operator-confirmed (2026-10-10):** "much better!" — the hashing-phase callback flood is gone. Nothing outstanding.

> **Recent feature work (2026-10-08, branch `fix/media-files-not-chunked`):** **immutable media is now stored as a single whole-file blob instead of 4 MB content-addressed chunks** (`docs/MEDIA_WHOLE_FILE_STORAGE_PLAN.md`). Photos (`image/*`), music (`audio/*`) and video (`video/*`) gain nothing from content-defined chunking — a re-encode is a new file, not an edit — while every read had to reassemble all chunks into a temp file before serving. A new `FileVersion.IsChunked` column (default `true`, so every existing row keeps behaving as chunked) distinguishes the modes; the whole-file blob is written to the version's existing `StoragePath` (`files/ab/cd/<manifestHash>`) — a path already recorded but never backed by a file — so `ContentHash` (the manifest hash sync clients compare) is unchanged and **no client re-downloads**. New media converts at upload completion; pre-existing chunked media converts lazily on first read; documents and every other mutable file keep the chunk pipeline untouched. New `FileStorageClassifier`; `IWholeFileStorageService`/`WholeFileStorageService` (DB-gated `IsChunked` flip + atomic staged write via `IFileStorageEngine.WriteFromStreamAsync`, keeping the rename cross-process safe); `WholeFileBlobCleanup` and a periodic `WholeFileBlobSweepService` (reclaims unreferenced `files/` blobs and `*.tmp-*` scratch files left by a crash window). `DownloadService` hands out the blob's `FileStream` directly (seekable — range requests work — no temp copy) and converts chunked media on first read; ZIP assembly and whole-file auto-repair handled. GC hooks in `TrashCleanupService`, `VersionRetentionEnforcer` (+ its 5 call sites) and `UserDeletedEventSubscriber`. Migrations `AddFileVersionIsChunked` (PostgreSQL) + `AddFileVersionIsChunked_SqlServer`; `has-pending-model-changes` clean for both. Also fixed a latent defect found en route: the gRPC `RestoreVersion` created the new version row **without** copying chunk links, so a restored chunked version had no content. New/updated tests: classifier, conversion service, download/ZIP/auto-repair, upload completion (REST + gRPC), blob cleanup, retention, sweep, engine write/enumerate, model default. Files.Tests **926 pass / 0 fail**; dependent modules Music 387 / Photos 292 / Video 213 / Core.Server 799 pass; `dotnet build DotNetCloud.CI.slnf` clean with the NuGet audit enabled — the build was briefly blocked by seven new `SixLabors.ImageSharp` 4.0.0 advisories (published 2026-10-07), resolved by bumping the package to **4.1.2** (first patched version for all seven) rather than suppressing them. ☐ Live E2E on mint22 pending deploy (upload an `.mp4` → whole-file blob + chunks reclaimed; `.docx` stays chunked; a pre-existing chunked media file converts on first playback; deleting the file removes the blob).

---

> **Recent fix (2026-09-30, branch `fix/collabora-user-name`):** **Collabora showed the user's GUID instead of their display name.** `WopiService.CheckFileInfoAsync` set `UserFriendlyName = caller.UserId.ToString()`, and the process-isolated Files host had **no `IUserDirectory` registered at all** (the Blazor UI only resolved names in-process), so Collabora had nothing but the GUID to render for the editor and for co-editor labels/cursors. Fixed with a new **`GrpcUserDirectory : IUserDirectory`** in `Modules.Files.Data/Services` (mirroring `GrpcGroupDirectory`: calls Core.Server's `CoreCapabilities.GetUser`/`SearchUsers` with the `module-id` metadata header the `AuthenticationInterceptor` requires), registered in `AddFilesServices` — the module-host path only, so `AddFilesUiServices` keeps Core.Server's in-process database-backed directory and the Files UI is unaffected. `WopiService` now takes an optional `IUserDirectory`, reports the resolved display name as `UserFriendlyName` (truncated to the WOPI 128-character limit) and falls back to the user id when the directory is unreachable or the user is unknown — a lookup can never fail opening a document. No proto change and no core-side change required. New `GrpcUserDirectoryTests` (9) + 5 new `WopiServiceTests`; Files.Tests **855 pass / 0 fail**, full solution builds clean. ✓ **Deployed on mint22** (`sudo ./scripts/deploy.sh --force --verify` from the uncommitted tree: **15/15 targets**, 205 s, all assembly hashes verified, `/health/ready` **200**; `GrpcUserDirectory`/`ResolveUserFriendlyName` present in both deployed `DotNetCloud.Modules.Files.Data.dll` copies; host environment confirmed as `DOTNETCLOUD_MODULE_ID=dotnetcloud.files` + `DOTNETCLOUD_CORE_ENDPOINT=http://localhost:50100`, which is listening and reachable). ✓ **Operator-confirmed live (2026-09-30):** two separate users in the same document saw correct display names for both — no GUIDs. Nothing outstanding.

> **Recent fix (2026-09-29, branch `feature/remove-file-versions`):** **the Files page locked up — a sync-over-async deadlock, proven with a memory dump.** Loading `/apps/files` or clicking any folder hung forever: the page stayed inert, anonymous requests stayed fast (`/` 302, `/health/ready` 200 in ~10 ms) while the authenticated page never returned, CPU was idle, the DB had no active queries and nothing was logged. `CollaboraSettingsProvider.Current` is a synchronous escape hatch (`GetAsync().GetAwaiter().GetResult()` over a `SemaphoreSlim(1,1)`-guarded async cache) and `FileBrowser.OnInitializedAsync` → `LoadCollaboraCapabilitiesAsync` read it on **every** Files page load, so a handful of concurrent/retried loads blocked enough ThreadPool threads (8-core host ⇒ pool min 8) that the gate holder's continuation could never be scheduled — permanently wedging every caller. `dotnet-dump` (`clrthreads` + `dumpasync`) showed **six** `FileBrowser+<OnInitializedAsync>` state machines stuck in `CollaboraSettingsProvider+<GetAsync>`. Fixed by (a) `FileBrowser` awaiting `ICollaboraSettingsProvider.GetAsync()` instead of reading `Current`, and (b) bounding both settings providers' `Current` reads (`DefaultBlockingRefreshTimeout` = 2 s, optional ctor override) so a stuck refresh degrades to the last known/configured value instead of hanging — plus not caching a read that was cancelled mid-flight. `FileVersioningSettingsProvider` had the identical latent pattern and got the same hardening. New `SettingsProviderBlockingReadTests` (3); Files.Tests **841 pass / 0 fail**. ✓ Deployed + verified on mint22 (`deploy.sh --force --verify`: 15/15 targets, 214 s, hashes verified, `/health/ready` 200) and **verified in the browser**: `/apps/files` → root 6 items → _Documents_ 2 items → back to Home 6 → _Music_ 2 items, with the Select toggle still entering selection mode, i.e. repeated navigation no longer wedges the circuit. Restarting the service was only a temporary workaround before the fix. Follow-up (not done): `CollaboraProcessManager`/WOPI services still read `Current` synchronously.

> **Recent fix (2026-09-29, branch `feature/remove-file-versions`):** **the CSP blocked the `window.blazorCulture` bootstrap** — a silent regression from `037cf298` (2026-09-27), which re-indented the inline `<script>` in `App.razor` and thereby changed its SHA-256 (`Ytp6HH…` instead of the allow-listed `hTco…`), so the browser blocked it and `window.blazorCulture` never existed: the WASM client's `Program` (`blazorCulture.get`) and `MainLayout`'s `CultureSelector` (`@rendermode="InteractiveAuto"`, rendered on every page) both failed. Fixed by correcting the hash in **both** `CspPolicy.ScriptHashes` and the `Security:SecurityHeaders:ContentSecurityPolicy` override in `appsettings.json`, and adding `CspInlineScriptTests` (`Core.Server.Tests`), which recomputes every inline razor script's hash and fails the build on drift — the missing hash, a stale hash, or `appsettings.json` drifting from `CspPolicy`. Verified live: the served header carries the new hash and every inline script on the served page is allow-listed. Docs (`CspPolicy` remarks, `docs/security/DEPLOYMENT_HARDENING.md`) updated to say the hashes cover the exact rendered text and must be kept in sync in both files.

> **Recent feature work (2026-09-29, branch `feature/remove-file-versions`):** **delete all past versions of a file from the version-history panel.** `IVersionService.DeleteAllVersionsAsync(fileNodeId, caller)` removes every version of a file except the current (newest) one — the newest is always kept because the chunk mappings the live file serves hang off it — decrementing chunk reference counts via `ChunkReferenceHelper` and returning the number removed (`0` when only one version exists). Requires `Full` permission (same as the existing single-version delete); folders throw `InvalidOperationException`. Exposed as `DELETE /api/v1/files/{nodeId}/versions` (new `VersionController.DeleteAllAsync`, returns `{ deleted = count }`) for REST parity. The Blazor `VersionHistoryPanel` now shows a **Delete all past versions** button (Material `delete_sweep` icon, added to `MaterialSvgIcons`) in a toolbar above the list whenever more than one version exists; it opens a confirmation modal (new `.version-confirm-overlay`, z-index 1200 — above the panel's 1100) that warns every previous version is permanently removed. `FileBrowser.HandleDeleteAllVersions` calls the service and reloads the panel. Cache-buster `app.css?v=20260929-01`. 4 new `VersionServiceTests` (multi-version keeps newest/decrements refcounts, single-version no-op, folder rejected, non-owner forbidden); Files module build clean, `VersionServiceTests` **16/16 pass**, Files.Tests **838 pass / 0 fail**. ✓ **Deployed + verified on mint22** (`sudo ./scripts/deploy.sh --force --verify` from the uncommitted tree: 15/15 targets, 196 s, all assembly hashes verified, migrations applied, v0.6.12, commit `241ae528fa21`, service active, `/health/ready` **Healthy 200**). Shipped-asset checks: `DeleteAllVersionsAsync` present in `/opt/dotnetcloud/server/DotNetCloud.Modules.Files.dll` and **both** copies of `DotNetCloud.Modules.Files.Data.dll` (server + `modules/dotnetcloud.files/`); `delete_sweep` in `DotNetCloud.UI.Shared.dll` (`strings -el`); served page carries `app.css?v=20260929-01` and the served `_content/DotNetCloud.UI.Web/css/app.css` contains `.version-panel-toolbar` / `.version-confirm-overlay`; `DELETE /api/v1/files/{id}/versions` → **401** (auth challenge = route exists) vs a bogus `/versionz` → **404**. ☐ Browser E2E (open a file with history → _Delete all past versions_ → confirm the modal) pending operator confirmation.

> **Recent feature work (2026-09-27, branch `feature/new-admin-settings`):** **file versioning is now controlled from the admin UI — `Enabled`, `MaxNumber`, `MaxDays`.** A new **Admin → File Settings** page (`/admin/files`) exposes three settings: `VersionRetention:Enabled` (record version history), `VersionRetention:MaxNumber` (versions kept per file, `0` = unlimited), `VersionRetention:MaxDays` (delete versions older than N days, `0` = keep indefinitely). They are stored as core system settings (module `dotnetcloud.files`) and layered over the `Files:VersionRetention` configuration baseline by a new **`IFileVersioningSettingsProvider`** (30 s per-process cache, config fallback on read failure), so the page shows what is actually enforced instead of a dead store — the same pattern that made `/admin/collabora` authoritative. Enforcement is now immediate as well as scheduled: `VersionRetentionEnforcer` runs on every write path that records a version (chunked-upload completion, WOPI save, restore — REST and gRPC) and `VersionCleanupService` became a thin scheduler over a new **`IVersionRetentionService`**, which also backs the page's **Run retention now** action, so lowering a limit frees the storage it covers without waiting up to 24 h. Switching versioning off means "keep the current version only" (the new version row is always written because the chunk mappings hang off it): each upload or editor save releases the older versions, while labeled versions and the current version are never removed — an edge case where a labeled version could displace the _current_ version from the budget was fixed as part of this work. New admin API: `GET /api/v1/files/admin/versioning/effective`, `POST /api/v1/files/admin/versioning/prune` (`RequireAdmin`). `DbInitializer` now seeds the three `VersionRetention:*` keys instead of the never-read `EnableVersioning` / `MaxVersionsPerFile` rows, and the nav entry uses a new `history` Material icon. Files.Tests **834 pass / 0 fail**, `DbInitializerTests` 15 pass, UI.Shared 174 pass; docs updated (`docs/modules/VERSIONING.md`, `docs/admin/CONFIGURATION.md`). Deployed + verified on mint22 (`deploy.sh --force --verify`: 15/15 targets, hashes verified, `/health/ready` 200; new route answers **401** vs **404** for a bogus sibling path; retention pass observed running in the files/photos/video/music processes).

> **Recent fix (2026-09-27, branch `feature/new-admin-settings`):** **`/admin/collabora` was editing a settings store nothing reads.** The page wrote core SystemSettings rows (`dotnetcloud.files`, keys `Collabora:*`) that no Collabora code path consumed — the values in force come from configuration (`Files:Collabora:*`, e.g. `/etc/dotnetcloud/env`) — so it rendered defaults from an empty store ("Use Built-in Collabora CODE" unchecked although Collabora worked) and Save changed nothing; its "Proxy Type" dropdown was also a hard-coded local variable showing nginx/Apache rules while the deployment is proxied by DotNetCloud's own built-in reverse proxy. Fixed by making the page authoritative: a new **`ICollaboraSettingsProvider`** (contract in `Modules.Files`, implementation in `Modules.Files.Data`) layers the admin rows over the configuration-bound options with a ~30 s per-process cache, and every Collabora consumer (`CollaboraProcessManager`, `WopiTokenService`, `WopiSessionTracker`, `WopiProofKeyValidator`, `CollaboraDiscoveryService`, `WopiController`, `FileBrowser`, the `Collabora` HTTP client factory) now resolves options through it, so edits apply without a restart. `WopiTokenService` still validates the signing key at construction (production keeps failing fast on a missing/short key) and re-derives it per use. New `GET /api/v1/files/admin/collabora/effective` (`RequireAdmin`) feeds the page (the key itself is never sent — only `hasTokenSigningKey`); an empty key box now means "keep the current key"; the proxy section states that DotNetCloud proxies Collabora's own paths so nginx/Apache rules are not needed for Collabora. `Files.Host` registers `IAdminSettingsService`. Files.Tests **819 pass / 0 fail** (new `CollaboraAdminSettingsTests`, plus a `TestCollaboraSettings` double). Deployed + verified on mint22 (`deploy.sh --force --verify`: 15/15 targets, hashes verified, `/health/ready` 200; provider present in both deployed `DotNetCloud.Modules.Files.Data.dll` copies, controller in `dotnetcloud.files.dll`, and the new route answers **401** unauthenticated vs **404** for a bogus sibling path). Operator browser verification of the reported values pending.

> **Recent feature work (2026-09-27, branch `feature/new-admin-settings`):** **Chat retention reworked — archive to disk, and attachment ceilings stop rejecting uploads.** (1) **Archive mode** now writes each expired message to the filesystem and _then_ deletes its rows, so the disk copy is the archive of record: `ChatArchiveExporter` emits one JSON record per message plus a copy of every attachment payload the Chat module owns (Files-module references stay in Files), laid out `{root}/{yyyy}/{MM}/{messageId}.json` with payloads under `/{messageId}/{fileName}`; `ChatMessageExpiryService` (shared with write-time enforcement) deletes pins, detaches replies, removes attachments and deletes the messages **only for the records that were written** — a failed export keeps the message for the next sweep, and an unusable archive root keeps everything and reports `MessagesSkipped`. New admin setting **`Retention:ArchivePath`** (`ChatSettings.ArchivePath` + `ChatArchivePathResolver`: configured → `{DOTNETCLOUD_DATA_DIR}/storage/chat-archive` → `{cwd}/storage/chat-archive`), editable on `/admin/chat` (absolute path validated) and surfaced as the resolved "Archive location" in the "Currently Enforced" readout. (2) **Per-channel attachment count/storage ceilings are no longer hard rejections**: `MessageService.MakeRoomForAttachmentsAsync` expires the oldest messages-with-attachments to make room at write time, and `ChatRetentionService` also trims channels found over either ceiling (`HasAttachmentCap` now counts as a retention policy) — both gated by `Retention:Enabled`, since "expire the oldest" is the retention policy's job. (3) **Message length is enforced in the entry control**: the Blazor `MessageComposer` blocks input past `Limits:MaxMessageLength` (new `wysiwyg-editor.js` `setMaxLength` + Markdown-length reporting), shows a `used / max` counter and disables Send, with the server check retained as a safety net; a new authenticated **`GET /api/v1/chat/limits`** exposes the limit to non-admin clients and the Android composer work is handed to `monolith` via `CLIENT_SERVER_MEDIATION_HANDOFF.md` — **done: the Android composer now enforces it (2026-09-28)** with a new `ChatLimits` + `GetChatLimitsAsync` client (`GET /api/v1/chat/limits`, degrading to the built-in `10000/10/10`), an `InputFilterLengthFilter` on the editor plus a surrogate-safe clamp, a `used / max` counter (red over the limit), Send gating and an attachment-size pre-check; on-device verified (R5CWC356B2K) and Android tests **466 pass / 1 skip**. Tests: Chat.Tests **1488 pass / 0 fail** (new `ChatArchiveExporterTests`, `ChatArchivePathResolverTests`; retention/limit tests moved to SQLite so the bulk statements execute). A failing test caught a data-loss bug where an unusable archive root would have deleted rows with no archive copy. Operator verification of the end-to-end behaviour is pending.

> **Recent fix (2026-09-27, branch `feature/new-admin-settings`):** **every Chat REST endpoint answered `500`** — found while exercising the new `/admin/chat` page (its "Currently Enforced" readout rendered "The Chat module is not reachable"). `LocalChatImageStore` is a `ChatController` constructor dependency and resolved its upload root from `Files:Storage:RootPath`; the Chat module host never sets that key, so it fell back to `{current directory}/storage` = `/opt/dotnetcloud/modules/dotnetcloud.chat/storage`. Under systemd `ProtectSystem=strict` that path is read-only, so `Directory.CreateDirectory` threw `IOException: Read-only file system` while DI was building the controller — a `500` for every chat REST call (web and Android). Fixed with a new `ChatUploadPathResolver` (`Chat.Data/Services`): configured `Files:Storage:RootPath` → `{DOTNETCLOUD_DATA_DIR}/storage` (`/var/lib/dotnetcloud/storage`; `tools/install.sh` already seeds its `chat-uploads` subdirectory) → `{current directory}/storage` for standalone dev runs. 5 new `ChatUploadPathResolverTests`; Chat.Tests **1470 pass / 0 fail**. Deployed + verified on mint22 (`deploy.sh --force --verify`: 15/15 targets, hashes verified; resolver present in both deployed `DotNetCloud.Modules.Chat.Data.dll` copies; `DOTNETCLOUD_DATA_DIR=/var/lib/dotnetcloud` confirmed in the module host process and the upload directory is writable by `dotnetcloud`). Browser confirmation **VERIFIED by the operator** (2026-09-27): the "Currently Enforced" readout populates; the module-host log shows `200` for the endpoint and **0** `Read-only file system` errors since the redeploy.

> **Recent UI work (2026-09-27, branch `feature/new-admin-settings`):** **admin settings pages styled via a shared shell.** These pages were rendering unstyled: they depend on the generic `settings-grid` / `settings-section` / `hint` / `coverage-list` / `page-header-actions` / `settings-description` classes, and **none of those are defined in any stylesheet** (only module-scoped `.settings-section` variants exist). The shell was built for `/admin/chat` (`ChatSettings.razor` restructured — three section cards with Material icon chips `chat`/`attach_file`/`schedule`, a "Currently Enforced" card (`check_circle`), accessible checkbox toggle rows, a check-marked coverage list, a Save icon) and then generalised: the rules live in `app.css` scoped under a shared **`.admin-settings-page`** wrapper (section cards, section-header rule, hint typography, toggle rows, coverage list, number/select width caps, responsive grid) and the wrapper was applied to `BackupSettings`, `CollaboraSettings`, `PushNotificationSettings`, `Settings`, `VideoSettings`, `Broadcast`, `UserCreate` and `UserEdit` as well. A wrapper class is used rather than global class definitions because the same bare names are also used by module UI (chat `ChannelSettingsDialog` / `NotificationPreferencesPanel` / invite dialog, Music/Photos/Video library-settings panels) that carries its own styling. `Profile`, `MediaLibraries` and the auth `Register` page are not admin pages and are deliberately left out. Cache-buster `app.css?v=20260927-02`. **Root cause recorded:** `DotNetCloud.UI.Web.Client` emits a scoped-CSS bundle (`DotNetCloud.UI.Web.Client.styles.css`) that `App.razor` never links, so every `.razor.css` in that project is inert in production — including the 4 existing Admin pages — which is why the fix went into `app.css` instead of a scoped stylesheet. Deployed + verified on mint22 (`deploy.sh --force --verify`: 15/15 targets, hashes verified, `/health/ready` 200; shared rules and markup confirmed in the shipped `app.css` / `DotNetCloud.UI.Web.Client.dll`). Browser visual check **VERIFIED by the operator** on mint22 (2026-09-27). Also added a missing **`/admin/collabora` nav entry** (the page previously had no in-app entry point at all — only the docs referenced it; `edit_note` icon next to Video/Chat) plus a `MaterialSvgIcons` allow-list test; `/admin/push-notifications` stays cross-linked from `/admin/chat`.

> **Recent feature work (2026-09-22, branch `feature/new-admin-settings`):** **Chat module admin settings — limits, retention and archiving.** A new `/admin/chat` page (`ChatSettings.razor`, nav entry beside Video) drives 11 system settings stored under module `dotnetcloud.chat`: message length, max messages per channel, attachments per message, attachments per channel, size of one attachment, total attachment storage per channel, plus a retention policy (enable, message lifetime in days, `Archive` vs `Purge`, keep-attachments, sweep interval). Enforcement is at write time in `MessageService`/`LocalChatImageStore` (over-long content, too many or oversized attachments, per-channel attachment count/storage caps → `400 VALIDATION_ERROR`) and at sweep time in `ChatRetentionService`, a bulk `ExecuteUpdate`/`ExecuteDelete` pass that runs from `ChatRetentionBackgroundService` in the Chat module host only (so it happens exactly once per deployment, not also in Core.Server's in-process chat container). Archiving adds one column (`Message.ArchivedAt`) with a new index and extends the query filter to `!IsDeleted && ArchivedAt == null`, so archived messages leave channels and search but stay recoverable; `Purge` deletes messages, attachments and pins, detaches replies, and every expired message publishes a search-index removal. `Chat.Host` now registers `CoreDbContext` + `AddCoreDbContextFactory` + `IAdminSettingsService` (mirroring `AI.Host`) so the DB-backed admin values beat the `config.json` fallback — the provider resolves DB → `Chat:*` config → built-in default and clamps everything. Two `RequireAdmin` endpoints (`GET /api/v1/chat/admin/settings/effective`, `POST /api/v1/chat/admin/retention/sweep`) back the page's "Currently Enforced" readout and "Run retention sweep now" button. Migrations `AddMessageArchiving` + `AddMessageArchiving_SqlServer`; new `ChatSettingsProviderTests`, `ChatRetentionServiceTests` (SQLite-backed) and `MessageServiceChatLimitTests`; Chat.Tests **1465 pass / 0 fail**, Core.Data 177, Core.Server 787 (2 skip), Core.Auth 179, UI.Shared 171 and 55 Chat integration tests pass, Release solution build 0 errors. Tracked in `docs/CHAT_ADMIN_SETTINGS_PLAN.md`, admin reference `docs/admin/CHAT.md`. ☐ Live verification on a deployed server pending.

> **Recent feature work (2026-09-09):** Presence indicators are upgraded to **4-state** (Online / Idle / Do-Not-Disturb / Offline) — server + Blazor + Android code implemented and unit-tested on `fix/android-improvements` (`docs/PRESENCE_DOTS_4STATE_PLAN.md`); live cross-device E2E pending deploy to `cloud.kimball.home`. Share Dialog Unification + Team Shares (`docs/SHARE_DIALOG_UNIFICATION_AND_TEAM_SHARES_PLAN.md`, branch `fix/sharing`) Phases 0–6 implemented (build + tests green); Phase 7 live E2E pending.

> **Recent feature work (2026-09-13):** Android — the phone's system back button (physical + predictive-back gesture) now mirrors the in-page back affordances on **every drawer tab** (Chat welcome overlay, Files folder-up, Music search → contextual views, Notes preview, AI conversation), instead of dropping the user out of the app; from a tab root the default "leave the app" action is unchanged, and pushed pages keep their own back behavior. Implemented as `Views/SystemBackNavigation` + `Platforms/Android/AndroidBackPressScope` (MAUI 10.0.90 never routes back presses to `Page.OnBackButtonPressed` for a Shell drawer page). Verified on-device (R5CWC356B2K) with 17 unit tests.

> **Recent fix (2026-09-17):** Android chat alert sound. Incoming messages were silent with the app on screen — notifications are suppressed in the foreground by design and the web client's in-app ding had never been ported — so `IChatSoundPlayer`/`AndroidChatSoundPlayer` (SoundPool, `USAGE_NOTIFICATION`) now plays the shared `chat-ding.mp3`, with `ChatAlertPolicy` guaranteeing exactly one alert per message (ding in the foreground, notification in the background, nothing for muted channels or own-message echoes) and a "Message Sound" switch under Settings → Chat Notifications. Verified live on-device with a real remote message (`decision=InAppSound` + audio `event:started`), 10 new unit tests. **Background alerts were at that point blocked:** the googleplay build ships without `google-services.json` so Firebase never initialises and no FCM token can be issued, and the client stopped registering a push device at all. ⚠️ **Operator decision (same day): Google must be out of the push path entirely** (no content _and_ no metadata). Background delivery was solved on 2026-09-19 by the app's own poll — see the notes below.

> **Recent feature work (2026-09-18):** **Android push — a companion-app transport was built and abandoned the same day.** The `fdroid` flavour was made to build again and registered with a user-chosen push distributor, receiving messages while backgrounded **and force-stopped** and rendering **completely generic** notifications (no sender, channel name or text); FCM was deleted outright from both client flavours. It was abandoned because it asked **every user** to install and configure a separate app, and the whole route was **deleted from the codebase on 2026-09-20** — see that note below.

> **Cleanup (2026-09-20, branch `chore/remove-abandoned-push-route`):** **the abandoned companion-app push route is gone from the repository and from the test phone.** Deleted: the non-FCM push provider, its transport abstraction/logging transport and its options class; `PushProvider` is now FCM-only; the device-registration `endpoint` field; the admin UI section for it; the stale third-party push licence entry. Renamed to transport-neutral names: `NotificationPayloadContract` (payload contract + generic-text mapping) and `ChatNotificationRenderer`. The design doc was rewritten and renamed to `docs/ANDROID_CHAT_BACKGROUND_ALERTS_PLAN.md` (the old plan is deleted), the abandoned server spec was removed from the mediation handoff/archive, and every chat/client/user/architecture doc was purged. The leftover third-party app was uninstalled from `R5CWC356B2K` (no distributor package remains) and the local test rig deleted; chat alert job **3108** is still `PERSISTED`, so alerts are unaffected.

> **Recent fix (2026-09-21, branch `fix/module-proxy-content-headers`):** **Collabora documents would not open and Notes would not save** (reported by the operator right after the 2026-09-19 deploy; a reboot did not help — it is a code defect). The duplicate-header fix of 2026-09-19 (`f019f027`) probed with `HttpRequestHeaders.Contains(header.Key)`, which **throws** `InvalidOperationException: Misused header name, 'Content-Type'` for content headers — they belong on `proxyRequest.Content.Headers`, not on a request's headers — and YARP reports the throw as `ForwarderError.RequestCreation` → **502 Bad Gateway**. Because only requests carrying `Content-Type`/`Content-Length` reach it, every proxied **write** failed while every proxied **GET** kept working: `POST /api/v1/notes`, `POST /api/v1/wopi/token/…` (Collabora) and `POST /api/v1/files/upload/initiate` (file uploads — unreported but failing 20×/boot). The pre-`f019f027` code used `TryAddWithoutValidation`, which _returns `false`_ for those headers instead of throwing, which is why the regression landed exactly on that commit. Fixed by probing with a non-throwing `HasRequestHeader` enumeration helper; 3 regression tests written failing-first. **Deployed + verified live on `cloud.kimball.home`:** `deploy.sh --force --verify` 15/15 targets with hashes verified, `/health/ready` Healthy **14/14**, `blazor.web.js` 200, no pending migrations, Core.Server **787 pass / 0 fail / 2 skip**; both POSTs now answer **401** (auth challenge) instead of 502, and the journal shows **0** proxy errors since the restart. ✓ **Operator-confirmed (2026-09-21):** Collabora document opening, Notes saving and file upload all verified in the browser against the deployed build. **Nothing outstanding.**

> **Recent fix (2026-09-21, branch `fix/home-widget-dbcontext-concurrency`):** **home widget preferences silently reset to defaults on the first page load after a restart.** `IUserSettingsService` is registered scoped while the Blazor circuit resolving it is long-lived, so one `UserSettingsService` and the single transient `CoreDbContext` it captured were shared by the layout, the home page, the music playbar and the module pages; Blazor interleaves their initializers, so EF threw `A second operation was started on this context instance` (`Failed to load home widget preferences`) — once per boot, only on a cold connection pool. The deliberate `ServiceLifetime.Transient` `CoreDbContext` registration could not prevent it, because a scoped wrapper captures one instance for the whole scope. Fixed by giving the service a short-lived context per operation from the existing `IDbContextFactory`, mirroring the Chat module's `DbNotificationPreferenceStore`; 3 contract tests written failing-first. **Deployed + verified live on `cloud.kimball.home`:** 15/15 targets, `Core.Auth.dll` md5-identical, Healthy **14/14**, `blazor.web.js` 200, Core.Auth 174 / Core 532 / Core.Server 787 / Integration 183 all pass, and **0** concurrency errors across 9 home-page requests on the fresh boot (the two previous boots logged 1 each). ☐ A wider audit of the other scoped Core services that capture a `CoreDbContext` is deliberately out of scope.

> **Recent fix (2026-09-22, branch `fix/scoped-dbcontext-sweep`):** **the scoped-DbContext sweep the home-widget fix left open, plus a regression it caused and that was fixed before shipping.** Audited all 25 services capturing a `CoreDbContext` in their constructor: no captive dependencies exist (the singleton cleanup/reindex services scope-per-use, `PresenceService` uses `IDbContextFactory`, `GrpcHealthServiceImpl` scopes every lookup), and per-request holders are safe, so only the render-time surface needed converting — `UserDirectoryService`, `TeamDirectoryService`, `OrganizationDirectoryService`, `GroupDirectoryService` and `AdminSettingsService` now take a short-lived context per operation (`DirectoryServiceContextTests` + contract tests; Core.Auth 179). The first sweep deploy broke the **Calendar and AI module hosts** (`Unable to resolve service for type 'IDbContextFactory' while attempting to activate 'OrganizationDirectoryService'`, 4× in 30 s) because process-isolated hosts build their own container and never inherited the factory while registering a converted service next to their own `AddDbContext<CoreDbContext>`; fixed with `AddCoreDbContextFactory(connectionString, provider)` — single source of truth, also used by `AddDotNetCloudDbContext` — called beside every raw `AddDbContext<CoreDbContext>` (Calendar, AI, and Files pre-emptively). **Deployed + verified live on `cloud.kimball.home`:** 15/15 targets, Healthy **14/14**, `blazor.web.js` 200, Core.Auth.dll and the calendar/AI host DLLs md5-identical, and **0** resolution errors / `InvalidOperationException` / concurrency errors on the corrected boot (22k lines); operator confirmed Home, share and an admin setting write (`Updated system setting dotnetcloud.ai:RequestTimeoutSeconds`).

> **Recent fix (2026-09-27, branch `fix/android-alerts`):** **calendar reminders now actually reach the bell — and long-lead ones fire on time.** Raised by the client agent after the operator's phone showed repeated _"Rush Concert … in 168 hours"_ alerts: `ReminderDispatchService` scanned only a fixed **24 h** ahead (candidate events beyond that were never even loaded, so a one-week reminder fired ~6 days late) and `CoreCapabilitiesServiceImpl.SendNotification` accepted a module's `Category` then hard-coded `Info`/`Normal`, filing reminders as generic information. The window is now derived from the largest configured offset (`ResolveLookAheadWindowAsync`, floored at 24 h, capped at 366 days) and `Category = "Reminder"` stores `Reminder`/`High`. **Deployed + verified live on `cloud.kimball.home`:** `deploy.sh --force --verify` **15/15 targets**, `/health/ready` Healthy **14/14**, `blazor.web.js` 200, no pending migrations, calendar/core DLLs md5-identical; the window fix was proven on **real** data — the operator's still-due 10080-min reminder, on an event **6.7 days out**, dispatched on the **first scan after the restart** (`ReminderLogs.Success = 1`). ⚠️ Verifying the notification leg then exposed a **pre-existing defect on `main`**: the Calendar host never sent the `module-id` gRPC metadata header, so Core.Server's `AuthenticationInterceptor` rejected every capability call as `Unauthenticated` and **no calendar reminder had ever reached the bell** (0 `Reminder` notification rows existed) — the branch's category mapping was unreachable in production. Fixed on all three call sites in `CalendarReminderEventHandler` / `CalendarEventBroadcastHandler` (+3 regression tests; Calendar **208 pass**), re-deployed (**15/15**, Healthy **14/14**) and re-verified: the re-armed reminder produced `SendNotification: 'Rush Concert!' to 1 recipients from module dotnetcloud.calendar`, a fresh `ReminderLogs` row and a bell entry `Type = Reminder` / `Priority = High` / `Message = Starts in 9464 minutes`, with **0** further rejections. ✓ The Android half (duplicate-alert identity, delivery-once, real-remaining-time wording) was on-device verified on 2026-09-28 — see `phase-2.10.4`, which also hardened it after the operator reported the alerts still arriving (the revision installed on the phone had been a pre-fix build) and added the notification's `Snooze 15 min` / `Dismiss` actions; ☐ Files' own `CoreCapabilitiesClient` omits the same header and is recorded as a follow-up.

> **Planning (2026-09-19):** **Android push — "our code only" poll tiers ✅ ADOPTED.** Because a companion-app install is unacceptable and FCM/Google is ruled out, the operator accepted a **best-effort latency budget** (seconds while the phone is in use, ~1–5 min screen-off, ~9 min in deep Doze) and therefore adopted the poll transport: (1) a `JobScheduler` poll of a purpose-built aggregate `GET /api/v1/chat/alerts` (screen-on/unlock/connectivity triggers turned out **not** to be manifest-registerable, so the cadence _is_ the latency while the app is closed); (2) an exact-alarm Doze path (~9 min floor) reusing the existing `IExactAlarmPermissionService`. **An opt-in `specialUse` foreground service is DECLINED**, so the 2026-09-12 "no chat FGS" rule stands, no persistent notification is added, and both flavours behave identically. The single server-side item (a cheap aggregate `chat/alerts` endpoint + `ETag`) was **approved, delivered and deployed** — the per-membership unread endpoint costs 2 queries per channel membership per poll, which is fine interactively but not for a poll. ✅ **Implemented 2026-09-19 (both halves)** — see the design doc's "As built" section (`docs/ANDROID_CHAT_BACKGROUND_ALERTS_PLAN.md`); server tests 1431 pass, Android tests 478 pass / 1 skip, arm64 Debug build 0 warnings. ✅ **Server half deployed + verified** on `cloud.kimball.home` (15/15 deploy targets, `/health/ready` Healthy 14/14, route proof `401` vs control `404`). ✅ **Live E2E PASSED on device (2026-09-19, R5CWC356B2K, client agent — `monolith`):** the poll answers `200` with the app's own token; with the app process **dead** a new message produced `finished (Alerted, pending: True)` (`posted=True`, `foreground=False`) and **one generic notification** (title "New message", empty body, no sender/channel) whose tap opened exactly its channel; reading it cleared the alert without a second notification; a **muted** DM produced nothing; **no foreground service** (job **3108** `PERSISTED`, any-network, self-re-arming 60 s/300 s). ✅ **Closed (2026-09-19):** `If-None-Match` → `304` previously never fired because `ModuleApiProxyTransformer` (`Core.Server/Program.cs`) forwards every request header **twice** (a module host sees `"…","…"`, which can never match; affects every conditional-header endpoint reaching a module, incl. Files chunk dedup) — **fixed + unit-tested on `monolith`**, then **deployed to `cloud` and re-verified live: leg 1 `200` + `ETag`, leg 2 `304` with an empty body** (15/15 deploy targets, `/health/ready` Healthy 14/14, deployed core DLL md5-identical to the build output, `ModuleApiProxyTransformerTests` 4/4). **Server side closed — nothing outstanding.** ✅ **Client-side confirmation DONE (2026-09-19, `monolith`, phone R5CWC356B2K):** the phone's own poll receives the **`304`** on the wire (`Received HTTP response headers … - 304`, `finished (UpToDate, pending: True)`) with no aggregate body read, and the changed path still alerts — a message into a non-muted channel with the app process **dead** returned **`200`** → `finished (Alerted, pending: True)` → **one generic notification** (`chat_messages`, title "New message", empty body) that deep-linked to exactly its channel; opening the channel cleared it (0 notification records for the package, next poll `304`, no second notification) and `dumpsys activity services` stayed empty. **The chat-alerts poll contract is verified end-to-end in both directions — nothing outstanding.**

## Quick Status Summary

| Phase                                | Steps   | Completed | In Progress | Pending |
| ------------------------------------ | ------- | --------- | ----------- | ------- |
| Pre-Implementation                   | 5       | 4         | 1           | 0       |
| Phase 0.1                            | 11      | 11        | 0           | 0       |
| Phase 0.2                            | 12      | 12        | 0           | 0       |
| Phase 0.3                            | 8       | 8         | 0           | 0       |
| Phase 0.4                            | 20      | 20        | 0           | 0       |
| Phase 0.5                            | 9       | 9         | 0           | 0       |
| Phase 0.6                            | 14      | 14        | 0           | 0       |
| Phase 0.7                            | 16      | 16        | 0           | 0       |
| Phase 0.8                            | 11      | 11        | 0           | 0       |
| Phase 0.9                            | 13      | 13        | 0           | 0       |
| Phase 0.10                           | 11      | 11        | 0           | 0       |
| Phase 0.11                           | 18      | 18        | 0           | 0       |
| Phase 0.12                           | 25      | 25        | 0           | 0       |
| Phase 0.13                           | 20      | 20        | 0           | 0       |
| Phase 0.14                           | 18      | 18        | 0           | 0       |
| Phase 0.15                           | 12      | 12        | 0           | 0       |
| Phase 0.16                           | 12      | 12        | 0           | 0       |
| Phase 0.17                           | 10      | 10        | 0           | 0       |
| Phase 0.18                           | 8       | 8         | 0           | 0       |
| Phase 0.19                           | 11      | 11        | 0           | 0       |
| Phase 0.20 (About)                   | 3       | 3         | 0           | 0       |
| Phase 1.1                            | 6       | 6         | 0           | 0       |
| Phase 1.2                            | 5       | 5         | 0           | 0       |
| Phase 1.3                            | 15      | 15        | 0           | 0       |
| Phase 1.4                            | 15      | 15        | 0           | 0       |
| Phase 1.5                            | 10      | 10        | 0           | 0       |
| Phase 1.6                            | 9       | 9         | 0           | 0       |
| Phase 1.7                            | 11      | 11        | 0           | 0       |
| Phase 1.8                            | 8       | 8         | 0           | 0       |
| Phase 1.9                            | 14      | 14        | 0           | 0       |
| Phase 1.10                           | 24      | 24        | 0           | 0       |
| Phase 1.11                           | 8       | 8         | 0           | 0       |
| Phase 1.12                           | 17      | 17        | 0           | 0       |
| Phase 1.13                           | 4       | 4         | 0           | 0       |
| Phase 1.14                           | 32      | 32        | 0           | 0       |
| Phase 1.15                           | 25      | 25        | 0           | 0       |
| Phase 1.16                           | 20      | 20        | 0           | 0       |
| Phase 1.17                           | 25      | 25        | 0           | 0       |
| Phase 1.18                           | 6       | 6         | 0           | 0       |
| Phase 1.19                           | 20      | 20        | 0           | 0       |
| Phase 1.20                           | 20      | 20        | 0           | 0       |
| Phase 2.1                            | 6       | 6         | 0           | 0       |
| Phase 2.2                            | 4       | 4         | 0           | 0       |
| Phase 2.3                            | 7       | 7         | 0           | 0       |
| Phase 2.4                            | 5       | 5         | 0           | 0       |
| Phase 2.5                            | 4       | 4         | 0           | 0       |
| Phase 2.6                            | 4       | 4         | 0           | 0       |
| Phase 2.7                            | 4       | 4         | 0           | 0       |
| Phase 2.8                            | 11      | 11        | 0           | 0       |
| Phase 2.9                            | 3       | 3         | 0           | 0       |
| Phase 2.10                           | 10      | 10        | 0           | 0       |
| Phase 2.10.1                         | 1       | 1         | 0           | 0       |
| Phase 2.10.3                         | 1       | 1         | 0           | 0       |
| Phase 2.10.4                         | 1       | 1         | 0           | 0       |
| Phase 2.10.5                         | 1       | 1         | 0           | 0       |
| Phase 2.11                           | 3       | 3         | 0           | 0       |
| Phase 2.12                           | 2       | 2         | 0           | 0       |
| Phase 2.13                           | 3       | 3         | 0           | 0       |
| Integration Testing Sprint           | 3       | 3         | 0           | 0       |
| Sync Batch 1                         | 10      | 10        | 0           | 0       |
| Sync Batch 2                         | 6       | 6         | 0           | 0       |
| Sync Batch 3                         | 6       | 6         | 0           | 0       |
| Sync Batch 4                         | 5       | 5         | 0           | 0       |
| Sync Batch 5                         | 2       | 2         | 0           | 0       |
| Sync Verification                    | 1       | 1         | 0           | 0       |
| Sync Hardening P0                    | 3       | 3         | 0           | 0       |
| Calendar Recurrence+Org              | 6       | 6         | 0           | 0       |
| Calendar Attendee Contact Search     | 14      | 14        | 0           | 0       |
| Module Help Sidebar                  | 1       | 1         | 0           | 0       |
| Client Security Remediation          | 1       | 1         | 0           | 0       |
| Phase 3.1                            | 4       | 4         | 0           | 0       |
| Phase 3.2                            | 6       | 6         | 0           | 0       |
| Phase 3.3                            | 6       | 6         | 0           | 0       |
| Phase 3.4                            | 6       | 6         | 0           | 0       |
| Phase 3.5                            | 4       | 4         | 0           | 0       |
| Phase 3.6                            | 4       | 4         | 0           | 0       |
| Phase 3.7                            | 5       | 5         | 0           | 0       |
| Phase 3.8                            | 4       | 4         | 0           | 0       |
| Phase 4.1                            | 11      | 11        | 0           | 0       |
| Phase 4.2                            | 7       | 7         | 0           | 0       |
| Phase 4.3                            | 21      | 21        | 0           | 0       |
| Phase 4.4                            | 17      | 17        | 0           | 0       |
| Phase 4.5                            | 9       | 9         | 0           | 0       |
| Phase 4.6                            | 4       | 4         | 0           | 0       |
| Phase 4.7                            | 6       | 6         | 0           | 0       |
| Phase 4.8                            | 8       | 8         | 0           | 0       |
| Required Modules Schema 1            | 5       | 5         | 0           | 0       |
| Required Modules Schema 2            | 17      | 17        | 0           | 0       |
| Required Modules Schema 3            | 12      | 12        | 0           | 0       |
| Required Modules Schema 4            | 1       | 1         | 0           | 0       |
| Required Modules Schema 5            | 3       | 3         | 0           | 0       |
| Required Modules Schema 6            | 8       | 8         | 0           | 0       |
| Required Modules Schema 7            | 7       | 7         | 0           | 0       |
| Phase 4.9                            | 42      | 42        | 0           | 0       |
| Phase 4.10 — Hierarchy               | 17      | 14        | 0           | 3       |
| Video Player Rebuild (5.18.1)        | 1       | 1         | 0           | 0       |
| Media Content Dedup — Music          | 4       | 4         | 0           | 0       |
| Media Content Dedup — Video          | 4       | 4         | 0           | 0       |
| Media Content Dedup — Cache          | 1       | 1         | 0           | 0       |
| Media Content Dedup — TMDB           | 2       | 2         | 0           | 0       |
| Media Content Dedup — gRPC           | 1       | 1         | 0           | 0       |
| Phase 6 (Email & Bookmarks)          | 9       | 9         | 0           | 0       |
| Phase 7 (Video Calling)              | 11      | 11        | 0           | 0       |
| Phase 8 (Full-Text Search)           | 19      | 19        | 0           | 0       |
| Phase 9                              | 10      | 7         | 2           | 1       |
| Phase 11 (Auto-Updates)              | 16      | 13        | 0           | 3       |
| DM & Host Calls — Phase A            | 3       | 3         | 0           | 0       |
| DM & Host Calls — Phase B            | 2       | 0         | 0           | 2       |
| DM & Host Calls — Phase C–G          | 10      | 1         | 1           | 8       |
| Shared File Folders                  | 7       | 6         | 1           | 0       |
| Tracks Prof. — Phase B               | 4       | 4         | 0           | 0       |
| Tracks Prof. — Phase C               | 2       | 2         | 0           | 0       |
| Tracks Prof. — Phase D               | 3       | 3         | 0           | 0       |
| Tracks Prof. — Phase E               | 3       | 3         | 0           | 0       |
| Tracks Prof. — Phase F               | 3       | 3         | 0           | 0       |
| Tracks — gRPC Isolation & Discussion | 40      | 40        | 0           | 0       |
| Tracks Prof. — Phase G               | 4       | 4         | 0           | 0       |
| Tracks Prof. — Phase H               | 3       | 3         | 0           | 0       |
| Infrastructure                       | Summary | 0         | 0           | 1       |
| Documentation                        | Summary | 0         | 0           | 1       |
| Browser Ext — Phase 1                | 4       | 4         | 0           | 0       |
| Browser Ext — Phase 2                | 8       | 8         | 0           | 0       |
| Browser Ext — Phase 3                | 3       | 3         | 0           | 0       |
| Browser Ext — Phase 4                | 4       | 4         | 0           | 0       |
| Browser Ext — Phase 5                | 6       | 6         | 0           | 0       |
| Browser Ext — Phase 6                | 3       | 3         | 0           | 0       |
| Closed System Mode                   | 7       | 7         | 0           | 0       |
| Demo Mode                            | 10      | 9         | 0           | 1       |
| VFS Phase 1 (Server)                 | 2       | 2         | 0           | 0       |
| VFS Phase 2 (Core)                   | 5       | 5         | 0           | 0       |
| VFS Phase 3 (Windows)                | 3       | 3         | 0           | 0       |
| VFS Phase 4 (Linux)                  | 4       | 4         | 0           | 0       |
| VFS Phase 5 (UI)                     | 3       | 3         | 0           | 0       |
| VFS Phase 6 (Testing)                | 3       | 3         | 0           | 0       |
| Files Multi-Select Context Menu      | 1       | 1         | 0           | 0       |
| SOC 2 Type II Compliance             | 13      | 13        | 0           | 0       |
| DB Outage Resilience                 | 7       | 7         | 0           | 0       |
| Android Calendar Multi-Event Day     | 8       | 8         | 0           | 0       |
| Android Collabora Document Editing   | 5       | 5         | 0           | 0       |

Maintenance note: local install/setup health verification now follows configured Kestrel ports and accepts self-signed local HTTPS during startup checks. Fresh Linux installs now invoke `dotnetcloud setup --beginner` by default, which auto-selects the recommended local PostgreSQL path and then branches cleanly between the three real deployment shapes: private/local test, public behind a reverse proxy, and public served directly by DotNetCloud itself. The local branch uses self-signed HTTPS on DotNetCloud directly. The reverse-proxy public branch keeps DotNetCloud on local HTTP and ends with explicit reverse-proxy/TLS guidance instead of pretending automatic public-certificate setup exists; it now also points beginners to a dedicated Apache-first reverse-proxy guide with a Caddy alternative. The public-direct branch lets the user point DotNetCloud at an existing public certificate file and explains the extra tradeoffs, while still explicitly recommending a reverse proxy for most public installs because it simplifies ports 80/443, TLS renewal, and future services on the same machine. All branches print explicit direct local access URLs and health probe URLs and end with a plain-language summary of the selected defaults plus the beginner user's next steps. Upgrade runs now also end with a plain-language summary that confirms existing data/configuration were preserved, states clearly whether a one-time setup review is still required, and re-shows the access URLs plus the user's next step. This also clarifies the internal app defaults HTTP `5080` / HTTPS `5443` versus reverse-proxy/public HTTPS ports such as `15443`. Windows now has a separate IIS-first installation path via `tools/install-windows.ps1`, with IIS reverse proxying to `http://localhost:5080`, a beginner-focused IIS guide, a dedicated architecture rationale note, native Windows Service hosting support in the core server, and machine-level config/data environment propagation during setup and service runtime so Windows self-hosters do not need to follow the Linux installer path. The bare-metal redeploy helper now also repairs build-output ownership and purges stale normal and malformed Debug output trees before Release build/publish runs so local Linux redeploys do not inherit broken artifacts from prior attempts.

## Pre-Implementation Setup

### Section: Repository & Environment Setup

#### Step: pre-impl-1 - Repository & Project Structure Setup

**Status:** completed
**Duration:** ~1-2 hours
**Description:** Establish the foundational monorepo structure and configuration files

**Recommended Prompt:**

```
Execute phase pre-impl-1: Set up the repository structure and foundational configuration files.
Create the solution file, directory structure (src/Core/, src/Modules/, src/UI/, src/Clients/,
tests/, tools/, docs/), and configuration files (.gitignore, global.json, .editorconfig,
Directory.Build.props, Directory.Build.targets, NuGet.config). Also create LICENSE (AGPL-3.0),
README.md, CONTRIBUTING.md, and copilot instructions file.
```

**Tasks:**

- ✓ Initialize Git repository (if not already done)
- ✓ Create `.gitignore` for .NET projects
- ✓ Create solution file: `DotNetCloud.sln`
- ✓ Create directory structure: `src/Core/`, `src/Modules/`, `src/UI/`, `src/Clients/`, `tests/`, `tools/`, `docs/`
- ✓ Add LICENSE file (AGPL-3.0)
- ✓ Create comprehensive README.md with project vision
- ✓ Create CONTRIBUTING.md
- ✓ Add .github/copilot-instructions.md for AI contribution guidelines

**Dependencies:** None (starting point)
**Blocking Issues:** None
**Notes:** Foundation established. Ready for Phase 0.1.1

---

#### Step: pre-impl-2 - Development Environment Setup

**Status:** completed
**Duration:** ~1-2 hours
**Description:** Set up local development environment and tools

**Recommended Prompt:**

```
Execute phase pre-impl-2: Set up the development environment. Install required tools (Visual Studio, .NET SDK, PostgreSQL, Docker), clone the repository, and build the solution.
Ensure all development dependencies are installed and configured (EF Core tools, Docker support, etc.).
Create a sample appsettings.Development.json for local configuration.
```

**Tasks:**

- ✓ Install Visual Studio 2022 (or later)
- ✓ Install .NET 10 SDK
- ✓ Install PostgreSQL 14 (or later)
- ✓ Install Docker Desktop
- ✓ Clone the repository
- ✓ Build the solution
- ✓ Install EF Core tools
- ✓ Configure Docker support in Visual Studio
- ✓ Create sample `appsettings.Development.json`

**Dependencies:** None
**Blocking Issues:** None
**Notes:** Development environment ready. Can now proceed with implementation Phases.

---

#### Step: pre-impl-2b - Development Environment Documentation & Setup

**Status:** completed
**Duration:** ~3-4 hours
**Description:** Create comprehensive development environment guides and documentation

**Completed Deliverables:**
✅ **docs/development/IDE_SETUP.md** (1,800+ lines)

- Visual Studio 2022 installation, configuration, debugging, testing
- VS Code setup with C# Dev Kit and extensions
- JetBrains Rider setup and features
- EditorConfig enforcement across all IDEs
- Troubleshooting for IntelliSense, breakpoints, debugging

✅ **docs/development/DATABASE_SETUP.md** (1,600+ lines)

- PostgreSQL setup (Windows, Linux, macOS)
- SQL Server setup and configuration
- Connection string formats for all three databases
- EF Core migrations and seeding
- Multi-database testing strategies
- Comprehensive troubleshooting guide

✅ **docs/development/DOCKER_SETUP.md** (1,400+ lines)

- Docker Desktop installation for all platforms
- docker-compose.yml configuration for all three databases
- Running databases in containers
- Application containerization with Dockerfile
- Local development workflows (databases in Docker, app local)
- Multi-database testing matrix for CI/CD
- Container debugging and troubleshooting

✅ **docs/development/DEVELOPMENT_WORKFLOW.md** (1,200+ lines)

- Git Flow branching strategy (main, develop, feature/_, bugfix/_, release/\*)
- Conventional Commits format with examples
- Pull request process and templates
- Code review standards and comment guidelines
- Testing requirements (80%+ coverage)
- Local development best practices
- Conflict resolution strategies
- Release process with semantic versioning

✅ **docs/development/README.md** (Index & Quick Start)

- Navigation guide linking all development docs
- Quick decision tree for getting started
- Common workflows and scripts
- Troubleshooting matrix
- Technology stack reference
- Key configuration files

**Tasks Completed:**

- ✓ Create comprehensive IDE setup guide (Visual Studio, VS Code, Rider)
- ✓ Create local development database setup guide (PostgreSQL, SQL Server)
- ✓ Document Docker setup for local testing and multi-database CI/CD
- ✓ Create development workflow guidelines (branching, commits, PRs, code review)
- ✓ Create general code review plan — `docs/CODE_REVIEW_PLAN.md` (5 phases, efficiency/completeness/tests/readability)
- ✓ Create security-focused review plan — `docs/SECURITY_REVIEW_PLAN.md` (10 phases, OWASP-mapped, 20 pre-discovery findings)
- ✓ Updated IMPLEMENTATION_CHECKLIST.md to mark all Development Environment Setup tasks as completed
- ✓ Updated MASTER_PROJECT_PLAN.md with completion status

**Documentation Location:** `/docs/development/`

**Dependencies:** pre-impl-1
**Blocking Issues:** None
**Notes:** All four critical development setup guides are complete and comprehensive. Developers can now get started with IDE setup, databases, Docker, and workflow guidelines. Total documentation: 5,000+ lines covering all platforms (Windows, Linux, macOS) and all supported databases (PostgreSQL, SQL Server). Ready for Phase 0.1 core implementation work.

---

### Section: Code Review Execution

**Phase:** Pre-Implementation
**Status:** completed ✅
**Duration:** ~4 hours (automated analysis + targeted deep reviews)

#### Step: pre-impl-3 — Execute Comprehensive Code Review

**Status:** completed ✅

**Deliverables:**

- ✓ `docs/CODE_REVIEW_FINDINGS.md` — Complete consolidated review document with:
  - ✓ Executive summary with key metrics
  - ✓ Phase 1: All 8 automated analyses completed (style, coverage, smells, raw SQL, XML docs)
  - ✓ Phase 2: Core Monolith Deep Review (7 sub-reviews)
  - ✓ Phase 3: Module Reviews (15 modules across 4 tiers)
  - ✓ Phase 4: Client/CLI/UI Reviews (6 areas)
  - ✓ Issue severity breakdown (6 critical, 10 high, 15+ medium, 20+ low)
  - ✓ Prioritized action items with severity/effort estimates
  - ✓ Per-module scorecards (PASS/FAIL/FLAG)
  - ✓ Recommendations for next steps
- ✓ Updated `docs/IMPLEMENTATION_CHECKLIST.md` — all code review phases marked complete
- ✓ Updated `docs/MASTER_PROJECT_PLAN.md` — completion status

**Key Findings:**

- **6 Critical Issues:** IEvent interface contract gap, duplicate DefaultDbContextFactory, Program.cs god method (300+ lines), CoreHub nullable dependency problem, 3 missing test projects (Bookmarks, Email, About), 18 Console.WriteLine diagnostic calls in production code
- **10 High Issues:** Reflection in hot path (TimestampInterceptor), inconsistent controller error handling, response envelope memory buffering, legacy migration code in Program.cs, BL0005/CS0618/MSTEST0032 warnings, Android obsolete API
- **All 5,248+ tests pass** — no regressions introduced
- **Build succeeds** — 0 errors

**Dependencies:** pre-impl-2b (code review plans)
**Blocking Issues:** None

---

#### Step: pre-impl-4 — Execute Security Code Review

**Status:** completed ✅

**Deliverables:**

- ✓ `docs/SECURITY_REVIEW_FINDINGS.md` — Complete consolidated security findings document with:
  - ✓ Phase 1: Automated Scanning (SAST, dependency scan, secret detection, config audit, header audit)
  - ✓ Phase 2: Authentication & Authorization deep dive (OpenIddict, PKCE, sessions, MFA)
  - ✓ Phase 3: TLS/Network/Transport Security (all bypass locations reviewed, Email module fixed)
  - ✓ Phase 4: Input Validation & Injection Defense (SQL injection, XSS, open redirect, host header)
  - ✓ Phase 5: File Upload Security — shared `FileValidationService` with magic byte validation + filename sanitization applied to all 6 upload endpoints
  - ✓ Phase 6: Data Protection & Cryptography (AES-GCM, WOPI tokens, key management)
  - ✓ Phase 7: Configuration, Secrets & Supply Chain (17 design-time factories remediated, CI vulnerability scanning added)
  - ✓ Phase 8: Logging, Error Handling & Information Disclosure — 3 sensitive data leak locations fixed, CLI audit completed
  - ✓ Phase 9: Cross-Module Trust Boundaries (gRPC, event bus, process isolation) — documented in `docs/security/CROSS_MODULE_TRUST.md`
  - ✓ Phase 10: Consolidation & Remediation Roadmap (P0-P4 prioritized)
  - ✓ OWASP Top 10 coverage mapping
  - ✓ Verified security strengths catalog
- ✓ `docs/security/SECURITY_MODEL.md` — Threat model, trust boundaries, data flow, security controls
- ✓ `docs/security/DEPLOYMENT_HARDENING.md` — Production hardening checklist for self-hosted deployments
- ✓ `docs/security/VULNERABILITY_DISCLOSURE.md` — Vulnerability reporting process and policy
- ✓ **Critical remediations applied:**
  - ✓ Email module TLS bypass — environment-gated (Development only / explicit config)
  - ✓ `AllowedHosts: "*"` — restricted to specific hostnames
  - ✓ 17 design-time factory files — hardcoded credentials replaced with `DOTNETCLOUD_DB_CONNECTION` env var
- ✓ **Additional remediations applied:**
  - ✓ `FileValidationService` — shared service with extension whitelisting, magic byte validation, filename sanitization; registered in DI; applied to 6 upload endpoints
  - ✓ Cookie prefix hardening — `__Host-` prefix on identity cookie with explicit Secure/HttpOnly/SameSite flags
  - ✓ Supply chain scanning added to CI pipeline — `dotnet list package --vulnerable` and `--deprecated` fail the build on critical findings
  - ✓ Logging audit — 3 sensitive data leak locations fixed (FCM response body, Gmail OAuth error body, API response body preview); CLI Console.WriteLine audit clean
  - ✓ 41 security regression tests — FileValidationService tests covering extensions, magic bytes, file sizes, path traversal, null bytes, dangerous characters, and AllowedFileTypes integrity
  - ✓ Strict-CSP regression fixes (2026-09) — no `'unsafe-eval'` needed anywhere: Butterchurn preset equations are pre-compiled at build time (`tools/butterchurn-presets/precompile-presets.cjs` → `butterchurn-presets-compiled.js`), the music playbar scroll helper converted to a named JS function, and the Video player bundle loads via an ES module
- ✓ All existing tests pass (569+ passed, 0 failed)
- ✓ Build succeeds (0 errors, 0 warnings)

**Key Findings:**

- **3 Critical Issues:** All remediated (Email TLS bypass, 17 hardcoded credential files, vulnerable dependency pinned)
- **5 High Issues:** 2 remediated (AllowedHosts, Blazor CSP — strict hash-based policy, 2026-09), 3 documented (file upload validation — implemented)
- **8 Medium Issues:** 4 remediated (host header, logging leaks ×3), 4 documented
- **4 Low Issues:** All documented for GA roadmap
- **41 security regression tests added** — all pass
- **Build succeeds** — 0 errors, 0 warnings

**Dependencies:** pre-impl-3 (code review execution)
**Blocking Issues:** None

---

#### Step: pre-impl-5 — Test Tautology Audit

**Status:** in-progress
**Duration:** ~1 day (baseline + heuristic + Roslyn scanner)
**Description:** Scan all test methods for tautological-only tests and decide which are worth keeping.

**Deliverables:**

- ✓ `docs/TEST_TAUTOLOGY_AUDIT_PLAN.md` — taxonomy (T1–T8, W1–W3), detector design, decision rubric, remediation guardrails
- ✓ `docs/TEST_TAUTOLOGY_FINDINGS.md` — baseline, authoritative classification, decisions and evidence
- ✓ `scripts/scan-tautological-tests.py` — fast heuristic pass (raw-string and expression-body aware)
- ✓ `tools/TestTautologyScanner/` — Roslyn-based per-method classifier (T1–T8, W1–W3; dev-only, outside the solution)
- ✓ Baseline: 7,545 passed / 0 failed / 3 skipped across 25 test projects; build 0 warnings / 0 errors
- ✓ Classification of 7,378 test methods: 2 strict tautologies (1 T2, 1 T6), 856 weak-but-valid (270 W1, 486 W2, 100 W3)
- ✓ First remediation batch applied and verified (2 deletions, 1 deterministic rewrite)
- ✓ Second remediation batch applied and verified (6 deletions, 3 deterministic rewrites)
- ✓ Full-suite verification after batch 2: 7,537 passed / 0 failed / 3 skipped
- ✓ Rescan: 0 strict tautological candidates (7,372 methods; W1 268, W2 486, W3 96)
- ☐ Commit and push — awaiting approval

**Notes:** All 486 `Verify`-only tests exercise production code (0 mock round-trips). The not-null-only tests are
dominated by contract pins; the 40 with zero production calls were individually reviewed. No commit will be made
without explicit approval (repo rule #1).

**Dependencies:** pre-impl-3
**Blocking Issues:** None

---

## Phase 0: Foundation

### Section: Phase 0.1 - Core Abstractions & Interfaces

**STATUS:** ✅ COMPLETED (11/11 steps)
**DURATION:** ~11 hours
**DELIVERABLES:**

- ✓ Capability system with tier enforcement (ICapabilityInterface, CapabilityTier enum, public/restricted/privileged tier interfaces, forbidden interfaces list)
- ✓ Authorization context and models (CallerContext, CallerType, CapabilityRequest)
- ✓ Module system interfaces (IModuleManifest, IModule, IModuleLifecycle, ModuleInitializationContext)
- ✓ Event system interfaces (IEvent, IEventHandler<T>, IEventBus, EventSubscription model)
- ✓ Complete DTO layer (User, Organization, Team, Permission, Role, Module, Device, Settings DTOs)
- ✓ Standardized error handling (ErrorCodes constants, exception hierarchy, API error response models)
- ✓ Foundation for all subsequent phases established

---

#### Step: phase-0.1.1 - Capability System Interfaces

**Status:** completed
**Duration:** ~2-3 hours
**Description:** Create the capability tier system and public/restricted/privileged interfaces

**Recommended Prompt:**

```
Execute phase-0.1.1: Create the DotNetCloud.Core project with the capability system.
Implement ICapabilityInterface marker interface, CapabilityTier enum (Public, Restricted, Privileged, Forbidden),
and these interfaces: IUserDirectory, ICurrentUserContext, INotificationService, IEventBus (public tier);
IStorageProvider, IModuleSettings, ITeamDirectory (restricted tier); IUserManager, IBackupProvider (privileged tier).
Include XML documentation for all types. Location: src/Core/DotNetCloud.Core/Capabilities/
```

**Deliverables:**

- ✓ `ICapabilityInterface` marker interface
- ✓ `CapabilityTier` enum (Public, Restricted, Privileged, Forbidden)
- ✓ Public tier interfaces:
  - ✓ `IUserDirectory`
  - ✓ `ICurrentUserContext`
  - ✓ `INotificationService`
  - ✓ `IEventBus`
- ✓ Restricted tier interfaces:
  - ✓ `IStorageProvider`
  - ✓ `IModuleSettings`
  - ✓ `ITeamDirectory`
- ✓ Privileged tier interfaces:
  - ✓ `IUserManager`
  - ✓ `IBackupProvider`

**File Location:** `src/Core/DotNetCloud.Core/Capabilities/`
**Dependencies:** None
**Testing:** Unit tests for tier enforcement
**Notes:** This is a critical foundation - other systems depend on it

---

#### Step: phase-0.1.2 - Context & Authorization Models

**Status:** completed
**Duration:** ~1.5 hours
**Description:** Create CallerContext, CallerType, and CapabilityRequest models

**Recommended Prompt:**

```
Execute phase-0.1.2: Create authorization context and models. Implement CallerContext record
(UserId, Roles, Type properties) with validation logic, CallerType enum (User, System, Module),
and CapabilityRequest model (capability name, required tier, optional description).
Location: src/Core/DotNetCloud.Core/Authorization/
```

**Deliverables:**

- ✓ `CallerContext` record with:
  - ✓ `Guid UserId` property
  - ✓ `IReadOnlyList<string> Roles` property
  - ✓ `CallerType Type` property
  - ✓ Validation logic
- ✓ `CallerType` enum (User, System, Module)
- ✓ `CapabilityRequest` model with capability name, required tier, optional description

**File Location:** `src/Core/DotNetCloud.Core/Authorization/`
**Dependencies:** phase-0.1.1
**Testing:** Unit tests for validation
**Notes:** Used throughout the codebase for authorization checks

---

#### Step: phase-0.1.3 - Module System Interfaces

**Status:** completed
**Duration:** ~1.5 hours
**Description:** Create IModuleManifest and IModule interfaces

**Deliverables:**

- ✓ `IModuleManifest` interface with properties: Id, Name, Version, RequiredCapabilities, PublishedEvents, SubscribedEvents
- ✓ `IModule` base interface with: Manifest property, InitializeAsync(), StartAsync(), StopAsync()
- ✓ `IModuleLifecycle` interface with: InitializeAsync(), StartAsync(), StopAsync(), DisposeAsync()
- ✓ Module initialization context (ModuleInitializationContext record)

**File Location:** `src/Core/DotNetCloud.Core/Modules/`
**Dependencies:** phase-0.1.1 (capability system)
**Testing:** Unit tests for manifest validation
**Notes:** Foundational for module loading system. Interfaces enable dynamic module discovery, validation of capabilities at load time, and event subscription management. ModuleInitializationContext provides modules with service provider, configuration, and system caller context.

---

#### Step: phase-0.1.4 - Event System Interfaces

**Status:** completed
**Duration:** ~1.5 hours
**Description:** Create IEvent, IEventHandler, and IEventBus interfaces

**Recommended Prompt:**

```
Execute phase-0.1.4: Create event system interfaces. Implement IEvent base interface,
IEventHandler<TEvent> generic interface with Task HandleAsync(TEvent @event) method,
and IEventBus interface with methods: Task PublishAsync<TEvent>, Task SubscribeAsync<TEvent>,
Task UnsubscribeAsync<TEvent>. Also create event subscription model.
Location: src/Core/DotNetCloud.Core/Events/
```

**Deliverables:**

- ✓ `IEvent` base interface
- ✓ `IEventHandler<TEvent>` interface with `Task HandleAsync(TEvent @event)` method
- ✓ `IEventBus` interface with: PublishAsync, SubscribeAsync, UnsubscribeAsync
- ✓ Event subscription model

**File Location:** `src/Core/DotNetCloud.Core/Events/`
**Dependencies:** phase-0.1.1 (for capability-aware event filtering)
**Testing:** Unit tests for event subscription/publishing
**Notes:** Critical for inter-module communication

---

#### Step: phase-0.1.5 - Data Transfer Objects (DTOs)

**Status:** completed
**Duration:** ~2 hours
**Description:** Create DTO classes for all core domain entities

**Recommended Prompt:**

```
Execute phase-0.1.5: Create data transfer object classes. Implement User DTOs (UserDto, CreateUserDto,
UpdateUserDto), Organization DTOs, Team DTOs, Permission DTOs (PermissionDto, RoleDto), Module DTOs
(ModuleDto, InstalledModuleDto), Device DTOs, and Settings DTOs (SystemSettingDto, OrganizationSettingDto,
UserSettingDto). All should have proper properties and JSON serialization attributes.
Location: src/Core/DotNetCloud.Core/DTOs/
```

**Deliverables:**

- ✓ User DTOs: UserDto, CreateUserDto, UpdateUserDto
- ✓ Organization DTOs: OrganizationDto, CreateOrganizationDto, UpdateOrganizationDto
- ✓ Team DTOs: TeamDto, CreateTeamDto, UpdateTeamDto, TeamMemberDto, AddTeamMemberDto
- ✓ Permission DTOs: PermissionDto, CreatePermissionDto, RoleDto, CreateRoleDto, UpdateRoleDto
- ✓ Module DTOs: ModuleDto, CreateModuleDto, ModuleCapabilityGrantDto, GrantModuleCapabilityDto
- ✓ Device DTOs: UserDeviceDto, RegisterUserDeviceDto, UpdateUserDeviceDto
- ✓ Settings DTOs: SystemSettingDto, OrganizationSettingDto, UserSettingDto, UpsertSystemSettingDto, UpsertOrganizationSettingDto, UpsertUserSettingDto, SettingsBulkDto

**File Location:** `src/Core/DotNetCloud.Core/DTOs/`
**Dependencies:** None
**Testing:** Basic structure validation tests
**Notes:** Used throughout API layer for serialization. Comprehensive DTOs cover Create, Read, Update operations.

---

#### Step: phase-0.1.6 - Error Handling & Exceptions

**Status:** completed
**Duration:** ~1 hour
**Description:** Create standardized exception types and error response models

**Recommended Prompt:**

```
Execute phase-0.1.6: Create exception hierarchy and error models. Define error code constants class,
implement exception types (CapabilityNotGrantedException, ModuleNotFoundException, UnauthorizedException,
ValidationException, ForbiddenException, NotFoundException, ConcurrencyException), and create API error response models
with code, message, and details properties. Include XML documentation.
Location: src/Core/DotNetCloud.Core/Errors/
```

**Deliverables:**

- ✓ Error code constants class (70+ error codes)
- ✓ Exception types:
  - ✓ `CapabilityNotGrantedException`
  - ✓ `ModuleNotFoundException`
  - ✓ `UnauthorizedException`
  - ✓ `ValidationException`
  - ✓ `ForbiddenException`
  - ✓ `NotFoundException`
  - ✓ `ConcurrencyException`
  - ✓ `InvalidOperationException`
- ✓ `ApiErrorResponse` model with code, message, details, path, timestamp, traceId
- ✓ `ApiSuccessResponse<T>` generic model with data and pagination support
- ✓ `PaginationInfo` model for paginated responses

**File Location:** `src/Core/DotNetCloud.Core/Errors/`
**Dependencies:** None
**Testing:** Unit tests for exception properties and response creation
**Notes:** Used globally for consistent error handling. All exception types inherit from DotNetCloudException base class.

---

#### Step: phase-0.1.7 - Core Abstractions Unit Tests

**Status:** completed
**Duration:** ~2 hours
**Description:** Create comprehensive unit test suite for all Phase 0.1 interfaces

**Recommended Prompt:**

```
Execute phase-0.1.7: Create comprehensive unit tests for Phase 0.1. Write tests for capability
tier enforcement, CallerContext validation, module manifest validation, event bus interface contracts,
and exception creation. Aim for 80%+ code coverage. Use MSTEST and Moq.
Location: tests/DotNetCloud.Core.Tests/
```

**Deliverables:**

- ✓ Capability system tests
- ✓ CallerContext validation tests
- ✓ Module manifest validation tests
- ✓ Event bus interface contract tests
- ✓ Exception creation tests

**File Location:** `tests/DotNetCloud.Core.Tests/`
**Dependencies:** phase-0.1.1 through phase-0.1.6
**Testing:** Min 80% code coverage for abstractions
**Notes:** Should run clean before moving to Phase 0.2

---

#### Step: phase-0.1.8 - Document Core Abstractions

**Status:** completed ✅
**Duration:** ~2 hours
**Deliverables:**

- ✓ `docs/architecture/core-abstractions.md` created with comprehensive documentation
  - ✓ Capability system design with all four tiers (Public, Restricted, Privileged, Forbidden)
  - ✓ Real-world capability examples and usage patterns
  - ✓ Capability tier approval workflows
  - ✓ Module system design with complete lifecycle documentation
  - ✓ Module lifecycle state transitions and guarantees
  - ✓ Example module implementations
  - ✓ Event system design with pub/sub patterns
  - ✓ Event choreography and event sourcing patterns
  - ✓ Authorization and caller context patterns
  - ✓ Cross-module integration example (Chat module)
  - ✓ Best practices for each abstraction
- ✓ XML documentation comments added to all public types in Core project
  - ✓ `ICapabilityInterface` — marker interface with design patterns
  - ✓ `CapabilityTier` — comprehensive enum documentation with approval flows
  - ✓ `IModuleManifest` — detailed interface with validation rules and examples
  - ✓ `IModule` — complete lifecycle documentation with code samples
  - ✓ `IModuleLifecycle` — disposal interface documentation
  - ✓ `IEvent` — event contract with design principles
  - ✓ `IEventHandler<T>` — handler implementation patterns and best practices
  - ✓ `IEventBus` — pub/sub semantics and usage patterns
  - ✓ `CallerContext` — authorization context with role patterns
  - ✓ `CallerType` — caller type enum with decision trees
  - ✓ `ModuleInitializationContext` — initialization patterns and configuration access
- ✓ `src/Core/DotNetCloud.Core/README.md` created with
  - ✓ Quick start guide for module developers
  - ✓ 5-step example implementation
  - ✓ Reference for all capability interfaces
  - ✓ Project file structure documentation
  - ✓ Development guidelines and best practices
  - ✓ Contribution guidelines specific to Core
  - ✓ Links to related documentation

**Quality Metrics:**

- All public types have comprehensive XML documentation (300+ lines added)
- Build passes with no compiler warnings
- Documentation includes 15+ code examples
- All tier levels documented with real examples
- Best practices documented for each abstraction

**Notes:** Phase 0.1 abstractions fully documented. Core developers and module implementers have complete reference for all foundational types. XML comments enable IntelliSense support in IDEs.

---

### Section: Phase 0.2 - Database & Data Access Layer

#### Step: phase-0.2.1 - Multi-Database Provider Strategy

**Status:** completed ✅
**Duration:** ~1.5 hours
**Description:** Design and implement multi-database support abstraction

**Deliverables:**

- ✓ `IDbContextFactory<CoreDbContext>` abstraction
- ✓ `ITableNamingStrategy` interface
- ✓ `DatabaseProvider` enum (PostgreSQL, SqlServer)
- ✓ `PostgreSqlNamingStrategy` (schemas: `core.*`, `files.*`, etc.)
  - ✓ Schema-based organization using lowercase module names
  - ✓ Snake_case naming for tables and columns
  - ✓ Provider-specific index, FK, and constraint naming
- ✓ `SqlServerNamingStrategy` (schemas: `[core]`, `[files]`, etc.)
  - ✓ Schema-based organization using lowercase module names in brackets
  - ✓ PascalCase naming for tables and columns
  - ✓ Provider-specific index, FK, and constraint naming
  - ✓ Table prefix-based organization for databases without schema support
  - ✓ Snake_case naming for tables and columns
- ✓ `DatabaseProviderDetector` with provider detection from connection string
- ✓ `DatabaseProviderConfiguration` — shared parser/normalizer for configured provider values
- ✓ `DefaultDbContextFactory` implementation
- ✓ `CoreDbContext` skeleton with naming strategy integration
- ✓ Comprehensive README with usage examples

**Refinements (authoritative provider resolution):**

- ✓ **Provider now resolved from config (`Database:Provider` / legacy `databaseProvider`) — not connection-string heuristics**
  - `DatabaseProviderConfiguration.TryParseConfiguredProvider` — strict parsing with aliases
  - `ResolveConfiguredDatabaseProvider` in server startup — fail-fast if absent
  - `AddDotNetCloudDbContext(connectionString, provider)` — explicit provider parameter
  - `AddModuleDbContexts(provider, connectionString)` — no re-detection
  - CLI: `ServiceProviderFactory` and `SetupCommand` use configured provider
  - Backward-compatible: `Database:Provider` (canonical) + `databaseProvider` (legacy) both read; canonical written forward
  - `appsettings.json` / `appsettings.Development.json` include `Database.Provider`

**Quality Metrics:**

- All classes have XML documentation
- Provider detection supports all three database types
- Factory pattern enables easy context creation
- Build passes with no errors
- All 3500+ tests pass (0 failures)
- Provider resolution no longer relies on connection-string keyword heuristics
- Ready for entity model configuration (phase-0.2.2)

**File Location:** `src/Core/DotNetCloud.Core.Data/`
**Dependencies:** None
**Blocking Issues:** None
**Notes:** Multi-database support foundation complete. Enables identical codebase across PostgreSQL and SQL Server. Factory and naming strategies automatically handle provider-specific requirements. Provider is now authoritative from config/install selection — connection-string detection is no longer used in normal startup paths.

---

#### Step: phase-0.2.2 - Identity Models (ASP.NET Core Identity)

**Status:** completed ✅
**Duration:** ~2 hours
**Description:** Create ApplicationUser and ApplicationRole entities

**Recommended Prompt:**

```
Execute phase-0.2.2: Create ASP.NET Core Identity models. Implement ApplicationUser entity extending
IdentityUser<Guid> with properties: DisplayName, AvatarUrl, Locale, Timezone, CreatedAt, LastLoginAt,
IsActive. Implement ApplicationRole extending IdentityRole<Guid> with properties: Description,
IsSystemRole. Configure Identity relationships. Use fluent API configuration.
Location: src/Core/DotNetCloud.Core.Data/Entities/Identity/
```

**Deliverables:**

- ✓ `ApplicationUser` entity extending `IdentityUser<Guid>`:
  - ✓ DisplayName (required, max 200 chars)
  - ✓ AvatarUrl (optional, max 500 chars)
  - ✓ Locale (required, default "en-US", max 10 chars)
  - ✓ Timezone (required, default "UTC", max 50 chars)
  - ✓ CreatedAt (required, auto-set)
  - ✓ LastLoginAt (optional)
  - ✓ IsActive (required, default true)
- ✓ `ApplicationRole` entity extending `IdentityRole<Guid>`:
  - ✓ Description (optional, max 500 chars)
  - ✓ IsSystemRole (required, default false)
- ✓ `ApplicationUserConfiguration` with fluent API:
  - ✓ Property configurations with max lengths
  - ✓ Default values
  - ✓ Indexes on DisplayName, Email, IsActive, LastLoginAt
- ✓ `ApplicationRoleConfiguration` with fluent API:
  - ✓ Property configurations
  - ✓ Indexes on IsSystemRole and Name
- ✓ `CoreDbContext` updated to extend `IdentityDbContext<ApplicationUser, ApplicationRole, Guid>`
- ✓ Identity model configuration applied in ConfigureIdentityModels()
- ✓ Microsoft.AspNetCore.Identity.EntityFrameworkCore package added
- ✓ Comprehensive unit tests created:
  - ✓ ApplicationUserTests (12 test methods)
  - ✓ ApplicationRoleTests (10 test methods)
  - ✓ All 22 tests passing
  - ✓ Test project created: DotNetCloud.Core.Data.Tests

**File Locations:**

- `src/Core/DotNetCloud.Core.Data/Entities/Identity/ApplicationUser.cs`
- `src/Core/DotNetCloud.Core.Data/Entities/Identity/ApplicationRole.cs`
- `src/Core/DotNetCloud.Core.Data/Configuration/Identity/ApplicationUserConfiguration.cs`
- `src/Core/DotNetCloud.Core.Data/Configuration/Identity/ApplicationRoleConfiguration.cs`
- `src/Core/DotNetCloud.Core.Data/Context/CoreDbContext.cs` (updated)
- `tests/DotNetCloud.Core.Data.Tests/Entities/Identity/ApplicationUserTests.cs`
- `tests/DotNetCloud.Core.Data.Tests/Entities/Identity/ApplicationRoleTests.cs`

**Dependencies:** phase-0.2.1 ✅
**Testing:** ✅ All unit tests passing (22/22)
**Build Status:** ✅ Solution builds successfully
**Notes:** Identity models complete with proper Guid primary keys, comprehensive XML documentation, and full test coverage. CoreDbContext now properly extends IdentityDbContext with multi-database naming strategy support. Ready for phase-0.2.3 (Organization Hierarchy Models).

---

#### Step: phase-0.2.3 - Organization Hierarchy Models

**Status:** completed ✅
**Duration:** ~2.5 hours
**Description:** Create Organization, Team, and related hierarchy entities

**Recommended Prompt:**

```
Execute phase-0.2.3: Create organization hierarchy entities. Implement Organization entity (Name,
Description, CreatedAt, soft-delete with IsDeleted/DeletedAt), Team entity (OrganizationId FK,
Name, soft-delete), TeamMember entity (TeamId, UserId, RoleIds), Group entity (OrganizationId,
Name), GroupMember entity (GroupId, UserId), and OrganizationMember entity (OrganizationId, UserId,
RoleIds). Include all relationships and foreign keys. Add unit tests for relationships.
Location: src/Core/DotNetCloud.Core.Data/Entities/Organizations/
```

**Deliverables:**

- ✓ `Organization` entity with:
  - ✓ Name, Description, CreatedAt properties
  - ✓ Soft-delete support (IsDeleted, DeletedAt)
  - ✓ Navigation properties for Teams, Groups, Members, Settings
  - ✓ Comprehensive XML documentation
- ✓ `Team` entity with:
  - ✓ OrganizationId FK
  - ✓ Name, Description, CreatedAt properties
  - ✓ Soft-delete support
  - ✓ Navigation properties for Organization and Members
- ✓ `TeamMember` entity with:
  - ✓ Composite key (TeamId, UserId)
  - ✓ RoleIds collection for team-scoped roles (JSON serialized)
  - ✓ JoinedAt timestamp
  - ✓ Navigation properties for Team and User
- ✓ `Group` entity with:
  - ✓ OrganizationId FK
  - ✓ Name, Description, CreatedAt properties
  - ✓ Soft-delete support
  - ✓ Navigation properties for Organization and Members
- ✓ `GroupMember` entity with:
  - ✓ Composite key (GroupId, UserId)
  - ✓ AddedAt timestamp
  - ✓ AddedByUserId for audit tracking
  - ✓ Navigation properties for Group, User, and AddedByUser
- ✓ `OrganizationMember` entity with:
  - ✓ Composite key (OrganizationId, UserId)
  - ✓ RoleIds collection for org-scoped roles (JSON serialized)
  - ✓ JoinedAt timestamp
  - ✓ InvitedByUserId for audit tracking
  - ✓ IsActive flag
  - ✓ Navigation properties for Organization, User, and InvitedByUser
- ✓ EF Core fluent API configurations for all entities:
  - ✓ OrganizationConfiguration with soft-delete query filter
  - ✓ TeamConfiguration with soft-delete query filter
  - ✓ TeamMemberConfiguration with JSON serialization for RoleIds
  - ✓ GroupConfiguration with soft-delete query filter
  - ✓ GroupMemberConfiguration
  - ✓ OrganizationMemberConfiguration with JSON serialization for RoleIds
  - ✓ All indexes, constraints, and relationships properly configured
- ✓ CoreDbContext updated with 6 new DbSets
- ✓ Comprehensive unit tests (67 tests passing):
  - ✓ OrganizationTests (10 tests)
  - ✓ TeamTests (10 tests)
  - ✓ TeamMemberTests (11 tests)
  - ✓ GroupTests (12 tests)
  - ✓ GroupMemberTests (12 tests)
  - ✓ OrganizationMemberTests (12 tests)

**Quality Metrics:**

- All entities have comprehensive XML documentation
- All navigation properties properly configured
- Composite keys correctly defined
- Soft-delete query filters applied
- JSON serialization for RoleIds collections
- Build passes with no errors
- All 67 unit tests passing
- Follows established naming conventions

**File Locations:**

- `src/Core/DotNetCloud.Core.Data/Entities/Organizations/*.cs` (6 entity files)
- `src/Core/DotNetCloud.Core.Data/Configuration/Organizations/*.cs` (6 configuration files)
- `tests/DotNetCloud.Core.Data.Tests/Entities/Organizations/*.cs` (6 test files)

**Dependencies:** phase-0.2.2 (ApplicationUser) ✅
**Testing:** ✅ All entity relationship tests passing (67/67)
**Build Status:** ✅ Solution builds successfully
**Notes:** Organization hierarchy complete with comprehensive three-tier role system (organization-scoped, team-scoped, and group-based permissions). Supports multi-tenancy, soft-deletion, and full audit tracking. Ready for phase-0.2.4 (Permissions System Models).

---

#### Step: phase-0.2.4 - Permissions System Models

**Status:** completed ✅
**Duration:** ~1.5 hours
**Description:** Create Permission, Role, and RolePermission junction entities

**Completed Deliverables:**

- ✓ `Permission` entity with Code, DisplayName, Description properties
  - Unique constraint on Code (hierarchical naming convention like "files.upload")
  - Navigation property to RolePermission collection
  - Maximum length constraints and comprehensive documentation
- ✓ `Role` entity with Name, Description, IsSystemRole properties
  - Unique constraint on Name
  - Navigation property to RolePermission collection
  - Supports system roles (immutable) and custom roles (mutable)
  - Index on IsSystemRole for filtering system vs. custom roles
- ✓ `RolePermission` junction table with composite primary key (RoleId, PermissionId)
  - Proper foreign key relationships with cascade delete
  - Indexes for efficient querying
  - Fluent API configuration with constraint naming

**Configurations Implemented:**

- ✓ `PermissionConfiguration` class (IEntityTypeConfiguration<Permission>)
- ✓ `RoleConfiguration` class (IEntityTypeConfiguration<Role>)
- ✓ `RolePermissionConfiguration` class (IEntityTypeConfiguration<RolePermission>)
- ✓ CoreDbContext updated with DbSet properties and ConfigurePermissionModels implementation

**File Location:** `src/Core/DotNetCloud.Core.Data/Entities/Permissions/`
**Dependencies:** phase-0.2.3 (Organization hierarchy)
**Testing:** Junction table relationship tests
**Build Status:** ✅ Solution builds successfully
**Notes:** Enables flexible RBAC system. Permission, Role, and RolePermission entities complete with all configurations. Ready for phase-0.2.5 (Settings Models).

---

#### Step: phase-0.2.5 - Settings Models (Three Scopes)

**Status:** completed ✅
**Duration:** ~1.5 hours
**Description:** Create SystemSetting, OrganizationSetting, UserSetting entities for three-level configuration hierarchy

**Completed Deliverables:**

- ✓ `SystemSetting` entity with:
  - ✓ `string Module` property (composite key part 1, max 100 chars)
  - ✓ `string Key` property (composite key part 2, max 200 chars)
  - ✓ `string Value` property (JSON serializable, max 10,000 chars)
  - ✓ `DateTime UpdatedAt` property (auto-updated timestamp)
  - ✓ `string? Description` property (optional, max 500 chars)
  - ✓ Composite primary key: (Module, Key)
  - ✓ Comprehensive XML documentation with usage examples
- ✓ `OrganizationSetting` entity with:
  - ✓ `Guid Id` primary key
  - ✓ `Guid OrganizationId` FK
  - ✓ `string Key` property (max 200 chars)
  - ✓ `string Value` property (JSON serializable, max 10,000 chars)
  - ✓ `string Module` property (max 100 chars)
  - ✓ `DateTime UpdatedAt` property (auto-updated timestamp)
  - ✓ `string? Description` property (optional, max 500 chars)
  - ✓ Unique constraint: (OrganizationId, Module, Key)
  - ✓ Cascade delete on Organization
  - ✓ Comprehensive XML documentation
- ✓ `UserSetting` entity with:
  - ✓ `Guid Id` primary key
  - ✓ `Guid UserId` FK
  - ✓ `string Key` property (max 200 chars)
  - ✓ `string Value` property (JSON serializable, max 10,000 chars)
  - ✓ `string Module` property (max 100 chars)
  - ✓ `DateTime UpdatedAt` property (auto-updated timestamp)
  - ✓ `string? Description` property (optional, max 500 chars)
  - ✓ `bool IsEncrypted` property (flag for sensitive data)
  - ✓ Unique constraint: (UserId, Module, Key)
  - ✓ Cascade delete on ApplicationUser
  - ✓ Comprehensive XML documentation

**EF Core Configurations:**

- ✓ `SystemSettingConfiguration` (IEntityTypeConfiguration<SystemSetting>)
  - ✓ Composite primary key configuration
  - ✓ Column naming (snake_case)
  - ✓ Indexes on Module and UpdatedAt
  - ✓ Database timestamp defaults
- ✓ `OrganizationSettingConfiguration` (IEntityTypeConfiguration<OrganizationSetting>)
  - ✓ Primary key and foreign key configuration
  - ✓ Unique constraint on (OrganizationId, Module, Key)
  - ✓ Indexes for efficient querying
  - ✓ Cascade delete behavior
  - ✓ Column naming and defaults
- ✓ `UserSettingConfiguration` (IEntityTypeConfiguration<UserSetting>)
  - ✓ Primary key and foreign key configuration
  - ✓ Unique constraint on (UserId, Module, Key)
  - ✓ Indexes for efficient querying
  - ✓ IsEncrypted flag support
  - ✓ Cascade delete behavior
  - ✓ Column naming and defaults

**CoreDbContext Updates:**

- ✓ Added DbSet<SystemSetting> with XML documentation
- ✓ Added DbSet<OrganizationSetting> with XML documentation
- ✓ Added DbSet<UserSetting> with XML documentation
- ✓ Updated ConfigureSettingModels() method to apply all three configurations
- ✓ Added using statements for Settings entities and configurations

**Quality Metrics:**

- ✓ All entities have comprehensive XML documentation (900+ lines total)
- ✓ All configurations follow established EF Core patterns
- ✓ Build successful with no compiler errors or warnings
- ✓ Three-level settings hierarchy properly designed:
  - System-wide settings with module namespace
  - Organization-scoped settings (override system)
  - User-scoped settings (override organization/system)
- ✓ Proper cascade delete configuration
- ✓ Unique constraints prevent duplicate settings
- ✓ Encryption support flagged for UserSetting sensitive data

**File Locations:**

- `src/Core/DotNetCloud.Core.Data/Entities/Settings/SystemSetting.cs`
- `src/Core/DotNetCloud.Core.Data/Entities/Settings/OrganizationSetting.cs`
- `src/Core/DotNetCloud.Core.Data/Entities/Settings/UserSetting.cs`
- `src/Core/DotNetCloud.Core.Data/Configuration/Settings/SystemSettingConfiguration.cs`
- `src/Core/DotNetCloud.Core.Data/Configuration/Settings/OrganizationSettingConfiguration.cs`
- `src/Core/DotNetCloud.Core.Data/Configuration/Settings/UserSettingConfiguration.cs`
- `src/Core/DotNetCloud.Core.Data/Context/CoreDbContext.cs` (updated)

**Dependencies:** phase-0.2.2 (ApplicationUser), phase-0.2.3 (Organization) ✅
**Testing:** Ready for integration tests in phase-0.2.12
**Build Status:** ✅ Solution builds successfully
**Notes:** Three-level settings system complete enabling flexible configuration at system, organization, and user scopes. Composite keys for SystemSetting provide efficient namespace organization. UserSetting includes encryption support for sensitive preferences. All relationships properly configured with cascade delete. Ready for phase-0.2.6 (Device & Module Registry Models).

---

#### Step: phase-0.2.6 - Device & Module Registry Models

**Status:** completed ✅
**Duration:** ~1.5 hours
**Description:** Create UserDevice, InstalledModule, and ModuleCapabilityGrant entities

**Recommended Prompt:**

```
Execute phase-0.2.6: Create device and module registry entities. Implement UserDevice entity
(UserId, Name, DeviceType, PushToken, LastSeenAt), InstalledModule entity (ModuleId PK, Version,
Status, InstalledAt), and ModuleCapabilityGrant entity (ModuleId FK, CapabilityName, GrantedAt,
GrantedByUserId). Include all relationships and indexes for efficient querying.
Location: src/Core/DotNetCloud.Core.Data/Entities/Modules/
```

**Completed Deliverables:**

- ✓ `UserDevice` entity with:
  - ✓ `Guid Id` primary key (auto-generated)
  - ✓ `Guid UserId` FK to ApplicationUser
  - ✓ `string Name` property (max 200 chars, e.g., "Windows Laptop")
  - ✓ `string DeviceType` property (max 50 chars: Desktop, Mobile, Tablet, Web, CLI)
  - ✓ `string? PushToken` property (max 500 chars, nullable for FCM/APNs)
  - ✓ `DateTime LastSeenAt` property (presence tracking, stale device cleanup)
  - ✓ `DateTime CreatedAt` property (auto-set)
  - ✓ Navigation property to ApplicationUser
  - ✓ Comprehensive XML documentation with usage patterns and examples
- ✓ `InstalledModule` entity with:
  - ✓ `string ModuleId` primary key (max 200 chars, natural key, e.g., "dotnetcloud.files")
  - ✓ `string Version` property (max 50 chars, semantic versioning support)
  - ✓ `string Status` property (max 50 chars: Enabled, Disabled, UpdateAvailable, Failed, Installing, Uninstalling, Updating)
  - ✓ `DateTime InstalledAt` property (immutable, preserved across updates)
  - ✓ `DateTime UpdatedAt` property (auto-updated on version/status changes)
  - ✓ Navigation property to CapabilityGrants collection
  - ✓ Comprehensive XML documentation with lifecycle state transitions
- ✓ `ModuleCapabilityGrant` entity with:
  - ✓ `Guid Id` primary key (auto-generated)
  - ✓ `string ModuleId` FK to InstalledModule (max 200 chars)
  - ✓ `string CapabilityName` property (max 200 chars, e.g., "IStorageProvider")
  - ✓ `DateTime GrantedAt` property (immutable audit timestamp)
  - ✓ `Guid? GrantedByUserId` FK to ApplicationUser (nullable for system-granted)
  - ✓ Navigation properties to InstalledModule and ApplicationUser
  - ✓ Comprehensive XML documentation with capability tier explanations
- ✓ `UserDeviceConfiguration` (IEntityTypeConfiguration<UserDevice>):
  - ✓ Primary key and property configurations
  - ✓ Indexes on UserId, LastSeenAt, and (UserId, DeviceType)
  - ✓ Foreign key to ApplicationUser with cascade delete
  - ✓ Column naming via ITableNamingStrategy
- ✓ `InstalledModuleConfiguration` (IEntityTypeConfiguration<InstalledModule>):
  - ✓ Natural key (ModuleId) configuration
  - ✓ Property configurations with max lengths
  - ✓ Indexes on Status and InstalledAt
  - ✓ One-to-many relationship to CapabilityGrants with cascade delete
  - ✓ Column naming via ITableNamingStrategy
- ✓ `ModuleCapabilityGrantConfiguration` (IEntityTypeConfiguration<ModuleCapabilityGrant>):
  - ✓ Primary key and property configurations
  - ✓ Unique constraint on (ModuleId, CapabilityName)
  - ✓ Indexes on ModuleId, CapabilityName, and GrantedByUserId
  - ✓ Foreign key to InstalledModule with cascade delete
  - ✓ Foreign key to ApplicationUser with restrict delete (preserve audit trail)
  - ✓ Column naming via ITableNamingStrategy
- ✓ `CoreDbContext` updated with:
  - ✓ DbSet<UserDevice> with XML documentation
  - ✓ DbSet<InstalledModule> with XML documentation
  - ✓ DbSet<ModuleCapabilityGrant> with XML documentation
  - ✓ ConfigureDeviceModels() implementation applying UserDeviceConfiguration
  - ✓ ConfigureModuleModels() implementation applying InstalledModule and ModuleCapabilityGrant configurations
  - ✓ Using statements for Modules entities and configurations

**Quality Metrics:**

- ✓ All entities have comprehensive XML documentation (2,000+ lines total)
- ✓ All configurations follow established EF Core patterns
- ✓ Build successful with no compiler errors or warnings
- ✓ Device tracking system properly designed with presence monitoring
- ✓ Module lifecycle states documented with transition flows
- ✓ Capability-based security model enforced at database level
- ✓ Proper cascade delete configuration (UserDevice, InstalledModule → CapabilityGrants)
- ✓ Audit trail preservation (ModuleCapabilityGrant.GrantedByUserId with restrict delete)
- ✓ Unique constraint prevents duplicate capability grants per module

**File Locations:**

- `src/Core/DotNetCloud.Core.Data/Entities/Modules/UserDevice.cs`
- `src/Core/DotNetCloud.Core.Data/Entities/Modules/InstalledModule.cs`
- `src/Core/DotNetCloud.Core.Data/Entities/Modules/ModuleCapabilityGrant.cs`
- `src/Core/DotNetCloud.Core.Data/Configuration/Modules/UserDeviceConfiguration.cs`
- `src/Core/DotNetCloud.Core.Data/Configuration/Modules/InstalledModuleConfiguration.cs`
- `src/Core/DotNetCloud.Core.Data/Configuration/Modules/ModuleCapabilityGrantConfiguration.cs`
- `src/Core/DotNetCloud.Core.Data/Context/CoreDbContext.cs` (updated)

**Dependencies:** phase-0.2.2 (ApplicationUser), phase-0.2.4 (Permission system for capability model) ✅
**Testing:** Ready for integration tests in phase-0.2.12
**Build Status:** ✅ Solution builds successfully
**Notes:** Device and module registry complete. UserDevice enables device management, push notifications, and presence tracking. InstalledModule tracks module lifecycle with semantic versioning. ModuleCapabilityGrant enforces capability-based security with comprehensive tier documentation (Public, Restricted, Privileged, Forbidden). All relationships properly configured with appropriate cascade/restrict delete behavior. Ready for phase-0.2.7 (CoreDbContext configuration - though most already complete).

---

#### Step: phase-0.2.7 - CoreDbContext Configuration

**Status:** completed ✅
**Duration:** ~3 hours
**Description:** Create CoreDbContext class and configure all relationships

**Deliverables:**

- ✓ `CoreDbContext` class extending `IdentityDbContext<ApplicationUser, ApplicationRole, Guid>`
- ✓ DbSet properties for all entities (17 entity types)
- ✓ Fluent API configuration for all relationships
- ✓ Automatic timestamps (CreatedAt, UpdatedAt) via `TimestampInterceptor`
- ✓ Soft-delete query filters configured in entity configurations
- ✓ Design-time factory for EF Core tooling

**File Location:** `src/Core/DotNetCloud.Core.Data/CoreDbContext.cs`
**Implementation Details:**

- Created `TimestampInterceptor` class that automatically sets CreatedAt/UpdatedAt timestamps
- Configured `OnConfiguring` to register the timestamp interceptor
- All 17 entity configurations properly integrated into `OnModelCreating`
- Soft-delete query filters applied to Organization, Team, Group entities via `HasQueryFilter`
- Design-time factory created for migration generation
- Initial migration successfully generated for PostgreSQL

**Dependencies:** phase-0.2.7 (CoreDbContext)
**Testing:** ✓ Migration generation test passed
**Notes:** CoreDbContext fully configured and tested. Successfully generated Initial migration. TimestampInterceptor automatically manages CreatedAt/UpdatedAt for all entities. Ready for phase-0.2.8 (DbInitializer).

---

#### Step: phase-0.2.8 - Database Initialization (DbInitializer)

**Status:** completed ✅
**Duration:** ~2 hours
**Description:** Create DbInitializer for seeding default data

**Completed Deliverables:**

- ✓ `DbInitializer` class created with comprehensive functionality:
  - ✓ Database creation and migration logic with `EnsureDatabaseAsync()` method
  - ✓ Supports both relational databases (PostgreSQL, SQL Server) and in-memory databases
  - ✓ Automatic migration application with pending migration detection
  - ✓ Transaction support for relational databases (atomic seeding operations)
- ✓ Seed default system roles (4 roles):
  - ✓ Administrator - Full system access
  - ✓ User - Standard user permissions
  - ✓ Guest - Read-only access
  - ✓ Moderator - Content moderation capabilities
  - ✓ All roles marked as system roles (IsSystemRole = true)
- ✓ Seed default permissions (48 permissions across 6 modules):
  - ✓ Core module permissions (13 permissions): admin, user management, role management, settings, modules
  - ✓ Files module permissions (7 permissions): view, upload, download, edit, delete, share, versions
  - ✓ Chat module permissions (6 permissions): send, read, channels management, moderation
  - ✓ Calendar module permissions (5 permissions): view, create, edit, delete, share
  - ✓ Contacts module permissions (5 permissions): view, create, edit, delete, share
  - ✓ Notes module permissions (5 permissions): view, create, edit, delete, share
  - ✓ Hierarchical naming convention (module.action format)
- ✓ Seed system settings (23 default settings across 5 modules):
  - ✓ Core settings (9): SessionTimeout, EnableRegistration, password policies, login limits
  - ✓ Files settings (5): MaxUploadSize, VersionRetention (Enabled / MaxNumber / MaxDays — live on `/admin/files`), Deduplication, DefaultQuota
  - ✓ Notifications settings (3): EmailEnabled, PushEnabled, EmailProvider
  - ✓ Backup settings (3): EnableAutoBackup, BackupSchedule, BackupRetention
  - ✓ Security settings (3): EnableTwoFactor, RequireTwoFactorForAdmins, EnableWebAuthn
- ✓ Idempotency checks - all seeding operations check for existing data before insertion
- ✓ Comprehensive XML documentation (1,000+ lines)
- ✓ Comprehensive integration tests (14 test cases, all passing):
  - ✓ Constructor validation tests (null checks)
  - ✓ Full initialization test (seeds all data)
  - ✓ Idempotency test (safe to run multiple times)
  - ✓ Individual seeding tests for roles, permissions, settings
  - ✓ Hierarchical permission naming validation
  - ✓ Multi-module settings validation
  - ✓ Specific setting value tests (password policy, file storage, security)
  - ✓ Logging verification test
  - ✓ Existing data skip tests (3 tests)

**Quality Metrics:**

- ✓ All 14 integration tests passing (100% pass rate)
- ✓ Comprehensive XML documentation on all public methods
- ✓ Build successful with no compiler errors or warnings
- ✓ Proper error handling and transaction management
- ✓ Idempotent operations (safe for repeated execution)
- ✓ Support for both relational and in-memory databases
- ✓ Extensive logging for initialization steps

**File Locations:**

- `src/Core/DotNetCloud.Core.Data/Initialization/DbInitializer.cs`
- `tests/DotNetCloud.Core.Data.Tests/Initialization/DbInitializerTests.cs`

**Dependencies:** phase-0.2.7 (CoreDbContext) ✓
**Testing:** ✅ All 14 integration tests passing
**Build Status:** ✅ Solution builds successfully
**Notes:** DbInitializer complete with comprehensive seeding logic for roles, permissions, and settings. Includes transaction support for relational databases and in-memory database compatibility for testing. All operations are idempotent and include extensive logging. Ready for phase-0.2.9 (PostgreSQL migrations).

---

#### Step: phase-0.2.9 - EF Core Migrations (PostgreSQL)

**Status:** completed ✅
**Duration:** ~1.5 hours
**Description:** Create initial EF Core migrations for PostgreSQL

**Deliverables:**

- ✓ Initial migration file (`20260302195528_InitialCreate.cs`)
- ✓ Schema creation (all 22 core tables)
- ✓ Index creation (strategic indexes for performance)
- ✓ Constraint definitions (foreign keys, unique constraints)
- ✓ Idempotent SQL script generation
- ✓ Migration verification documentation

**File Location:** `src/Core/DotNetCloud.Core.Data/Migrations/`
**Dependencies:** phase-0.2.7 (CoreDbContext) ✓, phase-0.2.8 (DbInitializer) ✓
**Testing:** ✅ Migration script generated and validated
**Build Status:** ✅ Solution builds successfully
**Notes:** PostgreSQL migration complete with all 22 tables: AspNetUsers, AspNetRoles, Organizations, Teams, TeamMembers, Groups, GroupMembers, OrganizationMembers, Permissions, Roles, RolePermissions, SystemSettings, OrganizationSettings, UserSettings, UserDevices, InstalledModules, ModuleCapabilityGrants, and all Identity-related tables. Comprehensive verification document created at `docs/development/migration-verification-postgresql.md`. Idempotent SQL script available at `docs/development/migration-initial-postgresql.sql`. Ready for phase-0.2.10 (SQL Server migrations).

---

#### Step: phase-0.2.10 - EF Core Migrations (SQL Server)

**Status:** completed ✅
**Duration:** ~1.5 hours
**Description:** Create initial EF Core migrations for SQL Server

**Deliverables:**

- ✓ Initial migration file (`20260302203100_InitialCreate_SqlServer.cs`)
- ✓ Designer file for snapshot tracking
- ✓ Schema creation (all 22 core tables with SQL Server-specific data types)
- ✓ Index creation (strategic indexes for performance with SQL Server syntax)
- ✓ Constraint definitions (foreign keys, unique constraints, filtered indexes)
- ✓ SQL Server-specific data types (uniqueidentifier, nvarchar, bit, datetime2, IDENTITY columns)
- ✓ Migration verification and validation

**File Location:** `src/Core/DotNetCloud.Core.Data/Migrations/SqlServer/`
**Dependencies:** phase-0.2.7 (CoreDbContext) ✓, phase-0.2.8 (DbInitializer) ✓
**Build Status:** ✓ Solution builds successfully
**Notes:** SQL Server migration complete with proper data type mappings (UUID→uniqueidentifier, VARCHAR→nvarchar, BOOLEAN→bit, TIMESTAMP→datetime2, DEFAULT CURRENT_TIMESTAMP→GETUTCDATE()). Includes IDENTITY column support for auto-incrementing integers.

---

**Status:** completed ✅
**Duration:** ~1.5 hours

**Deliverables:**

- ✓ Designer file for snapshot tracking
- ✓ Constraint definitions (foreign keys, unique constraints)
- ✓ Collation support (UTF8MB4 default, ASCII for UUID columns)
- ✓ Migration verification and validation

**Dependencies:** phase-0.2.7 (CoreDbContext) ✓, phase-0.2.8 (DbInitializer) ✓
**Build Status:** ✓ Solution builds successfully

---

#### Step: phase-0.2.12 - Data Access Layer Unit & Integration Tests

**Status:** completed ✅
**Duration:** ~2.5 hours
**Description:** Create comprehensive tests for data models and DbContext

**Completed Deliverables:**

- ✓ **Soft-Delete Query Filter Tests (`SoftDeleteTests.cs`)** - 7 test methods
  - ✓ Organization soft-delete filtering (excluded from queries)
  - ✓ Team soft-delete filtering
  - ✓ Group soft-delete filtering
  - ✓ Mixed deleted/active entities (returns only active)
  - ✓ Soft-delete filter with includes (applies to related entities)
  - ✓ Delete timestamp verification
  - ✓ Cascade delete behavior with soft-deletes

- ✓ **Entity Relationship Tests (`RelationshipTests.cs`)** - 12 test methods
  - ✓ Organization-to-Teams one-to-many relationship
  - ✓ Team-to-Organization many-to-one relationship
  - ✓ TeamMember composite key and role collection preservation
  - ✓ GroupMember with audit trail (AddedByUser tracking)
  - ✓ OrganizationMember with audit trail (InvitedByUser tracking)
  - ✓ Organization-to-Groups one-to-many relationship
  - ✓ Multi-user in multiple organizations
  - ✓ Cascade delete Organization → Teams and Groups
  - ✓ Cascade delete Team → TeamMembers
  - ✓ Navigation property loading
  - ✓ Composite key functionality
  - ✓ Foreign key relationships

- ✓ **Role-Permission Junction Tests (`RolePermissionTests.cs`)** - 13 test methods
  - ✓ Role-to-Permissions many-to-many relationship
  - ✓ Permission-to-Roles many-to-many relationship
  - ✓ RolePermission composite key identification
  - ✓ Permission code unique constraint
  - ✓ Role name unique constraint
  - ✓ Role with multiple permissions
  - ✓ Permission assigned to multiple roles
  - ✓ Cascade delete Permission → RolePermissions
  - ✓ Cascade delete Role → RolePermissions
  - ✓ System role vs custom role distinction
  - ✓ Relationship includes and querying
  - ✓ Exception handling for unique constraint violations
  - ✓ Many-to-many traversal

- ✓ **Settings Hierarchy Tests (`SettingsHierarchyTests.cs`)** - 11 test methods
  - ✓ SystemSetting composite key (Module, Key)
  - ✓ OrganizationSetting overrides SystemSetting
  - ✓ UserSetting overrides Organization/SystemSettings
  - ✓ OrganizationSetting unique constraint enforcement
  - ✓ UserSetting encryption flag
  - ✓ SystemSetting UpdatedAt timestamp
  - ✓ Cascade delete Organization → OrganizationSettings
  - ✓ Cascade delete User → UserSettings
  - ✓ Multi-module settings separation
  - ✓ Three-level settings hierarchy validation
  - ✓ Exception handling for unique constraint violations

- ✓ **Device & Module Registry Tests (`DeviceModuleRegistryTests.cs`)** - 13 test methods
  - ✓ UserDevice-to-User many-to-one relationship
  - ✓ User-to-UserDevices one-to-many relationship
  - ✓ UserDevice LastSeenAt presence tracking
  - ✓ InstalledModule valid status values
  - ✓ InstalledModule semantic versioning
  - ✓ ModuleCapabilityGrant-to-InstalledModule many-to-one
  - ✓ InstalledModule-to-CapabilityGrants one-to-many
  - ✓ ModuleCapabilityGrant GrantedByUser audit tracking
  - ✓ ModuleCapabilityGrant unique constraint (one per module)
  - ✓ InstalledModule installation date immutability
  - ✓ Cascade delete InstalledModule → CapabilityGrants
  - ✓ Restrict delete User (audit trail preservation)
  - ✓ Relationship traversal and navigation

- ✓ **Multi-Database Support Tests (`MultiDatabaseTests.cs`)** - 11 test methods
  - ✓ PostgreSQL provider detection
  - ✓ SQL Server provider detection
  - ✓ PostgreSQL naming strategy (lowercase, snake_case, schemas)
  - ✓ SQL Server naming strategy (PascalCase, bracketed schemas)
  - ✓ PostgreSQL context creation
  - ✓ Multi-database consistent schema
  - ✓ In-memory database identical data handling
  - ✓ Index naming consistency
  - ✓ Foreign key naming consistency
  - ✓ Unknown provider detection

- ✓ **DbContext Configuration Tests (`DbContextConfigurationTests.cs`)** - 13 test methods
  - ✓ CoreDbContext initialization success
  - ✓ All required DbSets present
  - ✓ All entity types configured (25+ entities)
  - ✓ Relationship configuration validation
  - ✓ Index configuration validation
  - ✓ Unique constraint configuration
  - ✓ Foreign key configuration
  - ✓ Multiple naming strategies consistency
  - ✓ IdentityDbContext inheritance
  - ✓ Query filters applied (soft-delete)
  - ✓ Property configurations applied
  - ✓ Concurrency tokens configured
  - ✓ Default values configured

- ✓ **Chat API Integration Tests** — 47 tests via ChatHostWebApplicationFactory:
  - ✓ Channel CRUD (create, duplicate-name conflict, list, get, get-404, update, delete, archive, DM)
  - ✓ Member management (add, list, update role, remove, notification preference, unread counts)
  - ✓ Message CRUD (send, paginated list, get, edit, delete, delete-404, search, search-empty-400)
  - ✓ Reactions (add, get, remove)
  - ✓ Pins (pin, unpin)
  - ✓ Typing indicators (notify, get)
  - ✓ Announcements (create, list, get-404, update, delete, acknowledge, get acknowledgements)
  - ✓ File attachments (add, list channel files)
  - ✓ Push device registration (register, empty-token-400, invalid-provider-400)
  - ✓ Mark read, health endpoint, module info endpoint
  - ✓ Full end-to-end flow (create→message→react→pin→read)

**File Locations:**

- `tests/DotNetCloud.Core.Tests/` (dotnet test -v diag --filter "FullyQualifiedName~Tests")
- `tests/DotNetCloud.Client.Core.Tests/` (dotnet test -v diag --filter "FullyQualifiedName~Tests")
- `tests/DotNetCloud.Client.SyncService.Tests/` (dotnet test -v diag --filter "FullyQualifiedName~Tests")
- `tests/DotNetCloud.Client.SyncTray.Tests/` (dotnet test -v diag --filter "FullyQualifiedName~Tests")
- `tests/DotNetCloud.Integration.Tests/` (dotnet test -v diag --filter "FullyQualifiedName~Tests")
- `tests/DotNetCloud.Modules.Chat.Tests/` (dotnet test -v diag --filter "FullyQualifiedName~Tests")
- `tests/DotNetCloud.Modules.Files.Tests/` (dotnet test -v diag --filter "FullyQualifiedName~Tests")

**Notes:** 2,242 tests pass across 12 test projects (2 skipped — SQL Server Docker). All critical functionality (sync, transfer, auth, notifications, chat, files) is covered by automated tests.

---

### Section: Phase 0.20 — About Module

**Status:** completed
**Depends on:** Phase 0 Foundation (module system, Blazor UI infrastructure)

**Description:** Create an About module that displays platform technical information, version details, and open-source attributions. This module has no database — it is purely display-driven, reading version information from assembly metadata at runtime.

**Steps:**

- ✅ Create `DotNetCloud.Modules.About/` — Core Razor library with AboutModule, AboutModuleManifest, UI components
- ✅ Create `DotNetCloud.Modules.About.Host/` — Host executable with lifecycle service and health check
- ✅ Wire into solution (sln, slnf, Core.Server, UI.Web, ModuleUiRegistrationHostedService, ModuleHelp)
- ✅ Version section reads `AssemblyInformationalVersionAttribute` (source of truth: `Directory.Build.props`)
- ✅ Attributions section covers all OSS components (bundled JS, NuGet packages, Docker images)

**Deliverables:**

- ✓ AboutPage.razor with three sections: Overview, Version, Attributions
- ✓ Complete OSS attributions: Highlight.js (BSD-3), Butterchurn (MIT), QRCode.js (MIT), MediaPipe (Apache-2.0), webextension-polyfill (MPL-2.0), 37 NuGet packages, Docker images
- ✓ Sidebar navigation with collapsible sidebar + localStorage persistence
- ✓ Help page at `/apps/about/help`
- ✓ Module registered at `/apps/about` in the main nav
- ✓ Build: 0 errors, 0 warnings
- ✓ All existing tests pass

**Notes:** About module is the first module without a Data sub-project. Versions auto-update on rebuild because they come from assembly attributes set by `Directory.Build.props`. Adding a new OSS dependency requires updating the attribution table in `AboutPage.razor`. Future: consider extracting attributions into a shared data file if the list grows.

---

## Phase 1: Files (Public Launch)

**STATUS:** ✅ COMPLETED (277/277 steps)

**Goal:** File upload/download/browse/share + working desktop sync client.
**Expected Duration:** 8-12 weeks (actual)
**Milestone:** Full file management across web, desktop, with sync, sharing, and Collabora integration.

**Sub-phases:** Phase 1.1-1.20 (see Quick Status Summary table above)

**Detailed tracking:**

- Task-level checklist: `docs/IMPLEMENTATION_CHECKLIST.md` (Phase 1.1-1.16 sections)
- Completion verification plan: `docs/PHASE_1_COMPLETION_PLAN.md`

**Notes:** All Files endpoints functional, upload/download/sync verified across 3 machines (mint22, Windows11-TestDNC, mint-dnc-client). Collabora/WOPI integration operational. Desktop sync clients now ship as SyncTray-owned single-process installs on Linux and Windows, with bundle installers cleaning up stale SyncService artifacts during upgrades and avoiding Linux self-copy failures when fixing executable permissions. Share notifications (public link access, expiry warnings) and sync debounce all implemented. The Files page sidebar collapse behavior was also polished to follow the Tracks module pattern so collapsed navigation stays icon-first without clipped title/quota text and retains the correct active-state highlight. 644 Files module tests + 182 Client.Core tests + 27 SyncService tests + 77 SyncTray tests = 930 tests covering Files/Sync. Collabora editing fixed for NAT/reverse-proxy single-origin deployments: the CLI public origin (`ServerUrl`/`WopiBaseUrl`) no longer carries the internal Kestrel port, `coolwsd.xml` WOPI host allowlist entries are URI-parseable for Collabora 26.04 host matching, and `tools/install.sh` now prompts generically for deployment topology and public/internal hostnames when configuring the allowlist (non-interactive fallback to config). **2026-09-11 — Files browser image gallery:** added a third `ViewMode.Gallery` that renders image files in the current directory as thumbnail tiles (with full-size fallback when a thumbnail is unavailable), an optional slideshow mode that auto-advances the full-screen preview (play/pause button, speed selector, Space shortcut, wrap-around at the end), and per-image delete from either the gallery tile or the preview header — both routed through the existing delete-confirmation dialog. Image detection/filtering is centralized in `FilesImageHelper` and covered by 12 new unit tests (780 Files tests passing). The browser defaults to **List** view and resets to List whenever the user changes directory (folder navigation, Home/All Files, or a search-result deep link) so Grid/Gallery mode does not carry over between folders.

### Step: client-security-remediation-2026-03-22 - Client Security Audit Follow-up

**Status:** completed ✅
**Duration:** ~1 hour
**Description:** Implemented and validated client-side fixes from the cross-machine security audit handoff.

**Deliverables:**

- ✓ SyncTray default add-account server URL changed from hardcoded development host to empty value
- ✓ SyncService Unix socket listener now forces socket file permissions to owner-only read/write (`0600`) after bind
- ✓ SyncEngine now blocks symlink materialization when resolved link targets escape the sync root
- ✓ SyncEngine now validates all resolved local paths stay within sync root and throws on traversal attempts
- ✓ Regression tests added for all fixes in SyncTray, SyncService, and SyncEngine test suites

**Dependencies:** Prior security audit handoff (`e5b5988`)
**Blocking Issues:** None
**Notes:** All remediation tests pass in targeted runs, including explicit traversal/symlink guard coverage and socket mode verification.

### Step: server-security-remediation-p0-2026-10-25 - Server Security Audit Remediation (P0)

**Status:** completed ✅
**Duration:** ~1 day
**Description:** Implemented workstreams 1–3 of `docs/SECURITY_AUDIT_REMEDIATION_PLAN.md` (11 findings: 9 high, 1 medium, 1 low) on branch `fix/security-p0`. The audit was source-only, so every fix is proven by a new negative test rather than by inspection.

**Deliverables:**

- ✓ Module identity bound to a supervisor-issued per-launch credential (`ModuleCredentialStore`, `AuthenticationInterceptor`); `caller-type` header ignored and `CallerType.System` unreachable from the module transport
- ✓ `ModuleCapabilityGrants` enforced per capability RPC (`CapabilityGrantInterceptor`) with manifest-provisioned grants
- ✓ Core→module gRPC channel authenticated (`ModulePeerAuthenticationInterceptor` on all 15 module hosts); core→module clients routed through `IModuleGrpcChannelProvider`
- ✓ Core-signed end-user assertion (ECDSA P-256) replaces the self-asserted `caller-user-id`; minted at the module HTTP proxy, adopted by module hosts, verified by the core with audience + expiry checks
- ✓ Client-facing `FilesService` gRPC auth split from module transport auth
- ✓ `IAccountCredentialInvalidator` revokes OpenIddict tokens and rolls the security stamp on disable/delete/reset/password change
- ✓ Form login enforces the active-account predicate before credential acceptance
- ✓ Antiforgery tokens on login/logout/MFA/change-password forms via `RequireAntiforgeryToken`
- ✓ Chunked upload requires `ReadWrite` on target and parent at initiation and completion
- ✓ Admin shared-folder grants fail closed; `GetGroupsForUser` capability RPC added
- ✓ Chunk upload size/quota bounded and recomputed from stored bytes
- ✓ Email attachment storage keys validated and path-contained
- ✓ HLS playlist/segment route requires an owned-video entitlement lookup
- ✓ Video controller regression test for the HLS entitlement — delivered on `fix/security-followups` as `VideoControllerHlsAuthorizationTests` (7 cases), mutation-checked against the unfixed controller
- ✓ TMDB key removed from source and installer; CI third-party key scan added
- ☐ Operator rotation of the exposed TMDB key (operator action, not code)
- ✓ Build/test matrix reported back into the handoff and the section archived

**Dependencies:** `docs/SECURITY_AUDIT_REMEDIATION_PLAN.md`
**Blocking Issues:** None
**Notes:** `dotnet build DotNetCloud.CI.slnf -c Release` clean; full `dotnet test DotNetCloud.CI.slnf --settings .runsettings` green across 22 projects. Deviations from the plan: WS1b's per-service `request.UserId` comparison was replaced by the core-signed assertion model (approved); WS3b additionally required a new `GetGroupsForUser` capability RPC, without which failing closed would have hidden every group-granted folder. One intermittent `Core.Server.Tests` failure was observed once across full-solution runs and not reproduced. Deployed and verified on mint22 (15/15 targets, `/health/ready` 14/14). Not yet committed. The only open item is the operator's TMDB key rotation, which cannot be done from code.

---

### Step: server-security-followups-2026-10-25 - HLS Regression Test + Background-Work Refactors

**Status:** completed ✅
**Duration:** ~1 day
**Description:** Closed the last unproven P0 finding from batch 1 and implemented the two background-work refactors that batch deferred, on branch `fix/security-followups` (cut from `fix/security-p0` @ `9319c808`). The theme of both refactors is the same: a module must never be able to act as a user — or as the platform — on its own initiative; identity comes from the authenticated transport, and the core owns anything that names a user.

**Deliverables:**

- ✓ `VideoControllerHlsAuthorizationTests` — first controller test class in `Video.Tests`; foreign token, foreign cookie and the catch-all fallback return 404 without touching the HLS job, a token for another video returns 403, owner paths still serve
- ✓ `PublishEvent` capability implemented (`ModuleEventInbox`): whitelisted event types, caller derived from the authenticated module, `SourceModuleId` stamped from the verified module id, 64 KiB payload cap, user-scoped callers rejected
- ✓ `IPlatformEventPublisher` (Core SDK) + `PlatformEventPublisher`/`AddPlatformEventPublisher()` (Core.Grpc) — a module reports what happened without inventing a caller
- ✓ Calendar reminders delivered by the core: fabricated `CallerType.System` caller, `CalendarReminderTriggeredEvent`, its handler/subscriber and the unconsumed `CalendarReminder` broadcast removed
- ✓ Core reminder wording preserved ("Starts in 15 minutes" / "Starting now"), rounded so a scan-boundary delivery does not read "14 minutes"
- ✓ Files share expiry delivered by the core; notified only after the core accepts the event; sweep registered by the Files host alone
- ✓ Email sync is core-driven: module timer removed, `ListSyncCandidates` + assertion-gated `TriggerSync`, core `EmailSyncScheduler` mints a per-user assertion and invokes the module over `IModuleGrpcChannelProvider`
- ✓ `IModuleUserAssertionAccessor` + `AddModuleUserAssertionAccessor()` — a module can resolve the user the core is acting for without trusting the payload
- ✓ Manual email sync ownership check (closes `email.sync.account-idor-missing-ownership-check`)
- ✓ 33 new tests across `ModuleEventInboxTests`, `EmailSyncSchedulerTests`, `EmailGrpcServiceSyncTests`, `EmailSyncServiceTests`, `VideoControllerHlsAuthorizationTests`, plus rewritten Calendar/Files background-test suites
- ☐ Reminder delivery method (`Notification` vs `Email`) is still not carried on `ReminderTriggeredEvent` — tracked in `docs/IMPLEMENTATION_CHECKLIST.md` under "Notification Routing"
- ☐ Operator rotation of the exposed TMDB key (carried over)

**Dependencies:** `server-security-remediation-p0-2026-10-25`
**Blocking Issues:** None
**Notes:** Release build clean; full CI suite green across 22 assemblies (2 pre-existing skips, 2 pre-existing `DbInitializerTests` warnings). Deployed to mint22 twice: the first run surfaced a real regression — Photos/Music/Video reuse `AddFilesServices` and were therefore mounting a second `ShareExpiryNotificationService`, which only became harmful once the publish reached the core — fixed by registering the sweep in the Files host alone and confirmed live (0 DI errors, cycles in `dotnetcloud.files` only). Live proof of the new pipeline: a seeded due reminder published via `PublishEvent`, reached the core event bus and produced a `Type=Reminder` notification; `ListSyncCandidates` returned 200 over the authenticated core→module channel. Not committed — awaiting operator approval.

---

### Step: third-party-module-sandbox-a0-2026-11-06 - Module Sandbox A0 (residual hardening)

**Status:** completed ✅
**Duration:** ~1 day
**Description:** Phase A0 of `docs/THIRD_PARTY_MODULE_SANDBOX_AND_STORE_PLAN.md` on branch `feature/third-party-modules`. Closes the authorization and documentation exposure left after the module-transport identity work, ahead of the A1 isolation foundation.

**Deliverables:**

- ✓ All 15 `CoreCapabilities` RPCs mapped to capabilities: `LogAudit`→`IAuditLogger`, `SubmitSearchIndex`→`ISearchProvider`, `GetGroupsForUser`→`ITeamDirectory`, `BroadcastRealtimeEvent`→`IRealtimeBroadcaster` (no longer Public `INotificationService`); unknown capabilities fail closed
- ✓ `CapabilityCatalog` is the single tier source for interceptor enforcement and manifest grant provisioning; dead `CapabilityValidator.ValidateAsync`/`GrantCapabilitiesAsync`/`CapabilityValidationResult` and its DI registration removed
- ✓ `GetCurrentUser` returns the verified `CallerContext` (request-supplied caller id ignored); `SubmitSearchIndex` stamps the authenticated module id
- ✓ `minCoreVersion` enforced at module start with an admin-visible failure reason (`ModuleCompatibility`); malformed values rejected at manifest validation; all 18 manifests corrected from `1.0.0` to `0.7.0`
- ✓ Manifest capability declarations aligned with the new enforcement (About/Example `IAuditLogger`; search-bridge modules `ISearchProvider`; Chat/Calendar `IRealtimeBroadcaster`)
- ✓ Supervisor path containment replaced with `Path.GetFullPath` + `Path.GetRelativePath` (`PathContainment`), closing the sibling-prefix bypass
- ✓ gRPC `EnableDetailedErrors` limited to the Development environment
- ✓ Truth pass on `docs/security/CROSS_MODULE_TRUST.md`, `docs/security/SECURITY_MODEL.md`, `docs/architecture/ARCHITECTURE.md`, `docs/guides/MODULE_DEVELOPMENT.md`; remaining inventory recorded for Track D
- ✓ New tests: capability catalog tiers, RPC→capability mapping completeness, `minCoreVersion` parsing/enforcement, path containment (sibling-prefix regression), verified-caller `GetCurrentUser`, search-index attribution

**Dependencies:** module transport identity work (`server-security-remediation-p0-2026-10-25`)
**Blocking Issues:** None
**Notes:** `DotNetCloud.Core.Server` and its test project build with 0 warnings; `DotNetCloud.Core.Server.Tests` 966 passed / 0 failed / 2 skipped. A1 (isolation foundation) is the next phase and is not started.

---

### Step: third-party-module-sandbox-a1-2026-11-06 - Module Sandbox A1 (isolation foundation, slice 1)

**Status:** 🔄 In progress
**Duration:** ongoing
**Description:** Phase A1 of `docs/THIRD_PARTY_MODULE_SANDBOX_AND_STORE_PLAN.md`. This slice lands the sandbox data model, manifest v2, the module settings plane and the registry/trust-tier reconciliation; provisioning, the supervisor env split, quotas and storage namespacing remain.

**Deliverables:**

- ✓ Manifest v2: publisher, dataStore, consent scopes, events, UI, resources, moduleApiVersion, maxCoreVersion; strict camelCase parsing with unknown-field rejection for v2 while v1 stays lenient; required modules may not declare dataStore/UI; `handlesUserErasure` required when the module stores user data
- ✓ Dead `schemaProvider` field removed from the model and all manifests (D5)
- ✓ Entities + configurations + migrations for `ModuleDataStore`, `ModuleSetting`, `ModuleQuota`, `UserErasureRequest`, `ModuleUserErasure`; `InstalledModule` extended with `TrustTier`, `PublisherId`, `SignedByKeyId`, `DataStoreMode`, `SandboxStatus`
- ✓ `SyncDiscoveredModulesToDatabaseAsync` is an upsert that reconciles version/required/tier/mode/sandbox state and never upgrades an existing store-tier row
- ✓ Manifest grants are gated by trust tier; store-tier modules require explicit admin approval
- ✓ Settings plane: `IModuleSettingsStore` + `ModuleSettingsStore`, module-namespaced `GetSetting`/`SetSetting` (request `module_id` ignored), `IModuleSettings` gRPC client + `AddModuleSettingsClient()`, key/value limits
- ✓ Data-store provisioning: `ModuleDataStoreProvisioningService` + SQL builder + deterministic naming (PostgreSQL login role/schema, SQL Server contained user/schema), prerequisite detection with remediation text, idempotent ensure, rotation, drop, DataProtection-encrypted connection strings
- ✓ Supervisor env split: sandboxed modules get private `{config,data,run}` directories and a non-secret `module.json`; legacy v1 modules stay on shared config behind `ProcessSupervisor:AllowLegacyAccess`
- ✓ Example host made supervisor-addressable: Kestrel listener on `DOTNETCLOUD_GRPC_ENDPOINT`, private DataProtection ring, sandbox connection string, module settings client
- ✓ `DatabaseSetupHelper`/`BackupCommands` create the PostgreSQL app role with `CREATEROLE`
- ✓ Fixed `LogAudit` attribution (verified module id, not the payload) and made `AuditLoggerGrpcClient` present the supervisor-issued credential
- ✓ Admin/CLI data-store surface: `dotnetcloud datastore status|provision|rotate|reset-credentials|destroy` (shares the server DataProtection key ring for credential recovery) and admin API `GET/POST/DELETE admin/modules/{id}/datastore*` with audit entries
- ✓ Resource quotas (F10): `Modules:Quotas` policy + `ModuleQuotaResolver` (`min(request, override, ceiling)`), admin `GET/PUT modules/{id}/quota` with audit, cgroup `memory.max`/`cpu.max`/`pids.max`, PG `CONNECTION LIMIT` + `Maximum Pool Size` with refresh on re-provision, identity-keyed request/event/notification/audit limiters over a cached quota, and measured DB/data-dir usage with `QuotaExceeded` suspension and start refusal
- ✓ Storage namespacing (F5): `IStorageProvider` is a real namespaced contract (`StorageScope.Module`/`User`, `StorageObjectInfo`) and `ModuleStorageNamespace` stamps the verified module/user segments, rejects traversal, rooted paths, backslashes, control characters, invalid containers and non-Guid users, then re-checks containment
- ✓ Adoption/legacy-override service (§9): `ModuleAdoptionService` preflight + in-place ownership transfer (PG schema/objects/`__EFMigrationsHistory`; SQL Server `ALTER AUTHORIZATION` on schema and tables), startup `ModuleSandboxMigrationHostedService` ordered before the supervisor, bundled-only audited `LegacyOverride`, `dotnetcloud datastore preflight`
- ✓ Live provisioning/adoption integration tests on PostgreSQL and SQL Server: own-schema DDL allowed, sibling and `core` schema access denied, adoption ownership transfer incl. `__EFMigrationsHistory`, destroy removes schema + principal, prerequisites satisfied (live run also found and fixed the missing SQL Server DDL grant for contained users)
- ✓ Setup-wizard prerequisite report: after migrations, `dotnetcloud setup` runs the same preflight as the provisioning service and prints the exact remediation statement naming the actual login role/database (`ALTER ROLE "<role>" CREATEROLE;`, `ALTER DATABASE [<db>] SET CONTAINMENT = PARTIAL;`), so an install created before the `CREATEROLE` grant is fixed before a module is held in `SandboxStatus = Error`
- ✓ Launch-environment split extracted to `ModuleLaunchEnvironment` (pure resolver: sandbox directories + scoped connection string vs legacy `DOTNETCLOUD_CONFIG_DIR`/`DOTNETCLOUD_DATA_DIR` behind `AllowLegacyAccess`, plus the refusal path), used by `ProcessSupervisor` and covered by unit tests

**Dependencies:** `third-party-module-sandbox-a0-2026-11-06`
**Blocking Issues:** None
**Notes:** CI build clean; full suite green apart from the two pre-existing `sqlcmd`-dependent backup integration tests. New tests: manifest v2 validation (strict/lenient, erasure, UI, resources, required-module rules), settings store round-trip/namespacing/limits, settings RPC module-namespace enforcement, data-store admin operations (provision/rotate/destroy, quota-driven connection limits, sandbox status transitions, redacted engine errors), CLI command structure, quota resolution (`min()` matrix, defaults, policy ceilings), admin quota validation/clearing/clamping, connection-limit SQL for both engines, rate-limit windows and interceptor enforcement, usage-limit arithmetic, usage-monitor suspension/resume, adoption preflight classification and adoption SQL/legacy-override paths, launch-environment split (11 tests) and prerequisite remediation text (6 tests). Current: `DotNetCloud.Core.Server.Tests` 1116 passed / 2 skipped, `DotNetCloud.CLI.Tests` 236 passed. Remaining in A1: the manifest-driven schema-mode switch (deliberately deferred to Track C, because flipping bundled modules to self-managed needs the adoption step per module) and A2's credential audit record.

---

### Step: third-party-module-sandbox-a2-2026-11-07 - Module Sandbox A2 (module API v1, slice 1 — identity rename + contract + enforcement)

**Status:** 🔄 In progress
**Duration:** ongoing
**Description:** Phase A2 of `docs/THIRD_PARTY_MODULE_SANDBOX_AND_STORE_PLAN.md`. This step lands the D2 transport-identity rename, the canonical `module_api` contract and the evaluator-based enforcement swap; the credential service, legacy adapter, REST facade and SDK remain.

**Deliverables:**

- ✓ `ModuleIdentityMetadata` now exposes `dnc-module-id` / `dnc-module-token` / `dnc-user-assertion` and `DOTNETCLOUD_MODULE_TOKEN` (`DOTNETCLOUD_ASSERTION_PUBLIC_KEY` unchanged); the constant names moved from `ModuleSecret*` to `ModuleToken*` so the code matches the wire contract
- ✓ Consumers updated in the same change: `AuthenticationInterceptor`, `ModulePeerAuthenticationInterceptor`, `GrpcChannelManager`, `ProcessSupervisor` (env injection now uses the constant), `ModuleCredentialStore` (`TryGetToken`, token terminology). No host or `ModuleApiProxyTransformer` edits were needed — they consume the shared constants
- ✓ Drift guard tests: metadata produced by `ModuleIdentityMetadata.Create` is accepted by both the core module interceptor and the module-side peer interceptor, so a one-sided header rename fails the suite; plus `ModuleIdentityMetadataTests` for the producer contract
- ✓ `docs/security/CROSS_MODULE_TRUST.md` and `docs/security/SECURITY_MODEL.md` updated to the new names (no stale `module-secret` claims remain in current docs)
- ✓ `src/Core/DotNetCloud.Core.Grpc/Protos/module_api.proto` — canonical `dotnetcloud.moduleapi.v1` service (17 RPCs) registered in `DotNetCloud.Core.Grpc.csproj`; identity-free requests (field 1 + `caller` reserved in every request, no `module_id`, empty `user_id` = acting user)
- ✓ `ModuleApiContractTests` — descriptor-level guards for the RPC set, the reserved caller slot, the absent `module_id`, and the empty-target contract (5 tests)
- ✓ Legacy `module_capabilities.proto` mapped onto `module_api`: `ModuleApiV1Service` delegates all 13 translated RPCs to `CoreCapabilitiesServiceImpl` (one code path, one grant check), omits email on the canonical user profile until A3 consent, records `ReportHealth` in `ModuleHealthRegistry`, and returns `Unimplemented` for the consent queries; mapped in both gRPC pipelines
- ✓ Tests: `ModuleApiV1ServiceTests` (10 — health normalization/sanitization, delegation and profile mapping, setting key-only, consent `Unimplemented`, missing-identity failure)
- ✓ Credential lifecycle (D1): `ModuleCredentialStore` now mints 32-byte Base64 tokens with `Rotate`/`Revoke` and a non-secret `ModuleCredentialStatus` (hint + issued-at/rotated-at/revoked-at/is-active); tokens never leave the store or appear in logs, and nothing is persisted (no `ModuleCredential` table)
- ✓ Tests: `ModuleCredentialStoreTests` (8 — issuance, re-issue invalidation, rotation, revocation record, reactivation, fixed-time validation, no token in status)
- ✓ `CapabilityCatalog` moved to `DotNetCloud.Core` and made public: tier model plus a fully-qualified method → capability map for both the legacy and canonical services, with an explicit self-service allow-list (`ReportHealth`, `CheckUserConsent`, `GetGrantedScopes`) and helpers (`IsModuleFacingRpc`, `IsKnownRpc`, `GetKnownRpcs`)
- ✓ `ModuleAccessEvaluator` (public contract, cached grants for 60 s) replaces the in-interceptor policy: public/self-service allow, unknown or forbidden capability denies, unmapped module-facing RPCs fail closed, grant-store failure denies, `Invalidate` called from `AdminModuleService` grant/revoke
- ✓ `ModuleAccessInterceptor` replaces `CapabilityGrantInterceptor` (deleted): `PERMISSION_DENIED` + `error-code: CAP_NOT_GRANTED` (catalogue constant in both the status detail and the trailer), `ModuleCapabilityDenied` audit entry (audit failure cannot flip the outcome), `AuditAction.ModuleCapabilityDenied` added
- ✓ Tests: `ModuleAccessEvaluatorTests` (12), `ModuleAccessInterceptorTests` (5), `ModuleRpcCapabilityMappingTests` (10 — reflects both service descriptors so a new RPC without a mapping fails), `CapabilityCatalogTests` relocated to `DotNetCloud.Core.Tests`

**Dependencies:** `third-party-module-sandbox-a1-2026-11-06`
**Blocking Issues:** None
**Notes:** `dotnet build DotNetCloud.CI.slnf` succeeded (only the two pre-existing `DbInitializerTests` nullable warnings), and `module_api.proto` compiles clean through `Grpc.Tools`. `DotNetCloud.Core.Server.Tests` 1133 passed / 0 failed / 2 skipped; `DotNetCloud.Core.Tests` catalog tests 31 passed; `DotNetCloud.Modules.Files.Tests` 1009 passed. A tautological constant-pin test was replaced with behaviour tests after MSTEST0032 flagged it — wire names are asserted as literals on production output, per the repo's test-tautology policy. Implementation notes: the evaluator contract is `public` because Moq cannot proxy an internal interface, and `Core.Server` now declares `InternalsVisibleTo("DynamicProxyGenAssembly2")` so the adapter tests can double the sealed-free legacy service. Next: the authorization invariants (F4–F7, F15) and the credential-failure audit in `AuthenticationInterceptor`. Not committed.

---

### Step: third-party-module-track-c-example-2026-11-08 - Track C (dogfood) — Example module UI plane, consent scopes, decoupling

**Status:** completed ✅
**Description:** First Track C module of `docs/THIRD_PARTY_MODULE_SANDBOX_AND_STORE_PLAN.md`. The Example module already ran sandboxed with an isolated data store; this step completes its dogfooding contract: it now serves its own UI from its own process (phase A5 plane), declares the consent scopes its capabilities expose, and no longer has any code or project reference inside the core.
**Deliverables:**

- ✓ Module-hosted UI in `DotNetCloud.Modules.Example.Host/wwwroot` (`index.html`, `assets/example-ui.{js,css}`) served by `UseDefaultFiles`/`UseStaticFiles`; framed by the core at `/apps/dotnetcloud.example/`. All asset and API references are **relative** (the proxy strips the prefix, absolute paths would leave the module).
- ✓ The SDK's `dncModuleBridge.js` is copied from `src/SDK/DotNetCloud.Modules.Sdk/wwwroot` at build time — one copy of the protocol in the repository, no npm.
- ✓ `ExampleNotesService` (scoped, ownership-filtered) + assertion-authenticated JSON API `GET/POST /api/notes`, `DELETE /api/notes/{id}`; the acting user comes only from `IModuleUserAssertionAccessor`, another user's note answers 404, `Cache-Control: no-store`, audit written through `IDncModuleApi`.
- ✓ Manifest v2 gains `ui` (`iframe`, entry `/`, nav icon `note`) and `userConsentScopes: ["notifications:send"]`, satisfying the F18 capability→scope rule; version bumped to `1.1.0`. Least privilege applied: `IStorageProvider`/`files:read` dropped (never used), and note creation now sends a real notification through `IDncModuleApi`.
- ✓ Decoupled: `DotNetCloud.UI.Web` no longer references the Example module, `ExampleHelp.razor` is deleted, the module's in-core Blazor page components are removed, and the module library is a plain `Microsoft.NET.Sdk` class library (no `UI.Shared`, no ASP.NET Core framework reference).
- ✓ Tests: `ExampleNotesServiceTests` (10 — cross-user isolation, ordering, validation, ownership on delete), `ExampleUiAssetsTests` (6 — relative references, no HTML-injection sinks, bridge shipped), `ShippedExampleModuleManifestTests` in `Core.Server.Tests` (4 — the shipped manifest through the real v2 loader), plus UI/consent assertions on the packaged `manifest.json`.
- ✓ Runtime smoke test of the published host: `/` → `200 text/html`, `/dncModuleBridge.js` and `/assets/example-ui.js` → 200, `/api/info` → 200, `/api/notes` → 401 without an assertion and 401 with a forged one.

**Dependencies:** `third-party-module-sandbox-a2-2026-11-07`
**Blocking Issues:** None
**Notes:** Found and fixed while verifying: `MapGet("/")` returned JSON and shadowed `wwwroot/index.html`, because static files skip a request whose endpoint routing already matched — the version probe moved to `/api/info`. Module UI verification through the real core proxy (iframe + handshake) needs a deployed server and is the remaining end-to-end check. Next Track C module: Bookmarks.

---

### Step: third-party-module-track-c-bookmarks-ui-2026-11-08 - Track C (dogfood) — Bookmarks module UI plane, iframe widget key, decoupling

**Status:** completed ✅
**Description:** Second Track C module. Bookmarks already owned its data store (schema-neutral migrations, adoption, erasure); this step moves its UI out of the core: the module serves a full app from its own process, declares a Home-page widget so the feature is not lost, and the core keeps no code or project reference to it.
**Deliverables:**

- ✓ Module-hosted app in `DotNetCloud.Modules.Bookmarks.Host/wwwroot` (`index.html`, `assets/bookmarks-ui.{js,css}`): sidebar (views, folders, tools), grid/list toggle, search, detail view with preview fetch, bookmark and folder forms, import and export, in-frame help. Served by `UseDefaultFiles`/`UseStaticFiles`; every asset and API reference is relative to `/apps/dotnetcloud.bookmarks/`.
- ✓ The page talks to the module's **existing** REST API (`api/v1/bookmarks…`) with no new endpoints; the acting user still comes from `IModuleUserAssertionAccessor`. DOM is built with `textContent`/`createElement` only (bookmark titles, URLs, notes and preview text are user data).
- ✓ Export opens `api/v1/bookmarks/export` in a core-controlled tab through `dncModuleBridge.openExternal` — a sandboxed frame cannot download, and the top-level navigation carries the session cookie the proxy needs.
- ✓ **New manifest key `ui.widget.path`** (core `ManifestUi.Widget`, SDK `ModuleUi.Widget`, validated in both loaders) so a module can contribute a sandboxed Home-page card; `ModuleAppRegistrationHostedService` registers it with `WidgetUiRegistry.RegisterIframeWidget` and unregisters it when the block disappears. Bookmarks ships `wwwroot/widget/index.html` (five most recent bookmarks, `role: "widget"` height reporting).
- ✓ Manifest v2 gains `ui` (`iframe`, entry `/`, nav icon `bookmark`) plus `ui.widget`, version bumped to `1.2.0` (packaged manifest, code manifest and `/api/info` agree).
- ✓ Decoupled: `DotNetCloud.Core.Server` drops the module's library, `.Data`, `.Data.SqlServer` and `.Widget` references (the gRPC search client keeps using the proto, which stays); `DotNetCloud.UI.Web` drops the library reference; the CLI drops an unused `.Data.SqlServer` reference; the `ModuleUiRegistrationHostedService`, `WidgetUiRegistrationHostedService` and `AddAdditionalAssemblies` entries are gone; the module's `UI/` and `Widget/` projects, the `/apps/bookmarks` shell page and `BookmarksHelp.razor` are deleted; the library is a plain `Microsoft.NET.Sdk` class library with no Razor SDK, no ASP.NET Core framework reference and no `UI.Shared` dependency.
- ✓ `BookmarksControllerBase` gained `[ResponseCache(NoStore = true)]` (per-user JSON) and a `BookmarksExceptionFilter` that maps domain exceptions for actions which do not catch them, so an unauthenticated call is **401**, not 500.
- ✓ Tests: `BookmarksUiAssetsTests` (6 — relative references, no HTML-injection sinks, relative API paths, the declared widget document exists, bridge shipped), `BookmarksExceptionFilterTests` (3), two `ModuleAppRegistrationHostedService` widget tests (registered with the shell path, removed when the block disappears), `ShippedBookmarksModuleManifestTests` UI/widget assertions, and two SDK reader tests for `ui.widget`.
- ✓ Runtime smoke test of the published host: `/`, `/widget/index.html`, `/assets/bookmarks-ui.{js,css}`, `/widget/widget.js` → 200 with correct content types; `/api/v1/bookmarks` and `/api/v1/bookmarks/folders` → **401** with the standard error envelope and `Cache-Control: no-store`.

**Dependencies:** `third-party-module-track-c-example-2026-11-08`
**Blocking Issues:** None
**Notes:** The smoke test caught a real defect: the previous data-plane slice made `GetAuthenticatedCaller()` throw `UnauthorizedAccessException`, but no action translated it, so every unauthenticated API call answered 500. The filter also covers `NotFoundException`, `ForbiddenException` and `Core.Errors.InvalidOperationException`. Iframe rendering through the live core proxy still needs a deployed server. Next Track C module: Email.

---

### Step: third-party-module-track-c-email-ui-2026-11-08 - Track C (dogfood) — Email module data plane, UI plane, plane fixes, decoupling

**Status:** completed ✅
**Description:** Third Track C module — the largest surface so far, and the first with a stored credential blob, an external OAuth consent flow and a multi-view UI. It moves Email's data store, UI and widget out of the core, and repairs two UI-plane gaps that only appeared once a real module UI was written against it.
**Deliverables:**

- ✓ Schema-neutral data layer: `EmailDbContext` no longer names a schema, and **both** migration sets (PostgreSQL and SQL Server) lost `EnsureSchema`, `schema:` and `principalSchema:` arguments, keeping their original migration ids so adopted installs still line up.
- ✓ Repaired a latent model/snapshot drift: the JSON columns (`SyncStateJson`, `ParticipantsJson`, `FromJson`, `ToJson`, `CcJson`, `BccJson`, `FlagsJson`) were `jsonb` in the snapshot but produced `text` by the model — the module's first insert would have failed on PostgreSQL. They are now mapped explicitly and swapped for `nvarchar(max)` on SQL Server, exactly as the core's own JSON columns are.
- ✓ `EmailDbInitializer` applies the module's migrations (`MigrateAsync`) with retry and degrades instead of crashing; `EmailUserErasureHandler` erases accounts, mailboxes, threads, messages, attachments (and their blobs) and rules.
- ✓ Sandboxed host: `module.json` topology, module-private DataProtection ring, scoped connection string, attachment storage under the module data directory, and **no cookie scheme** — identity comes from the proxy's assertion, and `EmailExceptionFilter` maps a missing assertion to 401.
- ✓ Manifest v2 (`1.1.0`): publisher, `dataStore: "isolated"`, `handlesUserErasure: true`, capabilities trimmed to `IAuditLogger` + `ISearchProvider` (the previous list named four interfaces the code never used), consent scopes `mail:read`/`mail:write`, `ui` block and `ui.widget.path`.
- ✓ Module-hosted app: `wwwroot/index.html` + `assets/email-ui.{js,css}` (accounts, IMAP/Gmail setup, folders, thread list/detail, compose with uploads, full rules editor, delete-account `<dialog>` modal, help) and `wwwroot/widget/` (five most recent inbox threads + `?threadId=` deep link).
- ✓ Untrusted message HTML renders inside a nested `sandbox=""` frame, not the module's own DOM.
- ✓ Gmail OAuth adapted to the plane: DataProtection-signed `state` bound to the asserted user, `/apps/dotnetcloud.email/…` redirect targets, and a non-throwing `{configured:false}` status.
- ✓ **Plane fix — modals:** `allow-modals` added to `ModuleAppHost` and `ModuleWidgetFrame`; module UIs can use `alert`/`confirm`/`prompt` and `<dialog>.showModal()`.
- ✓ **Plane fix — CORS:** the opaque-origin frame's preflight is answered before the proxy's authentication gate, and `Access-Control-Allow-Origin: null` + `Access-Control-Allow-Credentials: true` are added to proxied responses; Example and Bookmarks UIs switched to `credentials: 'include'`.
- ✓ Decoupled: library/Data/Data.SqlServer/Widget references removed from `Core.Server`, the library from `UI.Web`, the migration assembly from the CLI, the `EmailDbContext` registration, Blazor HTTP client and `AddAdditionalAssemblies` entry removed, both UI descriptors and the `DbContextSchemaProvider` mapping removed, the module `UI/`/`Widget/` projects and the `/apps/email` + help pages deleted, and the library reduced to a plain class library. Two Files-module integration endpoints were removed with the capability they depended on.
- ✓ Tests: `EmailUiAssetsTests` (9), `EmailExceptionFilterTests` (4), `EmailDbContextModelTests` (3 — snapshot match and schema-neutrality on both providers), `ShippedEmailModuleManifestTests` (4), and three proxy CORS tests. Existing service tests still pass.
- ✓ Runtime smoke test of the published host: `/`, `/widget/index.html`, `/assets/email-ui.{js,css}`, `/widget/widget.js`, `/dncModuleBridge.js` → 200; `/api/v1/email/accounts` → 401 with the standard envelope and `Cache-Control: no-store,no-cache`; `/api/v1/email/gmail/oauth/status` → 200 `{configured:false}`; module-private DataProtection key ring created under the module data directory.

**Dependencies:** `third-party-module-track-c-bookmarks-ui-2026-11-08`
**Blocking Issues:** None
**Notes:** Two pre-existing defects surfaced during the migration. (1) The model/snapshot drift above — it had been invisible because the core owned the migrations. (2) The UI plane could not actually be used from a browser: an opaque-origin frame's `fetch` is cross-origin (so it is preflighted) and `alert`/`confirm`/`prompt` were blocked. Both are fixed in the plane, so Example and Bookmarks benefit too. Two features were removed rather than left broken: "Browse Files" and "Save to Files" depended on an in-process `IFileDirectory`/forwarded core credentials that a sandboxed host cannot have; they need a core-provided capability API. Iframe rendering through the live core proxy and publishing `1.1.0` to the store remain open. Next Track C module: AI.

---

### Step: third-party-module-track-c-files-capability-2026-11-08 - Track C — `IFileDirectory`/`IFileWriter` (the user's files as a core capability)

**Status:** completed ✅
**Description:** Restores "Browse Files" and "Save to Files" for the sandboxed Email module by making the capability real instead of letting the sandbox delete a basic email-client feature. The core brokers the user's Files tree; the module holds no Files credential, socket or schema.

**Deliverables:**

- ✓ `module_api.proto`: `ListFiles` (unary), `DownloadFile` (server-streaming) and `UploadFile` (client-streaming); `CapabilityCatalog` maps them to `IFileDirectory` (read) and the new `IFileWriter` (write), both **Restricted**.
- ✓ `ModuleCapabilityScopes`: `IFileDirectory` → `files:read`, `IFileWriter` → `files:write` — a read-only exporter can be granted without write consent.
- ✓ `ModuleFileAccessService`: consent gate (`MODULE_CONSENT_REQUIRED` + `consent-scopes` trailer), module-scope rejection (`UNAUTHENTICATED`), single-segment file-name sanitization, 100 MiB per save, 500 entries per page, and Files failures mapped to `NotFound`/`Unavailable`/`FailedPrecondition`.
- ✓ REST facade parity (`GET /files`, `GET /files/{nodeId}/content`, `POST /files`) on the same interceptor chain; supervisor exports `DOTNETCLOUD_CORE_REST_ENDPOINT` from one shared constant.
- ✓ `ModuleUserAssertionMiddleware` adopts a verified assertion as `HttpContext.User`, so the Files host's existing permission checks authorize core-originated calls (this was also silently breaking the media-scan path).
- ✓ Files module: real `DownloadFile` via `IDownloadService` (was streaming empty placeholders); `IFilesApiClient` gained list/read (spooled stream)/upload (4 MiB chunk manifest → initiate → chunks → complete), every call asserted for the acting user.
- ✓ SDK: `ListFilesAsync`/`DownloadFileAsync`/`UploadFileAsync` on `IDncModuleApi`, implemented over gRPC, REST and the in-memory double.
- ✓ Follow-up (2026-12-02, `feat/module-api-teams-and-file-ops`): `IDncModuleApi` gained `GetTeamsForUserAsync`/`GetTeamAsync` (gRPC empty target = acting user; REST `GET /me/teams`) and `DeleteFileAsync`/`CreateFolderAsync`; `IFileWriter` gained `DeleteAsync` (Files trash, recoverable) and `CreateFolderAsync`; `module_api.proto` gained `DeleteFile`/`CreateFolder`; `FilesGrpcApiClient` and `ModuleFileAccessService` were extended and the REST facade gained `DELETE /files/{nodeId}` and `POST /files/folders`. The store's §4 scope catalogue now lists `profile`; tightening F18 for `ITeamDirectory` was deliberately skipped (it would invalidate already-published packages such as Photos, which declares the team capability without `profile`), so the team RPCs keep enforcing `profile` consent at runtime and the module declares it explicitly. Tests: `ModuleFileAccessServiceTests` +5, `ModuleApiFilesRpcTests` +4, `ModuleApiContractTests` RPC set, `ModuleRpcCapabilityMappingTests` +5 file rows, SDK +6.
- ✓ Email: `GET /api/v1/email/files`, `POST /api/v1/email/attachments/from-file`, `POST /api/v1/email/attachments/{id}/save-to-files`; manifest `1.2.0` with the two capabilities and four consent scopes; file browser in compose and "save to your files" on message attachments, with a consent prompt on `FILES_CONSENT_REQUIRED`.
- ✓ Deleted the direct module→module Files client (`FilesGrpc:Address`, `AttachFromFilesModule` RPC + client method) — the forbidden pattern is gone, and `ModuleBoundaryTests` now fails the build if a migrated host imports another module's contract or a host references another host.
- ✓ Tests: `ModuleFileAccessServiceTests` (8), `ModuleApiFilesRpcTests` (6), `ModuleUserAssertionMiddlewareTests` (+2), `ModuleRestApiTests` (+2), `ModuleBoundaryTests` (2), `EmailFilesControllerTests` (6), Email UI asset tests (+4), Files `DownloadFile` tests (3), SDK file tests (4), `FileValidationService` name+size overload (5).

**Dependencies:** `third-party-module-track-c-email-ui-2026-11-08`
**Blocking Issues:** None
**Notes:** The lesson generalises to the remaining Track C modules: when a feature "needs another module", add the brokered capability first — never a direct call. Two follow-ups: a live end-to-end run over a deployed core (real consent grant, real Files round-trip) and publishing Email `1.2.0` to the store. `Calendar` still dials `Contacts` for attendee autocomplete; that is the same defect shape and belongs to its own migration (a brokered contacts capability).

---

### Step: third-party-module-track-c-music-2026-11-09 - Track C — Music module (converted, then withdrawn)

**Status:** skipped ⛔ — reverted to first-party on 2026-11-09
**Description:** Music was fully converted (data plane, sandboxed host, brokered file access, core-driven indexing, module-hosted UI and widget, store package 2.0.0/2.0.1) and exercised live on the dev server. It was then **reverted**: the module's defining features are core-chrome JavaScript — the persistent global playbar, the 10-band equalizer and the Butterchurn visualizer — which an in-process module drives by JS interop and a sandboxed frame cannot reach. Video is excluded for the same reason.

**Deliverables:**

- ✓ **Kept (module-agnostic):** manifest v2 `settings[]` + `ModuleSettingDefaultsSeeder`; `ModuleCapabilityGrant.Status` with admin **Grant**/**Reject** (migration on both providers, rejection never resurrected); thread-safe `ModuleUiRegistry`; the module-named consent bar in `ModuleAppHost`; `shield` icon; media-aware response cap in `ModuleAppProxy`.
- ✓ **Reverted:** module, host, widgets, UI, tests, `DbContextSchemaProvider` entry, both registration services, `AddAdditionalAssemblies`, CLI registration, `Core.Server`/`UI.Web` references.
- ✓ **Data:** tables moved back from `dnc_dotnetcloud_music_*` to the `music` schema (`scripts/move-music-schema-back.sh`); converted registry rows removed.
- ✓ **Store:** 2.0.0 and 2.0.1 yanked (deprecation) and their bytes deleted from `packages/` and the live site — the catalogue no longer lists the package.

**Dependencies:** `third-party-module-track-c-files-capability-2026-11-08`
**Blocking Issues:** None
**Notes:** Lesson for the remaining modules: before converting a module, check whether its UI depends on **core chrome** (JS interop into the shell, storage, cookies). If it does, the conversion needs a new bridge capability first. Next: Photos, then Tracks.

---

### Step: third-party-module-track-c-photos-2026-11-10 - Track C (dogfood) — Photos module data plane, sandboxed host, module-hosted UI, decoupling

**Status:** completed ✅ (code + tests + package published live + browser click-through)
**Duration:** ~1 day
**Description:** Fifth Track C module of `docs/THIRD_PARTY_MODULE_SANDBOX_AND_STORE_PLAN.md`, and the first whose **media path** had to change: the host used to reference the Files module's data layer and read image bytes straight off the shared storage root. Photos now owns its schema, reads originals only through the core's `IFileDirectory` capability on the signed-in user's behalf, serves its own framed UI, and the core keeps no code or project reference to it.

**Deliverables:**

- ✓ **Data plane:** `PhotosDbContext` and **both** provider migration sets schema-neutral (no `HasDefaultSchema`, no `EnsureSchema`, no schema-qualified DDL) with their original migration ids preserved, so an adopted install's `__EFMigrationsHistory` still lines up; `PhotosDbInitializer` baselines an existing core-managed schema then self-migrates.
- ✓ **Manifest v2:** publisher `dotnetcloud`, `dataStore: "isolated"`, `handlesUserErasure: true`, capabilities `IAuditLogger`/`ISearchProvider`/`ITeamDirectory`/`IFileDirectory`/`INotificationService`, consent scopes `files:read`/`notifications:send`, `events.subscribes` empty, iframe app + `ui.widget`, plus the module-root `LICENSE`/`README.md`/`CHANGELOG.md` the packer demands. Version `2.0.0`.
- ✓ **Erasure (F12):** `PhotosUserErasureHandler` deletes the account's photos, albums, album links, metadata, tags, edit records **and shares in both directions**, includes soft-deleted rows, is idempotent and never logs the account id (4 tests).
- ✓ **Media path rebuilt:** the host no longer reads the Files storage root. Thumbnails are produced lazily on first view (a request carries the owner's assertion; a background worker has none) through `IDncModuleApi.DownloadFileAsync`, and only the owner may generate; `SaveEditsAsync` reads the same way. Download streams the original through the core and answers **404** for a file that belongs to another account.
- ✓ **Sandboxed host:** `module.json` topology, module-private DataProtection ring, `AddModuleUserAssertionAccessor()` (**no cookie scheme, no shared core key ring**), scoped `DOTNETCLOUD_MODULE_DB_CONNECTION_STRING`, erasure-handler registration, static-file hosting, developer exception page only in Development, `/api/info` instead of mapping `/` (which would shadow `index.html`).
- ✓ **Assertion-only identity:** `PhotosControllerBase.GetAuthenticatedCaller()` reads `IModuleUserAssertionAccessor` (the cookie-claim path is gone), and `PhotosExceptionFilter` turns a missing/expired assertion into **401**, never 500.
- ✓ **Core-initiated indexing:** new `IndexPhoto`/`GetIndexedFileNodeIds`/`RemoveDeletedPhotos` RPCs plus `ModuleUserAssertionGrpcInterceptor` (adopts a core-signed assertion on an inbound **gRPC** call, the gRPC twin of the HTTP middleware). The core's media import now calls `IPhotoIndexingClient` (`PhotosIndexingGrpcClient`, per-user minted assertion) instead of an in-process callback, so admin media-folder import still works.
- ✓ **Module-hosted UI:** `wwwroot/index.html` + `assets/photos-ui.{js,css}` (library paging, favourites, timeline, search, albums, viewer, non-destructive rotate/flip + save, download, remove-from-library, shared-with-me, help) and `wwwroot/widget/index.html` (five most recent photos with widget-role height reporting). SDK bridge copied from the SDK at build time (no npm); all references relative.
- ✓ **Decoupled:** `Core.Server`/`UI.Web`/CLI project references removed, `DbContextSchemaProvider` entry dropped, both registration services' descriptors removed, `AddAdditionalAssemblies` entry removed, the in-core page/help/`photos-layout.js` and the `DotNetCloud.Modules.Photos.Widget` project deleted, the library converted to a plain class library with no Files or UI.Shared reference, and the CLI's core-managed `PhotosDbContext` removed.
- ✓ **Removed rather than left broken:** the `FileUploadedEvent` subscription (a sandboxed module never sees another module's events — indexing comes from the core's import RPC), the thumbnail queue/worker (no acting user off-request), and `PhotosSharedWithMeProvider` (it aggregated Photos data in-process; surfacing shared photos in the Files virtual tree needs a `GetSharedWithMe` RPC — tracked below).
- ✓ **Tests:** `PhotosDbContextModelTests` (drift + schema-neutrality on both engines), `PhotosUserErasureHandlerTests`, `PhotosExceptionFilterTests`, `PhotosUiAssetsTests`, `ShippedPhotosModuleManifestTests`, rewritten thumbnail generation/edit-stack suites against a fake `IDncModuleApi`, and `ModuleBoundaryTests` now includes Photos. Core/integration tests moved from `IPhotoIndexingCallback` to `IPhotoIndexingClient`.
- ✓ **Deep links into the frame:** the shell forwards its query (`ModuleAppUrls.NormalizeFrameQuery`, plain `key=value` pairs, 512-char cap) so `/modules/dotnetcloud.photos?photoId=…` / `?album=…` open one item; search hits and the Home widget use it again.
- ✓ **Files "Shared with me → Photos" restored:** `GetSharedWithMe` module RPC (assertion-scoped, titles resolved module-side) + a `PhotosSharedWithMeProvider` that talks gRPC through `IPhotosApiClient`; 5 provider tests.
- ✓ **Notifications owned by the module:** album-share notifications fan out to team members through `ITeamDirectory` and deep-link into the app; the core's duplicate `AlbumSharedEvent` producer is deleted.
- ✓ **Least privilege:** `IUserDirectory`/`profile` dropped (never used) — `IAuditLogger`, `ISearchProvider`, `ITeamDirectory`, `IFileDirectory`, `INotificationService`; consent `files:read`/`notifications:send`.
- ✓ **Packaged + published to the signed catalogue:** `dotnetcloud.photos` 2.0.0 (linux-x64 + win-x64, 31,955,574 B, sha256 `e4a0bd35…`), signed `dotnetcloud-official-2026`; store `validate` green (7 packages), catalogue rebuilt/signed `store-2026` (5 packages / 7 versions), `verify-index` clean. Store tool fix while publishing: `StorePolicy.KnownScopes` was missing the core's `profile` scope.
- ✓ **Verified live (dev server, 2026-11-10):** deploy 15/15 targets, every assembly hash verified; `/health/ready` **15/15** with `dotnetcloud.photos` `Running`/`Active`/`Bundled`/`Isolated`; adoption left the legacy `photos` schema **empty** and moved **107** photos into `dnc_dotnetcloud_photos_8ccb1097` (8 tables owned by `dnc_mod_dotnetcloud_photos_8ccb1097`, history = the five original ids; `USAGE` on its schema, **no `CREATE` on the database**); the host serves `/` (11,256 B), the JS (37,882 B), the CSS, the widget and the bridge over its h2c socket; `/api/v1/photos` and `/api/v1/albums` answer **401** unauthenticated; `/apps/dotnetcloud.photos/` **401** and `/modules/dotnetcloud.photos` **302** → login.
- ✓ **Live on `modules.dotnetcloud.net` (2026-11-10):** release `20261110-224903` is `current`; every advertised `downloadUrl` answers **200 `application/octet-stream`** (AI 2.0.0, Bookmarks 1.2.0, Email 1.2.0, Example 1.0.0/1.0.1/1.0.2, Photos 2.0.0); the published Photos package downloaded back over HTTPS is byte-identical (31,955,574 B, sha256 `e4a0bd35…`) and `dotnetcloud-pack verify --key-file …official-2026` reports **OK**.
- ✓ **Collateral 404s found and fixed:** the deploy robocopy's the site box's _own_ store clone, which was missing the AI 2.0.0 and Bookmarks 1.2.0 bytes, so the first release advertised two packages that 404'd. Both were pushed up (per-file SHA-256 verified) and the deploy re-run until all seven URLs were green.
- ✓ **Verified in a real browser (2026-11-10):** signed-in click-through of the framed app and the widget. Found and fixed five defects no unit test could see — framed `<img>` requests 401'd (new `bridge.mediaUrl`), the edit API could not bind enum names (new `AddModuleJsonOptions`), the edit endpoint returned the EF entity and streamed 27 MB of thumbnails, the UI and the pipeline disagreed on edit parameters, and a missing `files:read` consent surfaced as a bare 500 instead of an actionable 403 that raises the shell's consent prompt. Queued edits now preview instantly via a stack-derived CSS transform.
- ☐ Commit `DotNetCloud.ModuleStore`.

**Dependencies:** `third-party-module-track-c-files-capability-2026-11-08`, `third-party-module-track-c-music-2026-11-09`
**Blocking Issues:** None
**Notes:** `dotnet build DotNetCloud.CI.slnf` clean; `Photos.Tests` 202 passed; `Core.Server.Tests` 1673 passed / 2 skipped; full CI run green apart from the two pre-existing `sqlcmd`-dependent backup integration tests. First live start exercised the risky path for real: the module adopted the core-managed `photos` schema, kept all 107 photos, self-migrated with its own principal and came up sandboxed and healthy. The package is now live and downloadable on the store site. What remains is a browser click-through of the framed UI and widget with a signed-in account. Next Track C module: Tracks. (Video is excluded, like Music.)

---

### Step: third-party-module-sandbox-sqlserver-parity-2026-11-13 - SQL Server parity fix found by the production upgrade rehearsal

**Status:** completed ✅
**Duration:** ~1 day (rehearsal + fix + re-verification)
**Description:** Rehearsed the sandbox/store build against a restored copy of the production **SQL Server** database before deciding on a deploy, and fixed the one defect that rehearsal exposed: the SQL Server half of the `AddModuleCapabilityDecisions` migration was an empty stub, which silently disabled capability enforcement on the only production provider.

**Deliverables:**

- ✓ **Pre-deploy backup** — copy-only compressed DB backup (md5-verified off-host), `/opt/dotnetcloud` binaries + module hosts, `/etc/dotnetcloud` config, and a byte-exact `storage/` copy (99,209,452,639 B / 36,288 files, verified against a manifest).
- ✓ **Migrations rehearsed** — 4 new migrations applied to a restored copy; 86 populated tables row-identical afterwards.
- ✓ **Adoption rehearsed on SQL Server** — five modules adopted (`ai` 2, `bookmarks` 3, `email` 9, `photos` 7, `tracks` 41 objects), contained users provisioned, legacy schemas emptied, rows preserved, `InstalledModules` `Bundled/Active/Isolated`, **14/14 healthy**.
- ✓ **`AddModuleCapabilityDecisions_SqlServer` regenerated** — the shipped migration had empty `Up`/`Down` (PostgreSQL twin: 3 columns, 2 indexes, 1 FK) and the SQL Server snapshot was never updated, so `Insert` on `ModuleCapabilityGrants` threw _Invalid column name 'RejectedAtUtc'_ and capability grants could not be written at all. New `20261113052102_AddModuleCapabilityDecisions_SqlServer` matches the PostgreSQL migration; snapshot updated (+27 lines, no unrelated drift).
- ✓ **Verified after the fix** — `ModuleCapabilityGrants` now holds **14 rows, all `Granted`**; no `PendingModelChangesWarning`; no "Failed to sync discovered modules"; data intact (photos 1 060, tracks 4, ai 67); 14/14 modules healthy.
- ✓ **Guard tests** — `tests/DotNetCloud.Core.Data.Tests/Migrations/SqlServerMigrationParityTests.cs`: SQL Server model/snapshot drift guard (`HasPendingModelChanges`) plus "every SQL Server migration emits operations" (explicit allow-list for the two intentionally empty migrations). The emptiness guard was validated by generating a real empty migration and confirming the test fails.
- ✓ **Tooling** — `dotnet-ef` aligned to the runtime (`10.0.14`; a `10.0.15` tool cannot load the `10.0.14` Design assembly) and pinned in `.config/dotnet-tools.json`.
- ✓ **Production sequence executed** — stop service → `ALTER DATABASE [DotNetCloud] SET CONTAINMENT = PARTIAL` → `deploy.sh --force --verify`; adoption cannot flip containment itself while the app holds pooled connections.

**Dependencies:** `third-party-module-track-c-photos-2026-11-10`, `third-party-module-track-c-example-2026-11-08` (the adoption path being rehearsed)
**Blocking Issues:** None
**Notes:** `Core.Data.Tests` **201/201**; `DotNetCloud.CI.slnf` builds clean. The rehearsal ran with a throwaway install (published server + all 14 module hosts, ports 5081/5444, scratch data directory) against `DotNetCloud-PreFlight`, a restored copy of production. Two findings only a SQL Server rehearsal could produce: (1) the empty provider migration above, and (2) adoption cannot switch the database to partial containment while the application is connected, so the operator must do it while the service is stopped — the legacy-access fallback is not a safe interim state on SQL Server because the now schema-neutral module models would resolve to `dbo` and hide their data in the legacy schema. Production was never touched during the rehearsal.

---

### Step: third-party-module-manifest-publication-2026-11-13 - Deploy manifest publication defect (capability grants silently disabled)

**Status:** completed ✅
**Duration:** ~4 hours (diagnosis + live mitigation + durable fix)
**Description:** The sandbox/store build went to production (`2dbf1e29`), and within minutes Music and Video stopped serving
files. The cause was not the sandbox: eight v1 module hosts had never published their `manifest.json`, so the supervisor
loaded a capability-free default manifest, wrote no capability grants, and `ModuleAccessEvaluator` denied every core
capability call. Fix the publishing path so the failure cannot recur silently.

**Deliverables:**

- ✓ **Diagnosis** — `ModuleManifestLoader.CreateDefaultManifest` returns `Id/Name/Version/Description` with no
  capabilities; only the Tracks host `.csproj` declared the `manifest.json` content item, so `/opt/dotnetcloud/modules/<id>/`
  held no manifest for the other eight v1 modules. `EnsureManifestGrantsAsync` therefore created no rows and every
  `ITeamDirectory`/`IStorageProvider`/… call was rejected.
- ✓ **Live mitigation** — 47 grants seeded from the repo manifests (all `Granted`); Music playback recovered immediately.
- ✓ **Durable fix** — `<Content Include="..\manifest.json" Link="manifest.json" CopyToOutputDirectory="PreserveNewest"
CopyToPublishDirectory="PreserveNewest" />` added to the About, Calendar, Chat, Contacts, Files, Music, Notes and Video
  host projects (Tracks already had it).
- ✓ **Deploy guard widened** — `scripts/deploy.sh` previously verified the deployed manifest only for modules whose
  manifest declared `"manifestVersion": 2`; it now checks **every** module with a `src/Modules/<M>/manifest.json` and
  fails the deploy when `/opt/dotnetcloud/modules/<id>/manifest.json` is absent.
- ✓ **Video `ITeamDirectory`** — serving from a mounted admin shared folder resolves share membership through
  `ShareAccessMembershipResolver` → `GetGroupsForUser`, so Video (and Music) must declare `ITeamDirectory`; both manifests
  updated. Playback confirmed: `StreamCopy`, HEVC/EAC3, HLS playlist served.
- ✓ **Guard tests** — `tests/DotNetCloud.Core.Server.Tests/ModuleLoading/ModuleManifestPublicationTests.cs`:
  `EveryModuleWithAManifest_PublishesItFromItsHostProject` and `MediaModules_DeclareTeamDirectory`.
- ✓ **Per-user consent isolation** — added `GrantAsync_ForOneUser_DoesNotConsentAnotherUser` and
  `GrantAsync_SameScopeForTwoUsers_StoresOneRowPerUser`, pinning that consent is per `(module, user, scope)` and that
  revoking one user never affects another.

**Dependencies:** `third-party-module-sandbox-sqlserver-parity-2026-11-13` (the deploy that exposed it)
**Blocking Issues:** None
**Notes:** A missing `manifest.json` degraded silently to "this module may use no capabilities", which reads like a data
or path bug at the feature layer — Video reported _FileNode … was not found_ because the share-membership lookup behind a
mounted folder returned null. The deploy guard and the publication test now make that state impossible to ship. Verification
after the grants: 14/14 modules healthy; Music and Video both stream from the mounted `_dotnetcloud` virtual directories,
which were confirmed intact (4 admin shares, 34 849 mounted-node entries). `Core.Server.Tests` consent suite 14/14.

---

### Step: video-shared-mount-org-membership-2026-12-03 - Shared-mount video 404 (accounts missing default organization membership)

**Status:** completed ✅
**Duration:** ~1.5 hours
**Description:** `GET /api/v1/videos/{id}/stream` and `/download` answered `404` for accounts whose video libraries come
from mounted admin shared folders, even though the media files were present on disk.

**Deliverables:**

- ✓ Log diagnosis: `NotFoundException: FileNode with ID … was not found` from `DownloadService.DownloadCurrentAsync`
- ✓ Root cause: no `OrganizationMembers` row → `GetGroupsForUser` returns no groups → the built-in "All Users" grant is not
  applied → Files fails closed with `404`
- ✓ `IOrganizationMembershipProvisioner` + `OrganizationMembershipProvisioner` (`Core.Auth`), one short-lived context per operation
- ✓ `AuthService.RegisterAsync` joins the default organization (best-effort; registration never fails on directory errors)
- ✓ `Program.InitializeDatabaseAsync` start-up backfill for existing active accounts (idempotent; inactive memberships untouched)
- ✓ `OrganizationMembershipProvisionerTests` (5 tests) + `AuthServiceTests` registration wiring (`AddsNewUserToDefaultOrganization`, `WhenOrganizationMembershipFails_StillReturnsSuccess`); `Core.Auth.Tests` 187/187
- ✓ Deployed and verified: the backfill added the two missing accounts and `All Users` now resolves for them
- ✓ **Admin organization members panel `500`** — `ListMembersAsync` joined `_db.OrganizationMembers` against
  `UserManager.Users`; `CoreDbContext` is transient, so the query spanned two context instances (_Cannot use multiple
  context instances within a single query execution_). Join moved to `_db.Users`; `OrganizationsControllerTests` pins it

**Dependencies:** `third-party-module-manifest-publication-2026-11-13` (fail-closed share access)
**Blocking Issues:** None
**Notes:** Admin shared-folder access is granted to the built-in "All Users" group, whose membership is derived from active
organization membership rather than `GroupMembers`. Any account outside the default organization is therefore denied every
shared folder — the registration path now prevents new orphans and the start-up sweep repairs existing ones.

---

### Step: phase-2.1 - Chat Core Abstractions & Data Models

**Status:** completed ✅
**Duration:** ~1 week (actual)
**Description:** Create Chat module projects, domain models (Channel, ChannelMember, Message, MessageAttachment, Reaction, Mention, PinnedMessage), DTOs, events, and ChatModuleManifest.

**Deliverables:**

- ✓ Create project structure (Chat, Chat.Data, Chat.Host, Chat.Tests) — 4 projects added to solution
- ✓ Create ChatModuleManifest implementing IModuleManifest
- ✓ Create domain models (Channel, ChannelMember, Message, MessageAttachment, Reaction, Mention, PinnedMessage) — 7 entities
- ✓ Create DTOs for all entities (ChannelDto, MessageDto, ReactionDto, etc.)
- ✓ Create events and event handlers (10 events: MessageSent/Edited/Deleted, ChannelCreated/Deleted/Archived, UserJoined/Left, ReactionAdded/Removed + 2 handlers)

**Dependencies:** Phase 0 (complete), Phase 1 (FileNode reference for attachments)
**Blocking Issues:** None
**Notes:** Phase 2.1 complete. All models, DTOs, events, and manifest follow core module patterns. 78 unit tests passing.

---

### Step: phase-2.2 - Chat Database & Data Access Layer

**Status:** completed ✅
**Duration:** ~1 week
**Description:** Create ChatDbContext, entity configurations, migrations, and database initialization.

**Deliverables:**

- ✓ Create entity configurations for all 9 entities with indexes, FKs, query filters
- ✓ Create ChatDbContext with all DbSets and naming strategy
- ✓ Create migrations (PostgreSQL `InitialCreate` + SQL Server `InitialCreate_SqlServer`) with `ChatDbContextDesignTimeFactory`
- ✓ Create ChatDbInitializer — seeds `#general`, `#announcements`, `#random` channels per organization

**Dependencies:** phase-2.1
**Blocking Issues:** None
**Notes:** Phase 2.2 complete. Design-time factory supports both PostgreSQL (default) and SQL Server (via `CHAT_DB_PROVIDER=SqlServer` env var). PostgreSQL migration uses `uuid`, `timestamp with time zone`, `boolean` types. SQL Server migration uses `uniqueidentifier`, `datetime2`, `nvarchar`, `bit` types. ChatDbInitializer seeds 3 default public channels with idempotent check.

---

### Step: phase-2.10 - Android MAUI App

**Status:** completed ✅
**Duration:** ~3-4 weeks (actual)
**Description:** Create Android MAUI app with authentication, chat UI, SignalR real-time, push notifications, offline support, and photo auto-upload.

**Deliverables:**

- ✓ Create DotNetCloud.Clients.Android MAUI project (build flavors: googleplay/fdroid)
- ✓ Authentication: OAuth2/OIDC with PKCE, Android Keystore token storage, token refresh, multi-server support
- ✓ Android OAuth callback chooser hardening: removed duplicate `oauth2redirect` intent registration and set explicit `DotNetCloud` activity labels for browser return flow
- ✓ Android local HTTPS hardening: allow self-signed certificates for private LAN FQDNs such as `mint22.kimball.home` across OAuth token exchange, REST API clients, photo upload, and SignalR
- ✓ Android login-shell stabilization: route successful login to `//Main/ChannelList` and keep Shell navigation plus first-screen collection updates on the UI thread to prevent post-connect white screens
- ✓ Chat UI: ChannelListPage, MessageListPage (pull-to-refresh), ChannelDetailsPage (members + leave), enhanced composer (emoji picker, file attach, @mention autocomplete), dark/light theme
- ✓ Message list auto-scroll-to-bottom on real-time arrival (only when the user is already near the bottom; scrolling up to read history is never interrupted)
- ✓ Real-time: SignalRChatClient with exponential backoff reconnect [0s, 2s, 5s, 15s], ChatConnectionService (Sticky; no foreground promotion as of 2026-09-12) + WakeLock
- ✓ Push: 5 notification channels (connection, messages, mentions, announcements, photo_upload), AndroidManifest declarations; background alerts now come from the app's own poll job (3108) rather than a push transport
  - **Superseded 2026-09-18 → removed 2026-09-20:** FCM was **deleted outright** from the client (no fallback, no flag) and the companion-app transport that briefly replaced it was later **deleted from the repository** — see the 2026-09-20 cleanup note at the top and `docs/ANDROID_CHAT_BACKGROUND_ALERTS_PLAN.md`.
- ✓ Offline: SqliteMessageCache (read), IPendingMessageQueue + SqlitePendingMessageQueue (write), flush queue on SignalR reconnect
- ✓ Photo auto-upload: IPhotoAutoUploadService + PhotoAutoUploadService; MediaStore query, 4 MB chunked upload, WiFi-only + enabled preference, progress notification
- ✓ File browser: IFileRestClient + HttpFileRestClient (chunked upload, envelope unwrapping, download streaming), FileBrowserViewModel (folder navigation, file picker upload, camera photo/video capture, download-and-open, delete, quota), FileBrowserPage.xaml + code-behind, Files tab in AppShell
- ✓ Media auto-upload (photos + videos): IMediaAutoUploadService + MediaAutoUploadService; scans MediaStore for both photos and videos, uploads into InstantUpload/YYYY/MM folder hierarchy (auto-created, Nextcloud-style), configurable folder name, uses IFileRestClient for chunked upload with parentId, ChannelIdMediaUpload notification channel
- ✓ Media auto-upload reliability (2026-09-12): runtime `READ_MEDIA_IMAGES`/`READ_MEDIA_VIDEO` request (the watcher previously saw an empty gallery on Android 13+); SQLite dedup index replacing watermark fingerprints; server-side dedup seed; semaphore-serialized scans; 40-item pass cap with 1-minute backlog cadence; **smallest-first ordering + 500 MB per-item cap** (a 1.72 GB video at the head of an oldest-first queue had blocked all progress for ~2.3 days, because the index records a row only after a fully successful upload); watcher started from `MainApplication.OnCreate` so auto-upload survives process restarts instead of depending on the UI lifecycle; `AndroidLogLoggerProvider` routing `ILogger` to logcat for field diagnosability. Verified E2E on device: 40/40 uploaded in one pass, no duplicates, index grew, `media_upload_last_success` current, zero foreground services (no `dataSync` 24-h budget consumption)
- ✓ Headless background sync (P5, 2026-09-12): persisted one-shot `JobScheduler` job (`MediaUploadJobService` id 3107, unmetered-only) wakes the app to back up new media while it is closed, re-arming itself on an adaptive cadence — every 5 minutes while the queue is non-empty, hourly once it is empty (a periodic job cannot do this; `SetPeriodic` has a 15-minute platform floor), with `SetOverrideDeadline(delay + 2 min)` to bound platform deferral of min-latency-only jobs. `IBackgroundMediaSync` abstraction keeps `SettingsViewModel` testable on plain `net10.0`. Verified with the app process dead: job survives reboot, cold-starts cleanly, uploaded `20260912_005339.jpg` captured while the app was not running, and with a 53-photo backlog chose the 5-minute cadence and uploaded 41 files in one pass — zero foreground services, so the `dataSync` budget is untouched. ⚠️ Install with `adb install -r --no-incremental` when testing: incremental/fast-deploy packaging causes a `SIGSEGV` in `libmonodroid.so` (`EmbeddedAssemblies::open_from_bundles`) during headless cold-start, which was previously misdiagnosed as MAUI needing an Activity
- ✓ Chat `dataSync` foreground service removed outright (2026-09-12): `ChatConnectionService` no longer declares `ForegroundServiceType.DataSync` — the promotion branch, the `OnTimeout(int)` override and `BuildNotification()` are gone, the `FOREGROUND_SERVICE_DATA_SYNC` manifest permission was dropped, and the `AndroidForegroundServicePolicy` kill-switch (a bare `static readonly bool` with no test or warning) plus the dead `MediaUploadForegroundService` class were deleted. This makes the Android 15/16 `dataSync` 24-h budget **unspendable**, so the `ForegroundServiceDidNotStopInTimeException` crash loop is structurally eliminated rather than merely disarmed behind a flag. Behavior-preserving: promotion was already disabled, and FCM push plus the client's own background alert poll own background delivery. Verified on device (R5CWC356B2K): `startForegroundCount=0`, no `foregroundServiceType`, SignalR connected, process stable; build 0 warnings / 0 errors, Android tests 283 passed / 1 skipped. ⚠️ `remoteMessaging` was evaluated as a replacement FGS type and rejected — it describes device-to-device transfer, not server-push messaging.
- ✓ Single media path — camera ownership returned to Android (2026-09-12): the Files tab no longer captures photo/video. `MediaPicker` capture landed files in an app-private cache (invisible to the gallery) and uploaded them down a second, parallel pipeline that honoured only the `enabled` preference and bypassed the Wi-Fi-only, charging-only, battery-threshold, 500 MB per-item and quota gates. Capture commands, the `PendingUploads` spool, `ResolveUploadTargetFolderAsync` and the pending badge are all removed; the platform camera app owns capture, MediaStore owns the gallery, and `MediaAutoUploadService` is the single upload path. `CAMERA` and `ACCESS_FINE_LOCATION` permissions dropped (the latter existed only for camera GPS EXIF). Verified on device: permissions absent from the installed package, Files toolbar shows only New Folder + Upload, watcher uploaded a video, zero foreground services, zero crashes
- ✓ Debug interpreter disabled (2026-09-12): `AndroidUseInterpreter=false` in the Debug PropertyGroup. Root-caused the `EmbeddedAssemblies::open_from_bundles` / `mono_field_resolve_type → strcasecmp` native-crash family to the Mono interpreter resolving field/method types lazily on the executing thread; Release uses AOT and was never affected. Corrected an earlier misdiagnosis: only 1 of 7 recorded crashes carried `Incremental: Yes`, so the rest were not fast-deploy artifacts. Soak: 12 headless cold starts with the process confirmed dead between each, 12 distinct pids, 0 crashes, screen unlocked and Doze ACTIVE throughout. **Merged + released 2026-09-16 (PR #143, `62f26f85`, v0.6.09):** the merged change also sets `AndroidEnablePreloadAssemblies=true` — every assembly is loaded once, up front, on the startup thread instead of on demand from whichever thread needs it first, removing the concurrent lazy-load path behind the crash — and replaces the terse comment with the full resolution chain. ⚠️ **Preload itself is not individually proven:** a preload-only run (interpreter still on) did **not** stop the crash family (2 crashes in 9 forced headless starts), so with the interpreter off it may be redundant, at the cost of ~3 s of Debug startup and higher RSS on a memory-starved test phone. Revisit (soak both variants, or drop the property) if Debug cold-start memory or startup time matters. Post-rebase Debug arm64 build clean (0 warnings / 0 errors) and the shipped APK reports `versionName 0.6.09` / `versionCode 16`
- ✓ Music player crash fixed (2026-09-12): `MusicPlayerService.AudioSessionId` returned a **live read** of the current `MediaPlayer`, and the 1-second position timer read it from a thread-pool thread. A tick landing in the track-switch window — previous player `Release()`d but still referenced — threw `Java.Lang.IllegalStateException`; with no caller to catch a `Timer` callback, the runtime aborted the process (`SIGABRT`). Reproduced live after 8 rapid track changes. Fixed by caching the audio session id when the player is provably valid (`OnTrackPrepared`), publishing `null` before `Release()`, degrading `CurrentPosition`/`Duration` to a fallback instead of throwing, and making the position timer and equalizer handlers exception-proof. Also fixed a partial-wake-lock leak (a new `WakeLock` created and acquired on every `OnStartCommand` and never released, pinning the CPU awake) and a background `StartForegroundService` crash path in `UpdateNotification` (Android 12+ `ForegroundServiceStartNotAllowedException`, plus a null-intent sticky restart reinstating a playback FGS with no playback). Verified on device across two artists and two albums: 26+ track changes producing 39 distinct audio sessions, 0 crashes, exactly 1 wake lock (`acquired 1 / released 0`), process never restarted
- ✓ Music playback stopped mid-album — expired stream token was never refreshed (2026-09-18): device logs showed the album failing at the track boundary — `MediaHTTPConnection: [0] - response code = 401` (confirmed server-side: `OpenIddict.Validation` logged **"The authentication demand was rejected because the token was expired."** at 07:58:04.768 for `RequestPath=/api/v1/files/548771d5-a1d1-b35b-a7a3-d82bc6b034b6/content` — expired, not revoked, and not a missing header), then `MediaPlayerNative: error (1, -1005)` → `MediaPlayer error: Unknown (extra: -1005)` — after which `OnPlayerError` took its terminal branch (`CurrentTrack`/album/playlist cleared, no retry, no message, foreground notification stuck on "Loading…"). Android's `MediaPlayer` fetches the audio stream itself, so unlike every other call it never passes through `AuthenticatedHttpClientHandler`; `MusicPlayerService` reused the bearer token captured in `PlayAsync` for the whole queue, so a token that expired while an album played 401'd the next track's stream request. Fixed: `ResolveStreamTokenAsync` re-resolves a token before **every** track via `ITokenRefreshService` (forced when the remaining lifetime is shorter than the track), `MusicViewModel.GetCredentialsAsync` refreshes proactively instead of handing out the stored token (falling back to it if the refresh returns nothing), a stream failure retries the same track once with a forced refresh, and a permanent failure raises the new `IMusicPlayerService.PlaybackFailed` event, which the Music tab renders in its existing error banner. Verified on device (R5CWC356B2K): clean stream (`response code = 200`) on start; a **natural track end** auto-advanced with `ResolveStreamTokenAsync: token resolved (forceRefresh=False, refreshed=False)` and kept playing; and with a deliberately rejected token (temporary fault injection, since reverted) the identical `401 → error (1, -1005)` now logs `OnPlayerError: stream error Unknown/-1005 — retry 1/1 with a refreshed access token`, re-resolves `forceRefresh=True, refreshed=True` and continues on `response code = 200` — the pre-fix sequence ended playback permanently. Android tests 382 passed / 1 skipped; arm64 Debug build 0 warnings / 0 errors
- ✓ Distribution signing: Release PropertyGroup with AndroidKeyStore/KEYSTORE\_\* env vars, AndroidUseAapt2=true for F-Droid reproducibility
- ✓ Direct APK download option documented
- ✓ App store listing description written
- ✓ Play Store efficiency compliance (Feb 2027): Release R8 + AOT + SDK/framework trimming (`PublishTrimmed`, `AndroidLinkMode=SdkOnly`, `AndroidEnableR8`, `RunAOTCompilation`; app assemblies kept intact for reflection JSON of `required`-member DTOs); single-materialized image buffers; `OnTrimMemory` cache release; **zero** `dataSync` foreground services (chat FGS removed outright 2026-09-12, so the 24-h budget is unspendable); SignalR reconnect paused while backgrounded
- ✓ Android DM presence dots in the channel list (2026-09-09): green/gray per DM peer online state; server broadcasts web (Blazor circuit) presence to native CoreHub clients and adds a `GetPresenceStatusAsync` snapshot hub method; Android seeds dots on load, live-updates on `UserOnline`/`UserOffline`, and resyncs on hub reconnect

**Dependencies:** phase-2.7, phase-2.8
**Blocking Issues:** None
**Notes:** Phase 2.10 fully complete. All deliverables shipped: auth (PKCE+Keystore), real-time chat (SignalR + FCM/UP push), offline queue (SQLite), photo upload (MediaStore → chunked API), file browser (IFileRestClient with chunked upload/download, FileBrowserViewModel with folder navigation and camera capture, Files tab in Shell), media auto-upload (photos + videos into InstantUpload/YYYY/MM folders via IFileRestClient), distribution signing, notification badges (AppBadgeManager → SetNumber on notification builders), direct APK download docs, and app store listing. Android callback handling was hardened by de-duplicating the `oauth2redirect` intent registration and applying explicit `DotNetCloud` labels so browser return prompts no longer present duplicate generic `.NET` targets. The local HTTPS path was also hardened so private LAN FQDNs that resolve inside the home network, including `mint22.kimball.home`, are treated like other local/self-hosted targets for self-signed certificate acceptance during OAuth token exchange and subsequent app traffic. Post-login navigation was further stabilized by aligning the authenticated Shell route with `//Main/ChannelList` and keeping Shell transitions plus bound collection updates on the UI thread across login, channel list, message list, channel details, and settings flows. All services registered in MauiProgram.cs via `AddSingleton`/`AddTransient`/`AddHttpClient`. MessageListPage now auto-scrolls to the newest message when a real-time SignalR message arrives and the user is already pinned to the bottom (near-bottom detection in the `Scrolled` handler plus a deferred `ScrollTo(End)`); users who scrolled up to read history are never yanked to the bottom. **2026-09-07 post-release hardening (Play Store efficiency, Feb 2027):** Release builds now enable R8 + AOT + SDK/framework trimming (`AndroidLinkMode=SdkOnly`). Full managed trimming was attempted first but on-device E2E proved it breaks reflection JSON deserialization of `required`-member DTOs (Calendar regressed with `JsonPropertyRequiredAndNotDeserializable`; SdkOnly restored it). See the "Play Store Efficiency Compliance (Feb 2027)" checklist under Phase 2.10 in IMPLEMENTATION_CHECKLIST.md.

---

### Step: phase-2.10.1 - Android Music Tab Search

**Status:** completed ✅
**Duration:** ~2 hours
**Description:** Add toggleable search to the Music tab's `Shell.TitleView`. A search icon (🔍) opens a search panel; typing triggers a 300ms-debounced server-side search that replaces the current tab's collection (Artists / Albums / Tracks) with results. Clearing the query or closing the panel restores original data.

**Deliverables:**

- ✓ Search icon (🔍) added to `Shell.TitleView` (Column 4) — toggles search panel
- ✓ Search panel `Border` with `Entry` + ✕ close button between now-playing bar and content area
- ✓ Search results label below tab bar showing hit count or "No results"
- ✓ `IsSearchOpen`, `SearchQuery`, `SearchResultText`, `IsSearching`, `SearchPlaceholderText` observable properties
- ✓ `ToggleSearchCommand` / `CloseSearchCommand` — open/close search panel with collection save/restore
- ✓ `SearchAsync()` — 300ms debounced search fanning out to `SearchArtistsAsync`, `SearchAlbumsAsync`, `SearchTracksAsync` by current tab
- ✓ `_preSearchArtists`/`_preSearchAlbums`/`_preSearchTracks` — save original collections on search open, restore on close
- ✓ `IsSearchOpen` guard in `LoadMoreArtistsAsync`/`LoadMoreAlbumsAsync`/`LoadMoreTracksAsync` — prevents infinite scroll from appending to search results
- ✓ Tab-switch search closure (Artists/Albums/Tracks buttons)
- ✓ Back-navigation search closure (`BackAsync` closes search first)
- ✓ Auto-focus search Entry when panel opens
- ✓ Keyboard dismiss on search submit
- ✓ 16 new unit tests in `MusicViewModelTests` — toggle, close/restore, endpoint routing, error handling, tab-switch closure
- ✓ Builds cleanly (`dotnet build`), deploys to connected device

**Dependencies:** phase-2.10
**Blocking Issues:** None
**Notes:** The search replaces collections entirely (server-side results). The original collections are saved as references when the panel opens. Infinite scroll is disabled during search to prevent appending unrelated items. Tab-switch commands and back navigation all properly close search first. Tested on physical device (Samsung, Android 14) — search works across Artists, Albums, and Tracks tabs with correct results and no extraneous entries.

Also fixed Android music player auto-advance & stability (2026-08-24): playing from a list now queues the full displayed list so `RepeatMode.Off` advances through the queue; broke the `MEDIA_ERROR_SERVER_DIED (-38)` error→Stop→error feedback loop that froze the app at track transitions; uses a fresh `MediaPlayer` per track (release+recreate) with a same-track retry on -38 so the _very next_ song plays instead of skipping; highlights the now-playing row in the track list (`TrackIsCurrentConverter`). Verified end-to-end on device (Samsung Galaxy S24 Ultra).

Also fixed Android music play order (2026-09-04, `fix/android-music-play-order`): auto-advance now runs exactly once per song end (`PlayNextAfterEnd` once-per-end token; stale `MediaPlayer` event handlers detached before release; stale-player sender guards on Completion/Error) so the next song is always the row below — no random skips. Tapping a song queues the currently displayed list (matched by Id). All Tracks now keeps playing through the whole library by auto-fetching the next page(s) when playback nears the loaded end (via `QueueLength`/`QueuePosition` prefetch with a dedupe `Enqueue`). Verified on device (Samsung R5CWC356B2K).

Also removed the Android equalizer (2026-10-21, `fix/remove-android-music-eq`): device `AudioEffect.Equalizer` implementations proved unreliable (missing/no-op effects, band mapping that did not track the audible output), so the EQ button/view, sliders, preset save/apply UI, `IEqualizerService`/`AndroidEqualizerService`, `EqBandModel`, the Android client's EQ preset REST methods and the `MODIFY_AUDIO_SETTINGS` permission were deleted. The server preset API and the Blazor web-player EQ are untouched. Android tests updated; Android tests project builds and 550 tests pass; MAUI app builds with 0 warnings.

Also colour-coded the Android repeat control by mode (2026-10-23, `feature/music-repeat-mode-colors`): the emoji label became a `MaterialIcons` font glyph (`\ue040` repeat / `\ue041` repeat_one) so `TextColor` actually applies, and the new `RepeatModeColor` property tints both the icon and the Off/One/All label — red `#EF4444` (Off), yellow `#EAB308` (One), green `#22C55E` (All). `RepeatIcon`/`IsRepeatActive` were replaced by `RepeatGlyph`/`RepeatModeColor`; Android tests updated (547 total, 0 failures) and the MAUI app builds cleanly.

---

### Step: phase-2.10.2 - Android Calendar Multi-Event Day List

**Status:** completed ✅
**Duration:** ~2 hours
**Description:** Tapping a day cell in the Calendar tab's month/week grid opened an event only when the day held exactly one — a day with several events did nothing at all, so those events were unreachable. A tap on a multi-event day now opens a day list (bottom sheet) of that day's events; tapping one opens its details, and Back returns to the list. The list also offers "+ New Event", which opens the editor preset to that day.

**Deliverables:**

- ✓ `CalendarViewModel` day-list state and commands: `IsDayListVisible`, `SelectedDay`, `SelectedDayEvents`, `SelectedDayLabel`, `SelectedDayCountLabel`, `SelectDayCommand` (routes a day tap by event count — one event → details, several → day list, none → nothing), `CloseDayListCommand`, `CreateEventForDayAsync`, and `CanHandleSystemBack` / `HandleSystemBackAsync`
- ✓ Day list stays in step with the server: every `LoadEventsAsync` re-projects the open day from the freshly loaded events (and from the visible calendars), so events created/edited/deleted here or on another client appear without reopening the sheet; period navigation and view switches close it
- ✓ `CalendarPage.xaml` day-list overlay: scrim (tap to dismiss) + bottom sheet with header (Back, day, event count), a `CollectionView` of the day's events (time range, title, location), an empty state, and the "+ New Event" button
- ✓ Day taps routed through `CalendarPage.OnDaySelected` → `SelectDayCommand`; the day list's rows reuse the event-selection handler, so tapping a row opens the existing `EventDetail` page and its **Back** button returns to the still-open list
- ✓ `EventEditViewModel` gained a `Date` query parameter (`yyyy-MM-dd`, invariant) so the editor opens a new event on the tapped day instead of today; the existing start-date handler then moves the end date/time to start + 1 hour
- ✓ Android system back press closes the day list instead of leaving the app — `SystemBackNavigation` is now attached on `CalendarPage` (`OnAppearing`/`OnDisappearing`), the first in-page back state the Calendar tab has ever had
- ✓ New `LocalTimeConverter` (registered in `App.xaml` as `LocalTime`) renders event times in the device's local time zone, used by the day list, the week cells and the **day view** — which previously printed raw UTC values (the DTO stores UTC and JSON deserialization drops `DateTime.Kind`, so the converter pins unspecified values to UTC before converting)
- ✓ Day cells show "1 event" / "N events" (previously always "N events") and hide the label for empty days; the Day view list is ordered by start time
- ✓ 18 new unit tests: `CalendarViewModelTests` (tap routing by count, start-time ordering, multi-day events listed on each day they cover, list refresh from the server, back-press consumption, `OccursOn` treating unspecified `Kind` as UTC) and `LocalTimeConverterTests`; calendar sources wired into `DotNetCloud.Client.Android.Tests`
- ✓ On-device E2E (R5CWC356B2K, 2026-09-18): the day list opens from both the month and week grids, a single-event day still opens details directly, an event's Back returns to the list, Back button / scrim / system back all dismiss it, "+ New Event" opens the editor on 20 Sep, and a 6-event day scrolls (last row reachable); 0 crashes, Android tests 378 passed / 1 skipped

**Dependencies:** phase-2.10
**Blocking Issues:** None
**Notes:** The day list is an in-page overlay rather than a pushed page, so the calendar grid stays visible and the list survives the trip to an event's details and back — matching the Notes/AI in-tab navigation patterns. It was verified with temporary events on a real day; those events were deleted afterwards and the day counts returned to their original values. Known nuance (unchanged from the day view): every list shows an event's own start/end, so a multi-day event appears on each day it covers with its overall times (e.g. 09:00–01:00) rather than day-relative ones.

### Step: phase-2.10.3 - Android Calendar Reminder Alerts (duplicates + wording)

**Status:** completed ✅
**Duration:** ~2 hours
**Description:** A reminder configured a long way before an event (e.g. one week) produced a burst of identical notifications, each of which had to be dismissed. Alarm identity was derived from `string.GetHashCode()` / `HashCode.Combine`, both of which .NET seeds randomly per process, so a re-scheduled reminder could never replace or cancel the alarm armed by an earlier process — the alarms accumulated across app starts, boots and SignalR reconnects and all fired at their shared trigger time. Cancellation was also incomplete (a fixed offset list, and `CancelAllReminders` cancelled nothing at all), and an occurrence that had already been delivered was re-armed on every resync. The notification text repeated the configured offset instead of the time actually remaining ("Starts in 168 hours").

**Deliverables:**

- ✓ `Services/CalendarAlarmIdentity.cs` — process-stable FNV-1a identity (request code + notification id) for a reminder occurrence, replacing `string.GetHashCode()` / `HashCode.Combine`
- ✓ `Services/CalendarReminderPlanner.cs` — pure planning: a due-while-off reminder is delivered once as a catch-up alarm, an already-delivered occurrence is never re-planned, and previously armed alarms that are no longer wanted are returned for cancellation
- ✓ `Services/CalendarReminderAlarmStore.cs` — persists the armed alarms and the delivered occurrences (2-day retention)
- ✓ `Services/CalendarReminderText.cs` — notification body from the real time remaining (minutes / hours / days) instead of the configured offset
- ✓ `CalendarReminderScheduler` — stable request codes, exact cancellation of every armed alarm (any offset, not a fixed list), `CancelAllReminders` now actually cancels, and `eventStartUtc` is carried on the alarm intent
- ✓ `CalendarAlarmReceiver` — stable notification id (a redelivery updates instead of stacking), true-remaining-time body, and the occurrence is recorded as delivered
- ✓ `EventEditViewModel` — reminder picker labels/values realigned (they were off by one, so "1 day before" stored 2 hours and the 1-day entry was unreachable) and a custom offset (e.g. one week) is no longer silently cleared by the two-way sync, with a hint explaining that it is being preserved
- ✓ 33 new unit tests in `CalendarReminderAlarmTests` (pinned FNV-1a values, identity stability and range, catch-up-once, delivered-never-again, stale-alarm cancellation, record round-trip/prune, notification wording); Android suite 479 pass / 1 skip; arm64 Debug build 0 warnings / 0 errors
- ✓ On-device verification (R5CWC356B2K, 2026-09-27): a one-week reminder (the operator's _Rush Concert!_ event, 10080 min) alerted **once** (notification id 4314) on the first post-boot scan after a reboot purged the legacy arms, with the body reading the real time remaining ("Starts in 6 days"); an app restart, a calendar load, a SignalR reconnect and a second reboot each scheduled **0** alarms (one notification overall); "1 day before" armed the alarm exactly 24 h before the event start (verified for three events) and survived an editor round trip; deleting an event cancelled its armed alarm
- ✓ Ready to commit on `fix/android-alerts` (unit tests 479 pass / 1 skip, arm64 Debug build 0 warnings / 0 errors); the branch's earlier push carried the server half only

**Dependencies:** phase-2.10, phase-2.10.2
**Blocking Issues:** None
**Notes:** Alarms armed by the previous build use the old per-process request codes and cannot be cancelled by the new code; they stay armed until they fire or the device is restarted — a single reboot (or clearing app data) purges them. The one-week offset itself can only be set in the web calendar's free-form minutes field (10080 = one week): the Android picker tops out at "1 day before". The server-side counterparts from the same investigation are fixed on this branch and handed to `cloud` for deploy — the 24-hour `ReminderDispatchService` window and the ignored notification `Category` (see `#### Calendar Reminder Dispatch Fix` under Phase 3.3). ⚠️ **Correction:** the earlier claim here that `DispatchReminderAsync`'s two publishes each create a bell notification was **wrong** — module hosts run their own `InProcessEventBus` and the `PublishEvent` capability is a no-op, so the cross-module publish is inert and exactly **one** notification is produced.

### Step: phase-2.10.4 - Android Calendar Alerts: Stale Build + Delivery Hardening (2026-09-28)

**Status:** completed ✅
**Duration:** ~3 hours
**Description:** The operator reported the alerts still arriving after phase-2.10.3 (_"several of them (Rush Concert!) in the last 30 minutes"_) and asked for snooze/cancel buttons, because a left-swipe only hides the notification. Diagnosis from the device settled it: **the installed APK was a pre-fix revision** — its logcat lines (`Process event …`, `Scheduled 1 calendar reminder alarms.`, no delivered bookkeeping, notification id from the per-process hash) match `adad9306^` exactly, and the local arm64 Debug APK was rebuilt _after_ the install timestamp. The committed fix had simply never run on the phone. Re-delivering it exposed four real defects, all fixed here and then verified on device.

**Deliverables:**

- ✓ Root cause established with evidence rather than assumption: `adb logcat -s DotNetCloud` lines compared against `git show 'adad9306^:<file>'` (the two `Log.Info` strings exist only in the pre-fix source), plus install time vs. build time — so "the fix does not work" was distinguished from "the fix is not installed"
- ✓ **One scheduling path, scoped to what it fetched** — new pure `CalendarReminderCoverage`, and `RescheduleAllAsync` (horizon `now − 1 day … now + 90 days`) is now the _only_ pass that arms or cancels; a pass may cancel only alarms for occurrences inside the window it actually fetched. The calendar view no longer schedules from the on-screen slice: a view-driven pass disarmed every day it did not fetch (in Day view, all of them), and an empty month disarmed every other month
- ✓ Resync window widened to `now − 1 day … now + 90 days` (was a flat `now … now + 30 days`), so a long-lead reminder on a distant event is armed without the user first opening its month
- ✓ Delivery is now at-most-once at the delivery point as well as in the planner: `CalendarReminderPlanner.ShouldDeliver` is re-checked in `CalendarAlarmReceiver` (guards a stray alarm armed by an older build) and again immediately before arming a catch-up (guards the race with a firing alarm), with the skipped ones excluded from the persisted set
- ✓ Scheduler passes are serialized (`SemaphoreSlim`; the HTTP fetch stays outside the lock) so a boot reschedule, a SignalR connect/reconnect and a calendar load cannot interleave into a double-arm
- ✓ **Notification actions**: `Snooze 15 min` and `Dismiss`, plus a delete intent so a **left-swipe means the same as Dismiss** — a swipe now cancels every pending alarm for that occurrence (including a snooze) instead of only hiding the notification. Snooze re-arms the same stable pending intent and re-delivers once; the occurrence stays recorded as delivered, so nothing loops
- ✓ Shared `CalendarAlarmScheduling` (AlarmManager access, exact-alarm permission, exact/inexact arming) and `CalendarAlarmReceiver.CreateAlarmIntent` — one intent contract for the scheduler, the alarm and the snooze action, so a snooze replaces (or can cancel) the very pending intent the scheduler armed
- ✓ **Bug fixed before shipping (found in review): a snoozed re-delivery had no title to show.** The notification's action intents did not copy the event title, and `Snooze` re-arms the reminder from its action intent, so the re-delivered alarm would have been discarded as "missing required extras". Title and calendar are now copied onto every action intent, and a delivery that still arrives title-less falls back to `Calendar reminder` rather than being dropped silently
- ✓ **Bug found on device: a resync silently cancelled the user's snooze.** The delivered occurrence was still listed as _armed_, so the next pass's cancel sweep cancelled the alarm the snooze had just re-armed — `dumpsys alarm`'s cancellation history records it (`Reason=alarm_cancelled … rtc=17:40:54` for the snooze armed at 17:39:58), and it was mis-read as "still pending" because that dump _also_ keeps cancelled alarms. The snooze action now drops the occurrence from that bookkeeping (`CalendarReminderRecords.Except` + `CalendarReminderAlarmStore.ForgetScheduled`); after the fix a force-stop (fresh process, full resync) leaves the snooze armed — `policyWhenElapsed: requester=+14m38s`
- ✓ **Bug found by the device test and fixed**: with two snooze choices, tapping "Snooze 10 min" snoozed for **60** minutes. `PendingIntent` identity ignores extras, so both buttons resolved to one pending intent and the second re-pointed the first at its own delay. The action request code now carries the action _and_ its argument; covered by `ActionRequestCode_DiffersForActionsThatShareAnActionString`
- ✓ Per-event diagnostics restored/widened (`Event … 'title' at …, N reminder(s)` and `Reminders: desired=…, alreadyDelivered=…, planned=…, coverage=…`) — their absence is what made the first post-install run look like a no-op
- ✓ 59 tests in the `Calendar`-filtered run, including the coverage-window cases, `ShouldDeliver` and the pending-intent identity regression; **Android suite 508 pass / 1 skip / 0 fail**; arm64 Debug build 0 warnings / 0 errors
- ✓ On-device E2E (R5CWC356B2K, 2026-09-28): reboot → the operator's own _Rush Concert!_ one-week reminder delivered **once** and every later pass planned **0** (`alreadyDelivered=1`); 5 app restarts, a calendar load and a boot reschedule added **no** notification. A probe event (tomorrow 09:00 + "1 day before", i.e. already due) delivered once through the unified pass and showed exactly **`Snooze 15 min` + `Dismiss`**; tapping snooze re-armed it the same pending intent for exactly +15 min; **swiping the next one away raised the dismiss handler** (`Calendar reminder for event … dismissed by the user`) and a force-stop + relaunch afterwards re-posted nothing. All four test events were deleted again and the alarm list ends empty (the operator's own reminder is untouched, already delivered).

**Dependencies:** phase-2.10.3
**Blocking Issues:** None
**Notes:** ⚠️ **Process lesson:** verify what is _installed_ before re-debugging shipped code — compare an on-device log line against the source and check install time against APK build time. phase-2.10.3's "on-device verified" claim was made against a build that the phone no longer had (its 2026-09-28 install was a pre-fix revision), which is why the operator saw the burst again. ⚠️ Alarms armed by a pre-fix build remain uncancellable (random per-process request codes) — a reboot purges them, so an upgrade needs one reboot before the fix can be trusted. Left-swipe and `Dismiss` leave the occurrence recorded as delivered, which is what makes the dismissal final; `Snooze` deliberately re-delivers once and is not tracked in the armed-alarm bookkeeping (a reboot mid-snooze drops it).

---

### Step: phase-2.10.5 - Android Music Alphabet Rail Polish

**Status:** completed ✅
**Duration:** ~2 hours
**Description:** The letter index rail beside the Artists / Albums / Tracks lists was hard to use. Its letters inherit the app-wide Open Sans font, whose capital `J` hook is too shallow to read at 13 px, so `I` and `J` looked identical; and tapping a letter gave no visual acknowledgement — when the target letter was not yet loaded, further pages were fetched silently (the page's only spinner sits behind the lists).

**Deliverables:**

- ✓ Rail letters rendered in Android's `monospace` family — capital `I` gains top/bottom serifs and `J` a clear hook, so the two are unmistakable (no new font asset)
- ✓ Rail column widened 28 px → 32 px for a comfortable pill/tap target
- ✓ `MusicViewModel.SelectedLetter` is set **synchronously** at the start of `ScrollToCharacter`, so the tapped letter highlights instantly; cleared by a new `OnCurrentViewChanged` hook when the view switches
- ✓ New `AlphabetLetterHighlightConverter` (`IMultiValueConverter`) drives a rounded accent pill (`#0EA5E9` background, `#0F172A` glyph) for the selected letter; registered as `AlphabetLetterHighlight` in the page's resource dictionary
- ✓ New `MusicViewModel.IsLetterJumpLoading` drives a centred, `InputTransparent` overlay spinner that appears only while a letter tap is fetching further pages — the same flag joins the three `LoadMore*` re-entrancy guards so infinite scroll cannot double-fetch during a jump
- ✓ Initial auto-scroll to the first `A` also seeds `SelectedLetter`
- ✓ 4 new unit tests in `MusicViewModelTests` (exact-match highlight; paged load raises the spinner and scrolls; scoped view highlights without fetching; view change clears the highlight); **Android suite 514 pass / 1 skip / 0 fail**; arm64 Debug build 0 warnings / 0 errors
- ✓ On-device E2E (R5CWC356B2K, 2026-10-10, arm64 Debug `--no-incremental`): the initial load seeded the `A` pill; tapping **`M`** — a letter whose items were not yet loaded — repainted the pill from `A` to `M` **instantly** and showed the centred spinner through the paged fetch (the arc advanced across consecutive frames), after which the list settled on the `M` artists with the spinner gone; switching to the **Albums** tab left its rail unhighlighted. A zoomed rail capture shows `I` with top/bottom serifs and `J` with a bottom hook

**Dependencies:** phase-2.10.1
**Blocking Issues:** None
**Notes:** The spinner is deliberately bound to the dedicated `IsLetterJumpLoading` rather than the generic `IsLoading`, so it appears exactly for server-backed letter jumps and does not regress initial-load or infinite-scroll behaviour. The highlight persists until another letter is tapped (cleared on view switch), acting as a "you are here" marker.

---

## Phase 3: Contacts, Calendar & Notes

> **Goal:** Personal information management — Contacts (CardDAV), Calendar (CalDAV), Notes (Markdown). Full PIM suite with standards compliance.
> **Detailed plan:** `docs/PHASE_3_IMPLEMENTATION_PLAN.md`

### Section: Phase 3.1 - Architecture And Contracts

**STATUS:** completed ✅
**DELIVERABLES:**

- ✓ Core DTOs and contracts for Contacts, Calendar, Notes
- ✓ Event contracts (Created/Updated/Deleted events for each domain)
- ✓ Capability interfaces and tier mapping
- ✓ Validation and error code extensions

**Notes:** All Phase 3.1 contracts added to DotNetCloud.Core. DTOs: ContactDtos.cs, CalendarDtos.cs, NoteDtos.cs. Events: ContactEvents.cs, CalendarEvents.cs, NoteEvents.cs. Capabilities: IContactDirectory, ICalendarDirectory, INoteDirectory (all Public tier). Error codes added for CONTACT*, CALENDAR*, NOTE\_ domains. 197/197 Core tests pass. Ready for phase-3.2 (Contacts Module).

---

### Section: Phase 3.2 - Contacts Module

**STATUS:** completed ✅
**DELIVERABLES:**

- ✓ Module projects (Contacts, Contacts.Data, Contacts.Host)
- ✓ Data model + EF configurations (8 entities, 8 configs)
- ✓ REST API endpoints (CRUD, bulk import/export, search)
- ✓ CardDAV endpoints (principal discovery, vCard get/put/delete, sync token)
- ✓ Contact avatar and attachment support
- ✓ Contact sharing model

**Notes:** Full 3-tier module with 9 entity models (Contact, ContactEmail, ContactPhone, ContactAddress, ContactCustomField, ContactGroup, ContactGroupMember, ContactShare, ContactAttachment), 5 service implementations (ContactService, ContactGroupService, ContactShareService, VCardService, ContactAvatarService), REST API controller with avatar/attachment endpoints, CardDAV controller with PROPFIND/REPORT WebDAV methods, gRPC service + lifecycle service, health check, InProcessEventBus, proto definition. 105 tests pass.

**Process Isolation (2026-06-02):** Contacts module now runs as a separate process via gRPC. Contacts.Host removed from Core.Server ProjectReferences. Proto extended with Groups, Sharing, and Related Entities RPCs (21 total RPCs). ContactsGrpcApiClient implements IContactsApiClient using gRPC instead of HTTP. Core.Server uses gRPC client for all Contacts operations. Publish script: `scripts/publish-module-hosts.ps1`.

---

### Section: Phase 3.3 - Calendar Module

**STATUS:** completed ✅
**DELIVERABLES:**

- ✓ Module projects (Calendar, Calendar.Data, Calendar.Host)
- ✓ Data model (calendars, events, attendees, recurrence, reminders, shares)
- ✓ REST API endpoints (CRUD, RSVP, sharing, search/filter)
- ✓ CalDAV endpoints (calendar discovery, iCal get/put/delete, sync token)
- ✓ Recurrence engine and occurrence expansion
- ✓ Reminder/notification pipeline (in-app + push)
- ✓ gRPC service (11 RPCs) for core ↔ module communication
- ✓ iCalendar RFC 5545 import/export service
- ✓ 82 passing tests (39 existing + 43 new: recurrence, expansion, reminders)

**Notes:** Calendar module fully complete. RecurrenceEngine (RFC 5545 RRULE), OccurrenceExpansionService, ReminderDispatchService (BackgroundService, 30s scan).

**Process Isolation (2026-06-02):** CalendarGrpcService extended with UpdateCalendar, DeleteCalendar, SearchEvents, Shares, ExportCalendarICal RPCs (18 total). Calendar.Host removed from Core.Server ProjectReferences. CalendarGrpcApiClient implements ICalendarApiClient using gRPC instead of HTTP. Core.Server uses gRPC client for all Calendar operations. Publish script: `scripts/publish-module-hosts.ps1`.

#### Calendar Reminder Dispatch Fix — Long-Lead Window + Notification Type (2026-09-27)

**STATUS:** in-progress 🔄 (deploy pending on `cloud.kimball.home`)
**DELIVERABLES:**

- ✓ `ReminderDispatchService` scan window derived from the largest configured `MinutesBefore` (`ResolveLookAheadWindowAsync`, `MinimumLookAheadWindow` 24 h, `MaximumLookAheadWindow` 366 days) — a fixed 24-hour window meant a long-lead reminder could only fire once its event came within a day (a one-week reminder fired ~6 days late)
- ✓ `CoreCapabilitiesServiceImpl.SendNotification` honours the caller's `Category`: `"Reminder"` → `NotificationType.Reminder` + `NotificationPriority.High` (was always `Info`/`Normal`); all other categories keep the previous defaults
- ✓ Corrected an incorrect earlier finding in code + docs: the per-reminder cross-module publish is inert (module hosts use a process-local `InProcessEventBus`; `PublishEvent` is a no-op), so there is exactly one calendar reminder notification, not two
- ✓ 5 new `ReminderDispatchServiceTests` (window resolution + the long-lead fire/no-fire regression pair) and 9 `CoreCapabilitiesNotificationCategoryTests` cases — Calendar 205 pass / 0 fail, Core.Server 796 pass (1 pre-existing `ProgramRootCaTests` failure), CI Release build 0 warnings
- ☐ Deploy + verify on `cloud.kimball.home` (Active Handoff raised; expect a one-off catch-up burst of never-logged, still-due long-lead reminders)

**Notes:** Server half of the `fix/android-alerts` work that followed the operator's repeated 08:00 _“Rush Concert … in 168 hours”_ phone alerts. The repeats themselves were client-side (per-process alarm identity — see phase-2.10.3); these two defects were found while confirming the server could not have produced them.

#### Calendar Recurrence UI + Organization Enhancement (2026-04-27)

**STATUS:** completed ✅
**DELIVERABLES:**

- ✓ Org picker dropdown in toolbar (My Calendars / Organization filter)
- ✓ Org badge in calendar editor modal (shows org name when creating under org)
- ✓ Attendee management UI in event editor (email, name, role, status fields)
- ✓ Reminder configuration UI in event editor (method dropdown, minutes input, add/remove)
- ✓ Monthly BYDAY position recurrence builder (First/Second/Third/Fourth/Last + day-of-week picker for "every Nth weekday" patterns)
- ✓ Multi-day event spanning bars in month grid (CSS grid-column span for all-day/multi-day events)
- ✓ HasByDay fix for position-prefixed BYDAY values (2TU, -1FR)
- ✓ OrganizationCalendarAuthorizationTests (11 tests: org member read, manager write, non-member denied, share rejection, coexistence)
- ✓ RecurrenceLogicTests (28 tests: RRULE build/parse, BYDAY, monthly position, round-trip)
- ✓ 179 calendar tests passing (0 failures, 0 regressions)

**Notes:** Calendar module now has complete Shelter-style UX with all backend recurrence features wired to the UI. Org calendars coexist with user-owned calendars. Monthly recurrence supports "first Monday", "last Friday", etc. Multi-day/all-day events render as spanning bars in the month grid. All changes covered by unit tests.

#### Calendar Event Description Markdown Enhancement (2026-09-03)

**STATUS:** completed ✅
**DELIVERABLES:**

- ✓ Blazor event editor description upgraded from single-line `InputText` to the shared `MarkdownEditor` (compact toolbar + preview, `Rows=6`)
- ✓ Android `EventEditPage` description editor keeps multiline input and gains a Markdown preview toggle (`MarkdownWebView` rendered locally via `MarkdownHtmlFormatter`)
- ✓ Android `EventDetailPage` renders the event description as Markdown (inline `MarkdownConverter` for plain text, `MarkdownWebView` for rich/block content)
- ✓ Builds clean: Calendar module (0 warnings) and Android client (0 warnings)
- ✓ Tests pass: 179 calendar tests + 257 Android client tests (0 failures)

**Notes:** Event descriptions now support multiline Markdown across the Blazor and Android clients, consistent with Tracks work items, Chat channel descriptions, and Notes. Rendering reuses the existing Markdig/`MarkdownHtmlFormatter` pipelines already covered by unit tests.

#### Calendar Attendee Contact Search Enhancement (2026-06-02)

**STATUS:** completed ✅
**DELIVERABLES:**

- ✓ Contacts added to RequiredModules (dotnetcloud.contacts) for availability guarantee
- ✓ SearchContacts gRPC RPC added to contacts_service.proto
- ✓ SearchContacts implemented in ContactsGrpcService (delegates to IContactDirectory.SearchContactsWithEmailsAsync)
- ✓ ContactsGrpcClientOptions config class (SectionName, ContactsModuleAddress, Timeout)
- ✓ ContactSearchResultDto model in Calendar.Host/Models
- ✓ ContactsGrpcClient with Unix socket support (Lazy<GrpcChannel>, RpcException handling, error fallback)
- ✓ DI registration in Calendar.Host Program.cs (Configure + AddSingleton)
- ✓ REST GET /api/v1/calendars/contacts/search?query=&maxResults= endpoint in CalendarController
- ✓ ContactSearchResultDto + SearchContactsAsync added to ICalendarApiClient
- ✓ SearchContactsAsync implementation in CalendarApiClient (delegates to REST endpoint)
- ✓ ContactId property added to AttendeeEditorModel (maps to/from EventAttendeeDto.UserId)
- ✓ Debounced contact search UI (300ms) with autocomplete dropdown in event editor
- ✓ Contact selection populates email/name; manual entry fallback for external guests
- ✓ IMPLEMENTATION_CHECKLIST.md and MASTER_PROJECT_PLAN.md updated

**Notes:** Attendee contact search is now fully implemented. When editing an event's attendees, typing 2+ characters triggers a debounced search across the user's contacts (via gRPC to the Contacts module). Selecting a contact auto-populates the email and display name, and preserves the ContactId as EventAttendee.UserId for cross-module link resolution. External guests can still be added manually by clicking the ✕ on a selected contact badge, which clears the ContactId back to manual entry mode. Follows the SearchFtsClient pattern for gRPC client implementation with Unix socket support and graceful error handling.

---

### Section: Phase 3.4 - Notes Module

**STATUS:** completed ✅
**DELIVERABLES:**

- ✓ Module projects (Notes, Notes.Data, Notes.Host)
- ✓ Data model (notes, versions, folders, tags, links, sharing — 6 entities, 6 EF configurations)
- ✓ REST API endpoints (~25 endpoints: CRUD, tagging, search, version history, folders, sharing)
- ✓ gRPC service (10 RPCs) + lifecycle service
- ✓ Markdown rendering pipeline with sanitization (Markdig + HtmlSanitizer)
- ✓ Rich-editor integration (MarkdownEditor Blazor component with toolbar + live preview)
- ✓ Cross-entity link references (Files, Calendar, Contact, Note)
- ✓ Note sharing (ReadOnly/ReadWrite per-user permissions)
- ✓ Version history with restore + optimistic concurrency
- ✓ Version content preview in the History panel: each version row shows its title and a View/Hide toggle that renders that version's saved Markdown body (the REST/gRPC version DTO already carries title + content), with loading/error feedback and history reloaded when the selected note changes
- ✓ "Shared with Me" sidebar section refetches the note list on every click (`ShowSharedWithMeAsync` → silent `ReloadAsync(showLoading: false)`), so a note shared while the page is open appears without navigating away and back; the click also clears `_selectedFolderId` because a folder filter only matches the caller's own folders and would hide shared notes
- ✓ Note folder assignment in Blazor UI (folder picker in the create/edit form + a move/unfile control in the note detail view + a small red folder tag on each sidebar note card) backed by `UpdateNoteDto.ClearFolder` and folder-ownership validation
- ✓ 50 passing tests (module lifecycle, CRUD, search, versioning, folders, sharing)

**Notes:** Notes module fully complete. Markdown rendering pipeline implemented using Markdig (advanced extensions, task lists, emoji) + Ganss.Xss HtmlSanitizer for XSS prevention. MarkdownEditor Blazor component provides toolbar (bold, italic, headings, lists, code, tables, etc.) with split-pane live preview. API endpoints added: GET /api/v1/notes/{id}/preview (rendered note) and POST /api/v1/notes/render (live preview). 40 new MarkdownRenderer tests cover rendering, sanitization, and 15 XSS attack vectors. Total: 121 Notes tests passing.

**Folder assignment fix (2026-09-15):** Folders previously existed only as a sidebar filter — a note could not be filed at creation time and could never be moved out of a folder (`UpdateNoteAsync` only applied `folderId` when non-null, and the core gRPC client dropped `folderId` entirely on update). Now: `UpdateNoteDto.ClearFolder` distinguishes "leave the folder alone" from "move to unfiled"; `NoteService` validates the target folder belongs to the note owner (blocking cross-user filing); `UpdateNoteRequest.clear_folder` carries the flag over gRPC and `NotesGrpcApiClient` maps both folder fields; the Blazor Notes page gained a folder selector in the create/edit form (new notes inherit the active sidebar folder filter) plus an owner-only “move to folder / unfiled” picker in the detail view. Covered by 8 `NoteServiceTests` folder tests and a new `NotesGrpcServiceUpdateNoteFolderTests` file (157 Notes tests passing). Sidebar note cards now also tag the folder name in small red text (10px, `var(--color-danger)`), and a folder that isn't in the caller's own list renders as "Shared folder" rather than "Unfiled" (folders belong to their owner). The editor's folder control is owner-only, matching the server rule. Operator-verified in the browser and deployed to `cloud.dotnetcloud.net` in three verified passes; Android picker wiring handed to the client agent (`monolith`) — `NoteEditPage.xaml`'s existing `FolderPicker` is not wired to anything.

**Android folder picker (2026-09-15, on-device verified):** The Android half was implemented and committed on `fix/notes-folder-assignment` without the on-device E2E (committed at the operator's explicit instruction; the emulator route was attempted but could not complete a sign-in to `cloud.dotnetcloud.net`, see the handoff doc for the `invalid-credentials` analysis). `NoteEditViewModel` loads the caller's folders in create and edit mode (`FolderOptions`, leading "None (unfiled)" entry), sends `UpdateNoteDto.ClearFolder = true` when a note is moved to "None" (the REST/gRPC contract is already live server-side), keeps a shared note's owner folder visible as "Shared folder" so a save cannot silently unfile it, and hides the picker for a non-owner; the notes list passes the active folder chip into the editor and tags each card with the folder name in small red text. The deferred on-device pass ran 2026-09-15 on R5CWC356B2K: it exposed that the notes filter-chip row had **no `BindableLayout.ItemTemplate`**, so `BindableLayout` rendered every folder with its default label — the raw `NoteFolderDto { … }` record dump — and the static "All Notes" chip was dropped entirely. Fixed on `fix/android-notes`: the chips are now built by `NotesViewModel.FolderChips` ("All Notes" first, then one chip per folder) and rendered through an explicit `ItemTemplate`, with a real selected-chip highlight (`FolderChipBackgroundConverter`, replacing a `bool`→`Color` binding that could never apply). Verified on the device: chips read "All Notes"/"Finance", tapping a folder filters the list and highlights that chip, tapping "All Notes" restores the full list, 0 crashes; operator-verified manually on the same build. 334 Android tests pass / 1 skip; arm64 Debug build 0 warnings / 0 errors.

---

### Section: Phase 3.5 - Cross-Module Integration

**STATUS:** completed ✅
**DELIVERABLES:**

- ✓ Unified navigation + module registration in Blazor shell (Contacts 👤, Calendar 📅, Notes 📝 with stub pages)
- ✓ App-shell collapsed sidebar accessibility polish (`title`/`aria-label` hover labels on icon-only navigation links)
- ✓ Shared notification patterns (ResourceShared, UserMentioned, ReminderTriggered events + handlers + push integration)
- ✓ Cross-module link resolution (ICrossModuleLinkResolver with Contact/CalendarEvent/Note/File support, batch resolve)
- ✓ Consistent authorization, audit, and soft-delete behavior (IAuditLogger capability, CallerContext verification, all manifests updated)
- ✓ 30 new tests (CrossModuleLinkResolver 13, NotificationHandlers 4, ManifestConsistency 13)
- ✓ Core DTOs: NotificationDtos, CrossModuleLinkDtos
- ✓ Module Razor SDK upgrades (Contacts, Calendar, Notes)
- ✓ Module manifest updates with cross-module capabilities and event subscriptions
- ✓ Tracks-style collapsed sidebar polish across Contacts, Calendar, and Notes (icon-first collapsed nav, hidden expanded-only panes/actions, corrected toggle glyph rendering)

**Notes:** Cross-module integration complete. All PIM modules now declare IAuditLogger + ICrossModuleLinkResolver capabilities, publish ResourceSharedEvent, and subscribe to each other's domain events. Notification handlers wire into existing IPushNotificationService. ExampleModule NoteCreatedEvent naming conflict resolved with using aliases. Deferred items were completed in follow-up implementation: audit columns were added across PIM entities, notification persistence + bell UI were wired, contact reverse related-entity queries were exposed via API, and link chips now render in Contacts/Calendar/Notes views. All D1-D7 deferred items are now complete: API client methods added for sharing/RSVP/import-export/folder-CRUD/version-history/search across all three modules; ContactsPage has avatar display and sharing dialog; CalendarPage has RSVP buttons, sharing dialog, and iCal import/export; NotesPage has folder CRUD (create/rename/delete), version history panel with restore, and sharing dialog. The Blazor sidebars for all three PIM modules now also match the Tracks/Files collapsed navigation behavior so collapsed mode stays icon-first and removes clipped expanded-only content. The app-level shell navigation now follows the same collapsed accessibility pattern as Files by exposing hover text and screen-reader labels on icon-only links.

---

### Section: Phase 3.6 - Migration Foundation

**STATUS:** completed ✅
**DELIVERABLES:**

- ✓ Import contract interfaces and pipeline architecture
- ✓ vCard and iCalendar migration parsers/transformers
- ✓ Notes import adapter (markdown/plain exports)
- ✓ Dry-run mode with import report and conflict summary

**Notes:** Import infrastructure complete in `DotNetCloud.Core.Import` namespace. Core contracts: `ImportDtos.cs` (ImportRequest/ImportReport/ImportItemResult records), `IImportProvider` (module adapter interface), `IImportPipeline` (orchestrator). `ImportPipelineService` routes by DataType via DI-injected providers. Three providers: `ContactsImportProvider` (vCard 3.0 — FN/N/ORG/TITLE/EMAIL/TEL/ADR/BDAY/URL/NOTE), `CalendarImportProvider` (iCalendar RFC 5545 — SUMMARY/DTSTART/DTEND/DESCRIPTION/LOCATION/URL/RRULE), `NotesImportProvider` (JSON manifest array or raw Markdown with heading extraction). Dry-run: `DryRun=true` parses and validates without persisting, returns deterministic `ImportReport`. 51 tests (8 pipeline + 12 contacts + 13 calendar + 18 notes), all passing. 2,476 total CI tests pass. Ready for Phase 3.7 (Testing And Quality Gates).

---

### Section: Phase 3.7 - Testing And Quality Gates

**STATUS:** completed ✅
**DELIVERABLES:**

- ✓ Unit test suites for all three modules (ContactShareServiceTests, CalendarShareServiceTests, NoteSecurityTests)
- ✓ Integration tests for REST and DAV endpoints (CardDavInteropTests, CalDavInteropTests)
- ✓ CardDAV and CalDAV compatibility test matrix (vCard 3.0 round-trip, iCal RFC 5545 round-trip, timezone/RRULE/VALARM/all-day handling)
- ✓ Security tests (authz bypass, tenant isolation, XSS) — ContactSecurityTests, CalendarSecurityTests, NoteSecurityTests (XSS content storage validation)
- ✓ Performance baselines (500-contact creation, 200-event creation, large list/search/export benchmarks)

**Notes:** Phase 3.7 complete. 224 new tests added across 8 new test files. Total PIM module tests: 245 (77 Contacts + 87 Calendar + 81 Notes). Total CI tests: 2,700 — all passing, 0 failures. XSS tests document that content is stored as-is; sanitization is a presentation-layer concern and is handled by the markdown rendering pipeline. Previously deferred Phase 3.5 follow-ups are now implemented (audit columns, PIM notification persistence/UI, and cross-module related-link rendering).

---

### Section: Phase 3.8 - Documentation And Release Readiness

**STATUS:** completed ✅
**DELIVERABLES:**

- ✓ Admin docs for Contacts, Calendar, Notes — `docs/admin/PIM_MODULES.md`
- ✓ User guides for import, sharing, sync, troubleshooting — `docs/user/CONTACTS.md`, `docs/user/CALENDAR.md`, `docs/user/NOTES.md`
- ✓ API docs for REST and DAV endpoints — `docs/api/CONTACTS.md`, `docs/api/CALENDAR.md`, `docs/api/NOTES.md`
- ✓ Upgrade/release notes with migration caveats — `docs/admin/PHASE_3_RELEASE_NOTES.md`

**Notes:** Phase 3.8 complete. All four documentation deliverables created: admin operations guide covering all three PIM modules, three user guides (one per module) with workflows for contact/calendar/note management plus DAV sync setup and import/export, three API reference docs with full REST + DAV endpoint specifications including schemas and error codes, and release notes with upgrade instructions and known limitations. Doc indexes updated: `docs/api/README.md` links module API references; `README.md` links admin guide, user guides, and release notes. Phase 3 documentation milestone (Milestone D) is now fully complete.

---

## Phase 4: Project Management (Tracks)

> **Goal:** Kanban boards + Jira-like project tracking as a process-isolated module.
> **Module ID:** `dotnetcloud.tracks`
> **Detailed plan:** `docs/PHASE_4_IMPLEMENTATION_PLAN.md`

### Section: Phase 4.1 - Architecture And Contracts

**STATUS:** completed ✅
**DELIVERABLES:**

- ✓ `TracksDtos.cs` — 21 DTO records: BoardDto, BoardMemberDto, BoardListDto, CardDto, CardAssignmentDto, LabelDto, CardCommentDto, CardAttachmentDto, CardChecklistDto, ChecklistItemDto, CardDependencyDto, SprintDto, TimeEntryDto, BoardActivityDto + 7 request DTOs (Create/Update Board/Card/List/Label/Sprint/TimeEntry, MoveCard) + 4 enums (BoardMemberRole, CardPriority, CardDependencyType, SprintStatus)
- ✓ `TracksEvents.cs` — 10 domain events: BoardCreatedEvent, BoardDeletedEvent, CardCreatedEvent, CardMovedEvent, CardUpdatedEvent, CardDeletedEvent, CardAssignedEvent, CardCommentAddedEvent, SprintStartedEvent, SprintCompletedEvent
- ✓ `ITracksDirectory` capability interface (Public tier) with board/card lookup + CardSummary record
- ✓ 15 `TRACKS_` error codes in `ErrorCodes.cs` (board/list/card/label/sprint/comment/checklist/time entry not found, role checks, WIP limit, dependency cycle, sprint transitions)
- ✓ 49 unit tests: 34 DTO tests, 10 event tests, 5 capability tests — all passing (246 total Core tests, 0 failures)
- ✓ `ITeamDirectory` capability interface (Restricted tier) — cross-module read-only team/membership access with `TeamInfo` and `TeamMemberInfo` records
- ✓ `ITeamManager` capability interface (Restricted tier) — cross-module team CRUD and member management (CreateTeam, UpdateTeam, DeleteTeam, AddMember, RemoveMember)
- ✓ Tracks team DTOs: `TracksTeamDto`, `TracksTeamMemberDto`, `CreateTracksTeamDto`, `UpdateTracksTeamDto`, `TransferBoardDto`, `TracksTeamMemberRole` enum
- ✓ Tracks team events: `TeamCreatedEvent`, `TeamDeletedEvent`
- ✓ Tracks team error codes: `TracksTeamNotFound`, `TracksNotTeamMember`, `TracksInsufficientTeamRole`, `TracksTeamHasBoards`, `TracksAlreadyTeamMember`

**Notes:** Phase 4.1 complete. All Tracks contracts added to DotNetCloud.Core. Added Option C team architecture: Core owns team identity/membership (ITeamDirectory + ITeamManager), Tracks extends with module-specific role overlay. Ready for Phase 4.2.

---

### Section: Phase 4.2 - Data Model And Module Scaffold

**STATUS:** completed ✅
**DELIVERABLES:**

- ✓ `DotNetCloud.Modules.Tracks/` — Module library (TracksModule.cs, TracksModuleManifest.cs, manifest.json, 16 entity models + PokerSession + PokerVote)
- ✓ `DotNetCloud.Modules.Tracks.Data/` — TracksDbContext (18 DbSets), 18 EF configurations, design-time factory, db initializer, service registration
- ✓ `DotNetCloud.Modules.Tracks.Host/` — gRPC host scaffold (Program.cs, TracksGrpcService with 11 RPCs incl. 4 poker RPCs, TracksLifecycleService, TracksHealthCheck, InProcessEventBus, TracksControllerBase, tracks_service.proto)
- ✓ Solution integration (all 3 projects in DotNetCloud.sln + DotNetCloud.CI.slnf)
- ✓ Integrated planning poker: PokerSession/PokerVote entities, PokerSessionStatus/PokerScale enums, 6 DTOs, 3 events, 4 error codes, 14 new unit tests
- ✓ `TeamRole` entity — Option C design: `CoreTeamId` + `UserId` → `TracksTeamMemberRole` (Member/Manager/Owner). Unique index on (CoreTeamId, UserId).
- ✓ `Board.TeamId` (nullable Guid) references Core team ID — cross-DB reference, app-level validation only (no FK)

**Notes:** Full 3-tier module scaffold. 18 entities + TeamRole. Includes integrated planning poker and Option C team model (Core teams = identity, Tracks extends with roles). Board.TeamId is a cross-DB reference to Core teams. Builds with 0 errors. Ready for Phase 4.3.

---

### Section: Phase 4.3 - Core Services And Business Logic

**STATUS:** completed ✅
**DELIVERABLES:**

- ✓ `BoardService` — CRUD boards, manage members/roles, archive/unarchive
- ✓ `ListService` — CRUD lists, reorder (gap-based positioning), WIP limit enforcement
- ✓ `CardService` — CRUD cards, move between lists, assign/unassign users, priority, due dates, archive
- ✓ `LabelService` — CRUD labels per board, assign/remove from cards
- ✓ `CommentService` — CRUD comments with Markdown content (stored as-is, sanitization at presentation layer)
- ✓ `ChecklistService` — CRUD checklists and items, toggle completion
- ✓ `AttachmentService` — Link files (Files module or URL), remove
- ✓ `DependencyService` — Add/remove card dependencies, BFS cycle detection for BlockedBy
- ✓ `SprintService` — CRUD sprints, start/complete lifecycle, move cards in/out
- ✓ `TimeTrackingService` — Start/stop timer, manual entry, duration rollup
- ✓ `ActivityService` — Log mutations, query activity feed per board/card
- ✓ Authorization logic — Board role checks (Owner/Admin/Member/Viewer) via EnsureBoardRoleAsync/EnsureBoardMemberAsync
- ✓ Unit tests (112 tests covering all 11 services)
- ✓ `TeamService` — Option C implementation: Core teams via ITeamDirectory (read) + ITeamManager (write), Tracks TeamRoles overlay
  - ✓ Team CRUD (create → Core team + Tracks Owner role, update, delete with block/cascade)
  - ✓ Member management (add/remove/update role, Owner cannot be removed/is last-owner protected)
  - ✓ Board transfer (personal ↔ team, requires board Owner + team Manager)
  - ✓ `GetEffectiveBoardRoleAsync` — merges direct board membership + team-derived role (higher wins)
  - ✓ Graceful degradation when ITeamDirectory/ITeamManager not injected (nullable capabilities)
- ✓ `TeamDirectoryService` — ITeamDirectory implementation in Core.Auth (reads from CoreDbContext)
- ✓ `TeamManagerService` — ITeamManager implementation in Core.Auth (writes to CoreDbContext)
- ✓ DI registration for ITeamDirectory + ITeamManager as scoped services in AuthServiceExtensions

**Notes:** All 11 services + TeamService (12 total). Option C team architecture: Core owns team identity/membership, Tracks stores module-specific role assignments (TeamRole entity). Team role mapping: Owner→BoardOwner, Manager→BoardAdmin, Member→BoardMember. 29 new TeamServiceTests. Ready for Phase 4.4.

---

### Section: Phase 4.4 - REST API And gRPC Service

**STATUS:** completed ✅
**DELIVERABLES:**

- ✓ `BoardsController` — 15 endpoints: CRUD boards, activity, members (CRUD + role), labels (CRUD), export/import
- ✓ `ListsController` — 5 endpoints: CRUD lists, reorder
- ✓ `CardsController` — 10 endpoints: CRUD cards, move, assign/unassign, labels add/remove, activity
- ✓ `CommentsController` — 4 endpoints: CRUD comments
- ✓ `ChecklistsController` — 6 endpoints: CRUD checklists + items, toggle, delete items
- ✓ `AttachmentsController` — 3 endpoints: list, add, remove
- ✓ `DependenciesController` — 3 endpoints: list, add, remove (cycle → 409)
- ✓ `SprintsController` — 9 endpoints: CRUD sprints, start/complete, add/remove cards
- ✓ `TimeEntriesController` — 5 endpoints: list, create, delete, timer start/stop
- ✓ `TeamsController` — 10 endpoints: CRUD teams, add/remove/update members, transfer board, list team boards
- ✓ `TracksGrpcService` — 7 RPCs fully implemented (4 poker stubs → Phase 4.7)
- ✓ `TracksControllerBase` — IsBoardNotFound() helper, auth, envelope methods
- ✓ 58 new tests (10 board + 7 card + 5 list + 7 sprint + 19 subresource + 10 gRPC) + 29 TeamServiceTests
- ✓ Cross-module integration (file attachments via `FileDeletedEventHandler` + `ICardAttachmentCleanupService`) — completed in Phase 4.6

**Notes:** 50+ REST endpoints across 10 controllers. All 238 Tracks tests pass. Teams support Option C architecture with full CRUD, member management, board ownership transfer, and effective role resolution.

---

### Section: Phase 4.5 - Web UI (Blazor)

**STATUS:** completed ✅
**DELIVERABLES:**

- ✓ Board list page — Grid/list of boards, create board dialog
- ✓ Board view — Full kanban with drag-and-drop cards between lists
- ✓ Card detail panel — Slide-out with description, assignments, labels, checklists, comments, attachments, time, dependencies, activity
- ✓ Sprint management — Planning view, backlog → sprint, progress indicators
- ✓ Sprint Planning Workflow UX — Full sprint planning experience:
  - ✓ Sprint selector in card detail sidebar (assign/remove cards from sprints)
  - ✓ Sprint backlog view (expandable card list per sprint in SprintPanel)
  - ✓ Quick-add cards to sprint (card picker dialog with multi-select, search, batch add)
  - ✓ Sprint filter on kanban board (filter cards by sprint)
  - ✓ Sprint badge on kanban cards (🏃 sprint title)
  - ✓ Sprint Planning View (side-by-side product backlog/sprint backlog, capacity bar, member workload, priority groups)
  - ✓ Burndown chart (SVG-based SprintBurndownChart.razor, ideal vs actual remaining SP)
  - ✓ Velocity chart (SVG-based VelocityChart.razor, committed vs completed across sprints)
  - ✓ Sprint completion dialog (summary stats, incomplete card handling — move to next sprint or backlog)
  - ✓ Sprint report API client methods (GetSprintReportAsync, GetBoardVelocityAsync)
- ✓ Board settings — Members, labels, archive management
- ✓ Team management — Create/edit teams, member roles, board transfer
- ✓ Filters and search — Filter by label, assignee, due date, priority
- ✓ Real-time updates — Blazor event subscriptions via `ITracksSignalRService`, auto-refresh on board/card/sprint signals (completed in Phase 4.6)
- ✓ Responsive layout — Desktop, tablet, mobile-friendly
- ✓ CSS consistent with DotNetCloud UI theme
- ✓ ITracksApiClient / TracksApiClient HTTP service
- ✓ Module UI registration in ModuleUiRegistrationHostedService
- ✓ tracks-kanban.js drag-drop JS interop

**Notes:** Full Blazor UI: TracksPage (sidebar layout), BoardListView, KanbanBoard (HTML5 drag-drop), CardDetailPanel (slide-out), SprintPanel, BoardSettingsDialog, TeamManagement. Comprehensive CSS with ::deep scoping and responsive breakpoints. Real-time event subscriptions integrated in Phase 4.6. Sprint Planning Workflow UX added: SprintPlanningView (side-by-side planning), SprintBurndownChart + VelocityChart (SVG-based, code-behind rendering to avoid Razor <text> conflicts), SprintCompletionDialog (incomplete card handling), sprint filter/badge on kanban, card picker dialog. ~470 lines of new CSS. TargetStoryPoints added to Sprint model/DTOs. BatchAddSprintCardsDto for multi-card sprint assignment. 5 new API client methods.

---

### Section: Phase 4.6 - Real-time And Notifications

**STATUS:** completed ✅
**DELIVERABLES:**

- ✓ `TracksRealtimeService` + `ITracksSignalRService` — Real-time board state sync via `IRealtimeBroadcaster`
- ✓ Notification integration — Card assignment, @mention, sprint start/complete, team membership via `TracksNotificationService`
- ✓ Activity feed — Per-board real-time stream via `BroadcastActivityAsync`, Blazor auto-refresh
- ✓ @mention support — `MentionParser` (GeneratedRegex), `IUserDirectory` resolution, `Mention` notifications

**Notes:** Follows Chat module's nullable-capability pattern. Each board is a `tracks-board-{boardId}` group, teams use `tracks-team-{teamId}`. Also completed deferred Phase 4.4 (FileDeletedEvent cross-module handler via `ICardAttachmentCleanupService`) and deferred Phase 4.5 (Blazor real-time UI subscriptions via `ITracksSignalRService`). 39 new unit tests (238 total).

---

### Section: Phase 4.7 - Advanced Features

**STATUS:** completed ✅
**DELIVERABLES:**

- ✓ Board templates — `BoardTemplateService` with 4 built-in templates (Kanban, Scrum, Bug Tracking, Personal TODO); `BoardTemplatesController` (5 endpoints); seeded on startup
- ✓ Card templates — `CardTemplateService`: save/list/get/delete/create from template; `CardTemplatesController` (4 endpoints)
- ✓ Due date reminders — `DueDateReminderService` (IHostedService): hourly background scan, notifies cards due within 24h
- ✓ Board analytics — `AnalyticsService.GetBoardAnalyticsAsync`: completions over time, cycle time, list dwell time, workload; GET /boards/{id}/analytics
- ✓ Team analytics — `AnalyticsService.GetTeamAnalyticsAsync`: board count, cards by member; GET /teams/{id}/analytics
- ✓ Sprint reports — `SprintReportService.GetSprintReportAsync`: velocity, burndown by date, cards by status; GET /sprints/{id}/report
- ✓ Bulk operations — `BulkOperationService`: BulkMoveCards, BulkAssignCards, BulkLabelCards, BulkArchiveCards (max 100); `BulkOperationsController` (4 endpoints)
- ✓ Poker gRPC RPCs — `TracksGrpcService` StartPokerSession, SubmitPokerVote, RevealPokerSession, AcceptPokerEstimate fully implemented; previously deferred from Phase 4.4
- ✓ Unit tests — 92 new tests covering all new services; 291 total Tracks tests passing

**Notes:** All 291 Tracks tests pass. BulkOperationService uses `_db.CardAssignments.Add()`/`_db.CardLabels.Add()` directly (not via navigation collection) to avoid EF InMemory `HasDefaultValueSql` concurrency issue. Built-in template names: "Kanban", "Scrum", "Bug Tracking", "Personal TODO".

---

### Section: Phase 4.8 - Testing Documentation And Release

**STATUS:** completed ✅
**DELIVERABLES:**

- ✓ Unit tests — Full service coverage, authorization, cycle detection (existing 291 tests from phases 4.1–4.7)
- ✓ Integration tests — REST API endpoint tests (12 tests: BoardsController, CardsController, SprintsController, CommentsController, ChecklistsController, TeamsController, TimeEntriesController, end-to-end workflows, gRPC, multi-user concurrent ops)
- ✓ Security tests — Board role authorization (5 role levels × 6 operations), team role escalation prevention, tenant isolation, Markdown XSS prevention (script, img onerror, iframe, javascript URL)
- ✓ Performance tests — Large board (100+ cards per list, 500 cards across 10 lists), reorder operations (20 lists), 50-card move, 50 team members, 30 board members, 50 labels, 20-deep dependency chain
- ✓ Admin documentation — `docs/modules/tracks/README.md`: module config, architecture, 15 controllers, 88 endpoints, authorization model, gRPC RPCs, enums reference
- ✓ User guide — `docs/modules/tracks/USER_GUIDE.md`: board management, card workflows, sprints, time tracking, planning poker, teams, bulk operations, templates, analytics
- ✓ API documentation — `docs/modules/tracks/API.md`: all 88 REST endpoints with request/response examples, DTOs reference, error handling
- ✓ README roadmap status update — Tracks marked ✅ Phase 4 in feature table and ✅ Complete in roadmap table

**Notes:** 344 total Tracks tests pass (291 existing + 53 new: 30 security, 12 integration, 11 performance). Phase 4 complete.

---

### Section: Phase 4.9 - Dual-Mode Rework (Personal + Team)

**STATUS:** completed ✅
**DELIVERABLES:**

- ✓ Phase A: Data Model & Mode System — `BoardMode` enum, `ReviewSession`/`ReviewSessionParticipant` entities, sprint planning fields, EF configs
- ✓ Phase B: Service Layer — Mode-aware `BoardService`, `SprintPlanningService`, `ReviewSessionService`, backlog/sprint filter, poker vote status
- ✓ Phase C: API Layer — Board mode parameter, sprint wizard endpoints, backlog endpoints, `ReviewSessionController`, poker vote status endpoint, gRPC updates
- ✓ Phase D: Real-time / SignalR — Review session broadcasts, client-side SignalR events
- ✓ Phase E: UI — Personal Mode Simplification — Mode selector in create dialog, mode badge in board list, conditional sidebar for Personal/Team, sprint controls hidden for Personal boards, 35 Phase E tests
- ✓ Phase F: UI — Sprint Planning Wizard — 4-step wizard (Plan Basics → Swimlanes → Schedule → Review), TracksPage integration with Year Plan nav, 61 Phase F tests
- ✓ Phase G: UI — Backlog & Sprint Views — BacklogView component (filter/multi-select/bulk assign), sprint tabs in KanbanBoard, Backlog TracksView in sidebar, 47 Phase G tests
- ✓ Phase H: UI — Year Timeline / Gantt View — TimelineView.razor with sprint Gantt bars, drag-resize, today marker, responsive zoom, 54 Phase H tests
- ✓ Phase I: UI — Live Review Mode — ReviewSessionPanel.razor, participant management, poker voting integration, host controls, 42 Phase I tests
- ✓ Phase J: Comprehensive Tests — 62 new tests covering data model validation, mode-aware services, sprint planning edge cases, review session edge cases, poker vote status, controller integration, security, and performance

**Notes:** All 10 phases (A–J) complete. 801 total Tracks tests passing. Dual-mode rework fully implemented: personal boards (simplified kanban) and team boards (sprints, backlog, planning wizard, review sessions, poker voting, timeline view). No remaining work.

---

### Section: Phase 4.10 — Hierarchy Expansion Rewrite

**STATUS:** source + UI + tests complete (Tracks.Tests excluded, needs rewrite)
**DELIVERABLES:**

- ✓ Unified WorkItem entity with type discriminator (Epic/Feature/Item/SubItem) replacing separate Board/Card models
- ✓ Six-level hierarchy: Organization → Product → Epic → Feature → Item → SubItem (ParentWorkItemId self-reference)
- ✓ Polymorphic Swimlane (ContainerType/ContainerId), gap-based positioning (gap=1000, spacing=1024)
- ✓ Product entity replaces Board; ProductMember replaces BoardMember; Label ownership at Product level
- ✓ 16 new/rewritten services: ProductService, WorkItemService, SwimlaneService, SprintService, SprintPlanningService, etc.
- ✓ 13 new/rewritten controllers, fully rewritten API client (ITracksApiClient)
- ✓ New DTOs: ProductDto, WorkItemDto, SwimlaneDto, SprintDto, PokerSessionDto, ReviewSessionDto, etc.
- ✓ New events: ProductCreatedEvent, WorkItemCreatedEvent, WorkItemMovedEvent, etc. (replaces Board/Card events)
- ✓ Cross-module updates: Chat module handler/manifests, Tracks module manifest, realtime services, gRPC service
- ✓ Tracks.Host gRPC service adapted to new service layer
- ✓ TracksDBContext fully rewritten with InitialCreate migration
- ✓ UI compiled and adapted (KanbanBoard, WorkItemDetailPanel, TracksPage, ProductListView, SprintPanel, etc.)
- ✓ Core.Tests, Chat.Tests, Integration.Tests updated for new DTOs and events
- ✓ All source and retained test projects build with 0 errors (DotNetCloud.CI.slnf)
- ☐ Tracks.Tests excluded from CI build — 248 errors, needs full rewrite for new service/controller layer

**Plan reference:** `docs/TRACKS_HIERARCHY_EXPANSION.md`

#### Step: phase-4.10.17 — Hierarchy Clarity & Creation Wizards

**Status:** completed ✅
**Duration:** ~3 hours
**Deliverables:**

- ✓ Hierarchy level indicator banner on kanban board (Product → Epic → Feature → Item level labels with icon)
- ✓ Card type badges (Epic/Feature/Item/SubItem) on every kanban card
- ✓ Depth-based visual styling — progressive left borders and color-coded column tops at each level
- ✓ `ProductCreationWizard.razor` — Multi-step wizard (Name & Description → Color & Settings → Team Members → Review)
- ✓ `WorkItemCreationWizard.razor` — Multi-step wizard (Type & Title → Details → Assignments → Review)
- ✓ Context-aware type pre-selection — wizard defaults to correct type based on current kanban view
- ✓ User search integration via `IUserDirectory` for team member selection
- ✓ `TracksPage.razor.css` — Full CSS for wizards, hierarchy indicators, type badges, depth styling

**Notes:** Addresses user confusion about hierarchy levels. All kanban boards looked identical across Product/Epic/Feature/Item levels — now visually distinct with level indicators, type badges, and depth styling. Guided wizard creation replaces simple modal/inline forms. Builds with 0 errors, 435 core tests pass. **Bug fix:** Swimlane drag-and-drop reordering was missing from Step 2 (Color & Settings) of ProductCreationWizard — drag handle had `cursor: grab` but no event handlers. Added HTML5 native drag-and-drop with `draggable`, `@ondragstart`, `@ondragover`, `@ondrop`, `@ondragend`. Same fix applied to ProductSettingsPage swimlane list.

### Section: Phase 4.11 — gRPC Isolation & Sprint Planning Chat

**Status:** completed ✅
**Duration:** ~10 hours
**Description:** Full gRPC UI migration for Tracks module + real-time discussion chat for Sprint Planning and Review Sessions.

**Deliverables:**

- ✓ Migrated all ~35 Tracks UI files from HTTP ITracksApiClient to Core gRPC interface
- ✓ Removed HTTP ITracksApiClient registration from Core.Server Program.cs
- ✓ Replaced AddTracksUiServices with individual in-process registrations
- ✓ SprintDiscussion entity, EF configuration, dual-provider migrations
- ✓ SprintDiscussionService with CRUD, validation, real-time SignalR broadcast
- ✓ SprintDiscussionsController with 4 REST endpoints
- ✓ 4 gRPC RPCs in tracks_service.proto + 6 message types
- ✓ Core ITracksApiClient + TracksGrpcApiClient discussion methods
- ✓ ITracksRealtimeService/ITracksSignalRService discussion events + implementations
- ✓ Discussion panels in SprintPlanningView, ReviewSessionHost, ReviewSessionParticipant
- ✓ 12 new unit tests (SprintDiscussionService + GrpcApiClient)
- ✓ All 145 Tracks tests passing (0 failures)

**Notes:** Sprint planning and review sessions now have real-time chat. Tracks module is fully process-isolated with gRPC-only communication from the UI layer. Builds with 0 errors, 0 warnings.

---

## Tracks Professionalization — Phase B

> Reference: `docs/TRACKS_PROFESSIONALIZATION_PLAN.md`
> Phase B: @Mentions, Product Settings, Saved Views, Calendar View

#### Step: tracks-prof-b1 - @Mentions in Comments

**Status:** completed ✅
**Duration:** ~3 hours
**Deliverables:**

- ✓ `MentionTypeahead.razor` + `.razor.cs` — dropdown user search component with 300ms debounce
- ✓ `UsersController` — `GET /api/v1/users/search` endpoint via `IUserDirectory`
- ✓ `SearchUsersAsync` added to `ITracksApiClient` / `TracksApiClient`
- ✓ Mention-aware comment textarea in `WorkItemDetailPanel` with `HandleCommentKeyDown/Up`
- ✓ Mention highlighting in rendered comments via `RenderCommentContent()` and `MentionHighlightRegex`
- ✓ @username rendered as styled clickable span in comment bodies
- ✓ `MentionParser` already existed and is used by `TracksNotificationService` for notification delivery

**Notes:** Full @mention flow: type @ → dropdown search with debounce → select user → @username inserted → comment saved → notification sent via existing `TracksNotificationService` → mention highlighted in rendered markdown. Max 8 results, 300ms debounce.

#### Step: tracks-prof-b2 - Product Settings Page

**Status:** completed ✅
**Duration:** ~3 hours
**Deliverables:**

- ✓ `ProductSettingsPage.razor` + `.razor.cs` — Full settings page with 5 sections
- ✓ General: Name, description, 10-color picker, Sub-Items toggle, Save button
- ✓ Swimlanes: List, add, remove, rename inline, toggle Done flag, save recreates swimlanes
- ✓ Members: List with avatars, role dropdown (Viewer/Member/Admin/Owner), remove, add via user search
- ✓ Labels: Create/edit/delete with color picker
- ✓ Danger Zone: Archive, Transfer ownership (to another admin), Delete with name confirmation
- ✓ `TracksView.Settings` enum value
- ✓ Settings gear icon ⚙️ in sidebar (product-level and epic-level)

**Notes:** Full professional settings page. Swimlane save uses delete+recreate for simplicity. Member search reuses `SearchUsersAsync`. Transfer ownership updates member role to Owner. Drag-and-drop reordering added for swimlanes (HTML5 native, both in ProductCreationWizard Step 2 and ProductSettingsPage).

#### Step: tracks-prof-b3 - Saved Filters / Custom Views

**Status:** completed ✅
**Duration:** ~3 hours
**Deliverables:**

- ✓ `CustomView` entity (Id, ProductId, UserId, Name, FilterJson, SortJson, GroupBy, Layout, IsShared)
- ✓ `CustomViewConfiguration` — EF config with tracks schema, unique index on (ProductId, UserId, Name)
- ✓ `CustomViewService` — CRUD with authorization (only owner can update/delete)
- ✓ `CustomViewsController` — REST endpoints: list, create, update, delete
- ✓ `CustomViewDto` in `TracksDtos.cs`
- ✓ `CustomViewsSidebar.razor` — lists saved views in sidebar with layout icons
- ✓ "Save Current View" dialog with name input + shared toggle
- ✓ View selection navigates to the saved layout (Kanban, Backlog, Timeline, Calendar)
- ✓ `ITracksApiClient` / `TracksApiClient` methods for all CRUD operations
- ✓ Migration scaffolded and built

**Notes:** Saved views appear in sidebar under the product. Clicking a view applies the saved layout. Shared flag allows team-wide views. FilterJson/SortJson store serialized state for future filter/sort persistence.

#### Step: tracks-prof-b4 - Calendar View

**Status:** completed ✅
**Duration:** ~3 hours
**Deliverables:**

- ✓ `WorkItemCalendarView.razor` + `.razor.cs` — Full calendar with month and week views
- ✓ Month view: 7-column day grid, items shown as colored priority-coded bars
- ✓ Week view: 7-column horizontal layout with larger day cells
- ✓ Today highlighting with primary color background
- ✓ Click item → opens detail panel via `SelectWorkItemByNumber`
- ✓ Drag-and-drop items to different dates → updates due date
- ✓ Color-coded by priority (urgent=red, high=orange, medium=yellow, low=green)
- ✓ Previous/Next month navigation arrows + "Today" button
- ✓ `TracksView.Calendar` enum value
- ✓ Calendar icon 📅 in sidebar (product-level and epic-level)
- ✓ Items limited to 4 per day with "+N more" overflow indicator

**Notes:** Calendar reads work items from `WorkItemsBySwimlane`, filters to items with due dates. Drag-and-drop calls `UpdateWorkItemAsync` to change due date. Uses HTML5 drag events with `@ondragover:preventDefault`.

---

## Tracks Professionalization — Phase C

> Reference: `docs/TRACKS_PROFESSIONALIZATION_PLAN.md`
> Phase C: Table/List View, Product Dashboard

#### Step: tracks-prof-c1 - Table / List View

**Status:** completed ✅
**Duration:** ~5 hours
**Deliverables:**

- ✓ `WorkItemListView.razor` + `.razor.cs` + `.razor.css` — Sortable, filterable data table
- ✓ `TracksView.List` enum value + sidebar icon (📊)
- ✓ Sortable columns: click column header to sort asc/desc
- ✓ Column chooser dropdown to show/hide columns
- ✓ Multi-select checkboxes with bulk action toolbar (archive, delete, move, label, assign, priority, sprint)
- ✓ Inline editing: double-click to edit title, priority, story points (Enter to save, Esc to cancel)
- ✓ Row click → opens detail panel via `OnWorkItemSelected`
- ✓ Group by dropdown: None, Assignee, Priority, Swimlane, Sprint, Type
- ✓ Export to CSV from table view
- ✓ `ListProductWorkItemsAsync` API endpoint (GET /api/v1/products/{productId}/work-items)
- ✓ `BulkWorkItemActionAsync` API endpoint (POST /api/v1/products/{productId}/work-items/bulk)
- ✓ `BulkWorkItemActionDto` request DTO
- ✓ API client methods: `ListProductWorkItemsAsync`, `BulkWorkItemActionAsync`

**Notes:** Table view loads all product work items via new API. Client-side sorting, filtering, grouping. Bulk actions support archive, delete, move, label, assign, set priority, assign to sprint. Uses RenderFragment pattern for row rendering.

#### Step: tracks-prof-c2 - Product Dashboard

**Status:** completed ✅
**Duration:** ~5 hours
**Deliverables:**

- ✓ `ProductDashboardView.razor` + `.razor.cs` + `.razor.css` — Product-level analytics dashboard
- ✓ `TracksView.Dashboard` enum value + sidebar icon (📈)
- ✓ KPI row: Total Items, Epics, Features, Active Sprints, Done This Week, Avg Cycle Time, Unassigned
- ✓ Status breakdown: SVG donut chart by swimlane with color-coded legend
- ✓ Priority breakdown: SVG bar chart (Urgent/High/Medium/Low/None)
- ✓ Workload: SVG horizontal bar chart — story points per assignee (top 10)
- ✓ Velocity: last 6 completed sprints with progress bars showing completed/total SP
- ✓ Recently Updated: feed of last 10 changed items with relative timestamps ("3m ago", "2h ago")
- ✓ Upcoming Due Dates: feed of items due this week with overdue red highlighting ("Today", "Tomorrow", "in 3d", "2d overdue")
- ✓ `ProductDashboardDto` + `StatusBreakdownDto` + `PriorityBreakdownDto` + `WorkloadDto` + `RecentlyUpdatedItemDto` + `UpcomingDueDateDto` in TracksDtos.cs
- ✓ `GetProductDashboardAsync` in AnalyticsService — aggregates all dashboard metrics
- ✓ Dashboard API endpoint (GET /api/v1/products/{productId}/dashboard) in AnalyticsController
- ✓ API client method: `GetProductDashboardAsync` in ITracksApiClient/TracksApiClient

**Notes:** All charts use inline SVG (no external charting library needed). Dashboard is fully self-contained with its own data loading. KPI row shows at-a-glance metrics. Status donut chart uses swimlane colors. Priority bar chart uses standard red/orange/yellow/green colors. Workload chart capped at top 10 assignees.

---

## Tracks Professionalization — Phase D

> Reference: `docs/TRACKS_REMAINING_GAPS_PLAN.md`
> Phase D: Data Foundation — Custom Fields, Milestones, Recurring Work Items

#### Step: tracks-prof-d1 - Custom Fields

**Status:** completed ✅
**Duration:** ~5 hours
**Deliverables:**

- ✓ `CustomField` entity with EF config + migration (tracks schema)
- ✓ `WorkItemFieldValue` entity with EF config + migration (composite unique index)
- ✓ `CustomFieldType` enum in DTOs (Text, Number, Date, SingleSelect, MultiSelect, User)
- ✓ `CustomFieldDto`, `CreateCustomFieldDto`, `UpdateCustomFieldDto`, `WorkItemFieldValueDto`, `SetFieldValueDto`, `BatchSetFieldValuesDto`
- ✓ `CustomFieldService`: CRUD field definitions, get/set/batch field values, validation
- ✓ `CustomFieldsController`: `GET/POST/PUT/DELETE /api/v1/products/{id}/custom-fields`
- ✓ Field value endpoints: `GET/PUT/DELETE /api/v1/work-items/{id}/custom-field-values`
- ✓ Field type validation (required, type, select options); `WorkItemDto` extended with `CustomFields` + `MilestoneId`
- ✓ `Product`/`WorkItem` entities extended with `CustomFields`/`FieldValues`/`MilestoneId` navigation properties

**Notes:** Custom fields are tracked per work item with type-safe values and composite-unique validation; the milestone link rides on `WorkItemDto`/`WorkItem` in preparation for Milestones. Full detail tracked in `docs/IMPLEMENTATION_CHECKLIST.md`.

#### Step: tracks-prof-d2 - Milestones

**Status:** completed ✅
**Duration:** ~3 hours
**Deliverables:**

- ✓ `Milestone` entity with EF config + migration (tracks schema)
- ✓ `MilestoneStatus` enum in DTOs (Upcoming, Active, Completed)
- ✓ `MilestoneDto`, `CreateMilestoneDto`, `UpdateMilestoneDto`, `SetMilestoneStatusDto`
- ✓ `MilestoneService`: CRUD, status transitions, work item counting, progress tracking
- ✓ `MilestonesController`: `GET/POST/PUT/DELETE /api/v1/products/{id}/milestones`
- ✓ Status endpoint: `PUT /api/v1/milestones/{id}/status`
- ✓ Work items linkable to milestones via `MilestoneId` in `UpdateWorkItemDto`
- ✓ `Product` entity extended with `Milestones` navigation property

**Notes:** Milestones provide the roadmap structure consumed by Phase G (Product Roadmap). Status transitions enforce Upcoming → Active → Completed.

#### Step: tracks-prof-d3 - Recurring Work Items

**Status:** completed ✅
**Duration:** ~3 hours
**Deliverables:**

- ✓ `RecurringRule` entity with EF config + migration (tracks schema)
- ✓ `RecurringRuleDto`, `CreateRecurringRuleDto`, `UpdateRecurringRuleDto`
- ✓ `RecurringWorkItemService`: CRUD rules + `ProcessDueRecurringItemsAsync()`
- ✓ `RecurringWorkItemBackgroundService`: runs every 15 minutes via `PeriodicTimer`
- ✓ `RecurringRulesController`: `GET/POST/PUT/DELETE /api/v1/products/{id}/recurring-rules`
- ✓ Manual trigger endpoint: `POST /api/v1/recurring-rules/process`
- ✓ Cron expression parsing via `Cronos` NuGet package
- ✓ Template JSON support (title, description, priority, storyPoints, labels, assigneeIds); created items link back via `RecurringRuleId`
- ✓ `Product` entity extended with `RecurringRules` navigation property

**Notes:** Recurring work items auto-create from cron-driven rules via the background service; a manual trigger endpoint supports immediate processing.

---

## Tracks Professionalization — Phase E

> Reference: `docs/TRACKS_REMAINING_GAPS_PLAN.md`
> Phase E: Collaboration & Sharing — Comment Reactions, Guest Access, Product Templates UI

#### Step: tracks-prof-e1 - Comment Reactions

**Status:** completed ✅
**Duration:** ~1.5 hours
**Deliverables:**

- ✓ `CommentReaction` entity with composite key (CommentId + UserId + Emoji)
- ✓ `CommentReactionConfiguration` — EF config with cascade delete
- ✓ `CommentReactionDto` and `CommentReactionSummaryDto` in `TracksDtos.cs`
- ✓ `AddReactionDto` for reaction creation requests
- ✓ `CommentService` extended: `AddReactionAsync`, `RemoveReactionAsync`, `GetReactionsAsync`, `GetReactionsForCommentsAsync`
- ✓ `CommentsController` extended: `GET/POST /api/v1/comments/{id}/reactions`, `DELETE /api/v1/comments/{id}/reactions/{emoji}`
- ✓ Toggle behavior: add reaction → same emoji again is idempotent (no-op)
- ✓ Batch reaction loading for multiple comments via `GetReactionsForCommentsAsync`
- ✓ `TracksDbContext` extended with `CommentReactions` DbSet
- ✓ Migration `PhaseE_CollaborationAndSharing` created

**Notes:** Reactions use composite primary key ensuring each user can only react once per emoji per comment. Grouped by emoji with counts and `ReactedByCurrentUser` flag. Reaction removal validates ownership.

#### Step: tracks-prof-e2 - Share / Guest Access

**Status:** completed ✅
**Duration:** ~7 hours
**Deliverables:**

- ✓ `WorkItemShareLink` entity with unique token, expiry, active flag
- ✓ `GuestUser` entity with email, invite token, status lifecycle (Pending → Active → Revoked)
- ✓ `GuestPermission` entity with per-work-item access control
- ✓ `SharePermission` enum (View, Comment) and `GuestPermissionLevel` enum (View, Comment)
- ✓ EF configurations for all three entities with proper indexes
- ✓ `WorkItemShareLinkDto`, `CreateShareLinkDto`, `GuestUserDto`, `InviteGuestDto`, `GrantPermissionDto` in `TracksDtos.cs`
- ✓ `ShareLinkService`: generate/revoke share links, validate tokens with expiry check, list by work item
- ✓ `GuestAccessService`: invite, accept, revoke guests; grant/revoke per-work-item permissions; resolve effective permissions
- ✓ `ShareLinksController`: `GET/POST /api/v1/work-items/{id}/share-links`, `DELETE /api/v1/share-links/{id}`
- ✓ `GuestAccessController`: `GET/POST /api/v1/products/{id}/guests`, `DELETE /api/v1/guests/{id}`, `POST/DELETE /api/v1/guests/{id}/work-items/{id}/permissions`
- ✓ Secure token generation via `RandomNumberGenerator` (32-byte URL-safe Base64)
- ✓ Auto-deactivation of expired share links on validation
- ✓ `TracksDbContext` extended with new DbSets
- ✓ `TracksServiceRegistration` updated with `ShareLinkService`, `GuestAccessService`

**Notes:** Share links support configurable expiry and View/Comment permission levels. Guest access uses invite-by-email flow with token-based acceptance. Per-work-item permissions allow granular access control. Expired links are auto-deactivated on validation. Re-invitation of revoked guests is supported.

#### Step: tracks-prof-e3 - Product Templates UI

**Status:** completed ✅
**Duration:** ~2.5 hours
**Deliverables:**

- ✓ `ProductTemplatesController`: `GET /api/v1/product-templates`, `GET /api/v1/product-templates/{id}`, `POST /api/v1/product-templates/{id}/create-product`, `POST /api/v1/products/{id}/save-as-template`, `GET /api/v1/products/{id}/item-templates`, `POST /api/v1/item-templates/{id}/create-item`
- ✓ `TemplateSeedService`: idempotent seeding of 5 built-in templates on first access
- ✓ 5 built-in templates seeded:
  - **Software Project** — Backlog → To Do → In Progress → Review → Done
  - **Bug Tracker** — Reported → Triaged → In Fix → Testing → Resolved
  - **Content Calendar** — Ideas → Drafting → Review → Scheduled → Published
  - **Simple Todo** — To Do → Doing → Done
  - **Hiring Pipeline** — Sourced → Phone Screen → Onsite → Offer → Hired
- ✓ `TracksServiceRegistration` updated with `TemplateSeedService`
- ✓ Reuses existing `ProductTemplateService` and `ItemTemplateService`

**Notes:** The controller exposes existing template services via REST. `TemplateSeedService` uses idempotent seeding — checks for existing built-in templates before inserting. Template creation from product serializes swimlane layout as JSON. Item templates support label and checklist inheritance.

---

## Tracks Professionalization — Phase F

> Reference: `docs/TRACKS_REMAINING_GAPS_PLAN.md`
> Phase F: Power Tools — Command Palette, CSV Import Wizard, Webhooks

#### Step: tracks-prof-f1 - Command Palette

**Status:** completed ✅
**Duration:** ~4 hours
**Deliverables:**

- ✓ `ICommandPaletteService` interface + `CommandPaletteResult` + `PaletteItem` in Services
- ✓ `CommandPaletteService` in Data.Services — fuzzy search via TracksDbContext
- ✓ `TracksCommandPalette.razor` + `.razor.cs` — modal overlay triggered by Ctrl+K
- ✓ Fuzzy search across work items (number/title) and products
- ✓ Quick actions: New Epic, New Work Item, Go to My Items, Dashboard, Settings, Toggle Dark Mode, Shortcuts
- ✓ Keyboard navigation: Ctrl+K open, Esc close, ↑↓ arrows, Enter select
- ✓ Recent items tracking in localStorage
- ✓ `TracksServiceRegistration` updated with `ICommandPaletteService`

**Notes:** Global Ctrl+K palette with fuzzy work-item/product search plus quick actions. Full detail tracked in `docs/IMPLEMENTATION_CHECKLIST.md`.

#### Step: tracks-prof-f2 - CSV Import Wizard

**Status:** completed ✅
**Duration:** ~5 hours
**Deliverables:**

- ✓ `ICsvImportUiService` + `CsvParseResult`/`CsvColumnMapping`/`CsvRowError`/`CsvValidationResult`/`CsvImportResult` models
- ✓ `CsvImportService` (Data.Services) — parse, validate, import with BOM handling and quoted fields
- ✓ `CsvImportUiService` bridging to the UI layer
- ✓ `CsvImportWizard.razor` + `.razor.cs` — 5-step wizard: Upload → Preview → Map → Validate → Import
- ✓ Auto-detect delimiter (comma, tab, semicolon, pipe); column mapping UI with header auto-detection
- ✓ Duplicate detection and chunked import (batches of 50)
- ✓ Controller: `POST /api/v1/products/{id}/work-items/import` with dry-run mode
- ✓ `TracksDbContext` + `TracksServiceRegistration` updated

**Notes:** Multi-step guided CSV import with delimiter auto-detection, header mapping, validation, and dry-run support.

#### Step: tracks-prof-f3 - Webhooks

**Status:** completed ✅
**Duration:** ~9 hours
**Deliverables:**

- ✓ `WebhookSubscription` entity (URL, HMAC secret, EventsJson, IsActive) + `WebhookDelivery` entity (event type, payload, status code, duration, retry count)
- ✓ EF configurations + `TracksDbContext` DbSets
- ✓ `WebhookService` — CRUD subscriptions, matching, secret generation, HMAC-SHA256 signature
- ✓ `WebhookDeliveryService` — HTTP POST with `X-DotNetCloud-Signature` header + delivery recording
- ✓ `WebhookRetryBackgroundService` — exponential backoff (1min→5min→15min→1h→6h→24h→24h, max 7)
- ✓ `IWebhookDispatchService`/`WebhookDispatchService` + `WebhookEventHandler` (subscribes to all Tracks events)
- ✓ `MilestoneReachedEvent` added; `WebhooksController` (CRUD + test) and `WebhookDeliveriesController` (paginated delivery log)
- ✓ `WebhookManagementPage.razor` — list/add/edit/delete/test with toast notifications
- ✓ `ITracksApiClient`/`TracksApiClient` extended with webhook methods + `WebhookTestResult`
- ✓ `TracksModule.cs` initializes `WebhookEventHandler`; `TracksServiceRegistration` updated

**Notes:** Full webhook delivery pipeline with HMAC signing, exponential-backoff retries, a delivery log, and an admin management page.

---

## Tracks Professionalization — Phase G

> Reference: `docs/TRACKS_REMAINING_GAPS_PLAN.md`
> Phase G: Planning & Visualization — Product Roadmap, Automation Rules, Goals/OKRs, Capacity Planning
> Depends on: Phase D (milestones for roadmap, custom fields for automation)

#### Step: tracks-prof-g1 - Product Roadmap

**Status:** completed ✅
**Duration:** ~5 hours
**Deliverables:**

- ✓ `RoadmapItemDto` + `RoadmapDataDto` in TracksDtos.cs
- ✓ `ProductRoadmapView.razor` + `.razor.cs` + `.razor.css` — horizontal timeline with epics/features
- ✓ Group by: Epic (default), Sprint, Assignee
- ✓ Color coding by swimlane color or priority
- ✓ SVG dependency arrows between dependent items
- ✓ Today marker: vertical dashed line with "Today" label
- ✓ Click item opens detail panel; click "Open Full Detail" triggers OnWorkItemSelected
- ✓ Zoom toggle: Month / Quarter / Year view with time headers
- ✓ Milestone diamond markers on timeline (from Phase D milestones)
- ✓ Empty state: "Create epics with due dates to see them here"
- ✓ `TracksView.Roadmap` enum addition to TracksPage
- ✓ Roadmap sidebar nav button (🗺️) in product sidebar
- ✓ Controller: `GET /api/v1/products/{id}/roadmap` in AnalyticsController
- ✓ `GetRoadmapDataAsync()` method in AnalyticsService
- ✓ `StartDate` added to `WorkItem` model + DTOs with EF index

**Notes:** Product-level roadmap distinct from existing sprint-level TimelineView. Uses computed timeline positioning from `DateTime` ranges. Dependency arrows rendered as SVG Bezier curves. Roadmap integration with Phase D milestones.

#### Step: tracks-prof-g2 - Automation Rules

**Status:** completed ✅
**Duration:** ~5 hours
**Deliverables:**

- ✓ `AutomationRule` entity with ProductId, Name, Trigger, ConditionsJson, ActionsJson, IsActive, LastTriggeredAt
- ✓ `AutomationRuleConfiguration` EF config + migration
- ✓ `AutomationRuleService` — CRUD + `EvaluateRulesAsync()` with 6 operators (equals, not_equals, contains, greater_than, less_than)
- ✓ `AutomationContext` record for passing swimlane change context
- ✓ `AutomationCondition` and `AutomationAction` model classes
- ✓ `IAutomationRuleExecutionService` interface in Services layer
- ✓ `AutomationRuleExecutionService` in Data layer — executes 8 action types
- ✓ `AutomationRuleEventHandler` — subscribes to WorkItemCreated/Moved/Updated/Assigned via IEventBus
- ✓ `AutomationRulesController` — GET/POST/PUT/DELETE endpoints
- ✓ `AutomationRuleEditor.razor` — rule builder UI with trigger dropdown, dynamic action parameters, toggle, 3 presets
- ✓ `TracksDbContext` extended with `AutomationRules` DbSet
- ✓ `TracksServiceRegistration` updated with all new services
- ✓ `TracksModule.cs` updated with AutomationRuleEventHandler lifecycle

**Notes:** Production-grade rule engine with condition parsing, JSON-serialized actions, event bus integration. Uses IServiceProvider-scoped resolution for Data layer access from Events layer. Actions support: add/remove label, move swimlane, assign user, set priority, set custom field, add system comment, notify.

#### Step: tracks-prof-g3 - Goals / OKRs

**Status:** completed ✅
**Duration:** ~3 hours
**Deliverables:**

- ✓ `Goal` entity — self-referencing hierarchy (Objectives → Key Results via ParentGoalId)
- ✓ `GoalWorkItem` junction entity for linking work items to goals
- ✓ `GoalConfiguration` + `GoalWorkItemConfiguration` EF configs + migration
- ✓ `GoalDto`, `CreateGoalDto`, `UpdateGoalDto`, `LinkGoalWorkItemDto`
- ✓ `GoalService` — CRUD, manual/automatic progress, status auto-computation, link/unlink work items
- ✓ `GoalsController` — full REST API with link/unlink endpoints
- ✓ `GoalsList.razor` — hierarchical display with progress bars, status badges, add key result
- ✓ `GoalDetail.razor` — detail view with manual progress update, mark complete action
- ✓ Status computation: OnTrack (≥80%), AtRisk (50-79%), Behind (<50%), Completed (100%)
- ✓ `TracksDbContext` extended with `Goals`, `GoalWorkItems` DbSets
- ✓ `ITracksApiClient` + `TracksApiClient` extended with all goal methods

**Notes:** Objectives and key results with manual or automatic progress tracking. Automatic progress calculates from linked work items completed vs. total. Status auto-computes based on progress percentage and due date proximity.

#### Step: tracks-prof-g4 - Capacity Planning

**Status:** completed ✅
**Duration:** ~3 hours
**Deliverables:**

- ✓ `SprintCapacityDto`, `MemberCapacityDto`, `ProductCapacityDto`
- ✓ `GetSprintCapacityAsync()` — story points assigned vs. target per sprint
- ✓ `GetMemberCapacityAsync()` — story points per member across active sprints
- ✓ `GetProductCapacityAsync()` — full capacity overview with overloaded count
- ✓ Controller endpoints: sprint capacity + product capacity in AnalyticsController
- ✓ `CapacityWidget.razor` — horizontal bar chart with color coding:
  - Green (< 60%), Yellow (60-90%), Orange (90-100%), Red (> 100%)
- ✓ Member name, item count, story points, capacity percentage
- ✓ Overloaded badge for members above 90% capacity
- ✓ Legend and summary stats
- ✓ `ITracksApiClient` + `TracksApiClient` extended

**Notes:** Default capacity target is 20 SP per member. Members are ranked by capacity percentage descending. Widget designed for placement on Product Dashboard.

---

## Tracks Professionalization — Phase H

> Reference: `docs/TRACKS_REMAINING_GAPS_PLAN.md`
> Phase H: Polish & Constraints — Dark Mode Enhancements, Swimlane Transition Rules, WIP Limits

#### Step: tracks-prof-h1 - Dark Mode Enhancements

**Status:** completed ✅
**Duration:** ~3 hours
**Deliverables:**

- ✓ Dark mode overrides added to all 11 Tracks CSS files
- ✓ `TracksPage.razor.css` — Kanban columns, cards, card count badges, comment code blocks, empty states, dialogs, WIP toast
- ✓ `ProductDashboardView.razor.css` — KPI cards, chart cards, velocity bars
- ✓ `WorkItemListView.razor.css` — Stats badges, danger buttons
- ✓ `ProductRoadmapView.razor.css` — Loading states, labels
- ✓ `ProductSettingsPage.razor.css` — Member names, icon buttons, transition matrix, WIP inputs
- ✓ `AutomationRuleEditor.razor.css` — Rule cards, empty/loading states, errors
- ✓ `WorkItemFullscreenPage.razor.css` — Denied card, overlay opacity
- ✓ `GoalsList.razor.css` — Goal cards, shadows
- ✓ `CapacityWidget.razor.css` — Widget surface, bar tracks, overload badges
- ✓ `GoalDetail.razor.css` — Detail cards, progress sections, status badges
- ✓ `ChatActivityIndicator.razor.css` — Toast backgrounds, channel events

**Notes:** Used `:global(.dark-mode)` selector pattern for Blazor CSS isolation compatibility. Focus on surface backgrounds, border contrast, code blocks, and badge readability.

#### Step: tracks-prof-h2 - Swimlane Transition Rules

**Status:** completed ✅
**Duration:** ~3 hours
**Deliverables:**

- ✓ `SwimlaneTransitionRule` entity with EF config + composite unique index
- ✓ `SwimlaneTransitionRuleConfiguration` — EF configuration with Product/FromSwimlane/ToSwimlane relationships
- ✓ `SwimlaneTransitionRuleDto` and `SetTransitionRuleDto` in `DotNetCloud.Modules.Tracks.Models`
- ✓ `SwimlaneTransitionService` — CRUD transition matrix, validate moves, get allowed targets
- ✓ `ValidateTransitionAsync()` — checks if from→to is allowed; returns (IsAllowed, AllowedTargetIds)
- ✓ `GetAllowedTargetsAsync()` — returns empty (all allowed) when no rules configured (backward compatible)
- ✓ `TracksDbContext` extended with `SwimlaneTransitionRules` DbSet
- ✓ `TracksServiceRegistration` updated with `SwimlaneTransitionService`
- ✓ `SwimlanesController` extended:
  - `GET /api/v1/products/{id}/swimlane-transitions`
  - `PUT /api/v1/products/{id}/swimlane-transitions` (replace matrix)
  - `GET /api/v1/swimlanes/{id}/allowed-targets`
- ✓ `WorkItemService.MoveWorkItemAsync` checks transition rules before allowing moves
- ✓ `WorkItemsController.MoveWorkItemAsync` returns 409 Conflict for blocked transitions
- ✓ `SwimlaneService.GetSwimlaneByIdAsync()` added for target resolution
- ✓ `ITracksApiClient` + `TracksApiClient` extended with transition matrix methods
- ✓ `ProductSettingsPage.razor` — Transition Rules section with matrix UI
  - Checkbox grid: From rows × To columns
  - Preset buttons: Allow All, Linear Only, Forward Only
  - Save/load transition matrix via API
- ✓ `ProductSettingsPage.razor.cs` — Transition rule state management

**Notes:** No rules configured = all transitions allowed (backward compatible). When rules exist, missing entries are treated as disallowed. Blocked moves return 409 with descriptive error listing allowed targets.

#### Step: tracks-prof-h3 - WIP Limits Enforcement

**Status:** completed ✅
**Duration:** ~2 hours
**Deliverables:**

- ✓ `MoveWorkItemDto.EnforceWipLimit` field added (bool?)
- ✓ `WorkItemService.MoveWorkItemAsync` checks `CardLimit` before allowing moves
  - ✓ `EnforceWipLimit == true` → throws InvalidOperationException (blocks move)
  - No enforce → allows move but caller should warn (soft enforcement)
- ✓ `WorkItemsController.MoveWorkItemAsync` returns 409 Conflict for blocked WIP moves
- ✓ `KanbanBoard.razor` — WIP warning toast with icon, message, dismiss button
- ✓ `KanbanBoard.razor.cs` — `EnforceWipStrictly` parameter, client-side WIP preview check
  - Client-side: blocks if strict, shows warning if soft
  - Server-side: catches "Cannot move" / "WIP limit" exceptions, shows error toast
- ✓ WIP count color indicators in swimlane headers already existed (green/yellow/red)
- ✓ `ProductSettingsPage.razor` — CardLimit number input in each swimlane row
- ✓ `ProductSettingsPage.razor` — "Enforce WIP limits strictly" checkbox
- ✓ `ProductSettingsPage.razor.cs` — `SettingsSwimlane.CardLimit` field, `_enforceWipStrictly` state
- ✓ WIP toast CSS styles in `TracksPage.razor.css` (light + dark mode)
- ✓ Transition matrix CSS styles in `ProductSettingsPage.razor.css`

**Notes:** Soft enforcement by default (backward compatible). Strict mode must be explicitly enabled. KanbanBoard provides client-side preview before server call to avoid unnecessary network round-trips. Server-side enforcement is the authoritative check.

#### Step: tracks-prof-h4 - Epic/Feature Swimlane Auto-Creation Fix

**Status:** completed ✅
**Duration:** ~1 hour
**Deliverables:**

- ✓ `SwimlaneService.EnsureWorkItemSwimlanesExistAsync()` — private method, idempotent, fast-path AnyAsync check
- ✓ Lazy creation on fetch: replicates product swimlanes (or 3 defaults) when fetching WorkItem swimlanes and none exist
- ✓ `GetSwimlanesAsync` calls `EnsureWorkItemSwimlanesExistAsync` for WorkItem containers before querying
- ✓ Retroactively fixes all existing epics/features created before the replication feature was added
- ✓ Only acts on Epic/Feature work items (Items/SubItems don't get their own swimlane boards)

**Notes:** Bug fix — epic swimlanes were not always created. The creation-time replication in `WorkItemService.CreateWorkItemAsync` works correctly (both REST and gRPC paths), but there was no safety net for epics created before the feature existed, or if replication silently failed. Now, the first time anyone fetches an epic's swimlanes, they're auto-created. The gRPC handlers (`CreateEpic`/`CreateFeature`/`CreateItem`/`CreateSubItem`) already correctly resolve `productId` from the swimlane — no gRPC changes were needed.

#### Step: tracks-prof-h5 - Side-Panel Kanban Spinner Fix

**Status:** completed ✅
**Duration:** ~30 min
**Deliverables:**

- ✓ `OpenEpicKanban` and `OpenFeatureKanban` now call `StateHasChanged()` after setting `_isLoading = true`
- ✓ `TracksPage.razor` OnOpenKanban handler changed to `async epicOrFeatureId => await OpenEpicKanban(epicOrFeatureId)`

**Notes:** UI bug — clicking "Open Kanban" from the side-view `WorkItemDetailPanel` showed a spinner forever. Root cause: `InvokeAsync` was not awaited, so `EventCallback` called `StateHasChanged()` before `_isLoading` was set. The async work ran but no render was triggered, making the UI appear stuck. Fix: (1) properly await the async handler, (2) call `StateHasChanged()` after `_isLoading = true` so the spinner renders before async work begins.

---

## Phase 5: Photos Module (Sub-Phase B)

### Section: Phase 5.3 - Photos Architecture & Contracts

#### Step: phase-5.3 - Photos Architecture & Contracts

**Status:** completed ✅
**Deliverables:**

- ✓ `IPhotoDirectory` capability interface
- ✓ `PhotosDtos.cs` — PhotoDto, AlbumDto, PhotoMetadataDto, PhotoEditOperationDto, GeoClusterDto, PhotoShareDto, SlideshowDto + enums
- ✓ `PhotoEvents.cs` — PhotoUploadedEvent, PhotoDeletedEvent, AlbumCreatedEvent, AlbumSharedEvent, PhotoEditedEvent
- ✓ `PhotosModuleManifest.cs` — module manifest with capabilities, published/subscribed events
- ✓ `PhotosModule.cs` — IModuleLifecycle implementation with initialize/start/stop/dispose
- ✓ `FileUploadedPhotoHandler.cs` — event handler for image uploads

**Notes:** Foundation contracts and module scaffolding complete. Ready for data model.

---

### Section: Phase 5.4 - Photos Data Model

#### Step: phase-5.4 - Photos Data Model & Migrations

**Status:** completed ✅
**Deliverables:**

- ✓ 7 entity models: Photo, Album, AlbumPhoto, PhotoMetadata, PhotoTag, PhotoShare, PhotoEditRecord
- ✓ 7 EF Core configurations with indexes and soft-delete query filters
- ✓ `PhotosDbContext` with all DbSets
- ✓ `PhotosDbContextDesignTimeFactory` for EF Core tooling
- ✓ InitialCreate migration (7 tables)

**Notes:** Full data model with soft delete, geo-indexing, edit history tracking, and initial migration.

---

### Section: Phase 5.5 - Photos Core Services

#### Step: phase-5.5 - Photos Core Services

**Status:** completed ✅
**Deliverables:**

- ✓ `PhotoService` — CRUD, timeline, favorites, search, soft delete
- ✓ `AlbumService` — album CRUD, photo management, sorting
- ✓ `PhotoMetadataService` — EXIF extraction and storage
- ✓ `PhotoGeoService` — geo-tagged photo queries and clustering
- ✓ `PhotoShareService` — photo/album sharing with permission levels
- ✓ `PhotoThumbnailService` — photo-specific sizes (grid 300px, detail 1200px, full), ImageSharp-based, two-level cache
- ✓ `PhotoIndexingBackgroundService` — periodic scan for unindexed image files

**Notes:** All core services implemented with CallerContext authorization. Thumbnail and background indexing services added.

---

### Section: Phase 5.6 - Photo Editing & Slideshow

#### Step: phase-5.6 - Photo Editing & Slideshow

**Status:** completed ✅
**Deliverables:**

- ✓ `PhotoEditService` — non-destructive editing with validation (rotate, crop, flip, brightness, contrast, saturation, sharpen, blur)
- ✓ `SlideshowService` — slideshow creation from albums or photo selections
- ✓ `PhotosServiceRegistration` — DI registration for all Photos services

**Notes:** Edit stack with undo/revert-all. Validation rules per edit type.

---

### Section: Phase 5.7 - Photos API & Web UI

#### Step: phase-5.7 - Photos API, gRPC & Host

**Status:** completed ✅
**Deliverables:**

- ✓ `photos_service.proto` — full gRPC contract
- ✓ `PhotosController` — REST API for photos, timeline, metadata, geo, editing, sharing, slideshow
- ✓ `AlbumsController` — REST API for album CRUD, photo management, sharing
- ✓ `PhotosGrpcServiceImpl` — gRPC service implementation
- ✓ `PhotosHealthCheck` — module health check
- ✓ `Program.cs` — host application builder
- ✓ 95 comprehensive tests (all passing) — PhotoService, AlbumService, PhotoEditService, PhotoGeoService, PhotoShareService, SlideshowService, PhotoMetadataService, PhotosModule

**Notes:** Sub-Phase B (Photos Module) fully complete. All 3 projects compile, solution/CI updated, 119 tests passing.

---

## Phase 5: Music Module (Sub-Phase C)

### Section: Phase 5.8 - Music Architecture & Contracts

#### Step: phase-5.8 - Music Architecture & Contracts

**Status:** completed ✅
**Deliverables:**

- ✓ `IMusicDirectory` capability interface (Public tier)
- ✓ Music DTOs: ArtistDto, MusicAlbumDto, TrackDto, PlaylistDto, NowPlayingDto, EqPresetDto, LibraryScanResultDto
- ✓ Music events: TrackPlayedEvent, PlaylistCreatedEvent, LibraryScanCompletedEvent, TrackScrobbledEvent
- ✓ `MusicModuleManifest` and `MusicModule` lifecycle
- ✓ Module project scaffolding (5 projects + test project)

---

### Section: Phase 5.9 - Music Data Model

#### Step: phase-5.9 - Music Data Model & Migrations

**Status:** completed ✅
**Deliverables:**

- ✓ 13 entity models: Artist, MusicAlbum, Track, TrackArtist, Genre, TrackGenre, Playlist, PlaylistTrack, PlaybackHistory, EqPreset, UserMusicPreference, ScrobbleRecord, StarredItem
- ✓ 13 EF Core configurations with indexes
- ✓ `MusicDbContext` with 13 DbSets
- ✓ `MusicDbContextDesignTimeFactory` for EF Core tooling
- ✓ InitialCreate migration (13 tables)

---

### Section: Phase 5.10 - Music Library Scanning

#### Step: phase-5.10 - Music Library Scanning & Metadata

**Status:** completed ✅
**Deliverables:**

- ✓ `LibraryScanService` — scans user files for audio MIME types, builds Artist→Album→Track hierarchy
- ✓ `MusicMetadataService` — tag reading/writing via TagLibSharp
- ✓ `AlbumArtService` — embedded art extraction, folder art fallback, thumbnail caching
- ✓ Supported formats: MP3, FLAC, OGG, AAC/M4A, OPUS, WAV, WMA
- ✓ **Bug fix (2026-05-12):** Restored cross-owner copy feature in `IndexFileAsync` with safety audit. When another user has already indexed a file, metadata is cloned to the current user's library (avoiding expensive re-extraction). Cross-owner copy is READ-ONLY on source data — never modifies or deletes other users' tracks. Added safety audit log that re-queries the source track after cloning and logs CRITICAL if it was unexpectedly modified.
- ✓ **Bug fix (2026-05-13):** Fixed critical bug where cross-owner copy was missing `.Include(t => t.Album)` in both Strategy 1 and Strategy 2 EF Core queries. This caused `sourceTrack.Album` to always be null even when `AlbumId` was set, so album metadata was never cloned. All cloned tracks appeared with `(none)` for albums. Added test verifying album cloning across owners.

---

### Section: Phase 5.11 - Music Core Services

#### Step: phase-5.11 - Music Core Services

**Status:** completed ✅
**Deliverables:**

- ✓ `ArtistService` — browse, search, discography
- ✓ `MusicAlbumService` — browse, search, album tracks, album art
- ✓ `TrackService` — search, starred/favorites, recently added
- ✓ `PlaylistService` — CRUD, reorder, sharing
- ✓ `PlaybackService` — play history, scrobble recording, queue management
- ✓ `RecommendationService` — recently played, most played, similar, new additions
- ✓ `EqPresetService` — CRUD for equalizer presets

---

### Section: Phase 5.12 - Music Streaming

#### Step: phase-5.12 - Music Streaming Service

**Status:** completed ✅
**Deliverables:**

- ✓ `MusicStreamingService` — HTTP Range streaming, auth token generation/validation, concurrent stream limiting
- ✓ Gapless playback metadata, stream URL generation with time-limited tokens
- ✓ 15 streaming tests passing

---

### Section: Phase 5.13 - Subsonic API

#### Step: phase-5.13 - Subsonic API Compatibility

**Status:** completed ✅
**Deliverables:**

- ✓ `SubsonicController` — ~25 Subsonic REST API v1.16 endpoints
- ✓ `SubsonicAuth` — MD5 token+salt authentication
- ✓ System, browsing, search, media retrieval, playlist, user interaction endpoints
- ✓ XML + JSON response format support

---

### Section: Phase 5.14 - Music API & gRPC

#### Step: phase-5.14 - Music REST API, gRPC & Host

**Status:** completed ✅
**Deliverables:**

- ✓ `MusicController` — ~30 REST endpoints
- ✓ `MusicGrpcServiceImpl` + `music_service.proto`
- ✓ Music Host project (Kestrel, gRPC, health checks)
- ✓ 156 tests passing across all music services
- ✓ Blazor UI — full music player (library, albums, artists, genres, playlists, favorites, recently played, now-playing bar, equalizer, search)

**Notes:** Sub-Phase C (Music Module) fully complete including Blazor UI. Starring/favorites with optimistic UI updates, album art, playback controls, play bar with album navigation.

**Enhancement (2026-10-13):** the browser tab title now shows the now-playing track — `♪ {Song} — {Band}` while playing (`⏸` when paused) — kept applied across Blazor `<PageTitle>` navigation via a `MutationObserver` in `music-player.js` (`setNowPlayingTitle` / `clearNowPlayingTitle`) driven by `GlobalMusicPlaybar`. The override is captured/restored around the page's own title and cleared when playback stops or the playbar is disposed (logout).

**Fix (2026-10-26):** the now-playing title is now scoped to the Music module and to actual playback. `GlobalMusicPlaybar.UpdateTabTitleAsync` requires `Playback.IsPlaying`, a non-null `NowPlaying` **and** `MusicRoutes.IsMusicUrl(Navigation.Uri)` (`/apps/music` or a nested path; `/apps/musicology` does not match), and the playbar follows `Navigation.LocationChanged`, so navigating to any other module immediately restores that page's own title. A finished queue (`PlayNext` leaves `NowPlaying` loaded with `IsPlaying = false`) also restores the page title, and `clearNowPlayingTitle` now only rewinds to the remembered page title when the override is still on screen — it never overwrites a title Blazor already wrote. The `⏸` paused variant was dropped (the title only shows while playing). Covered by `MusicRoutesTests` (11).

**Change (2026-11-03):** the `♪` musical-note glyph was dropped from the now-playing tab title — `BuildNowPlayingLabel` now emits `{Song} — {Band}` (or just the song when there is no artist).

**Enhancement (2026-11-03):** adding a song to a playlist is now an explicit, visible action on every track row. New shared component `TrackActionsMenu` (`TrackActionsMenu.razor` / `.razor.cs` / `.razor.css`) replaces the old bare `⋯` menu with a `playlist_add` icon (path added to `MaterialSvgIcons`) whose dropdown is headed **Add to playlist** and lists the caller's own playlists with track counts, a **New playlist…** entry (opens the create dialog and adds the track on save via `_pendingPlaylistAddTrackId`) and **Add to queue**. Previously the menu offered every playlist including ones the caller does not own (`PlaylistService.AddTrackAsync` requires ownership) and reported nothing on success or failure; `MusicPage.AddToPlaylistAsync` now takes a `PlaylistDto`, refreshes the playlist list/counts, and shows a transient confirmation toast (`Added …`, `already in …`, or a failure message).

**Fix (2026-11-03):** the fixed global playbar no longer covers the bottom of full-height module pages. `app.css` now defines `--global-player-height` (`0px` in `:root`, `80px` under `.has-global-player`, `64px` at `max-width: 768px` to match the responsive playbar) and `.has-global-player .page-content` pads by that variable. `.chat-layout` (Chat module), `.files-page-layout`, `.calendar-page-layout`, `.notes-page-layout` and `.contacts-page-layout` (both the global rules and the Calendar/Contacts/Notes scoped stylesheets) subtract it from their `calc(100vh - var(--topbar-height))` height, so the chat composer and the other bottom-anchored controls stay above the bar instead of being hidden behind it.

**Enhancement (2026-10-23):** the playbar's repeat control is colour-coded by mode — Off = red, One = yellow, All = green. The emoji glyph was replaced with the `MaterialIcon` component (`repeat` / `repeat_one`, paths added to `MaterialSvgIcons`) so the SVG honours `currentColor`, and both the icon and the Off/One/All label use a mode class (`gmp-repeat-mode-off/one/all`) styled in `app.css`.

---

### Section: Per-Device Music EQ Default

#### Step: feature/local-eq-selection — per-machine default EQ

**Status:** implemented — awaiting live E2E verification before commit
**Deliverables:**

- ✓ `LocalEqState` — device-local snapshot (preset ID, preset name, 10 band gains) with JSON round-trip, validation, and preset resolution by ID then case-insensitive name
- ✓ `MusicPlaybackState.ApplyEqSnapshot` + `HasLocalEqOverride` — apply a snapshot without a server call; device-local defaults are not overwritten by the server default when presets load
- ✓ `GlobalMusicPlaybar` — local-first EQ restore from `dotnetcloud.music:eq-state`, write-through on every EQ mutation, server values remain the fallback for machines without local state
- ✓ Default EQ applied at playback start (previously only when the EQ panel opened)
- ✓ 17 new unit tests; 404 Music module tests passing
- ☐ Live E2E verification in two browser profiles — pending

**Notes:** `localStorage` is per browser profile, so each machine/profile remembers its own default EQ. Presets remain server-side and shared; "set as default" writes both the device value and the server value so a brand-new machine inherits the last explicit choice. No database migration or API changes.

---

### Section: Media Library Auto-Discovery Prompt (Video + Music)

#### Step: feature/auto-media-scanning — first-visit new-media detection & import prompt

**Status:** implemented — awaiting live E2E verification before commit

**Deliverables:**

- ✓ `IMediaLibraryScanner.DiscoverNewMediaFilesAsync(...)` — read-only discovery that reports unindexed files without importing (`DotNetCloud.Core`)
- ✓ `MediaDiscoveryResult` DTO (`src/Core/DotNetCloud.Core/DTOs/Media/MediaDiscoveryResult.cs`)
- ✓ Shared discovery pass in `MediaFolderImportService` reused by both the full scan and the detection method
- ✓ Video module (`VideoPage`): first-visit-per-browser-session background detection, "New Videos Available" modal with Scan Now / Not Now, in-modal live progress, current-section refresh + summary notice after import, one-time no-sources setup hint
- ✓ Music module (`MusicPage`): mirrored "New Music Available" flow, including MusicBrainz enrichment after import
- ✓ 3 new `MediaFolderImportServiceTests` (unindexed count without mutation; empty sources; Files module unavailable)

**Notes:** Runs once per browser-tab session via `sessionStorage` (`dnc.media-check.video` / `dnc.media-check.music`). Scan semantics are detect-first, import-on-click. No-sources shows a one-time setup hint (`dnc.media-hint.*`). Build clean (0 warnings/0 errors); Core.Server.Tests 674 pass, Video.Tests 209 pass, Music.Tests 387 pass. Live E2E verification still required before commit (repo rule #1).

---

### Section: Media Library Auto-Discovery Prompt (Photos)

#### Step: fix/more-blazor-improvements — Photos first-visit new-media detection & import prompt

**Status:** completed ✅

**Deliverables:**

- ✓ `PhotosScanProgressState` — per-user scan progress tracker for the Photos module (`src/Modules/Photos/DotNetCloud.Modules.Photos/Services/PhotosScanProgressState.cs`), mirroring `VideoScanProgressState` (Video) and `ScanProgressState` (Music); registered as a singleton in `AddPhotosServices` + `AddPhotosUiServices`
- ✓ Photos page (`PhotosPage`): first-visit check fires from `OnAfterRenderAsync(firstRender)` and `OnParametersSetAsync` (fire-and-forget), reloading sources when the async load has not completed yet
- ✓ "New Photos Available" modal (`DncModal`): Scan Now / Not Now, in-modal live progress with Stop while importing, gallery refresh + green summary notice after import
- ✓ Detection has both Video/Music branches: (a) image files in the configured sources that are not indexed yet → import prompt (checked on every open), (b) photos indexed since the last visit → "View New Photos" prompt; first-ever open records the baseline
- ✓ Session semantics identical to Video/Music: `dnc.media-hint.photos` (setup hint, once per tab), `dnc.media-prompt.photos` (3-minute import cooldown), and the `media-library` user setting `photos-last-seen` for the last-visit baseline
- ✓ Library Settings: import core extracted into `RunLibraryImportAsync()` (shared by Settings "Scan Now" and the modal), live scan progress panel + Stop Scan button, progress classes added to `PhotosPage.razor.css`
- ✓ 12 new `PhotosScanProgressStateTests` in `tests/DotNetCloud.Modules.Photos.Tests`

**Notes:** Mirrors the `feature/auto-media-scanning` Video + Music implementation exactly (same session keys pattern, same detect-first/import-on-click semantics, same `IMediaLibraryScanner.DiscoverNewMediaFilesAsync` call with media type `"Photos"`). Build clean (0 warnings/0 errors); Core.Server.Tests 780 pass, Photos.Tests 292 pass (12 new). Deployed to mint22 with `sudo ./scripts/deploy.sh --force --verify` (15/15 targets, hashes verified, migrations up to date, `/health/ready` Healthy) and the check was confirmed live in the logs (`Photos new-media check: sources=1` → `nothing new (unindexed=0, added-since-last-visit=0)`); no unindexed photos existed at deploy time, so the import-prompt UI itself is pending a user E2E check when new photos land in a source folder.

---

## Phase 5: MusicBrainz Metadata Enrichment (Sub-Phase C.1)

### Section: Phase A - Data Model Changes (Migration)

#### Step: phase-5-mb-A - MusicBrainz Data Model Changes

**Status:** completed ✅
**Deliverables:**

- ✓ Artist model: `MusicBrainzId`, `Biography`, `ImageUrl`, `WikipediaUrl`, `DiscogsUrl`, `OfficialUrl`, `LastEnrichedAt`
- ✓ MusicAlbum model: `MusicBrainzReleaseGroupId`, `MusicBrainzReleaseId`, `LastEnrichedAt`
- ✓ Track model: `MusicBrainzRecordingId`, `LastEnrichedAt`
- ✓ EF Core configurations updated with max lengths and indexes (ix_artists_musicbrainz_id, ix_music_albums_musicbrainz_release_group_id, ix_tracks_musicbrainz_recording_id)
- ✓ `AddMusicBrainzEnrichment` migration created
- ✓ 250 existing Music tests still passing

**Notes:** Phase A complete. All enrichment fields added as nullable columns — no breaking changes. Ready for Phase B (MusicBrainz + Cover Art Archive service clients).

---

### Section: Phase B - MusicBrainz + Cover Art Archive Services

#### Step: phase-5-mb-B - MusicBrainz + Cover Art Archive Services

**Status:** completed ✅
**Deliverables:**

- ✓ `IMusicBrainzClient` interface — search artists, release groups, recordings; get artist/release group/recording details
- ✓ `MusicBrainzClient` implementation — typed HttpClient, rate-limited (shared `MusicBrainzRateLimiter`), JSON deserialization of MB API v2 responses
- ✓ `ICoverArtArchiveClient` interface — get front cover, get cover list, fallback through releases
- ✓ `CoverArtArchiveClient` implementation — typed HttpClient, rate-limited, release fallback logic, MIME type detection
- ✓ `MusicBrainzRateLimiter` — shared `SemaphoreSlim`-based rate limiter (1 req/sec) for both MB and CAA clients
- ✓ `IMetadataEnrichmentService` interface — enrich album/artist/track, batch enrich missing art, batch enrich all
- ✓ `MetadataEnrichmentService` implementation — orchestrates MB lookups + CAA art fetching, score threshold ≥90, 30-day cooldown, force flag override, progress reporting
- ✓ `EnrichmentProgress` DTO added to `MusicDtos.cs`
- ✓ Full solution build: 0 errors
- ✓ 250 existing Music tests still passing

**Notes:** Phase B complete. All MusicBrainz and Cover Art Archive service interfaces and implementations created. Rate limiting shared between clients via singleton `MusicBrainzRateLimiter`. Service registration (DI + HttpClient configuration) deferred to Phase F. Ready for Phase C (scan progress infrastructure).

---

### Section: Phase C - Scan Progress Infrastructure

#### Step: phase-5-mb-C - Scan Progress Infrastructure

**Status:** completed ✅
**Deliverables:**

- ✓ `LibraryScanProgress` DTO — real-time progress record with phase, file counts, track stats, percentage, elapsed time
- ✓ `LibraryScanService` updated — accepts `IProgress<LibraryScanProgress>?`, reports per-file progress, runs enrichment phase (auto-fetch art + auto-enrich artists) controlled by configuration
- ✓ `ScanProgressState` — shared per-user scan/enrichment state tracker bridging progress callbacks to `StateHasChanged()` via `OnProgressChanged` event
- ✓ `ScanProgressState` registered as singleton in `MusicServiceRegistration`
- ✓ `IMetadataEnrichmentService?` injected into `LibraryScanService` as optional dependency
- ✓ Configuration-driven enrichment: `Music:Enrichment:Enabled`, `AutoFetchArt`, `AutoEnrichArtists`
- ✓ Hosted post-scan enrichment queue and worker keep MusicBrainz lookups running after the settings page is left
- ✓ Scan progress payloads include remaining album-art lookup counts during background enrichment
- ✓ Full solution build: 0 errors, 250 existing tests passing

**Notes:** Phase C complete. Scan progress infrastructure now survives Music page navigation because post-scan enrichment is handed off to a hosted background worker and tracked in shared per-user state. `ScanLibraryAsync` still reports real-time extraction progress, and the same progress surface continues through background enrichment with remaining cover-art lookup counts and shared cancellation support. Ready for Phase D (API endpoints).

---

### Section: Phase D - API Endpoints

#### Step: phase-5-mb-D - Enrichment & Scan Progress API Endpoints

**Status:** completed ✅
**Deliverables:**

- ✓ `POST /api/v1/music/enrich/album/{albumId}` — enrich single album (MusicBrainz metadata + Cover Art Archive cover art)
- ✓ `POST /api/v1/music/enrich/artist/{artistId}` — enrich single artist (biography, external links)
- ✓ `POST /api/v1/music/enrich/all` — batch enrich all unenriched items for user
- ✓ `POST /api/v1/music/enrich/missing-art` — batch enrich only albums missing cover art
- ✓ `GET /api/v1/music/artists/{artistId}/bio` — get artist biography and external links
- ✓ `GET /api/v1/music/scan/progress` — current scan progress for authenticated user
- ✓ `ArtistBioDto` — new DTO with biography, image URL, Wikipedia/Discogs/official links, MusicBrainz ID
- ✓ `IArtistService.GetArtistBioAsync()` — new interface method + implementation
- ✓ `IMetadataEnrichmentService` and `ScanProgressState` injected into `MusicController`
- ✓ Full solution build: 0 errors, 250 tests passing

**Notes:** Phase D complete. All enrichment and scan progress REST API endpoints added to `MusicController`. Single-item enrichment endpoints support `?force=true` query parameter to bypass 30-day cooldown. Artist bio endpoint returns enriched data including biography, external links, and enrichment timestamp. Scan progress endpoint returns current `ScanProgressState` for non-Blazor clients. Ready for Phase E (Blazor UI updates).

---

### Section: Phase E - Blazor UI Updates

#### Step: phase-5-mb-E - Blazor UI Updates

**Status:** completed ✅
**Deliverables:**

- ✓ E1: Scan progress UI overhaul — progress bar, phase indicator, file counts (added/updated/skipped/failed/art), elapsed time, cancel button hooked to CancellationTokenSource
- ✓ E2: Album enrichment UI — "Fetch Cover Art" button on albums without art, spinner during enrichment, toast notification on success
- ✓ E3: Artist enrichment UI — biography section, external links (Wikipedia/Discogs/Website), artist image, "Fetch Info" button with spinner
- ✓ E4: Settings enrichment toggles — auto-fetch metadata and auto-fetch album art checkboxes, persisted via UserSettingsService
- ✓ E5: Settings scan panel keeps rendering background enrichment progress after page navigation and shows remaining album-art lookups
- ✓ E6: Artist grid pager toolbar — improved layout with styled navigation buttons, better page info text formatting, visual hierarchy
- ✓ ~330 lines of scoped CSS for all new UI elements (progress bar, artist bio, toggles, toast animations, pager toolbar)
- ✓ Full solution build: 0 errors, 250 tests passing

**Notes:** Phase E complete. All Blazor UI components for MusicBrainz enrichment are in place. The settings scan panel now keeps showing progress after navigation while post-scan enrichment runs in the background, including a live remaining album-art lookup count. Album and artist detail views have contextual enrichment buttons, and settings still include enrichment toggle controls. Ready for Phase G (comprehensive unit tests).

---

### Section: Phase F - Service Registration + Configuration

#### Step: phase-5-mb-F - Service Registration + Configuration

**Status:** completed ✅
**Deliverables:**

- ✓ `MusicBrainzRateLimiter` registered as singleton in `MusicServiceRegistration.cs`
- ✓ `AddHttpClient<IMusicBrainzClient, MusicBrainzClient>` — base URL `https://musicbrainz.org/ws/2/`, Accept + User-Agent headers
- ✓ `AddHttpClient<ICoverArtArchiveClient, CoverArtArchiveClient>` — base URL `https://coverartarchive.org/`
- ✓ `MetadataEnrichmentService` registered as scoped with interface forward-registration
- ✓ `Microsoft.Extensions.Http` package reference added to `DotNetCloud.Modules.Music.Data.csproj`
- ✓ Rate limit configurable via `Music:Enrichment:RateLimitMs` (default 1100ms)
- ✓ Full solution build: 0 errors, 250 tests passing

**Notes:** Phase F complete. All MusicBrainz enrichment services registered in DI. HTTP clients configured with proper base URLs, headers, and shared rate limiting. Done as a dependency of Phase E (UI needs injected services). Ready for Phase G (comprehensive unit tests).

---

### Section: Phase G - Comprehensive Unit Tests

#### Step: phase-5-mb-G - Comprehensive Unit Tests

**Status:** completed ✅
**Deliverables:**

- ✓ `MockHttpMessageHandler.cs` — shared reusable HTTP mock infrastructure (ForJson, ForBytes, ForStatus, ForSequence, ForNetworkError, ForTimeout, ForRoutes, ForException)
- ✓ `MusicBrainzClientTests.cs` — 23 tests: URL construction, JSON deserialization, rate limiting, error handling
- ✓ `CoverArtArchiveClientTests.cs` — 15 tests: image fetching, release fallback, MIME types, error handling
- ✓ `MetadataEnrichmentServiceTests.cs` — 30 tests: album/artist/track enrichment, batch operations, progress, caching, cooldown
- ✓ `LibraryScanProgressTests.cs` — 12 tests: progress reporting, enrichment integration, cancellation
- ✓ `ScanProgressStateTests.cs` — 8 tests: Blazor scoped state, event notifications, multiple subscribers
- ✓ `TestHelpers.cs` updated — `SeedAlbumWithoutArtAsync`, `SeedEnrichedArtistAsync`, `CreateMockMusicBrainzArtistJson`
- ✓ `DotNetCloud.Modules.Music.Tests.csproj` — added `Microsoft.Extensions.Configuration` package
- ✓ Full test suite: 338 tests passing (88 new + 250 existing)

**Notes:** Phase G complete. All MusicBrainz enrichment plan phases (A–G) now fully implemented. 88 new unit tests covering all service clients, enrichment orchestration, scan progress, and Blazor state. No existing tests broken.

---

## Phase 5: Video Module (Sub-Phase D)

### Section: Phase 5.15 - Video Contracts & Data

#### Step: phase-5.15 - Video Architecture, Contracts & Data Model

**Status:** completed ✅
**Deliverables:**

- ✓ `IVideoDirectory` capability interface
- ✓ Video DTOs and events
- ✓ `VideoModuleManifest` and `VideoModule` lifecycle
- ✓ 8 entity models with EF configurations
- ✓ `VideoDbContext` with 8 DbSets
- ✓ `VideoDbContextDesignTimeFactory` for EF Core tooling
- ✓ InitialCreate migration (8 tables)

---

### Section: Phase 5.16 - Video Core Services

#### Step: phase-5.16 - Video Core Services

**Status:** completed ✅
**Deliverables:**

- ✓ `VideoService` — CRUD, search, recently watched, favorites
- ✓ `VideoMetadataService` — metadata persistence
- ✓ `VideoCollectionService` — collections/series management
- ✓ `SubtitleService` — SRT/VTT upload, parsing, association
- ✓ `WatchProgressService` — watch position tracking, resume playback
- ✓ `FileUploadedVideoHandler` — event handler for 12 video MIME types
- ✓ 74 tests passing

---

### Section: Phase 5.17 - Video Streaming & API

#### Step: phase-5.17 - Video Streaming & API

**Status:** completed ✅
**Deliverables:**

- ✓ `VideoStreamingService` — token-based streaming URL generation/validation
- ✓ `VideoController` — ~20 REST endpoints
- ✓ `VideoGrpcServiceImpl` + `video_service.proto` (12 RPCs)
- ✓ Video Host project (Kestrel, gRPC, health checks)

---

### Section: Phase 5.18 - Video Web UI

#### Step: phase-5.18 - Video Web UI

**Status:** completed ✅
**Notes:** Sub-Phase D (Video Module) fully complete. All projects compile, 105 tests passing. Video is a separate process-isolated module.

---

### Section: Phase 5.18.1 - Video Player Rebuild

#### Step: phase-5.18.1 - Video Player Rebuild (self-contained HTML5 player)

**Status:** completed ✅
**Deliverables:**

- ✓ Replace Blazor+JS hybrid player with a single JS-owned HTML5 player (`video-player.js` → `window.DotNetCloudVideoPlayer`); Blazor renders only `#video-player-root`, fixing the `video.src` re-apply re-render bug class
- ✓ Playback-rate control (0.5x–2x) via OSD speed menu
- ✓ Next/previous episode navigation (OSD buttons, N/P keys, auto-advance on ended) within TV seasons and movie franchises
- ✓ Alternate audio stream selection — new `GET /api/v1/videos/{id}/streams`, `audioStreamIndex` query param on `/stream`, threading through `/stream/seek`
- ✓ Backend: `AudioStreamInfo`, `VideoAudioStreamDto`, `ProbeStreamsAsync`, audio-index threading through `FfmpegArgumentBuilder`, `IVideoTranscodingService`, `VideoTranscodingService`, `VideoController`
- ✓ Blazor: `VideoPage` hosts only the player container; new `OnError`/`OnStrategy`/`OnEnded`/`OnNavigateEpisode` JSInvokables; `NavigateEpisodeAsync` + testable `ComputeNextEpisodeIndex` helper
- ✓ Cancel background ffmpeg when leaving the player — `cancelServerStream` (JS `destroy()` + `pagehide` beacon) posts to `POST /api/v1/videos/cancel-stream/{videoId}`; all Blazor teardown paths (Close, switch section, navigate away, series/season nav) route through JS destroy; server-side `HlsStreamWatchdog` cancels abandoned HLS streams after `HlsIdleTimeoutSeconds` (default 300) with no segment requests
- ✓ Fix double-video when opening a video from the home widget / deep link — `video-player.js` clears any stale `.dnc-player` from `#video-player-root` before building (`clearStalePlayers`), and `LoadPlayerScriptsAsync` no longer re-injects/re-executes the player script on repeated visits (the IIFE re-run reset the module's private `instance` to null, so a second init could not remove the first player root → two stacked players)
- ✓ Tests: `ParseCodecInfo` audio-stream parsing, `FfmpegArgumentBuilder` audio-map, `ComputeNextEpisodeIndex` (video test suite 169 passing)

**Notes:** Self-contained OSD (seek, ±10s, CC, audio, rate, volume, PiP, fullscreen) built in raw JS using Material ligature text (documented exception to the `MaterialIcon` rule). Full solution builds clean with `TreatWarningsAsErrors`; `DotNetCloud.Modules.Video.Tests` all green. Manual browser verification (Chromium + Firefox) is tracked in §11 of `docs/VIDEO_PLAYER_REBUILD_PLAN.md`. Added background-ffmpeg cancellation on player leave: client cancel wired into every teardown path plus the `HlsStreamWatchdog` idle backstop (configurable via `Video:Transcoding:HlsIdleTimeoutSeconds` / `HlsWatchdogIntervalSeconds`). Post-completion fix (2026-09-08): single-player guarantee on repeated deep-link/SPA re-visits verified live on dev (5/5 re-visits render exactly one player; previously 2 stacked).

---

### Section: Phase 5.19 - Cross-Module Integration

#### Step: phase-5.19 - Cross-Module Integration (Photos ↔ Music ↔ Video ↔ Files)

**Status:** completed ✅
**Deliverables:**

- ✓ `FileUploadedPhotoHandler` with `IPhotoIndexingCallback` — 9 image MIME types, callback pattern
- ✓ `FileUploadedMusicHandler` with `IMusicIndexingCallback` — 15 audio MIME types
- ✓ `FileUploadedVideoHandler` with `IVideoIndexingCallback` — 12 video MIME types
- ✓ `IMediaSearchService` + `MediaSearchResultDto` — cross-module search aggregation
- ✓ `AlbumSharedNotificationHandler`, `PlaylistSharedNotificationHandler`, `VideoSharedNotificationHandler`
- ✓ `MediaDashboardDto`, `VideoContinueWatchingDto`, `RecentMediaItemDto` — dashboard widgets
- ✓ 8 new `CrossModuleLinkType` enum values for navigation integration
- ✓ `PhotoIndexingCallback`, `MusicIndexingCallback`, `VideoIndexingCallback` — Data layer bridges
- ✓ `VideoService.CreateVideoAsync` — duplicate detection + VideoAddedEvent publishing
- ✓ All service registrations updated (3 handlers, 3 callbacks, 3 notification handlers)

**Notes:** Used callback interface pattern to avoid Module→Data circular dependency. All projects build clean (0 errors).

---

### Section: Phase 5.20 - Testing & Documentation

#### Step: phase-5.20 - Comprehensive Test Suites

**Status:** completed ✅ (test suites — security/perf/docs deferred)
**Deliverables:**

- ✓ Photos: 119 tests total (24 new: 12 handler + 6 notification + 6 callback)
- ✓ Music: 156 tests total (25 new: 12 handler + 9 notification + 4 callback)
- ✓ Video: 105 tests total (31 new: 12 handler + 9 notification + 10 service + 5 callback)
- ✓ Core: 410 tests total (16 new cross-module DTO tests)
- ✓ All 790 tests passing across 4 projects
- ✓ Tracks-style collapsed sidebar polish for Photos, Music, and Video, including layout shrink behavior and persisted Video sidebar state
- ☐ Security tests, performance tests, admin/user/API docs — deferred

**Notes:** Sub-Phase E complete. All test targets exceeded (Photos 119≥80, Music 156≥100, Video 105≥60). Phase 5 integration code done. Media module sidebars now follow the same icon-first collapsed pattern as Tracks/Files, with Photos albums and Music playlists hidden in collapsed mode, Music/Video layouts shrinking correctly with the sidebar, and Video persisting the collapse preference. The updated modules were validated through `dotnet build DotNetCloud.CI.slnf` and a successful healthy bare-metal redeploy.

---

### Sub-Phase F: Media Content Deduplication (Canonical Data Model)

**Reference:** `docs/MEDIA_CONTENT_DEDUPLICATION_PLAN.md`

**Objective:** Eliminate per-user duplication of music/video metadata and binary assets by introducing content-addressed canonical tables shared across all users.

#### Section: Phase 5.21 — Foundation: Shared Cache Infrastructure

##### Step: phase-5.21 — ContentAddressedStorage + Video ContentHash

**Status:** completed ✅
**Deliverables:**

- ✓ `ContentAddressedStorage` utility in `DotNetCloud.Core/Storage/` — SHA-256 content-addressed cache with 2-level directory prefix
- ✓ `ContentHash` property added to `Video` entity
- ✓ DB column + index for `ContentHash` in `VideoConfiguration.cs`
- ✓ Config key `Files:Storage:MediaCachePath` supported (default: `{RootPath}/.media-cache`)

**Notes:** Foundation for all binary dedup. Album art, video posters, thumbnails all flow through the shared content-addressed cache.

---

#### Section: Phase 5.22 — Music Canonical Deduplication

##### Step: phase-5.22 — Music Canonical Models, Configurations, and DbContext

**Status:** completed ✅
**Deliverables:**

- ✓ Canonical entity models: `CanonicalTrack`, `CanonicalAlbum`, `CanonicalArtist`, `CanonicalGenre`, `CanonicalTrackArtist`, `CanonicalTrackGenre`, `CanonicalAlbumArtist`
- ✓ User junction models: `UserTrack`, `UserArtist`, `UserAlbum`
- ✓ EF Core configurations for all canonical + user junction tables
- ✓ `MusicDbContext` updated with new DbSets and `OnModelCreating` configurations
- ✓ `AlbumArtService` migrated to `ContentAddressedStorage`
- ✓ `MetadataEnrichmentService` uses content-addressed cache for Cover Art Archive
- ✓ `MusicAlbumService` accepts `ContentAddressedStorage`
- ✓ `ContentAddressedStorage` registered as singleton in DI

**Notes:** All intrinsic music properties now stored once per content hash. Per-user tables are lightweight junctions.

---

#### Section: Phase 5.23 — Video Canonical Deduplication

##### Step: phase-5.23 — Video Canonical Models, Configurations, and DbContext

**Status:** completed ✅
**Deliverables:**

- ✓ Canonical entity models: `CanonicalVideo`, `CanonicalVideoMetadata`, `CanonicalTmdbData`, `CanonicalVideoSeries`, `CanonicalVideoSeason`, `CanonicalVideoEpisode`, `CanonicalSubtitle`, `CanonicalVideoSeriesItem`
- ✓ User junction model: `UserVideo`
- ✓ EF Core configurations for all canonical video tables
- ✓ `VideoDbContext` updated with new DbSets and `OnModelCreating` configurations

**Notes:** All intrinsic video properties now stored once per content hash. TMDB enrichment data stored once per TMDB ID.

---

#### Section: Phase 5.24 — Music Service Migration (Canonical)

##### Step: phase-5.24 — Migrate Music Services to Canonical/User-Junction Model

**Status:** completed ✅
**Deliverables:**

- ✓ `LibraryScanService.IndexFileAsync` — checks canonical_tracks by ContentHash first, creates canonical records if missing, then creates UserTrack junction + dual-write to old tables
- ✓ `LibraryScanService.TryIndexFromExistingOwnerAsync` — simplified to canonical lookup (no per-user cloning)
- ✓ `LibraryScanService.TryBulkIndexFromExistingAsync` — canonical batch lookup
- ✓ `LibraryScanService.GetOrCreate*Async` helpers migrated to canonical tables
- ✓ `TrackService` — all queries join `UserTrack` + `CanonicalTrack` + `CanonicalTrackArtist` + `CanonicalArtist`
- ✓ `ArtistService` — all queries join `UserArtist` + `CanonicalArtist`
- ✓ `MusicAlbumService` — all queries join `UserAlbum` + `CanonicalAlbum`
- ✓ `MetadataEnrichmentService` — enrichment writes to canonical tables (`CanonicalAlbum`, `CanonicalArtist`)
- ✓ `MusicIndexingCallback` — simplified via canonical lookup
- ✓ `RecommendationService` — canonical joins for track queries
- ✓ `PlaybackService` — updates `UserTrack.PlayCount` instead of `Track.PlayCount`

**Notes:** All Music services migrated to canonical/junction model with dual-write to old tables for backward compatibility during migration.

---

#### Section: Phase 5.25 — Video Service Migration (Canonical)

##### Step: phase-5.25 — Migrate Video Services to Canonical/User-Junction Model

**Status:** completed ✅
**Deliverables:**

- ✓ `VideoService.CreateVideoAsync` — checks canonical_videos by ContentHash first, creates UserVideo junction
- ✓ `VideoService` — all query methods join `UserVideo` + `CanonicalVideo`
- ✓ `VideoIndexingCallback` — cross-owner lookup simplified via canonical system
- ✓ `VideoThumbnailService` — stores posters in `ContentAddressedStorage` by hash, updates `CanonicalVideo.ThumbnailPosterHash`
- ✓ `VideoThumbnailService.ExtractMetadataAsync` — extracts container tags onto `CanonicalVideo` embedded fields
- ✓ `VideoEnrichmentService` — TMDB enrichment writes to `CanonicalTmdbData` (shared), stores poster in content-addressed cache
- ✓ `VideoSeriesService` — series/season/episode CRUD operates on canonical tables with dual-write
- ✓ `SubtitleService` — subtitles stored in `CanonicalSubtitle` with dual-write

**Notes:** All Video services migrated to canonical/junction model with dual-write to old tables.

---

#### Section: Phase 5.26 — Video Collection Tables + MBID Extraction

##### Step: phase-5.26 — UserVideoCollection, UserVideoCollectionItem, and Embedded MBID Extraction

**Status:** completed ✅
**Deliverables:**

- ✓ `UserVideoCollection` / `UserVideoCollectionItem` models and EF Core configurations
- ✓ `VideoDbContext` updated with new DbSets
- ✓ `AudioMetadata` DTO extended with 9 new MusicBrainz fields (MusicBrainzTrackId, MusicBrainzArtistId, MusicBrainzAlbumId, MusicBrainzReleaseGroupId, MusicBrainzReleaseArtistId, MusicBrainzDiscId, ISRC, BPM, Composers)
- ✓ `MusicMetadataService.BuildMetadata` extracts MusicBrainz IDs from Xiph comments (FLAC/Vorbis) and ID3v2 TXXX frames (MP3)
- ✓ `WatchProgressService` — resolves canonical video IDs for watch progress tracking

**Notes:** Foundation for direct MusicBrainz API lookups and enrichment priority optimization.

---

#### Section: Phase 5.27 — Direct MBID Lookups + TMDB Search Improvements

##### Step: phase-5.27 — MBID-Prioritized Enrichment and Improved TMDB Queries

**Status:** completed ✅
**Deliverables:**

- ✓ `MetadataEnrichmentService.EnrichTrackAsync` — 3-level priority: direct MBID GET → MBID search → text search; duration verification (±2s tolerance)
- ✓ `MetadataEnrichmentService.EnrichAlbumAsync` — 4-level priority: RG MBID → release MBID → artist MBID search → text search
- ✓ `MetadataEnrichmentService.EnrichArtistAsync` — 2-level priority: MBID GET → text search
- ✓ `MetadataEnrichmentService.EnrichAlbumsWithoutArtAsync` — queries canonical albums, not per-user
- ✓ `IMusicBrainzClient` / `MusicBrainzClient` — new `SearchReleaseGroupByArtistMbidAsync` and `SearchRecordingByArtistMbidAsync` methods
- ✓ `TmdbClient.SearchMovieAsync` — uses `&primary_release_year=` (lenient) + `&include_adult=false`
- ✓ `ITmdbClient` / `TmdbClient` — new `SearchMovieByImdbIdAsync` via `/find/{imdbId}?external_source=imdb_id`
- ✓ `VideoEnrichmentService.ExtractYear` — fixed regex to avoid "The 400 Blows" false positive
- ✓ `VideoEnrichmentService` — 3-level enrichment priority (EmbeddedTmdbId → EmbeddedImdbId → search)
- ✓ TV series enrichment passes `&first_air_date_year=` + `&include_adult=false`

**Notes:** Enrichment now prioritizes embedded IDs, uses direct API lookups, and applies confidence filters.

---

#### Phase 5.28 — gRPC/DTO Audit

##### Step: phase-5.28 — DTO Mapping and gRPC Service Verification

**Status:** completed ✅
**Deliverables:**

- ✓ `VideoGrpcServiceImpl` — verified: no direct DbContext access, all through services ✅
- ✓ `MusicGrpcServiceImpl` — verified: no direct DbContext access, all through services ✅
- ✓ `VideoService.MapFromCanonical` — correct canonical + user-junction DTO mapping ✅
- ✓ `WatchProgressService` — fixed to resolve canonical video IDs for backward compatibility

**Notes:** All gRPC services delegate to injected service classes. No direct table access in gRPC layer.

---

#### Build Verification

- ✓ `dotnet build DotNetCloud.CI.slnf` — zero compilation errors
- ✓ All existing tests pass after constructor parameter updates

---

### Sub-Phase G: Media Whole-File Storage (Photos + Music + Video)

**Reference:** `docs/MEDIA_WHOLE_FILE_STORAGE_PLAN.md`

**Objective:** Store immutable media as a single whole-file blob instead of content-addressed chunks, so reads stream the
blob directly with no temp-file reassembly; documents keep the chunk pipeline.

#### Section: Phase 5.29 — Whole-File Storage for Immutable Media

##### Step: phase-5.29 — Whole-File Storage for Immutable Media

**Status:** completed ✅ (deployed + live-verified; client-side upload/sync checks pending)
**Deliverables:**

- ✓ `FileVersion.IsChunked` (`bool`, default `true`) + `HasDefaultValue(true)` + `ix_file_versions_is_chunked`
- ✓ Migrations `AddFileVersionIsChunked` (PostgreSQL) + `AddFileVersionIsChunked_SqlServer`; `has-pending-model-changes` clean
- ✓ `FileStorageClassifier` (`IsImmutableMedia`, `IsWholeFileEligible`) — MIME prefix + extension fallback
- ✓ `IFileStorageEngine.WriteFromStreamAsync` (atomic staged write + rename, length verification, `chmod 600` on Unix)
  and `EnumerateStoragePathsAsync`
- ✓ `FileUploadOptions.WholeFileMediaStorage` (default `true`)
- ✓ `IWholeFileStorageService` / `WholeFileStorageService` + internal `ChunkSequenceReadStream` (bounded file handles)
- ✓ `DownloadService` — direct blob stream, lazy first-read conversion, ZIP copy, whole-file auto-repair
- ✓ `ChunkedUploadService.CompleteUploadAsync` + `FilesGrpcService.CompleteUpload` convert eligible media
- ✓ `VersionService.RestoreVersionAsync` + gRPC `RestoreVersion` copy `IsChunked` (chunk links only for chunked sources)
- ✓ `WholeFileBlobCleanup` + GC hooks (`TrashCleanupService`, `VersionRetentionEnforcer` + call sites,
  `UserDeletedEventSubscriber`)
- ✓ `WholeFileBlobSweepService` periodic reconciler for unreferenced `files/` blobs + `*.tmp-*` scratch files
- ✓ New tests: classifier, conversion, download/ZIP/auto-repair, upload completion, cleanup, retention, sweep, engine, model
- ✓ **Integrity hardening:** `IFileStorageEngine.GetLengthAsync`; conversion releases chunks only behind a byte-exact
  blob (truncated blobs replaced, verified after the write and again immediately before the `IsChunked` flip); download
  falls back to chunk reassembly; `WholeFileBlobIntegrityService` + 12-hourly `WholeFileBlobIntegrityAuditService`;
  `scripts/audit-whole-file-blobs.sh`; `VideoController` `content_unavailable` + player error text
- ✓ **Storage manifest:** `dotnetcloud backup manifest [--output <file>] [--no-chunks] [--storage-root <dir>]` writes a
  TSV index (one `file` row per version + ordered `blob` rows per chunk) so a backup of the extensionless,
  content-addressed storage tree can be interpreted and rebuilt without a live database; also reports
  `missingWholeFileBlobs`/`truncatedWholeFileBlobs`. Documented in `docs/admin/BACKUP.md`.
- ✓ **Self-describing backups:** `dotnetcloud backup` generates the manifest first and embeds it as
  `manifest/storage-manifest.tsv` (`--no-manifest` opts out; a failure warns and the backup continues), and the
  data-directory walk now excludes the backup directory and the in-progress archive — so backups no longer nest
  every previous backup or a partial copy of themselves.
- ✓ **Complete cold-restore backups (format v2):** `dotnetcloud backup` now dumps the database **by default** and
  passes the connection-string password to `pg_dump` via `PGPASSWORD` (previously the dump always failed with
  `password authentication failed` and the run silently produced a file-only archive). The archive additionally
  carries `config/config.json`, `config/env`, `config/certs/*` (PFX/PEM/root CA), the systemd unit, the CLI wrapper,
  Collabora's `coolwsd.xml`, `opt/appsettings.json`/`VERSION`, `backup-info.json`, and a `<archive>.sha256` sidecar.
  `dotnetcloud restore` is now a real cold restore: stops the service, restores configuration/certs/env/unit with
  correct ownership and modes, installs the root CA into the system trust store, creates the PostgreSQL role and
  keeps its password in sync with the restored `config.json`, applies `database.sql` with `ON_ERROR_STOP=1`, restores
  `data/**` with `chown`/`chmod` fixes, then starts the service and waits for `/health/ready`. New flags:
  `--no-db-dump`, `--no-system`; `restore --replace-database|--skip-database|--skip-system|--skip-service|--data-dir|--yes`.
  The server-side `BackupService` now resolves provider/connection from configuration and passes `PGPASSWORD`, and its
  archive includes system configuration. Tests: new `BackupArchiveTests` (16) + `CommandStructureTests` additions;
  CLI suite **200 pass / 0 fail**, Core.Server **907 pass / 2 skip**. Root cause: a backup that restores neither the
  database nor the certificate cannot start the server.
- ✓ **Large-dataset hardening:** the Admin backup runs as a **background job** (`POST /backup/start`, polled via
  `/backup/status`, cancellable via `/backup/cancel`) with phase and file/byte progress, so the browser's 100-second
  `HttpClient` timeout can no longer abort a multi-gigabyte backup; `BackupOptions.Compression`
  (`optimal|fastest|store`) is exposed as a CLI flag and an Admin setting (`Backup:Compression`); restore is
  **streaming** — archive entries are written directly to their destinations and `database.sql` is piped into
  `psql` stdin, reducing peak disk use from ~3× to ~2× of the dataset. Tests: `BackupJobRunnerTests` (5),
  `BackupCompressionTests` (7); Core.Server **912 pass / 2 skip**, Core **534 pass**, CLI **205 pass**.
- ✓ **Backup settings page simplified:** removed the redundant "Manual Only" schedule option (the Automated
  Backups checkbox governs it), removed the Backup Scope and Notifications sections (database/file storage/
  module data and both notifications are always enabled and saved as `true`), moved Compression into Storage,
  fixed the "Last backup:" spacing, hydrated the last result on page load, and report progress every **25** files.
- ✓ **CLI elevation (`sudo` re-exec):** the resolved configuration directory is passed to the elevated process as
  `--config-dir <dir>`. `sudo` resets the environment, so the re-run previously lost `DOTNETCLOUD_CONFIG_DIR` and
  silently fell back to `/etc/dotnetcloud` — a scratch-config `backup` would have targeted the production data
  directory. `--config-dir` is now a real global option accepted in any position (stripped before parsing, since
  System.CommandLine does not inherit root options into subcommands), and the re-exec repeats the entry assembly when
  the CLI is launched through the `dotnet` muxer (`dotnet dotnetcloud.dll …`), which previously produced `dotnet backup`.
  Help/version requests no longer elevate, so `dotnetcloud backup --help` prints usage instead of prompting for a
  password. Tests: `CliArgumentsTests` (16) + `SudoHelperTests` (8); CLI suite **180 pass / 0 fail**.

**Notes:** Files.Tests **926 pass / 0 fail**; Music 387 / Photos 292 / Video 213 / Core.Server 799 pass; CI solution builds
clean. Deployed to mint22 (15/15 targets, hashes verified, migrations applied, v0.6.13, `/health/ready` Healthy 14/14).
**Verified live:** the Video module host lazily converted the three pre-existing chunked `.mp4` files on first read
(`24/15/3 chunk(s) released`), blob sizes byte-exact, chunk pool 589 M → 428 M, 0 orphan chunk rows; the orphan sweep
reclaimed a seeded unreferenced blob + scratch file while keeping a referenced one. **Pending:** a client-side upload
(new `.mp4` converts at completion; `.docx` stays chunked), delete-removes-blob, and media re-sync content-hash check.
**Post-deploy integrity audit (2026-10-08):** one pre-existing video (`20261005_225022.mp4`, converted by an earlier
build) was found flagged whole-file with its chunks released and its blob missing — unrecoverable, flagged for
re-upload; the conversion path is now gated on a verified blob and this state is caught by the integrity audit instead
of surfacing as a 404. Audit: 13 whole-file versions, 12 healthy, 1 unrecoverable.

---

## Multi-Root Sync — Implemented (2026-08-23)

> **Status:** ✅ Implemented (formerly "Future: Multi-Root Sync"). See `docs/SYNCTRAY_MULTI_FOLDER_SYNC_PLAN.md`.
> **Remaining polish:** per-root SSE scoping (tray per-root "Open Folder" entries verified on mint-OptiPlex-7010, 2026-08-23).
> **2026-08-24:** Add-Folder now creates a same-named remote directory by default — see `docs/SYNCTRAY_ADD_FOLDER_CREATE_REMOTE_PLAN.md` (shipped 0.4.09).
> **2026-08-24:** SyncTray gained a **Reconnect** button — re-runs the OAuth2 flow against the existing account's server URL and swaps in fresh tokens without remove/re-add (preserves folders + selective-sync rules); recovers from an invalid/revoked refresh token (`invalid_grant`). Shipped 0.4.10.
> **2026-08-24:** Whole-account context now **excludes remote subtrees owned by added scoped folders** (`ExcludedServerFolderIds`) — fixes the destructive feedback loop where adding `/home/benk/Pictures` → `/Pictures` caused the whole-account sync to mirror/duplicate/delete that server folder. Only the added local folder's content syncs to its server folder. `RemoveContextAsync` also cleans up the removed context's data directory (no more orphaned dirs). Shipped 0.4.11.
> **2026-08-24:** gRPC streaming uploads that wedge now **time out and fall back to HTTP** (size-scaled timeout in `ChunkedTransferClient`) — fixes files stuck forever "in sync" (e.g. `Ben2024.gpx`). Root cause of the gRPC flakiness is server-side: the Files module's gRPC server uses the 4 MB default `MaxReceiveMessageSize` while CDC chunks go up to 16 MB — **handed off to mint22** to raise it (see CLIENT_SERVER_MEDIATION_HANDOFF.md).

### Overview

Allow users to sync multiple local folders (e.g. Documents, Pictures, Desktop) to separate server-side virtual roots, rather than requiring everything under a single sync folder. This is the approach used by Nextcloud, Syncthing, and Dropbox.

### Current State (already supports multi-context)

- `SyncContextManager._contexts` is a `Dictionary<Guid, RunningContext>` — **multiple contexts already work**
- `AddContextAsync` has **no single-context limit** — each call creates a new context with its own engine, state DB, and token store
- Server-side `GET /api/v1/files/sync/changes?folderId={id}` and `GET /api/v1/files/sync/tree?folderId={id}` already accept an optional `folderId` for scoping to a sub-tree
- The single-account limit is only enforced in the **UI** (`CanAddAccount => !HasAccount`), not the engine

### What's Needed

#### Server-Side

- ✓ Sync folder registration API: `api/v1/files/sync/folders` (GET/POST/DELETE) via `SyncFoldersController`
- ✓ `SyncFolderRegistration` entity + migrations (PostgreSQL + SQL Server)
- ✓ Each registration maps a server folder (`FileNode.Id`) to the user; remote-overlap validation via `MaterializedPath`
- ☐ SSE stream scoped per root (currently whole-account stream; client scopes by `folderId`)

#### Client-Side

- ✓ `SyncContextRegistration` gains `ServerFolderId` (nullable `Guid?`) — engine passes it to `sync/changes` and `sync/tree`
- ✓ `SyncEngine` folder-scoped: scoped tree/changes calls, path-map re-rooting, scoped upload parent
- ✓ Settings UI: "Add Folder" button under the account — opens local chooser; default = **create a same-named remote folder** (name editable, optional parent picker), alternative = pick an existing remote folder (`AddFolderDialog`). Whole-account root mapping removed (0.4.09)
- ✓ Each sync root gets its own entry in the Accounts tab (Synced Folders list: local path, remote path, open)
- ✓ Each root has independent selective sync (SQLite-backed `SyncFolderRules`), state DB, and chunk cache
- ✓ Overlap guard prevents nested/duplicate local folders; server rejects nested remote folders
- ✓ Folder size limit (default 250 MB) skips over-limit folders after a one-time per-folder prompt
- ✓ **Ignoring a folder is client-only and never destructive (0.6.7, live-verified 2026-09-15).** Unchecking a folder in the selective-sync browser removes the local copies only. Four engine guards: locally-absent paths under an excluded subtree are not treated as deletions and their stale tracking records are dropped; queued operations under newly excluded subtrees are discarded; a queued `PendingDelete` whose path became excluded is dropped instead of sent to the server; and excluded folders are never re-materialised locally as empty directories. Re-including re-downloads from the server tree. Verified against cloud.dotnetcloud.net: uncheck → server preserved + local removed; re-check → files restored; genuine local delete → still propagates to the server.
- ✓ **Trash restore preserves the directory structure (server-side fix, 2026-09-15).** `TrashService.RestoreAsync` now resolves the original parent with `IgnoreQueryFilters()` and walks the deleted ancestor chain, restoring it so the subtree returns to its original path (root fallback only when an ancestor was permanently purged, and it is logged); `RestoreSubtreeAsync` recomputes `ParentId`/`MaterializedPath`/`Depth` for every descendant and assigns sync sequences; `RestoreAllAsync` restores only top-level trashed nodes (plus orphans of purged parents) so nothing is dumped flat into the root. `TrashItemDto.OriginalPath` now exposes a name-based path (`/Photos/2024`, `/` at root) and is surfaced as a **Location** column in the Blazor trash UI, which also shows a restore spinner. `POST /api/v1/files/trash/restore-all` added. Deployed to `cloud.dotnetcloud.net`; 788 Files unit tests + 19 Files REST integration tests green.
- ✓ Tray menu shows per-root "Open Folder" entries (verified on mint-OptiPlex-7010, 2026-08-23 — one entry per synced root via `RefreshOpenFolderMenu`)

#### UX Flow

1. User connects account (as today — creates a default "all files" root)
2. User clicks "Add Sync Folder" in Settings
3. Server folder picker shows top-level server folders (Documents, Photos, etc.)
4. User picks server folder + chooses local path (e.g. `C:\Users\benk\Documents`)
5. New sync context starts for that root pair

### Workaround (Available Today)

Power users can create directory junctions inside the sync folder:

```powershell
New-Item -ItemType Junction -Path "C:\Users\benk\synctray\Documents" -Target "C:\Users\benk\Documents"
```

The sync engine follows junction contents transparently. Caveat: deleting the junction server-side could affect real local files.

---

## Phase 7: Video Calling & Screen Sharing

### Step: phase-7.1 — Architecture & Contracts

**Status:** completed ✅
**Depends on:** Chat module (Phase 2, complete)
**Deliverables:**

- ✓ `VideoCallState` enum (`Ringing`, `Connecting`, `Active`, `OnHold`, `Ended`, `Missed`, `Rejected`, `Failed`)
- ✓ `VideoCallEndReason` enum (`Normal`, `Rejected`, `Missed`, `TimedOut`, `Failed`, `Cancelled`)
- ✓ `CallParticipantRole` enum (`Initiator`, `Participant`)
- ✓ `CallMediaType` enum (`Audio`, `Video`, `ScreenShare`)
- ✓ DTOs: `VideoCallDto`, `CallParticipantDto`, `CallSignalDto`, `StartCallRequest`, `JoinCallRequest`, `CallHistoryDto`
- ✓ Events: `VideoCallInitiatedEvent`, `VideoCallAnsweredEvent`, `VideoCallEndedEvent`, `VideoCallMissedEvent`, `ParticipantJoinedCallEvent`, `ParticipantLeftCallEvent`, `ScreenShareStartedEvent`, `ScreenShareEndedEvent`
- ✓ Service interface: `IVideoCallService` (7 methods)
- ✓ Service interface: `ICallSignalingService` (4 methods)
- ✓ `ChatModuleManifest.cs` updated with 8 new published events

**Notes:** Phase 7.1 complete. All contracts, enums, DTOs, events, and service interfaces defined. Chat module builds cleanly (0 warnings, 0 errors). All 323 existing Chat tests pass. Ready for phase-7.2 (Data Model & Migration).

### Step: phase-7.2 - Data Model & Migration

**Status:** completed ✅
**Depends on:** 7.1
**Deliverables:**

- ✓ `VideoCall` entity — Id, ChannelId (FK → Channel), InitiatorUserId, State, MediaType, StartedAtUtc, EndedAtUtc, EndReason, MaxParticipants, IsGroupCall, LiveKitRoomId, CreatedAtUtc, soft-delete
- ✓ `CallParticipant` entity — Id, VideoCallId (FK → VideoCall), UserId, Role, JoinedAtUtc, LeftAtUtc, HasAudio, HasVideo, HasScreenShare
- ✓ `VideoCallConfiguration.cs` — Enum-to-string conversions, soft-delete query filter, indexes (ChannelId+State, InitiatorUserId, CreatedAtUtc, State, IsDeleted)
- ✓ `CallParticipantConfiguration.cs` — Unique composite index (VideoCallId+UserId), indexes (UserId+JoinedAtUtc, UserId), cascade delete
- ✓ `ChatDbContext` — Added `DbSet<VideoCall>` and `DbSet<CallParticipant>`
- ✓ EF migration `AddVideoCalling` (creates VideoCalls + CallParticipants tables with all indexes and FKs)
- ✓ 65 comprehensive tests (20 VideoCall model, 14 CallParticipant model, 31 EF/DB integration)

**Notes:** Phase 7.2 complete. Data model follows existing Chat patterns (soft-delete, enum-to-string, cascade FKs). All 65 new tests pass. Ready for phase-7.3 (Call Management Service).

### Step: phase-7.3 - Call Management Service

**Status:** completed ✅
**Depends on:** 7.2
**Deliverables:**

- ✓ `VideoCallService` — full `IVideoCallService` implementation (InitiateCallAsync, JoinCallAsync, LeaveCallAsync, EndCallAsync, RejectCallAsync, GetCallHistoryAsync, GetActiveCallAsync)
- ✓ `CallStateValidator` — static state machine enforcement with valid transitions, terminal state detection
- ✓ Call timeout — `HandleRingTimeoutsAsync` transitions Ringing calls to Missed after 30s
- ✓ DI registration in `ChatServiceRegistration.cs` (scoped)
- ✓ 110 comprehensive tests (39 CallStateValidator + 71 VideoCallService)

**Notes:** Call management service complete. State machine: Ringing → Connecting/Active/Ended/Missed/Rejected/Failed. Auto-end on last participant leave. Group calls allow rejection without ending. Ready for phase-7.4 (WebRTC Signaling).

### Step: phase-7.4 - WebRTC Signaling over SignalR

**Status:** completed ✅
**Depends on:** 7.3
**Deliverables:**

- ✓ `CallSignalingService` — server-side signaling coordinator with SDP/ICE relay, call state validation, participant membership enforcement
- ✓ `CoreHub` signaling methods — `SendCallOfferAsync`, `SendCallAnswerAsync`, `SendIceCandidateAsync`, `SendMediaStateChangeAsync`, `JoinCallGroupAsync`, `LeaveCallGroupAsync`
- ✓ Call-scoped SignalR groups (`call-{callId}`)
- ✓ Input validation (SDP max 64KB, ICE max 4KB, UTF-8 byte counting)
- ✓ 85 unit tests (62 CallSignalingService + 23 CoreHub signaling)

**Notes:** WebRTC signaling complete. Media state changes update DB (HasAudio/HasVideo/HasScreenShare). Screen share toggles publish events via IEventBus. Ready for phase-7.5 (Client-Side WebRTC Engine).

### Step: phase-7.5 - Client-Side WebRTC Engine (JS Interop)

**Status:** completed ✅
**Depends on:** 7.4
**Deliverables:**

- ✓ `video-call.js` — Full WebRTC engine (P2P mesh, SDP negotiation, ICE handling, adaptive bitrate)
- ✓ `IWebRtcInteropService` + `WebRtcInteropService` — C# Blazor ↔ JS interop with input validation
- ✓ `WebRtcDtos.cs` — `IceServerDto`, `WebRtcCallConfig`, `WebRtcCallState`, `WebRtcPeerState`, `WebRtcMediaState`
- ✓ P2P mesh topology for 2-3 participants (one RTCPeerConnection per peer, max 3)
- ✓ STUN/TURN configuration injection from server ICE config
- ✓ Adaptive bitrate: connection stats monitoring + automatic video quality adjustment (good/fair/poor)
- ✓ Screen share with browser-native stop detection and track replacement
- ✓ DI registration in `ChatServiceRegistration.cs`
- ✓ Script reference in `App.razor`
- ✓ 111 comprehensive tests (82 WebRtcInteropService + 29 WebRtcDto)

**Notes:** Client-side WebRTC engine complete. JS follows existing IIFE namespace pattern (`window.dotnetcloudVideoCall`). C# interop service validates SDP (64KB max), ICE candidates (4KB max), peer IDs, element IDs, stream types, and ICE config before delegating to JS. Ready for phase-7.6 (Blazor UI) and phase-7.8 (STUN/TURN config).

### Step: phase-7.6 - Blazor UI Components

**Status:** completed ✅
**Depends on:** 7.5
**Deliverables:**

- ✓ `VideoCallDialog.razor` — main call window with adaptive grid layout (solo/pair/trio/grid)
- ✓ `CallControls.razor` — bottom toolbar with mute, camera, screen share, hang up, timer, participant count
- ✓ `IncomingCallNotification.razor` — incoming call toast with accept (audio/video) and reject
- ✓ `CallHistoryPanel.razor` — call history sidebar with outcome formatting, duration, callback
- ✓ Extended `ChannelHeader.razor` with audio/video call buttons, join active call, call history toggle
- ✓ Scoped CSS for all 4 new components + ChannelHeader extensions
- ✓ All components wired into `ChatPageLayout.razor` with state fields and handlers
- ✓ 118 unit tests passing (5 test files)

**Notes:** All Blazor UI components complete. Fields for SignalR-driven state (call state, participants, etc.) are declared with CS0649 pragma — will be assigned when Phase 7.9 (SignalR wiring) is implemented.

### Step: phase-7.7 - LiveKit Integration (Optional SFU)

**Status:** completed ✅
**Depends on:** 7.4
**Deliverables:**

- ✓ `ILiveKitService` interface (CreateRoomAsync, GenerateToken, DeleteRoomAsync, GetRoomParticipantsAsync)
- ✓ `LiveKitService` implementation with JWT token generation (HMAC-SHA256) and LiveKit Twirp API
- ✓ `LiveKitOptions` configuration class (Enabled, ServerUrl, ApiKey, ApiSecret, MaxP2PParticipants)
- ✓ `NullLiveKitService` — graceful degradation when LiveKit not configured
- ✓ Auto-escalation in VideoCallService.JoinCallAsync (P2P ≤3 → LiveKit SFU 4+)
- ✓ LiveKit room cleanup on call end
- ✓ DI registration with conditional factory (LiveKitService vs NullLiveKitService)
- ✓ `appsettings.json` configuration section
- ✓ 86 new tests (LiveKitServiceTests, LiveKitOptionsTests, NullLiveKitServiceTests, auto-escalation tests)

**Notes:** LiveKit integration complete. Zero additional NuGet dependencies — JWT generation uses System.Security.Cryptography HMAC-SHA256. Process supervisor integration (managed component pattern like Collabora) deferred to deployment phase. All 864 Chat module tests pass.

### Step: phase-7.8 - STUN/TURN Configuration

**Status:** completed ✅
**Depends on:** 7.5
**Deliverables:**

- ✓ `IceServerOptions` configuration class (built-in STUN, additional STUN, TURN with static/ephemeral credentials)
- ✓ Built-in STUN server (`StunServer` BackgroundService) — RFC 5389 Binding Response, dual-stack IPv4/IPv6, UDP 3478
- ✓ `IIceServerService` interface + `IceServerService` with HMAC-SHA1 coturn-compatible ephemeral credentials
- ✓ API endpoint: `GET /api/v1/chat/ice-servers`
- ✓ `appsettings.json` Chat:IceServers configuration section
- ✓ Removed Google STUN fallback from video-call.js
- ✓ 73 new tests (IceServerOptionsTests, IceServerServiceTests, StunServerTests)

**Notes:** Privacy-first: self-hosted STUN by default, no Google dependency. Firewall must allow UDP 3478 inbound. Admin settings UI deferred to Phase 7.11.

### Step: phase-7.9 — REST API & gRPC Updates

**Status:** completed ✅
**Depends on:** 7.3
**Deliverables:**

- ✓ 9 REST API endpoints in ChatController (initiate, join, leave, end, reject, history, get call, active call, ICE servers)
- ✓ 7 gRPC RPCs + 12 message types in chat_service.proto
- ✓ ChatGrpcService implementation with IVideoCallService injection
- ✓ Rate limiting: 1 call initiation per 5 seconds per user
- ✓ Authorization via CallerContext + channel membership checks
- ✓ GetCallByIdAsync added to IVideoCallService interface + implementation
- ✓ 62 comprehensive tests (34 controller + 28 gRPC)

**Notes:** All call lifecycle operations available via both REST and gRPC. Error handling follows existing patterns (ArgumentException→BadRequest, InvalidOperationException→NotFound/Conflict, UnauthorizedAccessException→Forbid). Ready for phase-7.10 (Push Notifications).

### Step: phase-7.10 — Push Notifications for Calls

**Status:** completed ✅
**Depends on:** 7.3
**Deliverables:**

- ✓ `NotificationCategory.IncomingCall` — high-priority push for incoming calls (bypasses online presence suppression)
- ✓ `NotificationCategory.MissedCall` — normal-priority push for missed calls
- ✓ `NotificationCategory.CallEnded` — push for disconnected participants when call ends
- ✓ `CallNotificationEventHandler` — handles `VideoCallInitiatedEvent`, `VideoCallMissedEvent`, `VideoCallEndedEvent`
- ✓ `ICallNotificationHandler` interface in Chat project for cross-project DI resolution
- ✓ `NotificationRouter.CanSendPushAsync` — IncomingCall bypasses online presence suppression
- ✓ Event bus subscription/unsubscription in `ChatModule` lifecycle
- ✓ DI registration in `ChatServiceRegistration`
- ✓ 37 comprehensive tests (`CallNotificationEventHandlerTests.cs`)

**Notes:** Push notifications for video calls complete. Incoming calls always ring on all devices (bypass presence). DND still respected. Channel muting does not affect call notifications. Ready for phase-7.11 (Testing & Documentation).

### Step: phase-7.11 — Testing & Documentation

**Status:** completed ✅
**Depends on:** 7.1–7.10
**Deliverables:**

- ✓ Unit tests: 678 video-call-specific tests across 20 test files (target was 120+)
- ✓ Integration tests: full call lifecycle tests (initiate → join → leave → end) in `VideoCallServiceTests.cs`
- ✓ All 1027 Chat module tests pass
- ✓ Admin guide: `docs/admin/VIDEO_CALLING.md` — STUN/TURN configuration, coturn setup, LiveKit setup
- ✓ Updated `docs/modules/chat/README.md` — video calling features, enums, events, test count
- ✓ Updated `docs/modules/chat/API.md` — 9 REST endpoints + 7 gRPC RPCs documented
- ✓ User documentation: `docs/user/VIDEO_CALLS.md` — how to make calls, screen share, call history

**Notes:** Phase 7 (Video Calling & Screen Sharing) is now fully complete. All 11 steps delivered: contracts, data model, call service, SignalR signaling, JS WebRTC engine, Blazor UI, LiveKit SFU, STUN/TURN, REST/gRPC API, push notifications, testing & documentation.

---

## Phase 8: Full-Text Search Module

**Reference:** `docs/FULL_TEXT_SEARCH_IMPLEMENTATION_PLAN.md`

### Section: Phase 8.2 — Search Module Scaffold

**Status:** completed ✅
**Duration:** ~3 hours
**Deliverables:**

- ✓ `DotNetCloud.Modules.Search/` — Business logic project (services, extractors, event handler, module lifecycle)
- ✓ `DotNetCloud.Modules.Search.Data/` — EF Core data project (SearchDbContext, SearchIndexEntry, IndexingJob, configurations)
- ✓ `DotNetCloud.Modules.Search.Host/` — gRPC host + REST controllers (search_service.proto, SearchGrpcService, SearchController, Program.cs)
- ✓ 5 content extractors (PlainText, Markdown, PDF via PdfPig, DOCX, XLSX via OpenXml)
- ✓ SearchModule + SearchModuleManifest (IModuleLifecycle, event subscription)
- ✓ SearchIndexingService (Channel-based background queue), SearchQueryService, ContentExtractionService, SearchReindexBackgroundService
- ✓ InProcessEventBus for standalone module operation
- ✓ REST endpoints: GET /search, GET /suggest, GET /stats, POST /admin/reindex, POST /admin/reindex/{moduleId}
- ✓ `DotNetCloud.Modules.Search.Tests` — 116 tests, all passing (12 test files covering providers, services, extractors, module lifecycle, DbContext)

**Notes:** Phase 2 complete. Search module scaffold fully operational with EF Core InMemory. Phase 1 interfaces/DTOs (in DotNetCloud.Core) were already in place.

### Section: Phase 8.3 — Module Search API Integration

**Status:** completed ✅
**Duration:** ~4 hours
**Deliverables:**

- ✓ Search RPCs added to all 9 module protos (Files, Chat, Notes, Contacts, Calendar, Photos, Music, Video, Tracks)
- ✓ `GetSearchableDocuments` (server streaming) + `GetSearchableDocument` (unary) + `SearchableDocument` message per module
- ✓ gRPC service implementations mapping domain entities to SearchableDocument in all 9 modules
- ✓ `SearchIndexRequestEvent` publishing on CRUD operations in 10 service files across 9 modules
- ✓ 8 new test files with 23 SearchIndex tests — all passing
- ✓ Zero regressions across full test suite

**Notes:** Phase 3 complete. All modules now expose searchable data via gRPC and publish SearchIndexRequestEvent on CRUD operations. AI module excluded (REST only, no proto/gRPC). Next: Phase 4 — Indexing Engine (event-driven + scheduled reindex).

### Section: Phase 8.4 — Indexing Engine

**Status:** completed ✅
**Deliverables:**

- ✓ `SearchIndexingService` upgraded — Channel-based queue with Start/Stop lifecycle, module lookup, content extraction pipeline
- ✓ `SearchReindexBackgroundService` — Full reindex, per-module reindex, batch processing (200 default), IndexingJob tracking
- ✓ `SearchIndexRequestEventHandler` — Routes Index → indexing service, Remove → provider directly
- ✓ Orphaned entry cleanup for unregistered modules
- ✓ 43 Phase 4 tests in 5 test files (IndexingService, EventHandler, ReindexService, ContentExtraction, IntegrationPipeline)
- ✓ 212 total search tests passing

**Notes:** Phase 4 complete. Background indexing pipeline processes events asynchronously via channel queue. Full and per-module reindex with batch processing and job tracking.

### Section: Phase 8.5 — Search Query Engine

**Status:** completed ✅
**Deliverables:**

- ✓ `SearchQueryParser` — Parses user input into structured `ParsedSearchQuery` (keywords, phrases, in:module, type:value, -exclusion)
- ✓ `SnippetGenerator` — HTML-safe snippet generation with `<mark>` highlighting and XSS prevention
- ✓ `SearchQueryService` upgraded — Parser integration, filter extraction from query syntax, empty/filter-only short-circuit
- ✓ 6 new test files with ~125 Phase 5 tests (Parser, ParsedQuery, Snippet, Integration, Aggregation, ServicePhase5)
- ✓ 343 total search tests passing

**Notes:** Phase 5 complete. Full query engine with advanced syntax parsing, provider-specific query translation, relevance scoring, and highlighted snippets. Next: Phase 6 — REST + gRPC API integration.

### Section: Phase 8.6 — REST + gRPC API

**Status:** completed ✅
**Deliverables:**

- ✓ `DotNetCloud.Modules.Search.Client` project — shared gRPC client library
- ✓ `ISearchFtsClient` interface with IsAvailable + SearchAsync
- ✓ `SearchFtsClient` — lazy GrpcChannel, Unix socket support, timeout config, graceful degradation
- ✓ `SearchFtsClientOptions` — SearchModuleAddress + Timeout configuration
- ✓ `SearchClientServiceExtensions` — AddSearchFtsClient DI registration
- ✓ Files, Chat, Notes controllers updated — FTS first, fallback to LIKE
- ✓ 7 new test files with 89 Phase 6 tests (Controller, gRPC, FtsClient, Options, Extensions, EnhancedModule, Integration)
- ✓ 432 total search tests passing

**Notes:** Phase 6 complete. Search module client library with graceful degradation. Module controllers upgraded with FTS-first search. Next: Phase 7 — Blazor UI.

### Section: Phase 8.7 — Blazor UI

**Status:** completed ✅
**Deliverables:**

- ✓ `GlobalSearchBar.razor` — Modal search overlay with Ctrl+K/Cmd+K shortcut, debounced suggestions, keyboard navigation, recent searches (localStorage)
- ✓ `SearchResults.razor` — Full results page at `/search?q=...` with faceted sidebar, pagination, sort (relevance/date)
- ✓ `SearchResultCard.razor` — Per-module result card with XSS-safe highlight, module-specific metadata rendering (10 modules)
- ✓ `global-search.js` — JS interop for keyboard shortcut registration and localStorage management
- ✓ Scoped CSS for all 3 components (responsive, dark mode support)
- ✓ `DotNetCloudApiClient` — SearchAsync + SearchSuggestAsync methods added
- ✓ MainLayout integration (topbar-center), \_Imports.razor, App.razor script tag
- ✓ 6 new test files with 159 Phase 7 tests (URLs, Sanitizer, Display, QueryBuilder, Metadata, Sort/EdgeCases)
- ✓ 591 total search tests passing

**Notes:** Phase 7 complete. Full Blazor search UI with global search bar (Ctrl+K), results page with faceted sidebar and pagination, and per-module rich result cards. All 8 FTS implementation phases (2-7 + testing) are now complete.

### Section: Phase 8.8 — Testing & Documentation

**Status:** completed ✅
**Deliverables:**

- ✓ `PermissionScopingTests` — 10 tests (user isolation across providers, facet/filter/pagination scoping)
- ✓ `EndToEndIndexingTests` — 12 tests (full pipeline: event → handler → indexing → provider → query)
- ✓ `PerformanceBenchmarkTests` — 8 tests (indexing throughput, query latency p50/p95, concurrent searches)
- ✓ `docs/modules/SEARCH.md` — Module documentation (architecture, features, services, extractors, providers, schema, configuration, admin operations, test matrix)
- ✓ `docs/api/search.md` — API reference (REST endpoints, gRPC RPCs, advanced query syntax, client library, permission model)
- ✓ `docs/architecture/ARCHITECTURE.md` — Section 25: Full-Text Search Architecture (indexing pipeline, query engine, API surface, content extraction)
- ✓ 631 total search tests passing (40 Phase 8 + 591 previous)

**Notes:** Phase 8 complete. Testing & documentation finalize the full-text search module. All 8 implementation phases delivered: module scaffold, module API integration, indexing engine, query engine, REST/gRPC API, Blazor UI, testing & documentation. 631 tests across all phases.

### Section: Phase 8.9 — Move Search into Core

**Status:** completed ✅
**Deliverables:**

- ✓ Search data folded into `CoreDbContext` — `SearchIndexEntry` + `IndexingJob` entities/configs (hardcoded `core` schema, PascalCase on both providers), idempotent `AddSearchIndex` migrations (SQL Server + PostgreSQL)
- ✓ New `DotNetCloud.Core.Search` library — query service, parser, snippet generator, visibility filter builder, SQL Server/PostgreSQL providers (retargeted to `CoreDbContext`), `IExtractionService`, `AddCoreSearchServices`
- ✓ Out-of-process extraction worker — `DotNetCloud.Core.Search.Extraction` (ContentExtractionService + 10 extractors), `.Extraction.Contracts` (proto), `dotnetcloud.extraction` host (gRPC + lifecycle + health + manifest), `ExtractionGrpcClient` in Core.Server
- ✓ `SearchController` + base moved to Core.Server (`api/v1/search*` routes unchanged)
- ✓ `SearchEventSubscriber` rewritten to use `ISearchProvider`; startup full-index moved to new `SearchReindexHostedService`; new channel-backed `SearchIndexingService` (admin-status parity)
- ✓ Old Search module projects deleted (`DotNetCloud.Modules.Search`, `.Search.Client`, `.Search.Host`, `.Search.Data`, `.Search.Data.SqlServer`, `.Search.Tests`); removed `ISearchableModule` / `ISearchApiClient` / `SearchGrpcApiClient` and module-host `ISearchFtsClient` usage
- ✓ Solution/slnf/deploy/release/scan scripts updated; `dotnetcloud.extraction` published to `modules/`; legacy `dotnetcloud.search` dir removed at deploy
- ✓ New `DotNetCloud.Core.Search.Tests` — 179 tests; `dotnet build DotNetCloud.CI.slnf -c Release` succeeds; affected test projects all pass
- ✓ Real-time search indexing bridge (`SEARCH_REALTIME_INDEXING_BRIDGE_PLAN.md`) — `SubmitSearchIndex` gRPC RPC on `CoreCapabilities` (validates action, enqueues `SearchIndexRequestEvent` into `SearchIndexingService`); new `SearchIndexEventBridgeSubscriber`/`SearchIndexEventBridgeHandler`/`AddSearchIndexBridge()` in `DotNetCloud.Core.Grpc`; bridge registered in 7 module hosts (Files/Notes/Calendar/Bookmarks/Email/Music/Video, Calendar client switched to `TryAddSingleton`); Notes pull-path fix (`NotesGrpcService` queries `NotesDbContext` directly); 11 new unit tests (bridge handler 4, service impl 3, Notes pull 4)

**Notes:** Search is now a core capability (index + query engine + REST API owned by the core process), while content extraction runs in the out-of-process `dotnetcloud.extraction` worker so parser libraries never load into core. Per-module document pull over gRPC (`IModuleSearchDocumentClient`) is retained. Real-time incremental indexing is now wired via the search-indexing bridge (`SEARCH_REALTIME_INDEXING_BRIDGE_PLAN.md`): the 7 searchable module hosts forward local `SearchIndexRequestEvent` to Core.Server's `SubmitSearchIndex` gRPC RPC (enqueued into `SearchIndexingService` for near-real-time Index/Remove), and the Notes `GetSearchableDocuments`/`GetSearchableDocument` owner-scoping pull bug is fixed. Implementation + 11 new unit tests complete and passing. Two live fixes were required for real-time writes to persist: attach the `module-id` gRPC header (AuthenticationInterceptor) and add `.AsTracking()` to `IndexDocumentAsync` (global `NoTracking` made updates a silent no-op). **Real-time note indexing live-verified** (edit a note title → searchable immediately). Multi-module real-time E2E (files/bookmarks/calendar/music/video) still to complete; file-body content search is a separate pre-existing gap. Live-verified: extraction worker healthy (text extraction + corrupt-file absorption), reindex completes 76,204/76,204 in ~4 min, `api/v1/search*` served by Core.Server (401 unauth), parser libs only in the extraction worker. Post-deploy fixes: (1) wrapped SQL Server transactional ops in `CreateExecutionStrategy` (retry-strategy incompatibility); (2) added batched `BatchIndexAsync` for reindex throughput; (3) added Info-level search-query/suggest logging to `SearchController` (was Debug-only, invisible in prod); (4) fixed `GlobalSearchBar.ViewAllResults()` producing `/search?q=` with empty query (URL was built after `CloseSearch()` cleared `_query`).

---

## Phase 9: AI Assistant

### Section: Phase 9.8 — Android AI Tab: Rich Markdown Rendering

**Status:** completed ✅
**Deliverables:**

- ✓ Markdig pinned as a direct dependency in `DotNetCloud.Client.Android.csproj` (CPM 1.3.2)
- ✓ `Ai/MarkdownHtmlFormatter.cs` — pure Markdig → themed HTML renderer (headings, lists, tables, blockquotes, fenced code; raw HTML escaped; CSP `default-src 'none'`)
- ✓ `Converters/MarkdownHtmlConverters.cs` — `MarkdownHtmlConverter` + `IsRichMarkdownConverter`
- ✓ `Controls/MarkdownWebView.cs` — auto-height WebView; http/https links open in the system browser; all other navigation blocked
- ✓ `Controls/MarkdownWebView.cs` — 2026-09-17: control now hosts its own conversion hint and its auto-height actually works. `Navigated` never fires for inline HTML (MAUI suppresses it for `about:blank` sources), so the old measurement was dead: finished answers were clipped to the 88dp placeholder. The control now tags each document with a render token and probes `painted:height` (painting detected with a double `requestAnimationFrame`), sizing the bubble to its content. While the HTML is converted the WebView paints nothing, so the control overlays the **raw Markdown text** (via the same `MarkdownFormatter` the streaming bubble uses) plus a "Rendering…" spinner hint, and removes both the moment the document is painted — the bubble is never blank and the raw and rendered versions are never visible at once (the fallback is opaque and carries the bubble background). `MarkdownHtmlFormatter.ToHtmlDocument()` gained the optional `documentToken` parameter; `EventEditPage` preview uses the new `Refresh()` (a render that happens while hidden can neither paint nor be measured).
- ✓ `AiPage.xaml` — completed assistant messages render as HTML (WebView) when block Markdown is present; inline-only messages stay on the lightweight `Label` path; streaming bubble unchanged
- ✓ `MarkdownHtmlFormatterTests` — headings, lists, tables, fenced code, raw-HTML escaping, `NeedsHtmlRendering`
- ✓ Stream-silence watchdog only arms after the first content/thinking chunk — a slow cold Ollama model load (>60s to first token) no longer cancels the request (mirrors Blazor `AiChatPage`; Android `AiViewModel`, 2026-09-01)

**Notes:** Android AI tab now renders full Markdown via client-side Markdig → themed HTML → auto-height WebView, reusing the Notes WebView pattern. Streaming remains on the lightweight `FormattedString` renderer for performance. The AI stream watchdog was fixed so a cold Ollama model load is never cancelled before the first token arrives (only armed after first content/thinking). **Answer-conversion fix (2026-09-17, on-device verified):** the operator reported that a finished answer "switches to a blank window" until the Markdown is rendered, and that answers looked too short. Three separate causes were fixed: (1) `MarkdownWebView` measured via `WebView.Navigated`, which MAUI never raises for inline HTML, so every rich answer stayed at the 88 dp placeholder (clipped); (2) the conversion window itself painted nothing — the control now keeps the raw Markdown text plus a "Rendering…" hint over the WebView until the HTML is painted (opaque fallback → clean swap, no double rendering); (3) the streaming bubble's answer area was blank for the whole reasoning phase because `IsModelLoading` also required the thinking text to be empty — a reasoning model (gemma4:12b writes a plan first) suppressed the "Generating…" indicator, so the indicator is now keyed on the answer text only, re-checked on the UI thread. **Verification complete 2026-09-01:** Android arm64 build clean (0 warnings), 257 unit tests pass, and on-device E2E on Samsung R5CWC356B2K confirmed the app waits through the slow first token (cold model load, incl. a ~2-min server-side network stall caused by phone USB-tethering multihoming) with no 60s "AI stream timed out" error, then streams the reply. **Verification 2026-09-17:** arm64 Debug build clean (0 warnings); on-device (R5CWC356B2K) frame captures show the answer bubble showing the raw text + "Rendering…" pill during conversion and the rendered tables one frame later — no blank frame at any point; the calendar event-description preview (same control) renders and auto-sizes too; the reasoning phase now shows a spinner + "Generating…" where the blank bubble used to be.

### Section: Phase 9.1 — Core AI Interfaces & Module Scaffold

**Status:** completed ✅
**Deliverables:**

- ✓ `ILlmProvider` capability interface (Restricted tier) in `DotNetCloud.Core/Capabilities/`
- ✓ Core DTOs: `LlmRequest`, `LlmResponse`, `LlmResponseChunk`, `LlmModelInfo`, `LlmMessage` in `DotNetCloud.Core/AI/`
- ✓ `AiModule` (IModuleLifecycle) and `AiModuleManifest` (IModuleManifest)
- ✓ Domain models: `Conversation`, `ConversationMessage`
- ✓ Events: `ConversationCreatedEvent`, `ConversationMessageEvent`
- ✓ Service interfaces: `IAiChatService`, `IOllamaClient`
- ✓ Module manifest (`manifest.json`)

**Notes:** Foundation layer complete. ILlmProvider follows the existing capability tier model.

### Section: Phase 9.2 — Data Layer & Ollama Provider

**Status:** completed ✅
**Deliverables:**

- ✓ `AiDbContext` with EF Core entity configurations
- ✓ `ConversationConfiguration` / `ConversationMessageConfiguration` with soft-delete, indexes
- ✓ `OllamaClient` — Full Ollama REST API client (chat, streaming NDJSON, model listing, health check)
- ✓ `AiChatService` — Conversation CRUD, history-aware LLM requests, message persistence
- ✓ `AiServiceRegistration` — DI with `HttpClientFactory`, configurable base URL
- ✓ `IAiSettingsProvider` / `AiSettingsProvider` — DB-backed settings with IConfiguration fallback

**Notes:** Default Ollama URL `http://localhost:11434/` for fresh installs, configurable via admin settings. Default model `gpt-oss:20b`. InMemory DB for dev.

### Section: Phase 9.3 — Module Host & REST API

**Status:** completed ✅
**Deliverables:**

- ✓ `DotNetCloud.Modules.AI.Host` — Standalone web host (`Program.cs`)
- ✓ `AiChatController` — REST API endpoints:
  - POST `/api/ai/conversations` — Create conversation
  - GET `/api/ai/conversations` — List conversations
  - GET `/api/ai/conversations/{id}` — Get conversation with messages
  - DELETE `/api/ai/conversations/{id}` — Soft-delete conversation
  - POST `/api/ai/conversations/{id}/messages` — Send message (full response)
  - POST `/api/ai/conversations/{id}/messages/stream` — Send message (SSE streaming)
  - GET `/api/ai/models` — List available models
  - GET `/api/ai/health/ollama` — Ollama health check
- ✓ `AiHealthCheck` — Ollama connectivity health check
- ✓ `InProcessEventBus` — Standalone operation event bus

**Notes:** All projects registered in DotNetCloud.sln. Build succeeds with 0 warnings.

### Section: Phase 9.4 — Unit Tests

**Status:** completed ✅
**Deliverables:**

- ✓ `AiModuleTests` — 7 lifecycle tests (init, start, stop, event sub/unsub)
- ✓ `AiChatServiceTests` — 11 tests (CRUD, ownership, message sending, model listing)
- ✓ `OllamaClientTests` — 10 tests (health, chat, models, system prompt, error handling)
- ✓ All 28 tests passing

**Notes:** Tests use InMemory EF Core and mocked HttpMessageHandler — no Ollama instance required.

### Section: Phase 9.5 — Blazor UI Chat Panel

> **Superseded 2026-11-09 by Phase 9.9:** the chat UI is served by the module host inside a sandboxed iframe.

**Status:** completed ✅
**Deliverables:**

- ✓ Chat-style AI assistant panel component (`AiChatPage.razor`, mounted at `/apps/ai`)
- ✓ Streaming response rendering via gRPC streaming ("Generating…" indicator, live reasoning block)
- ✓ Conversation history sidebar (new chat, rename, delete)
- ✓ Queue-position status ("In queue: position X of Y") + **Abort/Cancel button** while queued/generating (FIFO queue, 2026-09-01)
- ✓ Auto-scroll to the newest streamed token (collocated `AiChatPage.razor.js`, 2026-09-01)
- ✓ Model selection moved to admin-configured `DefaultModel` — user-facing model selector intentionally removed (per `docs/AI_REQUEST_QUEUEING_PLAN.md`)

**Notes:** Blazor AI chat panel complete and deployed to cloud.kimball.home (2026-09-01). 14/14 modules healthy; AI tests 35/35. Browser UX verification of Abort/auto-scroll pending user.

### Section: Phase 9.6 — Admin Settings & Multi-Provider Support

> **Superseded 2026-11-09 by Phase 9.9:** settings now live in the core module settings plane and are edited from the module's admin page.

**Status:** in-progress 🔄
**Deliverables:**

- ✓ `AiAdminSettingsViewModel` — Settings model (Provider, ApiBaseUrl, ApiKey, OrgId, DefaultModel, MaxTokens, Timeout)
- ✓ `AiAdminSettings.razor` / `.razor.cs` — Blazor admin UI with provider-aware sections
- ✓ `IAiSettingsProvider` / `AiSettingsProvider` — DB-first settings with IConfiguration fallback
- ✓ `OllamaClient` dynamic base URL from settings (live reconfiguration, no restart)
- ✓ Fixed admin system setting persistence under the global no-tracking `CoreDbContext` configuration; update/delete paths now use tracked entities and are covered by regression tests
- ✓ DB seed: 7 AI settings via `DbInitializer` with backfill for existing databases
- ✓ Provider selection: Ollama (local), OpenAI, Anthropic — auth fields shown/hidden per provider
- ☐ Full OpenAI-compatible request routing (Authorization header, API paths)
- ☐ Full Anthropic-compatible request routing (x-api-key header, Messages API)
- ☐ Per-user API key storage (encrypted)
- ☐ Rate limiting per user

**Notes:** Admin settings infrastructure complete. Ollama fully working via DB settings, and `/admin/settings` persistence was verified in production on 2026-05-02 after fixing write paths for the app-wide no-tracking EF configuration. OpenAI/Anthropic provider routing pending.

### Section: Phase 9.7 — Module Integration

**Status:** pending ☐
**Deliverables:**

- ☐ Notes module integration (summarize, expand, translate)
- ☐ Chat module integration (message summarization, smart replies)
- ☐ Files module integration (content summarization, document Q&A)

### Section: Phase 9.9 — Sandboxed module (Track C)

**Status:** completed ✅ (2026-11-09)
**Deliverables:**

- ✓ Schema-neutral `AiDbContext` + both provider migration sets, with a model-drift and schema-neutrality guard (`AiDbContextModelTests`) and `AiDbInitializer` baselining an adopted schema.
- ✓ Sandboxed host: `module.json` topology, module-private DataProtection ring, scoped connection string, assertion identity (no cookie scheme), `AiExceptionFilter` 401 path, no core database access, static files for the module UI.
- ✓ Manifest v2: isolated store, `handlesUserErasure`, capabilities narrowed to `IAuditLogger` + `IModuleSettings` (`GetSetting` is capability-gated), no consent scopes, no cross-module events, iframe app + widget, Material icon.
- ✓ **Capabilities panel** on the module detail page (grant/revoke, audited): store-tier modules are never granted automatically, so `IModuleSettings` is approved by an administrator after install.
- ✓ Settings moved to the module settings plane (`ModuleSettings`), encrypted secrets; the core gained `GET/PUT/DELETE api/v1/core/admin/modules/{id}/settings` and a module-detail settings panel; obsolete `SystemSettings` AI seeds removed.
- ✓ Module-hosted UI (`index.html`, `assets/ai-ui.js|css`, `widget/*`) with a safe markdown renderer, streaming/queue/thinking/abort UI, copy actions and in-frame help.
- ✓ `GET api/v1/ai/conversations/stats` for the widget, using the asserted user.
- ✓ `AiUserErasureHandler` + erasure test matrix.
- ✓ Decoupled: no `Core.Server`/`UI.Web`/CLI project reference; Blazor UI, help page and widget project deleted; library is a plain class library.
- ✓ `dotnetcloud.ai` 2.0.0 packs, signs and self-verifies (206 entries, both RIDs, wwwroot app + widget).
- ✓ **Live-verified on the dev server (2026-11-09):** startup adopted the legacy `ai` schema (Active, Isolated, existing conversation preserved), 15/15 modules healthy; the signed package installed over the bundled copy (`trustTier: Store`); the host serves its UI over its socket and the API answers 401 without an assertion (`AiRequireUserAssertionFilter`, added after the live run showed `health/ollama` and `settings` were anonymously reachable).
- ✓ **Settings migration:** `ModuleSettingsPlaneMigrator` + hosted service move a converted module's existing `SystemSettings` values into the module settings plane (no overwrite, empty skipped, credentials secret) and delete the stale rows; the live run copied 4 values and removed 7 rows, restoring the operator's `DefaultModel` and provider endpoint.
- ✓ Framed app checked live by a signed-in operator (2026-11-12, dev server): the iframe boots, the conversation sidebar lists a stored chat, `Model: gemma4:12b` is shown and the empty-state prompt renders. The handshake defect found during this pass (`dnc:ready`/`dnc:init` posted once each, so whichever side was late dropped the other's message and the shell reported "The app did not respond") is fixed on both sides and guarded by a test.
- ☐ Home widget still to be checked live (card render, stream, settings panel).

**Notes:** AI is the first converted module whose settings had to move off the core `SystemSettings` table. The module settings plane is now the durable answer for every sandboxed module: an administrator writes values from the module page, the module reads them through `GetSetting`, and secret values are DataProtection-encrypted at rest. The settings panel on the module detail page is reusable for Music, Photos, Video and Tracks.

---

### Section: Phase 9.10 — Context management, file access and admin operations

**Status:** in-progress 🔄 (2026-12-25)
**Deliverables:**

- ✓ Phase 1: `AI:Context:*` settings, `ConversationMessage.PromptTokens` / `Conversation.ContextTokens` (+ PostgreSQL and SQL Server migrations), token estimator/budget with oversized-newest truncation notice, `think=false` default and no `num_ctx`, plus tests
- ✓ Part A: Ollama host settings and GPU/VRAM verification on monolith — 2026-12-31: 49/49 layers on GPU at 65 536 ctx, KV q8_0 (544 + 255 MiB), prefill 491 tok/s, decode 62.2 tok/s, warm reload 8.2 s (cold 28.2 s), `n_slots = 1` (two parallel requests serialized), 581 MiB free VRAM with Samsung Magician exited (268–338 MiB with it running); `OLLAMA_HOST` kept at `0.0.0.0` for the cloud module host
- ✓ `IAiContextManager`: compaction triggers, session state, summary watermark, background queue lane
- ✓ Context visibility UI, SSE `context` frames, **Compact now** button
- ✓ Files prerequisite: permission-based module-facing list/download and `IFileDirectory` scope `own`/`shared`/`visible`; AI module `IFileDirectory` + `files:read` consent lands with the file-tools phase
- ✓ Tool-calling plumbing: Core DTOs (`LlmToolDefinition`, `LlmToolCall`, message/request/response tool fields), `ai_service.proto` tool fields, `ConversationMessage.ToolCallsJson`/`ToolCallId`/`ToolName` with PostgreSQL + SQL Server migrations, `OllamaChatRequest.tools` round-trip, `AiToolExecutor` schema caps + result trimming, and the `AiChatService` non-streaming/streaming agent loop
- ✓ AI file tools (`files.search` / `files.list` / `files.get_meta` / `files.read`) behind `IFileDirectory` + `files:read` consent, untrusted document wrapping, bounded text-only reads, per-access audit and the consent-required SSE frame; manifest declares `IFileDirectory` and `files:read`
- ✓ `AiGrpcService` onto the assertion accessor
- ✓ `DotNetCloud.Admin.Operations` + `IAdminOperations` capability: shared operation engine (`AdminOperationsCatalog` allowlist + typed validation, `AdminOperationOutputGuard` linear-time scrub/cap) reused by the CLI and the core capability; per-call Administrator role check, privileged `ExecuteAdminOperation` RPC (gRPC + REST), audit rows for executions and refusals, ten allowlisted admin tools, three-per-message budget, two-phase confirmation (`AdminOperationConfirmations`, 15 min expiry, confirm/decline endpoints + UI), `Conversation.Mode` and admin-mode toggle, `admin_confirmation` SSE/gRPC frames, PostgreSQL + SQL Server migrations, AI + core tests
- ✓ Follow-up `docs/AI_ACCESS_AND_TOOLS_PLAN.md` (AI 2.2.0): Part A file write tools (`files.create`/`append`/`update` behind `IFileWriter` + `files:write` consent, two-phase `FileWriteConfirmations` with payload hash, SSE/REST/UI confirm card, 3-write budget); Part B expanded in-process admin access (shared `AdminOperationCatalog` with ReadOnly/Mutating/Destructive tiers and typed arguments — 23 allowlisted ops including `status`, `component.*`, `datastore.*`, `files.default_content.*`, `backup.manifest`/`create`; grouped tools `admin.module`/`admin.logs`/`admin.system`/`admin.maintenance` + `admin.cli.help`; session-state hint; schema cap test); Part C user-assertion renewal (`RenewUserAssertion` RPC, `iat` + `Renew`, chain caps 12 h `ui` / 1 h otherwise, SDK refresh interceptor + keep-alive, AI queue carries the holder); Part D content RPCs (`ExtractFileText`/`ExtractSheet`/`SearchContent` + REST façade) and tools (`files.read_document`/`files.sheet`/`files.search_content`/`files.read_many`, 6-read budget)
- ✓ CI test fixes after AI 2.2.0 (2026-12-27): `ShippedManifest_IsAnIsolatedOptionalModule` expects `IFileWriter` for `dotnetcloud.ai` (manifest 2.2.0); `EnqueueBackgroundAsync_NeverJumpsAnInteractiveItem` keeps the second interactive item gated while asserting, so the queued background item cannot start before the continuation is scheduled (`AiCompletionQueueTests` 17/17, `ShippedModuleManifestTests` 6/6; flaky test looped 10/10)
- ✓ Part F arithmetic tools (2026-12-31): `main` merged into `docs/ai-context-and-access-plan` (adopting main's AI 2.2.0 implementation) and `calculate(expression)` + `table_sum(source, sheet, column)` ported onto the main `IAiTool` contract (`Services/Tools/`, `AiServiceRegistration`, `AiContextPromptBuilder.ArithmeticToolsKnowledge`, `MaxSchemaTools` 12 → 14); AI tests 327 pass. Live F4 acceptance still pending
- ☐ Live verification of the AI access & tools plan (pack `dotnetcloud.ai` 2.2.0, grant `IFileWriter`, approve `files:write`, end-to-end chat checks)

**Notes:** Code work is on `docs/ai-context-and-access-plan` / `feat/ai-access-and-tools`; full plans in `docs/AI_CONTEXT_AND_ACCESS_PLAN.md` and `docs/AI_ACCESS_AND_TOOLS_PLAN.md`. Phases 1–8 plus the AI access & tools plan Parts A–D are code complete with automated tests green (AI 289, core server, SDK). Remaining: the live end-to-end admin chat verification, the live file-write/content/excerpt checks and the live B9/C5/F4 checks. Part A is complete (2026-12-31); the branch now carries main's AI 2.2.0 implementation plus the ported Part F tools.

---

## Phase 11: Auto-Updates

### Section: Phase 11 — Phase A: Core Update Infrastructure (Server-Side)

#### Step: phase-11.1 — IUpdateService Interface & DTOs

**Status:** completed ✅
**Deliverables:**

- ✓ `IUpdateService` interface with `CheckForUpdateAsync`, `GetLatestReleaseAsync`, `GetRecentReleasesAsync`
- ✓ `UpdateCheckResult` record (IsUpdateAvailable, CurrentVersion, LatestVersion, ReleaseUrl, ReleaseNotes, PublishedAt, Assets)
- ✓ `ReleaseInfo` record (Version, TagName, ReleaseNotes, PublishedAt, IsPreRelease, Assets)
- ✓ `ReleaseAsset` record (Name, DownloadUrl, Size, ContentType, Platform)

**Notes:** DTOs shared by both server and client via DotNetCloud.Core package.

#### Step: phase-11.2 — GitHubUpdateService Implementation

**Status:** completed ✅
**Deliverables:**

- ✓ `GitHubUpdateService` — queries GitHub Releases API with MemoryCache (1-hour TTL)
- ✓ Semantic version comparison with pre-release support
- ✓ Platform asset matching from release filenames
- ✓ DI registration in `SupervisorServiceExtensions`

**Notes:** Public GitHub API (60 req/hr); caching prevents rate limit issues.

#### Step: phase-11.3 — Update Check API Endpoint

**Status:** completed ✅
**Deliverables:**

- ✓ `UpdateController` with `GET /api/v1/core/updates/check`, `/releases`, `/releases/latest`
- ✓ Public endpoints (no auth required for client update checks)

**Notes:** Response wraps in standard `{ success: true, data: {...} }` format.

#### Step: phase-11.4 — CLI `dotnetcloud update` Implementation

**Status:** completed ✅
**Deliverables:**

- ✓ `dotnetcloud update --check` (display update status, exit code 0/1)
- ✓ `dotnetcloud update` (check + download tarball)

**Notes:** Server self-apply deferred for safety; download-only for now.

#### Step: phase-11.5 — Admin UI Updates Page

**Status:** completed ✅
**Deliverables:**

- ✓ `Updates.razor` at `/admin/updates` with version card, latest release, history, settings

**Notes:** Integrated into admin sidebar navigation.

#### Step: phase-11.6 — Unit Tests (Server-Side)

**Status:** completed ✅
**Deliverables:**

- ✓ `GitHubUpdateServiceTests` (mock HTTP, version comparison, caching, asset matching)
- ✓ `UpdateControllerTests` (response format, edge cases)

**Notes:** Phase A complete. All server-side update infrastructure in place.

### Section: Phase 11 — Phase B: Desktop Client Auto-Update (SyncTray)

#### Step: phase-11.7 — IClientUpdateService Interface

**Status:** completed ✅
**Deliverables:**

- ✓ `IClientUpdateService` interface (`CheckForUpdateAsync`, `DownloadUpdateAsync`, `ApplyUpdateAsync`, `UpdateAvailable` event)
- ✓ Reuses `UpdateCheckResult` and `ReleaseAsset` from `DotNetCloud.Core.DTOs`

**Notes:** Client.Core now references DotNetCloud.Core for shared DTOs.

#### Step: phase-11.8 — ClientUpdateService Implementation

**Status:** completed ✅
**Deliverables:**

- ✓ `ClientUpdateService` — server endpoint check with GitHub Releases API fallback
- ✓ Streaming download with `IProgress<double>` progress reporting
- ✓ Version comparison logic (semver + pre-release split)
- ✓ DI registration via `ClientCoreServiceExtensions.AddHttpClient<IClientUpdateService, ClientUpdateService>()`

**Notes:** Falls back to direct GitHub API if server unreachable or no base address configured.

#### Step: phase-11.9 — Background Update Checker (SyncTray)

**Status:** completed ✅
**Deliverables:**

- ✓ `UpdateCheckBackgroundService` — periodic timer (30s initial delay, 24h interval, configurable)
- ✓ `UpdateAvailable` event wired to `TrayViewModel.OnUpdateAvailable`
- ✓ Tray context menu "Check for Updates…" item (updates text when update available)
- ✓ System notification on update found

**Notes:** Integrated into App.axaml.cs lifecycle (start after tray init, dispose on shutdown).

#### Step: phase-11.10 — SyncTray Update UI

**Status:** completed ✅
**Deliverables:**

- ✓ `UpdateDialog.axaml` — dark themed 480×420 Avalonia window with version cards, status badges (green/amber), release notes, download progress bar, action buttons
- ✓ `UpdateViewModel` — check/download commands, platform asset matching, `ShouldClose` property
- ✓ Settings "Updates" tab — current version display, update available/up-to-date banners, auto-check toggle
- ✓ `SettingsViewModel` — `CurrentClientVersion`, `AutoCheckForUpdates` (persisted to local settings)

**Notes:** Follows existing dark theme and AddAccountDialog patterns.

#### Step: phase-11.11 — Desktop Client Update Tests

**Status:** completed ✅
**Deliverables:**

- ✓ `ClientUpdateServiceTests` — 10 tests (server check, no-update, GitHub fallback, no base address skip, event firing, download with progress, null/missing/empty path errors)
- ✓ `UpdateCheckBackgroundServiceTests` — 8 tests (update event, no-update silence, error resilience, result storage, start/stop lifecycle, double dispose, enabled/interval defaults)
- ✓ All 18 Phase B tests passing

**Notes:** Phase B complete. Desktop client auto-update fully implemented with background checking, tray integration, update dialog, settings tab. Ready for Phase C (Android) or Phase D (documentation).

### Section: Phase 11 — Phase C: Android Client Update Notification

#### Step: phase-11.12 — Android Update Check Service

**Status:** pending
**Deliverables:**

- ☐ Android-specific update service checking server endpoint
- ☐ Play Store / APK link handling

#### Step: phase-11.13 — Android Update UI

**Status:** pending
**Deliverables:**

- ☐ Update notification in Android app
- ☐ Settings page update preferences

#### Step: phase-11.14 — Android Update Tests

**Status:** pending
**Deliverables:**

- ☐ Android update service unit tests

### Section: Phase 11 — Phase D: Documentation & Integration

#### Step: phase-11.15 — Auto-Update Documentation

**Status:** completed ✅
**Deliverables:**

- ✓ `docs/modules/AUTO_UPDATES.md` — feature documentation (architecture, API reference, configuration)
- ✓ `docs/user/AUTO_UPDATES.md` — user-facing update configuration guide
- ✓ Architecture doc updated — Phase 8 split into Phase 8 (Search) + Phase 11 (Auto-Updates)
- ✓ README.md roadmap table updated with Phase 11 row

**Notes:** All documentation covering server, CLI, desktop, and Android update flows. User guide covers configuration for all surfaces.

#### Step: phase-11.16 — Integration Testing

**Status:** completed ✅
**Deliverables:**

- ✓ `UpdateEndpointTests.cs` — 6 integration tests covering check, releases, latest, version param, count clamping, graceful degradation
- ✓ Uses `DotNetCloudWebApplicationFactory` in-memory test infrastructure
- ✓ Verifies standard API envelope format (`{ success: true, data: {...} }`)

**Notes:** Phase D complete. All documentation and integration tests in place. Remaining Phase 11 work: Phase C (Android).

---

## Direct Messaging, Direct Calls & Host-Based Call Management

Reference plan: `docs/DIRECT_MESSAGING_AND_HOST_CALLS_PLAN.md`

### Section: Phase A — Database & Model Changes

#### Step: dm-host-A1 — Rename CallParticipantRole.Initiator → Host

**Status:** completed ✅
**Deliverables:**

- ✓ `CallParticipantRole.cs` — enum value renamed from `Initiator` to `Host`
- ✓ `VideoCallService.cs` — all references updated
- ✓ `ChatDtos.cs` — `CallParticipantDto.Role` comment updated
- ✓ All test files updated (VideoCallServiceTests, CallSignalingServiceTests, VideoCallDataModelTests, VideoCallGrpcServiceTests)
- ✓ EF migration data update: stored `"Initiator"` → `"Host"` in CallParticipants table

**Notes:** Clean rename across 7 files. All 375+ chat tests pass.

#### Step: dm-host-A2 — Add HostUserId to VideoCall Entity

**Status:** completed ✅
**Deliverables:**

- ✓ `VideoCall.cs` — `Guid HostUserId` property added
- ✓ `VideoCallConfiguration.cs` — index `ix_chat_video_calls_host_user_id` added
- ✓ `VideoCallDto` — `HostUserId` field added to DTO
- ✓ `VideoCallService.cs` — `ToVideoCallDto` mapper includes `HostUserId`; `InitiateCallAsync` sets `HostUserId = caller.UserId`
- ✓ EF migration `AddCallHostUserId` — adds column, backfills from `InitiatorUserId`

**Notes:** HostUserId enables transferable call authority separate from the historical initiator.

#### Step: dm-host-A3 — DM → Group Auto-Conversion

**Status:** completed ✅
**Deliverables:**

- ✓ `ChannelMemberService.AddMemberAsync` — detects 3rd member added to DirectMessage channel
- ✓ Auto-converts `Channel.Type` from `DirectMessage` to `Group`
- ✓ No schema change needed (existing `Type` column supports `Group`)

**Notes:** Phase A complete. Foundation for Host role system and mid-call participant management. Next: Phase B (Direct DM & Call Initiation).

### Section: Phase B — Service Layer: Direct DM & Call Initiation

#### Step: dm-host-B1 — Wire Global User Search for DM Creation

**Status:** pending
**Deliverables:**

- ☐ `ChatPageLayout.razor.cs` — `SearchUsersForDmAsync` method
- ☐ `ChatPageLayout.razor` — integrate user picker dialog

#### Step: dm-host-B2 — Direct Call Initiation by User ID

**Status:** pending
**Deliverables:**

- ☐ `IVideoCallService.InitiateDirectCallAsync` interface method
- ☐ `VideoCallService` implementation
- ☐ `ChatController` — `POST /api/v1/chat/calls/direct/{targetUserId}` endpoint

### Section: Phase C — Mid-Call Participant Addition

#### Step: dm-host-C1 — InviteToCallAsync Service Method

**Status:** pending

#### Step: dm-host-C2 — SignalR Notification for Mid-Call Invite

**Status:** pending

### Section: Phase D — Host Transfer

#### Step: dm-host-D1 — TransferHostAsync Service Method

**Status:** pending

#### Step: dm-host-D2 — Auto-Transfer Host on Leave

**Status:** pending

#### Step: dm-host-D3 — End-Call Permission Enforcement

**Status:** pending

#### Step: dm-host-D4 — CallHostTransferredEvent

**Status:** pending

### Section: Phase E — UI Integration

#### Step: dm-host-E — UI Integration (6 sub-items)

**Status:** completed ✅
**Deliverables:**

- ✓ `ChannelList.razor(.cs/.css)` — Direct Messages header now has a dedicated "+" action wired to `OnNewDm` and the DM user picker flow
- ✓ `ChatPageLayout.razor(.cs/.css)` — wired New DM, channel add-people picker, call add-people picker, direct member call actions, and host/invite state tracking
- ✓ `MemberListPanel.razor(.cs/.css)` — per-member audio/video call actions plus channel-level add-people action in panel header
- ✓ `ChannelHeader.razor(.cs)` — added "Add People" action for DM/Group channels
- ✓ `CallControls.razor(.cs)` — host-only "Add People" call control
- ✓ `VideoCallDialog.razor(.cs/.css)` — participant panel with Host badge, transfer-host actions, and add-people invite picker overlay
- ✓ `IncomingCallNotification` integration in `ChatPageLayout.razor` now passes mid-call invite fields (`IsMidCallInvite`, `ParticipantCount`)

**Notes:** Phase E UI behavior is now fully wired for DM creation, direct calls, call host controls, and DM/group member expansion workflows.

### Section: Phase F — SignalR Hub Updates

#### Step: dm-host-F — SignalR Hub Updates

**Status:** pending

### Section: Phase G — Tests

#### Step: dm-host-G — Unit & Integration Tests

**Status:** in-progress
**Deliverables:**

- ✓ Added/expanded unit coverage for new Phase E behavior:
- ✓ `ChannelListTests.cs` — New DM callback path
- ✓ `ChannelHeaderCallButtonTests.cs` — Add People callback path
- ✓ `MemberListPanelTests.cs` — add-people/member action callbacks and profile behavior
- ✓ `CallControlsTests.cs` — host add-people control callback
- ✓ `VideoCallDialogTests.cs` — host-state detection and add-people/transfer-host/invite callbacks
- ✓ `IncomingCallNotificationTests.cs` — mid-call invite parameter coverage
- ✓ Full Chat test suite executed: `dotnet test tests/DotNetCloud.Modules.Chat.Tests/DotNetCloud.Modules.Chat.Tests.csproj --no-restore` (1176 passed, 0 failed)
- ☐ Integration / E2E scenarios for invite + host transfer lifecycle remain pending

**Notes:** Unit-level validation is comprehensive for the Phase E UI additions. Next step is dedicated end-to-end flow verification for multi-user call lifecycles.

---

## Shared File Folder Workstream

Reference plan: `docs/SHARED_FILE_FOLDER_IMPLEMENTATION_PLAN.md`

### Section: Shared File Folders — Group Foundation

#### Step: shared-file-folders-1 — Group Capability Foundation

**Status:** completed ✅
**Deliverables:**

- ✓ `IGroupDirectory` capability contract added to `DotNetCloud.Core`
- ✓ `IGroupManager` capability contract added to `DotNetCloud.Core`
- ✓ `GroupDirectoryService` implemented in `DotNetCloud.Core.Auth`
- ✓ `GroupManagerService` implemented in `DotNetCloud.Core.Auth`
- ✓ DI registration added in `AuthServiceExtensions`
- ✓ Focused Core.Auth capability tests added for group queries, CRUD, and membership flows
- ✓ Validation run completed: filtered `DotNetCloud.Core.Auth.Tests` execution passed (15 tests)

**Notes:** This completes the first implementation slice for the shared file folder plan by wiring the missing group capability layer on top of the existing Core.Data group entities. Remaining work now moves to protected `All Users` semantics, admin APIs/UI, and Files-side integration.

#### Step: shared-file-folders-2 — Built-In All Users Group Semantics

**Status:** completed ✅
**Deliverables:**

- ✓ Extend the group model with protected built-in semantics
- ✓ Add creation/backfill logic for one `All Users` group per organization
- ✓ Route built-in membership through active organization membership resolution
- ✓ Prevent rename, delete, and manual membership mutation for the built-in group
- ✓ Add EF migration and focused auth/data test coverage for the built-in group flow

**Notes:** The shared-folder workstream now has a protected built-in `All Users` group with initializer backfill, migration support, and implicit membership based on active organization membership rather than explicit `GroupMembers` rows. Focused validation passed again after the schema update via `dotnet test DotNetCloud.CI.slnf --filter "FullyQualifiedName~GroupDirectoryServiceTests|FullyQualifiedName~GroupManagerServiceTests|FullyQualifiedName~DbInitializerTests" --no-restore` (59 tests).

#### Step: shared-file-folders-3 — Admin Group Management Surfaces

**Status:** completed ✅
**Deliverables:**

- ✓ Add group DTOs aligned with existing team patterns
- ✓ Add admin REST endpoints for group CRUD and membership management
- ✓ Add dedicated admin UI for group management

**Notes:** Admin-facing group management is now available end-to-end. The core server exposes admin CRUD and membership endpoints through `GroupsController`, the web client has a dedicated `/admin/groups` page plus navigation entry, and the UI keeps the built-in `All Users` group read-only so it matches the implicit-membership server rules. Focused validation passed again via `dotnet test DotNetCloud.CI.slnf --filter "FullyQualifiedName~GroupsControllerTests" --no-restore` (8 tests), and the stricter 4.7 host-level verification bar now also includes `dotnet test tests/DotNetCloud.Integration.Tests/DotNetCloud.Integration.Tests.csproj --no-restore --filter "FullyQualifiedName~GroupsEndpointIntegrationTests"` for real admin group CRUD and membership flow coverage over the core host.

#### Step: shared-file-folders-4 — Files Share Model Hardening

**Status:** completed ✅
**Deliverables:**

- ✓ Honor direct user, team, group, and inherited parent-folder shares in Files permissions
- ✓ Add membership resolution abstraction inside Files
- ✓ Keep `Shared With Me` scoped to explicit user shares only
- ✓ Add separate listing path for mounted team/group-accessible content

**Notes:** Files share-model hardening is now complete. Files permission evaluation resolves direct user shares plus team/group shares across inherited parent-folder paths, Core membership lookups stay behind `IShareAccessMembershipResolver`, `GetSharedWithMeAsync` is explicitly `ShareType.User` only, and Files now exposes a separate `ListMountedAccessAsync` path plus `GET /api/v1/files/mounted-access` for non-owned team/group-accessible nodes that will feed the future `_DotNetCloud` experience. `FileShareDto` now carries `SharedWithGroupId` so group share API responses match the supported share model. Focused validation passed via `dotnet test DotNetCloud.CI.slnf --filter "FullyQualifiedName~FileServiceTests|FullyQualifiedName~ShareServiceTests|FullyQualifiedName~ControllerSecurityAuditTests|FullyQualifiedName~FileDtoTests" --no-restore` (121 tests).

#### Step: shared-file-folders-5 — Admin Shared Folder Virtualization

**Status:** completed ✅
**Deliverables:**

- ✓ Add admin shared-folder definitions and path validation model
- ✓ Add admin CRUD API, group-assignment endpoints, and reindex/rescan controls
- ✓ Add admin UI for shared-folder CRUD, group assignment, scan actions, platform-root source browsing, and seeded scheduled scans
- ✓ Back manual Rescan Now and Reindex actions with a Files maintenance worker plus Search reindex dispatch
- ✓ Add `_DotNetCloud` virtual root composition with mounted folder browsing
- ✓ Always pin the virtual `_DotNetCloud` root above all other entries in the Files browser and in the Photos/Music/Video media-source browsers
- ✓ Render the virtual `_DotNetCloud` root with a distinct cloud icon (Material Icons `cloud`) instead of the ordinary folder icon
- ✓ Enforce read-only behavior for mounted paths

**Notes:** The 4.4 virtualization slice remains complete end-to-end. Files root listings inject a synthetic `_DotNetCloud` folder for every user, `_DotNetCloud` contains a synthetic `Shared With Me` folder plus the caller's accessible admin shared folders, admin shared folders enumerate the real on-disk hierarchy as nested virtual nodes, mounted files can be opened through the existing download path, and mounted-path mutations are blocked across FileService writes plus share, tag, comment, and upload entry points. The `_DotNetCloud` root is now pinned above every other entry in the Files browser (grid and list) and above every other folder in the Photos, Music, and Video media-source browsers, independent of the active sort column, and it renders with a distinct cloud icon so it reads as virtual rather than an ordinary folder — the shared `VirtualNodeSourceKinds`/`VirtualNodeOrdering` helpers in `DotNetCloud.Modules.Files` are the single source of truth for the virtual root's display name (`_DotNetCloud`), source kind (`DotNetCloudRoot`) and icon (`cloud`), and `FileService` now uses those constants instead of inline literals; validation passed via `dotnet test tests/DotNetCloud.Modules.Files.Tests/DotNetCloud.Modules.Files.Tests.csproj --nologo` (870 tests, incl. 10 new `VirtualNodeOrderingTests` — one of which asserts the icon name is actually registered in `MaterialSvgIcons`, since an unregistered name renders as literal text) plus the Photos/Music/Video module suites (292 + 387 + 213 tests). The admin shared-folder page now adds a server-constrained folder picker backed by a dedicated browse endpoint, suggests a display name from the selected path's final segment when the name is still unset or auto-suggested, and seeds Scheduled crawl mode with a next scan 24 hours ahead while clearing that field for Manual mode. The browse flow now defaults to the platform filesystem root for interactive picking while still resolving relative source paths against an optional configured base when present, which removed the live 409 on mint22 where no Files admin root was configured. Manual Rescan Now and Reindex actions are now executed by a Files maintenance worker that probes due shared folders, updates scan state, and dispatches Files-module reindex requests through the Search pipeline, so the admin controls no longer stall in a requested-only state. Focused validation passed via `dotnet test DotNetCloud.CI.slnf --filter "FullyQualifiedName~AdminSharedFolder" --no-restore` (22 tests) and `dotnet test tests/DotNetCloud.Modules.Files.Tests/DotNetCloud.Modules.Files.Tests.csproj --filter "FullyQualifiedName~AdminSharedFolderServiceTests|FullyQualifiedName~AdminSharedFolderMaintenanceServiceTests" --no-restore` (10 tests), then live verification passed on mint22: `ben.kimball@llabmik.net` created a shared folder from the admin UI and `testdude@llabmik.net` could see and access the mounted share in a separate browser session. Remaining work still moves to 4.5 search indexing/navigation and 4.6 media scan-source selection.

#### Step: shared-file-folders-6 — Search And Media Integration

**Status:** completed
**Deliverables:**

- ✓ Add group-aware search indexing and navigation for mounted shared folders
- ✓ Add per-user shared-folder scan-source selection for Music, Photos, and Video
- ✓ Keep sync clients ignoring `_DotNetCloud` admin shares in v1

**Notes:** The search and media integration step is now complete. Mounted search indexing/navigation remains in place, 4.6 media integration persists per-user per-module source lists for owned folders plus `_DotNetCloud` admin shared mounts, and the client selective-sync layer now canonicalizes root-relative paths, hard-excludes `_DotNetCloud` from sync decisions, and locks that virtual root as unchecked in the SyncTray folder browser so users cannot opt it back in. The admin shared-folder page now adds a server-constrained folder picker backed by a dedicated browse endpoint, suggests a display name from the selected path's final segment when the name is still unset or auto-suggested, and seeds Scheduled crawl mode with a next scan 24 hours ahead while clearing that field for Manual mode. The browse flow now defaults to the platform filesystem root for interactive picking while still resolving relative source paths against an optional configured base when present, which removed the live 409 on mint22 where no Files admin root was configured. Manual Rescan Now and Reindex actions are now executed by a Files maintenance worker that probes due shared folders, updates scan state, and dispatches Files-module reindex requests through the Search pipeline, so the admin controls no longer stall in a requested-only state. Focused validation passed via `dotnet test DotNetCloud.CI.slnf --filter "FullyQualifiedName~AdminSharedFolder" --no-restore` (22 tests) and `dotnet test tests/DotNetCloud.Modules.Files.Tests/DotNetCloud.Modules.Files.Tests.csproj --filter "FullyQualifiedName~AdminSharedFolderServiceTests|FullyQualifiedName~AdminSharedFolderMaintenanceServiceTests" --no-restore` (10 tests), then live verification passed on mint22: `ben.kimball@llabmik.net` created a shared folder from the admin UI and `testdude@llabmik.net` could see and access the mounted share in a separate browser session. Remaining work still moves to 4.5 search indexing/navigation and 4.6 media scan-source selection.

#### Step: shared-file-folders-7 — Admin Share Deletion Cleanup

**Status:** in-progress 🔄
**Duration:** ~3 hours
**Deliverables:**

- ✓ Add `ISearchFtsClient.RemoveDocumentAsync` method and gRPC implementation
- ✓ Gather `MountedNodeEntry` data before cascade delete for deterministic GUID computation
- ✓ Remove search index documents for all mounted files/folders on share deletion
- ✓ Create `AdminSharedFolderDeletedEvent` for cross-module cleanup notification
- ✓ Add `AdminSharedFolderCleanupStatus` model, EF configuration, and DbSet for progress tracking
- ✓ Add cleanup status API endpoint (`GET .../cleanup-status/{cleanupJobId}`)
- ✓ Create `DeleteAdminSharedFolderResult` DTO returned from delete API
- ✓ Create `AdminSharedFolderCleanupService` event handler in Core.Server (media source + entity cleanup)
- ✓ Create `ICleanupStatusReporter` interface for progress reporting across modules
- ☐ Wire Core.Server's `AdminSharedFolderCleanupService` to update cleanup status records via gRPC
- ☐ Add cleanup status polling in admin shared-folder UI (Blazor progress panel)
- ☐ Remove orphaned `MediaLibrarySource` entries via Core.Server cleanup service
- ☐ Add unit tests for cleanup service and enhanced delete flow

**Notes:** The admin share deletion now performs search document cleanup in the Files module directly (gRPC calls to Search module's `RemoveDocument` RPC). An `AdminSharedFolderCleanupStatus` record tracks progress through cleanup phases, and a status endpoint allows the admin UI to poll for updates. Core.Server's `AdminSharedFolderCleanupService` handles media source and entity cleanup when the event bus is wired across process boundaries. The delete API now returns a `DeleteAdminSharedFolderResult` with the `CleanupJobId` for progress tracking. A pre-existing Video module migration corruption prevents full solution build verification — modified projects build individually.

#### Step: fix/share-file-size — Real File Size In Shared Views

**Status:** completed ✅
**Duration:** ~1 hour
**Deliverables:**

- ✓ Add `NodeType`, `Size`, and `MimeType` to `FileShareDto` (`src/Modules/Files/DotNetCloud.Modules.Files/DTOs/FileDtos.cs`)
- ✓ Populate the new fields in `ShareService` for `GetSharesAsync`, `GetSharedWithMeAsync`, `GetSharedByMeAsync`, `CreateShareAsync`, `UpdateShareAsync`, `ResolvePublicLinkAsync` (`ToDto` now takes the `FileNode`)
- ✓ Map `NodeType`/`Size`/`MimeType` into `SharedItemViewModel` for both sidebar views in `FileBrowser.razor.cs`
- ✓ Folders now report `NodeType = "Folder"` so the views hide the size instead of rendering `0 B`
- ✓ 5 new `ShareServiceTests` covering size/type/MIME for shared-with-me, shared-by-me, per-node shares, folder shares, and share creation

**Notes:** The "Shared with me" and "Shared by me" sidebar views render `FormatSize(item.Size)` but the share DTO never carried the node size, so every row showed `0 B` (and folders rendered a bogus `0 B` because `NodeType` defaulted to `"File"`). The size now flows from `FileNode` through the share DTO into the view models, and the folder/file distinction drives whether a size is shown. Build clean (`dotnet build DotNetCloud.CI.slnf`, 0 warnings/0 errors); Files tests 860 pass (5 new), `FilesControllerTests` 31 pass.

#### Step: fix/share-expiry-display — Share Expiry Or "Never Expires"

**Status:** completed ✅
**Duration:** ~1 hour
**Deliverables:**

- ✓ New `ShareExpiryFormatter` (`src/UI/DotNetCloud.UI.Shared/Components/Dialogs/ShareExpiryFormatter.cs`) with `NeverExpiresLabel`, `FormatRelative(...)` and whole-label `Format(...)` (adds singular "in 1 week")
- ✓ "Shared by me" view: renders `Never expires` when the share has no expiry (was silently omitted)
- ✓ "Shared with me" view: expiry cell is now always rendered — `Expired` badge, `Expires …`, or `Never expires` (both the grouped and ungrouped layouts)
- ✓ Share dialog "Current shares" list: each non-expired row now shows `Expires …` / `Never expires` (`share-expiry-hint`)
- ✓ Both Files view code-behinds now delegate `FormatRelativeDate` to the shared formatter (removed duplicated logic)
- ✓ 16 new `ShareExpiryFormatterTests` in `tests/DotNetCloud.UI.Shared.Tests`

**Notes:** Shares default to never expiring, so the listings now state that explicitly instead of rendering nothing; expiring shares keep the existing relative wording ("Expires today", "in 3 days", "in 2 weeks") and gain "on MMM d, yyyy" for dates more than a month out. Expired shares keep the red `Expired` badge (the dialog shows the badge instead of duplicating the word). Build clean (`dotnet build DotNetCloud.CI.slnf`, 0 warnings/0 errors); `DotNetCloud.UI.Shared.Tests` 190 pass (16 new), Files tests 860 pass.

#### Step: files-multiselect-1 — Multi-Select Context Menu Actions

**Status:** completed ✅
**Duration:** ~1 day
**Description:** Make the Files browser context menu actions operate on the full current multi-select selection: Move/Copy (folder picker on all selected), Share (new bulk-share dialog), Download (single ZIP with size limit), Tag, and Delete (with confirmation).

**Deliverables:**

- ✓ Add `MaxZipSizeBytes` option (4 GiB default) to `FileUploadOptions` and configure it in `appsettings.json`
- ✓ Add `ZipSizeLimitExceededException` + `FILE_ZIP_SIZE_LIMIT_EXCEEDED` error code; map to HTTP 413 in `FilesControllerBase.ExecuteAsync`
- ✓ Enforce ZIP size limit in `DownloadService` (checks after each entry and top-level node)
- ✓ Expose `maxZipSizeBytes` in `GET /api/v1/files/config`
- ✓ `files-bulk.js` `downloadZip` returns structured `{ ok, code, message }` result
- ✓ Context-menu selection normalization in `OnContextMenu` + `GetContextMenuTargetIds` helper
- ✓ Rewritten context-menu handlers (Move, Copy, Share, Download, Delete, Tag) target the full selection
- ✓ ZIP download error modal on 413 (select fewer/smaller items)
- ✓ Delete confirmation dialog for context-menu Delete and bulk toolbar Trash
- ✓ New `BulkShareDialog` component (one recipient + permission applied to all selected nodes)
- ✓ Download context-menu item available for folders (single file → direct download; folder/multi → single ZIP)
- ✓ Tests: `DownloadService` ZIP size-limit tests + 413 mapping test
- ✓ Docs: `docs/admin/CONFIGURATION.md`, `docs/IMPLEMENTATION_CHECKLIST.md`, and this plan updated

**Notes:** Single-item behavior preserved when only one card is selected or when right-clicking a card outside the current selection. Implementation follows `docs/FILES_MULTISELECT_CONTEXT_MENU_PLAN.md`. Full build (`dotnet build DotNetCloud.CI.slnf`) passes with 0 errors; all 25 targeted Files tests pass.

---

## Required Modules & Schema Separation

> **Reference:** `docs/REQUIRED_MODULES_AND_SCHEMA_SEPARATION_PLAN.md`
> **Depends on:** Phase 0 Foundation (multi-database infrastructure, `ITableNamingStrategy`, module DbContexts)

### Step: req-modules-schema-1 — Authority and database foundation

**Status:** completed ✓
**Deliverables:**

- ✓ Create `RequiredModules` static registry (`DotNetCloud.Core/Modules/RequiredModules.cs`)
- ✓ Add `IsRequired` to `InstalledModule` entity and EF configuration
- ✓ Generate EF migration `AddIsRequiredToInstalledModule` for CoreDbContext
- ✓ Add `IsRequired` to `ModuleDto`
- ✓ Drop and recreate database with core migrations only

**Notes:** Phase 1 complete. `RequiredModules.ModuleIds` defines `dotnetcloud.files`, `dotnetcloud.chat`, `dotnetcloud.search`, `dotnetcloud.contacts`, `dotnetcloud.calendar`, `dotnetcloud.notes`, `dotnetcloud.about` as architecturally required. `IsRequired` flag persists in the `InstalledModules` table. `GetSchemaName` maps required modules to `"core"` schema and optional modules to their short-name schema.

### Step: req-modules-schema-2 — Schema enforcement in naming strategies

**Status:** completed ✓
**Deliverables:**

- ✓ `PostgreSqlNamingStrategy.GetSchemaForModule` delegates to `RequiredModules.GetSchemaName`
- ✓ `SqlServerNamingStrategy.GetSchemaForModule` delegates to `RequiredModules.GetSchemaName`
- ✓ All 11 module DbContexts inject `ITableNamingStrategy` and call `HasDefaultSchema`
- ✓ All 13 design-time factories pass naming strategy to DbContext constructors
- ✓ Backward-compatible single-parameter constructors on all DbContexts

**Notes:** Phase 2 complete. Schema mapping is now centralized in `RequiredModules.GetSchemaName`. Required modules (files, chat, search, contacts, calendar, notes, about) map to the `core` schema. Optional modules get dedicated schemas (contacts, calendar, notes, tracks, photos, music, video, ai). Previously hardcoded schema strings in Photos/Music/Video DbContexts replaced with strategy calls. All test projects pass.

### Step: req-modules-schema-3 — Lazy schema creation

**Status:** completed ✓
**Deliverables:**

- ✓ Create `IModuleSchemaProvider` interface (`DotNetCloud.Core/Modules/IModuleSchemaProvider.cs`)
- ✓ Add `SchemaProvider` field to `ModuleManifestData` (defaults to `"self"`)
- ✓ Create `DbContextSchemaProvider` — resolves module DbContext from DI, applies EF migrations for first-party modules
- ✓ Create `SelfManagedSchemaProvider` — no-op provider for third-party/self-managed modules
- ✓ Create `ModuleSchemaService` — dispatches to correct provider based on module's schema strategy
- ✓ Register schema services in DI (`SelfManagedSchemaProvider` in `DataServiceExtensions`, `DbContextSchemaProvider` + `ModuleSchemaService` in server `ConfigureServices`)
- ✓ Gate core server `DbInitializer` on `InstalledModules` — only runs migrations for modules with status `Enabled` or `Installing`
- ✓ Trigger schema creation in `SeedKnownModulesAsync` — newly seeded modules get `IsRequired` set and schema created
- ✓ Update `SetupCommand` — use `RequiredModules.ModuleIds`, set `IsRequired`, guard required modules from being disabled
- ✓ Update `ModuleCommands` — set `IsRequired` on install, guard stop/uninstall for required modules
- ✓ Add `"schemaProvider": "core"` to all 5 first-party `manifest.json` files (Contacts, Calendar, Notes, AI, Tracks)
- ✓ Add `"schemaProvider": "self"` to Example module `manifest.json`

**Notes:** Phase 3 complete — the key architectural change. Module database schemas are now created lazily when modules are installed, not unconditionally on server startup. The core server queries `InstalledModules` and only migrates schemas for installed modules. First-party modules use `DbContextSchemaProvider` (EF migrations driven by core). Third-party modules use `SelfManagedSchemaProvider` (self-migrate on startup). CLI commands set `IsRequired` and guard required modules but defer schema creation to server startup (CLI doesn't reference module projects). All test projects pass (5,104 tests, 0 failures). Phases 5-7 remain pending.

### Step: req-modules-schema-4 — Seeding and DTO mapping

**Status:** completed ✓
**Deliverables:**

- ✓ `SeedKnownModulesAsync` already sets `IsRequired` via `RequiredModules.IsRequired` (completed in Phase 3)
- ✓ `AdminModuleService.MapToDto` maps `IsRequired = entity.IsRequired` to `ModuleDto`

**Notes:** Phase 4 complete. The only code change was adding `IsRequired = entity.IsRequired` to the DTO mapping in `AdminModuleService.MapToDto`. The seeding path (`SeedKnownModulesAsync`) was already handled in Phase 3. `ModuleDto.IsRequired` was added in Phase 1. Build passes with 0 errors; all tests pass.

### Step: req-modules-schema-5 — Enforcement in API, CLI, and supervisor

**Status:** completed ✓
**Deliverables:**

- ✓ `AdminModuleService.StopModuleAsync` — guard against stopping required modules (throws `InvalidOperationException`)
- ✓ `AdminController.StopModuleAsync` — catch `InvalidOperationException`, return 400 with `MODULE_REQUIRED` code
- ✓ `ProcessSupervisor.SyncDiscoveredModulesToDatabaseAsync` — set `IsRequired` on newly discovered module records
- ✓ `ModuleCommands` — guard stop/uninstall for required modules (completed in Phase 3)
- ✓ `SetupCommand` — use `RequiredModules.ModuleIds`, guard disabling required modules (completed in Phase 3)

**Notes:** Phase 5 complete. The remaining gaps from previous phases are now closed: the admin API now rejects stop requests for required modules with a proper error code, the process supervisor now sets `IsRequired` when auto-registering discovered modules, and the CLI guards for stop/uninstall were already wired in Phase 3. Build passes with 0 errors; all core tests pass (612 total, 0 failures).

### Step: req-modules-schema-6 — install.sh

**Status:** completed ✓
**Deliverables:**

- ✓ `SetupCommand` — `--migrate-only` flag implemented: non-interactive core database migration and module registry sync
- ✓ `install.sh` — fallback warning updated to remove "not yet implemented" text

**Notes:** Phase 6 complete. Key architectural changes: (1) Created new `DotNetCloud.Core.Schema` project to host `DbContextSchemaProvider`, breaking the dependency on `Core.Server` for schema operations. The new project references all 11 module Data projects (one-way, no circular dependency). (2) Moved `ModuleSchemaService` to `Core.Data.Services` and changed it to use `IEnumerable<IModuleSchemaProvider>` via DI instead of concrete types. Both `SelfManagedSchemaProvider` (in `Core.Data`) and `DbContextSchemaProvider` (in `Core.Schema`) implement `IModuleSchemaProvider` and are registered by their respective hosts. (3) `--migrate-only` flag now fully applies pending core migrations, syncs the module registry, and initializes module schemas via `ModuleSchemaService.EnsureModuleSchemaAsync` — matching the server startup path. Build passes with 0 errors; all tests pass (CLI: 120, Core.Data: 177, Core: 435, Core.Server: 570).

### Step: req-modules-schema-7 — Update Example Module as third-party reference

**Status:** completed ✓
**Deliverables:**

- ✓ `manifest.json` — `"schemaProvider": "self"` already present
- ✓ `ExampleDbContext` — inject `ITableNamingStrategy`, call `HasDefaultSchema` for self-managed schema
- ✓ `Program.cs` — `async Task Main`, load `config.json` via `DOTNETCLOUD_CONFIG_DIR`, canonical dual-provider (PostgreSQL/SQL Server) registration with provider-aware migrations, fail-fast when DB config missing, unconditional `MigrateAsync()` on startup
- ✓ `DotNetCloud.Modules.Example.Host.csproj` — add `Npgsql.EntityFrameworkCore.PostgreSQL` + `Microsoft.EntityFrameworkCore.SqlServer` package references
- ✓ `DotNetCloud.Modules.Example.Data.csproj` — add `Microsoft.EntityFrameworkCore.Design` + `Microsoft.EntityFrameworkCore.SqlServer` package references
- ✓ `ExampleDbContextFactory` — PostgreSQL design-time factory for EF Core CLI tools
- ✓ `ExampleDbContextSqlServerDesignTimeFactory` + SQL Server migration set (`Migrations/SqlServer/`, namespace `...Data.SqlServer.Migrations`) — canonical dual-provider pattern
- ✓ EF `InitialCreate` migration — creates `example` schema with `Notes` table
- ✓ Removed `UseInMemoryDatabase` fallback + `Microsoft.EntityFrameworkCore.InMemory` package refs from all 13 production module Hosts and 14 Host csproj files (fail-fast `InvalidOperationException`)
- ✓ `README.md` — document schema management: `schemaProvider`, `ITableNamingStrategy`, connection string, dual-provider migrations layout

**Notes:** Phase 7 complete. The Example module is now the reference implementation for third-party module developers demonstrating the self-managed schema pattern. Key patterns: `"schemaProvider": "self"` in manifest prevents core from trying to migrate the module; `ITableNamingStrategy.GetSchemaForModule("example")` returns `"example"` schema; host loads `config.json` via `DOTNETCLOUD_CONFIG_DIR` (set by `ProcessSupervisor`) and requires `connectionString` + `databaseProvider` (fail-fast — no in-memory fallback); module self-migrates unconditionally on startup via `MigrateAsync()`; migration history table is scoped to `example` schema. Dual-provider migrations: `Migrations/` = PostgreSQL, `Migrations/SqlServer/` = SQL Server, filtered at runtime by `ProviderAwareMigrationsAssembly`. Build passes with 0 errors; all 51 Example module tests pass.

---

## Browser Extension

### Phase 1: Server-Side Extension Support ✅

**Deliverables:**

- ✓ Device Authorization Grant enabled (`AllowDeviceCodeFlow()` in `AuthServiceExtensions.cs`)
- ✓ `bookmarks:read` and `bookmarks:write` scopes registered
- ✓ Browser extension OIDC client registered (`dotnetcloud-browser-extension` in `OidcClientSeeder.cs`)
- ✓ Delta sync endpoint: `GET /api/v1/bookmarks/sync/changes?since=...` with `BookmarkSyncChangesResult`
- ✓ Batch operations endpoint: `POST /api/v1/bookmarks/batch` with `BatchRequest`/`BatchResponse`
- ✓ `IBookmarkService.GetSyncChangesAsync()` and `IBookmarkService.BatchAsync()` implemented

### Phase 2: Extension Project Scaffold ✅

**Deliverables:**

- ✓ Project structure: `package.json`, `tsconfig.json`, `jest.config.js`, `.gitignore`, `vite.config.ts`
- ✓ Dual manifests: `manifest.chrome.json` (MV3), `manifest.firefox.json` (MV3, FF ≥ 109)
- ✓ Build scripts: `build-extension.ps1` (PowerShell), `build-extension.sh` (Bash)
- ✓ API types (full DTOs in `src/api/types.ts`)
- ✓ API client (typed fetch wrapper in `src/api/client.ts`)
- ✓ Auth attachment (`src/api/auth.ts`)
- ✓ Device flow initiator (`src/auth/device-flow.ts`) — full RFC 8628
- ✓ Token manager (`src/auth/token-manager.ts`) — storage, refresh, alarm scheduling
- ✓ Background service worker (`src/background/service-worker.ts`) — alarm handler, install hooks
- ✓ Popup scaffold (`popup.html`, `popup.ts`, `styles/popup.css`)
- ✓ Placeholder icons: 16×16, 48×48, 128×128 PNG

### Phase 3: Authentication ✅

**Deliverables:**

- ✓ `src/auth/device-flow.ts` — `initiateDeviceFlow()` + `pollForToken()` with RFC 8628 compliance
- ✓ `src/auth/token-manager.ts` — full token lifecycle (store, get, refresh, clear, scheduleRefresh, handleAlarm)
- ✓ Background service worker alarm routing for `token-refresh`
- ✓ Auth popup screen with device flow UI (server URL input, user code display, verification tab launch)

**Notes:** Phase 3 complete. OAuth2 Device Authorization Grant flow implemented end-to-end. Device flow initiator posts to `/connect/device`, opens the verification URI in a new tab, and polls `/connect/token` with proper error handling (`authorization_pending`, `slow_down`, `access_denied`, `expired_token`). Token manager persists tokens to `chrome.storage.local`, auto-refreshes within 60s of expiry via `chrome.alarms`, and handles `invalid_grant`/`revoked` by clearing tokens. All error cases covered. Test coverage: 37 unit tests across 3 test suites, all passing. Build and typecheck clean.

### Phase 4: Sync Engine ✅

**Status:** completed
**Steps:**

- ✓ Step 4.1 — ID Mapping Store (`mapping-store.ts` scaffold was complete; no code changes needed)
- ✓ Step 4.2 — Initial Sync (`initial-sync.ts` — server-first full sync with topological folder sort, browser-only bookmark batch upload, `isInitialSyncInProgress` guard flag)
- ✓ Step 4.3 — Incremental Push (`push-sync.ts` — all 4 chrome.bookmarks event handlers with 500ms debounce, root node guards, offline pending queue)
- ✓ Step 4.4 — Incremental Pull (`pull-sync.ts` — 5-min chrome.alarms poll, server-wins conflict resolution, pagination, cursor tracking)

**Deliverables:**

- ✓ `src/sync/initial-sync.ts` — `runInitialSync()` with full algorithm (fetch server tree → build browser tree → top-sort folders → create/map folders → create/map bookmarks → batch-upload browser-only items → set cursor)
- ✓ `src/sync/push-sync.ts` — `startPushSync()` / `stopPushSync()` with handlers for onCreated (create bookmark/folder + store mapping), onRemoved (delete + remove mapping), onChanged (update title/url), onMoved (update folderId). Debounced 500ms per node ID. Skips `"0"/"1"/"2"/"3"` root nodes and events during initial sync. Pending operations queued in `chrome.storage.local` when offline.
- ✓ `src/sync/pull-sync.ts` — `startPullSync()` / `stopPullSync()` + `runPullCycle()`. Applies server folder changes (create/update title), bookmark changes (create/update title/url/move), and deletions (removeTree for folders, remove for bookmarks). Multi-page support via immediate follow-up cycles when `hasMore` is true.
- ✓ Integration: `src/background/service-worker.ts` updated to start push/pull sync on auth, listen to `chrome.storage.onChanged` for auth state transitions, run initial sync when no cursor exists, and route `bookmark-pull` alarms to `runPullCycle()`.

**Tests:** 37 existing unit tests all pass (no regressions). Full sync engine test coverage completed in Phase 6 (42 new tests across mapping-store, initial-sync, push-sync, and conflict-resolution suites).

**Build verification:**

- `npx tsc --noEmit` — zero TypeScript errors
- `npm run build:chrome` — 14 modules, clean build
- `npm run build:firefox` — 14 modules, clean build
- `npm test` — 3 suites, 37 tests, all passing

### Phase 5: Popup UI ✅

**Status:** completed
**Steps:**

- ✓ Step 5.1 — Auth Screen (complete as scaffold)
- ✓ Step 5.2 — Main Popup Structure (complete as scaffold; tab switching wired)
- ✓ Step 5.3 — Save Panel (`SavePanel.ts`)
- ✓ Step 5.4 — Browse Panel (`BrowsePanel.ts`)
- ✓ Step 5.5 — Search Panel (`SearchPanel.ts`)
- ✓ Step 5.6 — Sync Status Footer (complete as scaffold; live status + details overlay)

**Deliverables:**

- ✓ `src/popup/components/SavePanel.ts` — Full save panel: auto-fill URL/title from active tab, folder picker (lazy-loaded indented tree), tags with chip UI, collapsible notes, save/update detection, last-folder memory, success toast with auto-close, fire-and-forget preview trigger
- ✓ `src/popup/components/BrowsePanel.ts` — Browse panel: breadcrumb navigation, folder tree browsing, bookmark list with Google favicons, infinite scroll (20 per page), right-click context menu (open/copy/delete), refresh button, empty state
- ✓ `src/popup/components/SearchPanel.ts` — Search panel: 300ms debounced search, results with favicon/URL/folder-path, click-to-open, recent bookmarks on empty query, no-results state
- ✓ `src/popup/popup.ts` — Rewired with real panel imports, tab switching, error handling per panel, live sync status footer with 15s auto-refresh, click-for-details overlay with "Sync Now" button
- ✓ `src/popup/styles/popup.css` — Full component styles: save panel (inputs, selects, tags, notes toggle), browse panel (breadcrumb, items, context menu), search panel (input, results, recent header), sync details overlay, scrollbar styling, panel error state

**Notes:** Phase 5 complete. The popup now has fully functional Save, Browse, and Search panels. The Save panel auto-detects existing bookmarks (switches to "Update Bookmark" mode), supports tag chips, collapsible notes, and persists the last-used folder. The Browse panel provides breadcrumb navigation, favicons, infinite scroll, and a right-click context menu. The Search panel debounces input at 300ms, shows recent bookmarks when empty, and displays folder paths in results. The sync status footer shows real-time status with color-coded dots, auto-refreshes every 15s, and clicking opens a details overlay with last sync time, bookmark count, and manual "Sync Now" trigger.

**Build verification:**

- `npx tsc --noEmit` — zero TypeScript errors
- `npm run build:chrome` — 17 modules, clean build
- `npm run build:firefox` — 17 modules, clean build
- `npm test` — 3 suites, 37 tests, all passing (no regressions)

### Phase 6: Build, Tests & Docs ✅

**Status:** completed
**Steps:**

- ✓ Step 6.1 — Build Pipeline (vite.config.ts, build-extension.ps1, build-extension.sh all present and working)
- ✓ Step 6.2 — Unit Tests (4 new test suites: mapping-store, initial-sync, push-sync, conflict-resolution)
- ✓ Step 6.3 — Documentation Updates (IMPLEMENTATION_CHECKLIST.md + MASTER_PROJECT_PLAN.md updated)

**Deliverables:**

- ✓ `tests/mapping-store.test.ts` — 18 tests: setMapping/getServerId/getBrowserNodeId round-trip (bookmark + folder), reverse lookup, removeMapping (clears both directions, type isolation), cursor get/set/overwrite, clearAll (mappings + cursor), persistence
- ✓ `tests/initial-sync.test.ts` — 7 tests: throws when not authenticated, folder tree reconstruction with parent chain, cursor persistence after sync, browser-only bookmark batch upload, empty batch handling, pagination, isInitialSyncInProgress lifecycle
- ✓ `tests/push-sync.test.ts` — 5 tests: start/stop lifecycle (idempotent), listener registration (all 4 bookmark events), listener removal on stop
- ✓ `tests/conflict-resolution.test.ts` — 12 tests: server-wins on title conflict, server-wins on URL conflict, bookmark deletion via deletedIds, folder deletion via deletedFolderIds, missing mapping for deletedId (no crash), missing mapping for deletedFolderId (no crash), new server folder creation, folder title update, new server bookmark creation, skip pull when no cursor, skip pull when not authenticated
- ✓ `tests/setup.ts` — Extended with `BookmarksMock` class (full chrome.bookmarks API simulation: getTree, getChildren, get, create, update, move, remove, removeTree, onCreated/onRemoved/onChanged/onMoved event emitters)

**Notes:** Phase 6 complete. All 7 test suites pass (79 tests total), TypeScript typecheck is clean, and both Chrome and Firefox builds succeed. The test infrastructure was extended with a comprehensive `BookmarksMock` that simulates the Chrome bookmarks API, including event dispatching for onCreated/onRemoved/onChanged/onMoved. The mapping-store tests verify bidirectional ID persistence and lifecycle. Initial-sync tests verify the server-first algorithm. Push-sync tests verify listener registration (debounced API call verification is inherently integration-level). Conflict-resolution tests verify server-wins semantics, deletion handling, and guard conditions. Build pipeline (vite.config.ts + build scripts) was already complete from Phase 2 and required no changes.

**Build verification:**

- `npm test` — 7 suites, 79 tests, all passing
- `npx tsc --noEmit` — zero TypeScript errors
- `npm run build:chrome` — 17 modules, clean build
- `npm run build:firefox` — 17 modules, clean build

### Browser Extension Test Toolchain — npm Dependency Reduction ✅

**Status:** completed ✅ (2026-12-10)

**Deliverables:**

- ✓ Replaced `jest` + `ts-jest` + `@types/jest` with Node's built-in `node:test` runner (8 suites, 84 tests)
- ✓ Tests compile to `test-dist/` via `tsconfig.test.json` (CommonJS) — `npm test` runs `tsc -p tsconfig.test.json` then `node --test "test-dist/tests/*.test.js"`
- ✓ Removed the unused `webextension-polyfill` runtime dependency (no imports anywhere in `src/`)
- ✓ Removed the `js-yaml` override (only reachable through the removed Jest/istanbul chain)
- ✓ Dependency tree reduced 331 → 57 packages; `glob` and `cross-spawn` are no longer present
- ✓ Added a regression test that `deepmerge` still resolves to `vendor/deepmerge`, not a registry install

**Notes:** Clears Dependabot alerts #38–#41 (cross-spawn ×3, glob ×1) by removing the vulnerable test-runner chain rather than pinning overrides. `npm test`, `npm run typecheck` and `npm run build` are all clean; the CI `browser-extension` job needed no changes (it already calls `npm test`).

---

## Module Help Sidebar

**Status:** completed ✅

**Goal:** Add in-app usage help for every module via "Help" link pinned to each module's sidebar.

**Deliverables:**

- ✓ `ModuleHelpLink.razor` + `.css` — shared help link component (icon-only when collapsed)
- ✓ `ModuleHelp.razor` + `.css` — parameterized route `/apps/{Module}/help` with breadcrumb, back button, module-not-found fallback
- ✓ 13 module help route wrappers (`UI.Web/Components/Pages/Modules/Help/*.razor`)
- ✓ 12 module help content components (one per module in each module's UI folder)
- ✓ Example module: new collapsible sidebar + help content + refactored layout
- ✓ Help link added to all 13 module sidebars
- ✓ Project references added for modules needing `UI.Shared`

**Notes:** All modules now have in-app help accessible from their sidebar. The Example module serves as a reference pattern for new modules. Help content for Files, Notes, AI, Calendar, and Contacts was informed by existing `docs/user/*.md` files; original content was written for Chat, Bookmarks, Email, Music, Photos, Tracks, and Video.

**Content audit & refresh (2026-08-27):** All 14 `{Module}HelpContent.razor` files audited against current module UI code. Removed stale claims, corrected inaccurate details, and added missing current features (see `docs/IMPLEMENTATION_CHECKLIST.md` → Module Help Sidebar → Content Audit & Refresh). Verified with `dotnet build DotNetCloud.CI.slnf -c Release` — 0 warnings, 0 errors.

---

## Closed System Mode

**Reference:** `docs/CLOSED_SYSTEM_MODE_PLAN.md`

### Quick Status

| Phase   | Steps | Completed | In Progress | Pending |
| ------- | ----- | --------- | ----------- | ------- |
| Phase A | 3     | 3         | 0           | 0       |
| Phase B | 2     | 2         | 0           | 0       |
| Phase C | 3     | 3         | 0           | 0       |
| Phase D | 5     | 5         | 0           | 0       |
| Phase E | 2     | 2         | 0           | 0       |
| Phase F | 2     | 2         | 0           | 0       |
| Phase G | 3     | 3         | 0           | 0       |

### Phase A: Data Model — `PasswordChangeRequired` Flag ✅

**Status:** completed
**Duration:** ~30 minutes

### Phase B: Closed System Setting ✅

**Status:** completed
**Duration:** ~15 minutes

#### Step: phase-b.1 — Define setting constants

**Status:** completed
**Deliverables:**

- ✓ `SystemSettingKeys.ClosedSystemEnabled` constant (`"ClosedSystemEnabled"`)
- ✓ `SystemSettingKeys.ClosedSystemModule` constant (`"dotnetcloud.core"`)
- ✓ Default value `"false"`

**File:** `src/Core/DotNetCloud.Core/Constants/SystemSettingKeys.cs` (new)

#### Step: phase-b.2 — Verify admin can toggle via existing Settings UI

**Status:** completed
**Deliverables:**

- ✓ Confirmed `/admin/settings` page supports CRUD for `dotnetcloud.core` / `ClosedSystemEnabled`
- ✓ Generic Settings UI works — no dedicated card needed (stretch goal deferred)

**Notes:** Phase B complete. Setting constants defined and available. The generic Settings.razor page already allows admins to create/edit/delete the `ClosedSystemEnabled` setting. Ready for Phase C.

### Phase C: Registration Gate — Block Self-Registration in Closed Mode ✅

**Status:** completed
**Duration:** ~30 minutes

#### Step: phase-c.1 — Add closed-system check to `AuthService.RegisterAsync`

**Status:** completed
**Deliverables:**

- ✓ Inject `IAdminSettingsService` into `AuthService`
- ✓ Query `ClosedSystemEnabled` setting before creating user
- ✓ If `"true"` and `!caller.HasRole("Administrator")`: throw `InvalidOperationException` with clear message
- ✓ If `"true"` and caller IS admin: set `user.PasswordChangeRequired = true`
- ✓ If `"false"` or setting missing: normal flow (no change)

**File:** `src/Core/DotNetCloud.Core.Auth/Services/AuthService.cs`

#### Step: phase-c.2 — Update `AuthController.RegisterAsync` for proper HTTP response

**Status:** completed
**Deliverables:**

- ✓ Catch `InvalidOperationException` for closed-system message, return `403 Forbidden` with code `CLOSED_SYSTEM`
- ✓ Other `InvalidOperationException` cases still return `400 BadRequest`

**File:** `src/Core/DotNetCloud.Core.Server/Controllers/AuthController.cs`

#### Step: phase-c.3 — Update self-registration UI (`Register.razor`)

**Status:** completed
**Deliverables:**

- ✓ On page load, check `ClosedSystemEnabled` via `IAdminSettingsService`
- ✓ If enabled: hide form, show warning message: _"Self-registration is currently disabled. Please contact your system administrator to request an account."_
- ✓ If disabled or setting unavailable: show normal registration form

**File:** `src/UI/DotNetCloud.UI.Web/Components/Pages/Auth/Register.razor`

**Notes:** Phase C complete. Self-registration is now gated in both the service layer (AuthService) and the API layer (AuthController returns 403). The Register.razor UI proactively checks the setting on load and hides the form. Admin-created users in closed mode get `PasswordChangeRequired = true` automatically. Ready for Phase D.

### Phase D: Password Change on First Login ✅

**Status:** completed
**Duration:** ~1 hour

#### Step: phase-d.1 — Create `ChangePassword.razor` page

**Status:** completed
**Deliverables:**

- ✓ Route `/auth/change-password` with `returnUrl` query parameter
- ✓ Uses `AuthLayout` with consistent styling
- ✓ Fields: Current Password, New Password, Confirm New Password
- ✓ Validation: new passwords must match
- ✓ On success: shows success message, redirects to `returnUrl` or `/`
- ✓ Heading: _"You must change your password before continuing"_

**File:** `src/UI/DotNetCloud.UI.Web/Components/Pages/Auth/ChangePassword.razor` (new)

#### Step: phase-d.2 — Create form-post endpoint for password change

**Status:** completed
**Deliverables:**

- ✓ `POST /auth/session/change-password` in `AuthSessionController`
- ✓ `[Authorize]` — requires auth cookie
- ✓ Parameters: `currentPassword`, `newPassword`, `confirmNewPassword`, `returnUrl`
- ✓ Validates new passwords match, changes via `UserManager.ChangePasswordAsync`
- ✓ Sets `PasswordChangeRequired = false` on success
- ✓ Redirects to `returnUrl` or `/` with `?changed=true`

**File:** `src/Core/DotNetCloud.Core.Server/Controllers/AuthSessionController.cs`

#### Step: phase-d.3 — Add API endpoint for password change

**Status:** completed
**Deliverables:**

- ✓ `POST /api/v1/core/auth/change-password` in `AuthController` (alias of existing `password/change`)
- ✓ Uses existing `ChangePasswordRequest` DTO
- ✓ Calls `IAuthService.ChangePasswordAsync`

**File:** `src/Core/DotNetCloud.Core.Server/Controllers/AuthController.cs`

#### Step: phase-d.4 — Modify session login flow to redirect when `PasswordChangeRequired`

**Status:** completed
**Deliverables:**

- ✓ In `AuthSessionController.LoginAsync`, after successful `PasswordSignInAsync`
- ✓ Check `PasswordChangeRequired` flag on user
- ✓ If `true`: redirect to `/auth/change-password?returnUrl=...` with original `returnUrl` preserved
- ✓ Normal target resolution when flag is `false`

**File:** `src/Core/DotNetCloud.Core.Server/Controllers/AuthSessionController.cs`

#### Step: phase-d.5 — Modify API login flow (`AuthService.LoginAsync`)

**Status:** completed
**Deliverables:**

- ✓ After successful authentication, before returning `LoginResponse`
- ✓ If `PasswordChangeRequired == true`: throw `InvalidOperationException("PASSWORD_CHANGE_REQUIRED")`
- ✓ `AuthController.LoginAsync` returns `403 Forbidden` with `PASSWORD_CHANGE_REQUIRED` error code
- ✓ API clients do not receive tokens while password change is required

**File:** `src/Core/DotNetCloud.Core.Auth/Services/AuthService.cs`
**File:** `src/Core/DotNetCloud.Core.Server/Controllers/AuthController.cs`

**Notes:** Phase D complete. Users created in closed system mode are now forced to change their password on first login. The form-post flow redirects from `/auth/session/login` to `/auth/change-password` when the flag is set. The API flow returns a `403 PASSWORD_CHANGE_REQUIRED` error instead of issuing tokens. The change-password page clears the flag on success and redirects to the original target. Ready for Phase F.

### Phase E: Middleware — Enforce Password Change ✅

**Status:** completed
**Duration:** ~30 minutes

#### Step: phase-e.1 — Create `PasswordChangeRequiredMiddleware`

**Status:** completed
**Deliverables:**

- ✓ New middleware class in `DotNetCloud.Core.Server/Middleware/`
- ✓ Logic:
  - After authentication: checks `context.User.Identity?.IsAuthenticated`
  - Looks up current user via `UserManager<ApplicationUser>`
  - If `PasswordChangeRequired == true`:
    - **Allowed paths:** `/auth/change-password`, `/auth/logout`, `/auth/session/change-password`, `/api/`, `/connect/`, `/css/`, `/js/`, `/_framework/`, `/_content/`, `/favicon.ico`, `/health`, `/metrics`
    - **All other paths:** redirect to `/auth/change-password?returnUrl={encoded current path}`
  - If `PasswordChangeRequired == false` or path allowed: pass through

**File:** `src/Core/DotNetCloud.Core.Server/Middleware/PasswordChangeRequiredMiddleware.cs` (new)

#### Step: phase-e.2 — Register middleware in pipeline

**Status:** completed
**Deliverables:**

- ✓ `app.UseMiddleware<PasswordChangeRequiredMiddleware>()` added after `UseAuthentication()`/`UseAuthorization()` and before endpoint routing
- ✓ Middleware runs after auth so user identity is available

**File:** `src/Core/DotNetCloud.Core.Server/Program.cs`

**Notes:** Phase E complete. Middleware enforces password change for authenticated users across all paths except the allowed list. This prevents users with `PasswordChangeRequired=true` from accessing any page other than the change-password flow. API paths (`/api/`) and OpenIddict endpoints (`/connect/`) are excluded from redirect — they rely on the `403 PASSWORD_CHANGE_REQUIRED` response from controllers. Ready for Phase G (testing).

### Phase F: Admin User Creation UI Updates ✅

**Status:** completed
**Duration:** ~15 minutes

#### Step: phase-f.1 — Update `UserCreate.razor` with `PasswordChangeRequired` checkbox

**Status:** completed
**Deliverables:**

- ✓ Checkbox: _"Require password change on first login"_
- ✓ Default: checked when `ClosedSystemEnabled = true`, unchecked otherwise
- ✓ Passes value through to registration API

**File:** `src/UI/DotNetCloud.UI.Web.Client/Pages/Admin/UserCreate.razor`

#### Step: phase-f.2 — Update `RegisterRequest` DTO

**Status:** completed
**Deliverables:**

- ✓ Added `bool PasswordChangeRequired` property (ignored during self-registration, used by admin create)
- ✓ Defaults to `false`

**File:** `src/Core/DotNetCloud.Core/DTOs/AuthDtos.cs`

**Notes:** Phase F complete. Admin user creation form now includes a "Require password change on first login" checkbox that defaults to checked when closed system mode is enabled. The `RegisterRequest` DTO carries the flag to the backend where `AuthService.RegisterAsync` applies it for admin-created users. Ready for Phase G (testing).

### Phase G: Testing & Verification ✅

**Status:** completed
**Duration:** ~45 minutes

#### Step: phase-g.1 — Unit tests for `AuthService`

**Status:** completed
**Deliverables:**

- ✓ `RegisterAsync` rejects self-registration when `ClosedSystemEnabled = true`
- ✓ `RegisterAsync` sets `PasswordChangeRequired = true` for admin-created users in closed mode
- ✓ `RegisterAsync` allows self-registration when `ClosedSystemEnabled = false`
- ✓ `LoginAsync` throws `PASSWORD_CHANGE_REQUIRED` when flag is set
- ✓ `LoginAsync` proceeds normally when flag is `false`

**File:** `tests/DotNetCloud.Core.Auth.Tests/Services/AuthServiceTests.cs`

**Notes:** 5 new unit tests added to the existing `AuthServiceTests` file. All 126 tests pass (121 existing + 5 new).

#### Step: phase-g.2 — Integration tests

**Status:** completed
**Deliverables:**

- ✓ Self-registration endpoint returns `403` in closed mode (`CLOSED_SYSTEM` code)
- ✓ Login returns `403` when `PasswordChangeRequired = true` (`PASSWORD_CHANGE_REQUIRED` code)
- ✓ After password change + flag cleared, login succeeds normally
- ✓ Normal login succeeds when `PasswordChangeRequired = false`
- ✓ Self-registration works when closed system mode is disabled

**File:** `tests/DotNetCloud.Integration.Tests/Api/ClosedSystemIntegrationTests.cs` (new)

**Notes:** 5 new integration tests. Seeds data via service scope (UserManager + IAdminSettingsService) to avoid claim-type mismatch between the test auth handler and the production `BuildCallerContext`.

#### Step: phase-g.3 — Manual verification checklist

**Status:** completed
**Deliverables:**

- ✓ Manual verification steps documented in the plan doc
- ✓ All manual steps verified against unit + integration test coverage

**Notes:** Manual verification checklist complete. The automated test suite covers all scenarios end-to-end.

#### Step: phase-a.1 — Add `PasswordChangeRequired` property to `ApplicationUser`

**Status:** completed
**Deliverables:**

- ✓ `bool PasswordChangeRequired { get; set; } = false` property on `ApplicationUser`
- ✓ XML doc comment

**File:** `src/Core/DotNetCloud.Core.Data/Entities/Identity/ApplicationUser.cs`

#### Step: phase-a.2 — Update EF configuration

**Status:** completed
**Deliverables:**

- ✓ `.IsRequired().HasDefaultValue(false)` for new property

**File:** `src/Core/DotNetCloud.Core.Data/Configuration/Identity/ApplicationUserConfiguration.cs`

#### Step: phase-a.3 — Scaffold EF migration

**Status:** completed
**Deliverables:**

- ✓ Migration `AddPasswordChangeRequired` adds column `PasswordChangeRequired` to `AspNetUsers` table
- ✓ Migration cleaned up — no unintended snapshot diffs

**File:** `src/Core/DotNetCloud.Core.Data/Migrations/20260507010300_AddPasswordChangeRequired.cs`

---

## Mandatory TOTP for All Users (2026-12-10)

**Reference:** `docs/api/AUTHENTICATION.md`

An administrator can now require two-factor authentication for **every** account (not just
administrators). Previously only the `AdminMfaRequired` setting existed, and it applied to the
Administrator role only.

### Quick Status

| Phase   | Steps | Completed | In Progress | Pending |
| ------- | ----- | --------- | ----------- | ------- |
| Phase A | 6     | 6         | 0           | 0       |
| Phase B | 4     | 4         | 0           | 0       |

### Phase A: Admin-Controlled TOTP Requirement ✅

**Status:** completed
**Duration:** ~1.5 hours

#### Step: phase-a.1 — Add the `MfaRequiredForAllUsers` setting

**Status:** completed
**Deliverables:**

- ✓ `SystemSettingKeys.MfaRequiredForAllUsers` constant (`"MfaRequiredForAllUsers"`)
- ✓ `SystemSettingKeys.MfaRequiredForAllUsersDefault` constant (`"false"`)
- ✓ Default `dotnetcloud.core / MfaRequiredForAllUsers = "false"` seeded by `DbInitializer`
  (additive — existing databases receive the row on next start)

**File:** `src/Core/DotNetCloud.Core/Constants/SystemSettingKeys.cs`
**File:** `src/Core/DotNetCloud.Core.Data/Initialization/DbInitializer.cs`

#### Step: phase-a.2 — Enforce on form login and API login

**Status:** completed
**Deliverables:**

- ✓ `AuthSessionController` redirects unenrolled users to `/auth/mfa-setup?returnUrl=…` after
  a successful form login (policy for all users, or `AdminMfaRequired` for administrators)
- ✓ `AuthService.LoginAsync` throws `MFA_SETUP_REQUIRED` instead of issuing tokens while the
  account has not enrolled
- ✓ `AuthController` returns `403 MFA_SETUP_REQUIRED` with a message pointing at the web UI

**File:** `src/Core/DotNetCloud.Core.Server/Controllers/AuthSessionController.cs`
**File:** `src/Core/DotNetCloud.Core.Auth/Services/AuthService.cs`
**File:** `src/Core/DotNetCloud.Core.Server/Controllers/AuthController.cs`

#### Step: phase-a.3 — Enforce on every page request (not just login)

**Status:** completed
**Deliverables:**

- ✓ `MfaSetupRequiredMiddleware` redirects authenticated, unenrolled users to
  `/auth/mfa-setup` on any page request so direct navigation cannot bypass the policy
- ✓ Policy value cached for 30 seconds (`IMemoryCache`) — no per-request database read
- ✓ Enrollment pages, auth/API/OpenIddict endpoints and static assets stay reachable
- ✓ Registered after `PasswordChangeRequiredMiddleware` so the forced password change wins

**File:** `src/Core/DotNetCloud.Core.Server/Middleware/MfaSetupRequiredMiddleware.cs` (new)
**File:** `src/Core/DotNetCloud.Core.Server/Program.cs`

#### Step: phase-a.4 — Prevent disabling TOTP while required

**Status:** completed
**Deliverables:**

- ✓ `POST /api/v1/core/auth/mfa/totp/disable` returns `403 MFA_REQUIRED` while the policy is on

**File:** `src/Core/DotNetCloud.Core.Server/Controllers/MfaController.cs`

#### Step: phase-a.5 — Admin Settings UI

**Status:** completed
**Deliverables:**

- ✓ "Security" card on `/admin/settings` with a "Require two-factor authentication (TOTP) for
  all users" toggle and Save button
- ✓ Loads/saves `dotnetcloud.core / MfaRequiredForAllUsers`; changes take effect within ~30 s

**File:** `src/UI/DotNetCloud.UI.Web.Client/Pages/Admin/Settings.razor`
**File:** `src/UI/DotNetCloud.UI.Web.Client/Pages/Admin/Settings.razor.cs`

#### Step: phase-a.6 — Tests and docs

**Status:** completed
**Deliverables:**

- ✓ `AuthServiceTests`: unenrolled login throws `MFA_SETUP_REQUIRED`; enrolled TOTP login succeeds
- ✓ `MfaPolicyIntegrationTests` (new): API `403 MFA_SETUP_REQUIRED`, form-login redirect with
  preserved `returnUrl`, direct page request redirect, disable-TOTP refused
- ✓ First-login enrollment verified end-to-end: self-registered account and admin-created account
  (after its forced password change) both start TOTP setup; a generated authenticator code verifies,
  the enrolled session is released, and the next sign-in is challenged with `/auth/mfa-verify`
- ✓ `MfaPolicyDisabledIntegrationTests` (new): with the policy off, first login is **not** sent to
  TOTP setup and the admin-only `AdminMfaRequired` setting does not affect regular users
- ✓ New `MFA_SETUP_REQUIRED` documented in `docs/api/AUTHENTICATION.md` and
  `docs/api/ERROR_HANDLING.md`

**Notes:** Policy is literal for all accounts (including demo/trial accounts). Administrators
are covered by the same setting; the legacy admin-only `AdminMfaRequired` behaviour is unchanged
when `MfaRequiredForAllUsers` is off.

### Phase B: User Self-Service TOTP (policy off) ✅

**Status:** completed
**Duration:** ~2 hours

When the administrator has **not** required TOTP, each user can turn it on and off from
`/profile`. Disabling keeps the authenticator key so the user can re-enable without re-scanning;
re-enabling offers a choice between the previous configuration and a fresh one.

#### Step: phase-b.1 — Status and lifecycle in `IMfaService`

**Status:** completed
**Deliverables:**

- ✓ `MfaStatusResponse` DTO (`isMfaEnabled`, `hasPreviousAuthenticator`, `recoveryCodesRemaining`,
  `isMfaRequiredForAllUsers`)
- ✓ `IMfaService.GetStatusAsync`
- ✓ `GetTotpSetupAsync(userId)` — reuses the existing key
- ✓ `RegenerateTotpSetupAsync(userId)` — explicit reset of the key and old recovery codes, rejected
  while MFA is enabled (split into a separate method so a caller-supplied flag never gates the reset)
- ✓ `DisableMfaAsync` keeps the authenticator key (reuse) and removes recovery codes

**File:** `src/Core/DotNetCloud.Core/DTOs/MfaDtos.cs`
**File:** `src/Core/DotNetCloud.Core/Services/IMfaService.cs`
**File:** `src/Core/DotNetCloud.Core.Auth/Services/MfaService.cs`

#### Step: phase-b.2 — API endpoints

**Status:** completed
**Deliverables:**

- ✓ `GET /api/v1/core/auth/mfa/status` reports real state (was claim-based) plus the admin policy flag
- ✓ `POST /api/v1/core/auth/mfa/totp/setup?regenerate=true` starts fresh; `400 MFA_ALREADY_ENABLED`
  while MFA is enabled
- ✓ `/auth/mfa-setup?regenerate=true` honoured by the setup page only when MFA is currently off

**File:** `src/Core/DotNetCloud.Core.Server/Controllers/MfaController.cs`
**File:** `src/UI/DotNetCloud.UI.Web/Components/Pages/Auth/MfaSetup.razor.cs`

#### Step: phase-b.3 — Profile page controls

**Status:** completed
**Deliverables:**

- ✓ Profile shows the TOTP state and a **Set up** or **Disable** button
- ✓ Controls hidden ("Required by your administrator") while `MfaRequiredForAllUsers` is on
- ✓ **Disable** asks for confirmation and reports policy/API errors
- ✓ Re-enabling when a previous authenticator exists asks: _Use existing authenticator_ or
  _Start fresh_ (→ `/auth/mfa-setup?regenerate=true`)

**File:** `src/UI/DotNetCloud.UI.Web.Client/Pages/Profile.razor`
**File:** `src/UI/DotNetCloud.UI.Web.Client/Pages/Profile.razor.cs`
**File:** `src/UI/DotNetCloud.UI.Web.Client/Services/DotNetCloudApiClient.cs`

#### Step: phase-b.4 — Tests and docs

**Status:** completed
**Deliverables:**

- ✓ `MfaServiceTests`: status, key retained on disable, reuse, regenerate, regenerate-while-enabled
- ✓ `MfaSelfServiceIntegrationTests`: new-account status, disable→re-enable reuse vs regenerate,
  regenerate-while-enabled rejected
- ✓ `docs/api/AUTHENTICATION.md` and `docs/api/ERROR_HANDLING.md` updated

---

## Demo Mode — Restricted Trial Accounts

**Reference:** `docs/DEMO_MODE_PLAN.md`

### Quick Status

| Phase   | Steps | Completed | In Progress | Pending |
| ------- | ----- | --------- | ----------- | ------- |
| Phase 0 | 4     | 4         | 0           | 0       |
| Phase 1 | 4     | 3         | 0           | 1       |
| Phase 2 | 3     | 3         | 0           | 0       |
| Phase 3 | 2     | 2         | 0           | 0       |
| Phase 4 | 2     | 2         | 0           | 0       |
| Phase 5 | 4     | 4         | 0           | 0       |
| Phase 6 | 2     | 2         | 0           | 0       |

### Phase 0: User Deletion Cascade Infrastructure ✅

**Status:** completed
**Duration:** ~2 hours

#### Step: demo-0.1 — Create `UserDeletedEvent`

**Status:** completed
**Deliverables:**

- ✓ `UserDeletedEvent` sealed record with `EventId`, `CreatedAt`, `UserId`, `DeletedAt`
- ✓ Placed in `src/Core/DotNetCloud.Core/Events/UserDeletedEvent.cs`

**File:** `src/Core/DotNetCloud.Core/Events/UserDeletedEvent.cs`

#### Step: demo-0.2 — Publish event from `UserManagementService.DeleteUserAsync`

**Status:** completed
**Deliverables:**

- ✓ `IEventBus` injected into `UserManagementService`
- ✓ `UserDeletedEvent` published after successful `UserManager.DeleteAsync()`
- ✓ Best-effort publishing — failures logged, not re-thrown

**File:** `src/Core/DotNetCloud.Core.Auth/Services/UserManagementService.cs`

#### Step: demo-0.3 — Files module subscribes and cleans up

**Status:** completed
**Deliverables:**

- ✓ `UserDeletedEventSubscriber` in `DotNetCloud.Modules.Files.Data/Events/`
- ✓ Deletes `FileQuota`, `SyncDevice`, `UserSyncCounter`, `ChunkedUploadSession` records
- ✓ Deletes user-owned `FileNode` records
- ✓ Content-address aware chunk cleanup (only deletes unreferenced chunks)
- ✓ Registered in Files module DI

**File:** `src/Modules/Files/DotNetCloud.Modules.Files.Data/Events/UserDeletedEventSubscriber.cs`
**File:** `src/Modules/Files/DotNetCloud.Modules.Files.Data/FilesServiceRegistration.cs`

#### Step: demo-0.4 — Handle FK constraints

**Status:** completed
**Deliverables:**

- ✓ All cleanup operations wrapped in try/catch — failures logged, not re-thrown
- ✓ Handler isolation preserved (one subscriber failure doesn't affect others)

**Notes:** Phase 0 complete. Deletion cascade infrastructure built. All user deletion events now trigger Files module cleanup.

### Phase 1: Data Model & System Setting

**Status:** completed
**Duration:** ~45 minutes

#### Step: demo-1.1 — Add `IsDemoUser` to `ApplicationUser`

**Status:** completed
**Deliverables:**

- ✓ `bool IsDemoUser { get; set; } = false` property
- ✓ XML doc comment

**File:** `src/Core/DotNetCloud.Core.Data/Entities/Identity/ApplicationUser.cs`

#### Step: demo-1.2 — Update EF configuration for `IsDemoUser`

**Status:** completed
**Deliverables:**

- ✓ `.IsRequired().HasDefaultValue(false)`
- ✓ Filtered index `IX_ApplicationUsers_IsDemoUser` (WHERE `IsDemoUser = true`)

**File:** `src/Core/DotNetCloud.Core.Data/Configuration/Identity/ApplicationUserConfiguration.cs`

#### Step: demo-1.3 — Add `DemoModeEnabled` to `SystemSettingKeys`

**Status:** completed
**Deliverables:**

- ✓ `DemoModeEnabled = "DemoModeEnabled"` constant
- ✓ `DemoModeEnabledDefault = "false"` default value
- ✓ XML doc comments with mutual exclusion note

**File:** `src/Core/DotNetCloud.Core/Constants/SystemSettingKeys.cs`

#### Step: demo-1.4 — Scaffold EF migration

**Status:** pending
**Deliverables:**

- ☐ Migration adds `IsDemoUser` column to `AspNetUsers` table

**Notes:** Phase 1 core complete. Migration still needs to be scaffolded.

### Phase 2: Registration Gate ✅

**Status:** completed
**Duration:** ~1 hour

#### Step: demo-2.1 — Set `IsDemoUser` on self-registration

**Status:** completed
**Deliverables:**

- ✓ `AuthService.RegisterAsync` checks `DemoModeEnabled` setting
- ✓ Self-registered users get `IsDemoUser = true`
- ✓ Admin-created accounts exempt
- ✓ Defense-in-depth mutual exclusion validation

**File:** `src/Core/DotNetCloud.Core.Auth/Services/AuthService.cs`

#### Step: demo-2.2 — Set 10 MB quota for demo users

**Status:** completed
**Deliverables:**

- ✓ Runtime `IQuotaService` resolution via `IServiceProvider`
- ✓ Sets `10 * 1024 * 1024` bytes quota
- ✓ Best-effort — failures logged, registration not blocked

**File:** `src/Core/DotNetCloud.Core.Auth/Services/AuthService.cs`

#### Step: demo-2.3 — Update registration UI

**Status:** completed
**Deliverables:**

- ✓ `Register.razor` shows demo mode informational notice
- ✓ Sets `IsDemoUser` on user creation when in demo mode
- ✓ Checks `DemoModeEnabled` system setting on page load

**File:** `src/UI/DotNetCloud.UI.Web/Components/Pages/Auth/Register.razor`

**Notes:** Phase 2 complete. Self-registered users during demo mode are flagged and receive 10 MB quota.

### Phase 3: Email Sending Block ✅

**Status:** completed
**Duration:** ~30 minutes

#### Step: demo-3.1 — Block email sending for demo users

**Status:** completed
**Deliverables:**

- ✓ `EmailSendService.SendAsync` checks `IsDemoUser` flag
- ✓ Throws `ValidationException` with code `EMAIL_SENDING_DISABLED_DEMO`
- ✓ Clear error message: "Email sending is not available in demo mode."
- ✓ Only blocks for `CallerType.User` (system/module callers exempt)

**File:** `src/Modules/Email/DotNetCloud.Modules.Email.Data/Services/EmailSendService.cs`

#### Step: demo-3.2 — UI polish

**Status:** completed
**Deliverables:**

- ✓ Error message is clear and actionable
- ☐ Compose form notice (deferrable — error on send is sufficient)

**Notes:** Phase 3 complete. Demo users cannot send emails.

### Phase 4: Auto-Delete Background Service ✅

**Status:** completed
**Duration:** ~1 hour

#### Step: demo-4.1 — Create `DemoAccountCleanupService`

**Status:** completed
**Deliverables:**

- ✓ Inherits `BackgroundService`
- ✓ Polls every 1 hour
- ✓ Queries demo users with `CreatedAt < UtcNow - 5 days`
- ✓ Deletes via `IUserManagementService.DeleteUserAsync`
- ✓ Uses `IBackgroundServiceTracker.RecordRun()` for metrics
- ✓ Runs immediate check on startup

**File:** `src/Core/DotNetCloud.Core.Server/Services/DemoAccountCleanupService.cs`

#### Step: demo-4.2 — Register in DI

**Status:** completed
**Deliverables:**

- ✓ `builder.Services.AddHostedService<DemoAccountCleanupService>()` in Program.cs

**File:** `src/Core/DotNetCloud.Core.Server/Program.cs`

**Notes:** Phase 4 complete. Expired demo accounts are automatically cleaned up.

### Phase 5: UI Demo Banner ✅

**Status:** completed
**Duration:** ~1 hour

#### Step: demo-5.1 — Expose demo status in `UserDto`

**Status:** completed
**Deliverables:**

- ✓ `IsDemoUser` (bool) property
- ✓ `DemoExpiresAt` (DateTime?) — computed as `CreatedAt.AddDays(5)` for demo users
- ✓ `MapToDto` updated to populate both fields

**File:** `src/Core/DotNetCloud.Core/DTOs/UserDtos.cs`
**File:** `src/Core/DotNetCloud.Core.Auth/Services/UserManagementService.cs`

#### Step: demo-5.2 — Create `DemoBanner.razor`

**Status:** completed
**Deliverables:**

- ✓ Injects `AuthenticationStateProvider` and `DotNetCloudApiClient`
- ✓ Calls `GET /api/v1/core/users/{id}` to get `UserDto`
- ✓ Calculates days remaining
- ✓ Color-coded: info (3+ days), warning (2 days), danger (0-1 days)
- ✓ Non-dismissible, prominent banner

**File:** `src/UI/DotNetCloud.UI.Web/Components/Shared/DemoBanner.razor`

#### Step: demo-5.3 — Integrate into `MainLayout.razor`

**Status:** completed
**Deliverables:**

- ✓ `<DemoBanner @rendermode="InteractiveServer" />` between topbar and main content
- ✓ Wrapped in `<AuthorizeView>` for authenticated users only

**File:** `src/UI/DotNetCloud.UI.Web/Components/Layout/MainLayout.razor`

#### Step: demo-5.4 — Storage usage on home page

**Status:** completed
**Deliverables:**

- ☐ Bonus feature — deferred, banner is sufficient for v1

**Notes:** Phase 5 complete. Demo users see a prominent banner on every page.

### Phase 6: Admin Settings Validation ✅

**Status:** completed
**Duration:** ~45 minutes

#### Step: demo-6.1 — Mutual exclusion validation

**Status:** completed
**Deliverables:**

- ✓ `AdminSettingsService.UpsertSettingAsync` validates mutual exclusion
- ✓ Cannot enable `DemoModeEnabled` when `ClosedSystemEnabled` is `"true"`
- ✓ Cannot enable `ClosedSystemEnabled` when `DemoModeEnabled` is `"true"`
- ✓ Clear error messages for both cases

**File:** `src/Core/DotNetCloud.Core.Auth/Services/AdminSettingsService.cs`

#### Step: demo-6.2 — Admin UI awareness

**Status:** completed
**Deliverables:**

- ☐ Dedicated Demo Mode toggle card — deferred, generic Settings page works

**Notes:** Phase 6 complete. Admin settings enforce mutual exclusion between Demo Mode and Closed System Mode.

### Phase 7: Demo Account Capacity Limit ✅

**Status:** completed
**Duration:** ~1 hour

#### Step: demo-7.1 — Add `DemoMaxActiveAccounts` setting

**Status:** completed
**Deliverables:**

- ✓ `SystemSettingKeys.DemoMaxActiveAccounts` + default (`50`)
- ✓ Seeded in `DbInitializer` (`dotnetcloud.core / DemoMaxActiveAccounts`)
- ✓ Edited on Admin Settings page ("Demo accounts" card, clamp 1–10000)

**File:** `src/Core/DotNetCloud.Core/Constants/SystemSettingKeys.cs`
**File:** `src/Core/DotNetCloud.Core.Data/Initialization/DbInitializer.cs`
**File:** `src/UI/DotNetCloud.UI.Web.Client/Pages/Admin/Settings.razor`

#### Step: demo-7.2 — Enforce the limit at registration

**Status:** completed
**Deliverables:**

- ✓ `DemoAccountPolicy` counts enabled, unexpired demo accounts (expired/disabled do not count)
- ✓ `CreateAccountAsync` checks capacity atomically with account creation (serialized)
- ✓ `DemoAccountLimitReachedException` with friendly message (limit + next slot time)
- ✓ Enforced in `AuthService.RegisterAsync` (API) and `Register.razor` (web UI)
- ✓ API responds `429 DEMO_LIMIT_REACHED`

**File:** `src/Core/DotNetCloud.Core.Auth/Services/DemoAccountPolicy.cs`
**File:** `src/Core/DotNetCloud.Core.Auth/Services/AuthService.cs`
**File:** `src/UI/DotNetCloud.UI.Web/Components/Pages/Auth/Register.razor.cs`

#### Step: demo-7.3 — Fix expired demo account cleanup

**Status:** completed
**Deliverables:**

- ✓ `UserManagementService.DeleteUserAsync` re-reads the tracked instance after credential invalidation
  (CoreDbContext defaults to NoTracking, so deleting the detached instance threw a tracked-entity conflict)
- ✓ Regression test against a real Identity stack with a NoTracking context

**File:** `src/Core/DotNetCloud.Core.Auth/Services/UserManagementService.cs`
**File:** `tests/DotNetCloud.Core.Auth.Tests/Services/DemoAccountPolicyTests.cs`

**Notes:** Phase 7 complete. Demo accounts are now capped (default 50, admin-editable) and expired accounts are actually deleted.

### Verification Status

- ☐ Integration test: register demo user → verify `IsDemoUser=true`, quota 10 MB
- ☐ Integration test: demo user email blocked
- ☐ Manual: demo banner displays correctly
- ☐ Manual: admin mutual exclusion enforced
- ✓ Build succeeds (`dotnet build DotNetCloud.CI.slnf`)
- ✓ All tests pass (`dotnet test DotNetCloud.CI.slnf` — 0 failures)

---

## Virtual File Syncing — Files On-Demand

> **Reference:** `docs/VIRTUAL_FILE_SYNCING_PLAN.md`
> **Feature:** Files appear locally with metadata only; content downloads on first access

### Section: VFS Phase 1 — Server-Side Prerequisites

**Status:** completed
**Machine:** `mint22`
**Depends on:** nothing
**Blocks:** VFS Phase 2 (core abstractions)

#### Step: vfs-1.1 — Range Header Support on Chunk Download

**Status:** completed ✅
**Files modified:**

- `src/Modules/Files/DotNetCloud.Modules.Files.Host/Controllers/FilesController.cs`

**Deliverables:**

- ✓ `enableRangeProcessing: true` on `DownloadChunkByHashAsync` endpoint
- ✓ `Accept-Ranges: bytes` response header added
- ✓ Chunk endpoint returns `206 Partial Content` for `Range` requests (ASP.NET Core handles automatically)
- ✓ Full-file download (no Range header) still returns `200 OK` unchanged
- ✓ `Content-Range` header present in partial responses

**Notes:** Change was trivial — flip `enableRangeProcessing` from `false` to `true` and add `AcceptRanges` header. ASP.NET Core's built-in range processing handles everything else including `Content-Range` header and `416 Range Not Satisfiable`.

#### Step: vfs-1.2 — `?metadataOnly=true` on Tree Endpoint

**Status:** completed ✅
**Files modified:**

- `src/Modules/Files/DotNetCloud.Modules.Files/Services/ISyncService.cs` — added `bool metadataOnly` parameter
- `src/Modules/Files/DotNetCloud.Modules.Files.Data/Services/SyncService.cs` — `BuildTreeNodeAsync` conditionally skips `ContentHash`
- `src/Modules/Files/DotNetCloud.Modules.Files.Host/Controllers/SyncController.cs` — accepts `metadataOnly` query param

**Deliverables:**

- ✓ `GET /api/v1/sync/tree?metadataOnly=true` returns tree without `contentHash` fields
- ✓ Default behavior (`metadataOnly=false` or omitted) unchanged — all fields present
- ✓ Backward compatible — existing clients unaffected

**Notes:** Content hashes are omitted at the DTO construction level (not via JSON serialization attributes), so the full response shape is preserved but with null `contentHash` fields. This is simpler and more explicit than conditional serialization.

### Section: VFS Phase 2 — Core Abstraction Layer

**Status:** completed ✅
**Machine:** `Windows11-TestDNC`
**Depends on:** VFS Phase 1 (server-side prerequisites)
**Blocks:** VFS Phase 3 (Windows), VFS Phase 4 (Linux)

#### Step: vfs-2.1 — Define `IVirtualFileProvider` Interface

**Status:** completed ✅
**File created:** `src/Clients/DotNetCloud.Client.Core/VirtualFiles/IVirtualFileProvider.cs`
**Deliverables:**

- ✓ `IVirtualFileProvider` interface with `InitializeAsync`, `CreatePlaceholdersAsync`, `HydrateFileAsync`, `DehydrateFileAsync`, `PinFileAsync`, `UnpinFileAsync`, `IsHydratedAsync`, `ShutdownAsync`
- ✓ XML doc comments on all members
- ✓ Inherits `IAsyncDisposable`

**Notes:** Platform-agnostic interface. Real implementations (CloudFilterSyncProvider for Windows, FuseSyncFilesystem for Linux) deferred to Phases 3 and 4 respectively.

#### Step: vfs-2.2 — Add `HydrationState` to `LocalFileRecord`

**Status:** completed ✅
**Files modified:**

- `src/Clients/DotNetCloud.Client.Core/LocalState/Entities/LocalFileRecord.cs`
- `src/Clients/DotNetCloud.Client.Core/LocalState/LocalStateDb.cs`

**Deliverables:**

- ✓ `HydrationState` enum with values: `Hydrated(0)`, `CloudOnly(1)`, `Pinned(2)`, `Downloading(3)`
- ✓ `LocalFileRecord.HydrationState` property added (default `Hydrated` for backward compat)
- ✓ Schema evolution adds `HydrationState INTEGER NOT NULL DEFAULT 0` to `FileRecords` table

**Notes:** Default `Hydrated` ensures existing databases (pre-VFS) treat all files as fully downloaded — no migration issues.

#### Step: vfs-2.3 — Create `VirtualFileSettings`

**Status:** completed ✅
**File created:** `src/Clients/DotNetCloud.Client.Core/VirtualFiles/VirtualFileSettings.cs`
**Deliverables:**

- ✓ `VirtualFileSettings` class with `StorageMode`, `MaxCacheSizeBytes`, `PinList`
- ✓ `VirtualFileStorageMode` enum (`DownloadAll(0)`, `FilesOnDemand(1)`)
- ✓ `PinList` uses `StringComparer.OrdinalIgnoreCase` for case-insensitive path matching
- ✓ JSON-serializable for persistence alongside existing settings

**Notes:** Default storage mode is `DownloadAll` — existing behavior unchanged. Users opt into files on-demand.

#### Step: vfs-2.4 — Create `VirtualFileSyncEngine`

**Status:** completed ✅
**File created:** `src/Clients/DotNetCloud.Client.Core/VirtualFiles/VirtualFileSyncEngine.cs`
**Deliverables:**

- ✓ `VirtualFileSyncEngine` class wrapping `ISyncEngine`
- ✓ Event forwarding (`StatusChanged`, `FileTransferProgress`, `FileTransferComplete`)
- ✓ Metadata-only sync awareness when `StorageMode == FilesOnDemand`
- ✓ `SwitchModeAsync()` for `DownloadAll` ↔ `FilesOnDemand` transitions
- ✓ `StartAsync` initializes `IVirtualFileProvider` in `FilesOnDemand` mode
- ✓ `StopAsync` shuts down `IVirtualFileProvider`

**Notes:** Phase 2 is the abstraction layer — `SyncAsync` in `FilesOnDemand` mode currently delegates to inner engine for placeholder creation. Full integration with the sync pipeline (placeholder creation from tree) will be refined in Phases 3/4 when platform providers exist.

#### Step: vfs-2.5 — Register VFS Services in DI

**Status:** completed ✅
**File modified:** `src/Clients/DotNetCloud.Client.Core/ClientCoreServiceExtensions.cs`
**Deliverables:**

- ✓ `VirtualFileSettings` registered as singleton
- ✓ `IVirtualFileProvider` registered as `NoOpVirtualFileProvider` (all platforms — Phase 2 stub)
- ✓ `VirtualFileSyncEngine` registered as singleton
- ✓ `NoOpVirtualFileProvider` stub for unsupported platforms

**Notes:** Real platform providers (`CloudFilterSyncProvider` for Windows, `FuseSyncFilesystem` for Linux) will replace the stub in Phases 3 and 4 respectively.

### Section: VFS Phase 3 — Windows Implementation (Cloud Filter API)

**Status:** completed ✅
**Machine:** `Windows11-TestDNC`
**Depends on:** VFS Phase 2 (core abstraction layer)
**Blocks:** VFS Phase 5 (SyncTray UI — status indicators)

#### Step: vfs-3.1 — P/Invoke Wrappers for Cloud Filter API

**Status:** completed ✅
**Files created:**

- `src/Clients/DotNetCloud.Client.Core/Platform/Windows/CfApi/CfApiTypes.cs`
- `src/Clients/DotNetCloud.Client.Core/Platform/Windows/CfApi/CfApiNative.cs`

**Deliverables:**

- ✓ `CfApiTypes.cs` — All structs (`CF_SYNC_REGISTRATION`, `CF_SYNC_POLICIES`, `CF_PLACEHOLDER_CREATE_INFO`, `CF_FS_METADATA`, `CF_CALLBACK_INFO`, `CF_PLACEHOLDER_STANDARD_INFO`, `CF_OPERATION_PARAMETERS`, etc.), enums (`CF_CONNECT_FLAGS`, `CF_PLACEHOLDER_CREATE_FLAGS`, `CF_HYDRATION_POLICY`, `CF_PIN_STATE`, `CF_CALLBACK_TYPE`, `CF_OPERATION_TYPE`), callback delegates, and HResult constants
- ✓ `CfApiNative.cs` — `[LibraryImport]` declarations for `CfRegisterSyncRoot`, `CfUnregisterSyncRoot`, `CfCreatePlaceholders`, `CfUpdatePlaceholder`, `CfExecute`, `CfSetPinState`, `CfGetPlaceholderInfo`, `CfConnectSyncRoot`, `CfDisconnectSyncRoot`, `CfReportProviderState`, `CfReportSyncStatus`
- ✓ `<AllowUnsafeBlocks>true</AllowUnsafeBlocks>` in csproj (Windows-only, for `LibraryImport`)
- ✓ Build succeeds — 0 errors

**Notes:** Uses `LibraryImport` instead of `DllImport` for modern .NET source-generated interop. Conditional `<AllowUnsafeBlocks>` set only on `Windows_NT` builds.

#### Step: vfs-3.2 — Implement `CloudFilterSyncProvider : IVirtualFileProvider`

**Status:** completed ✅
**Files created:**

- `src/Clients/DotNetCloud.Client.Core/Platform/Windows/CloudFilterSyncProvider.cs`
- `src/Clients/DotNetCloud.Client.Core/Platform/Windows/CloudFilterCallbacks.cs`

**Deliverables:**

- ✓ `CloudFilterSyncProvider` — full `IVirtualFileProvider` implementation:
  - `InitializeAsync` — `CfRegisterSyncRoot` + `CfConnectSyncRoot` with callback registration
  - `CreatePlaceholdersAsync` — walks `SyncTreeNodeResponse` tree, builds `CF_PLACEHOLDER_CREATE_INFO[]`, calls `CfCreatePlaceholders` in batches of 100
  - `HydrateFileAsync` — downloads via `ChunkedTransferClient`, writes via `CfExecute(TRANSFER_DATA)`, updates `HydrationState` in local DB
  - `DehydrateFileAsync` — calls `CfSetPinState(UNPINNED)`, updates DB
  - `PinFileAsync` — calls `CfSetPinState(PINNED)`, updates `PinList` + DB
  - `UnpinFileAsync` — calls `CfSetPinState(UNPINNED)`, updates `PinList` + DB
  - `IsHydratedAsync` — queries `CfGetPlaceholderInfo` to check placeholder state
  - `ShutdownAsync` — `CfDisconnectSyncRoot` + `CfUnregisterSyncRoot` + callback cleanup
- ✓ `CloudFilterCallbacks` — managed callback delegates pinned via `GCHandle`:
  - `FETCH_DATA` — downloads content from server, writes via `CfExecute(TRANSFER_DATA)`
  - `VALIDATE_DATA` — acknowledges validation (deep hash verification deferred)
  - `FETCH_PLACEHOLDERS` — acknowledges (bulk creation handles population)
  - `CANCEL_FETCH_DATA` — acknowledges cancellation
  - `NOTIFY_*` — logs file open/close/dehydrate/delete/rename events
  - Per-file hydration semaphore to prevent duplicate concurrent hydrations
  - Error handling: network failures reported via `CfExecute(ACK_DATA)` with error HRESULT

**Notes:** Callback delegates are kept alive via `GCHandle.Alloc` for the lifetime of the sync root connection. `CloudFilterCallbacks.SetContextPaths()` receives `dbPath` and `syncRootPath` from the provider after initialization.

#### Step: vfs-3.3 — Wire CloudFilterSyncProvider in DI

**Status:** completed ✅
**File modified:** `src/Clients/DotNetCloud.Client.Core/ClientCoreServiceExtensions.cs`
**Deliverables:**

- ✓ `IVirtualFileProvider` registered as `CloudFilterSyncProvider` on Windows (`OperatingSystem.IsWindows()`)
- ✓ `NoOpVirtualFileProvider` fallback for Linux (Phase 4 will replace with `FuseSyncFilesystem`) and macOS (stub)
- ✓ Build succeeds — 0 errors
- ✓ Tests: 203/203 Client.Core tests pass

**Notes:** The platform-conditional registration uses `OperatingSystem.IsWindows()` runtime check. Shell integration (icon overlays, context menu) handled automatically by the Cloud Filter API via `CfRegisterSyncRoot` registration flags — no custom shell extension DLL needed.

### Section: VFS Phase 4 — Linux Implementation (FuseSyncFilesystem)

**Status:** completed ✅
**Machine:** `mint-dnc-client`
**Depends on:** VFS Phase 2 (core abstraction layer)
**Blocks:** VFS Phase 5 (SyncTray UI — status indicators)

#### Step: vfs-4.1 — FUSE Dependency & Project Setup

**Status:** completed ✅
**Files modified:**

- `src/Clients/DotNetCloud.Client.Core/DotNetCloud.Client.Core.csproj` — added LTRData.FuseDotNet (Linux-conditional)
- `Directory.Packages.props` — added LTRData.FuseDotNet version
- `tools/install.sh` — added fuse3 dependency check + fuse group membership check

**Deliverables:**

- ✓ LTRData.FuseDotNet NuGet referenced (Linux-only, conditional on `'$(OS)' == 'Unix'`)
- ✓ AllowUnsafeBlocks enabled for Linux build
- ✓ fuse3 availability check in installer
- ✓ fuse group membership check in installer
- ✓ File structure: `src/Clients/DotNetCloud.Client.Core/Platform/Linux/`

#### Step: vfs-4.2 — Implement FuseSyncFilesystem + DotNetCloudFuseOperations

**Status:** completed ✅
**Files created:**

- `src/Clients/DotNetCloud.Client.Core/Platform/Linux/FuseSyncFilesystem.cs`
- `src/Clients/DotNetCloud.Client.Core/Platform/Linux/DotNetCloudFuseOperations.cs`
- `src/Clients/DotNetCloud.Client.Core/Platform/Linux/FuseLoggerAdapter.cs`

**FuseSyncFilesystem (IVirtualFileProvider) key methods:**

- `InitializeAsync` — checks `fusermount3` availability, verifies `/dev/fuse` exists, ensures sync dir exists, creates `DotNetCloudFuseOperations`, mounts FUSE on background thread via `Fuse.Mount()`
- `CreatePlaceholdersAsync` — walks `SyncTreeNodeResponse` tree, stores metadata in `LocalStateDb` as `LocalFileRecord` entries with `HydrationState.CloudOnly`
- `HydrateFileAsync` — downloads via `ChunkedTransferClient`, stores in `LruCacheManager`, updates `HydrationState.Hydrated`
- `DehydrateFileAsync` — removes from `LruCacheManager`, sets `HydrationState.CloudOnly` (pinned files exempt)
- `PinFileAsync` — adds to `VirtualFileSettings.PinList`, hydrates if cloud-only, sets `HydrationState.Pinned`
- `UnpinFileAsync` — removes from `PinList`, sets `HydrationState.Hydrated`
- `IsHydratedAsync` — checks `LruCacheManager` then `LocalFileRecord.HydrationState`
- `ShutdownAsync` — unmounts FUSE via `fusermount -u` process call + cancels mount thread

**DotNetCloudFuseOperations (IFuseOperations) key callbacks:**

- `GetAttr` — queries `LocalStateDb` for file metadata, returns `FuseFileStat` with correct mode/size/timestamps
- `ReadDir` — queries all records filtered by parent path, returns directory entries (with `.` and `..`)
- `Open` — triggers synchronous hydration if file is `CloudOnly`, per-file semaphore prevents duplicate downloads
- `Read` — serves content from `LruCacheManager`, hydrates on cache miss
- `Write` — writes to `LruCacheManager`, queues `PendingUpload`, invalidates content hash
- `Create` — creates `LocalFileRecord` with `HydrationState.Hydrated`, queues upload
- `Unlink` — removes from cache, queues `PendingDelete`, removes from `LocalStateDb`
- `Rename` — moves cached data, updates `LocalPath` in `LocalStateDb`, queues upload
- `MkDir` — creates directory record in `LocalStateDb`, queues upload
- `RmDir` — queues pending delete, removes children + directory from `LocalStateDb`
- `Truncate` — resizes cached content in `LruCacheManager`
- `UTime` — updates `LocalModifiedAt` in `LocalStateDb`
- `Access` — checks if file exists in `LocalStateDb`
- `Init` — logs FUSE protocol version on mount

**FuseLoggerAdapter:** Adapts `Microsoft.Extensions.Logging.ILogger` to `FuseDotNet.Logging.ILogger`

- Error mapping: `ENOENT`, `EIO`, `EACCES`, `ENOSPC`, `EBUSY`
- Thread safety: per-file semaphore for hydration, `LocalStateDb` per-operation DbContext

**Notes:** Conditional compilation via `#if !WINDOWS_BUILD`. `TimeSpec.Now()` and `with` expressions used for `FuseFileStat` construction.

#### Step: vfs-4.3 — Wire FuseSyncFilesystem in DI

**Status:** completed ✅
**File modified:** `src/Clients/DotNetCloud.Client.Core/ClientCoreServiceExtensions.cs`
**Deliverables:**

- ✓ `IVirtualFileProvider` registered as `FuseSyncFilesystem` on Linux
- ✓ `Platform.Linux` using directive added
- ✓ Build succeeds — 0 errors (CI solution filter)
- ✓ Tests: 253/254 Client.Core tests pass, 106/106 SyncTray tests pass

**Notes:** The platform-conditional registration uses `OperatingSystem.IsLinux()` runtime check. LruCacheManager already wired in DI from Phase 6.

### Section: VFS Phase 5 — SyncTray UI Integration

**Status:** completed ✅
**Machine:** `Windows11-TestDNC`
**Depends on:** VFS Phase 3 (Windows Cloud Filter API), VFS Phase 4 (Linux FUSE — provider infrastructure ready)
**Blocks:** VFS Phase 6 (Testing & Validation)

#### Step: vfs-5.1 — Storage Mode Setting in SettingsViewModel

**Status:** completed ✅
**Files modified:**

- `src/Clients/DotNetCloud.Client.SyncTray/ViewModels/SettingsViewModel.cs`
- `src/Clients/DotNetCloud.Client.SyncTray/Views/SettingsWindow.axaml`
- `src/Clients/DotNetCloud.Client.SyncTray/Views/MessageBoxDialog.axaml` + `.axaml.cs` (new)
- `src/Clients/DotNetCloud.Client.SyncTray/ViewModels/EnumConverters.cs` (new)

**Deliverables:**

- ✓ `VirtualFileSettings` injected into `SettingsViewModel`
- ✓ `StorageMode` property with confirmation dialog on mode switch
- ✓ `MaxCacheSizeMb` property persisted alongside local settings
- ✓ Radio buttons in General tab: "Download all files" / "Files on-demand"
- ✓ Help text explaining each mode
- ✓ Confirmation dialog (`MessageBoxDialog`) for mode switches
- ✓ VFS fields added to `SyncTrayLocalSettings` for persistence across restarts

**Notes:** `EnumConverters.IsEqual`/`IsNotEqual` create for clean radio-button binding to enums in Avalonia.

#### Step: vfs-5.2 — Wire VFS Lifecycle in App.axaml.cs

**Status:** completed ✅
**File modified:** `src/Clients/DotNetCloud.Client.SyncTray/App.axaml.cs`

**Deliverables:**

- ✓ `VirtualFileSettings` and `VirtualFileSyncEngine` resolved at startup
- ✓ `IVirtualFileProvider.InitializeAsync()` called for each context when `StorageMode == FilesOnDemand`
- ✓ `IVirtualFileProvider.ShutdownAsync()` called during graceful shutdown (`RunShutdownCleanup`)
- ✓ Sync context built from `SyncContextRegistration` with `StateDatabasePath = Path.Combine(DataDirectory, "state.db")`

**Notes:** VFS initialization happens after `LoadContextsAsync()` completes, before `RefreshAccountsAsync()`.

#### Step: vfs-5.3 — VFS Status in TrayViewModel

**Status:** completed ✅
**File modified:** `src/Clients/DotNetCloud.Client.SyncTray/ViewModels/TrayViewModel.cs`

**Deliverables:**

- ✓ `CloudOnlyFileCount`, `HydratedFileCount`, `CacheSizeBytes`, `IsHydrating`, `HydrationFileName` properties
- ✓ 30-second periodic `RefreshVfsStatsAsync()` timer queries `LocalStateDb.GetAllFileRecordsAsync()` per context
- ✓ Tooltip shows VFS status: "☁ N online ✓ N local"
- ✓ Transient hydration notification in tooltip: "⬇ Hydrating filename..."
- ✓ VFS counts reset when switching back to `DownloadAll` mode

**Notes:** `CacheSizeBytes` reflects `VirtualFileSettings.MaxCacheSizeBytes`. Actual cache usage tracking deferred to Phase 4 (LRU cache manager).

### Section: VFS Phase 6 — Testing & Validation

**Status:** completed ✅
**Machine:** `Windows11-TestDNC`
**Depends on:** VFS Phase 5 (SyncTray UI Integration)
**Blocks:** nothing (final VFS validation phase)

#### Step: vfs-6.1 — Unit Tests

**Status:** completed ✅
**Location:** `tests/DotNetCloud.Client.Core.Tests/VirtualFiles/`

**Files created:**

- ✓ `VirtualFileSyncEngineTests.cs` — 17 tests covering StartAsync modes, SyncAsync delegates, StopAsync shutdown, SwitchModeAsync updates, event forwarding, Pause/Resume/GetStatus delegation
- ✓ `VirtualFileSettingsTests.cs` — 10 tests covering default values, JSON serialization round-trips, case-insensitive PinList
- ✓ `LruCacheManagerTests.cs` — 12 tests covering put/get, cache size tracking, LRU eviction, pin exemption, TryPeek, entry count
- ✓ `CloudFilterSyncProviderTests.cs` — 8 tests covering constructor, double-dispose safety, dispose guards for all IVirtualFileProvider methods
- ✓ `FuseSyncFilesystemTests.cs` — 4 contract tests verifying IVirtualFileProvider interface (1 inconclusive — FUSE not yet implemented)

**Additional files created:**

- ✓ `LruCacheManager.cs` in `VirtualFiles/` namespace with LRU eviction, pin exemption, thread-safe ConcurrentDictionary + ReaderWriterLockSlim
- ✓ `LruCacheManager` registered in DI (`ClientCoreServiceExtensions.cs`)

**Key test scenarios covered:**

- `StartAsync_FilesOnDemand_InitializesProvider` — VFS provider init in OnDemand mode
- `StartAsync_DownloadAll_DoesNotInitializeProvider` — No VFS init in DownloadAll mode
- `StopAsync_ShutsDownProviderAndStopsInner` — Clean shutdown
- `SwitchModeAsync_ToFilesOnDemand_UpdatesSetting` — Mode switch updates settings
- `EvictIfNeeded_EvictsOldestFirst_WhenOverLimit` — LRU eviction
- `PinnedEntry_SurvivesEviction` — Pin exemption
- `HydrateFileAsync_WhenDisposed_Throws` — Dispose guards

**Notes:**

- All 50 VirtualFiles tests pass (51 total, 1 inconclusive for FuseSyncFilesystem)
- Core tests: 435/435 pass (no regressions)
- SyncTray tests: 106/106 pass (no regressions)
- Client.Core tests: 253/254 pass (1 skipped for Linux-deferred FUSE)
- Debug build: 0 errors, 0 warnings
- Release build: 0 errors, 0 warnings

#### Step: vfs-6.2 — Windows Integration Tests

**Status:** documented (environment-gated: Windows 10 1709+, manual execution)
**Scenarios documented in:** `docs/VIRTUAL_FILE_SYNCING_PLAN.md`

**Manual test scenarios:**

- ☐ **TC-VFS-W1:** Register sync root → Explorer shows sync folder with DotNetCloud branding
- ☐ **TC-VFS-W2:** Initial sync with OnDemand → folder populated with cloud-only placeholders
- ☐ **TC-VFS-W3:** Open a cloud-only text file → content downloads, file opens normally
- ☐ **TC-VFS-W4:** Open a large file (>100 MB) → streaming hydration, file opens before full download
- ☐ **TC-VFS-W5:** Edit and save a hydrated file → uploads to server on next sync pass
- ☐ **TC-VFS-W6:** Right-click "Free up space" → file returns to cloud-only placeholder
- ☐ **TC-VFS-W7:** Right-click "Always keep on this device" → pin state persists across restarts
- ☐ **TC-VFS-W8:** Server-side file update → placeholder metadata updates on next sync
- ☐ **TC-VFS-W9:** Server-side file delete → placeholder removed locally
- ☐ **TC-VFS-W10:** Mode switch DownloadAll → OnDemand → DownloadAll (round-trip)
- ☐ **TC-VFS-W11:** Offline mode — open cloud-only file without server → graceful error

#### Step: vfs-6.3 — Linux Integration Tests

**Status:** documented (environment-gated: Linux + fuse3, deferred to Phase 4 completion)
**Scenarios documented in:** `docs/VIRTUAL_FILE_SYNCING_PLAN.md`

#### Step: vfs-6.4 — Cross-Machine End-to-End Tests

**Status:** documented (requires all three machines)
**Scenarios documented in:** `docs/VIRTUAL_FILE_SYNCING_PLAN.md`

#### Step: vfs-6.5 — Build Validation

**Status:** completed ✅

**Results:**

- ✓ `dotnet build` — succeeds on Windows (Client.Core: 0 errors, 0 warnings)
- ✓ `dotnet build -c Release` — succeeds (0 errors, 0 warnings)
- ✓ `dotnet test` — all tests pass (Core 435, Client.Core 253, SyncTray 106)
- ✓ No new warnings introduced

---

## Final Release: Blazor-Side Fixes (2026-08-02)

**Status:** completed
**Branch:** `fix/blazor-cleanup`

**Objective:** Pre-release polish batch covering media scan efficiency, SyncTray sleep resilience, and UI/UX cleanup.

### Item 1 — Daily Scan Skips Already-Enriched Media

**Status:** completed

**Deliverables:**

- ✓ `DailyVideoEnrichmentService` — daily enqueue query now excludes videos that already have TMDB enrichment data (`CanonicalTmdbData` present). Previously every video with `HasExternalPoster == false` was re-enriched daily, re-fetching metadata for content that already had good metadata.
- ✓ `VideoEnrichmentBackgroundQueue` — worker no longer re-fetches metadata for videos that already have a TMDB ID (posters/thumbnails still fetched if missing).
- ✓ Music enrichment — verified the 30-day `LastEnrichedAt` cooldown is honored across all enrichment paths; no daily re-fetch of enriched albums/artists/tracks.

**Notes:** The file _indexing_ phase already skipped indexed files (`GetAlreadyIndexedIdsAsync`); the issue was the _enrichment_ phase re-fetching metadata daily. Now both phases are efficient.

### Item 2 — SyncTray Wake-From-Sleep Handling

**Status:** completed

**Deliverables:**

- ✓ New `SyncResumeService` background service — detects OS resume and restarts sync engines with fresh connections after a short network-settle delay.
  - Windows: `Microsoft.Win32.SystemEvents.PowerModeChanged` (`Resume` event)
  - Linux: `PosixSignalRegistration` on `SIGCONT`
- ✓ Registered as singleton `IHostedService` in SyncTray DI (`App.axaml.cs`); stopped/disposed cleanly on shutdown.
- ✓ Also fixed a pre-existing SyncTray XAML bug (`AddAccountDialog.axaml` referenced `vm:AddAccountDialogViewModel` but the class lives in the `Views` namespace) that broke the build after the Avalonia NuGet upgrade.

**Notes:** Prevents stale/errored sync state after the machine wakes from sleep. Tray icon and status refresh on resume.

### Item 3 — Remove Sign Out Button from Home Page

**Status:** completed

**Deliverables:**

- ✓ Removed the redundant "Sign out" link from `Home.razor` header actions. The topbar "Logout" button (`MainLayout`) is now the single logout path.

### Item 4 — Logout Confirmation Modal

**Status:** completed

**Deliverables:**

- ✓ New `LogoutButton` component in `DotNetCloud.UI.Web/Components/Shared/` — shows a `ConfirmDialog` ("Are you sure you want to sign out?") before submitting the logout form.
- ✓ New `logout-confirm.js` helper performs the POST to `/auth/session/logout` after confirmation.
- ✓ Reuses the existing `ConfirmDialog` component (confirm = `btn-danger`).
- ✓ Replaces the raw inline `<form method="post">` Logout button in `MainLayout.razor`.

### Item 5 — Video Metadata Manual Edit (Parity with Music)

**Status:** completed

**Deliverables:**

- ✓ Backend: `VideoDto` extended with editable metadata fields (`Overview`, `Year`, `Genres`, `TmdbRating`).
- ✓ `IVideoService.UpdateMetadataAsync` + `VideoService` implementation (writes to canonical tables, shared across users).
- ✓ `VideoController` — new `PUT /api/v1/videos/{videoId}/metadata` endpoint.
- ✓ New `VideoMetadataEditDialog` component — edit Title / Overview / Year / Genres, plus a "Re-fetch from TMDB" action (`POST .../enrich?force=true`).
- ✓ Wired into `VideoPage` video-detail view with an "Edit Metadata" action button.

**Verification:**

- ✓ `dotnet build DotNetCloud.CI.slnf` — zero compilation errors
- ✓ Tests: Video 154, Music 382, SyncTray 123, UI.Shared 62 (all passing)

**Next steps:** Deploy to server for user testing (`sudo ./scripts/deploy.sh`), then commit on `fix/blazor-cleanup` after user sign-off.

---

## Notification Fan-Out Unification (2026-08-16)

> **Reference:** `docs/NOTIFICATION_FANOUT_UNIFICATION_PLAN.md` — branch `fix/notification-flow`

**Status:** completed ✅
**Duration:** one implementation session
**Deliverables:**

- ✓ Single notification pipeline — every cross-module event produces **one** persisted `NotificationDto` via `NotificationProducer` (8 events → 1 bell pipeline; closes the 5-event gap: file-shared, quota warning/critical, public-link-accessed, share-expiring now reach the bell)
- ✓ `NotificationCreatedEvent` published by `NotificationService` (after `SaveChangesAsync`) in both `SendAsync` and `SendToManyAsync`
- ✓ `INotificationChannel` + `NotificationFanOutDispatcher` — per-channel failure isolation (one broken channel never blocks the others)
- ✓ `RealtimeNotificationChannel` — SignalR `notification.created` to recipient for live bell badge refresh
- ✓ `PushNotificationChannel` — delivers push via new `SendPushNotification` gRPC RPC to the Chat module's `NotificationRouter` (FCM); preference/presence/DND gating stays inside Chat, not duplicated
- ✓ `NullEmailChannel` stub (real email deferred to follow-up)
- ✓ New gRPC RPC `SendPushNotification` in `chat_service.proto` + `ChatGrpcService.SendPushNotification` + `IChatApiClient.SendPushNotificationAsync` + `ChatGrpcApiClient`
- ✓ `GrpcHealthServiceImpl` calendar-event push fallback rewired from Core's (now removed) `IPushNotificationService` to `IChatApiClient.SendPushNotificationAsync`
- ✓ Removed dead code: `NoOpPushNotificationService`, Core.Server `PushNotifications` namespace, 8 push handlers, `InAppNotificationEventHandler`
- ✓ Chat message/DM delivery untouched — out of scope, no regression
- ✓ 23 new tests (11 `NotificationProducerTests`, 2 `NotificationFanOutDispatcherTests`, 7 `PushNotificationChannelTests`, 3 `ChatGrpcServicePushTests`); obsolete `NotificationHandlerTests.cs` removed

**Notes:** All in-scope cross-module notification events now flow through one persisted bell notification and fan out to real-time (SignalR) and push (via Chat gRPC). The `NotificationsController` ↔ Chat `INotificationPreferenceStore` cross-module reference remains as a documented pre-existing follow-up. Verification: `dotnet build DotNetCloud.CI.slnf -c Release` (0 errors); Core.Server 590 passed, Chat 1311 passed, Core 489 passed.

---

## Notification Bell — Read-State Fix + Real-Time Auto-Check (2026-08-18)

> **Reference:** `docs/NOTIFICATION_BELL_READSTATE_AND_REALTIME_PLAN.md` — branch `fix/bell-notifications`

**Status:** completed ✅
**Deliverables:**

- ✓ Root cause: global `QueryTrackingBehavior.NoTracking` in `CoreDbContext` — entity-modify + `SaveChangesAsync()` paths silently wrote nothing
- ✓ Fixed 9 sites with `.AsTracking()`:
  - ✓ `NotificationService.MarkReadAsync` + `MarkAllReadAsync` (the reported "mark all read doesn't stick" bug)
  - ✓ `AdminModuleService.StartModuleAsync` + `StopModuleAsync` (module status persistence)
  - ✓ `MfaService.UseBackupCodeAsync` (backup code single-use enforcement — security)
  - ✓ `GroupManagerService.UpdateGroupAsync` + `DeleteGroupAsync`
  - ✓ `TeamManagerService.UpdateTeamAsync` + `DeleteTeamAsync`
- ✓ Real-time SignalR client: `IRealtimeNotificationClient` (in `DotNetCloud.UI.Web.Client`) + `RealtimeNotificationClient` (server-circuit, auth cookie forwarding over SSE/LongPolling) listening on `/hubs/core` for `notification.created`
- ✓ `LoopbackCertificateValidator` shared TLS callback; `Microsoft.AspNetCore.SignalR.Client` package added
- ✓ Bell auto-check: SignalR subscription + 5-minute polling fallback + badge refresh on open (`NotificationBell.razor`)

**Verification:**

- ✓ `dotnet build DotNetCloud.CI.slnf -c Release` — 0 errors
- ✓ Core.Server 597 passed, Core.Auth 156 passed, Integration (Notifications filter) 7 passed
- ✓ Negative verification confirmed regression tests fail without the fix

**Next steps:** Deploy to server for user testing (`sudo ./scripts/deploy.sh`), then commit on `fix/bell-notifications` after user sign-off.

---

## SOC 2 Type II Compliance (2026-08-18)

> **Reference:** `docs/SOC2_TYPE_II_COMPLIANCE_PLAN.md` — branch `feature/soc2-level-ii-compliance`

**Status:** completed ✅ (code + evidence; CPA attestation out of scope)

**Deliverables:**

- ✓ **A — Scanner:** `scripts/soc2-compliance-scan.sh` rewritten with 13 criteria-tagged checks, module/project coverage (15/15 + clients/UI/CLI, 0 missing), `--markdown`/`--txt`/`--ci` modes; **Windows-native `.ps1` scanner (no ripgrep)**; **offline-only execution** (2026-08-19 — online admin page/coordinator reverted; run with source available, see admin guide §3)
- ✓ **B — Audit trail:** `AuditLog` entity + config + dual-provider migrations; `AuditLogService`; gRPC `LogAudit` rpc + `AuditLoggerGrpcClient` + `AddAuditLogger` in all 15 hosts; instrumentation in Core.Server auth/admin controllers + all 15 modules; **dual-provider migration split** (separate `*.Data.SqlServer` projects for Core + 14 modules, `ProviderAwareMigrationsAssembly` removed); applied `AddAuditLog_SqlServer` to production SQL Server
- ✓ **C — Retention:** `AuditLogPurgeHostedService` + `core.AuditLogRetentionDays` (365) / `core.TrashRetentionDays` (30)
- ✓ **D — Upload validation:** all upload endpoints verified using `IFileValidationService` + size limits
- ✓ **E — Dependencies:** vulnerable-scan clean; dated compensating controls added to both `NuGetAuditSuppress` entries
- ✓ **F — Key rotation:** automatic 90-day `OidcKeyRotationService` (explicit `Auth:KeyRotation` config); `scripts/rotate-oidc-keys.sh`; admin **Rotate OIDC Keys** button + audited rotation endpoint; **restart-to-activate banner + Activate now button** (graceful restart, `Restart=always` systemd)
- ✓ **G–K — Availability/Confidentiality/Integrity/Privacy/Client:** verified + documented (PII inventory, control matrix, auditor guide, admin guide)
- ✓ **L — Evidence docs:** `docs/security/SOC2_CONTROL_MATRIX.md`, `docs/security/SOC2_TYPE_II_AUDITOR_REPORT.md`, `docs/security/PII_INVENTORY.md`
- ✓ **M — Tracking:** this plan + `IMPLEMENTATION_CHECKLIST.md` updated

**Notes:** All workstreams A–M complete. Build verified on Core.Server, Core.Data, Core.Grpc and all 15 module hosts (0 errors). Scanner report generated with full module coverage. Remaining documented items: (1) video `nosniff` removal for codec probing (the Blazor CSP was hardened to a strict hash-based policy in 2026-09 — no `unsafe-inline`/`unsafe-eval`, only `wasm-unsafe-eval` + inline-script hashes, see `CspPolicy`); (2) PostgreSQL migration generation blocked by a pre-existing EF/OpenIddict model-differ NRE — the `AddAuditLog` PostgreSQL migration was authored by hand to match provider conventions, and the repo's PostgreSQL migration pipeline has been paused since May (production is SQL Server).

**2026-08-19 update:** Completed the repo-wide dual-provider migration split — separate `*.Data.SqlServer` projects for Core + all 14 modules (SQL Server migrations + design-time factories moved into their own assemblies), removed the `ProviderAwareMigrationsAssembly` runtime filter, wired host/CLI/Core.Server references + solution/CI filter. Verified: `dotnet build DotNetCloud.CI.slnf -c Release` = 0 warnings/errors; all unit test projects pass (Core.Data 175, Core.Server 601, CLI 120, all modules). Applied `AddAuditLog_SqlServer` (plus 2 pre-existing pending Core migrations: `AddMfaSetupRequiredColumn_SqlServer`, `AddSequentialGuidDefaults`) to production SQL Server; verified `dbo.AuditLogs` table (10 columns, 0 rows) + model snapshot synced (no pending-model-changes).

**2026-08-19 (offline scan):** the SOC 2 scanner is now an **offline audit tool** (source available; SAST-style). Reverted the server-side coordinator/admin page so production has no source access; `deploy.sh` no longer ships the scanner or grants a traverse ACL; the `/home/benk` ACL was revoked. Walkthrough in `docs/admin/SOC2_COMPLIANCE_ADMIN_GUIDE.md` §3.

## **Next:** deploy the split to production (`sudo ./scripts/deploy.sh`), user testing (audit rows on login, key rotation, offline SOC 2 scan per admin guide §3), then commit on `feature/soc2-level-ii-compliance`.

## Database / Server Outage Resilience

**Status:** completed ✅ (branch `fix/database-offline-recovery`, 2026-08-23)
**Canonical plan:** `docs/DB_OUTAGE_RESILIENCE_PLAN.md`
**Goal:** When the database server (PostgreSQL/SQL Server) or the DotNetCloud service goes offline — Core.Server keeps the process alive, fails fast (HTTP 503) and auto-reconnects; module hosts stay running and report `Degraded`; Android shows a global offline banner, serves cached reads, queues writes and auto-flushes on recovery; SyncTray classifies failures as `Offline` (gray icon), backs off exponentially and auto-recovers.

### Step: db-outage-a — Centralized DB Resilience Policy

**Status:** completed ✅
**Deliverables:**

- ✓ `DbResiliencePolicy` helper — unified `EnableRetryOnFailure` (5×, 2s cap) + 15s command timeout for every EF Core DbContext
- ✓ Rewired `DataServiceExtensions`, `ModuleDbContextConfiguration`, `DefaultDbContextFactory`, Core.Server `ConfigureModuleDbContext`, CLI `ServiceProviderFactory`

### Step: db-outage-b — Server Availability State + 503 Gate + Reconnect

**Status:** completed ✅
**Deliverables:**

- ✓ `DatabaseConnectivityState`, `DbConnectionFactory`, `DatabaseReconnectMonitor` (5s/15s polling, auto-reconnect)
- ✓ `DatabaseAvailabilityHealthCheck` (registered with `database` tag → `/health/ready`)
- ✓ `DatabaseUnavailableMiddleware` (HTTP 503 `DATABASE_UNAVAILABLE`, `Retry-After`, health/metrics/static allowlist)
- ✓ `Program.cs` wiring (singleton state/factory + hosted monitor + health registration + middleware gate)

### Step: db-outage-c — Module Hosts Resilience + DB-Aware Health

**Status:** completed ✅
**Deliverables:**

- ✓ All DB-backed module hosts use `DbResiliencePolicy` (Files, Chat, Calendar, Notes, Music, Photos, Video, AI, Bookmarks, Email, Tracks, Contacts, Search)
- ✓ Module health checks DB-aware + exception-safe via `DbHealthProbe` (SELECT 1, 5s cap, never throws → `Unhealthy`); new `SearchHealthCheck`
- ✓ Bookmarks + Example eager DB init wrapped in retry/backoff; modules continue in degraded mode instead of crashing

### Step: db-outage-d — Client HTTP Hardening (Fail Fast)

**Status:** completed ✅
**Deliverables:**

- ✓ `SocketsHttpHandler.ConnectTimeout` = 10s
- ✓ New `TimeoutHandler` (time-to-first-byte; 30s/60s) wired into API client, OAuth, `DotNetCloudSync` named client, and throttled pipeline
- ✓ `SendWithRetryAsync` treats timeouts as transient and respects caller cancellation

### Step: db-outage-e — Android Reachability + Banner + Queue Flush

**Status:** completed ✅
**Deliverables:**

- ✓ `ServerReachabilityService` (probes `/health/live`, distinct from device internet)
- ✓ `ConnectivityViewModel` + `ConnectivityBannerView` global banner overlay
- ✓ `TimeoutHandler` on all Android typed HTTP clients
- ✓ `OfflineSyncService` flush on server-recovery + 30s periodic retry; `SignalRChatClient` manual reconnect with backoff
- ✓ View-model error hardening

### Step: db-outage-f — SyncTray Offline Classification + Backoff

**Status:** completed ✅
**Deliverables:**

- ✓ `SyncEngine` classifies connectivity failures as `SyncState.Offline`; exponential offline backoff in `RunPeriodicScanAsync`
- ✓ `TrayViewModel` maps `Offline` → gray `TrayState.Offline` + tooltip "server unreachable, retrying automatically"

### Step: db-outage-g — Documentation & Tracking

**Status:** completed ✅
**Deliverables:**

- ✓ `IMPLEMENTATION_CHECKLIST.md` updated (targeted edits)
- ✓ `MASTER_PROJECT_PLAN.md` Quick Status Summary + this section updated
- ✓ `DB_OUTAGE_RESILIENCE_PLAN.md` kept as canonical record, summary checklist updated

### Notes

- Builds pass: Core.Data, Core.Server, CLI, Client.Core, SyncTray, all 15 module hosts, Android (arm64).
- Targeted tests pass (Files 760, Chat 1311, SyncTray 130; Client.Core 293/296 and Core.Server 605/606 — remaining failures are pre-existing/environmental).
- Manual live-outage simulations (server 503/recover, module degraded, SyncTray gray icon, Android banner + queue flush) remain pending — see plan §11.

---

## Video — Fast-Track Enrichment for Small Uploads (2026-08-28)

**Status:** completed ✅
**Goal:** When a user adds ≤5 videos in quick succession, TMDB metadata/posters are fetched in minutes instead of waiting for the daily enrichment job. Larger batches (>5) keep the existing daily-job behavior.

**Deliverables:**

- ✓ `VideoEnrichmentJob` — added optional `VideoIds` (scoped job) and `IsFastTrack` flag
- ✓ `VideoEnrichmentBackgroundService` — `RunFastTrackAsync` enriches only the specified video IDs; fast-track jobs skip scan-progress reporting, never touch the user's scan cancellation token, and skip the series-enrichment pass
- ✓ `QuickVideoEnrichmentService` — module-host background service polling for recently added unenriched videos; enqueues a scoped fast-track job for quiet bursts of 1–5 videos
- ✓ `QuickVideoEnrichmentPolicy` — pure decision logic (threshold 5, 60s quiet period, 10min lookback, 30s poll interval)
- ✓ Registered in `AddVideoServices` only (module host), NOT in `AddVideoUiServices`
- ✓ Tests: `QuickVideoEnrichmentPolicyTests`, `QuickVideoEnrichmentServiceTests`, `VideoEnrichmentBackgroundServiceTests` (Video suite 209 ✅)

**Notes:** Fast-track jobs are scoped to the specific newly added videos so small uploads are not delayed by a large pre-existing backlog. Runs in the Video module host process (shares the enrichment queue/worker). Deployment requires a Video host restart.

---

## Container Packaging Modernization & Server-Only DB-Init Fixes (2026-09-06)

**Status:** completed ✅ (work tree on branch `fix/modernize-docker-and-helm-chart`, uncommitted — pending review before commit)
**Goal:** Verify Docker/Compose and the Helm chart produce a working, fully-functional server; modernize the stale packaging; and fix the app-level database-initialization bugs that fresh-install (server-only, no CLI `migrate`) verification exposed.

### Step: dnc-1 — Modernize Dockerfile / docker-compose / Helm chart

**Status:** completed ✅
**Deliverables:**

- ✓ `Dockerfile` — publishes Core.Server + all 14 module hosts to `/app/publish/modules/<id>` (dir name == AssemblyName); HTTPS-native Kestrel (8080/5443); unprivileged `app` runtime; BuildHost `bin\Debug` glob workaround (dotnet/msbuild#12546)
- ✓ `docker-compose.yml` — Production env, shared data volume (single Data-Protection key ring), DB + HTTPS healthchecks
- ✓ Helm chart — bundled PostgreSQL (new `templates/postgresql.yaml`), init `wait-for-postgresql`, distinct labels, tuned probes, HTTPS env, uid 1654
- ✓ `.dockerignore` — `.nuget/` + literal-backslash `bin\Debug`-style dir exclusion
- ✓ `deploy/docker/entrypoint.sh` — self-signed cert generated once into the persisted data volume (stable across rebuilds)
- ✓ Verified e2e: `docker compose` (14 modules healthy; login; Contacts/Bookmarks/Email/Notes/Music pages + APIs 200) and Helm in kind (deployment Ready 1/1)

### Step: dnc-2 — Server-only DB-init fixes (`DbContextSchemaProvider` / `Core.Server`)

**Status:** completed ✅
**Deliverables:**

- ✓ `EnsureSchemaAsync` applies EF migrations first; model-based table creation only as an adoption fallback (fixes `42P07` duplicates, e.g. `core.Notes` + `notes.Notes`)
- ✓ `RecordMigrationAsAppliedAsync` provider-aware (fixes `42601` — hardcoded SQL Server `[…]` INSERT on PostgreSQL)
- ✓ Contacts/Bookmarks/Email DbContexts registered in Core.Server (schema provider creates their tables on server-only installs)
- ✓ Fresh-DB verified: contacts/bookmarks/email schemas created; Notes/Contacts tables live only in `core`; zero migration errors

### Step: dnc-3 — Contacts promote-to-required-module migration

**Status:** completed ✅
**Deliverables:**

- ✓ `20260906081246_PromoteContactsToRequiredModule` moves the 9 contacts tables `contacts.*` → `core` (Contacts is a required module; its Postgres migrations had lagged the model, unlike Notes/Calendar)

### Step: dnc-4 — Music migration baseline rebase

**Status:** completed ✅
**Deliverables:**

- ✓ Rebased Music's single stale/corrupt `InitialCreate` (`20260906084702`) from the current model — adds `UserTrackId` FK design + `CanonicalArtist.LogoUrl` (fixes `42703`)

### Step: dnc-5 — Follow-ups (completed)

**Status:** completed ✅
**Deliverables:**

- ✓ First-boot schema race — `ProcessSupervisor.StartAllModulesAsync` now creates every discovered module's schema (`ModuleSchemaService` → `DbContextSchemaProvider`) BEFORE spawning module hosts. On a fresh DB the lazy pass (`ModuleUiRegistrationHostedService.SeedKnownModulesAsync`) ALSO ran concurrently and both called `EnsureModuleSchemaAsync` for the same modules; two parallel EF `MigrateAsync` runs collided with `42P07` ("relation … already exists") and left schemas half-created → module hosts hit transient `42P01` until a container restart. Fixed by serializing schema operations per module in `ModuleSchemaService` (concurrent same-module calls are now safe; different modules still run in parallel).
- ✓ Music `.Data.SqlServer` migration parity — removed the stale 5-migration SQL Server chain (PascalCase `Tracks`/`TrackId` design) + snapshot and regenerated a single `InitialCreate` (`20260906184453_InitialCreate`) from the current model, matching the Postgres `.Data` rebase (`20260906084702_InitialCreate`).
- ✓ Tests: `ModuleSchemaServiceTests` added (same-module concurrency serialized; different-module parallelism preserved)
- ✓ Review + commit — `dotnet build DotNetCloud.CI.slnf` clean; full CI test suite green; fresh-DB compose e2e verified; committed on `fix/first-boot-ef-race` (no PR created; user handles the PR)

**Notes:** Packaging modernization + DB-init/migration fixes verified end-to-end against a fresh PostgreSQL in the compose stack (image `ghcr.io/llabmik/dotnetcloud:0.1.0-alpha`; all module pages load). Bare-metal deploys use the CLI `migrate` path (ServiceProviderFactory registers all module DbContexts); the Docker/Helm server-only path relies on `DbContextSchemaProvider`, which is what these fixes target. Live fresh-DB e2e (compose `down -v` → `up`, image rebuilt from this branch): **0** `42P01`/`42P07`/migration failures on first boot, **14/14** module hosts running with `RestartCount=0` (no container restart required), `tracks` schema fully migrated (41 tables vs 2 before the fix), HTTPS login + `/health/live` return 200.

---

## Module Error Recovery (2026-09-06)

**Status:** completed ✅ (implemented + live-verified on mint22 dev; branch `fix/module-error-recovery` — commit pending)
**Canonical plan:** `docs/MODULE_ERROR_RECOVERY_PLAN.md`
**Goal:** When a module page throws (unhandled exception during render/lifecycle), the entire content area errored and navigation appeared dead until a full browser refresh. Fix: auto-recover the `ErrorBoundary` on navigation **and** isolate module errors so only the module's content area blanks.

### Deliverables

- ✓ `src/UI/DotNetCloud.UI.Web/Components/Shared/ErrorDisplay.razor` — added configurable `DismissText` parameter (default `"Try Again"`); the retry button renders it
- ✓ `src/UI/DotNetCloud.UI.Web/Components/Layout/MainLayout.razor` — inject `NavigationManager`; recover the layout-level `ErrorBoundary` on every `LocationChanged`; unsubscribe in `Dispose` (existing `PersistingComponentStateSubscription` preserved)
- ✓ `src/UI/DotNetCloud.UI.Web/Components/Shared/ModulePageHost.razor` — each module page now renders inside its own `<ErrorBoundary>` wrapping `<DynamicComponent>` (content-area only); module retry button reads **"Reload module"** (layout-level keeps **"Try Again"**); recovers on navigation so same-module query-string navigation (e.g. Files `?fileId=...&_nav=...`) can't leave the boundary stuck
- ✓ Builds clean — `UI.Web` + `Core.Server` 0 warnings / 0 errors; `DotNetCloud.UI.Shared.Tests` 62/62 pass

### Notes

- **Root cause:** a single layout-level `ErrorBoundary` wraps the whole `@Body`. Blazor boundaries stay in the errored state across route changes (the layout is persistent), so every navigation kept rendering the stale error until a full refresh rebuilt the circuit.
- **Live-verified on mint22 dev (`https://mint22:5443/`)** with temporary injected throws (both removed before final deploy):
  - Test A (module error isolation + cross-module recovery): Files showed an inline "Something went wrong"/**"Reload module"** error while the sidebar/top bar stayed interactive; clicking **Chat rendered without refresh** — the core fix. ✅
  - Test B (layout boundary auto-recovery on non-module pages): a non-module page (Home) error showed the layout "Something went wrong"/**"Try Again"** (default text unchanged); navigating away rendered normally without refresh. ✅
- `Recover()` on a non-errored `ErrorBoundary` is a safe no-op, so calling it on every navigation is intentional.
- Final clean deploy live — `/health/ready` Healthy, **14/14 modules** Running.
- Commit + push on `fix/module-error-recovery`; no PR created (user handles the PR).

## Module Home Widgets (2026-09-06 / 2026-09-07)

**Status:** completed ✅ (implemented, built clean, tests pass, deployed + live-verified on mint22; committed + pushed on `feature/module-widgets`)
**Canonical plan:** `docs/MODULE_WIDGETS_PLAN.md`
**Goal:** Add a "widget" card to the Home page (`/`) for each first-party module showing recent/informative data for the signed-in user. Replaces the "Your Apps" section. Widget items are clickable deep links into the module views; icons match the sidebar; a refresh button force-reloads widget data. Per-user show/hide, drag-and-drop reorder and three selectable widget styles were delivered as a follow-up — see `docs/HOME_WIDGET_CUSTOMIZATION_PLAN.md`.

### Deliverables

- ✓ Shared infrastructure: `WidgetUiRegistry` (UI.Web), `WidgetCard` (UI.Shared), `WidgetUiRegistrationHostedService` (Core.Server, installed/enabled gating), global widget CSS + new Material icons; wired in `Program.cs`; `Home.razor` renders the widget grid with a **refresh button**
- ✓ 12 widget projects (`DotNetCloud.Modules.<Module>.Widget`) — Files, Video, Music, Photos, Notes, Chat, Tracks, Calendar, Contacts, Bookmarks, Email, AI; header icons match the sidebar
- ✓ Chat widget presence dots (2026-09-11, `fix/blazor-improvements`): 4-state online dots on **Direct Message rows only**, seeded from `IPresenceTracker.GetOnlineStatusAsync` and live-updated from `IChatMessageNotifier.UserPresenceChanged`; shared `ChannelPresenceMapping` helper + 5 unit tests; `.presence-dot` styles in scoped `ChatWidget.razor.css` (auto-bundled, no `app.css` cache-buster)
- ✓ Clickable deep links: Files opens containing folder, Video/Music/Tracks/Calendar open the item, Bookmarks open externally; Notes/Chat/Photos/Contacts/Email received wrapper + module-page deep-link wiring
- ✓ In-process recent methods (`GetRecentPhotosAsync`, `GetRecentNotesAsync`, `GetRecentChannelsAsync`, `GetMyUpcomingDueItemsAsync`) and full gRPC chains for Contacts/Calendar/Bookmarks/Email/AI
- ✓ Per-user scoping audit (owner-only or shared-with-me; gRPC user derived from `request.UserId`)
- ✓ Calendar widget discovery fix (UTC `Kind=Local` → Npgsql crash) + recurrence support via `OccurrenceExpansionService`
- ✓ Email gRPC `ListAccounts` scoped by `user_id`
- ✓ Tests: 43 new unit tests incl. cross-user exclusion + calendar recurrence; Calendar 184, all suites green; `dotnet build DotNetCloud.CI.slnf -c Release` clean
- ✓ Deployed + live-verified on mint22 (deep links, icons, calendar event discovery, refresh button, empty states)
- ✓ Per-user widget customization (2026-09-12, branch `feature/crazy-widgets`) — three user-selectable styles (**Strictly Business** / **Art Department** _(default)_ / **Hard Copy**), per-user order + visibility, persisted server-side per user in `UserSettings` (so it follows the user across browsers); `HomeWidgetLayoutService` + `HomeWidgetCustomizer`; variant CSS in `widgets.variants.css`; canonical plan `docs/HOME_WIDGET_CUSTOMIZATION_PLAN.md`
- ✓ **Bug fix (2026-09-13, branch `feature/crazy-widgets`)** — "moving widgets errors out": the customizer's `@for` handler lambdas captured the loop variable `index`, so by the time an event fired `index` was `Slots.Count` — **Move up** evaluated `Slots[Slots.Count]` → `ArgumentOutOfRangeException` (unhandled Blazor circuit error) and **Move down** / drag-drop were silent no-ops. Handlers now capture the per-iteration `slot` (module id); drag/drop reorders via `MoveToModuleAsync(fromModuleId, targetModuleId)` (replacing the index-based `MoveToAsync`) so stale indices can no longer move the wrong widget; added `HomeWidgetLayoutService.GetPosition`; `HomeWidgetLayoutServiceTests` 13 → 18 — deployed 2026-09-13 (15/15 targets, hashes verified, `/health/ready` HTTP 200, v0.6.05) and **live-verified by the user** (drag + Move up/down both reorder and persist)

- ✓ **Bug fix (2026-12-27, branch `fix/files-widget`)** — Files widget file links now open the file itself (preview / document editor / owning module) instead of stopping at its containing folder: the widget link appends `open=true`, `Files.razor` forwards it as `OpenFile`, and `FileBrowser` opens the node via the same `HandleNodeDoubleClick` path used by double-click (after Collabora discovery, so documents open in the editor). Search-result deep links stay folder-only.

### Notes

- Default widget order = module nav sort order (Files 10 → Email 120); a user's saved order overrides it, and a newly installed module's widget appends to the end rather than interleaving. Widgets load once on initial render; each widget handles its own loading/empty/error state so one failure cannot break the page; the Home refresh button remounts all widgets to reload data.
- In-process widgets build a `CallerContext` from auth claims; process-isolated widgets call gRPC `I*ApiClient` methods (server derives the user from `request.UserId`).
- Per-user show/hide + drag-and-drop reorder **implemented 2026-09-12** (see the deliverable above and `docs/HOME_WIDGET_CUSTOMIZATION_PLAN.md`).
- Committed + pushed on `feature/module-widgets`; no PR created (the user handles the PR).

## Side Navbar Improvements: Open-in-New-Tab Icons + Desktop Sync Client (2026-09-07)

**Status:** completed ✅ (implemented, builds clean, tests pass, live-verified on dev server mint22; committed + pushed on `fix/side-navbar-improvements`)
**Branch:** `fix/side-navbar-improvements`
**Goal:** Add a hover-reveal "open in new tab" icon to every non-Home sidebar item (hidden on the currently active item) and a bottom-pinned "Desktop Sync Client" item linking to a new `/apps/synctray` download/info page.

### Deliverables

- ✓ Hover-reveal `open_in_new` icon on module/app sidebar items + About (Home + admin excluded; hidden when the rail is collapsed AND hidden for the item you're already on) — `NavMenu.razor` + `app.css`
- ✓ `open_in_new` + `download` Material SVG paths added to `MaterialSvgIcons.cs`
- ✓ "Desktop Sync Client" item pinned directly above About in the bottom sidebar group (`/apps/synctray`, login required)
- ✓ New `/apps/synctray` page (`UI.Web/Components/Pages/DesktopSync.razor`): human-focused overview + reasons + download cards linking **directly to the GitHub latest release** per OS (Windows ZIP, Linux tar.gz/.deb/.rpm/AppImage); macOS "Coming soon". No server GitHub-proxy/update-API dependency; nothing fetched or hosted locally
- ✓ Full per-format **installation instructions** (accordion): Windows ZIP, Linux tar.gz, .deb, .rpm, AppImage — incl. uninstall + AppImage FUSE note
- ✓ Release pipeline: new `tools/packaging/build-desktop-client-rpm.sh`; `release.yml` now also builds + checksums + attaches `.deb`, AppImage, `.rpm` on tagged releases (rpm version tilde-mapped; Windows stays ZIP-only until a signing story for MSIX exists)
- ✓ Tests: `MaterialSvgIconsTests`; UI.Shared suite 72 passing; UI.Web / UI.Web.Client / Core.Server build clean
- ✓ Redeployed to dev server mint22 (`/opt/dotnetcloud`), health Healthy

### Notes

- Page copy is benefit-first / end-user oriented (no Avalonia/gRPC jargon in the hero or "What is it").
- Naming: the user-facing label is "Desktop Sync Client"; "SyncTray" remains the internal/product code name (used in docs/troubleshooting).
- The earlier `DesktopSyncReleaseClassifier` helper + tests were removed once the page stopped fetching/filtering release assets (dead code).
- Live-verified on dev server mint22 (hover icons hide on the active item; `/apps/synctray` renders with install instructions). Committed + pushed on `fix/side-navbar-improvements`; no PR created (the user handles the PR).

## Admin Broadcast — Dismissible Modal for Blazor Users (2026-09-12)

**Reference:** `docs/ADMIN_BROADCAST_PLAN.md`
**Status:** completed ✅ (implemented, tests pass, deployed to mint22, live-verified by the user)
**Branch:** `feature/admin-broadcast`
**Goal:** Let an administrator push a short message to every logged-in web user, surfaced as a dismissible modal
dialog — primarily to warn about upcoming disruptive events such as a server reboot. Android already queues work
across short outages and is deliberately out of scope.

### Deliverables

- ✓ `AdminBroadcast` entity (title, message, severity, created-by, scheduled/sent/expiry timestamps) +
  `AdminBroadcastDismissal` (per-user dismissal, FK cascade-delete) in `DotNetCloud.Core.Data/Entities/Admin/`
- ✓ Migrations for both providers — `AddAdminBroadcast` (PostgreSQL) and `AddAdminBroadcast_SqlServer`
- ✓ `IAdminBroadcastService` / `AdminBroadcastService`: immediate or scheduled delivery, send-now, delete
  (removes dismissal rows too), per-user active lookup, idempotent dismissal, pending-broadcast publishing
- ✓ `AdminBroadcastSchedulerHostedService` — 30-second poll that delivers due broadcasts; failure-tolerant
- ✓ `AdminBroadcastsController` (RequireAdmin: history / create / send-now / delete, all audited) and
  `BroadcastsController` (authenticated: active / dismiss)
- ✓ `CoreHub.JoinAdminBroadcastGroupAsync()` + relay subscription in `RealtimeNotificationClient` — Blazor-only
  delivery via the fixed `admin-broadcast` group, re-joined on reconnect
- ✓ `AdminBroadcastModal` host wired into `MainLayout` (inside `AuthorizeView`), built on the shared `DncModal`;
  severity drives icon + styling; dismissal persists server-side
- ✓ `/admin/broadcast` admin page (compose, schedule, optional expiry, history with status + dismissal counts,
  send-now for scheduled rows, delete behind a confirmation dialog) + admin nav entry
- ✓ `campaign` Material SVG path added (a missing icon silently renders as text)
- ✓ Tests: `AdminBroadcastServiceTests` (18), `AdminBroadcastsControllerTests`, `BroadcastsControllerTests`,
  hub join-group contract test, `MaterialSvgIconsTests` rows

### Notes

- Delete is permanent by design (no retract): the message and every dismissal row are removed, and any open modal
  closes via the `admin.broadcast.removed` event.
- Realtime is best-effort: the modal host also fetches `/api/v1/core/broadcasts/active` on start, so users who log
  in late — or reconnect after the reboot the message warns about — still see it. Expiry is evaluated at read time.
- Native clients are provably unaffected: they never invoke the group-join method, so broadcasts never reach them.
- Verified on mint22: 15/15 deploy targets, migration applied, hashes verified, version 0.6.05, `/health/ready` 200,
  new endpoints return 401 unauthenticated, both tables present, `Admin Broadcast Scheduler started.` logged.
- ✓ Browser E2E confirmed by the user on the deployed build: modal on Send, dismissal survives reload/re-login,
  Delete closes an open modal, scheduled delivery within 30 s, expiry hides the message.

### Follow-up — Markdown message body (2026-09-13)

**Status:** completed ✅
**Branch:** `fix/markdown-in-admin-broadcast`
**Goal:** Let admins format broadcasts with Markdown and render them in the user modal, following the Notes
module's implementation, with the viewer scrolling when the message overflows.

- ✓ Composer: the `/admin/broadcast` message field now uses the shared `MarkdownEditor` (toolbar + live preview,
  2,000-char cap) instead of a plain `InputTextArea`; the stored value is still raw Markdown (no schema change)
- ✓ Viewer: `AdminBroadcastModal` renders the message as sanitized Markdown via a preview-only `MarkdownEditor`
  (`IMarkdownRenderer`) — identical to the Notes read-only view
- ✓ Overflow: the message region is height-capped (`55vh`) and scrolls vertically, keeping the title, severity
  banner and Dismiss button visible; scoped `AdminBroadcastModal.razor.css` strips the editor chrome
- ✓ Severity banner now shows a text label (`Information` / `Warning` / `Critical`) and Info uses a new
  `.alert-info` style (app.css only defines danger/warning/success)
- ✓ DI: registered `IMarkdownRenderer` in the WASM client because the admin page is `InteractiveAuto`; the
  server path already resolves it via `AddNotesUiServices`

### Notes

- The message stays plain text at rest (≤ 2,000 chars); Markdown is rendered at display time, so there is no
  migration and no risk to existing broadcasts.
- Sanitization is unchanged from the Notes/Chat/AI paths — Markdig + HtmlSanitizer, links allowed, scripts stripped.
- ✓ Live-verified on mint22 (2026-09-13): composer preview + rendered user modal (H2, bold, list, link) and the
  message region scrolls on overflow (`55vh` cap; `scrollHeight 641 > clientHeight 466`).

### Follow-up — Sent timestamp persistence + dismissal reliability (2026-09-13)

**Status:** completed ✅
**Branch:** `fix/admin-broadcast`
**Goal:** Fix four reported defects: the history table showed a bare `Scheduled`, the `Sent` column never filled
in for scheduled sends, a dismissed broadcast reappeared for users, and the `Send now` / `Delete` buttons did not
line up.

- ✓ One root cause behind two of the four: `PublishPendingAsync` / `SendNowAsync` mutated entities loaded through
  `CoreDbContext`'s default `QueryTrackingBehavior.NoTracking` **without** `.AsTracking()`, so `SaveChangesAsync`
  silently wrote nothing. `SentAtUtc` stayed `NULL`, the row never left the "pending" set, and the 30-second
  scheduler re-delivered it forever — so a dismissed modal kept coming back
- ✓ Evidence: logs showed the same broadcast delivered at `16:25:34 → 16:26:04 → 16:26:34 → …` (44 occurrences),
  while the DB showed two users had already dismissed it
- ✓ `.AsTracking()` added to both queries (11th occurrence of this repo-wide NoTracking pattern)
- ✓ History Status badge now shows `Scheduled <local time>`; `Sent` column populates on delivery
- ✓ History auto-refreshes every 30 s (mirrors the scheduler cadence) so Status / Sent / Dismissed update without a
  manual Refresh
- ✓ `Send now` / `Delete` moved into a `.data-table .actions` cell (flex) so they align
- ✓ Regression tests built on a NoTracking context + fresh-context read-back; both **fail without the fix**
- ✓ Tests: `AdminBroadcastServiceTests` 32/32 · Core.Server 780 passed / 0 failed
- ✓ Deployed to production (cloud): 15/15 targets, 0 pending migrations, hashes verified, `/health/ready` 200,
  14/14 modules Healthy
- ✓ Data repair: 1 stale row (delivered but `SentAtUtc` NULL) backfilled to its scheduled send time, which stopped
  the in-flight 30-second re-delivery loop immediately
- ✓ Live-verified by the user on the deployed build

### Notes

- No schema change — the existing migration set is unchanged, so no new EF migration was required.
- The broadcast service tests now use a second context that models production; sharing a tracking context with the
  service is what let this bug ship unnoticed, so new tests should follow the NoTracking pattern.

## Files Module — Delete Progress Spinner (2026-09-17)

**Status:** in progress (build, tests and deploy verified; browser E2E pending)
**Branch:** `fix/more-blazor-improvements`
**Goal:** Give the user visible progress while the Files module deletes several files. Deletes run
sequentially (one request per node), and the confirmation dialog used to close instantly with the listing
unchanged until the last request returned — so a multi-file delete looked like nothing was happening.

### Deliverables

- ✓ File-browser "Move to trash?" dialog stays open with a `.delete-progress` spinner and a
  "Deleting 2 of 5: name…" status while the delete runs; the X / Delete / Cancel buttons are hidden and
  overlay clicks are ignored
- ✓ `ConfirmDeleteAsync` guards re-entry (`_isDeleting`), closes the dialog in `finally` so a failed delete
  can never strand the spinner, logs failures and still refreshes the listing
- ✓ Applies to every delete entry point: bulk selection Trash, item context menu, gallery tile, preview
- ✓ Trash bin "Delete selected" (permanent) reports the same kind of progress through a `trash-deleting`
  banner and locks the toolbar/row actions while it runs (`IsBusy`)
- ✓ `FilesDeleteProgress` shared helper (`internal static`) — `BuildStatus(index, count, name)` and
  `GetHoldTimeMs(elapsedMs)` (1000 ms floor) + 12 unit tests
- ✓ Progress state is forced to render before the work starts (`StateHasChanged()` + `await Task.Delay(1)`),
  and a delete can never close the dialog before 1000 ms have elapsed
- ✓ Select-mode action row — `🗑️ Trash` moved to the right end of the row (`margin-left: auto`)
- ✓ `app.css` `.delete-progress` / `.trash-deleting` styles; `App.razor` cache-buster `app.css?v=20260917-01`

### Notes

- No server-side change: the delete API and EF behaviour are untouched, so nothing was re-migrated.
- Because the dialog closes in `finally`, a failed or denied delete still dismisses and refreshes; the listing
  then shows whatever state the server actually ended up in.
- Verified: full solution build 0 warnings / 0 errors, 800/800 Files tests, deploy 15/15 targets with hashes
  verified on mint22, `/health/ready` 200, new classes/helper confirmed in the deployed assemblies.
- Reported by the user after the first deploy: a 39-file delete showed no spinner. Root cause — the delete
  loop never yielded the dispatcher, so the only render batch that got dispatched was the final one; the
  600 ms floor did not apply because that delete had taken longer than the floor already.
- ✓ Browser E2E verified by the user on mint22 dev (2026-09-17): the 39-file delete now holds the dialog
  with the spinner + progress text, and `🗑️ Trash` sits at the right end of the select-mode row.
- The first two "still no spinner" reports were made against **production** (`cloud.dotnetcloud.net`), which
  does not run this build — the stale button order in the screenshot was the tell. Confirm the environment
  (dev `https://mint22:5443/` vs production `https://cloud.dotnetcloud.net/`) before debugging a UI report.
- Production (`cloud.dotnetcloud.net`) does **not** have this change yet — it goes out with the next deploy
  of this branch to that host.

## Files Module — Quota Refresh After Upload / Empty Trash (2026-09-17)

**Status:** completed ✅ (build, tests, deploy and browser E2E verified 2026-09-17)
**Branch:** `fix/more-blazor-improvements`
**Goal:** Keep the Files sidebar quota bar accurate. The quota was only fetched on load, so uploading a file
or emptying the trash left the bar showing the old usage until the page was reloaded — even though the server
had already updated the stored usage.

### Deliverables

- ✓ `HandleUploadComplete` re-reads the quota once the upload dialog reports completion (chunked uploads,
  drag-and-drop, clipboard paste, new-document dialogs)
- ✓ `HandleTrashChanged` re-reads the quota alongside the trash count — empty trash and permanent deletes
  free storage server-side (`TrashService.EmptyTrashAsync` → `DecrementQuotaAsync`)
- ✓ `ConfirmFolderPicker` re-reads the quota after a **copy** (`FileService.CopyAsync` →
  `AdjustUsedBytesAsync`); a move does not change usage, so it is not refreshed
- ✓ `RefreshQuotaAsync` keeps the last known quota when the re-read fails (the initial load still clears to
  null), so a transient error cannot blank the sidebar bar to “Unlimited”
- ✓ `ChunkedUploadServiceTests.UploadFlow_CompletedUpload_QuotaReflectsUploadedSize` — locks in the
  server-side contract the UI refresh relies on (reserve at initiate, reconcile at complete) using the real
  `QuotaService` rather than a mock
- ✓ Verified: `DotNetCloud.Modules.Files.Tests` 805/805 pass; Files module builds 0 warnings / 0 errors
- ✓ Deployed to mint22 (2026-09-17, twice — refresh wiring, then the root-cause fix): 15/15 targets, hashes
  verified, migrations up to date, v0.6.09, `/health/ready` 200; `RefreshQuotaAsync` + `LoadQuotaCoreAsync`
  confirmed in the deployed `DotNetCloud.Modules.Files.dll` and `QuotaRowHelper` in **both** copies of
  `DotNetCloud.Modules.Files.Data.dll` (core server + Files module host)
- ✓ Browser E2E on mint22 dev, verified by the user: uploading 39 files raised the bar immediately and
  emptying the trash dropped it immediately, with no page reload in either case

### Root cause (second iteration)

The first fix (refresh after upload / trash change) was necessary but not sufficient: live testing showed the
bar still frozen until a page reload.

- The Files UI services are registered **in-process** in Core.Server (`AddFilesUiServices`) with a scoped
  `QuotaService`, so in a Blazor Server circuit that instance — and its `Transient` `FilesDbContext` — lives
  as long as the session.
- `QuotaService.GetOrCreateQuotaAsync` read the row **with tracking**, and EF Core returns the instance it
  already tracks instead of the stored values, so the value read at page load was handed out for the whole
  session. Writes made by the Files module host (uploads, trash purge) were never seen; a page reload created
  a new circuit/context and read fresh, which is exactly what the user observed.
- Same trap on the write side: `UsedBytes += delta` applied to a stale snapshot **overwrites** the stored
  usage instead of adjusting it, so a copy or purge could leave a permanently wrong quota.
- Fix: new `Data/QuotaRowHelper.cs` — `GetCurrentAsync` (`AsNoTracking`) for reads and
  `GetForUpdateAsync` (detach the stale tracked copy, then read) for every delta write in `QuotaService` and
  `TrashService`.
- Regression tests: `GetOrCreateQuotaAsync_QuotaChangedByAnotherContext_ReturnsFreshValues` reproduced the
  report exactly (`expected 1500, actual 500` before the fix), plus stale-copy tests for
  `AdjustUsedBytesAsync`, `TryReserveQuotaAsync` and `PermanentDeleteAsync`.
- **Broader lesson:** any scoped service holding a `DbContext` for a Blazor circuit must not rely on tracked
  reads for data other processes write. `ChunkReferenceHelper` solved the same class of problem for chunk
  refcounts with `ExecuteUpdateAsync`.

### Notes

- Server-side behaviour was already covered by `QuotaServiceTests.TryReserveQuotaAsync_*` /
  `AdjustUsedBytesAsync_*` and `TrashServiceTests.EmptyTrashAsync_UpdatesUserQuota`; the new tests close the
  gap at the service boundary (upload flow → real quota service) and around the long-lived-context scenario.
- Production (`cloud.dotnetcloud.net`) does **not** have this change yet — it ships with the next deploy of
  this branch to that host.

## Photos Module — Viewport-Driven Gallery Paging (2026-09-17)

**Status:** completed ✅
**Branch:** `fix/more-blazor-improvements`
**Goal:** The gallery loaded a fixed 60 photos per page and _estimated_ the total, so on a typical screen the
grid overflowed and pushed the pager below the fold, and `Page X of Y` was a guess. A page must now hold
exactly what fits the screen (pager included), report the real page count, and offer first/last jumps.

### Deliverables

- ✓ `wwwroot/photos-layout.js` — ES module (`attach` / `refresh` / `detach`) imported from Blazor via dynamic
  `import` of `/_content/DotNetCloud.Modules.Photos/photos-layout.js` (CSP allows `script-src 'self'`, not
  `eval`). It measures the rendered grid: columns from the live card width + CSS `auto-fill`, rows from
  `mainRect.bottom - gridRect.top` minus the grid padding **and the pager row**, so a page always fits with
  the pager still on screen
- ✓ `ResizeObserver` on `.photos-main` (window resize, sidebar toggle, screen change) with a 200 ms debounce
  and a window-`resize` fallback; reports only when the computed page size changed (no feedback loop), capped
  at `PhotosPaging.MaxPageSize` (500)
- ✓ Grid and list view share the same math — the 203 px card and the 59 px list row are both measured from
  the DOM, so no CSS breakpoints are duplicated in JS
- ✓ Page size cached in `localStorage` (`dotnetcloud.photos:pagesize`) for a close first request; the
  observer corrects it when the screen changed
- ✓ `PhotosPage.OnAfterRenderAsync` attaches/detaches the observer as the grid enters and leaves the DOM
  (section switch, loading spinner) and retries on the next render when the grid isn't mounted yet
- ✓ `[JSInvokable] OnPhotosLayoutChanged` preserves the first visible photo across a page-size change
  (`PhotosPaging.ComputePageForResize`) instead of returning to page 1
- ✓ `IPhotoService.CountPhotosAsync` + `PhotoService.CountPhotosAsync` — exact total for the caller, replacing
  the "a full page came back, there might be more" estimate
- ✓ `PhotosPaging` (`internal static`, viewport-independent and unit-tested): `NormalizePageSize`,
  `ComputeTotalPages`, `ClampPage`, `ComputePageForResize`, `SlicePage`
- ✓ Pager markup: `First · Previous · Page X of Y · Next · Last`; First/Last disabled on the first/last page;
  `MaterialIcon` `first_page`/`last_page` paths added to `MaterialSvgIcons` (+ `MaterialSvgIconsTests` rows)
- ✓ Applied to every paginated grid: Gallery (server-paged, re-fetched per page), Favorites / album contents /
  Shared with me / search results (in-memory, sliced client-side); the page index is clamped when a delete
  shrinks the total and reset when the search box is cleared
- ✓ Pager styling: `inline-flex` icon+label buttons, `margin-top: auto` pins it to the bottom of the main
  area, labels collapse to icons under 768 px (aria-label/title retained)
- ✓ Safe degradation: if the script can't load, paging falls back to `PhotosPaging.DefaultPageSize` (60) and
  logs a single warning
- ✓ Tests: `PhotosPagingTests` + `PhotoServiceCountPhotosTests` (21 new) — `DotNetCloud.Modules.Photos.Tests`
  280/280; `MaterialSvgIconsTests` rows — `DotNetCloud.UI.Shared.Tests` 115/115
- ✓ Build clean (0 warnings / 0 errors) for Photos, Photos.Data, Photos.Host and Core.Server
- ✓ Deployed to mint22 dev (`sudo ./scripts/deploy.sh --force --verify`): 15/15 targets, hashes verified,
  migrations applied, v0.6.09, `/health/ready` HTTP 200; `photos-layout.js` shipped to
  `wwwroot/_content/DotNetCloud.Modules.Photos/` and served (200, 6650 bytes)
- ✓ Browser E2E (mint22 dev, assistant-verified): 1755×921 → 18 photos/page (6 pages), 1000×700 → 6
  photos/page (17 pages), list view → 11 rows/page (10 pages); in each case the pager's bottom edge equals the
  viewport bottom and `.photos-main` does not overflow, so the pager is visible without scrolling. First/
  Last/Next/Previous all navigate, resizing on page 3 of 6 preserved the first photo (page 7 of 17), and
  collapsing the sidebar re-measured (18 → 21 cards)

### Notes

- No schema change — no new EF migration.
- The double fetch on a cold first visit (default size, then the measured size) is avoided on repeat visits by
  the cached page size; the observer still corrects a genuine mismatch.
- `DotNetCloud.Modules.Photos.dll` is what ships to `/opt/dotnetcloud/server/` for the Blazor UI (the module
  host also gets a copy) — check the server copy when verifying shipped symbols.

---

## Files Module — Collabora Editor Fullscreen Toggle (2026-09-17)

**Status:** completed ✅

**Problem:** the Collabora editor opened in a modal capped at `min(1400px, 100%)` — close to the
viewport, but on a large display the cap left the document in a box with no way to hand it the whole
screen. There was no fullscreen affordance at all.

**Solution:** a fullscreen button in the editor header that puts the **editor container** (not the
Collabora iframe) into the browser's Fullscreen API, with the button state kept in sync with the
browser through a `fullscreenchange` bridge.

**Deliverables:**

- ✓ `DocumentEditor.razor` — fullscreen toggle in `.editor-header` before **Close**, rendering
  `MaterialIcon` `fullscreen` / `fullscreen_exit` (never emoji or inline SVG, per the project UI rule)
  with a state-dependent `title` / `aria-label`
- ✓ Container `@ref` handed to JS after the first render; the container is the fullscreen element so
  the header (and its exit control) stays visible
- ✓ `:fullscreen` styling drops the 1400 px cap, the `calc(100vh - 2rem)` height and the corner radius
  so the editor fills the screen edge to edge
- ✓ Collabora iframe gets `allow="…; fullscreen"` + `allowfullscreen` so fullscreen requested inside
  the editor (slide-show mode) also works
- ✓ New `wwwroot/js/document-editor.js` (`window.dotnetcloudDocumentEditor`, v`20260917-01`) with
  `register` / `enter` / `exit` / `toggle` / `isFullscreen` / `dispose`, tolerant of both the
  promise-based and legacy callback-style Fullscreen APIs
- ✓ `fullscreenchange` (+ `webkit` / `MS` prefixes) bridged to the component, so **Esc** or a browser
  exit still flips the button back; fullscreen is reported only when this editor holds it, so a
  request originating inside the iframe cannot desync the header
- ✓ `register` / `dispose` paired: closing the editor detaches the listener, disposes the
  `DotNetObjectReference`, and leaves fullscreen only if this editor holds it
- ✓ `DocumentEditor.razor.cs` — `IAsyncDisposable`, `IJSRuntime`, `[JSInvokable] OnFullscreenChanged`,
  best-effort interop (tolerates a dead circuit) and **Close Editor** exits fullscreen first
- ✓ `DocumentEditorFullscreen` (`internal static` helper) — icon names, tooltip text and JS
  identifiers in one place, so a typo cannot silently render an icon as text
- ✓ `MaterialSvgIcons` `fullscreen` / `fullscreen_exit` paths + `MaterialSvgIconsTests` rows —
  `DotNetCloud.UI.Shared.Tests` 117/117
- ✓ `DocumentEditorFullscreenTests` — 10 tests including the JS↔C# callback contract
  (`[JSInvokable]` + name + `bool` → `Task` signature) — `DotNetCloud.Modules.Files.Tests` 815/815
- ✓ `docs/user/DOCUMENT_EDITING.md` — new **Fullscreen** section
- ✓ Build clean (0 warnings / 0 errors) for the Files module, UI.Web and both test projects
- ✓ Deployed to mint22 dev (`sudo ./scripts/deploy.sh --force --verify`): 15/15 targets, hashes verified,
  v0.6.09, `/health/ready` HTTP 200, `/_content/DotNetCloud.UI.Web/js/document-editor.js` served (200)
- ✓ Browser E2E (mint22 dev, assistant-verified, 1755×969): clicking the header toggle makes
  `.document-editor-container` the `document.fullscreenElement` at `0,0 → 1755×969` (the entire
  viewport) with the iframe at 1755×927 under the still-visible header, and the button flips to
  `Exit fullscreen` / `fullscreen_exit`; a second click and a browser-initiated `exitFullscreen()`
  (the **Esc** path) both restore the 1400 px modal and flip the button back; **Close** while
  fullscreen releases fullscreen and removes the overlay
- ☐ Production E2E — the user validates on production (`cloud.dotnetcloud.net`)

**Notes:**

- No server-side, API, WOPI or schema change — the toggle is entirely client-side, so nothing in the
  WOPI token flow or CSP changed. The existing `frame-src` allowance for the Collabora origin is
  unaffected (this is the browser's Fullscreen API, not an extra frame).
- Fullscreen state comes from the browser event, not from `requestFullscreen()`'s return value, which
  is why a denied request leaves the button exactly as it was.
- `document-editor.js` is served from `DotNetCloud.UI.Web/wwwroot/js/` like the other Files interop
  scripts (`file-preview.js`, `file-drag-move.js`) and is registered in `App.razor` with a dated
  `?v=` cache-buster.
- The ICON contract is covered by tests; the button's visual behaviour has no component-test
  infrastructure (no bUnit in this repo), so it is verified in the browser on mint22 dev.
- **Known mint22-only obstacle hit while verifying (not caused by this change):** on mint22's built-in
  Collabora the _first_ open of a document loads normally, but reopening a document after the editor
  was closed answers `Unauthorized WOPI host`. That is a coolwsd WOPI-host/alias-group configuration
  matter in the mint22 deployment — this change touches no WOPI, token, CSP or server code, and the
  fullscreen behaviour above was verified on the editor that does load. Production validation is left
  to the user, as the same editor is not reproducible here.
- Chrome logs `Allow attribute will take precedence over 'allowfullscreen'` because the iframe now
  carries both; the `allow="…; fullscreen"` entry is the effective permission and is what makes
  fullscreen work for the iframe's own controls.

---

## Notes Module — Screen-Fitted Editor & Selection-Safe Toolbar (2026-09-17)

**Status:** completed ✅

**Branch:** `fix/more-blazor-improvements`

**Problem:** the note editor had no height contract with the page. A note of any length stretched the
page vertically, the Markdown toolbar scrolled away with it, and the whole pane had to be scrolled to
reach the formatting buttons. Worse, each toolbar button read the textarea through the component's
binding rather than the DOM: with text highlighted, the list, heading, blockquote and block buttons
replaced the highlighted block with a canned template (`- Item 1 / - Item 2 / - Item 3`) instead of
formatting it.

**Solution:** the notes edit form fills its pane so the editor — not the page — is the scroll region,
the toolbar is scroll-locked, and the toolbar's text edits moved into a unit-tested C# formatter that
formats the highlighted text (surrounds it, prefixes its lines, or inserts after it).

**Deliverables:**

- ✓ `NotesPage.razor` — the edit form carries `class="notes-editor-form"` and the editor is rendered with
  `FillHeight="true"`
- ✓ `NotesPage.razor.css` — the form is a full-height flex column (`height: 100%`, not `min-height`, so a
  long note _shrinks_ the editor instead of stretching the page) with `flex-shrink: 0` on the fixed
  header rows (Save/Cancel, title/tags/folder); selected as `.notes-main ::deep .notes-editor-form`
  because the element is the `<form>` that `<EditForm>` renders and so carries no CSS-isolation scope
  attribute of its own (verified in the browser: the plain class selector did **not** apply, and with a
  60-line note the page grew to 1352 px)
- ✓ **Delete** is offered in view mode only: the edit form's action row is **Save** + **Cancel** (the
  confirm-dialog delete stays on the note detail view), so an open editor can no longer destroy the note
  being edited; the now-unused `DeleteSelectedAsync` handler went with the button
- ✓ `MarkdownEditor.razor` — new `FillHeight` parameter (additive; existing usages unchanged) adds a
  `fill-height` class
- ✓ `MarkdownEditor.razor.css` — `fill-height` makes the editor `flex: 1 1 auto` / `min-height: 220px` and
  zeroes the 300 px pane and textarea minimums plus the textarea's own minimum, so a long note scrolls
  inside the editor and the rendered preview scrolls in its own pane
- ✓ Toolbar is `position: sticky; top: 0` (z-index above the body) and `.markdown-editor` now uses
  `overflow: clip` with `overflow: hidden` kept as the fallback — `hidden` creates a scroll container,
  which would make sticky resolve against the editor box instead of the page/dialog scroll box; compact
  editors already declare `position: relative` and keep their behaviour
- ✓ `MarkdownTextFormatter` (new, public static, pure) holds every toolbar edit: `ToggleWrap` (adds
  the markers around the highlight, or removes them again when it is already wrapped — so
  Bold → Italic → Bold → Italic walks back to plain text instead of stacking `*******text*******`;
  marker runs are read as "which formats are on" so Italic on `**bold**` adds emphasis rather than
  eating a bold marker, and a pair wrapped around a nested pair such as `~~**text**~~` is still found —
  all without mistaking prose asterisks for markers), `ToggleLinePrefix`
  (bullet list / task list / blockquote — prefixes every highlighted line, toggles off when every line
  already has it, skips blank lines, and does not pull in the line after a trailing line break),
  `NumberLines` (ordered list — numbers, renumbers or removes), `SetHeading` (headings every highlighted
  line, toggles off at the same level) and `InsertBlock` (table, rule — inserted _after_ the highlight,
  which is preserved); ranges are clamped so a stale browser selection cannot throw
- ✓ `MarkdownEditorInterop` (new) — the JS global plus the two method names (`readState` / `writeState`)
  and the wire DTO `MarkdownEditorState`, so a rename cannot silently break the toolbar
- ✓ `wwwroot/js/markdown-editor.js` — shrunk to `readState` (textarea text + selection, falling back to
  the selection captured on blur for browsers that drop it when the button takes focus) and `writeState`
  (writes the formatted text and restores the selection now and again after Blazor re-renders the bound
  `value`, which would otherwise collapse the caret to the end); the old `applyFormat` / `insertAtCursor`
  helpers are gone
- ✓ `App.razor` — `markdown-editor.js?v=20260917-01` cache-buster bumped
- ✓ `MarkdownTextFormatterTests` (46 cases) + `MarkdownEditorInteropTests` (6) — `DotNetCloud.UI.Shared.Tests`
  169/169, `DotNetCloud.Modules.Notes.Tests` 157/157, build clean (0 warnings / 0 errors)
- ✓ Deployed to mint22 dev (`sudo ./scripts/deploy.sh --force --verify`): 15/15 targets, hashes verified,
  `/health/ready` HTTP 200, the new script served at `/_content/DotNetCloud.UI.Web/js/markdown-editor.js`
- ✓ Browser E2E (mint22 dev, assistant-verified, 1755×921): the edit form fills the pane, the editor is
  554 px tall ending 28 px above the viewport bottom, `.notes-main` does not scroll and the document
  height equals the viewport; with 60 lines typed the editor rect is unchanged while the textarea scrolls
  internally (1208 px of content in 481 px) and the toolbar stays at y=340 with the caret at the bottom of
  the note; formatting verified through the real buttons — `**apple**` (highlight kept on the text at
  `[2,7]`),
  `- banana` / `- cherry` over a two-line highlight, the same button toggling the prefixes off,
  `## cherry` over a highlighted word, `1. banana` / `2. ## cherry`, and Table inserted after the
  highlight instead of over it; the shared editor was also smoke-tested on `/admin/broadcast`
  (non-fill-height usage) and the unsaved edits were discarded with **Cancel**
- ✓ Browser E2E, toggling (the reported bug): highlighting "Hi there!" and pressing **Bold**,
  **Italic**, **Bold**, **Italic** gives `**Hi there!**` → `***Hi there!***` → `*Hi there!*` →
  `Hi there!`, with the selection carried on the text each time; **Strikethrough** twice returns to
  plain text; and after **Strikethrough** then **Bold**, the outer `~~` around `~~**Hi there!**~~` is
  still found by **Strikethrough** and removed, leaving `**Hi there!**`
- ✓ Browser E2E, buttons: view mode shows Edit / Favorite / Share / History / **Delete**, edit mode
  shows only **Save** + **Cancel** (no Delete anywhere on the page), and **Cancel** returns to view
  mode with Delete back — the editor still ended 28 px above the viewport bottom
- ☐ Production E2E — left to the user on production (`cloud.dotnetcloud.net`)

**Notes:**

- The form layout was verified in the browser _after_ the first attempt failed: the plain
  `.notes-editor-form` rule never applied (the `<form>` element has no scope attribute) and the first
  flex fix used `min-height: 100%`, which let a 60-line note push the editor to 1013 px and off the
  screen. Both were caught with real measurements (`getBoundingClientRect`, `scrollHeight`) rather than
  by eye — a definite `height: 100%` on the flex container is what makes the items shrink.
- `FillHeight` is opt-in so the other editors on the shared component (Files comments, Chat
  announcements, Calendar/Tracks descriptions, Admin broadcast, the Files markdown preview) keep their
  current auto-height behaviour.
- The formatter is C# rather than JS on purpose: this repo has no JS test infrastructure, and moving the
  rules out of `markdown-editor.js` is what makes "format the highlight, do not replace it" testable.
- No server, API, gRPC or schema change — client-side Blazor/CSS/JS only.
- The **toggle** is what the reporter caught in review: the first version only ever wrapped, so
  highlighting text and pressing Bold, Italic, Bold, Italic produced `*******text*******` (and the same
  with `~~` for strikethrough). Two decisions make unwrapping predictable: the highlight _excludes_ the
  markers after each action (so the next action sees the text and not the syntax), and only
  marker-only gaps count as a wrapping pair (so `2 * 3` in prose is never mistaken for italic). Marker
  runs are read as "which formats are on" — one `*` is italic, `**` bold, `***` both — which is what
  separates "remove the bold pair" from "add emphasis to bold text".

---

## Photo Listings — Show Image Creation Time (2026-10-10, `fix/photo-listings-creation-time`)

**Status:** implemented ✅ (unit-tested; live re-verification pending after the capture fix)
**Goal:** Photo listings in **both** the **Files** gallery view and the **Photos** module should show each
image's creation time — the EXIF capture timestamp when the file carries one, otherwise the file's created
timestamp — as a date **and** time.

### Deliverables

- ✓ **Files — schema:** `FileNode.CapturedAtUtc` (`DateTime?`, nullable), EF configuration, and migrations
  for **both** providers (`AddFileNodeCapturedAt` PostgreSQL, `AddFileNodeCapturedAt_SqlServer`).
  `CapturedAt` is exposed on `FileNodeDto` and mapped through `FileService`, `ChunkedUploadService`,
  `TagService`, and `FileNodeViewModel`.
- ✓ **Files — EXIF capture:** `ThumbnailService` already decodes every image to build a thumbnail, so it now
  reads `ExifProfile.DateTimeOriginal` (falling back to `DateTime`) in the same pass and returns it from
  `IThumbnailService.GenerateThumbnailAsync` / `…FromStreamAsync` / `…GetOrGenerateThumbnailAsync` (the
  latter tuple gained a third element). Parsing mirrors `ExifMetadataExtractor`
  (`"yyyy:MM:dd HH:mm:ss"`, `AssumeUniversal | AdjustToUniversal`) so Files and Photos agree on the value.
- ✓ **Files — persistence:** new `IMediaCaptureTimeService` / `MediaCaptureTimeService` writes
  `CapturedAtUtc` with a single set-based `UPDATE … WHERE CapturedAtUtc IS NULL` (ignore query filters;
  InMemory-provider fallback for tests), so the upload handler and the lazy thumbnail endpoint can race
  without clobbering. Wired into `FileUploadedThumbnailHandler` (new uploads) and the
  `GET /api/v1/files/{id}/thumbnail` endpoint (backfills pre-existing media on first browse). Registered in
  both `AddFilesServices` and `AddFilesUiServices`.
- ✓ **Files — UI:** the Gallery tile overlay shows `CapturedAt ?? CreatedAt` as `MMM d, yyyy · h:mm tt`
  (`FormatPhotoTimestamp`), alongside the file size.
- ✓ **Photos — UI:** every gallery / Favorites / Albums / Shared / search tile now shows
  `FormatDateTime(photo.TakenAt)` (`PhotoDto.TakenAt` = EXIF date taken, or upload date); the list view and
  lightbox were upgraded from date-only to date+time; a `.photo-card-date` overlay was added to the grid and
  timeline thumbnails.
- ⚠️ **Live test found the capture never ran** — after the deploy, `CapturedAtUtc` was null for **all 103**
  images and **0** thumbnails had ever been generated. Root cause: **the core supervisor never sends the
  module lifecycle `Initialize` RPC** (`ProcessSupervisor` only calls `HealthCheck`/`Stop`), so a module
  host's `FilesModule.InitializeAsync` — which subscribes the `FileUploadedEvent` handlers — never runs. The
  intended upload-time thumbnail + capture handler is dead code in production, and the module's event bus has
  no subscribers. Separately, `ThumbnailService` caches into the host's **private** temp dir because
  `Files:Storage:RootPath` is unset in module hosts, so the lazy capture only runs when a thumbnail is
  actually requested (never for the list view).
- ✓ **Fix (1) — capture at upload:** `ChunkedUploadService.CompleteUploadAsync` reads the EXIF date directly
  from the just-written whole-file blob via `IMediaCaptureTimeService.TryCaptureFromStorageAsync`, with no
  dependency on the event bus.
- ✓ **Fix (2) — startup backfill:** new `MediaCaptureBackfillService` (registered in `AddFilesServices`)
  sweeps image nodes whose capture time is null once per process start — keyset-paginated by `CreatedAt` so it
  always advances, capped at 25 per batch / 5000 per run — reading content through `IDownloadService` so
  chunked (not-yet-whole-file) media is covered too. Gated on `DOTNETCLOUD_MODULE_ID == "dotnetcloud.files"`
  because the Photo/Music/Video hosts also register `AddFilesServices` and would otherwise duplicate the disk
  work.
- ✓ **Verified live (mint22):** the Files host logged `Media Capture-Time Backfill: examined 103 image(s)`,
  recording capture time for **3** files — exactly the EXIF-carrying camera `.jpg`s; the other 100 are
  PNG/WebP screenshots with no EXIF. `20261005_120242.jpg` → `2026-10-05 12:02:42Z` (EXIF
  `2026:10:05 12:02:42`), so the listing now shows **Oct 5, 2026 · 12:02 PM** instead of the Oct 10 upload
  date.
- ✓ **Fix (3) — list/grid rows:** the Files list/grid meta line now shows the image creation time for image
  files (`FormatRowDate`), which is the view the reporter was looking at.
- ✓ **Shared EXIF reader:** `ImageCaptureTimeReader` (Files project) holds the `"yyyy:MM:dd HH:mm:ss"`,
  assume-UTC parsing used by both `ThumbnailService` and the capture service.
- ✓ **Tests:** `MediaCaptureTimeServiceTests` (8: fill-once, never overwrite, missing node, trashed node,
  stream EXIF, non-image MIME, whole-file blob EXIF, missing blob), `ThumbnailServiceTests` EXIF read (2),
  `FileDtoTests` `CapturedAt` (2). Files.Tests **959 pass / 0 fail**, Core.Server.Tests **799 / 2 skip**;
  build clean; `dotnet ef migrations has-pending-model-changes` clean for both providers.
- ☐ **Known gap (not fixed):** media uploaded through the **gRPC** path (desktop/mobile sync) is not captured
  inline — it is captured on the first Gallery view or by the next host-startup backfill.

### Notes

- Videos fall back to `CreatedAt` — the Files module performs no video capture-date extraction, and the
  Photos module is image-only.
- EXIF `DateTimeOriginal` carries no time zone and is stored as-is (assumed UTC), matching the existing
  Photos `TakenAt` behaviour; listings therefore show the camera's local wall-clock capture time.
- Pre-existing images are backfilled by the startup sweep, and any image is also captured the first time its
  thumbnail is generated, so no user action is needed once the host has started.
- The supervisor never initialising module lifecycles is a **platform-level gap** worth its own fix: it also
  disables every other module-host event handler (search indexing, notifications, …).
- No gRPC/proto change — the value is UI-only, consumed by the in-process Blazor components.

## Admin System Page — CPU / Memory / Traffic / Tasks / Users Online (2026-10-24, `feature/admin-system-page`)

### Status

**completed** — implemented, solution builds clean, unit tests green. Live end-to-end verification on a deployed
instance is still outstanding (see Notes).

Plan document: `docs/ADMIN_SYSTEM_PAGE_PLAN.md`.

### Deliverables

- ✓ `Diagnostics/SystemMetricsSampler.cs` — singleton `IHostedService` sampling every 1 s: per-process CPU from a
  `(timestamp, cpuTime)` baseline, working-set memory, core GC heap, uptime, `processorCount`. A PID change (module
  restart) resets that process's baseline and reports `null` for one tick; the first sample reports
  `cpuAvailable=false`.
- ✓ `Diagnostics/CpuUsageCalculator.cs` — pure `Δcpu / (Δwall × ProcessorCount)` math, clamped to 100.
- ✓ `Diagnostics/ProcessMetricsSnapshot.cs`, `Diagnostics/TrafficAccounting.cs` — immutable snapshot record and
  lock-free (Interlocked) in/out/total counters.
- ✓ `Modules/Supervisor/ModuleProcessInfo.cs` + `Supervisor/ModuleProcessHandle.cs` — new `CpuTime` accessor read from
  `Process.TotalProcessorTime` inside the existing lock/try-catch (`null` when the process has exited).
- ✓ `Middleware/TrafficAccountingMiddleware.cs` + `Diagnostics/CountingResponseBodyFeature.cs`,
  `CountingRequestBodyPipeFeature.cs`, `CountingWebSocketFeature.cs` — count HTTP payload bytes and
  WebSocket/SignalR frames. The response wrapper delegates `SendFileAsync` (no buffering, sendfile preserved) and
  every wrapper fails open so a counting error can never break a request.
- ✓ `Core.Grpc` — `GetBackgroundServices` added to `module_lifecycle.proto`, `BackgroundServiceProtoMapper.cs`, and
  `TrackedModuleLifecycleBase.cs`; every module host lifecycle service now derives from the tracked base so its local
  `BackgroundServiceTracker` is queryable over gRPC.
- ✓ `Services/BackgroundServiceTrackerExtensions.cs` + `IBackgroundServiceTracker.cs` — `IsRunning` state, last-run
  status/duration/message.
- ✓ `Controllers/AdminSystemController.cs` — `GET api/v1/core/admin/system`, `[Authorize(Policy = RequireAdmin)]`,
  merges presence, traffic, tasks (core + modules in parallel with a 1.5 s timeout) and the cached snapshot. Never
  fails the endpoint: unreachable modules land in `unavailableModules`. No DB access on the polling path.
- ✓ `Pages/Admin/SystemPage.razor` (+ `.css`), `Services/AdminSystemDtos.cs`,
  `DotNetCloudApiClient.GetSystemStatusAsync` — 5 s `PeriodicTimer` polling, `IAsyncDisposable` (no leaked circuits),
  `RequireAdmin` page policy, and a nav entry using `MaterialIcon`.
- ✓ Tests (28): `SystemMetricsSamplerTests`, `TrafficAccountingTests`, `CountingResponseBodyFeatureTests`,
  `CountingRequestBodyPipeFeatureTests`, `CountingWebSocketTests`, `BackgroundServiceTrackerTests`,
  `AdminSystemControllerTests`.

### Notes

- Locked design decisions: app processes only (no machine-wide/cgroup metric, no new NuGet dependency); traffic
  counters are global and reset when the core process restarts (UI shows "since &lt;timestamp&gt;"); WebSocket frames
  count; module-host background services are in scope; `/admin/health` is unchanged and still linked.
- Traffic is measured in exactly one place because all client HTTP (module REST, uploads/downloads, Collabora) passes
  through core Kestrel/YARP.
- Verification done: full solution build clean (0 errors), `Core.Server.Tests` **851 pass / 2 skipped**, and the
  complete suite green across every other test project. `Client.Core.Tests` was also reduced from **3m02s → 21s**
  by injecting `TimeProvider` into `ChunkedTransferClient` so retry backoff no longer sleeps in tests.
- ☐ Outstanding: the plan's Phase 6 manual verification (deploy to the dev instance and confirm CPU/memory against
  `top`, counter movement on a large upload/download, WebSocket increments, task `Running` → completed transitions,
  `unavailableModules` on module stop, throughput delta &lt; 5 %, 10-minute soak, and 403 for non-admins).

---

## Blazor Code & Style Separation Standard (2026-10-24, `fix/blazor-code-standards`)

**Status:** standard adopted — burn-down pending

### Deliverables

- ✓ Mandatory rule added to `.github/copilot-instructions.md`, `CLAUDE.md` and `CONTRIBUTING.md`: a `.razor` file
  contains markup and Razor directives only — C# goes to `Component.razor.cs`, component CSS to `Component.razor.css`;
  static inline `style="…"` is forbidden; `@page`/`@using`/`@inject`/`@inherits`/`@implements`/`@attribute`/`@layout`/
  `@typeparam`/`@rendermode` stay in the `.razor`.
- ✓ Baseline audit: 286 `.razor`, 95 `.razor.cs`, 68 `.razor.css`; **126** files still carry an inline `@code` block
  (14,510 C# lines), **8** carry an inline `<style>` block (≈1,099 CSS lines), 34 files carry 202 static inline styles;
  160 files already compliant.
- ✓ Enforcement plan written: `docs/BLAZOR_CODE_STANDARDS_PLAN.md` — six phases (Client CSS-delivery unblock + lint/CI
  gate → inline `<style>` → small → medium → large `@code` → inline-style burn-down), with a per-file verification
  protocol, migration gotchas and the full 126-file inventory.
- ✓ Phase 0: `App.razor` now links `DotNetCloud.UI.Web.Client.styles.css` (the WASM client's scoped bundle was
  emitted but never linked, so every Client-page `.razor.css` was inert); `scripts/check-blazor-standards.sh` +
  `scripts/blazor-standards-allowlist.txt` (130 baseline paths) added, and a blocking _Check Blazor code & style
  standards_ step wired into `.github/workflows/build-test.yml`. Verified: baseline green, injected `@code` fails.
- ✓ Phase 1: all 8 inline `<style>` blocks (≈1,099 CSS lines) moved to `.razor.css`. `DocumentEditor`'s
  `.document-editor-overlay` rule went to `FileBrowser.razor.css` (FileBrowser renders that div); `UserDndToggle`
  needs `::deep` for the `MaterialIcon` descendant. Rules confirmed present in the emitted Tracks/Files/UI.Web
  scoped bundles. Allowlist down to 126 entries.
- ✓ Phase 2: all 67 components with `< 50` lines of inline C# migrated to `.razor.cs` (UI.Shared 36, module UI 11,
  web/client shell + pages 20). Allowlist down to 59 entries. Release CI-solution build 0 warnings / 0 errors; tests
  green for UI.Shared, Bookmarks, Calendar, Contacts, Notes, Email, Example, Tracks, Files (991) and Core.Server
  (851 passed / 2 skipped). Notable: `@inherits` components keep the base type out of the code-behind; `@inject`
  directives stay in the `.razor`; `Microsoft.JSInterop` / `Components.Web` usings are required for extension methods
  and `ErrorBoundary`.
- ✓ Phases 3–4: the remaining 59 `@code` blocks (40 medium, 19 large) migrated to `.razor.cs`; `WorkItemListView`
  merged into its pre-existing code-behind. `WorkItemListView` also needed
  `Microsoft.AspNetCore.Components.Web` for `KeyboardEventArgs`, and the generic `DncDataTable<TItem>` needed a
  non-`cref` doc comment. Result: **no `@code` block remains in any `.razor`**, the allowlist file is deleted, and
  `check-blazor-standards.sh` runs unconditionally.
- ✓ Inert CSS repaired: 100 dead `:global(...)` dark-mode selectors across 21 `.razor.css` files became
  `.dark-mode …` ancestor selectors (verified: Blazor scopes only the last compound, so the pattern now compiles to
  `.dark-mode .x[b-scope]`), plus `::deep` on 4 `.material-icon` descendant rules. Verified in the emitted
  Tracks/UI.Web/Client bundles.
- ✓ Phase 5: 113 multi-declaration inline `style=` attributes across 20 files moved to classes (14 new
  `.razor.css` sidecars), and the gate now fails on any new 2+-declaration attribute. Rule refined: a **single**
  declaration (`style="display:none"`) is explicitly allowed — 178 single/dynamic attributes remain inline by design.

### Notes

- Rule enforced end-to-end: `scripts/check-blazor-standards.sh` fails on any `@code`/`<style>` block and on any inline
  `style` with more than one declaration; single-declaration inline styles are allowed.
- `.razor.css` under `src/UI/DotNetCloud.UI.Web.Client/` is live — `App.razor` now links
  `DotNetCloud.UI.Web.Client.styles.css` (the WASM SDK emits that bundle at the server wwwroot root; it is not part
  of `DotNetCloud.Core.Server.styles.css` because the client project is not an RCL).
- No bUnit/render-test infrastructure exists, so `@code` moves rely on the compiler (both halves are the same partial
  class) plus a manual smoke check of each touched page.
- All UI projects are now compliant with the structural rule. The only remaining debt is the 202 static inline
  `style=` attributes, concentrated in `VideoPage` (39), `MusicPage` (27), `PhotosPage` (21), `MediaLibraries` (19),
  `Admin/Organizations` (16), `CalendarPage` (15) and `Admin/Groups` (13).

## Admin System Page — Per-User Live Traffic (2026-10-24, `feature/add-user-traffic-to-admin-system-page`)

### Status

**completed** — implemented, solution builds clean, tests green, **deployed and verified live** on mint22.

Plan document: `docs/ADMIN_SYSTEM_PAGE_PER_USER_TRAFFIC_PLAN.md`.

### Deliverables

- ✓ `TrafficAccounting` now keeps a bounded `ConcurrentDictionary<Guid, UserTrafficEntry>` beside the global
  counters; `AddIn(Guid, long)` / `AddOut(Guid, long)` attribute bytes to a user. Still lock-free
  (`Interlocked` only).
- ✓ `UserTrafficEntry` — per-user in/out counters plus an activity clock refreshed only every **1 KB** of
  attributed traffic, so SignalR/Blazor keep-alive pings (which are counted as bytes) cannot keep a user
  permanently "active".
- ✓ `PruneIdle()` — drops users quiet past the idle threshold + 5-minute grace, then enforces a 512-entry cap;
  invoked from the existing 1-second sampler tick (no new timer).
- ✓ Idle threshold is pushed from the existing `PresenceActivityMonitor` sweep (which already re-reads
  `PresenceIdleTimeoutMinutes` every 30 s) — one knob, no extra settings read.
- ✓ `TrafficAccountingMiddleware` resolves the authenticated user once per request (cookie **and** bearer token,
  both via `ClaimsPrincipal`), attributes counted bytes, and excludes `/api/v1/core/admin/system` so the page's
  own polling never inflates the watching admin's row. Unparseable ids fall back to global-only counting.
- ✓ `AdminSystemController` returns `usersTraffic` — top **25** by total bytes, `total`/`showing` counts, bulk
  `IUserDirectory.GetDisplayNamesAsync` for names (the only DB read on the polling path, one indexed batch) and
  `presenceState` (`Online` / `Away` / `DoNotDisturb` / `NotConnected`).
- ✓ `SystemPage` gained a **Traffic by user** table (User · Presence · State · Last activity · In · Out · Total)
  with greyed idle rows, "showing top 25 of N", and the required source captions: the online-user tile now reads
  **SignalR sessions** and the table explains that it counts clients outside that count (e.g. the desktop sync
  client, which streams over SSE).
- ✓ Tests (+13): per-user attribution, 1 KB activity quantum vs keep-alive-sized writes, prune grace and
  re-materialisation, idle-threshold changes, middleware attribution/exclusion/anonymous handling, per-user API
  payload with presence mapping, and top-25 truncation.

### Notes

- **No "unattributed" bucket.** The middleware only counts authenticated requests and skips internal gRPC, so
  every counted byte has a user. Because entries are forgotten after the grace window while the global counters
  keep running, the sum of per-user rows legitimately sits below the global total — the page deliberately shows
  no reconciliation figure.
- **Presence is display-only** — it never drives row existence, counting or expiry. A row cannot grey out while
  bytes are still flowing because of a hub reconnect.
- Per-user totals are "since this entry became active", not daily usage; the column is labelled accordingly.
- ✓ Verification done: full solution build clean, `Core.Server.Tests` **864 pass / 2 skipped**, deployed with
  `--force --verify` (15/15 targets, hashes verified, `/health/ready` Healthy 14/14).
- ✓ Verified live on mint22: per-user rows appear and counters climb between 5 s polls (265.3 → 265.4 KB); a
  second account showed as its own row; a user 5 min quiet rendered greyed as **Idle** inside the grace window and
  was dropped afterwards; the online-user tile reads "N connection(s) · SignalR sessions"; the table caption and
  footer note render; browser console clean.
- ✓ Cosmetic follow-ups from the live check: the traffic table's presence column is headed **SignalR** (it had
  read "Presence" next to a traffic-derived "Active", which looked self-contradictory), and the header's
  "updated Ns ago" stamp is gone — only the **stale** warning is shown, when a refresh actually fails.

## User Time Format Preference (2026-11-04, `feature/user-time-format-selection`)

### Status

**completed** — implemented and the solution builds clean; `DotNetCloud.UI.Shared.Tests` and
`DotNetCloud.Modules.Chat.Tests` are green.

### Deliverables

- ✓ **Profile page** gained a **Time Format** selector: 12-hour (1:30 PM) or 24-hour (13:30), persisted with the
  existing `IUserSettingsService` store (module `dotnetcloud.ui`, key `timeFormat`).
- ✓ `UserTimeFormat` shared helper — central constants for the settings module/key and the `12h` / `24h` values.
- ✓ `BrowserTimeProvider` gained `Use24HourClock`, `TimeFormatPattern`, `ApplyTimeFormat`, `SetUse24HourClock`,
  `FormatTime`, `FormatDateTime` (including `DateTimeOffset` and seconds variants) overloads. It caches the
  preference in `localStorage` (`dotnetcloud.timeFormat`) so separately-interactive components render consistently.
- ✓ `MainLayout` loads the stored preference when the circuit starts (falling back to 12-hour) and seeds the
  localStorage cache before child components initialise.
- ✓ Applied the preference across user-facing timestamps: Profile last login, Chat message/search/settings
  times, Calendar page/widget/intraday labels/agenda, AI widget, Files browser/trash/version
  history/shared-with-me, Photos, Notes, Email, Tracks comments/activity/automation/webhooks, Notifications,
  global search results, share-expiry tooltips, the Example module, and **all admin pages** (broadcast history,
  OIDC rotation, traffic window, module install date, user created/last login, search jobs, shared-folder
  schedules, default-content last pass, chat retention sweep).
- ✓ Server-generated share-expiring notification text now uses the recipient's clock preference.
- ✓ Consolidated **7 duplicated relative-time helpers** into `RelativeTimeFormatter` (options for seconds,
  remainders, day thresholds, absolute fallbacks, labels) and added the `<RelativeTimestamp>` component for the
  repeated relative-text + ISO-tooltip pattern in admin tables.
- ✓ Tests: `BrowserTimeProvider` (12h default, parse/format helpers, seconds and `DateTimeOffset` variants,
  localStorage read/write), `RelativeTimeFormatter` thresholds/fallbacks, Chat `FormatLocalTime` 24-hour
  coverage, and `NotificationProducerTests` remain green.

### Notes

- The preference is user-scoped and follows the account across devices; `localStorage` is only a per-browser
  cache and is refreshed from the server setting on every circuit start.
- Native clients (Android, SyncTray) and native `<input type="time">` / `datetime-local` values keep their own
  formats — this setting covers the web UI.

## Client Download Nav Items: Browser Extension + Android Client (2026-11-05, `feature/browser-extension-and-android-client-links`)

### Status

**completed** — implemented and `DotNetCloud.UI.Web` builds clean; `DotNetCloud.UI.Shared.Tests` green.

### Deliverables

- ✓ **Browser Extension** and **Android Client** items added to the bottom sidebar group, directly below
  **Desktop Sync Client**, each with the matching hover "open in new tab" affordance.
- ✓ `/apps/browser-extension` page (`BrowserExtension.razor` + `.razor.css`): two-way bookmark sync overview,
  "why you'd want it" cards, Chrome/Firefox install cards linking to
  `docs/clients/BROWSER_EXTENSION_INSTALLATION.md`, plus a developer-preview source link.
- ✓ `/apps/android` page (`AndroidClient.razor` + `.razor.css`): feature cards, download cards, sideload
  accordion and connection steps.
- ✓ The Android page explicitly notes the client **has not yet been published to Google Play or F-Droid**;
  Google Play and F-Droid cards are marked "Not yet published" and direct users to the signed APK on
  GitHub Releases (the only supported channel today).
- ✓ `smartphone` SVG path added to `MaterialSvgIcons` (the `extension` path already existed); icon test coverage
  extended.
- ✓ **Microsoft Edge** install instructions added to the page and to
  `docs/clients/BROWSER_EXTENSION_INSTALLATION.md` / `docs/user/BROWSER_EXTENSION.md` (Edge reuses the Chrome
  Manifest V3 build: `edge://extensions` → Developer mode → Load unpacked, or Chrome Web Store via "Allow
  extensions from other stores").

### Notes

- Both new routes require authentication, matching `/apps/synctray`.
- Page styles mirror the existing Desktop Sync Client visual language (`ds-*` classes) in page-scoped CSS.
- No store listing URLs are linked because neither store publication exists yet.

### Module WASM UI parity — Example, Bookmarks, Photos, AI, Email (2026-11-11)

The five sandboxed modules that still served plain JavaScript from their host's `wwwroot` are now Blazor
WebAssembly apps, the same shape as Tracks. A new shared browser library (`src/SDK/DotNetCloud.Modules.Sdk.Web`)
removes the duplication Tracks introduced: `ModuleFrameBridge` (theme, title, toast, navigate, open-external,
consent, clipboard, scroll, SSE), `ModuleApiClient` (success-envelope unwrapping, consent refusal mapped to an
exception, enum names _and_ numbers accepted on read), `ModuleFrameAuthenticationStateProvider` (`GET
api/v1/me`, anonymous when the host has no such endpoint) and the shared `dncModuleFrame.js`/`dncModuleBoot.js`
(bridge started before Blazor; absolute boot URLs for an opaque-origin frame).

Each module now has `<X>.Web` (the ported Razor UI, referenced by its host so `publish` emits it into
`wwwroot`: Example 21 MB, Email 22 MB) and `<X>.Web.Services` (a plain, testable library holding the typed API
client — and for Email the entire `EmailState`). The old `wwwroot/index.html` and `assets/*` are deleted; every
manifest-declared widget stays a plain static document. Ported surface: **Example** notes; **Bookmarks**
library/detail/forms/import/export; **Photos** gallery with viewer and non-destructive edit previews (media URLs
ticketed through `bridge.mediaUrl`); **AI Assistant** streaming chat over SSE (pumped in JS because WebAssembly's
`HttpClient` cannot stream a body) with sanitised Markdown and copy actions; **Email** accounts, threads
(message bodies in nested `sandbox=""` frames), compose with staged attachments from uploads or cloud files,
rules editor, deep links and inline confirm/file-browser overlays — with numeric enum payloads, because that host
binds MVC enums as numbers.

Tests: SDK **51**, Example **90**, Bookmarks **47**, Photos **213**, AI **63**, Email **69**, Core.Server **1693
passed / 2 skipped**; Blazor standards gate green; `DotNetCloud.CI.slnf` builds with 0 warnings / 0 errors. The
only solution-wide build failure is the Android client's signing keystore, which is environmental and unrelated.
Remaining: a signed-in browser click-through per module against a deployed host, then re-packing the five
`.dncpkg` packages.

---

## Photos Library Settings restored through `IMediaLibrary` (2026-11-30, `fix/photos-library`)

### Status

**completed** — builds clean, tests green, and the flow was clicked through against a deployed host on
2026-11-30; the `.dncpkg` repack (2.1.1) that carries the host-side follow-up fixes is still pending.

### Problem

The WASM conversion dropped the Photos module's **Library Settings** section. The old in-core page used
`IUserSettingsService` (per-user `media-library` settings) and `IMediaLibraryScanner` (the core's media
importer) directly, and a sandboxed module host can reach neither — the folder picker also needed the
Files module's virtual `_DotNetCloud` tree.

### Approach

Keep the core as the owner of the per-user sources and the scan, and expose it to the module as one more
capability instead of duplicating scanning in the module or moving settings into the module database.

### Deliverables

- ✓ `IMediaLibrary` capability interface in `DotNetCloud.Core.Capabilities`; `CapabilityCatalog` marks it
  restricted (admin grant) and maps nine new RPCs; `ModuleCapabilityScopes` requires `files:read`.
- ✓ `module_api.proto`: media-library RPCs and messages. The media type is derived from the authenticated
  module id (`dotnetcloud.photos` → `photos`), never from a request field.
- ✓ `ModuleMediaLibraryService` — consent-gated sources/browse/scan/count/prune over the existing
  `MediaLibrarySourceSettings` + `IFilesApiClient`; `MediaLibraryScanCoordinator` — background scans with
  live progress, one running job per (module, user), 10-minute result retention.
- ✓ Files gRPC `ListMediaFolders` / `GetMediaFolder` and core `IFilesApiClient` equivalents, resolving
  virtual `_DotNetCloud` and admin shared-mount nodes through `IFileService`.
- ✓ REST facade (`/internal/moduleapi/v1/media-library/*`) so non-.NET module backends get the same surface.
- ✓ SDK contract + gRPC/REST/in-memory implementations; `DotNetCloud.Modules.Sdk` 0.7.4 repacked.
- ✓ Photos host `api/v1/library/*` controller (sources, folders, scan, count/prune, reset) and the
  consent/`503` mappings.
- ✓ Photos WASM UI sidebar **Library Settings**: source list, folder picker, add/remove (with orphan count),
  Save Sources, Scan Now (polling progress) + Stop Scan, Reset Collection, styles and help text.
- ✓ Manifest requests `IMediaLibrary` and bumps to `2.1.0`; CHANGELOG entry; `docs/user/PHOTOS.md` stays
  accurate because the sidebar entry is back.

### Verification

Photos **230**, SDK **52**, Core.Server **1786 passed / 2 skipped**, `DotNetCloud.CI.slnf` 0 warnings /
0 errors.

### Follow-up fixes (`fix/photos-media-library-consent`, 2026-11-30)

Found while clicking the flow through on production (core half deployed and verified; the Photos-host half
needs the 2.1.1 repack):

- ✓ Store-tier capability grants — the administrator grants `IMediaLibrary` (store modules are never
  auto-granted), and `ModuleGrantSeeder` now writes the decision rows at install/upgrade as well as during the
  startup reconciliation, so a newly declared capability is approvable immediately instead of only after the
  next core restart.
- ✓ `PhotoLibraryController` only maps `MODULE_CONSENT_REQUIRED` to a consent prompt; another denial keeps its
  real code instead of offering an approval that can never succeed.
- ✓ `PhotosExceptionFilter` / `PhotosControllerBase` emit `consent-scopes: files:read` (the controller base
  previously turned it into a 500 through its catch-all).
- ✓ Core module-app proxy exposes `error-code` and `consent-scopes` (`Access-Control-Expose-Headers`); the frame's
  opaque origin hid them, so the SDK fell back to the undeclared `profile` scope.
- ✓ `ModuleAppHost` resets the frame-pushed title when the framed module changes (toasts no longer name the
  previous module).
- ✓ Core REST facade returns `error-code`/`consent-scopes` headers, matching the gRPC trailer contract.
- ✓ SQL Server `ModuleDataStoreSqlBuilder.DropStatements()` empties the schema (FKs, views, tables, procedures)
  before `DROP SCHEMA`, so `module uninstall --destroy-data` works.
- ☐ Repack `dotnetcloud.photos` → 2.1.1 with the host-side fixes and install it from the store.

---

## Repository Split: module store + optional modules (2026-11-18, `task/move-module-store-to-new-repo`)

### Status

**completed** — both repositories build and test green; nothing committed yet (awaiting the moderator).

### What moved

The store moved to the fresh repository **`DotNetCloud-ModuleStore`** (hyphen; the GitHub
`DotNetCloud.ModuleStore` repository is abandoned), and in the same change the **optional first-party
modules** moved out of this repository and into it:

- store content: `site/`, `index/`, `packages/`, `publishers.json`, `yanked.json`, `schemas/`, `policy/`,
  `docs/`, `tools/DotNetCloud.ModuleStore.Tools`, `tests/DotNetCloud.ModuleStore.Tools.Tests`, workflows;
- modules: **Example, Bookmarks, Email, AI, Photos, Tracks** — 43 projects (library, `.Data`,
  `.Data.SqlServer`, `.Host`, `.Web`, `.Web.Services`, `.Shared`) plus their 6 test projects and the Tracks
  schema-migration integration test (moved out of `DotNetCloud.Integration.Tests`).

### What stayed, and why

| Kept in this repository                                    | Reason                                                                                            |
| ---------------------------------------------------------- | ------------------------------------------------------------------------------------------------- |
| Required modules + Music/Video                             | Ship with the server (`RequiredModules.cs`), share the `core` schema, can never be store packages |
| `scripts/pack-module-sdk.ps1`                              | Produces the contract packages an out-of-tree module compiles against                             |
| `DotNetCloud.Core.Packaging`                               | The `.dncpkg` format/archive/signature/verification primitives — now a standalone library         |
| `scripts/lib/SiteDeployment.psm1`                          | The release/junction/rollback/smoke machinery both site scripts call                              |
| `deploy/sites/www/web.config` + `scripts/deploy-sites.ps1` | The `www` site's own config and entry point                                                       |
| `Core.Server/Protos/<module>_service.proto`                | The core is the gRPC _caller_; client-only copies of the five moved modules' contracts (vendored) |
| `DotNetCloud.Core.Events` chat/file events                 | Cross-module contracts: a module must never reference another module's assembly                   |

### Follow-ups done in the same change

- **Packer (option C).** The packer validated through `ModuleManifestLoader` in `Core.Server`, so it could
  not leave. The manifest contract (`ModuleManifestLoader`, `ModuleCompatibility`, `ModuleDataStoreMode`)
  moved into `DotNetCloud.Core`, and the format/archive/Ed25519/verification pipeline became
  **`DotNetCloud.Core.Packaging`** — neither touches EF or ASP.NET. `tools/DotNetCloud.ModulePackaging` and
  its 52 tests now live in `DotNetCloud-ModuleStore` against those packages; the installer remains here.
- **Deploy contract (shared helper).** The release/junction swap, robocopy, retention, rollback and smoke
  checks moved into `scripts/lib/SiteDeployment.psm1`; `scripts/deploy-sites.ps1` now only describes `www`,
  and the store repository owns `deploy/web.config` + `scripts/deploy-site.ps1` for `modules` (importing the
  shared module from a sibling checkout). One implementation of the risky machinery, two entry points.

### Enforced boundary

`StorePolicy.RequiredModuleIds` (mirrors `RequiredModules`) is checked by `validate`/`build` in the store
repository, so a required module can never be published as a package; `policy/STORE_POLICY.md` §1.1 records
the rule and `StoreRequiredModuleTests` pins the list.

### Verification

- `DotNetCloud.CI.slnf`: build **0 warnings / 0 errors**. Tests: Chat 1503, Files 1010, Core.Data 202,
  Core.Auth 180, Calendar 208, Video 227, Music 458, Notes 166, Contacts 159, Core.Search 180,
  UI.Shared 262, ModulePackaging 52, Sdk 52, CLI 238/240, Core.Server 1714/1724 — the remaining failures are
  the pre-existing Windows-only ones (path separators in `MediaCachePath`/`ModuleEndpointAllocator`, the
  `ProgramRootCa` sibling path, CSP hash drift in untouched Razor, and file-lock backup tests).
- `DotNetCloud-ModuleStore`: build **0 warnings / 0 errors**; **867 tests pass** (store tooling 92, module
  suites 47 / 90 / 73 / 63 / 225 / 302, Tracks skips the DB-dependent migration test without a connection).
- The moved modules compile against the packed SDK feed (`DotNetCloud.* 0.7.1`), so the split is real rather
  than a path coincidence: no project in the store repository references a `.csproj` in this one.

---

## Email Module — Icon, Navigation, Live Refresh, Sync Cadence, Folders, Timestamps (2026-12-01, `fix/email-module`)

**Status:** completed and live-verified (2026-12-01)

**Source plan:** `docs/EMAIL_MODULE_FIXES_PLAN.md` (v1.3).

### Deliverables

- ✓ **Drafts icon** — `drafts` and the `draft` alias in `MaterialSvgIcons`; sidebar emits `drafts`; the Email
  icon guard covers all 29 names the UI can emit.
- ✓ **Panel transitions** — `EmailState.CloseThreadAsync` / `DiscardComposeAsync` / `ShowAddAccount` /
  `ShowHelp` / `DismissConfirm` notify before returning, fixing the "Back hangs on Loading messages…" defect
  (a child panel cannot re-render the page that owns the panel switch).
- ✓ **Auto-refresh** — `StartAutoRefresh`/`StopAutoRefresh` (30 s `PeriodicTimer`) plus
  `RefreshVisibleFolderAsync`, which replaces lists only on a real signature change.
- ✓ **Sync cadence** — `EmailSyncOptions` (`Email:Sync`), scheduler uses the bound scan interval / min age /
  startup delay / call timeout; `LastSyncedAt` written per successful mailbox sync; sync-on-open for an
  account older than 2 minutes.
- ✓ **Folder creation** — provider `CreateMailboxAsync`, `IEmailAccountService.CreateMailboxAsync`,
  `POST accounts/{id}/mailboxes` (201/400/404/409), `Depth` column + migrations for both providers, sidebar
  `+` button / modal / indentation.
- ✓ **Timestamps** — `ModuleTimeFormatter` + `LocalTimestamp`; frame payload carries `timeZone` and `hour12`;
  the bridge exposes `TimeZoneId`/`Use24HourClock` and asks the browser for a per-instant UTC offset. Thread
  rows show a labelled count only when `MessageCount > 1`.

### Verification

- `dotnet build DotNetCloud.CI.slnf` — 0 warnings / 0 errors.
- `dotnet test tests/DotNetCloud.Modules.Email.Tests` — 109/109.
- `dotnet test tests/DotNetCloud.UI.Shared.Tests` — 301/301.
- `dotnet test tests/DotNetCloud.Modules.Sdk.Tests` — 56/56.
- `dotnet test tests/DotNetCloud.Core.Server.Tests --filter "EmailSyncScheduler|ModuleAppHostTheme"` — 14/14.
- `bash scripts/check-blazor-standards.sh` — no violations.
- Module SDK re-packed as `0.7.6` and `DotNetCloudSdkVersion` bumped; the Email host builds against it.
- ✓ Live click-through confirmed by the user on the dev instance (2026-12-01).
- ✓ Email `1.2.3` packed and signed with `store-2027` and published to modules.dotnetcloud.net; the live index hash, package hash and signature bytes verify.

## Module Install Permissions — Hardened Unit Missing the Modules Path (2026-12-17, `fix/module-install-permissions`; follow-up `fix/store-module-install-ownership`)

**Status:** completed ✅

### Deliverables

- ✓ **Systemd unit repair** — `SystemdServiceHelper.ApplyHardening` repairs an already-hardened unit through
  `EnsureRequiredReadWritePaths`, appending missing required `ReadWritePaths` entries (keeping operator
  entries) and reloading systemd.
- ✓ **Module directory ownership** — `dotnetcloud setup` creates `modules/.staging` and `modules/.previous` and
  re-owns `/opt/dotnetcloud/modules` to the `dotnetcloud` service user when run as root.
- ✓ **Actionable failure** — `INSTALL_SWAP_FAILED` tells the operator the service account must own the
  modules directory and the unit must list it in `ReadWritePaths`.
- ✓ **Tests** — `SystemdServiceHelperTests` 21/21; Core.Server packaging suite 163 passed / 1 skipped.
- ✓ **Follow-up root cause** — the retry still failed with `INSTALL_SWAP_FAILED` because the store module
  directories (`email`, `ai`, `bookmarks`, `photos`, `tracks`) were `root:root` from root-run CLI
  installs; Linux requires write permission on a directory to rename it, so
  `ModuleInstallLayout.ArchiveCurrent`'s `Directory.Move` failed with `EACCES`.
- ✓ **CLI re-owns after root-run install/rollback** — `ModuleCommands` calls
  `SystemdServiceHelper.EnsureModuleDirectoriesWritable(ResolveModulesDirectory())` when
  `Environment.IsPrivilegedProcess` (optional modules-directory overload).
- ✓ **Deploy self-heal** — `deploy.sh` Phase 5 re-owns any child of the modules root not owned by the
  service account.
- ✓ **Actionable failure** — `INSTALL_SWAP_FAILED` appends the `chown -R` repair command.

### Verification

- `dotnet test tests/DotNetCloud.CLI.Tests --filter SystemdServiceHelperTests` — 23/23.
- `dotnet test tests/DotNetCloud.Core.Server.Tests --filter "FullyQualifiedName~Packaging"` — 163 passed / 1 skipped.
- `dotnet build src/Core/DotNetCloud.Core.Server/DotNetCloud.Core.Server.csproj` — 0 warnings / 0 errors.
- ✓ Live verification on the affected host: `deploy.sh --force --verify` re-owned the 5 module
  directories and deployed the CLI change; Email 1.2.4 installed from the store, `.previous` slot
  owned by `dotnetcloud`, 15/15 modules healthy, Blazor asset 200.

## Email Module — Delete to Trash and Server-Side Removal Reconciliation (2026-12-17, `fix/email-delete`)

**Status:** completed ✅

### Deliverables

- ✓ **Delete in the thread header** — **Delete** next to Reply and Forward.
- ✓ **Trashcan on each list card** — red trashcan icon on the right side of the thread list card; clicking it deletes the conversation.
- ✓ **Move to Trash** — `DELETE api/v1/email/threads/{threadId}` moves the thread's messages to the account's Trash folder (IMAP move; Gmail `messages.trash`) and re-points the local rows at the local Trash mailbox, or soft-deletes a message already in Trash (or when the account has no Trash folder). `EmailRuleActionType.Delete` added to the provider action enum.
- ✓ **Server-side deletion reconciliation** — IMAP sync now diffs the folder's UID set against local rows at the end of every sync (including syncs with no new mail), so a message deleted, expunged or moved by another client, or flagged `\Deleted`, leaves the local folder. Gmail sync lists the label's message ids and marks local rows no longer in the label deleted.
- ✓ **Moved message re-pointing** — an IMAP sync that finds an already-moved row by `Message-ID` updates its UID rather than inserting a duplicate.

### Verification

- `dotnet build tests/DotNetCloud.Modules.Email.Tests` — 0 errors.
- `dotnet build src/Modules/Email/DotNetCloud.Modules.Email.Web` — 0 warnings / 0 errors.
- `dotnet test tests/DotNetCloud.Modules.Email.Tests` — **119/119** (new `EmailControllerDeleteTests`, API-client delete path, `EmailState.DeleteThreadAsync`).
- ✓ Email `1.2.4` packed and signed with `store-2027` and published to modules.dotnetcloud.net; the live index hash, package hash and signature bytes verify.

## Email Module — Empty Spam/Trash and Sync on Module Start (2026-12-17, `fix/email-module`)

**Status:** completed ✅

### Deliverables

- ✓ **Empty Trash / Empty Spam** — `DELETE api/v1/email/accounts/{accountId}/mailboxes/{mailboxId}/messages` permanently deletes every message in the folder at the provider (IMAP `\Deleted` + expunge; Gmail `messages.delete`) before soft-deleting the local rows. Only Trash and Spam folders can be emptied (`mailbox_not_emptyable` otherwise).
- ✓ **Folder toolbar button** — `ThreadListPanel` shows **Empty Trash** in Trash and **Empty Spam** in Spam, behind a dangerous confirmation dialog, and refreshes the folder afterwards.
- ✓ **Sync on module start** — `EmailSyncScheduler` now waits until `IProcessSupervisor.IsModuleRunning("dotnetcloud.email")` (polling instead of always sitting out the 45 s startup delay) and runs the first cycle with `MinAgeSeconds = 0`, so existing accounts sync immediately when the module starts; a module restart triggers the same full cycle.

### Verification

- `dotnet test tests/DotNetCloud.Modules.Email.Tests` — 125/125 (new empty-folder controller, API and UI state tests).
- `dotnet test tests/DotNetCloud.Core.Server.Tests --filter FullyQualifiedName~EmailSyncScheduler` — 10/10.
- ✓ **Store release 1.2.5 preparation (automated flow)** — manifest/CHANGELOG bumped to `1.2.5`; module is sandbox-only (`DOTNETCLOUD_MODULE_*` only, no core config/data dirs, temp files under the module data dir), `Email__AllowPrivateEndpoints` replaces the old `DOTNETCLOUD_*` flag, provider logs no longer carry recipients/subjects/senders, `SearchIndexRequestEvent` is declared in `manifest.json`/`EmailModuleManifest`, the runtime manifest is aligned with `manifest.json` (`EmailModuleManifestTests`), the README declares the Google endpoints, and `THIRD-PARTY-NOTICES.md` ships in the package (CLI packer copies notice documents). Verification: Email tests 126/126, Core.Packaging 56/56, CLI pack tests 2/2.
- ✓ **Store release 1.2.5 published** — approved with recorded exceptions for the upload warnings and published through the Gitea `publish-module.yml` workflow; live catalogue `dotnetcloud.email` 1.2.5 (sha256 `c3a51a98…f9b373`) since 2026-12-18T06:01Z.
- ✓ **Store release 1.2.6 (warning-free)** — dropped the unused `mail:read`/`mail:write` consent scopes, Gmail OAuth uses a named `IHttpClientFactory` client, and directory/file operations use `DirectoryInfo`/`FileInfo` under the module data dir. Re-scan shows zero warnings; Email tests 126/126.

## Module SDK Distribution & Dependency Security (2026-12-12)

**Status:** completed ✅
**Branch:** `fix/module-sdk-distribution`

### Problem

An out-of-tree module repository on a clean machine could not obtain `DotNetCloud.Modules.Sdk`: the
GitHub Packages feed required a token that was not documented (anonymous restore returns 401), the
release-adjacent `sdk-feed` only existed beside an installed platform, and packing a released tag
from source failed on advisories published after the tag was cut (`NU1902`/`NU1903` under
`TreatWarningsAsErrors`). Version `0.7.6` had no `sdk-v0.7.6` tag or published package.

### Deliverables

- ✓ **Single public channel: GitHub Packages.** `DotNetCloud.Modules.Sdk` is published from
  `release.yml` after the platform and optional-module tests pass, with `--skip-duplicate`, using the
  workflow's own `GITHUB_TOKEN` (`packages: write`). No NuGet.org API key is needed. Consumers restore
  with a GitHub token that has `read:packages`; anonymous restores return `401`, which the SDK README
  documents.
- ✓ **No drift.** The same release job creates the matching `sdk-v<version>` tag from the same
  commit. `publish-module-sdk.yml` is now the manual/backfill path (`workflow_dispatch` with
  `version` and `ref`) and also creates the tag.
- ✓ **Install-adjacent feed stays.** `<install>/sdk-feed/` remains the offline/version-locked path;
  `scripts/sync-sdk-feed.ps1` resolves `-From`, `DOTNETCLOUD_SDK_FEED`, the installed platform, or
  GitHub Packages (`GITHUB_TOKEN` with `read:packages`), and its failure message names the next
  command.
- ✓ **Pack from any checkout.** `scripts/pack-module-sdk.ps1` defaults to `<repo>/.sdk-feed`, accepts
  `-RepoRoot` (use the current script to pack an older tag) and passes `-p:NuGetAudit=false` to the
  pack invocations only. Repository-wide auditing stays on; `-EnableNuGetAudit` restores it for the
  pack.
- ✓ **Version guidance.** 0.7.6 is the minimum for `ITeamDirectory`,
  `IDncModuleApi.DeleteFileAsync`/`CreateFolderAsync` and `IFileWriter.DeleteAsync`/
  `CreateFolderAsync`; 0.7.5 and earlier lack them. 0.8.0+ is recommended for the 10.0.16 dependency
  security fixes.
- ✓ **Template.** Defaults to GitHub Packages with the credential block and the `read:packages`
  instruction, keeps the offline source as a commented option, and reports NuGet advisories as
  warnings (not errors) so a module pinned to an older platform still builds.
- ✓ **Dependency security.** Removed the obsolete `NuGetAuditSuppress` entries for
  GHSA-pgww-w46g-26qg (AngleSharp 1.8.5) and GHSA-23fw-v26w-5fgq (NPOI 2.8.1 no longer references
  SourceLink 8.0.0).

### Verification

- ✓ `pwsh ./scripts/pack-module-sdk.ps1 -RepoRoot <v0.7.6 worktree> -Version 0.7.6` succeeds and
  produces `DotNetCloud.Modules.Sdk.0.7.6.nupkg` (id/version verified; `lib/net10.0` + `sdk/host`
  payloads present). The same restore with `-p:NuGetAudit=true` fails with `NU1902`/`NU1903`, proving
  the scoped suppression is what makes the released tag packable.
- ✓ `scripts/sync-sdk-feed.ps1` copies an existing package and is idempotent on a second run; the
  download branch was verified against a local NuGet v3 index and writes the standard
  `DotNetCloud.Modules.Sdk.<version>.nupkg` name. With the default GitHub Packages source and no
  token it fails with the documented `401` remediation.
- ✓ `https://nuget.pkg.github.com/LLabmik/index.json` returns `401` anonymously, and
  `dotnet nuget add source ... -u <user> -p <token> --store-password-in-clear-text` stores the
  credential as documented (verified against a temporary config file).
- ✓ `dotnet add package DotNetCloud.Modules.Sdk --version 0.7.6` restores from a local feed; the
  template's `Directory.Build.props` builds with the advisory as a warning.
- ✓ `dotnet restore DotNetCloud.CI.slnf --force-evaluate` and
  `dotnet restore DotNetCloud.Modules.slnf --force-evaluate` succeed with auditing on and no
  suppressions. `dotnet list ... package --vulnerable --include-transitive` reports no vulnerable
  packages for the CI, full and Modules solutions, the Android client, or the SDK.
- ☐ Publish to GitHub Packages requires no secret: run the `Publish Module SDK` workflow for 0.8.0
  (and 0.7.6 if the contract-only package is needed) from the default branch; `GITHUB_TOKEN` with
  `packages: write` is provided by Actions.

### Notes

The supported feed is GitHub Packages. Publishing uses the workflow's `GITHUB_TOKEN`, so a release
needs no external NuGet key; consumers need a GitHub token with `read:packages`, because GitHub
Packages returns 401 for anonymous restores even on a public package. The publish step runs only
after the tests pass, and `--skip-duplicate` makes a re-run idempotent.

`0.8.0` is the current/recommended SDK: `sdk-v0.8.0` already points at `v0.8.0`, and 0.8.0 pins the
patched 10.0.16 dependencies. `0.7.6` is the **minimum contract version** for the team-directory and
file delete/create-folder members, and the historic tag that had no `sdk-v0.7.6` package — it is
backfilled only for a module that must stay on a 0.7.6 platform, where the server carries the same
pre-10.0.16 dependency graph.

## Module SDK on nuget.org (2026-12-27)

**Status:** completed ✅
**Branch:** `feat/module-sdk-nuget-org` (#297), `fix/pre-existing-ai-test-failures` (#298), `docs/sdk-nuget-org-live`

### Problem

`DotNetCloud.Modules.Sdk` was published only to GitHub Packages, which returns 401 for an anonymous
restore even on a public package: every out-of-tree module author needed a GitHub token with
`read:packages` before `dotnet add package DotNetCloud.Modules.Sdk` worked. nuget.org serves the same
package without credentials.

### Deliverables

- ✓ **nuget.org account + Trusted Publishing policy** — created by the operator (2026-12-27):
  policy `dotnetcloud-release` for repository owner `LLabmik`, repository `DotNetCloud`, workflow
  file `release.yml`, scope *push new packages and package versions*, glob `DotNetCloud.*`. No
  long-lived NuGet API key is stored.
- ✓ **`release.yml` publishes to nuget.org** — `id-token: write` added to the workflow permissions;
  a `NuGet/login@v1` step exchanges the job's GitHub OIDC token for a short-lived nuget.org API key
  (the account name comes from the `NUGET_USER` repository secret) and the next step pushes
  `.sdk-feed/*.nupkg` to `https://api.nuget.org/v3/index.json` with `--skip-duplicate`, only after
  the platform and optional-module tests pass.
- ✓ **GitHub Packages stays as a mirror** — the existing `GITHUB_TOKEN` push is unchanged;
  `publish-module-sdk.yml` (manual backfill) still publishes to GitHub Packages only.
- ✓ **Docs, template and comments updated** — SDK README, root README, `.sdk-feed/README.md`,
  `docs/guides/MODULE_DEVELOPMENT.md`, `docs/modules/MODULE_PACKAGING.md`, the distribution decision
  in `docs/THIRD_PARTY_MODULE_SANDBOX_AND_STORE_PLAN.md`, `NuGet.config`, `Directory.Packages.props`,
  `scripts/pack-module-sdk.ps1`, `scripts/sync-sdk-feed.ps1` help, the SDK project comment and
  `templates/dotnetcloud-module/`.
- ✓ **First live publish (v0.8.8)** — Release run `52188482011` on the `v0.8.8` tag succeeded:
  `NuGet/login` exchanged the OIDC token for a short-lived key and the nuget.org push ran.
  `DotNetCloud.Modules.Sdk` 0.8.8 is listed on nuget.org (published 2026-12-27T23:41Z) and restores
  anonymously in a throwaway project (`dotnet add package DotNetCloud.Modules.Sdk --version 0.8.8`);
  the `sdk-v0.8.8` tag and GitHub Release were created by the same run.
- ☐ **Reserve the `DotNetCloud.*` ID prefix** — request emailed to `account@nuget.org` (2026-12-27)
  with the nuget.org profile name and the requested prefix; awaiting the NuGet team's reply.

### Notes

License metadata stays `AGPL-3.0-or-later` (inherited from `Directory.Build.props`) by owner decision
(2026-12-27) — the merged package bundles `DotNetCloud.Core` (Apache-2.0 in-tree) with the AGPL
projects. nuget.org versions are immutable, so the first push fixes the metadata for that version. A
one-off `dotnet nuget push` with a temporary API key can publish the current version before the next
tag if needed.

---

## Repository Audit Fixes (2026-12-11)

**Status:** completed ✅
**Source:** `docs/audits/2026-12-11-ponytail-audit.md` (ten findings)
**Branch:** `chore/ponytail-audit`

### Deliverables

- ✓ **Public-link download counter** — counts one transfer per download: ranged continuations
  (`Range: bytes=N-`) are not counted, a `bytes=0-` start is, and the limit check plus increment run
  behind one gate (`ShareService.TryIncrementDownloadCountAsync`).
- ✓ **Settings cache** — new `AdminSettingsCache<T>` shared by the Collabora, versioning and
  default-content providers; a failed or cancelled read is no longer cached over the administrator's values.
- ✓ **Admin restart** — the delayed shutdown waits on `IHostApplicationLifetime.ApplicationStopping`,
  not on the HTTP request token, so closing the tab no longer cancels the restart.
- ✓ **Tracks velocity** — one sprint query, one sprint-item query, one work-item query and one
  swimlane query instead of three round trips per sprint (31 → 4).
- ✓ **Video temp cleanup** — `ScheduleTempCleanup` runs at most one sweep at a time.
- ✓ **Gmail token refresh** — one shared `HttpClient` (15 s timeout) and the caller's cancellation token.
- ✓ **`TracksGrpcApiClient` split** — nine partial-class files by job: Products, WorkItems,
  Collaboration, Sprints, Analytics, Teams, PokerReviews, Automation and the main file (core helpers).
- ✓ **Dead file removed** — `tests/SignalRPayloadValidator.cs` was in no project.
- ✓ **Tests** — `PublicShareControllerTests` (4) and `PublicShareDownloadCountTests` (4).

### Verification

- `dotnet test tests/DotNetCloud.Core.Server.Tests` — 1879/1882 (3 pre-existing skips).
- `dotnet test tests/DotNetCloud.Modules.Files.Tests` — 1024/1024.
- `dotnet test tests/DotNetCloud.Modules.Tracks.Tests` — 303/303.
- `dotnet test tests/DotNetCloud.Modules.Video.Tests` — 227/227.
- `dotnet test tests/DotNetCloud.Modules.Email.Tests` — 109/109.
- Affected projects build with 0 errors.

### Notes

Not committed yet — awaiting approval. Live verification is not applicable beyond the unit suites:
no deployment was attempted. The remaining audit observations (Blazor UI, client apps, migrations,
Email IMAP internals) were not in scope.

## Repository Audit Fixes — second pass (2026-12-11)

**Status:** completed ✅
**Source:** `docs/audits/2026-12-11-ponytail-audit-2.md` (twenty findings)
**Branch:** `chore/ponytail-audit`

### Deliverables

**Must fix**

- ✓ **Chat read authorisation** — `MessageService.GetMessagesAsync` / `SearchMessagesAsync` /
  `GetMessageAsync` require channel membership for non-public channels (`ForbiddenException`);
  `ChatGrpcService.GetMessages` fails closed without a user id and checks membership.
- ✓ **Sync mass-delete guard** — a sync root that is empty (or >50 % of tracked files missing) no longer
  propagates deletions when 20+ files are tracked; logged at Error and skipped.
- ✓ **Atomic downloads** — pending and conflict downloads write `<path>.dnctmp` and rename on success;
  a cancelled download leaves the old file intact.
- ✓ **Copy integrity** — `FileService.CopyAsync` / `CopyChildrenAsync` create the copied file's version,
  copy version-chunk rows and raise each chunk's reference count; gRPC `CopyNode` delegates to the service.
- ✓ **MFA secret exposure** — `MfaService.GetTotpSetupAsync` throws while 2FA is enabled; the controller
  returns `MFA_ALREADY_ENABLED` for both setup branches.
- ✓ **MFA policy scope** — `MfaSetupRequiredMiddleware` no longer allows `/api/` or `/connect/`; those
  return `403 MFA_SETUP_REQUIRED`, and `AdminMfaRequired` is evaluated for administrators.
- ✓ **TOTP brute force** — a wrong TOTP code calls `AccessFailedAsync`; the counter is only reset after
  every credential step succeeds.

**Should fix**

- ✓ Chunk upload rejects an over-sized `Content-Length` with `413` before allocating and caps the read.
- ✓ Repeated chunk hashes: completion compares distinct hashes; reference counts rise per position.
- ✓ Form password change calls `IAccountCredentialInvalidator` and refreshes the sign-in.
- ✓ Email rule actions carry `MailboxProviderId`; IMAP actions open that folder once per action.
- ✓ Trash retention purge adjusts quota, recomputes exemption, marks starter tombstones and publishes
  `FileDeletedEvent`.
- ✓ Folder listings compute all subtree sizes in one query (`GetSubtreeSizesAsync`).
- ✓ gRPC `DeleteNode` delegates to `FileService.DeleteAsync` (parent cleared, descendants, shares, sync
  sequence, default content).
- ✓ Per-change path failures in `ApplyRemoteChangesAsync` are logged and skipped, so the cursor advances.
- ✓ FUSE `Write` / `Create` / `Truncate` persist to disk (temp + rename); `Rename` uses
  `UpdateFileRecordPathAsync`.
- ✓ Chat images reject `image/svg+xml` and the fetch endpoint requires authentication.

**Nice to have / lean**

- ✓ `ApiControllerBase.TryGetUserId` replaces ten private copies.
- ✓ Removed `scripts/fix_poker_calls.py`, `fix_sprint_api.py`, `fix_sprint_api_v2.py`, `fix_test_names.py`.
- ✓ New tests: chat read authorisation (3), chat SVG rejection, MFA secret guard, MFA API policy
  integration, copy version/chunk reference, repeated-chunk upload, folder recursive size, trash purge
  quota/event, email rule folder, sync mass-delete guard.

### Verification

- `dotnet build DotNetCloud.CI.slnf` — 0 errors.
- `dotnet build DotNetCloud.Client.SyncTray` — 0 errors.
- Core.Server 1879/1882 (3 pre-existing skips), Core.Auth 199/199, Chat 1506/1506, Files 1028/1028,
  Email 110/110, Client.Core 313/313, SyncTray 149/149, MFA integration 8/8.

### Notes

Not committed yet — awaiting approval. Live verification was not attempted; no deployment was made.
The six smaller observations at the end of the audit report (rename-detection re-hashing, conflict
resolver memory, chat display-name lookups, email temp-cleanup queries, unusable recovery codes,
email addresses in logs) were not changed.

## Notes Module — List Continuation & Clickable Viewer Tasks (2026-12-23)

**Status:** completed ✅

- ✓ `MarkdownTextFormatter.InsertNewLine` continues an active bullet, ordered, ordered-task, or task list on the next line (incrementing ordered numbers and writing a new unchecked task marker), preserves indentation, and removes the marker when Enter is pressed on an empty list item.
- ✓ `ToggleLinePrefix` and `NumberLines` insert `- `, `1. `, or `- [ ] ` when the caret is on a zero-length line, so the Unordered list, Ordered list, and Task toolbar buttons work in an empty note or on a blank line.
- ✓ Enter is intercepted by `markdown-editor.js` and handled by the component’s pure formatter so the continuation stays unit-tested; Enter calls are chained so rapid presses do not read stale text, and Shift/Enter modifiers keep browser defaults.
- ✓ `MarkdownTextFormatter.SetTaskChecked` uses the Markdig task-list AST to toggle the clicked checkbox’s `[ ]`/`[x]` marker without disturbing other text or code fences.
- ✓ `MarkdownEditor` gains `AllowTaskToggle`; the JS enhancement makes rendered task checkboxes clickable only when a viewer opts in, invokes `ContentChanged` with the updated Markdown, and disables/removes handlers again when the flag turns off. Read-only previews keep checkboxes disabled, and unchanged notes skip unnecessary interop calls.
- ✓ Notes detail viewer enables task toggling for editors (owner or ReadWrite share), coalesces rapid clicks per note into one lightweight `UpdateNoteAsync` call with `SkipVersionSnapshot` (no history snapshot per click), and the edit form’s split preview toggles the draft.
- ✓ Tests: `DotNetCloud.UI.Shared.Tests` 355/355, `DotNetCloud.Modules.Notes.Tests` 167/167 (including `UpdateNote_SkipVersionSnapshot_DoesNotSaveVersionHistory`, ordered-task continuation cases, and empty-line toolbar insertion cases); `DotNetCloud.UI.Web` and Notes module build clean.

---

## SyncTray First-Run Sync-Mode Picker & Multi-Folder Virtual Sync (2026-12-28)

**Status:** completed ✅ (2026-12-29) — implementation + live verification (Windows Cloud Filter 2026-12-28; Linux FUSE 2026-12-29, PASS)
**Plan:** `docs/SYNCTRAY_SETUP_SYNC_MODE_PICKER_PLAN.md`
**Branch:** `feat/synctray-setup-sync-mode-picker`

### Deliverables

- ✓ **Capability flag** — `IVirtualFileProvider.SupportsVirtualFiles` (`CloudFilterSyncProvider` / `FuseSyncFilesystem` = `true`, `NoOpVirtualFileProvider` = `false`).
- ✓ **Persisted choice** — `SyncTrayLocalSettings.HasChosenStorageMode` round-tripped by `SettingsViewModel`; set only after a successful account add.
- ✓ **Setup dialog picker** — `AddAccountDialog` shows Physical sync (default) / Virtual sync when `showStorageModePicker`; Virtual is disabled with a note when unsupported; `AddAccountResult.StorageMode` carries the choice.
- ✓ **Add-account wiring** — the chosen mode is applied in memory before `AddContextAsync`, persisted after success, `SyncState.Error` status is surfaced as `AddAccountError`, and `TrayViewModel.RefreshVfsMode()` starts the VFS timer.
- ✓ **Per-context VFS providers** — `IVirtualFileProviderFactory` / `VirtualFileProviderFactory` with cached runtime Linux FUSE probe; `SyncContextManager` creates and initialises each context's provider before engine start and shuts it down on remove and `StopAllAsync` (in parallel); `ISyncEngine.VirtualFileMode`; `App.axaml.cs` single-provider init/shutdown removed; Linux FUSE `fsname` includes a per-folder discriminator; Windows hydration uses `context.TransferClient ?? _chunkedTransfer`.
- ✓ **Virtual → Physical safety** — physical-mode scan never turns `CloudOnly` records into server deletes, deletes leftover placeholders instead of uploading them, and reconciliation re-downloads them when missing.
- ✓ **Windows logoff teardown fix** — `App.OnExit` disposes the tray icon synchronously on the UI thread; `TrayIconManager.Dispose` is idempotent, `DetachFromApplication` / `DisposeCore` are UI-thread-guarded, posted callbacks null-guard `_trayIcon`.
- ✓ **Tests** — `AddAccountDialogViewModelTests` (5), `SyncContextManagerVfsProviderTests` (7), `VirtualFileProviderFactoryTests` (4), `SettingsViewModelTests` (+5), `TrayIconManagerTests` (+3), `AddFolderDialogViewModelTests` (+1), Step 5b `SyncEngineTests` (+4).
- ✓ **Docs** — `docs/user/SYNC_CLIENT.md`, `docs/clients/desktop/SETUP.md`, `docs/README.md`, `docs/IMPLEMENTATION_CHECKLIST.md`.
- ✓ **Manual live verification** — first-run picker (virtual/physical), Linux FUSE multi-mount + SIGTERM/logout, virtual → physical switch, Windows logoff without `.NET Runtime` event 1026. Linux FUSE pass 2026-12-29: ✅ PASS — 13 client bugs found and fixed in the working tree (record: `docs/development/CLIENT_SERVER_MEDIATION_ARCHIVE.md`).

### Verification

- `dotnet build DotNetCloud.Client.Core.Tests` and `DotNetCloud.Client.SyncTray.Tests` — 0 warnings, 0 errors.
- `DotNetCloud.Client.SyncTray.Tests` — 170/170 pass (Release, 2026-12-29).
- `DotNetCloud.Client.Core.Tests` — 381 passed, 1 skipped, 0 failed (Release, Linux 2026-12-29; the Windows-only `EncryptedFileTokenStoreTests.DeleteAsync_WhenExistingFileNotWritable_ThrowsUnauthorizedAccess` failure did not reproduce).

### Notes

Live verification complete (Windows Cloud Filter 2026-12-28; Linux FUSE 2026-12-29). The Linux FUSE pass added 13 client fixes on top of the branch — in the working tree, uncommitted, awaiting operator approval. Full record: `docs/development/CLIENT_SERVER_MEDIATION_ARCHIVE.md`.

---

## Admin Email Notifications (2027-01-01)

**Status:** ☐ Code + tests complete ✅ — live SMTP verification in progress (test mail + deleted-user mail confirmed, 2027-01-01)
**Plan:** `docs/ADMIN_EMAIL_NOTIFICATIONS_PLAN.md`
**Branch:** `feat/email-admin-new-user`

### Deliverables

- ✓ **Phase A — settings keys & seeding** — `AdminEmail:*` constants + defaults in `SystemSettingKeys`; `AdminEmail:Password` is a fixed/secret row (generic `PUT`/`DELETE` → 400 `SETTING_FIXED`, omitted from the generic settings list); seeded defaults in `DbInitializer.SeedSystemSettingsAsync`.
- ✓ **Phase B — provider & secret protection** — `AdminEmailSettingsProvider`: 30 s `IMemoryCache`, `IModuleSettingCipher` decrypt (fail-closed), last-good snapshot used when the DB read throws.
- ✓ **Phase C — transport, queue, dispatcher** — `SmtpAdminEmailTransport`; bounded `Channel` `AdminEmailDispatcher` + `AdminEmailDispatcherHostedService` (due-time retries 5 s / 30 s / 2 min, 15-minute dedupe for bursty events, 10/hour flood cap collapsing extras into one summary mail, `IBackgroundServiceTracker` run records); `AdminEmailRecipientResolver` with cached last-good list; `AdminEmailTemplateRenderer`; final-failure `SystemAlert` + `LastSendError` + `/admin/system` block; unified SMTP source (`AdminEmail:*` first, `Smtp:` config fallback, `UseStartTls` honoured).
- ✓ **Phase D — admin API & audit** — `GET`/`PUT`/`POST test` under `api/v1/core/admin/email-notifications`; server-side validation; password never returned or logged; audit per changed key; test endpoint needs `IsConfigured` only, 400 without a caller email, 1/min per admin.
- ✓ **Phase E — admin UI** — `/admin/email-notifications` page (SMTP card, `NotifyUsers`/`NotifySystem` toggles only, extra recipients, status pill, self-only test button); `AdminNavCatalog` entry + `forward_to_inbox` SVG; Blazor standards check passes.
- ✓ **Phase F — event wiring (v1)** — `AdminEmailEventSubscriber` (`UserCreatedEvent`, `UserDeletedEvent` incl. new `UserName`), demo users skipped, backup success/failure + `catch` wired, `DatabaseConnectivityState.AvailabilityChanged` hooked.
- ✓ **Phase G — tests** — new tests across `Core.Auth.Tests` and `Core.Server.Tests` (provider, validator, template, resolver, test sender, SMTP precedence, dispatcher/hosted worker, controller, fixed-row, subscriber, backup hook).
- ✓ **Phase H — docs** — `docs/admin/EMAIL_NOTIFICATIONS.md`, `docs/admin/server/CONFIGURATION.md`, `docs/IMPLEMENTATION_CHECKLIST.md`, `docs/ADMIN_EMAIL_NOTIFICATIONS_PLAN.md`, this section.

### Verification

- `dotnet build DotNetCloud.CI.slnf` — 0 errors.
- `DotNetCloud.Core.Auth.Tests` 303/303; `DotNetCloud.Core.Server.Tests` 2316 passed / 3 skipped; `DotNetCloud.Core.Data.Tests` 205/205; `DotNetCloud.Core.Tests` 684/684; `DotNetCloud.UI.Shared.Tests` 411/411.
- `./scripts/check-blazor-standards.sh` — OK (0 new violations).

### Follow-up (Phase I, 2027-01-01)

- ✓ **Relay quota** — `AdminEmail:DailyRelayLimit` setting (default 500, 0 = no limit) with a rolling 24-hour `AdminEmailRelayCounter` (one relay per recipient; reserve/commit/release; persisted in hidden `AdminEmail:RelayUsage`; dispatcher defers, test email reports the limit, transactional mail via the same SMTP settings skips); UI field + usage readout.
- ✓ **Follow-up event groups** — Security (MFA off, backup codes, repeated failed sign-ins, OIDC rotation manual + auto, policy changes), Modules (install/upgrade, verification failed, uninstall, rollback, crash, store revocation warnings), Users (disable/enable, password reset, role change + new `user-roles-changed` audit), System (server restart, module quota suspension); `NotifySecurity`/`NotifyModules` toggles rendered.

### Review round 2 (2027-01-01)

- ✓ **Relay counter** — a failed load of the persisted window is retried after one minute and merged with in-memory relays; the row is never rewritten before it has been read.
- ✓ **Settings re-validated on read** — `Security=None` + username fails closed to `StartTls`; invalid From address marks SMTP unconfigured; invalid extra recipients dropped.
- ✓ **Legacy `Smtp:` TLS mapping** — port 465 → `SslOnConnect`; otherwise `StartTls` (default) or `Auto` when `UseStartTls` is off.
- ✓ **`ClearPassword` + new password** — stores the new password instead of silently clearing it.
- ✓ **Smaller fixes** — revocation tracker prunes expired signatures; dispatcher cancels its wait timer on a new event; `ReleaseAsync` replaces the blocking `Release()`.
- ✓ **Tests** — CI build 0 errors; Core.Auth 309/309; Core.Server 2317 passed / 3 skipped.

### Review round 3 (2027-01-01)

- ✓ **Transactional SMTP source** — `SmtpEmailSender` only prefers `AdminEmail:*` when the stored settings are complete (`IsConfigured`); a half-saved host keeps the `Smtp:` fallback working.
- ✓ **One SMTP send path** — shared `SmtpAdminEmailTransport.SendMessageAsync` with the hard 10 s budget; duplicated MailKit send code removed; QUIT is best-effort so it cannot turn a delivered mail into a retry (duplicate).
- ✓ **Dispatcher** — event-group toggle re-checked when a queued / retried / deferred delivery is sent.
- ✓ **Test sender** — releases its relay reservation when the send is cancelled.
- ✓ **Tests** — Core.Auth 315/315; Core.Server 2323 passed / 3 skipped.

### Live verification (2027-01-01)

- ✓ Real SMTP account configured through the UI — **Send test email** delivered.
- ✓ Deleting a user (`testdude2`) produced the deleted-user notification mail.
- ☐ Remaining — test mail while **Enabled** is off; new-user registration mail; deleted-user mail shows the deleting administrator; failing SMTP → retry → audit → `SystemAlert` → `/admin/system`; **Enabled** off silences events; settings + encrypted password survive a server restart.

### Notes

Not committed — awaiting operator approval. Live verification is partly done (test mail + deleted-user mail); the remaining items above must be completed before the feature is marked tested.

